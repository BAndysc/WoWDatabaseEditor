using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Creatures without a script which cast something when the player takes their quest, selects their option or uses an object: scenes without a word.</summary>
internal sealed class SilentAnswerReader(ICachedDatabaseProvider database, IDbcSpellService spells, IQuestSpellProvider? questSpells)
{
    /// <summary>What somebody else does is only a cause when it is seen more than once: the player does something all the time.</summary>
    private const int FewestOfOthers = 2;
    /// <summary>What was seen only once has to come so soon. (Later it can wait, e.g. until an object is open.)</summary>
    private const int AtOnceMs = 1000;

    private static readonly SniffEventType[] Casts = [SniffEventType.SpellCast];

    public async Task<List<SniffCandidate>> Find(SniffExtractionContext context, CancellationToken token)
    {
        var result = new List<SniffCandidate>();
        foreach (var group in context.Creatures.GroupBy(c => c.Entry))
        {
            token.ThrowIfCancellationRequested();
            if (database.GetCachedCreatureTemplate(group.Key) is not { } template || context.ScriptsOf(template) != null || context.HasNothingToScript(group.Key) ||
                !group.Any(c => c.Sightings.Exists(s => s.Info.EventCounts.ContainsKey(SniffEventType.SpellCast))))
                continue;
            for (int i = 0; i < context.Sniffs.Count; ++i)
            {
                var causes = DeedCause.Find([context.Sniffs[i].Events], group.Key, Casts).Where(c => IsAnswer(c, group.Key)).ToList();
                causes.AddRange(DeedCause.OfOwnOptions(context.Sniffs[i].Events, group.Key, AtOnceMs).Where(own => !causes.Exists(c => c.Trigger.Deed == own.Trigger.Deed)));
                foreach (var cause in causes)
                    if (SilentAnswer.Find(context.Sniffs[i].Events, group.Key, cause.Trigger, cause.Times >= FewestOfOthers ? SceneTrigger.MaxDelay : AtOnceMs) is { } answer && await SpellsWithoutCore(context.Sniffs[i], answer, cause.Trigger) is { Count: > 0 } left)
                        result.Add(await Suggest(i, template, cause, answer, left));
                if (causes.Count > 0)
                    break;
            }
        }
        return result;
    }

    private static bool IsAnswer(DeedCause cause, uint entry) => cause.Trigger switch
    {
        { Kind: SceneTriggerKind.QuestAccept or SceneTriggerKind.QuestReward or SceneTriggerKind.GossipSelect } deed when deed.Entry == entry => true,
        { Kind: SceneTriggerKind.QuestAccept or SceneTriggerKind.QuestReward or SceneTriggerKind.GossipSelect or SceneTriggerKind.UseGameObject } or { Kind: SceneTriggerKind.UseItem, HitsMainActor: true } => cause.Times >= FewestOfOthers,
        _ => false
    };

    /// <summary>The spells which the core does not cast on its own. (A field of the quest is suggested instead when it can cast the spell.)</summary>
    private async Task<List<uint>> SpellsWithoutCore(SniffEventCollector sniff, SilentAnswer answer, SceneTrigger deed)
    {
        var left = answer.Spells.Where(s => (spells.SpellCount == 0 || spells.Exists(s)) && !spells.SetsHome(s)).ToList();
        if (questSpells == null || left.Count == 0)
            return left;
        if (deed.Kind == SceneTriggerKind.QuestAccept && AcceptSpell.Find(sniff).Any(a => a.Quest == deed.Id && a.Accept.Guid == answer.Guid))
            return [];
        if (deed.Kind == SceneTriggerKind.QuestReward)
        {
            var ofQuest = await questSpells.GetRewardSpells(deed.Id);
            left.RemoveAll(s => ofQuest.Contains(s) || ofQuest.Any(o => spells.TriggeredSpells(o).Contains(s)));
        }
        return left;
    }

    private static string Describe(DeedCause cause) => (cause.IsOfDeeds, cause.Times == cause.All) switch
    {
        (true, true) => $"Each time it was selected ({cause.All.Times()}) the cast came at once",
        (true, false) => $"The cast came at once after {cause.Times} of the {cause.All} times when it was selected",
        (false, true) => $"Every time it cast something ({cause.All.Times()}) it came after that",
        _ => $"{cause.Times} of the {cause.All} times when it cast something came after that"
    };

    private async Task<SniffCandidate> Suggest(int sniff, ICreatureTemplate template, DeedCause cause, SilentAnswer answer, IReadOnlyCollection<uint> left)
    {
        var when = await cause.Trigger.Describe(database, spells);
        return new SniffCandidate
        {
            Id = $"{SceneExtractor.KindName}:{template.Entry}:{cause.Trigger.Kind}:{cause.Trigger.Entry}:{cause.Trigger.Id}:{cause.Trigger.Option}", Kind = SceneExtractor.KindName, Entry = template.Entry, SniffGuids = [answer.Guid],
            Packets = [answer.FromPacket, answer.ToPacket],
            Scene = new SniffSceneRange(sniff, answer.FromPacket, answer.ToPacket, [answer.Guid]),
            Confidence = cause.Times > 1 && cause.Times == cause.All ? ExtractionConfidence.High : ExtractionConfidence.Medium,
            Title = $"{template.Name} ({template.Entry}): casts {left.First(ShownItems.InTitle, spells.Named)} when {when}",
            Notes = [Describe(cause)],
            Details = new { sniff, fromPacket = answer.FromPacket, toPacket = answer.ToPacket, actors = new[] { answer.Guid }, spells = left }
        };
    }
}
