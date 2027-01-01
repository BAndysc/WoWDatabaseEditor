using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Formations;
using WDE.PacketViewer.Extraction.Movement;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Spawns which wander around in the sniff and stand in the database.</summary>
[AutoRegister]
[SingleInstance]
public class RandomMovementExtractor : ISniffCandidateExtractor
{
    /// <summary>Enough to be sure.</summary>
    private const int ManyMoves = 10;

    /// <summary>A home so far from the middle, in parts of the distance, lets the creature go where it never was.</summary>
    private const float OffCenter = 0.5f;
    /// <summary>The same, worth to be told.</summary>
    private const float NoticedOffCenter = 0.4f;
    /// <summary>Closer to the middle nobody sees a difference.</summary>
    private const float LeastMove = 3;

    private readonly IQueryGenerator<CreatureMovementUpdate> movement;

    private readonly SpawnFormationsLoader formations;

    public RandomMovementExtractor(IQueryGenerator<CreatureMovementUpdate> movement, SpawnFormationsLoader formations)
    {
        this.movement = movement;
        this.formations = formations;
    }

    public const string CandidateKind = "wander";
    public string Kind => CandidateKind;
    public string Description => "Random movement with its distance, for spawns which stand still in the database";

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var walkTogether = await context.FormationsOf(formations);
        // (without a track it only ran after somebody)
        foreach (var group in context.Creatures.Where(c => c.DatabaseCreature != null && c.Tracks.Count > 0)
                     .GroupBy(c => c.DatabaseCreature!.Guid))
        {
            var all = group.ToList();
            var units = all.Where(WanderArea.Wanders).ToList();
            var spawn = all[0].DatabaseCreature!;
            var moves = units.Sum(u => u.OwnMoves);
            // (the formation leads it: alone it would leave the others)
            if (walkTogether.IsLed(spawn.Guid) || context.GoesToThings(spawn.Entry))
                continue;
            if (spawn.MovementType != MovementType.Idle && !context.IncludeExisting)
                continue;
            // (e.g. the one which wanders is only there in another phase)
            if (PathOwner.WhoStandsThere(context.Sniffs, context.Creatures, spawn.Guid, all) != null)
                continue;
            if (moves < WanderArea.MinMoves)
            {
                var allMoves = all.Sum(u => u.OwnMoves);
                if (allMoves is > 0 and < WanderArea.MinMoves && !WanderArea.ComesBackToPlaces(all, PositionOf(spawn)) && context.WanderDistances.Explains(all))
                    result.Add(OfFewMoves(all, allMoves, context.WanderDistances.Of(all[0])!.Value));
                continue;
            }

            // not from where the spawn is: often that is only a place where somebody saw it
            if (WanderArea.Of(units) is not { } area)
                continue;
            var notes = new List<string> { $"{moves} random moves" };
            var isFew = moves < ManyMoves;
            var fromSpawn = isFew ? null : WanderArea.DistanceFromSpawn(units, PositionOf(spawn));
            var distance = context.WanderDistances.Settle(units[0], fromSpawn ?? area.Distance, moves, notes);
            var away = Vector3.Distance(area.Home, PositionOf(spawn));
            Vector3? home = null;
            if (area.IsTooWide)
                notes.Add($"It went up to {area.Seen:0} yd far from the middle ({away:0} yd away from the spawn), further than spawns usually wander: maybe it has a long path of which only parts were seen");
            else if (fromSpawn != null)
                notes.Add("It came back to the place of the spawn: that is its home");
            else if (away > Math.Max(isFew ? distance : distance * OffCenter, LeastMove))
            {
                home = area.Home;
                notes.Add($"The spawn is {away:0} yd away from the middle of the {(isFew ? "few " : "")}places it went to: it is moved there, or it would wander somewhere else");
            }
            else if (away > Math.Max(distance * NoticedOffCenter, LeastMove))
                notes.Add($"The spawn is {away:0} yd away from the middle of the places it went to: it stays there, as {(isFew ? "these are few" : "it can have gone further")}");
            result.Add(CandidateOf(units, distance, notes, home, !area.IsTooWide));
        }
    }

    /// <summary>So many times farther than the others go it is somewhere else.</summary>
    private const float NearHome = 2;

    private SniffCandidate OfFewMoves(List<SniffedObject> units, int moves, float distance)
    {
        var spawn = PositionOf(units[0].DatabaseCreature!);
        var yards = units.SelectMany(u => u.Tracks).SelectMany(t => t.Points).Select(p => Vector3.Distance(p.Position, spawn)).DefaultIfEmpty().ToList();
        var (away, farthest) = (yards.Min(), yards.Max());
        List<string> notes = [$"Only {moves} {(moves == 1 ? "move" : "moves")}, but others of the entry wander"];
        if (away <= distance)
        {
            if (farthest <= distance * NearHome)
                return CandidateOf(units, distance, notes);
            notes.Add($"It was seen up to {farthest:0} yd away from the spawn, which the area does not cover: maybe the spawn has a wrong position, or it has a path");
            return CandidateOf(units, distance, notes, isSure: false);
        }
        // (a few steps away from it are no other home: the area can be wider)
        if (away <= distance * NearHome)
        {
            notes.Add($"It was {away:0} yd away from the spawn, which stays there: the area can be a bit wider than the one of the others");
            return CandidateOf(units, distance, notes, isSure: false);
        }
        notes.Add($"It was never closer than {away:0} yd to the spawn: it can be another creature, or the spawn has a wrong position. The spawn is moved to where it was, or it would wander somewhere else");
        return CandidateOf(units, distance, notes, WanderArea.MiddleOf(units), false);
    }

    private static Vector3 PositionOf(ICreature spawn) => new(spawn.X, spawn.Y, spawn.Z);

    private SniffCandidate CandidateOf(List<SniffedObject> units, float distance, List<string> notes, Vector3? home = null, bool isSure = true)
    {
        var spawn = units[0].DatabaseCreature!;
        var moves = units.Sum(u => u.OwnMoves);
        if (spawn.MovementType != MovementType.Idle)
            notes.Add($"The database has movement {spawn.MovementType}, distance {spawn.WanderDistance}");
        return new SniffCandidate
        {
            Id = $"wander:{spawn.Guid}", Kind = Kind, Entry = spawn.Entry, DatabaseGuid = spawn.Guid, Notes = notes,
            SniffGuids = units.Select(u => u.GuidString).ToList(),
            Packets = units.SelectMany(u => u.Tracks).Select(t => t.FirstPacket).Order().Take(SniffCandidate.MaxPackets).ToList(),
            Confidence = !isSure ? ExtractionConfidence.Low : moves >= ManyMoves ? ExtractionConfidence.High : ExtractionConfidence.Medium,
            Title = $"{units[0].Name} ({spawn.Entry}): wanders up to {distance:0} yd{(home is { } to ? $" around {to.X:0} {to.Y:0} {to.Z:0}" : "")}",
            Details = new { distance, moves, home = home is { } h ? new[] { h.X, h.Y, h.Z } : null },
            CreateQuery = _ => Task.FromResult<IQuery?>(movement.TryUpdate(new CreatureMovementUpdate
                { Guid = spawn.Guid, MovementType = MovementType.Random, WanderDistance = distance, Position = home }))
        };
    }
}
