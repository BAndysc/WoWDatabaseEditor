using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Creatures without a script which cast something when the player takes their quest, selects their option or uses an object: scenes without a word.
/// Who becomes another creature then can have a script already, when that one doesn't do it.</summary>
internal sealed class SilentAnswerReader(ICachedDatabaseProvider database, IDbcSpellService spells, IQuestSpellProvider? questSpells, ISniffScriptReader? scripts)
{
    /// <summary>What somebody else does is only a cause when it is seen more than once: the player does something all the time.</summary>
    private const int FewestOfOthers = 2;
    /// <summary>What was seen only once has to come so soon. (Later it can wait, e.g. until an object is open.)</summary>
    private const int AtOnceMs = 1000;

    private static readonly SniffEventType[] Casts = [SniffEventType.SpellCast], Changes = [SniffEventType.EntryChanged];

    public async Task<List<SniffCandidate>> Find(SniffExtractionContext context, CancellationToken token)
    {
        var result = new List<SniffCandidate>();
        foreach (var group in context.Creatures.GroupBy(c => c.Entry))
        {
            token.ThrowIfCancellationRequested();
            if (database.GetCachedCreatureTemplate(group.Key) is not { } template || context.HasNothingToScript(group.Key))
                continue;
            var existing = context.ScriptsOf(template);
            var found = existing == null && Does(SniffEventType.SpellCast) ? await FindAnswers(context, template, Casts, existing) : [];
            // (it can cast before it changes, and that has another reason)
            if (found.Count == 0 && Does(SniffEventType.EntryChanged) && (existing == null || !await ChangesByScript(template)))
                found = await FindAnswers(context, template, Changes, existing);
            result.AddRange(found);

            bool Does(SniffEventType type) => group.Any(c => c.Sightings.Exists(s => s.Info.EventCounts.ContainsKey(type)));
        }
        return result;
    }

    /// <summary>Of the first sniff which shows a cause.</summary>
    private async Task<List<SniffCandidate>> FindAnswers(SniffExtractionContext context, ICreatureTemplate template, SniffEventType[] types, string? existing)
    {
        var result = new List<SniffCandidate>();
        for (int i = 0; i < context.Sniffs.Count; ++i)
        {
            var (sniff, entry) = (context.Sniffs[i], template.Entry);
            var causes = DeedCause.Find([sniff.EventsOf(entry)], types).Where(c => IsAnswer(c, entry, types == Changes)).ToList();
            if (existing == null)
            {
                causes.AddRange(DeedCause.OfOwnOptions(sniff.EventsOf(entry), AtOnceMs).Where(own => !causes.Exists(c => c.Trigger.Deed == own.Trigger.Deed)));
                causes.AddRange(DeedCause.OfCreditedHits(sniff.EventsOf(entry), new HashSet<uint> { entry, template.KillCredit1, template.KillCredit2 })
                    .Where(c => c.Times >= FewestOfOthers && !causes.Exists(known => known.Trigger.Deed == c.Trigger.Deed)));
            }
            // (the spell which the click casts is the same deed)
            if (causes.Exists(c => c.Trigger.Kind == SceneTriggerKind.SpellClick && c.Trigger.Entry == entry))
                causes.RemoveAll(c => c.Trigger is { Kind: SceneTriggerKind.UseItem, HitsMainActor: true } && IsOfClick(sniff.Events, entry, c.Trigger.Id));
            foreach (var cause in causes)
                if (SilentAnswer.Find(sniff.Events, entry, cause.Trigger, cause.Times >= FewestOfOthers ? SceneTrigger.MaxDelay : AtOnceMs) is { } answer
                    && await SpellsWithoutCore(sniff, answer, cause.Trigger) is var left && (left.Count > 0 || answer.Becomes != null))
                    result.Add(await Suggest(i, template, cause, answer, left, existing));
            if (causes.Count > 0)
                break;
        }
        return result;
    }

    /// <summary>In percent of the hits.</summary>
    private const int MostlyClicked = 75;

    /// <summary>The spell hits the creature right after the player clicked it.</summary>
    internal static bool IsOfClick(IReadOnlyList<SniffEvent> events, uint entry, uint spell)
    {
        var (all, clicked) = (0, 0);
        SniffEvent? click = null;
        foreach (var e in events)
            if (e.Type == SniffEventType.PlayerSpellClick && e.Entry == entry)
                click = e;
            else if (e.Type == SniffEventType.SpellCast && e.Spell == spell && SceneTrigger.IsSpellOfPlayer(e))
            {
                ++all;
                if (click is { Guid: { } guid } && e.TimeMs - click.TimeMs <= AtOnceMs && e.IsOn(guid))
                    ++clicked;
            }
        return clicked > 0 && Amounts.IsAtLeast(clicked, all, MostlyClicked);
    }

    /// <returns>true also when nobody knows it</returns>
    private async Task<bool> ChangesByScript(ICreatureTemplate template) => scripts == null || !string.IsNullOrEmpty(template.ScriptName)
        || (await scripts.ReadCreature(template.Entry, template.Entry, ScriptDrafts.None)).Becomes.Count > 0;

    /// <param name="cause">what the player did</param>
    /// <param name="entry">of the creature</param>
    /// <param name="isChange">it becomes another creature: that is so rare that once is enough</param>
    private static bool IsAnswer(DeedCause cause, uint entry, bool isChange) => cause.Trigger switch
    {
        { Kind: SceneTriggerKind.QuestAccept or SceneTriggerKind.QuestReward or SceneTriggerKind.GossipSelect or SceneTriggerKind.SpellClick } deed when deed.Entry == entry => true,
        { Kind: SceneTriggerKind.QuestAccept or SceneTriggerKind.QuestReward or SceneTriggerKind.GossipSelect or SceneTriggerKind.UseGameObject } or { Kind: SceneTriggerKind.UseItem, HitsMainActor: true } =>
            cause.Times >= FewestOfOthers || isChange && cause.Trigger.DelayMs <= AtOnceMs,
        _ => false
    };

    /// <summary>The spells which the core does not cast on its own. (A field of the quest is suggested instead when it can cast the spell.)</summary>
    private async Task<List<uint>> SpellsWithoutCore(SniffEventCollector sniff, SilentAnswer answer, SceneTrigger deed)
    {
        var left = answer.Spells.Where(s => (spells.SpellCount == 0 || spells.Exists(s)) && !spells.SetsHome(s)).ToList();
        if (questSpells == null || left.Count == 0)
            return left;
        if (deed.Kind == SceneTriggerKind.QuestAccept && AcceptSpell.Find(sniff).Any(a => !a.IsByPlayer && a.Quest == deed.Id && a.Accept.Guid == answer.Guid))
            return [];
        if (deed.Kind == SceneTriggerKind.QuestReward)
        {
            var ofQuest = await questSpells.GetRewardSpells(deed.Id);
            left.RemoveAll(s => ofQuest.Contains(s) || ofQuest.Any(o => spells.TriggeredSpells(o).Contains(s)));
        }
        return left;
    }

    /// <param name="cause">of what it does</param>
    /// <param name="did">what it is</param>
    private static string Describe(DeedCause cause, string did) => (cause.IsOfDeeds, cause.Times == cause.All) switch
    {
        (true, true) => $"Each time it was selected ({cause.All.Times()}) the cast came at once",
        (true, false) => $"The cast came at once after {cause.Times} of the {cause.All} times when it was selected",
        (false, true) => $"Every time it {did} ({cause.All.Times()}) it came after that",
        _ => $"{cause.Times} of the {cause.All} times when it {did} came after that"
    };

    private async Task<SniffCandidate> Suggest(int sniff, ICreatureTemplate template, DeedCause cause, SilentAnswer answer, IReadOnlyCollection<uint> left, string? existing)
    {
        var when = await cause.Trigger.Describe(database, spells);
        var notes = new List<string> { Describe(cause, answer.Becomes != null ? "changed" : "cast something") };
        var does = left.Count > 0 ? $"casts {left.First(ShownItems.InTitle, spells.Named)}" : "";
        if (answer.Becomes is { } entry)
        {
            var other = $"{database.GetCachedCreatureTemplate(entry)?.Name ?? "creature"} ({entry})";
            does = $"becomes {other}{(does.Length > 0 ? $" and {does}" : "")}";
            notes.Add($"From then on it is {other}, with its name, look, faction and flags: a quest which wants that one counts its death. It is 'update template' in the script, no KillCredit");
        }
        if (existing != null)
            notes.Add($"The creature has a script already ({existing}), but that one does not do it. The draft of the scene keeps what is there");
        return new SniffCandidate
        {
            Id = $"{SceneExtractor.KindName}:{template.Entry}:{cause.Trigger.Kind}:{cause.Trigger.Entry}:{cause.Trigger.Id}:{cause.Trigger.Option}", Kind = SceneExtractor.KindName, Entry = template.Entry, SniffGuids = [answer.Guid],
            Packets = [answer.FromPacket, answer.ToPacket],
            Scene = new SniffSceneRange(sniff, answer.FromPacket, answer.ToPacket, [answer.Guid]),
            Confidence = cause.Times > 1 && cause.Times == cause.All ? ExtractionConfidence.High : ExtractionConfidence.Medium,
            Title = $"{template.Name} ({template.Entry}): {does} when {when}",
            Notes = notes,
            Details = new { sniff, fromPacket = answer.FromPacket, toPacket = answer.ToPacket, actors = new[] { answer.Guid }, spells = left, becomes = answer.Becomes }
        };
    }
}
