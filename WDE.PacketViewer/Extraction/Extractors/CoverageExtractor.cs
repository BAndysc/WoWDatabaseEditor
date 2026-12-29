using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.Module.Attributes;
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

    public CoverageExtractor(ICachedDatabaseProvider database, IDbcSpellService spells, IParameterFactory parameters)
    {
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

        var stops = new PathStopReader(context.Sniffs, spells, context.StopHabitsOf);
        var partners = new TalkPartners(context.Sniffs, context.Creatures);
        foreach (var group in context.Creatures.GroupBy(c => c.Entry))
        {
            if (database.GetCachedCreatureTemplate(group.Key) is not { } template || context.ScriptsOf(template) != null || context.HasNothingToScript(group.Key))
                continue;
            // the core resurrects the players
            if (template.NpcFlags.HasFlagFast(GameDefines.NpcFlags.SpiritHealer))
                continue;
            var counts = new SniffEventCounts();
            foreach (var (type, count) in group.SelectMany(c => c.Sightings).SelectMany(s => s.Info.EventCounts))
                if (Interesting.Contains(type))
                    counts.Increase(type, count);
            var deeds = deedsOf.GetValueOrDefault(group.Key) ?? new SeenDeeds();
            // the core casts the auras of the database
            var ofOthers = (await database.GetCreatureTemplateAddon(group.Key)).AuraSpells().ToHashSet();
            ofOthers.UnionWith(ofOthers.SelectMany(spells.TriggeredSpells).ToList());
            ofOthers.Add(Dazed);
            ofOthers.UnionWith(deeds.RenewedAuras(spells));
            // and the spells of a vehicle are the ones of its driver
            ofOthers.UnionWith(deeds.SpellsOfPlayer.SelectMany(s => spells.TriggeredSpells(s).Append(s)));
            if (deeds.RemoveCasts(ofOthers) is > 0 and var left && (counts[SniffEventType.SpellCast] -= left) <= 0)
                counts.Remove(SniffEventType.SpellCast);
            if (counts.ContainsKey(SniffEventType.Jump) && (counts[SniffEventType.Jump] -= ThrownOf(context, group)) <= 0)
                counts.Remove(SniffEventType.Jump);
            if (counts.Count == 0)
                continue;
            var summon = context.PlayerSummons.Of(group.Key);
            List<string> notes = [.. deeds.Describe(spells, parameters)];
            var causes = DeedCause.Find(context.Sniffs.Select(s => s.Events), group.Key, Interesting);
            foreach (var cause in causes)
                notes.Add(await cause.Describe(database, spells));
            if (counts.ContainsKey(SniffEventType.SpellCast))
                notes.AddRange(SignalsOf(context, group));
            if (counts.ContainsKey(SniffEventType.SpellCast))
                notes.AddRange(deeds.DescribeAuras(spells, AurasOf(context, group)));
            if (counts.ContainsKey(SniffEventType.Emote) && partners.Of(group.Key) is { } talk)
                notes.Add(talk.Describe());
            if (counts.ContainsKey(SniffEventType.Emote) && CrowdGesture.Find(context.Sniffs.Select(s => s.Events), group.Key) is { } crowd)
                notes.Add(crowd.Describe(database.GetCachedCreatureTemplate(crowd.Speaker)?.Name ?? "a creature", parameters.Named("EmoteParameter", crowd.Emote)));
            if (RoundOf(context, group) is { } round)
                notes.Add(round.Describe());
            var active = group.Count(c => c.Sightings.Exists(s => s.Info.EventCounts.Keys.Any(Interesting.Contains)));
            if (counts.Keys.All(Gestures.Contains) && !Amounts.IsAtLeast(active, group.Count(), FewCreatures))
                notes.Add($"Only {active} of the {group.Count()} seen creatures did it: rather scripts of their spawns, not one of the entry");
            var packetsAtStops = stops.PacketsOf(group);
            var atStops = packetsAtStops.Count == 0 ? 0 : group.SelectMany(c => c.Sightings.Select(s => s.Sniff).Distinct().SelectMany(s => context.Sniffs[s].EventsByGuid[c.GuidString].Where(e => packetsAtStops.Contains(new SniffPacket(s, e.Packet)))))
                .Count(e => Interesting.Contains(e.Type) && !(e is { Type: SniffEventType.SpellCast, Spell: { } spell } && ofOthers.Contains(spell)));
            if (atStops > 0)
                notes.Add($"It does {atStops} of these things at stops of its path, each time the same: scripts of the points do that, and no script of the creature");
            var isTooLittle = causes.Count == 0 && counts.Keys.All(Gestures.Contains) && counts.Values.Sum() < LeastGestures;
            if (isTooLittle)
                notes.Add("Seen too rarely to tell when it does that");
            var partner = counts.ContainsKey(SniffEventType.Chat) ? SpeakingPartner.Find(context.Sniffs.Select(s => s.Events), group.Key, HasCoreScript) : null;
            if (partner is { } other && database.GetCachedCreatureTemplate(other.Entry) is { } speaker)
                notes.Insert(0, $"{other.Lines} of its {other.All} lines come together with lines of {speaker.Name} ({speaker.Entry}), whose script {speaker.ScriptName} is in the code of the core: probably that one speaks for both");
            var visits = summon == null ? ShortVisits.Find(context, group.Key, [.. group.Where(c => c.Sightings.Exists(s => s.Info.EventCounts.Keys.Any(Interesting.Contains)))]) : null;
            if (visits is { } shortOnes)
                notes.Add(shortOnes.Describe(database));
            else if (summon == null && SummonerOf(context, group) is { } summoner)
                notes.Add($"Summoned by {database.GetCachedCreatureTemplate(summoner)?.Name ?? "creature"} ({summoner}): what it does can be a part of that script");
            if (summon is { } ofPlayer)
                notes.Add(ofPlayer.Note);
            result.Add(new SniffCandidate
            {
                Id = $"coverage:{group.Key}", Kind = Kind, Entry = group.Key, SniffGuids = group.Select(c => c.GuidString).Distinct().Take(SniffCandidate.MaxGuids).ToList(), Details = counts,
                Packets = [.. deeds.Packets],
                IsSingleDeed = counts.Count == 1 && !deeds.HasSeveralSpells,
                Notes = notes,
                Confidence = partner != null || isTooLittle || summon is { IsOfClass: true } ? ExtractionConfidence.Low : counts.ContainsKey(SniffEventType.Chat) ? ExtractionConfidence.High : ExtractionConfidence.Medium,
                Title = $"{template.Name} ({group.Key}) has no script: {string.Join(", ", counts.OrderByDescending(c => c.Value).Select(c => $"{c.Value}x {c.Key.ToName()}"))}"
            });
        }
        static uint? SummonerOf(SniffExtractionContext context, IGrouping<uint, SniffedObject> creatures) => !creatures.All(c => c.IsSummon) ? null
            : creatures.SelectMany(c => c.Sightings).Select(s => s.Sniff).Distinct().Select(i => context.Sniffs[i].ObjectsByGuid().SummonerOf(creatures.Key)).FirstOrDefault(s => s != null);
        bool HasCoreScript(uint entry) => !string.IsNullOrEmpty(database.GetCachedCreatureTemplate(entry)?.ScriptName);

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
