namespace WDE.MapSpawns.Models;

/// <summary>A creature or gameobject spawn: their guids are independent of each other.</summary>
public readonly record struct SpawnRef(bool IsCreature, uint Guid);

/// <summary>A creature or gameobject template.</summary>
public readonly record struct SpawnEntryKey(bool IsCreature, uint Entry);
