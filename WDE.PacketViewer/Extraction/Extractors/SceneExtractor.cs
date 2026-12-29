using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Processing.Processors.ActionReaction;
using WDE.PacketViewer.Utils;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Talks of creatures outside of combat: where they are in the sniff, who takes part and what starts them.</summary>
[AutoRegister]
[SingleInstance]
public class SceneExtractor : ISniffCandidateExtractor
{
    private const int MaxShownLines = 12, ShownPlays = 10, ShownTriggers = 3;
    private const int MaxActors = 8;

    private readonly ICachedDatabaseProvider database;
    private readonly IDbcSpellService spells;
    private readonly ISniffScriptUsageProvider? scriptUsage;
    private readonly ILinesOfOthersProvider? linesOfOthers;

    public SceneExtractor(ICachedDatabaseProvider database, IDbcSpellService spells, IEnumerable<ISniffScriptUsageProvider> scriptUsage, IEnumerable<ILinesOfOthersProvider> linesOfOthers)
    {
        this.spells = spells;
        this.database = database;
        this.scriptUsage = scriptUsage.FirstOrDefault();
        this.linesOfOthers = linesOfOthers.FirstOrDefault();
    }

    public const string KindName = "scene";
    public string Kind => KindName;
    public string Description => "Talks of creatures outside of combat: the packet range, the actors, what starts them and how often they are repeated, for sniff_scene_draft";

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var scenes = new List<SeenScene>();
        for (int i = 0; i < context.Sniffs.Count; ++i)
        {
            var sniff = context.Sniffs[i];
            scenes.AddRange(SceneFinder.Find(sniff.Events, sniff.Objects.Values, i, RelatedSceneFinder.Of(sniff)));
        }

        var usages = scriptUsage == null ? null : await scriptUsage.FindTexts(scenes.SelectMany(s => s.Lines).Select(l => l.Text!).Distinct().ToList());
        var orders = new Dictionary<(int Sniff, uint Entry), RandomOrder?>();
        var suggested = new HashSet<RandomOrder>(ReferenceEqualityComparer.Instance);
        foreach (var plays in ByScene(scenes))
        {
            token.ThrowIfCancellationRequested();
            var scene = plays[0];
            var entries = scene.Lines.Select(l => l.Entry!.Value).Distinct().ToList();
            if (context.OnlyEntry is { } only && !entries.Contains(only) || entries.Any(e => database.GetCachedCreatureTemplate(e) == null))
                continue;

            var lines = scene.Lines.Select(l => new LineOfCreature(l.Entry!.Value, l.Text!)).Distinct().ToList();
            var missing = new List<string>();
            foreach (var line in lines)
                if (!await IsScripted(context, line, usages))
                    missing.Add($"\"{Shorten(line.Text)}\"");
            var scripted = lines.Count - missing.Count;
            if (missing.Count == 0 && !context.IncludeExisting)
                continue;

            var notes = new List<string>();
            if (scripted > 0)
                notes.Add($"{scripted} of {lines.Count} lines are scripted already" + (missing.Count is > 0 and <= ShownItems.InNote ? $", not {string.Join(", ", missing)}" : ""));
            var signal = SignalOf(context, plays);
            await AddNotes(context, plays, notes, signal != null);
            if (signal is { } hit)
                notes.Add(Describe(context, hit, scene));
            var arrival = signal == null ? SceneChains.ArrivalFrom(plays, scenes, context.Sniffs[scene.Sniff].Events) : null;
            if (arrival == null && SceneChains.Before(plays, scenes) is { } before)
                notes.Add($"It continues the scene of the packets {before.FromPacket} - {before.ToPacket} (\"{Shorten(before.Lines[0].Text!)}\"), whose last line is {(scene.StartMs - before.Lines[^1].TimeMs).Seconds()} " +
                    "before the first one here: probably one script plays both, so draft them together with one packet range");
            if (scene.Escort is { } escort)
                notes.Add($"An escort: it goes {escort.Yards:0} yd in {(escort.EndMs - escort.StartMs).Seconds()}, and the scene ends with the last thing it does then");
            var ofServer = entries.Select(e => ServerScript.NoteOf(database.GetCachedCreatureTemplate(e))).OfType<string>().ToList();
            notes.InsertRange(0, ofServer);
            // (the draft of the creature has them)
            if (SceneDoubts.AreAnswers(scene, context.HitLines))
                continue;
            var random = entries.Select(e => new RandomSpeaker(e, OrderOf(scene, e)!)).Where(s => s.Order != null).ToList();
            // the order is the one of all plays, another one of them tells nothing new
            if (random.Count > 0 && random.Count(s => suggested.Add(s.Order)) == 0)
                continue;
            if (random.Count > 0)
                notes.Insert(0, RandomOrder.Warning);
            var doubt = random.Count > 0 ? null : SceneDoubts.Find(plays, context.Sniffs);
            if (doubt != null)
                notes.Insert(0, DraftQuestion.Of(doubt));
            else if (arrival is { } came)
                notes.Insert(0, DraftQuestion.Of(Describe(came, scene)));
            else if (SceneTriggerMisses.Find(context.Sniffs[scene.Sniff].Events, [.. plays.Where(p => p.Sniff == scene.Sniff)]) is { } misses && await misses.Describe(database) is { } condition)
                notes.Insert(0, DraftQuestion.Of(condition));
            var suggestion = await Suggest(plays, entries, notes, ofServer.Count > 0, random);
            if (doubt != null)
                suggestion.Confidence = ExtractionConfidence.Low;
            result.Add(suggestion);
        }

        RandomOrder? OrderOf(SeenScene scene, uint entry)
        {
            if (!orders.TryGetValue((scene.Sniff, entry), out var order))
                order = orders[(scene.Sniff, entry)] = RandomOrder.Find(context.Sniffs[scene.Sniff].Events, entry);
            return order?.IsIn(scene.Lines.Where(l => l.Entry == entry).Select(l => l.Text)) == true ? order : null;
        }
    }

    private string Describe(SceneChains.Arrival arrival, SeenScene scene)
    {
        var (from, walk) = arrival;
        return $"{database.GetCachedCreatureTemplate(walk.Entry ?? 0)?.Name} ({walk.Entry}) comes from the scene of the packets {from.FromPacket} - {from.ToPacket} (\"{Shorten(from.Lines[0].Text!)}\"), walks {((long)walk.DurationMs!).Seconds()} (packet {walk.Packet}) " +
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

    private readonly record struct RandomSpeaker(uint Entry, RandomOrder Order);

    private readonly record struct LineOfCreature(uint Entry, string Text);

    /// <summary>The same lines of the same creatures are plays of one scene: a play can lack a line which was not heard.</summary>
    /// <returns>the plays of each scene, the one with the most lines first</returns>
    private static List<List<SeenScene>> ByScene(IEnumerable<SeenScene> scenes)
    {
        var groups = new List<List<SeenScene>>();
        foreach (var scene in scenes.OrderByDescending(s => s.Lines.Count))
        {
            var said = scene.Lines.Select(l => (l.Entry, l.Text)).ToHashSet();
            if (groups.Find(g => !AreOfOtherQuests(g[0].Trigger, scene.Trigger) && g[0].Lines.Count(l => said.Contains((l.Entry, l.Text))) * 2 >= said.Count || IsOtherAnswer(g[0], scene)) is { } same)
                same.Add(scene);
            else
                groups.Add([scene]);
        }
        return groups;
    }

    /// <summary>Without usages (nothing knows which scripts say a text) the texts of the creature tell it.</summary>
    private async Task<bool> IsScripted(SniffExtractionContext context, LineOfCreature line, TextUsages? usages)
    {
        if (usages != null)
            return usages.Of(line.Text) is { Scripts.Count: > 0 };
        var groups = (await database.GetCreatureTextsByEntryAsync(line.Entry)).Where(t => SceneText.IsSameLine(t.Text, line.Text)).Select(t => (long)t.GroupId).ToHashSet();
        if (groups.Count == 0)
            return false;
        return context.ScriptsOf(database.GetCachedCreatureTemplate(line.Entry)!) != null ||
               linesOfOthers != null && (await linesOfOthers.Of(line.Entry)).Any(other => groups.Contains(other.Group));
    }

    /// <summary>A speaker can be silent for a while after its spawn.</summary>
    private static string WhenBefore(SeenScene scene) =>
        scene.StartMs - scene.Trigger!.TimeMs is > SceneTrigger.MaxDelay and var silence ? $"{silence.Seconds()} before its first line" : "Right before it";

    /// <summary>What was seen right before the plays, the most frequent one first.</summary>
    private static List<IGrouping<string, SeenScene>> TriggersOf(IReadOnlyList<SeenScene> plays) =>
        [.. plays.Where(p => p.Trigger != null).GroupBy(p => p.Trigger!.Cause).OrderByDescending(g => g.Count())];

    /// <summary>It is played as often without what was seen before it.</summary>
    private static bool IsStartedByChance(IReadOnlyList<SeenScene> plays) => TriggersOf(plays) is [var most, ..] && most.Count() * 2 <= plays.Count;

    /// <summary>What starts the scene, and how often.</summary>
    private async Task AddNotes(SniffExtractionContext context, IReadOnlyList<SeenScene> plays, List<string> notes, bool hasSignal)
    {
        var scene = plays[0];
        var triggers = TriggersOf(plays);
        foreach (var trigger in triggers.Take(ShownTriggers))
        {
            // what the player did before a spawn is told only when it was the same every time
            var first = trigger.First().Trigger!;
            var isSame = trigger.All(p => p.Trigger!.Description == first.Description);
            notes.Add($"{WhenBefore(trigger.First())} ({trigger.Count()} of {plays.Count} times): {await (isSame ? first : first with { Description = first.Cause }).Describe(database, spells)}");
        }
        if (triggers.Count == 0 && !hasSignal)
            notes.Add(CreditAtStart.Find(context.Sniffs[scene.Sniff].Events, scene.StartMs) is { } credit ? await credit.Describe(database)
                : "What starts it is not known: neither a quest, a gossip, an area trigger nor a spell of the player on the first speaker came right before it");
        if (triggers.Count == 0 && context.Sniffs[scene.Sniff].PlayerGuid is { } player
            && AuraBeforeLines.Find(context.Sniffs[scene.Sniff].Events, player.ToHexString(), [.. scene.Lines.Select(l => l.TimeMs)]) is { } aura)
            notes.Add(aura.Describe(spells));
        if ((triggers.Count == 0 || SceneDoubts.IsOfOneEntry(scene) && scene.Lines.Select(l => l.Guid).Distinct().Count() > 1) && context.Hits.SpellBeforeAll([.. scene.Lines.Select(l => new SeenHits.Deeds(scene.Sniff, l.Guid!, [l.TimeMs]))]) is { } hit)
            notes.Add($"Right before every line {spells.Named(hit)} hit the speaker: the event for the hit of that spell says it, rather a random line than a scene");
        if (IsStartedByChance(plays))
            notes.Add("It is played without that as well: probably that was only chance, and a timer or something else starts it");
        var inSniff = plays.Where(p => p.Sniff == scene.Sniff).ToList();
        // two spawns can play it, each at its own times
        var starts = inSniff.Where(p => p.Actors[0] == scene.Actors[0]).Select(p => p.StartMs).Order().ToList();
        if (inSniff.Count > 1)
            notes.Add($"Played {inSniff.Count} times in this sniff" + (starts.Count > 1 ? $", {PlayPauses.Of(scene.Actors[0], starts, context.Sniffs[scene.Sniff].Events).Describe()}" : ""));
        if (context.Sniffs.Count > 1)
            notes.Add($"It is in the sniffs: {string.Join(", ", plays.Select(p => p.Sniff).Distinct().Order())} (position in documentIndexes)");
    }

    /// <param name="plays">of the scene</param>
    /// <param name="entries">the ones who speak</param>
    /// <param name="notes">for the reader</param>
    /// <param name="hasServerScript">the server can play the scene already</param>
    /// <param name="random">the ones whose lines come in another order every time</param>
    private async Task<SniffCandidate> Suggest(IReadOnlyList<SeenScene> plays, IReadOnlyList<uint> entries, List<string> notes, bool hasServerScript, IReadOnlyList<RandomSpeaker> random)
    {
        var scene = plays[0];
        var firstLine = scene.Lines[0].Text!;
        var actors = scene.Actors.Take(MaxActors).ToList();
        var names = entries.First(ShownItems.InTitle, e => $"{database.GetCachedCreatureTemplate(e)?.Name} ({e})");
        return new SniffCandidate
        {
            Id = $"scene:{entries[0]}:{StableHash(string.Join('\n', scene.Lines.Select(l => l.Text).Distinct())):x}", Kind = Kind, Entry = entries[0], Notes = notes, SniffGuids = actors,
            Packets = [scene.FromPacket, scene.ToPacket],
            Scene = new SniffSceneRange(scene.Sniff, scene.FromPacket, scene.ToPacket, actors),
            Confidence = hasServerScript || random.Count > 0 || IsStartedByChance(plays) ? ExtractionConfidence.Medium : plays.Count > 1 || scene.Trigger != null && await scene.Trigger.IsAbout(entries, database) ? ExtractionConfidence.High
                : entries.Count > 1 || scene.Trigger != null ? ExtractionConfidence.Medium : ExtractionConfidence.Low,
            Title = $"{names}: {(hasServerScript ? "has a script of the server, " : "")}{(scene.Escort is { } way ? $"escort of {way.Yards:0} yd, " : "")}{scene.Lines.Count} line{(scene.Lines.Count == 1 ? "" : "s")}{(random.Count > 0 ? " in random order" : "")}, \"{Shorten(firstLine)}\"",
            Summary = random.Count > 0 ? [.. random.SelectMany(DescribeOrder)] : [.. scene.Lines.Select(l => $"{TimeSpan.FromMilliseconds(l.TimeMs - scene.StartMs):m\\:ss}  {database.GetCachedCreatureTemplate(l.Entry!.Value)?.Name}: {l.Text}")],
            Details = new
            {
                randomOrder = random.Count > 0 ? random : null, sniff = scene.Sniff, fromPacket = scene.FromPacket, toPacket = scene.ToPacket, actors,
                lines = scene.Lines.Take(MaxShownLines).Select(l => $"{l.TimeMs - scene.StartMs} ms {l.Entry}: {l.Text}").ToList(),
                plays = plays.Skip(1).Take(ShownPlays).Select(p => new { sniff = p.Sniff, fromPacket = p.FromPacket, toPacket = p.ToPacket }).ToList()
            }
        };
    }

    private IEnumerable<string> DescribeOrder(RandomSpeaker speaker) => speaker.Order.Describe(database, spells).Prepend($"{database.GetCachedCreatureTemplate(speaker.Entry)?.Name} ({speaker.Entry})");

    /// <summary>One of several random lines, to the same thing which the player does.</summary>
    private static bool IsOtherAnswer(SeenScene one, SeenScene other) => one.Lines is [var a] && other.Lines is [var b] && a.Entry == b.Entry && one.Trigger != null &&
        (one.Trigger.Kind, one.Trigger.Id, one.Trigger.Option) == (other.Trigger?.Kind, other.Trigger?.Id, other.Trigger?.Option);

    /// <summary>E.g. every fight in an arena is announced with the same words.</summary>
    private static bool AreOfOtherQuests(SceneTrigger? one, SceneTrigger? other) => one != null && other != null && one.Kind == other.Kind && one.Id != other.Id &&
        one.Kind is SceneTriggerKind.QuestAccept or SceneTriggerKind.QuestReward;

    private const int LongestTitle = 60;

    private static string Shorten(string text) => text.Length > LongestTitle ? text[..LongestTitle] + "..." : text;

    /// <summary>string.GetHashCode is different in every run.</summary>
    private static uint StableHash(string text) => text.Aggregate(2166136261, (hash, c) => (hash ^ c) * 16777619);
}
