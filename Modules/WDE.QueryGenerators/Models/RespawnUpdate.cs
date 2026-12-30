using System.Collections.Generic;
using WDE.Common.Database;

namespace WDE.QueryGenerators.Models;

/// <summary>Another respawn time for spawns of an entry.</summary>
public abstract record RespawnUpdate
{
    public required uint Entry { get; init; }
    public required RespawnTime Respawn { get; init; }
    /// <summary>All spawns of the entry on the map get it. null = only <see cref="Guids"/></summary>
    public int? WholeMap { get; init; }
    public IReadOnlyCollection<uint> Guids { get; init; } = [];
    public string? Comment { get; init; }
}

public sealed record CreatureRespawnUpdate : RespawnUpdate;

public sealed record GameObjectRespawnUpdate : RespawnUpdate;
