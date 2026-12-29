using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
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
    /// <summary>Closer to the middle nobody sees a difference.</summary>
    private const float LeastMove = 3;

    private readonly IQueryGenerator<CreatureMovementUpdate> movement;

    public RandomMovementExtractor(IQueryGenerator<CreatureMovementUpdate> movement)
    {
        this.movement = movement;
    }

    public string Kind => "wander";
    public string Description => "Random movement with its distance, for spawns which stand still in the database";

    public Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        foreach (var group in context.Creatures.Where(c => c.DatabaseCreature != null && c.Moves > 0)
                     .GroupBy(c => c.DatabaseCreature!.Guid))
        {
            var all = group.ToList();
            var units = all.Where(u => u.RandomRatio > PatrolExtractor.RandomMovementRatio).ToList();
            var spawn = all[0].DatabaseCreature!;
            var moves = units.Sum(u => u.Moves);
            if (spawn.MovementType != MovementType.Idle && !context.IncludeExisting)
                continue;
            if (moves < WanderArea.MinMoves)
            {
                var allMoves = all.Sum(u => u.Moves);
                if (allMoves < WanderArea.MinMoves && context.WanderDistances.Explains(all))
                    result.Add(CandidateOf(all, context.WanderDistances.Of(all[0])!.Value,
                        [$"Only {allMoves} {(allMoves == 1 ? "move" : "moves")}, but others of the entry wander"]));
                continue;
            }

            // not from where the spawn is: often that is only a place where somebody saw it
            if (WanderArea.Of(units) is not { } area)
                continue;
            var notes = new List<string> { $"{moves} random moves" };
            var distance = context.WanderDistances.Settle(units[0], area.Distance, moves, notes);
            var away = Vector3.Distance(area.Home, new Vector3(spawn.X, spawn.Y, spawn.Z));
            Vector3? home = null;
            if (away > Math.Max(distance * OffCenter, LeastMove) && moves >= ManyMoves)
            {
                home = area.Home;
                notes.Add($"The spawn is {away:0} yd away from the middle of the places it went to: it is moved there, or it would wander somewhere else");
            }
            else if (away > distance)
                notes.Add($"The spawn is {away:0} yd away from the middle of the few places it went to: maybe it has a wrong position");
            result.Add(CandidateOf(units, distance, notes, home));
        }
        return Task.CompletedTask;
    }

    private SniffCandidate CandidateOf(List<SniffedObject> units, float distance, List<string> notes, Vector3? home = null)
    {
        var spawn = units[0].DatabaseCreature!;
        var moves = units.Sum(u => u.Moves);
        if (spawn.MovementType != MovementType.Idle)
            notes.Add($"The database has movement {spawn.MovementType}, distance {spawn.WanderDistance}");
        return new SniffCandidate
        {
            Id = $"wander:{spawn.Guid}", Kind = Kind, Entry = spawn.Entry, DatabaseGuid = spawn.Guid, Notes = notes,
            SniffGuids = units.Select(u => u.GuidString).ToList(),
            Packets = units.SelectMany(u => u.Tracks).Select(t => t.FirstPacket).Order().Take(SniffCandidate.MaxPackets).ToList(),
            Confidence = moves >= ManyMoves ? ExtractionConfidence.High : ExtractionConfidence.Medium,
            Title = $"{units[0].Name} ({spawn.Entry}): wanders up to {distance:0} yd{(home is { } to ? $" around {to.X:0} {to.Y:0} {to.Z:0}" : "")}",
            Details = new { distance, moves, home = home is { } h ? new[] { h.X, h.Y, h.Z } : null },
            CreateQuery = _ => Task.FromResult<IQuery?>(movement.TryUpdate(new CreatureMovementUpdate
                { Guid = spawn.Guid, MovementType = MovementType.Random, WanderDistance = distance, Position = home }))
        };
    }
}
