using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Creatures which do something in the sniff and have no script.</summary>
[AutoRegister]
[SingleInstance]
public class CoverageExtractor : ISniffCandidateExtractor
{
    private static readonly SniffEventType[] Interesting =
    [
        SniffEventType.Chat, SniffEventType.SpellCast, SniffEventType.Emote, SniffEventType.AnimKitOneshot,
        SniffEventType.AnimKitSet, SniffEventType.ObjectSound, SniffEventType.Jump, SniffEventType.VehicleEnter
    ];

    private static readonly SniffEventType[] Gestures = [SniffEventType.Emote, SniffEventType.AnimKitOneshot, SniffEventType.ObjectSound];
    /// <summary>With fewer nobody can tell when they come.</summary>
    private const int LeastGestures = 5;
    /// <summary>The core puts it on who is hit from behind.</summary>
    private const uint Dazed = 1604;
    /// <summary>So few of all do it that it belongs to some spawns, in percent.</summary>
    private const int FewCreatures = 50;

    private readonly ICachedDatabaseProvider database;
    private readonly IDbcSpellService spells;
    private readonly IParameterFactory parameters;
    private readonly ILinesOfOthersProvider? linesOfOthers;

    public CoverageExtractor(ICachedDatabaseProvider database, IDbcSpellService spells, IParameterFactory parameters, IEnumerable<ILinesOfOthersProvider> linesOfOthers)
    {
        this.linesOfOthers = linesOfOthers.FirstOrDefault();
        this.database = database;
        this.spells = spells;
        this.parameters = parameters;
    }

    public const string CoverageKind = "coverage";
    public string Kind => CoverageKind;
    public string Description => "Creatures which talk, cast or play emotes in the sniff and have no script in the database (a to-do list, no SQL)";

    private sealed record UnknownObject(uint Entry, string? Name);
    private sealed record UnknownObjects(IReadOnlyList<UnknownObject> Creatures, IReadOnlyList<UnknownObject> GameObjects);

    private static List<UnknownObject> UnknownOf(SniffExtractionContext context, bool gameObjects) => context.UnknownEntries.Where(e => e.IsGameObject == gameObjects).Select(e => e.Entry).Order()
        .Select(entry => new UnknownObject(entry, context.Sniffs.Select(s => (gameObjects ? s.GameObjectNames : s.CreatureNames).GetValueOrDefault(entry)).FirstOrDefault(n => n != null))).ToList();

    /// <summary>The clearest one of all creatures of the entry.</summary>
    internal static RepeatedRound? RoundOf(SniffExtractionContext context, IEnumerable<SniffedObject> creatures) =>
        creatures.SelectMany(c => c.Sightings.Select(s => s.Sniff).Distinct().Select(s => RepeatedRound.Find(context.Sniffs[s].EventsByGuid[c.GuidString]))).MaxBy(r => r?.Rounds * r?.Steps ?? 0);

    /// <summary>The jumps of the creatures which spells of others cause, e.g. of the vehicle of the player.</summary>
    private int ThrownOf(SniffExtractionContext context, IEnumerable<SniffedObject> creatures) =>
        creatures.SelectMany(c => c.Sightings.Select(s => s.Sniff).Distinct().Select(s => new SeenHits.Deeds(s, c.GuidString,
            [.. context.Sniffs[s].EventsByGuid[c.GuidString].Where(e => e.Type == SniffEventType.Jump).Select(e => e.TimeMs)]))).Sum(jumps => context.Hits.ThrownIn(jumps, spells));

    /// <summary>The casts which each time come right after a spell which only tells the creature to do it.</summary>
    private IEnumerable<string> SignalsOf(SniffExtractionContext context, IEnumerable<SniffedObject> creatures)
    {
        var casts = creatures.SelectMany(c => c.Sightings.Select(s => s.Sniff).Distinct().SelectMany(s => context.Sniffs[s].EventsByGuid[c.GuidString]
            .Where(e => e is { Type: SniffEventType.SpellCast, Spell: not null }).Select(e => (Sniff: s, c.GuidString, Event: e))));
        foreach (var ofSpell in casts.GroupBy(c => c.Event.Spell!.Value))
            if (context.Hits.SignalBeforeAll([.. ofSpell.GroupBy(c => (c.Sniff, c.GuidString), (who, own) => new SeenHits.Deeds(who.Sniff, who.GuidString, [.. own.Select(c => c.Event.TimeMs)]))], spells) is { } signal)
                yield return $"{spells.Named(ofSpell.Key)} comes each time right after {spells.Named(signal)} hit the creature: the event for the hit of that spell casts it";
    }

    /// <summary>All auras which the creatures had when they came into sight, or got later.</summary>
    private static HashSet<uint> AurasOf(SniffExtractionContext context, IEnumerable<SniffedObject> creatures)
    {
        var auras = new HashSet<uint>();
        foreach (var creature in creatures)
            foreach (var (sniff, info) in creature.Sightings)
            {
                auras.UnionWith(info.State?.Auras ?? []);
                foreach (var e in context.Sniffs[sniff].EventsByGuid[creature.GuidString])
                    if (e is { Type: SniffEventType.AuraApplied, Spell: { } aura })
                        auras.Add(aura);
            }
        return auras;
    }

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var deedsOf = new Dictionary<uint, SeenDeeds>();
        foreach (var e in context.Sniffs.SelectMany(s => s.Events))
        {
            if (e is not { Entry: { } entry, IsOfCreature: true } || e.Type != SniffEventType.AuraRemoved && !Interesting.Contains(e.Type))
                continue;
            ref var deeds = ref CollectionsMarshal.GetValueRefOrAddDefault(deedsOf, entry, out _);
            (deeds ??= new SeenDeeds()).Add(e);
        }

        var known = new Knowledge(context, new PathStopReader(context.Sniffs, spells, context.StopHabitsOf), new TalkPartners(context.Sniffs, context.Creatures, entry => database.GetCachedCreatureTemplate(entry)?.Name),
            linesOfOthers == null ? null : await linesOfOthers.Of([.. deedsOf.Where(d => d.Value.Lines.Count > 0).Select(d => d.Key)]));
        foreach (var group in context.Creatures.GroupBy(c => c.Entry))
        {
            // the core resurrects the players
            if (database.GetCachedCreatureTemplate(group.Key) is { } template && context.ScriptsOf(template) == null && !context.HasNothingToScript(group.Key) && !template.NpcFlags.HasFlagFast(GameDefines.NpcFlags.SpiritHealer)
                && await OfEntry(known, template, [.. group], deedsOf.GetValueOrDefault(group.Key) ?? new SeenDeeds()) is { } candidate)
                result.Add(candidate);
        }
        AddUnknown(context, result);
    }

    /// <summary>What is known about all creatures.</summary>
    /// <param name="Context">the sniffs</param>
    /// <param name="Stops">of their paths</param>
    /// <param name="Partners">who speaks with whom</param>
    /// <param name="LinesOfOthers">which other scripts make them say, null = the core has none</param>
    private sealed record Knowledge(SniffExtractionContext Context, PathStopReader Stops, TalkPartners Partners, ILookup<uint, LineOfOther>? LinesOfOthers);

    /// <param name="known">of the sniffs</param>
    /// <param name="template">of the entry</param>
    /// <param name="creatures">of the entry</param>
    /// <param name="deeds">what they did</param>
    /// <returns>null = nothing is left which a script has to do</returns>
    private async Task<SniffCandidate?> OfEntry(Knowledge known, ICreatureTemplate template, List<SniffedObject> creatures, SeenDeeds deeds)
    {
        var (context, entry) = (known.Context, template.Entry);
        var ofOthers = await SpellsWithoutScript(entry, context.Addons, deeds);
        var counts = CountsOf(context, creatures, deeds, ofOthers);
        if (counts.ContainsKey(SniffEventType.Chat) && await AreLinesOfOthers(entry, known.LinesOfOthers, deeds.Lines))
            counts.Remove(SniffEventType.Chat);
        if (counts.Count == 0)
            return null;
        var summon = context.PlayerSummons.Of(entry);
        var causes = DeedCause.Find(context.Sniffs.Select(s => s.EventsOf(entry)), Interesting);
        var notes = await NotesOf(known, creatures, deeds, counts, causes);
        if (AtStops(known, creatures, ofOthers) is > 0 and var atStops)
            notes.Add($"It does {atStops} of these things at stops of its path, each time the same: scripts of the points do that (kind '{PathScriptExtractor.KindName}'), and no timer. When that has nothing for it, what it does there is a scene");
        var isTooLittle = causes.Count == 0 && counts.Keys.All(Gestures.Contains) && counts.Values.Sum() < LeastGestures;
        if (isTooLittle)
            notes.Add("Seen too rarely to tell when it does that");
        var partner = counts.ContainsKey(SniffEventType.Chat) ? SpeakingPartner.Find(context.EmotesAndLines, entry, HasCoreScript) : null;
        if (partner is { } other && database.GetCachedCreatureTemplate(other.Entry) is { } speaker)
            notes.Insert(0, $"{other.Lines} of its {other.All} lines come together with lines of {speaker.Name} ({speaker.Entry}), whose script {speaker.ScriptName} is in the code of the core: probably that one speaks for both");
        if (summon is { } ofPlayer)
            notes.Add(ofPlayer.Note);
        else if (ShortVisits.Find(context, entry, [.. creatures.Where(IsActive)]) is { } visits)
            notes.Add(visits.Describe(database));
        else if (SummonerOf(context, creatures) is { } summoner)
            notes.Add($"Summoned by {database.GetCachedCreatureTemplate(summoner)?.Name ?? "creature"} ({summoner}): what it does can be a part of that script");
        return new SniffCandidate
        {
            Id = $"coverage:{entry}", Kind = Kind, Entry = entry, SniffGuids = creatures.Select(c => c.GuidString).Distinct().Take(SniffCandidate.MaxGuids).ToList(), Details = counts,
            Packets = [.. deeds.Packets],
            IsSingleDeed = counts.Count == 1 && !deeds.HasSeveralSpells,
            Notes = notes,
            Confidence = partner != null || isTooLittle || summon is { IsOfClass: true } ? ExtractionConfidence.Low : counts.ContainsKey(SniffEventType.Chat) ? ExtractionConfidence.High : ExtractionConfidence.Medium,
            Title = $"{template.Name} ({entry}) has no script: {string.Join(", ", counts.OrderByDescending(c => c.Value).Select(c => $"{c.Value}x {c.Key.ToName()}"))}"
        };
    }

    /// <summary>Scripts of others make it say all of that.</summary>
    private async Task<bool> AreLinesOfOthers(uint entry, ILookup<uint, LineOfOther>? ofOthers, IReadOnlyCollection<string> lines)
    {
        if (ofOthers == null || lines.Count == 0 || !ofOthers.Contains(entry))
            return false;
        var groups = ofOthers[entry].Select(s => s.Group).ToHashSet();
        var texts = (await database.GetCreatureTextsByEntryAsync(entry)).Where(t => groups.Contains(t.GroupId)).Select(t => t.Text).ToList();
        return lines.All(line => texts.Exists(text => SceneText.IsSameLine(text, line)));
    }

    private bool HasCoreScript(uint entry) => !string.IsNullOrEmpty(database.GetCachedCreatureTemplate(entry)?.ScriptName);

    private static bool IsActive(SniffedObject creature) => creature.Sightings.Exists(s => s.Info.EventCounts.Keys.Any(Interesting.Contains));

    private static uint? SummonerOf(SniffExtractionContext context, List<SniffedObject> creatures) => !creatures.TrueForAll(c => c.IsSummon) ? null
        : creatures.SelectMany(c => c.Sightings).Select(s => s.Sniff).Distinct().Select(i => context.Sniffs[i].ObjectsByGuid().SummonerOf(creatures[0].Entry)).FirstOrDefault(s => s != null);

    /// <summary>What the core makes the creatures cast.</summary>
    private async Task<HashSet<uint>> SpellsWithoutScript(uint entry, CreatureAddons addons, SeenDeeds deeds)
    {
        // the auras of the database
        var result = (await addons.OfEntry(entry)).AuraSpells().ToHashSet();
        result.UnionWith(result.SelectMany(spells.TriggeredSpells).ToList());
        result.Add(Dazed);
        result.UnionWith(deeds.RenewedAuras(spells));
        result.UnionWith(deeds.CastsOfCasts(spells));
        result.UnionWith(deeds.CastsForPlayerClasses(spells));
        result.UnionWith(deeds.UnknownSpells(spells));
        // and the spells of a vehicle are the ones of its driver
        result.UnionWith(deeds.SpellsOfPlayer.SelectMany(s => spells.TriggeredSpells(s).Append(s)));
        return result;
    }

    /// <summary>How many times they did something for which they can need a script.</summary>
    private SniffEventCounts CountsOf(SniffExtractionContext context, List<SniffedObject> creatures, SeenDeeds deeds, IReadOnlySet<uint> ofOthers)
    {
        var counts = new SniffEventCounts();
        foreach (var (type, count) in creatures.SelectMany(c => c.Sightings).SelectMany(s => s.Info.EventCounts))
            if (Interesting.Contains(type))
                counts.Increase(type, count);
        if (deeds.RemoveCasts(ofOthers) is > 0 and var left && (counts[SniffEventType.SpellCast] -= left) <= 0)
            counts.Remove(SniffEventType.SpellCast);
        if (counts.ContainsKey(SniffEventType.Jump) && (counts[SniffEventType.Jump] -= ThrownOf(context, creatures)) <= 0)
            counts.Remove(SniffEventType.Jump);
        return counts;
    }

    /// <summary>What they did, and what can be the reason.</summary>
    private async Task<List<string>> NotesOf(Knowledge known, List<SniffedObject> creatures, SeenDeeds deeds, SniffEventCounts counts, IEnumerable<DeedCause> causes)
    {
        var (context, entry) = (known.Context, creatures[0].Entry);
        List<string> notes = [.. deeds.Describe(spells, parameters)];
        foreach (var cause in causes)
            notes.Add(await cause.Describe(database, spells));
        if (counts.ContainsKey(SniffEventType.SpellCast))
        {
            notes.AddRange(SignalsOf(context, creatures));
            notes.AddRange(deeds.DescribeAuras(spells, AurasOf(context, creatures)));
        }
        if (counts.ContainsKey(SniffEventType.Emote))
        {
            if (known.Partners.Of(entry) is { } talk)
                notes.Add(talk.Describe());
            else if (SynchronousGesture.Find(context.EmotesAndLines, entry, context.AreNear) is { } together)
                notes.Add(together.Describe(database.GetCachedCreatureTemplate(together.Partner)?.Name ?? "another creature"));
            if (CrowdGesture.Find(context.EmotesAndLines, entry) is { } crowd)
                notes.Add(crowd.Describe(database.GetCachedCreatureTemplate(crowd.Speaker)?.Name ?? "a creature", parameters.Named("EmoteParameter", crowd.Emote)));
        }
        if (context.RoutineOf(entry) is { } routine)
            notes.Add(routine.Hint);
        if (RoundOf(context, creatures) is { } round)
            notes.Add(round.Describe());
        var active = creatures.Count(IsActive);
        if (counts.Keys.All(Gestures.Contains) && !Amounts.IsAtLeast(active, creatures.Count, FewCreatures))
            notes.Add($"Only {active} of the {creatures.Count} seen creatures did it: rather scripts of their spawns, not one of the entry");
        return notes;
    }

    /// <summary>How many of the things they did at stops of their paths, each time the same.</summary>
    private static int AtStops(Knowledge known, List<SniffedObject> creatures, IReadOnlySet<uint> ofOthers)
    {
        var packets = known.Stops.PacketsOf(creatures);
        return packets.Count == 0 ? 0 : creatures.SelectMany(c => c.Sightings.Select(s => s.Sniff).Distinct().SelectMany(s => known.Context.Sniffs[s].EventsByGuid[c.GuidString].Where(e => packets.Contains(new SniffPacket(s, e.Packet)))))
            .Count(e => Interesting.Contains(e.Type) && !(e is { Type: SniffEventType.SpellCast, Spell: { } spell } && ofOthers.Contains(spell)));
    }

    /// <summary>What the core does not have at all.</summary>
    private void AddUnknown(SniffExtractionContext context, List<SniffCandidate> result)
    {
        if (context.MissingMaps is { Count: > 0 } maps)
            result.Add(new SniffCandidate
            {
                Id = "coverage:maps", Kind = Kind, Confidence = ExtractionConfidence.Low,
                Title = $"The core does not have the {(maps.Count == 1 ? "map" : "maps")} {string.Join(", ", maps.Order())}: what stands there gets no spawns and no paths",
                Notes = ["Neither the client data nor the database has anything about it: it is of a later expansion"]
            });

        if (context.UnknownEntries.Count > 0)
            result.Add(new SniffCandidate
            {
                // (a newer game has more creatures: nothing to do about them)
                Id = "coverage:templates", Kind = Kind, Confidence = context.HasNewerClient ? ExtractionConfidence.Low : ExtractionConfidence.High,
                Title = $"{context.UnknownEntries.Count} sniffed entries have no template in the database, they are left out",
                Notes = [context.HasNewerClient ? "The sniff is of a newer client than the core: they are most likely of a later expansion" : "The sniff is of the same expansion as the core: their templates are missing"],
                Details = new UnknownObjects(UnknownOf(context, false), UnknownOf(context, true))
            });
    }
}
