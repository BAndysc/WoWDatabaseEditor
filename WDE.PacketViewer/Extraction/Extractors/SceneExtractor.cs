using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Processing.Processors.ActionReaction;
using WDE.PacketViewer.Utils;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Talks of creatures outside of combat: where they are in the sniff, who takes part and what starts them.</summary>
[AutoRegister]
[SingleInstance]
public class SceneExtractor : ISniffCandidateExtractor
{
    private const int MaxShownLines = 12, ShownPlays = 10;
    private const int MaxActors = 8;

    private readonly ICachedDatabaseProvider database;
    private readonly IDbcSpellService spells;
    private readonly ScriptedLines scriptedLines;
    private readonly SceneStartReader starts;
    private readonly SilentAnswerReader silentAnswers;
    private readonly SurrenderReader surrenders;
    private readonly DepartureReader departures;
    private readonly HitSceneReader hits;
    private readonly DeathSceneReader deaths;
    private readonly RoutineReader routines;
    private readonly ScriptTimes times;

    public SceneExtractor(ICachedDatabaseProvider database, IDbcSpellService spells, IEnumerable<ISniffScriptUsageProvider> scriptUsage, IEnumerable<ILinesOfOthersProvider> linesOfOthers,
        IEnumerable<IQuestSpellProvider> questSpells, IEnumerable<ISniffScriptReader> scripts, IEnumerable<ISniffSceneReader> sceneReaders, IEnumerable<ISniffScriptComposer> composers,
        IParameterFactory parameters, IEnumerable<IHitScriptsProvider> hitScripts)
    {
        this.spells = spells;
        this.database = database;
        starts = new SceneStartReader(database, spells);
        silentAnswers = new SilentAnswerReader(database, spells, questSpells.FirstOrDefault(), scripts.FirstOrDefault());
        surrenders = new SurrenderReader(database, new CombatObserver(database, spells), scripts.FirstOrDefault());
        departures = new DepartureReader(database, spells);
        hits = new HitSceneReader(database, spells);
        deaths = new DeathSceneReader(database);
        routines = new RoutineReader(database, spells, new EmoteNames(parameters), scripts.FirstOrDefault());
        var (scriptReader, sceneReader) = (scripts.FirstOrDefault(), sceneReaders.FirstOrDefault());
        times = new ScriptTimes(database, spells, sceneReader, scriptReader, new WaitCorrector(composers.FirstOrDefault(), sceneReader, scriptReader, new Lazy<IDbcSpellService>(spells)), hitScripts.FirstOrDefault());
        scriptedLines = new ScriptedLines(database, scriptUsage.FirstOrDefault(), linesOfOthers.FirstOrDefault());
    }

    public const string KindName = "scene";
    public string Kind => KindName;
    public string Description => "Talks of creatures outside of combat, and what they cast without a word when the player does something, who gives up in a fight, whom a spell sets off, and who runs away and is gone at the end: the packet range, the actors, what starts them and how often they are repeated, for sniff_scene_draft";

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var serverScripts = new ServerScripts(context.Sniffs, database);
        var scenes = new List<SeenScene>();
        for (int i = 0; i < context.Sniffs.Count; ++i)
        {
            var sniff = context.Sniffs[i];
            scenes.AddRange(SceneFinder.Find(sniff.Events, sniff.Objects.Values, i, RelatedSceneFinder.Of(sniff)));
        }

        var known = await scriptedLines.Find(scenes.SelectMany(s => s.Lines).Select(l => new LineOfCreature(l.Entry!.Value, l.Text!)).ToHashSet());
        var partners = new TalkPartners(context.Sniffs, [], _ => null);
        var orders = new Dictionary<(int Sniff, uint Entry), RandomOrder?>();
        OldQuestEvents? oldQuests = null;
        var suggested = new HashSet<RandomOrder>(ReferenceEqualityComparer.Instance);
        foreach (var plays in ByScene(scenes))
        {
            token.ThrowIfCancellationRequested();
            var scene = plays[0];
            var entries = scene.Lines.Select(l => l.Entry!.Value).Distinct().ToList();
            if (context.OnlyEntry is { } only && !entries.Contains(only) || entries.Any(e => database.GetCachedCreatureTemplate(e) == null))
                continue;

            var lines = scene.Lines.Select(l => new LineOfCreature(l.Entry!.Value, l.Text!)).Distinct().ToList();
            var ofOldQuest = await OldQuestOf(scene);
            var missing = lines.Where(l => ofOldQuest?.Entry == l.Entry || !known.Contains(l)).Select(l => $"\"{SceneText.Shorten(l.Text)}\"").ToList();
            var wrongTimes = missing.Count == 0 ? await times.Find(context.Sniffs, plays) : null;
            if (missing.Count == 0 && wrongTimes == null && !context.IncludeExisting)
                continue;

            var notes = new List<string>();
            if (ofOldQuest is { } speaker)
                notes.Add($"{database.GetCachedCreatureTemplate(speaker.Entry)?.Name} ({speaker.Entry}) has a script, but that one waits until a player {speaker.Event.Moment}, and {speaker.Event.Why}: it never runs. " +
                          (lines.TrueForAll(known.Contains) ? $"All its lines are in the scripts already: only the event has to change, to {(scene.Trigger!.Kind == SceneTriggerKind.QuestAccept ? "the accept" : "the reward")} of quest {scene.Trigger.Id}" : "The draft keeps the old events, remove them"));
            else if (wrongTimes == null && lines.Count - missing.Count is > 0 and var scripted)
                notes.Add($"{scripted} of {lines.Count} lines are scripted already" + (missing.Count is > 0 and <= ShownItems.InNote ? $", not {string.Join(", ", missing)}" : ""));
            var start = starts.Of(context, plays, scenes);
            await starts.AddNotes(context, plays, start, notes);
            AddPlays(context, plays, notes);
            if (start.Arrival == null && SceneChains.Before(plays, scenes) is { } before)
                notes.Add($"It continues the scene of the packets {before.FromPacket} - {before.ToPacket} (\"{SceneText.Shorten(before.Lines[0].Text!)}\"), whose last line is {(scene.StartMs - before.Lines[^1].TimeMs).Seconds()} " +
                    "before the first one here: probably one script plays both, so draft them together with one packet range");
            if (scene.Escort is { } escort)
                notes.Add($"An escort: it goes {escort.Yards:0} yd in {(escort.EndMs - escort.StartMs).Seconds()}, and the scene ends with the last thing it does then");
            var ofServer = entries.Select(e => serverScripts.NoteOf(e)).OfType<string>().ToList();
            notes.InsertRange(0, ofServer);
            if (wrongTimes is { } wrong)
                notes.InsertRange(0, [wrong.ToString(), .. wrong.Changes]);
            // (the draft of the creature has them)
            if (SceneDoubts.AreAnswers(scene, context.HitLines) || SceneDoubts.IsAnswerToDeath(scene, context.DeathAnswers))
                continue;
            var random = entries.Select(e => new RandomSpeaker(e, OrderOf(scene, e)!)).Where(s => s.Order != null).ToList();
            // the order is the one of all plays, another one of them tells nothing new
            if (random.Count > 0 && random.Count(s => suggested.Add(s.Order)) == 0)
                continue;
            if (random.Count > 0)
                notes.Insert(0, RandomOrder.Warning);
            var doubt = random.Count > 0 ? null : SceneDoubts.Find(plays, context.Sniffs);
            if ((doubt ?? await QuestionOf(context, plays, start.Arrival)) is { } question)
                notes.Insert(0, DraftQuestion.Of(question));
            var suggestion = await Suggest(plays, entries, notes, ofServer.Count > 0 ? "has a script of the server, " : wrongTimes != null ? "is scripted with other times, " : "", random, partners);
            if (doubt != null)
                suggestion.Confidence = ExtractionConfidence.Low;
            result.Add(suggestion);
        }
        result.AddRange(await silentAnswers.Find(context, token));
        result.AddRange(await surrenders.Find(context, scenes, token));
        result.AddRange(departures.Find(context, scenes, token));
        result.AddRange(await routines.Find(context, scenes, token));
        result.AddRange(await hits.Find(context, token));
        result.AddRange(deaths.Find(context, token));

        // the script which seems to say the lines waits for another quest than the one of the player
        async Task<SpeakerOfOldQuest?> OldQuestOf(SeenScene scene)
        {
            if (scene.Trigger is not { Kind: SceneTriggerKind.QuestAccept or SceneTriggerKind.QuestReward, Entry: { } entry, IsGameObject: false } trigger || (oldQuests ??= await OldQuestEvents.Load(database)) is not { } quests)
                return null;
            var type = trigger.Kind == SceneTriggerKind.QuestAccept ? SmartEventType.AcceptedQuest : SmartEventType.RewardQuest;
            return (await quests.Of(entry)) is { Count: > 0 } old && !await quests.WaitsFor(entry, type, trigger.Id) ? new SpeakerOfOldQuest(entry, old[0]) : null;
        }

        RandomOrder? OrderOf(SeenScene scene, uint entry)
        {
            if (!orders.TryGetValue((scene.Sniff, entry), out var order))
                order = orders[(scene.Sniff, entry)] = RandomOrder.Find(context.Sniffs[scene.Sniff].Events, entry);
            return order?.IsIn(scene.Lines.Where(l => l.Entry == entry).Select(l => l.Text)) == true ? order : null;
        }
    }

    private readonly record struct SpeakerOfOldQuest(uint Entry, OldQuestEvent Event);

    private readonly record struct RandomSpeaker(uint Entry, RandomOrder Order);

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

    /// <summary>What to decide about the start of the scene, null = nothing.</summary>
    private async Task<string?> QuestionOf(SniffExtractionContext context, IReadOnlyList<SeenScene> plays, SceneChains.Arrival? arrival)
    {
        var scene = plays[0];
        if (arrival is { } came)
            return starts.Describe(came, scene);
        return SceneTriggerMisses.Find(context.Sniffs[scene.Sniff].Events, [.. plays.Where(p => p.Sniff == scene.Sniff)]) is { } misses ? await misses.Describe(database) : null;
    }

    /// <summary>How often it was seen, and where.</summary>
    private static void AddPlays(SniffExtractionContext context, IReadOnlyList<SeenScene> plays, List<string> notes)
    {
        var scene = plays[0];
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
    /// <param name="known">what plays the scene already, for the title. Empty = nothing</param>
    /// <param name="random">the ones whose lines come in another order every time</param>
    /// <param name="partners">who answers the speakers without a word</param>
    private async Task<SniffCandidate> Suggest(IReadOnlyList<SeenScene> plays, IReadOnlyList<uint> entries, List<string> notes, string known, IReadOnlyList<RandomSpeaker> random, TalkPartners partners)
    {
        var scene = plays[0];
        var firstLine = scene.Lines[0].Text!;
        var silent = scene.Lines.Select(l => l.Guid!).Distinct().SelectMany(speaker => partners.WhoAnswers(scene.Sniff, speaker)).Where(partner => !scene.Actors.Contains(partner.Guid)).Distinct().ToList();
        var actors = scene.Actors.Concat(silent.Select(partner => partner.Guid)).Take(MaxActors).ToList();
        var to = Math.Max(scene.ToPacket, partners.LastAnswer(scene.Sniff, silent, scene.Lines[^1].TimeMs) ?? 0);
        if (silent.Count > 0)
            notes.Add($"{string.Join(", ", silent.Select(partner => $"{database.GetCachedCreatureTemplate(partner.Entry)?.Name} ({partner.Entry})").Distinct())} answers the lines only by gestures, always the same time after them: an actor, too");
        var names = entries.First(ShownItems.InTitle, e => $"{database.GetCachedCreatureTemplate(e)?.Name} ({e})");
        return new SniffCandidate
        {
            Id = $"scene:{entries[0]}:{StableHash(string.Join('\n', scene.Lines.Select(l => l.Text).Distinct())):x}", Kind = Kind, Entry = entries[0], Notes = notes, SniffGuids = actors,
            Packets = [scene.FromPacket, to],
            Scene = new SniffSceneRange(scene.Sniff, scene.FromPacket, to, actors) { StartedAtMs = scene.Trigger?.TimeMs },
            Confidence = known.Length > 0 || random.Count > 0 || SceneStartReader.IsByChance(plays) ? ExtractionConfidence.Medium : plays.Count > 1 || scene.Trigger != null && await scene.Trigger.IsAbout(entries, database) ? ExtractionConfidence.High
                : entries.Count > 1 || scene.Trigger != null ? ExtractionConfidence.Medium : ExtractionConfidence.Low,
            Title = $"{names}: {known}{(scene.Escort is { } way ? $"escort of {way.Yards:0} yd, " : "")}{scene.Lines.Count} line{(scene.Lines.Count == 1 ? "" : "s")}{(random.Count > 0 ? " in random order" : "")}, \"{SceneText.Shorten(firstLine)}\"",
            Summary = random.Count > 0 ? [.. random.SelectMany(DescribeOrder)] : [.. scene.Lines.Select(l => $"{TimeSpan.FromMilliseconds(l.TimeMs - scene.StartMs):m\\:ss}  {database.GetCachedCreatureTemplate(l.Entry!.Value)?.Name}: {l.Text}")],
            Details = new
            {
                randomOrder = random.Count > 0 ? random : null, sniff = scene.Sniff, fromPacket = scene.FromPacket, toPacket = to, actors,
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

    /// <summary>string.GetHashCode is different in every run.</summary>
    private static uint StableHash(string text) => text.Aggregate(2166136261, (hash, c) => (hash ^ c) * 16777619);
}
