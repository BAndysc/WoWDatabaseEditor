using System.Text;
using TheEngine;
using WDE.Common.DBC;
using WDE.Common.Parameters;
using WDE.Common.Tasks;
using WDE.Common.Utils;
using WDE.MapRenderer;
using WDE.MapRenderer.Managers;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;

namespace WDE.MapSpawns.Models.Phases;

public readonly record struct PlayerPhase(PhaseRule Rule, bool Active);

/// <summary>Shows the world as a player with some quests sees it: the phases which the area of the camera gives to this
/// player are the ones shown. Used on the game thread.</summary>
public sealed class PlayerPhaseView
{
    private const float MoveBeforeUpdate = 4;

    private sealed record Loaded(ILookup<uint, PhaseRule> Rules, Dictionary<uint, string> Quests, Dictionary<string, string> Checks);

    private readonly ISpawnPhaseService phases;
    private readonly IGamePhaseService gamePhases;
    private readonly IPhaseStore phaseStore;
    private readonly IGameContext gameContext;
    private readonly IMainThread mainThread;
    private readonly IParameterFactory parameterFactory;
    private readonly IPhaseAreaProvider? provider;

    private readonly PhasePlayer player = new();
    private readonly List<uint> areas = new();
    private readonly List<PlayerPhase> result = new();
    private readonly List<uint> quests = new();
    private readonly List<PhaseCheck> checks = new();
    private readonly List<uint> shown = new();
    private IReadOnlyList<uint> shownBefore = Array.Empty<uint>();

    // set on the main thread
    private volatile Loaded? loaded;
    private volatile bool loading;
    private Loaded? usedRules;
    private (uint map, Vector3 position)? updatedAt;
    private bool enabled;

    public PlayerPhaseView(ISpawnPhaseService phases, IGamePhaseService gamePhases, IPhaseStore phaseStore, IGameContext gameContext,
        IMainThread mainThread, IParameterFactory parameterFactory, IEnumerable<IPhaseAreaProvider> providers)
    {
        this.phases = phases;
        this.gamePhases = gamePhases;
        this.phaseStore = phaseStore;
        this.gameContext = gameContext;
        this.mainThread = mainThread;
        this.parameterFactory = parameterFactory;
        provider = providers.FirstOrDefault();
    }

    /// <summary>False: this core does not give phases by area.</summary>
    public bool IsAvailable => provider != null && phases.HasPhaseAreas;

    public bool IsLoading => loading;

    /// <summary>0 = unknown</summary>
    public uint Area => areas.Count > 0 ? areas[0] : 0;

    /// <summary>What the area can give to a player.</summary>
    public IReadOnlyList<PlayerPhase> Phases => result;

    /// <summary>The quests these phases ask about.</summary>
    public IReadOnlyList<uint> Quests => quests;

    /// <summary>What else they ask about.</summary>
    public IReadOnlyList<PhaseCheck> Checks => checks;

    /// <summary>The player has a phase which takes them out of the default one.</summary>
    public uint? HidesDefault { get; private set; }

    public bool Enabled
    {
        get => enabled;
        set
        {
            if (enabled == value)
                return;
            enabled = value;
            if (value)
            {
                shownBefore = gamePhases.GetAllPhases().Where(p => p.Active).Select(p => p.Entry).ToArray();
                Reload();
            }
            else
                phases.ShowOnly(shownBefore);
        }
    }

    public PlayerQuestState StateOf(uint quest) => player.StateOf(quest);

    public void SetQuest(uint quest, PlayerQuestState state)
    {
        player.SetQuest(quest, state);
        Evaluate();
    }

    /// <summary>The quest is in the state, and all the ones above it in the list are done.</summary>
    public void SetEarlierRewarded(uint quest)
    {
        foreach (var earlier in quests)
        {
            if (earlier == quest)
                break;
            player.SetQuest(earlier, PlayerQuestState.Rewarded);
        }
        Evaluate();
    }

    public void ResetQuests()
    {
        foreach (var quest in quests)
            player.SetQuest(quest, PlayerQuestState.NotTaken);
        Evaluate();
    }

    public bool IsTrue(PhaseCheck check) => player.IsTrue(check);

    public void SetTrue(PhaseCheck check, bool value)
    {
        player.SetTrue(check, value);
        Evaluate();
    }

    public string NameOfQuest(uint quest) => loaded?.Quests.GetValueOrDefault(quest) ?? $"Quest {quest}";

    public string TextOf(PhaseCheck check) => loaded?.Checks.GetValueOrDefault(check.Key) ?? check.Text;

    /// <summary>Reads the rules again, they could have been edited.</summary>
    public void Reload()
    {
        if (provider == null || loading)
            return;
        loading = true;
        mainThread.Dispatch(() => Load().ListenErrors());
    }

    private async Task Load()
    {
        try
        {
            var rules = await provider!.GetRules();
            var questNames = new Dictionary<uint, string>();
            var checkTexts = new Dictionary<string, string>();
            var questParameter = parameterFactory.Factory("QuestParameter");
            foreach (var check in rules.SelectMany(r => PhasePlayer.ChecksOf(r.Conditions)))
            {
                if (check.Quest != 0)
                    questNames.TryAdd(check.Quest, questParameter.ToString(check.Quest));
                else if (!checkTexts.ContainsKey(check.Key))
                    checkTexts[check.Key] = string.Format(check.Text,
                        check.Parameter != null ? parameterFactory.Factory(check.Parameter).ToString(check.Value) : check.Value.ToString());
            }
            loaded = new Loaded(rules.ToLookup(r => r.Area), questNames, checkTexts);
        }
        finally
        {
            loading = false;
        }
    }

    /// <summary>Every frame, also when another tool is used.</summary>
    public void Update()
    {
        if (!enabled || loaded is not { } rules || gameContext.ZoneAreaManager.IsLoading)
            return;
        var map = gameContext.CurrentMapId;
        var position = gameContext.CameraManager.Position;
        if (usedRules == rules && updatedAt is { } last && last.map == (uint)map && Vector3.DistanceSquared(last.position, position) < MoveBeforeUpdate * MoveBeforeUpdate)
            return;
        updatedAt = ((uint)map, position);
        uint area = (uint)(gameContext.ZoneAreaManager.GetAreaId((int)map, position) ?? 0);
        if (usedRules == rules && area == Area)
            return;
        usedRules = rules;
        FindAreas(area);

        var here = PhasePlayer.RulesFor(areas, rules.Rules);
        result.Clear();
        result.AddRange(here.Select(r => new PlayerPhase(r, false)));
        quests.Clear();
        checks.Clear();
        foreach (var check in here.SelectMany(r => PhasePlayer.ChecksOf(r.Conditions)))
        {
            if (check.Quest != 0)
            {
                if (!quests.Contains(check.Quest))
                    quests.Add(check.Quest);
            }
            else if (!checks.Any(c => c.Key == check.Key))
                checks.Add(check);
        }
        quests.Sort();
        Evaluate();
    }

    private unsafe void FindAreas(uint area)
    {
        areas.Clear();
        while (area != 0 && !areas.Contains(area))
        {
            areas.Add(area);
            if (!gameContext.DbcManager.AreaTableStore.TryGetValue(area, out var data))
                break;
            area = data->ParentAreaId;
        }
    }

    private void Evaluate()
    {
        if (!enabled || usedRules == null)
            return;
        shown.Clear();
        HidesDefault = null;
        for (int i = 0; i < result.Count; i++)
        {
            var rule = result[i].Rule;
            bool active = player.Meets(rule.Conditions);
            result[i] = new PlayerPhase(rule, active);
            if (!active)
                continue;
            if (!shown.Contains(rule.Phase))
                shown.Add(rule.Phase);
            if (rule.Phase != GamePhaseService.DefaultPhase && phaseStore.IsCosmetic(rule.Phase) == false)
                HidesDefault ??= rule.Phase;
        }
        // only with other than cosmetic phases the player is not in the default one
        if (shown.Contains(GamePhaseService.DefaultPhase))
            HidesDefault = null;
        else if (HidesDefault == null && shown.Count > 0)
            shown.Add(GamePhaseService.DefaultPhase);
        phases.ShowOnly(shown.ToArray());
    }

    /// <summary>The conditions in words, a line for each check.</summary>
    public string Describe(PhaseConditions conditions)
    {
        if (conditions.Groups.Count == 0)
            return "Always";
        var text = new StringBuilder();
        Describe(conditions, text, "");
        return text.ToString();
    }

    private void Describe(PhaseConditions conditions, StringBuilder text, string indent)
    {
        for (int i = 0; i < conditions.Groups.Count; i++)
        {
            if (i > 0)
                text.Append(indent).AppendLine("or");
            foreach (var check in conditions.Groups[i])
            {
                text.Append(indent).Append(player.Meets(check) ? "+ " : "- ");
                if (check.Shared != null)
                {
                    text.AppendLine(check.Negated ? "none of:" : "any of:");
                    Describe(check.Shared, text, indent + "    ");
                }
                else if (check.Quest != 0)
                    text.Append(NameOfQuest(check.Quest)).Append(check.Negated ? " is not " : " is ").AppendLine(StatesText(check.QuestStates));
                else
                    text.Append(check.Negated ? "not: " : "").AppendLine(TextOf(check));
            }
        }
    }

    private static string StatesText(int states)
    {
        var names = new List<string>();
        foreach (var state in Enum.GetValues<PlayerQuestState>())
        {
            if ((states & (1 << (int)state)) != 0)
                names.Add(NameOf(state));
        }
        return string.Join(" or ", names);
    }

    public static string NameOf(PlayerQuestState state) => state switch
    {
        PlayerQuestState.NotTaken => "not taken",
        PlayerQuestState.InProgress => "in progress",
        PlayerQuestState.Complete => "complete",
        PlayerQuestState.Failed => "failed",
        _ => "rewarded"
    };
}
