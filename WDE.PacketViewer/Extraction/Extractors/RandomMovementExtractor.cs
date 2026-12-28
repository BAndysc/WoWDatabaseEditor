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

    private readonly IQueryGenerator<CreatureMovementUpdate> movement;

    public RandomMovementExtractor(IQueryGenerator<CreatureMovementUpdate> movement)
    {
        this.movement = movement;
    }

    public string Kind => "wander";
    public string Description => "Random movement with its distance, for spawns which stand still in the database";

    public Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        foreach (var group in context.Creatures.Where(c => c.DatabaseCreature != null && c.RandomRatio > PatrolExtractor.RandomMovementRatio)
                     .GroupBy(c => c.DatabaseCreature!.Guid))
        {
            var units = group.ToList();
            var spawn = units[0].DatabaseCreature!;
            var moves = units.Sum(u => u.Moves);
            if (moves < WanderArea.MinMoves || spawn.MovementType != MovementType.Idle && !context.IncludeExisting)
                continue;

            // not from where the spawn is: often that is only a place where somebody saw it
            if (WanderArea.Of(units) is not { } area)
                continue;
            var notes = new List<string> { $"{moves} random moves" };
            var distance = context.WanderDistances.Settle(units[0], area.Distance, notes);
            if (Vector3.Distance(area.Home, new Vector3(spawn.X, spawn.Y, spawn.Z)) is var away && away > distance)
                notes.Add($"The spawn is {away:0} yd away from the middle of its area ({area.Home.X:0} {area.Home.Y:0} {area.Home.Z:0}): maybe it has a wrong position");
            if (spawn.MovementType != MovementType.Idle)
                notes.Add($"The database has movement {spawn.MovementType}, distance {spawn.WanderDistance}");

            var guid = spawn.Guid;
            result.Add(new SniffCandidate
            {
                Id = $"wander:{guid}", Kind = Kind, Entry = spawn.Entry, DatabaseGuid = guid, Notes = notes,
                SniffGuids = units.Select(u => u.GuidString).ToList(),
                Packets = units.SelectMany(u => u.Tracks).Select(t => t.FirstPacket).Order().Take(SniffCandidate.MaxPackets).ToList(),
                Confidence = moves >= ManyMoves ? ExtractionConfidence.High : ExtractionConfidence.Medium,
                Title = $"{units[0].Name} ({spawn.Entry}): wanders up to {distance:0} yd",
                Details = new { distance, moves },
                CreateQuery = _ => Task.FromResult<IQuery?>(movement.TryUpdate(new CreatureMovementUpdate
                    { Guid = guid, MovementType = MovementType.Random, WanderDistance = distance }))
            });
        }
        return Task.CompletedTask;
    }
}
