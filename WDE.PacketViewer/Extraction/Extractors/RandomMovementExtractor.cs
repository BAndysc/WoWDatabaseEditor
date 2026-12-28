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
    private const int MinMoves = 4;
    /// <summary>Enough to be sure.</summary>
    private const int ManyMoves = 10;
    /// <summary>The points further away than that part of them can be a chase.</summary>
    private const float UsualPart = 0.95f;
    private const float MaxWanderDistance = 30;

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
            if (moves < MinMoves || spawn.MovementType != MovementType.Idle && !context.IncludeExisting)
                continue;

            var home = new Vector3(spawn.X, spawn.Y, spawn.Z);
            var distances = units.SelectMany(u => u.Tracks).SelectMany(t => t.Points).Select(p => Vector3.Distance(p.Position, home)).Order().ToList();
            if (distances.Count == 0)
                continue;
            var distance = Math.Clamp(MathF.Ceiling(distances[(int)((distances.Count - 1) * UsualPart)]), 2, MaxWanderDistance);
            var notes = new List<string> { $"{moves} random moves" };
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
