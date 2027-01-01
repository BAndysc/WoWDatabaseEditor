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

/// <summary>Spawns which came back sooner than the database lets them. (later says nothing: nobody looked, or somebody killed it again)</summary>
[AutoRegister]
[SingleInstance]
public class RespawnExtractor(ICachedDatabaseProvider database, IQueryGenerator<CreatureRespawnUpdate> creatures, IQueryGenerator<GameObjectRespawnUpdate> gameObjects) : ISniffCandidateExtractor
{
    public const string CandidateKind = "respawn";

    /// <summary>A bit too long in the database makes no difference.</summary>
    private const float Sooner = 0.8f;
    private const int Many = 3;
    private const int MaxShown = 10;
    /// <summary>In seconds: once so soon it can be the work of a script.</summary>
    private const int VerySoon = 15;

    public string Kind => CandidateKind;
    public string Description => "Respawn times which are longer in the database than in the sniff, and creatures which were not back in time";

    public sealed record SeenTimes(int Seconds, int Fitting, IReadOnlyList<int> SeenSeconds, int Spawns);

    /// <summary>What the database has.</summary>
    private readonly record struct KnownSpawn(uint Guid, RespawnTime Respawn);

    public Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        foreach (var (isGameObject, entry, map, seen) in context.Respawns.All)
        {
            token.ThrowIfCancellationRequested();
            var spawns = isGameObject
                ? context.GameObjectSpawns.Of(entry).Where(s => s.Map == map).Select(s => new KnownSpawn(s.Guid, s.Respawn)).ToList()
                : context.CreatureSpawns.GetValueOrDefault(entry, []).Where(s => s.Map == map).Select(s => new KnownSpawn(s.Guid, s.Respawn)).ToList();
            var slower = spawns.Where(s => s.Respawn.IsKnown && seen.Time.Min < s.Respawn.Min * Sooner).ToList();
            if (slower.Count > 0)
                result.Add(CandidateOf(isGameObject, entry, map, seen, slower, slower.Count == spawns.Count));
        }
        AddLate(context, result);
        return Task.CompletedTask;
    }

    /// <param name="AtLeastSeconds">its place was empty for so long</param>
    /// <param name="AtMostSeconds">then it was there, null = it was never seen again</param>
    /// <param name="DatabaseSeconds">what the database has</param>
    /// <param name="Spawns">how many of them</param>
    public sealed record NotBackInTime(int AtLeastSeconds, int? AtMostSeconds, string DatabaseSeconds, int Spawns);

    private void AddLate(SniffExtractionContext context, List<SniffCandidate> result)
    {
        foreach (var late in context.LateRespawns.GroupBy(l => (l.Spawn.Entry, l.Spawn.Map)))
        {
            // (some of them were back in time: the others have another reason)
            if (context.Respawns.Of(false, late.Key.Entry, late.Key.Map) is { } seen && late.Any(l => seen.Time.Min <= l.Spawn.Respawn.Max))
                continue;
            var longest = late.MaxBy(l => l.AtLeastSeconds);
            int? most = late.Min(l => l.AtMostSeconds) is { } at && at > longest.AtLeastSeconds ? at : null;
            var spawns = late.Select(l => l.Spawn.Guid).Distinct().Count();
            result.Add(new SniffCandidate
            {
                Id = $"{Kind}:late:{late.Key.Entry}:{late.Key.Map}", Kind = Kind, Entry = late.Key.Entry, Confidence = spawns > 1 ? ExtractionConfidence.Medium : ExtractionConfidence.Low,
                Title = $"{database.GetCachedCreatureTemplate(late.Key.Entry)?.Name} ({late.Key.Entry}): does not come back after {longest.Spawn.Respawn}, at least {longest.AtLeastSeconds} s" + (spawns > 1 ? $" ({spawns} spawns)" : ""),
                SniffGuids = [.. late.Select(l => l.Unit).Distinct().Take(SniffCandidate.MaxGuids)], Packets = [.. late.Select(l => l.Packet).Order().Take(SniffCandidate.MaxPackets)],
                Notes =
                [
                    $"It was gone for at least {longest.AtLeastSeconds} s: {longest.Watcher}, which stands next to its place, was in sight until then, and it was not" +
                    (most is { } sooner ? $". After {sooner} s one was there" : "") + ". The sniff does not tell the real time, so no SQL is written",
                    "Another reason can be an event, a pool, or a script which brings it back"
                ],
                Details = new NotBackInTime(longest.AtLeastSeconds, most, longest.Spawn.Respawn.ToString(), spawns)
            });
        }
    }

    private SniffCandidate CandidateOf(bool isGameObject, uint entry, int map, SeenRespawnTime seen, List<KnownSpawn> slower, bool areAll)
    {
        var name = isGameObject ? database.GetCachedGameObjectTemplate(entry)?.Name : database.GetCachedCreatureTemplate(entry)?.Name;
        var usual = slower.GroupBy(s => s.Respawn).MaxBy(g => g.Count())!.Key;
        List<int> seconds = [.. seen.All.Select(r => (int)MathF.Round(r.Seconds))];
        List<string> notes = [$"It came back {string.Join(", ", seconds.Take(MaxShown).Select(s => $"{s} s"))}{(seconds.Count > MaxShown ? $" and {seconds.Count - MaxShown} others" : "")} after it {(isGameObject ? "was gone" : "died")}"];
        if (seen.Sooner > 0)
            notes.Add($"{seen.Sooner} of them came much sooner: maybe a script brought them back, or these spawns have another time");
        if (seen.Later > 0)
            notes.Add($"{seen.Later} of them took much longer: these spawns can have another time, or somebody else was there first");
        if (!areAll)
            notes.Add($"Only {slower.Count} of its spawns on the map have a longer time, the others stay");
        if (seen.Fitting < Many && slower.Count > 1)
            notes.Add("Seen too rarely to be sure that all spawns of the entry have this time");
        // (nobody waits such a short time for all of them: they come one by one)
        var isWave = !isGameObject && seen.Time.Min < VerySoon && slower.Count >= Many;
        if (isWave)
            notes.Insert(0, $"It is no respawn time: with it all {slower.Count} spawns would be back at once, again and again. Rather something keeps a number of them alive, e.g. the waves of a battle: " +
                            "a script or an event which summons the next one. No SQL is written");
        if (isGameObject)
            notes.Add("Check that it doesn't belong to a pool or an event, which decide themselves when it is there");
        return new SniffCandidate
        {
            Id = $"{Kind}:{(isGameObject ? "gameobject" : "creature")}:{entry}:{map}", Kind = Kind, Entry = entry, IsGameObject = isGameObject, Notes = notes,
            SniffGuids = [.. seen.All.Select(r => r.Unit).Distinct().Take(SniffCandidate.MaxGuids)], Packets = [.. seen.All.Select(r => r.Packet).Order().Take(SniffCandidate.MaxPackets)],
            Confidence = isWave ? ExtractionConfidence.Low : seen.Fitting >= Many ? isGameObject ? ExtractionConfidence.Medium : ExtractionConfidence.High
                : isGameObject || seen.Time.Min < VerySoon ? ExtractionConfidence.Low : ExtractionConfidence.Medium,
            Title = $"{name} ({entry}): comes back after {seen.Time}, not {usual}" + (slower.Count > 1 ? $" ({slower.Count} spawns)" : ""),
            Details = new SeenTimes(seen.Time.Min, seen.Fitting, seconds, slower.Count),
            CreateQuery = isWave ? null : _ => Task.FromResult(isGameObject
                ? gameObjects.TryUpdate(new GameObjectRespawnUpdate { Entry = entry, Respawn = seen.Time, WholeMap = areAll ? map : null, Guids = [.. slower.Select(s => s.Guid)], Comment = name })
                : creatures.TryUpdate(new CreatureRespawnUpdate { Entry = entry, Respawn = seen.Time, WholeMap = areAll ? map : null, Guids = [.. slower.Select(s => s.Guid)], Comment = name }))
        };
    }
}
