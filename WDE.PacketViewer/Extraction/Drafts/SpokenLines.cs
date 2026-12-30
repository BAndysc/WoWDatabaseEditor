using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>What the creatures of one entry said, and at which moments of their lives. Some lines can be of two moments: the other ones tell of which, at the end.</summary>
internal sealed class SpokenLines
{
    /// <summary>Of how many spawns a line has to be when it can be of something else, too.</summary>
    private const int MinLate = 2, MinOfSpawn = 2;
    /// <summary>In percent of the spawns.</summary>
    private const int NearlyEach = 75;
    /// <summary>With less fights the chance can't be told.</summary>
    private const int FightsToTellChance = 3;
    private const int DefaultFleeHealth = 15;

    /// <param name="Line">the first one after a spawn</param>
    /// <param name="AfterMs">how much later than the spawn</param>
    internal readonly record struct LateLine(SniffEvent Line, int AfterMs);

    public int Fights, Deaths, Spawns, Fled, KilledAtOnce;
    public float FleeHealth;
    public Dictionary<CombatCast, SeenLines> Lines { get; } = new() { [CombatCast.Aggro] = new(), [CombatCast.Death] = new(), [CombatCast.Spawn] = new() };
    /// <summary>What was said right after a spawn, also when a fight began then.</summary>
    public HashSet<string> SaidAfterSpawn { get; } = new();
    /// <summary>The first line after a spawn which came later than the ones at once, and how much later than the spawn.</summary>
    public List<LateLine> Late { get; } = new();
    /// <summary>How long after the spawns such lines came, null = there are none.</summary>
    public TimeRange? LateAfter;
    /// <summary>Lines at the beginning of a fight which began right after the spawn. The other spawns and fights can tell of which one they are.</summary>
    public List<SniffEvent> AfterBoth { get; } = new();
    /// <summary>The lines at other times.</summary>
    public Dictionary<string, int> Elsewhere { get; } = new();
    /// <summary>What it says when a player chooses a gossip option, clicks it or uses an item on it.</summary>
    public HashSet<string> Answers { get; } = new();
    /// <summary>Lines at the beginning of a fight which began with an item of a player: the item, or the fight, makes it speak.</summary>
    public List<SniffEvent> AfterItem { get; } = new();
    /// <summary>The fights which began with an item, and the lines after one without a fight.</summary>
    public int FightsWithItem, LinesOfItem;
    /// <summary>Killed at once: the line can be the one of the aggro or of the death. The other fights can tell which one it is.</summary>
    public List<SniffEvent> Unclear { get; } = new();
    /// <summary>The first and the second one of them which came in the same moment: who is killed at once says what it says to its enemy, and then its last words.</summary>
    public Dictionary<SniffEvent, CombatCast> OfPairs { get; } = new(ReferenceEqualityComparer.Instance);
    public HashSet<string> SaidWhenKilledAtOnce { get; } = new();
    /// <summary>Lines of creatures which appeared in a fight: the spawn and the aggro are the same moment.</summary>
    public HashSet<string> SaidInFightFromSpawn { get; } = new();
    /// <summary>How many creatures appeared in a fight.</summary>
    public int SpawnsInFight;

    /// <summary>In which the player was too far away to hear a line, at the start or at the death.</summary>
    public List<CombatTalk.Fight> FarFights { get; } = [];

    /// <summary>How many of the moments were silent only because the player was too far away.</summary>
    private int CountUnheard(CombatCast when) => when switch
    {
        CombatCast.Aggro => FarFights.Count(f => f is { IsFarAtStart: true, Spoke: false }),
        CombatCast.Death => FarFights.Count(f => f is { IsFarAtDeath: true, SpokeAtDeath: false }),
        _ => 0
    };

    // ---- of which moment ---------------------------------------------------------------------------

    /// <summary>The other spawns and fights tell it, after the end of the sniffs. The lines of those who were killed at once are left.</summary>
    public void Resolve()
    {
        ResolveBoth();
        ResolveSpawnsInFight();
        ResolveLate();
        ResolveItems();
    }

    /// <summary>The first lines are of the spawn when nearly all spawns have one, no matter that a pause is before them.</summary>
    private void ResolveLate()
    {
        if (Late.Count == 0)
            return;
        var lines = Lines[CombatCast.Spawn];
        var isOfSpawn = Late.Count >= MinLate && Amounts.IsAtLeast(Late.Count + lines.Times, Spawns, NearlyEach);
        // (each spawn with another line: they are parts of an event)
        var texts = Late.Select(l => l.Line.Text!).Concat(lines.Keys).Distinct().Count();
        isOfSpawn &= texts == 1 || texts < Late.Count + lines.Times;
        foreach (var (line, _) in Late)
            if (isOfSpawn)
                lines.Add(line);
            else
                CountElsewhere(line.Text!);
        if (isOfSpawn)
        {
            SaidAfterSpawn.UnionWith(Late.Select(l => l.Line.Text!));
            LateAfter = TimeRange.Of(Late.Select(l => l.AfterMs).ToList());
        }
        Late.Clear();
    }

    private const int EnoughSilentSpawns = 2;

    /// <summary>The spawns outside of fights are silent: the enemy makes it speak.</summary>
    private void ResolveSpawnsInFight()
    {
        var onSpawn = Lines[CombatCast.Spawn];
        if (onSpawn.Count == 0 || onSpawn.Times > SpawnsInFight || Spawns - SpawnsInFight < EnoughSilentSpawns || !onSpawn.Keys.All(SaidInFightFromSpawn.Contains))
            return;
        foreach (var said in onSpawn.Values)
            for (int i = 0; i < said.Count; ++i)
                Lines[CombatCast.Aggro].Add(said.First);
        onSpawn.Clear();
        Fights += SpawnsInFight;
    }

    /// <summary>They are of the spawn when it speaks after other spawns, but not at the beginning of other fights.</summary>
    private void ResolveBoth()
    {
        var (onSpawn, onAggro) = (Lines[CombatCast.Spawn], Lines[CombatCast.Aggro]);
        var lines = onSpawn.Count > 0 && onAggro.Count == 0 ? onSpawn : onAggro;
        foreach (var line in AfterBoth)
            lines.Add(line);
        AfterBoth.Clear();
    }

    /// <summary>The item makes it speak when it does so without a fight, too, or when it says nothing at the beginning of the other fights.</summary>
    private void ResolveItems()
    {
        var onAggro = Lines[CombatCast.Aggro];
        var isOfItem = onAggro.Count == 0 && (LinesOfItem > 0 || Fights > FightsWithItem);
        foreach (var line in AfterItem)
            if (isOfItem)
            {
                Answers.Add(line.Text!);
                CountElsewhere(line.Text!);
            }
            else
                onAggro.Add(line);
        AfterItem.Clear();
    }

    /// <summary>It tells what happens to it, and has no health any more, e.g. '%s explodes'.</summary>
    private static bool IsToldOfDead(SniffEvent line) => line.HealthPct == 0 && line.Text!.StartsWith(NameOfSpeaker, StringComparison.Ordinal);

    private const string NameOfSpeaker = "%s";

    /// <summary>What its own fights don't tell can be known from other creatures with the same line, or from its other lines.
    /// What nothing tells is a line of the aggro: 4 to 7 times as many scripts of the databases have one as a line of the death, and both come as fast.</summary>
    public void ResolveUnclear(HashSet<string> onAggro, HashSet<string> onDeath)
    {
        var usual = MomentOf(Lines[CombatCast.Aggro].Count > 0, Lines[CombatCast.Death].Count > 0);
        var known = Unclear.ConvertAll(line => IsToldOfDead(line) ? CombatCast.Death : Lines[CombatCast.Aggro].ContainsKey(line.Text!) ? CombatCast.Aggro
            : Lines[CombatCast.Death].ContainsKey(line.Text!) ? CombatCast.Death : MomentOf(onAggro.Contains(line.Text!), onDeath.Contains(line.Text!))
              ?? (OfPairs.TryGetValue(line, out var ofPair) ? ofPair : null));
        usual ??= MomentOf(known.Contains(CombatCast.Aggro), known.Contains(CombatCast.Death));
        foreach (var (line, moment) in Unclear.Zip(known))
        {
            var when = moment ?? usual;
            if (when == null)
            {
                KilledAtOnce++;
                SaidWhenKilledAtOnce.Add(line.Text!);
            }
            Lines[when ?? CombatCast.Aggro].Add(line);
        }
        Unclear.Clear();
    }

    /// <returns>null = both or none, that tells nothing</returns>
    private static CombatCast? MomentOf(bool isOfAggro, bool isOfDeath) => isOfAggro == isOfDeath ? null : isOfAggro ? CombatCast.Aggro : CombatCast.Death;

    public void CountElsewhere(string text) => Elsewhere[text] = Elsewhere.GetValueOrDefault(text) + 1;

    // ---- the result --------------------------------------------------------------------------------

    /// <summary>What was said at these moments, no matter if it was said at others, too.</summary>
    public IReadOnlyList<SaidLine> SaidAt() =>
        [.. Lines.SelectMany(l => l.Value.Keys.Select(text => new SaidLine(l.Key, text))), .. SaidAfterSpawn.Select(text => new SaidLine(CombatCast.Spawn, text)),
            .. SaidInFightFromSpawn.Select(text => new SaidLine(CombatCast.Aggro, text)),
            .. SaidWhenKilledAtOnce.SelectMany(text => new SaidLine[] { new(CombatCast.Aggro, text), new(CombatCast.Death, text) })];

    /// <summary>Its fights begin right after the spawn: with an event for both it says the line twice.</summary>
    private bool IsRatherOfSpawn(string text) => Lines[CombatCast.Spawn] is var onSpawn && onSpawn.ContainsKey(text) &&
        onSpawn.Times >= MinOfSpawn && onSpawn.Times > Lines[CombatCast.Aggro].Times;

    /// <param name="entry">the speaker</param>
    /// <param name="notes">get what the lines are not sure about</param>
    /// <param name="ofSpells">lines which come with a spell</param>
    public List<CombatLine> ToCombatLines(uint entry, List<string> notes, IReadOnlySet<string>? ofSpells)
    {
        var result = new List<CombatLine>();
        foreach (var (when, all, what) in new[] { (CombatCast.Aggro, Fights, "beginnings of fights"), (CombatCast.Death, Deaths, "deaths"), (CombatCast.Spawn, Spawns, "spawns") })
        {
            // what it says at any time is there by accident
            var said = Lines[when].Where(l => l.Value.Count > Elsewhere.GetValueOrDefault(l.Key) && !(when == CombatCast.Aggro && (ofSpells?.Contains(l.Key) == true || IsRatherOfSpawn(l.Key)))).OrderByDescending(l => l.Value.Count).ToList();
            if (said.Count == 0)
                continue;
            // (a yell is heard from everywhere)
            var unheard = said.Exists(l => (CreatureTextType?)l.Value.First.ChatType is CreatureTextType.Yell or CreatureTextType.BossEmote or CreatureTextType.BossWhisper) ? 0 : CountUnheard(when);
            var times = all - unheard;
            if (unheard > 0)
                notes.Add($"{unheard} other {what} were too far away from the player to hear a line, they don't count");
            // every time something else, and mostly nothing: events make single ones say something, not the spawn
            if (when == CombatCast.Spawn && said.Count > 1 && said.All(l => l.Value.Count == 1) && said.Count * 2 <= times)
            {
                notes.Add($"{said.Count} of {times} spawns say something, each another line: rather parts of an event, they are not drafted: {string.Join(", ", said.Select(l => $"'{l.Key}'"))}");
                continue;
            }
            var count = Math.Min(said.Sum(l => l.Value.Count), times);
            var chance = times >= FightsToTellChance ? Amounts.RoundPercent(count * 100f / times) : 100;
            result.Add(new CombatLine(when, chance, 0, SceneStep.Saying(entry, said.Select(l => l.Value.First)))
            {
                Occasions = times, Times = count, UnclearTimes = when == CombatCast.Spawn ? 0 : KilledAtOnce,
                After = when == CombatCast.Spawn && LateAfter is { } pause ? new TimeRange(TimeRounding.Down(pause.Min), TimeRounding.Up(pause.Max)) : null
            });
            if (when == CombatCast.Spawn && LateAfter is { } late)
                notes.Add($"The line comes {late} after the spawn. When more follows, draft the scene of the spawn (sniff_scene_draft), it has the pauses");
            notes.Add($"Speaks at {count} of {times} {what}{(times < FightsToTellChance ? ", too few to tell the chance" : "")}: {string.Join(", ", said.Select(l => $"'{l.Key}'"))}");
        }
        if (Answers.Count > 0)
            notes.Add("Left out, said right after the player chose an option of the gossip, clicked it or used an item on it: " +
                $"{string.Join(", ", Answers.Select(text => $"'{text}'"))}. An event of the gossip option, of the click or of the spell says it");
        if (KilledAtOnce > 0)
            notes.Add($"It was killed at once {KilledAtOnce} times, so these lines can also be the ones of its death, more creatures speak at the beginning of the fight: " +
                $"{string.Join(", ", SaidWhenKilledAtOnce.Select(text => $"'{text}'"))}");
        if (Fled > 0)
        {
            // the health it had was just below the limit
            var health = FleeHealth > 0 ? Math.Max(DefaultFleeHealth, Amounts.RoundPercentUp(FleeHealth)) : DefaultFleeHealth;
            result.Add(new CombatLine(CombatCast.LowHealth, 100, health, new SceneStep { Kind = SceneStepKind.Talk, Entry = entry, Time = 0, TargetsSelf = true }));
            notes.Add($"Ran for help {Fled} times");
        }
        return result;
    }
}
