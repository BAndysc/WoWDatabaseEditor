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
    /// <summary>A longer silence ends the scene.</summary>
    private const int MaxPause = 20000;
    /// <summary>What the actors do that long before the first line and after the last one belongs to the scene.</summary>
    private const int Margin = 8000;
    /// <summary>The scene goes on after the last line as long as the actors do something new, but no longer than that.</summary>
    private const int LongestEnding = 30000;
    /// <summary>What an actor did that long before the scene it does anyway.</summary>
    private const int HabitTime = 120000;
    /// <summary>A line this close to a fight or a death is the one of the fight.</summary>
    private const int CombatLineTime = 3000;
    private const float MaxDistance = 60;
    /// <summary>After such a pause other creatures which don't speak to the ones before have a talk of their own.</summary>
    private const int NewTalkPause = 12000;
    private const int MaxShownLines = 12, ShownPlays = 10, ShownTriggers = 3;
    private const int MaxActors = 8;

    private readonly ICachedDatabaseProvider database;
    private readonly IDbcSpellService spells;
    private readonly ISniffScriptUsageProvider? scriptUsage;

    public SceneExtractor(ICachedDatabaseProvider database, IDbcSpellService spells, IEnumerable<ISniffScriptUsageProvider> scriptUsage)
    {
        this.spells = spells;
        this.database = database;
        this.scriptUsage = scriptUsage.FirstOrDefault();
    }

    public const string KindName = "scene";
    public string Kind => KindName;
    public string Description => "Talks of creatures outside of combat: the packet range, the actors, what starts them and how often they are repeated, for sniff_scene_draft";

    public sealed class Scene
    {
        public required int Sniff { get; init; }
        public required List<SniffEvent> Lines { get; init; }
        public required int FromPacket { get; init; }
        public required int ToPacket { get; init; }
        public required long StartMs { get; init; }
        public SceneTrigger? Trigger { get; init; }
        /// <summary>Creatures which say nothing, but somebody speaks to them and they do something then.</summary>
        public IReadOnlyList<string> Listeners { get; init; } = [];
        /// <summary>What the others ride on, when it sets off during the scene.</summary>
        public IReadOnlyList<string> Carriers { get; init; } = [];
        /// <summary>Who comes during the scene and says nothing: a script has to summon it.</summary>
        public IReadOnlyList<string> Summons { get; init; } = [];
        /// <summary>The first speaker goes a long way with the player, null = it does not.</summary>
        public SceneEscort? Escort { get; init; }
        public List<string> Actors => [.. Lines.Select(l => l.Guid!).Distinct(), .. Listeners, .. Carriers, .. Summons];
    }

    /// <summary>An end of long.MaxValue = it did not end.</summary>
    private readonly record struct FightTime(long StartMs, long EndMs, bool IsDeath)
    {
        /// <summary>What is said then belongs to the fight, also right before and after it.</summary>
        public bool Has(long time) => time >= StartMs - CombatLineTime && (EndMs == long.MaxValue || time <= EndMs + CombatLineTime);
    }

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var scenes = new List<Scene>();
        for (int i = 0; i < context.Sniffs.Count; ++i)
        {
            var sniff = context.Sniffs[i];
            scenes.AddRange(Find(sniff.Events, sniff.Objects.Values, i, RelatedSceneFinder.Of(sniff)));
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
            await AddNotes(context, plays, notes);
            if (SceneChains.Before(plays, scenes) is { } before)
                notes.Add($"It continues the scene of the packets {before.FromPacket} - {before.ToPacket} (\"{Shorten(before.Lines[0].Text!)}\"), whose last line is {(scene.StartMs - before.Lines[^1].TimeMs).Seconds()} " +
                    "before the first one here: probably one script plays both, so draft them together with one packet range");
            if (scene.Escort is { } escort)
                notes.Add($"An escort: it goes {escort.Yards:0} yd in {(escort.EndMs - escort.StartMs).Seconds()}, and the scene ends with the last thing it does then");
            var ofServer = entries.Select(e => ServerScript.NoteOf(database.GetCachedCreatureTemplate(e))).OfType<string>().ToList();
            notes.InsertRange(0, ofServer);
            var random = entries.Select(e => new RandomSpeaker(e, OrderOf(scene, e)!)).Where(s => s.Order != null).ToList();
            // the order is the one of all plays, another one of them tells nothing new
            if (random.Count > 0 && random.Count(s => suggested.Add(s.Order)) == 0)
                continue;
            if (random.Count > 0)
                notes.Insert(0, RandomOrder.Warning);
            var doubt = random.Count > 0 ? null : SceneDoubts.Find(plays, context.Sniffs);
            if (doubt != null)
                notes.Insert(0, DraftQuestion.Of(doubt));
            else if (SceneTriggerMisses.Find(context.Sniffs[scene.Sniff].Events, [.. plays.Where(p => p.Sniff == scene.Sniff)]) is { } misses && await misses.Describe(database) is { } condition)
                notes.Insert(0, DraftQuestion.Of(condition));
            var suggestion = await Suggest(plays, entries, notes, ofServer.Count > 0, random);
            if (doubt != null)
                suggestion.Confidence = ExtractionConfidence.Low;
            result.Add(suggestion);
        }

        RandomOrder? OrderOf(Scene scene, uint entry)
        {
            if (!orders.TryGetValue((scene.Sniff, entry), out var order))
                order = orders[(scene.Sniff, entry)] = RandomOrder.Find(context.Sniffs[scene.Sniff].Events, entry);
            return order?.IsIn(scene.Lines.Where(l => l.Entry == entry).Select(l => l.Text)) == true ? order : null;
        }
    }

    private readonly record struct RandomSpeaker(uint Entry, RandomOrder Order);

    private readonly record struct LineOfCreature(uint Entry, string Text);

    /// <summary>The same lines of the same creatures are plays of one scene: a play can lack a line which was not heard.</summary>
    /// <returns>the plays of each scene, the one with the most lines first</returns>
    private static List<List<Scene>> ByScene(IEnumerable<Scene> scenes)
    {
        var groups = new List<List<Scene>>();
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
    private async Task<bool> IsScripted(SniffExtractionContext context, LineOfCreature line, TextUsages? usages) => usages != null
        ? usages.Of(line.Text) is { Scripts.Count: > 0 }
        : context.ScriptsOf(database.GetCachedCreatureTemplate(line.Entry)!) != null && (await database.GetCreatureTextsByEntryAsync(line.Entry)).Any(t => SceneText.IsSameLine(t.Text, line.Text));

    /// <summary>A speaker can be silent for a while after its spawn.</summary>
    private static string WhenBefore(Scene scene) =>
        scene.StartMs - scene.Trigger!.TimeMs is > SceneTrigger.MaxDelay and var silence ? $"{silence.Seconds()} before its first line" : "Right before it";

    /// <summary>What starts the scene, and how often.</summary>
    private async Task AddNotes(SniffExtractionContext context, IReadOnlyList<Scene> plays, List<string> notes)
    {
        var scene = plays[0];
        var triggers = plays.Where(p => p.Trigger != null).GroupBy(p => p.Trigger!.Cause).OrderByDescending(g => g.Count()).ToList();
        foreach (var trigger in triggers.Take(ShownTriggers))
        {
            // what the player did before a spawn is told only when it was the same every time
            var first = trigger.First().Trigger!;
            var isSame = trigger.All(p => p.Trigger!.Description == first.Description);
            notes.Add($"{WhenBefore(trigger.First())} ({trigger.Count()} of {plays.Count} times): {await (isSame ? first : first with { Description = first.Cause }).Describe(database, spells)}");
        }
        if (triggers.Count == 0)
            notes.Add("What starts it is not known: neither a quest, a gossip, an area trigger nor a spell of the player on the first speaker came right before it");
        if (triggers.Count == 0 && context.Sniffs[scene.Sniff].PlayerGuid is { } player
            && AuraBeforeLines.Find(context.Sniffs[scene.Sniff].Events, player.ToHexString(), [.. scene.Lines.Select(l => l.TimeMs)]) is { } aura)
            notes.Add(aura.Describe(spells));
        if (triggers.Count == 0 && context.Hits.SpellBeforeAll([.. scene.Lines.Select(l => new SeenHits.Deeds(scene.Sniff, l.Guid!, [l.TimeMs]))]) is { } hit)
            notes.Add($"Right before every line {spells.Named(hit)} hit the speaker: the event for the hit of that spell says it, rather a random line than a scene");
        if (triggers.Count > 0 && triggers[0].Count() * 2 <= plays.Count)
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
    private async Task<SniffCandidate> Suggest(IReadOnlyList<Scene> plays, IReadOnlyList<uint> entries, List<string> notes, bool hasServerScript, IReadOnlyList<RandomSpeaker> random)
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
            Confidence = hasServerScript || random.Count > 0 ? ExtractionConfidence.Medium : plays.Count > 1 || scene.Trigger != null && await scene.Trigger.IsAbout(entries, database) ? ExtractionConfidence.High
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

    /// <param name="events">of the sniff</param>
    /// <param name="objects">of the sniff</param>
    /// <param name="sniff">its index, for the result</param>
    /// <param name="related">of the sniff, null = made of the events</param>
    public static List<Scene> Find(IReadOnlyList<SniffEvent> events, IEnumerable<SniffObjectInfo> objects, int sniff, RelatedSceneFinder? related = null)
    {
        var all = objects.ToList();
        var creatures = all.Where(o => o.IsCreature).DistinctBy(o => o.Guid).ToDictionary(o => o.Guid);
        related ??= new RelatedSceneFinder(events, all, null);
        var result = new List<Scene>();
        var talks = TalksOf(events, all).SelectMany(SplitTalks).SelectMany(talk => SplitAnswers(talk, creatures)).SelectMany(SplitPlays).SelectMany(talk => SplitAtQuests(talk, events)).ToList();
        // (a companion of the player goes with it all the time)
        var escorts = SceneEscort.Of(events).Where(e => creatures.TryGetValue(e.Guid, out var walker) && !walker.SummonedByPlayer).ToList();
        foreach (var (lines, escort) in WithEscorts(talks, escorts))
            // the same line again and again is not a talk, one line is only a scene when it is clear what starts it
            if (escort != null || lines.Select(l => l.Text).Distinct().Count() >= 2 || IsOneAnswer(lines, events))
                result.Add(SceneOf(lines, events, creatures, related, sniff, escort));
        return result;
    }

    /// <summary>What is said on the way belongs to the escort, however long the creature was silent before.</summary>
    private static IEnumerable<(List<SniffEvent> Lines, SceneEscort? Escort)> WithEscorts(List<List<SniffEvent>> talks, IReadOnlyList<SceneEscort> escorts)
    {
        var ofEscort = new Dictionary<SceneEscort, List<SniffEvent>>();
        foreach (var talk in talks)
        {
            if (escorts.FirstOrDefault(e => talk.Any(l => l.Guid == e.Guid && l.Packet >= e.StartPacket && l.Packet <= e.EndPacket)) is not { } escort)
                yield return (talk, null);
            else if (ofEscort.TryGetValue(escort, out var lines))
                lines.AddRange(talk);
            else
                ofEscort[escort] = [.. talk];
        }
        foreach (var (escort, lines) in ofEscort)
            yield return ([.. lines.OrderBy(l => l.Packet)], escort);
    }

    private static Dictionary<string, List<FightTime>> FightsOf(IReadOnlyList<SniffEvent> events)
    {
        var fights = new Dictionary<string, List<FightTime>>();
        foreach (var e in events)
        {
            if (e.Guid == null || e.Type is not (SniffEventType.CombatEnter or SniffEventType.CombatExit or SniffEventType.Death))
                continue;
            if (!fights.TryGetValue(e.Guid, out var list))
                list = fights[e.Guid] = new();
            if (e.Type == SniffEventType.CombatEnter)
                list.Add(new FightTime(e.TimeMs, long.MaxValue, false));
            else if (list.Count > 0 && list[^1].EndMs == long.MaxValue)
                list[^1] = list[^1] with { EndMs = e.TimeMs, IsDeath = e.Type == SniffEventType.Death };
            else
                list.Add(new FightTime(e.TimeMs, e.TimeMs, e.Type == SniffEventType.Death));
        }
        return fights;
    }

    /// <summary>Lines said near each other without a long pause.</summary>
    private sealed class Talk(int? map)
    {
        public List<SniffEvent> Lines { get; } = [];
        /// <summary>Where the last line was said.</summary>
        public Vector3 At { get; private set; }

        public void Add(SniffEvent line, Vector3 at)
        {
            Lines.Add(line);
            At = at;
        }

        public bool IsNear(SniffEvent line, Vector3 at) => map == line.Map && (Lines.Any(l => l.Guid == line.Guid) || Vector3.Distance(At, at) < MaxDistance);
        public bool IsRecent(long timeMs) => timeMs - Lines[^1].TimeMs <= MaxPause;
    }

    /// <summary>Where a creature is, or on which way: who sets off and speaks is still near the others.</summary>
    private readonly record struct Whereabouts(Vector3 From, Vector3 To, long StartMs, uint DurationMs)
    {
        public static Whereabouts At(Vector3 place) => new(place, place, 0, 0);

        public Vector3 When(long timeMs) => timeMs - StartMs >= DurationMs ? To : Vector3.Lerp(From, To, (timeMs - StartMs) / (float)DurationMs);
    }

    /// <summary>The lines outside of fights, put together by place and time.</summary>
    private static List<List<SniffEvent>> TalksOf(IReadOnlyList<SniffEvent> events, IEnumerable<SniffObjectInfo> objects)
    {
        var fights = FightsOf(events);
        var positions = objects.Where(o => o.FirstPosition != null).GroupBy(o => o.Guid).ToDictionary(g => g.Key, g => Whereabouts.At(ToVector(g.First().FirstPosition!)));
        var open = new List<Talk>();
        var done = new List<List<SniffEvent>>();
        var gone = new HashSet<string>();
        foreach (var e in events)
        {
            if (e.Guid == null)
                continue;
            if (e is not { Type: SniffEventType.Chat, Text.Length: > 0, Entry: > 0, IsOfCreature: true } || IsOfFight(e))
            {
                if (e.Type is SniffEventType.Move or SniffEventType.Jump && e.Position is { } position)
                    positions[e.Guid] = new Whereabouts(e.From is { } start ? ToVector(start) : ToVector(position), ToVector(position), e.TimeMs, e.DurationMs ?? 0);
                else if (e.Type == SniffEventType.Despawn)
                    gone.Add(e.Guid);
                else if (e.Type is SniffEventType.Spawn or SniffEventType.InRange)
                    gone.Remove(e.Guid);
                continue;
            }
            for (int i = open.Count - 1; i >= 0; --i)
                // when all who spoke are gone, somebody new plays the next scene, or the same one again
                if (!open[i].IsRecent(e.TimeMs) || open[i].Lines.All(l => gone.Contains(l.Guid!)))
                {
                    done.Add(open[i].Lines);
                    open.RemoveAt(i);
                }
            var at = positions.GetValueOrDefault(e.Guid).When(e.TimeMs);
            if (open.Find(t => t.IsNear(e, at)) is not { } talk)
                open.Add(talk = new Talk(e.Map));
            talk.Add(e, at);
        }
        done.AddRange(open.Select(o => o.Lines));
        return done;

        bool IsOfFight(SniffEvent line) => fights.TryGetValue(line.Guid!, out var ofActor) &&
                                           ofActor.Any(f => f.Has(line.TimeMs) && !(f.EndMs <= line.TimeMs && !f.IsDeath && IsInTalk(line)));

        // it spoke before the fight, or during it to others, and goes on now
        bool IsInTalk(SniffEvent line) => open.Any(o => o.Lines[^1].Guid == line.Guid && o.IsRecent(line.TimeMs));
    }

    /// <summary>What the speakers and their listeners do around the lines, and what starts it.</summary>
    private static Scene SceneOf(List<SniffEvent> lines, IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> creatures, RelatedSceneFinder related, int sniff, SceneEscort? escort)
    {
        var actors = lines.Select(l => l.Guid!).ToHashSet();
        long start = lines[0].TimeMs, end = lines[^1].TimeMs;
        var listeners = ListenersOf(events, lines, creatures);
        actors.UnionWith(listeners);
        int from = lines[0].Packet, to = lines[^1].Packet;
        var summons = SceneSummons.Find(related, events, creatures, actors, lines[0], end + Margin);
        if (summons.Count > 0)
            from = Math.Min(from, summons[0].Packet);
        actors.UnionWith(summons.Select(s => s.Guid!));
        // events are in the order of time
        for (int i = events.FirstAt(start - Margin); i < events.Count && events[i].TimeMs <= end + Margin; ++i)
        {
            var e = events[i];
            if (e.Guid == null || !actors.Contains(e.Guid) || !IsActing(e.Type))
                continue;
            // what comes before or after another talk of theirs belongs to that one
            if (e is { Type: SniffEventType.Chat, Text.Length: > 0 } && (e.Packet < lines[0].Packet || e.Packet > lines[^1].Packet))
            {
                if (e.Packet > lines[^1].Packet)
                    break;
                from = lines[0].Packet;
                continue;
            }
            from = Math.Min(from, e.Packet);
            to = Math.Max(to, e.Packet);
        }
        to = Math.Max(to, Math.Max(EndOf(events, actors, start, end), escort?.EndPacket ?? 0));
        // it can set off without a word
        if (escort != null && FirstStepOf(escort, events) is { } setsOff && setsOff.Packet < from)
            (start, from) = (setsOff.TimeMs, setsOff.Packet);
        var trigger = SceneTrigger.Find(events, escort?.Guid ?? lines[0].Guid!, actors, start);
        // all what they do since then, e.g. the gossip flag is removed at once
        if (trigger != null)
            for (int i = events.FirstAt(trigger.TimeMs); i < events.Count && events[i].Packet < from; ++i)
                if (events[i] is { Guid: { } guid } e && actors.Contains(guid) && SceneBuilder.IsStep(e))
                    from = e.Packet;
        return new Scene
        {
            Sniff = sniff, Lines = lines, FromPacket = from, ToPacket = to, StartMs = start, Trigger = trigger, Escort = escort, Listeners = listeners, Summons = [.. summons.Select(s => s.Guid!)],
            Carriers = [.. SceneCarrier.Find(events, creatures, actors, from, to).Select(c => c.FirstMove.Guid!)]
        };
    }

    private static SniffEvent? FirstStepOf(SceneEscort escort, IReadOnlyList<SniffEvent> events)
    {
        for (int i = events.FirstAt(escort.StartMs); i < events.Count && events[i].Packet <= escort.EndPacket; ++i)
            if (events[i] is var e && e.Packet > escort.StartPacket && e.Guid == escort.Guid && SceneBuilder.IsStep(e))
                return e;
        return null;
    }

    /// <summary>The creatures which somebody speaks to, when they do more during the talk than walk. A corpse or an enemy is none.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="lines">of the talk</param>
    /// <param name="creatures">all of the sniff by the guid</param>
    private static List<string> ListenersOf(IReadOnlyList<SniffEvent> events, List<SniffEvent> lines, IReadOnlyDictionary<string, SniffObjectInfo> creatures)
    {
        var listeners = lines.Select(l => l.Target).OfType<string>().Where(t => creatures.TryGetValue(t, out var listener) && lines.All(l => l.Entry != listener.Entry)).Distinct().ToList();
        if (listeners.Count == 0)
            return listeners;
        var active = new HashSet<string>();
        for (int i = events.FirstAt(lines[0].TimeMs); i < events.Count && events[i].TimeMs <= lines[^1].TimeMs + Margin; ++i)
            if (events[i] is { Guid: { } guid } e && IsActing(e.Type) && e.Type is not (SniffEventType.Move or SniffEventType.Turn))
                active.Add(guid);
        listeners.RemoveAll(l => !active.Contains(l));
        if (listeners.Count > 0)
            foreach (var e in events)
                if (e.TimeMs > lines[^1].TimeMs)
                    break;
                else if (e.Type is SniffEventType.Death or SniffEventType.CombatEnter && e.Guid != null)
                    listeners.Remove(e.Guid);
        return listeners;
    }

    /// <returns>the packet of the last new thing which the actors do after the last line, without a longer pause</returns>
    private static int EndOf(IReadOnlyList<SniffEvent> events, IReadOnlySet<string> actors, long start, long lastLine)
    {
        var habits = new HashSet<ActorHabit<string>>();
        int i = events.FirstAt(start - HabitTime);
        for (; i < events.Count && events[i].TimeMs < start; ++i)
            if (events[i] is { Guid: { } guid } before && actors.Contains(guid) && IsActing(before.Type))
                habits.Add(ActorHabit.Of(guid, before));

        var (last, packet) = (lastLine, 0);
        for (i = events.FirstAt(lastLine); i < events.Count && events[i].TimeMs <= Math.Min(last + Margin, lastLine + LongestEnding); ++i)
        {
            if (events[i] is not { Guid: { } guid } e || !actors.Contains(guid))
                continue;
            // a fight or the next talk is something else
            if (e.Type == SniffEventType.CombatEnter || e.Type == SniffEventType.Chat && e.TimeMs > lastLine)
                break;
            if (IsActing(e.Type) && !habits.Contains(ActorHabit.Of(guid, e)))
                (last, packet) = (e.TimeMs, e.Packet);
        }
        return packet;
    }

    /// <summary>Creatures close to each other can have talks which have nothing to do with each other.</summary>
    private static IEnumerable<List<SniffEvent>> SplitTalks(List<SniffEvent> lines)
    {
        var first = 0;
        for (int i = 1; i < lines.Count; ++i)
        {
            if (lines[i].TimeMs - lines[i - 1].TimeMs < NewTalkPause)
                continue;
            var before = lines[first..i];
            var after = lines[i..];
            var speakers = before.Select(l => l.Guid).ToHashSet();
            if (after.Any(l => speakers.Contains(l.Guid) || speakers.Contains(l.Target)) || before.Any(l => l.Target != null && after.Any(a => a.Guid == l.Target)))
                continue;
            yield return before;
            first = i;
        }
        yield return lines[first..];
    }

    /// <summary>Shopkeepers next to each other, each speaks to another player: that is no talk of theirs.</summary>
    private static IEnumerable<List<SniffEvent>> SplitAnswers(List<SniffEvent> lines, IReadOnlyDictionary<string, SniffObjectInfo> creatures)
    {
        var speakers = lines.GroupBy(l => l.Guid).Select(l => l.ToList()).ToList();
        var players = speakers.Where(own => own[0].Target is { } player && !creatures.ContainsKey(player) && own.TrueForAll(l => l.Target == player)).Select(own => own[0].Target).Distinct();
        return speakers.Count > 1 && players.Count() == speakers.Count ? speakers : [lines];
    }

    /// <summary>The talk begins again with its first two lines: for the next player, or somebody came back.</summary>
    private static IEnumerable<List<SniffEvent>> SplitPlays(List<SniffEvent> lines)
    {
        var first = 0;
        for (int i = 2; i + 1 < lines.Count; ++i)
        {
            if (i - first < 2 || SceneText.Same(lines[i].Text, lines[i + 1].Text) || !IsSameLine(lines[i], lines[first]) || !IsSameLine(lines[i + 1], lines[first + 1]))
                continue;
            yield return lines[first..i];
            first = i;
        }
        yield return lines[first..];
    }

    /// <summary>Who speaks right after the player took or finished its quest does it because of that: what was said before is another scene.</summary>
    private static IEnumerable<List<SniffEvent>> SplitAtQuests(List<SniffEvent> lines, IReadOnlyList<SniffEvent> events)
    {
        var first = 0;
        for (int i = 1; i < lines.Count; ++i)
            if (IsAnswer(lines[i], events, OfQuest, lines[i - 1].TimeMs) && !IsBusyWithScene(lines[i - 1], lines[i], events))
            {
                yield return lines[first..i];
                first = i;
            }
        yield return lines[first..];
    }

    /// <summary>The player takes the next quest while the creature still casts what it began before, or still plays what it began: the line
    /// goes on with that scene.</summary>
    private static bool IsBusyWithScene(SniffEvent last, SniffEvent line, IReadOnlyList<SniffEvent> events)
    {
        uint? begun = null;
        bool hasQuest = false, isPlaying = false;
        for (int i = events.FirstAt(last.TimeMs); i < events.Count && events[i].Packet < line.Packet; ++i)
            switch (events[i])
            {
                case { Type: SniffEventType.QuestAccept or SniffEventType.QuestReward } quest when quest.TimeMs > last.TimeMs:
                    if (isPlaying)
                        return true;
                    hasQuest = true;
                    break;
                case { Type: SniffEventType.EmoteState, Id: var state } pose when pose.Guid == line.Guid && pose.Packet > last.Packet:
                    isPlaying = state > 0;
                    break;
                case { Type: SniffEventType.SpellCastStart, Spell: { } spell } start when !hasQuest && start.Guid == line.Guid && start.Packet > last.Packet:
                    begun = spell;
                    break;
                case { Type: SniffEventType.SpellCast } end when end.Guid == line.Guid && end.Spell == begun:
                    if (hasQuest)
                        return true;
                    begun = null;
                    break;
            }
        return false;
    }

    /// <summary>The creature says it every time right after the player took or finished its quest, or selected an option, and at no other time.</summary>
    private static bool IsOneAnswer(List<SniffEvent> lines, IReadOnlyList<SniffEvent> events) =>
        lines is [var line] && IsAnswer(line, events, OfQuestOrGossip) &&
        // (words which others say as well are no answer to what the player did)
        events.All(e => e.Type != SniffEventType.Chat || e.Text != line.Text || e.Entry == line.Entry && (e.Target != line.Target || IsAnswer(e, events, OfQuestOrGossip)));

    /// <summary>One of several random lines, to the same thing which the player does.</summary>
    private static bool IsOtherAnswer(Scene one, Scene other) => one.Lines is [var a] && other.Lines is [var b] && a.Entry == b.Entry && one.Trigger != null &&
        (one.Trigger.Kind, one.Trigger.Id, one.Trigger.Option) == (other.Trigger?.Kind, other.Trigger?.Id, other.Trigger?.Option);

    /// <summary>E.g. every fight in an arena is announced with the same words.</summary>
    private static bool AreOfOtherQuests(SceneTrigger? one, SceneTrigger? other) => one != null && other != null && one.Kind == other.Kind && one.Id != other.Id &&
        one.Kind is SceneTriggerKind.QuestAccept or SceneTriggerKind.QuestReward;

    private static readonly SniffEventType[] OfQuest = [SniffEventType.QuestAccept, SniffEventType.QuestReward];
    private static readonly SniffEventType[] OfQuestOrGossip = [.. OfQuest, SniffEventType.GossipSelect];

    /// <param name="line">of a creature</param>
    /// <param name="events">of the sniff</param>
    /// <param name="deeds">of the player, with the creature</param>
    /// <param name="afterMs">the player does it later than that: an answer can come one packet before the deed, at the same time</param>
    private static bool IsAnswer(SniffEvent line, IReadOnlyList<SniffEvent> events, SniffEventType[] deeds, long afterMs = long.MinValue)
    {
        for (int i = events.FirstAt(line.TimeMs - SceneTrigger.MaxDelay); i < events.Count && events[i].TimeMs <= line.TimeMs; ++i)
            if (events[i] is var deed && deed.TimeMs > afterMs && deed.Guid == line.Guid && deeds.Contains(deed.Type))
                return true;
        return false;
    }

    private static bool IsSameLine(SniffEvent a, SniffEvent b) => a.Guid == b.Guid && a.Text == b.Text;

    private static Vector3 ToVector(float[] p) => new(p[0], p[1], p[2]);

    private const int LongestTitle = 60;

    private static string Shorten(string text) => text.Length > LongestTitle ? text[..LongestTitle] + "..." : text;

    /// <summary>string.GetHashCode is different in every run.</summary>
    private static uint StableHash(string text) => text.Aggregate(2166136261, (hash, c) => (hash ^ c) * 16777619);

    private static bool IsActing(SniffEventType type) => type is SniffEventType.Chat or SniffEventType.Emote or SniffEventType.Move or SniffEventType.Turn or SniffEventType.Jump or
        SniffEventType.SpellCast or SniffEventType.SpellCastStart or SniffEventType.StandState or SniffEventType.EmoteState or SniffEventType.Despawn;
}
