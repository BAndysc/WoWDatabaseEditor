using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Creatures which sat on other creatures when they came in sight: riders, gunners, parts of a big one.</summary>
[AutoRegister]
[SingleInstance]
public class VehicleExtractor : ISniffCandidateExtractor
{
    private readonly ICachedDatabaseProvider database;
    private readonly IVehicleAccessoryProvider? accessories;
    private readonly ISniffScriptUsageProvider? usage;
    private readonly IQueryGenerator<CreatureTemplateUpdate> templates;

    /// <summary>A rider which is there less often can come from a script.</summary>
    private const int UsualPercent = 75, HalfPercent = 50;

    public VehicleExtractor(ICachedDatabaseProvider database, IEnumerable<IVehicleAccessoryProvider> accessories, IQueryGenerator<CreatureTemplateUpdate> templates,
        IEnumerable<ISniffScriptUsageProvider> usages)
    {
        this.database = database;
        this.templates = templates;
        this.accessories = accessories.FirstOrDefault();
        usage = usages.FirstOrDefault();
    }

    public string Kind => "vehicle";
    public string Description => "Creatures which sit on a vehicle (riders, gunners, parts of a big creature), but do not come with it in the database";

    private static string VehicleOf(SniffObjectInfo rider)
    {
        var vehicle = rider.RidesOn!.Value;
        return vehicle.ToHexString();
    }

    /// <summary>A spell of the player summons the vehicle, and its riders are there at once: they belong to it, and not to the player.</summary>
    private static bool CameWithVehicle(SniffObjectInfo rider, SniffEventCollector sniff) => rider is { SummonedByPlayer: true, Spawned: true, RidesOn: { } on }
        && sniff.Objects.TryGetValue(on, out var vehicle) && vehicle is { SummonedByPlayer: true, Spawned: true } && vehicle.FirstPacket == rider.FirstPacket;

    /// <summary>The next free seat.</summary>
    private const int AnySeat = -1;

    private static bool IsFor((int Seat, uint Rider) known, VehicleRiders.Place place) => known.Seat == place.Seat || known.Seat == AnySeat && known.Rider == place.Rider;

    /// <summary>It only goes a part of the way, e.g. a prey, or a soldier who is brought to a fight: most of the vehicles are without one, and it gets off again.</summary>
    private static bool IsPassenger(VehicleRiders.Place place, List<SniffObjectInfo> riders, int seen, SniffExtractionContext context)
    {
        if (Amounts.IsAtLeast(place.Seen, seen, HalfPercent))
            return false;
        // (who has a place of its own was picked up there)
        if (context.CreatureSpawns.TryGetValue(place.Rider, out var spawns) && spawns.Count > 0)
            return true;
        var there = riders.Where(r => r.RideSeat == place.Seat).ToList();
        return Amounts.IsAtLeast(there.Count(r => r.EventCounts.ContainsKey(SniffEventType.VehicleExit)), there.Count, HalfPercent);
    }

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (accessories == null)
            return;
        var vehicles = context.Sniffs.SelectMany(s => s.Objects).Where(o => o.Key.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle)
            .GroupBy(o => o.Key.Entry).ToDictionary(g => g.Key, g => g.Select(o => o.Key).Distinct().Count());
        var together = context.Sniffs.SelectMany(s => s.Objects.Values.Where(o => CameWithVehicle(o, s))).ToHashSet();
        var riding = context.Sniffs.SelectMany(s => s.Objects.Values)
            .Where(o => o is { RidesOn.Entry: not 0, Entry: not 0, ObjectType: UniversalHighGuid.Creature or UniversalHighGuid.Vehicle } && (!o.SummonedByPlayer || together.Contains(o)))
            .GroupBy(o => o.RidesOn!.Value.Entry);
        var boarding = context.Sniffs.SelectMany(s => VehicleRiders.FindBoarding(s.Events, s.ObjectsByGuid())).ToHashSet();
        foreach (var group in riding)
        {
            token.ThrowIfCancellationRequested();
            var entry = group.Key;
            if (database.GetCachedCreatureTemplate(entry) is not { } template)
                continue;
            var riders = group.Where(r => database.GetCachedCreatureTemplate(r.Entry) != null).ToList();
            if (riders.Count == 0 || context.OnlyEntry is { } only && entry != only && riders.All(r => r.Entry != only) || context.PlayerSummons.Of(entry) != null && !riders.Exists(together.Contains))
                continue;
            var places = VehicleRiders.Find(riders.Select(r => new VehicleRiders.Sighting(VehicleOf(r), r.RideSeat, r.Entry)));
            var known = await accessories.GetRiders(entry);
            // (a vehicle can be known only from who sits on it, when it came in sight before the sniff began)
            var seen = Math.Max(vehicles.GetValueOrDefault(entry), riders.Select(VehicleOf).Distinct().Count());
            var missing = places.Where(p => !known.Any(k => IsFor(k, p)) && !IsPassenger(p, riders, seen, context) && !boarding.Contains((entry, p.Rider))).ToList();
            if (missing.Count == 0 && !context.IncludeExisting)
                continue;

            var summoned = await FindSummoned(missing.Select(p => p.Rider).ToHashSet());
            var notes = NotesOf(context, known, missing, seen);
            foreach (var ofScripts in summoned.GroupBy(s => s.Value, s => s.Key))
                notes.Add($"{ofScripts.ToList().First(ShownItems.InNote, NameOf)}: summoned by {ofScripts.Key}. Who gets on this vehicle with that script must not come with the vehicle, too: nothing is written for {(ofScripts.Count() == 1 ? "it" : "them")}");
            var fewest = missing.Count == 0 ? 0 : missing.Min(p => p.Seen);
            // the rows are for all vehicles of the entry
            var usual = missing.Where(p => Amounts.IsAtLeast(p.Seen, seen, HalfPercent)).ToList();
            if (usual.Count < missing.Count)
                notes.Add("Nothing is written for riders which most of the vehicles don't have: every vehicle of the entry would get them");
            usual.RemoveAll(p => summoned.ContainsKey(p.Rider));
            uint? vehicleId = template.VehicleId != 0 ? null : context.Sniffs.SelectMany(s => s.Objects.Values).Where(o => o.Entry == entry).Select(o => o.VehicleId).FirstOrDefault(id => id != null);
            if (missing.Count > 0 && template.VehicleId == 0)
                notes.Add(vehicleId is { } id ? $"The creature has no seats in the database: it gets the ones of the vehicle {id} as well"
                    : "The creature has no seats in the database (it is no vehicle there), and the sniff does not tell which: nobody can sit on it before it has them");
            result.Add(new SniffCandidate
            {
                Id = $"vehicle:{entry}", Kind = Kind, Entry = entry, Notes = notes,
                SniffGuids = riders.Select(VehicleOf).Distinct().Take(SniffCandidate.MaxGuids).ToList(),
                Packets = riders.Select(r => r.FirstPacket).Order().Take(SniffCandidate.MaxPackets).ToList(),
                Confidence = !Amounts.IsAtLeast(fewest, seen, HalfPercent) || missing.Count > 0 && usual.Count == 0 ? ExtractionConfidence.Low : fewest >= 2 && Amounts.IsAtLeast(fewest, seen, UsualPercent) ? ExtractionConfidence.High : ExtractionConfidence.Medium,
                Title = missing.Count == 0 ? places.TrueForAll(p => known.Any(k => IsFor(k, p))) ? $"{template.Name} ({entry}) comes with the same riders in the database"
                    : $"{template.Name} ({entry}): its riders get on it by themselves, it needs none in the database"
                    : $"{template.Name} ({entry}) comes with " +
                    $"{missing.First(ShownItems.InTitle, p => $"{NameOf(p.Rider)} on seat {p.Seat}")}",
                Details = new { seen, places = places.Select(p => new { seat = p.Seat, rider = p.Rider, seen = p.Seen, others = p.Others }).ToList(),
                    database = known.Select(k => new { seat = k.Seat, rider = k.Rider }).ToList() },
                CreateQuery = usual.Count == 0 ? null : async _ =>
                {
                    var query = Queries.BeginTransaction(DataDatabaseType.World);
                    if (vehicleId != null)
                        query.Add(templates.Update(new CreatureTemplateUpdate { Entry = entry, VehicleId = vehicleId, Comment = template.Name }));
                    query.Add(await accessories.Add(entry, usual.Select(p => (p.Seat, p.Rider, $"{template.Name} - {database.GetCachedCreatureTemplate(p.Rider)?.Name}")).ToList()));
                    return query.Close();
                }
            });
        }
    }

    /// <returns>the scripts which summon each of the riders</returns>
    private async Task<Dictionary<uint, string>> FindSummoned(IReadOnlyCollection<uint> riders)
    {
        var found = new Dictionary<uint, string>();
        if (riders.Count == 0)
            return found;
        foreach (var ofRider in (await database.FindSmartScriptLinesBy(riders.Select(rider => (IDatabaseProvider.SmartLinePropertyType.Action, (int)SmartActionType.Summon, 1, (long)rider)))).GroupBy(line => (uint)line.ActionParam1))
            found[ofRider.Key] = ofRider.Select(line => $"the script {(SmartScriptType)line.ScriptSourceType} {line.EntryOrGuid}").Distinct().ToList().First(ShownItems.InNote, s => s, ", ");
        if (usage != null && await usage.FindSummons(riders) is var uses)
            foreach (var rider in riders)
                if (uses.Of(rider) is { Count: > 0 } scripts)
                    found[rider] = scripts.First(ShownItems.InNote, s => s.ToString(), ", ");
        return found;
    }

    private string NameOf(uint rider) => $"{database.GetCachedCreatureTemplate(rider)?.Name ?? "unknown"} ({rider})";

    /// <param name="known">of the database</param>
    /// <param name="missing">to tell about</param>
    /// <param name="seen">how many vehicles</param>
    /// <param name="context">for the spawns</param>
    private List<string> NotesOf(SniffExtractionContext context, IReadOnlyList<(int Seat, uint Rider)> known, IReadOnlyList<VehicleRiders.Place> missing, int seen)
    {
        var notes = new List<string>();
        if (known.Count > 0)
            notes.Add($"The database has {string.Join(", ", known.OrderBy(k => k.Seat).Select(k => $"seat {k.Seat}: {NameOf(k.Rider)}"))}");
        foreach (var place in missing)
        {
            if (!Amounts.IsAtLeast(place.Seen, seen, UsualPercent))
                notes.Add($"Seat {place.Seat}: {NameOf(place.Rider)} was on {place.Seen} of {seen}, a script can put it there");
            if (place.Others.Count > 0)
                notes.Add($"Seat {place.Seat} was also taken by {place.Others.First(ShownItems.InNote, NameOf)}");
        }
        foreach (var rider in missing.Select(p => p.Rider).Distinct())
            if (context.CreatureSpawns.TryGetValue(rider, out var spawns) && spawns.Count > 0)
                notes.Add($"{NameOf(rider)} has {spawns.Count} spawns of its own in the database: remove those which stand for the rider");
        return notes;
    }
}
