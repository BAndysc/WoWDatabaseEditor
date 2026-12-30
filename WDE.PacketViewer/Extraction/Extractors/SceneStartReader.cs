using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>What starts a scene besides the deed of the player which its plays know themselves.</summary>
/// <param name="Signal">the spell which hits an actor when it begins</param>
/// <param name="Arrival">the walk of an actor of another scene which ends when it begins</param>
internal readonly record struct SceneStart(SeenHits.Signal? Signal, SceneChains.Arrival? Arrival);

/// <summary>Finds what starts a scene, and tells it to the reader.</summary>
internal sealed class SceneStartReader(ICachedDatabaseProvider database, IDbcSpellService spells)
{
    private const int ShownTriggers = 3;

    /// <param name="context">the sniffs</param>
    /// <param name="plays">of the scene</param>
    /// <param name="scenes">all of them</param>
    public SceneStart Of(SniffExtractionContext context, IReadOnlyList<SeenScene> plays, IReadOnlyList<SeenScene> scenes)
    {
        // a signal is surer than a walk which ends at that time
        var signal = SignalOf(context, plays);
        return new SceneStart(signal, signal == null ? SceneChains.ArrivalFrom(plays, scenes, context.Sniffs[plays[0].Sniff].Events) : null);
    }

    /// <summary>What starts the scene, and how often.</summary>
    public async Task AddNotes(SniffExtractionContext context, IReadOnlyList<SeenScene> plays, SceneStart start, List<string> notes)
    {
        var scene = plays[0];
        var triggers = TriggersOf(plays);
        foreach (var trigger in triggers.Take(ShownTriggers))
        {
            // what the player did before a spawn is told only when it was the same every time
            var first = trigger.First().Trigger!;
            var isSame = trigger.All(p => p.Trigger!.Description == first.Description);
            notes.Add($"{WhenBefore(trigger.First())} ({trigger.Count()} of {plays.Count} times): {await (isSame ? first : first with { Description = first.Cause }).Describe(database, spells)}" +
                (first.Kind == SceneTriggerKind.GossipSelect && trigger.Select(p => p.Trigger!.Id).Distinct().ToList() is { Count: > 1 } menus ? $" (the same option was in the menus {string.Join(", ", menus.Order())})" : ""));
        }
        if (triggers.Count == 0 && start.Signal == null)
            notes.Add(CreditAtStart.Find(context.Sniffs[scene.Sniff].Events, scene.StartMs) is { } credit ? await credit.Describe(database)
                : "What starts it is not known: neither a quest, a gossip, an area trigger nor a spell of the player on the first speaker came right before it");
        if (triggers.Count == 0 && context.Sniffs[scene.Sniff].PlayerGuid is { } player
            && AuraBeforeLines.Find(context.Sniffs[scene.Sniff].Events, player.ToHexString(), [.. scene.Lines.Select(l => l.TimeMs)]) is { } aura)
            notes.Add(aura.Describe(spells));
        if ((triggers.Count == 0 || SceneDoubts.IsOfOneEntry(scene) && scene.Lines.Select(l => l.Guid).Distinct().Count() > 1) && context.Hits.SpellBeforeAll([.. scene.Lines.Select(l => new SeenHits.Deeds(scene.Sniff, l.Guid!, [l.TimeMs]))]) is { } hit)
            notes.Add($"Right before every line {spells.Named(hit)} hit the speaker: the event for the hit of that spell says it, rather a random line than a scene");
        if (IsByChance(plays))
            notes.Add("It is played without that as well: probably that was only chance, and a timer or something else starts it");
        if (start.Signal is { } signal)
            notes.Add(Describe(context, signal, scene));
    }

    public string Describe(SceneChains.Arrival arrival, SeenScene scene)
    {
        var (from, walk) = arrival;
        return $"{database.GetCachedCreatureTemplate(walk.Entry ?? 0)?.Name} ({walk.Entry}) comes from the scene of the packets {from.FromPacket} - {from.ToPacket} (\"{SceneText.Shorten(from.Lines[0].Text!)}\"), walks {((long)walk.DurationMs!).Seconds()} (packet {walk.Packet}) " +
            $"and arrives when this one begins: rather the end of that way starts it{(scene.Trigger is { Kind: SceneTriggerKind.AreaTrigger } ? ", and the player crossed the area trigger by chance" : "")}. Draft both together with one packet range";
    }

    private string Describe(SniffExtractionContext context, SeenHits.Signal signal, SeenScene scene)
    {
        var entry = context.Sniffs[scene.Sniff].EventsByGuid[signal.Guid].FirstOrDefault(e => e.IsOfCreature)?.Entry ?? 0;
        return $"In the moment of the first line {spells.Named(signal.Spell)} hits {database.GetCachedCreatureTemplate(entry)?.Name} ({entry}) (packet {signal.Packet}), and that spell does nothing without a script: " +
            (scene.Trigger == null ? "an event of that hit starts it" : "rather an event of that hit starts it, and what was seen before it only leads to that spell");
    }

    /// <returns>the spell which begins all plays, null = there is none</returns>
    private SeenHits.Signal? SignalOf(SniffExtractionContext context, IReadOnlyList<SeenScene> plays)
    {
        SeenHits.Signal? first = null;
        foreach (var play in plays)
        {
            if (play.Trigger is { HitsMainActor: true } || context.Hits.SignalAt(play.Sniff, play.Actors, play.StartMs, spells) is not { } signal || first is { } known && known.Spell != signal.Spell)
                return null;
            first ??= signal;
        }
        return first;
    }

    /// <summary>A speaker can be silent for a while after its spawn.</summary>
    private static string WhenBefore(SeenScene scene) =>
        scene.StartMs - scene.Trigger!.TimeMs is > SceneTrigger.MaxDelay and var silence ? $"{silence.Seconds()} before its first line" : "Right before it";

    /// <summary>What was seen right before the plays, the most frequent one first.</summary>
    private static List<IGrouping<string, SeenScene>> TriggersOf(IReadOnlyList<SeenScene> plays) =>
        [.. plays.Where(p => p.Trigger != null).GroupBy(p => p.Trigger!.Deed).OrderByDescending(g => g.Count())];

    /// <summary>It is played as often without what was seen before it.</summary>
    public static bool IsByChance(IReadOnlyList<SeenScene> plays) => TriggersOf(plays) is [var most, ..] && most.Count() * 2 <= plays.Count;
}
