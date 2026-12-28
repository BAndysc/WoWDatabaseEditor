using System.Collections.Concurrent;
using WDE.Common.Database;
using WDE.MapSpawns.ViewModels;

namespace WDE.MapSpawns.Models;

/// <summary>One of the creatures or objects which can appear on a spawn.</summary>
public readonly record struct SpawnCandidate(uint Entry, string Name);

/// <summary>The spawns on which one of several creatures or objects appears, and which of them the 3D view shows there.
/// The row of such a spawn can have no entry at all.</summary>
public sealed class SpawnChoices
{
    private readonly ILookup<uint, uint> creatures;
    private readonly ILookup<uint, uint> gameObjects;
    private readonly Func<uint, string?> creatureName;
    private readonly Func<uint, string?> gameObjectName;
    // the ones the user wants to see, else the first of each. Read on the thread pool, written by the game loop
    private readonly ConcurrentDictionary<SpawnRef, uint> picked;

    public SpawnChoices(IReadOnlyList<SpawnChoice<ICreature>> creatures, IReadOnlyList<SpawnChoice<IGameObject>> gameObjects,
        Func<uint, string?> creatureName, Func<uint, string?> gameObjectName, ConcurrentDictionary<SpawnRef, uint>? picked = null)
    {
        this.creatures = creatures.ToLookup(c => c.Spawn.Guid, c => c.Entry);
        this.gameObjects = gameObjects.ToLookup(c => c.Spawn.Guid, c => c.Entry);
        this.creatureName = creatureName;
        this.gameObjectName = gameObjectName;
        this.picked = picked ?? new();
    }

    public static async Task<SpawnChoices> Load(IDatabaseProvider database, Func<uint, string?> creatureName, Func<uint, string?> gameObjectName,
        ConcurrentDictionary<SpawnRef, uint>? picked = null) =>
        new(await database.GetCreatureSpawnChoicesAsync(), await database.GetGameObjectSpawnChoicesAsync(), creatureName, gameObjectName, picked);

    /// <summary>The spawn with the creature which is shown there. It is the same one when there is nothing to choose.</summary>
    public ICreature Shown(ICreature spawn) =>
        ShownEntry(new SpawnRef(true, spawn.Guid), spawn.Entry) is var entry && entry == spawn.Entry ? spawn : new ChosenCreature(spawn, entry);

    public IGameObject Shown(IGameObject spawn) =>
        ShownEntry(new SpawnRef(false, spawn.Guid), spawn.Entry) is var entry && entry == spawn.Entry ? spawn : new ChosenGameObject(spawn, entry);

    /// <summary>What can appear on the spawn, empty = always the same.</summary>
    /// <param name="spawn">also one which is shown already</param>
    public IReadOnlyList<SpawnCandidate> CandidatesOf(ICreature spawn) =>
        CandidatesOf(new SpawnRef(true, spawn.Guid), spawn is ChosenCreature chosen ? chosen.Spawn.Entry : spawn.Entry);

    /// <inheritdoc cref="CandidatesOf(ICreature)"/>
    public IReadOnlyList<SpawnCandidate> CandidatesOf(IGameObject spawn) =>
        CandidatesOf(new SpawnRef(false, spawn.Guid), spawn is ChosenGameObject chosen ? chosen.Spawn.Entry : spawn.Entry);

    /// <summary>The spawn shows this one from now on. The instance in the world has to be made again.</summary>
    public void Pick(SpawnRef spawn, uint entry) => picked[spawn] = entry;

    private IReadOnlyList<SpawnCandidate> CandidatesOf(SpawnRef spawn, uint own)
    {
        var entries = EntriesOf(spawn, own);
        return entries.Count < 2 ? [] : [.. entries.Select(entry => new SpawnCandidate(entry, NameOf(spawn, entry) ?? ""))];
    }

    private uint ShownEntry(SpawnRef spawn, uint own)
    {
        var entries = EntriesOf(spawn, own);
        if (entries.Count == 0)
            return own;
        if (picked.TryGetValue(spawn, out var wanted) && entries.Contains(wanted))
            return wanted;
        foreach (var entry in entries)
        {
            if (NameOf(spawn, entry) != null)
                return entry;
        }
        return entries[0];
    }

    /// <summary>Its own entry comes first.</summary>
    private List<uint> EntriesOf(SpawnRef spawn, uint own)
    {
        var entries = new List<uint>();
        if (own != 0)
            entries.Add(own);
        foreach (var entry in (spawn.IsCreature ? creatures : gameObjects)[spawn.Guid])
        {
            if (!entries.Contains(entry))
                entries.Add(entry);
        }
        return entries;
    }

    private string? NameOf(SpawnRef spawn, uint entry) => spawn.IsCreature ? creatureName(entry) : gameObjectName(entry);
}
