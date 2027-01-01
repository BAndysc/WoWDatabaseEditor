using System;
using System.Collections.Generic;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>A cast of a creature in a fight.</summary>
/// <param name="Spell">the spell</param>
/// <param name="TimeMs">since the beginning of the sniff</param>
/// <param name="Packet">its number</param>
/// <param name="HealthPct">of the creature then</param>
/// <param name="OnSelf">the creature is the target</param>
/// <param name="HasStart">the client was told that the cast begins, not only that it is done. A spell which another one casts has no start</param>
/// <param name="Target">the one it was aimed at, null = nobody, or many</param>
/// <param name="OnCreature">the target is no player</param>
/// <param name="HasBar">it takes time, this is only its start</param>
/// <param name="HitNobody">it missed: the target has no aura of it</param>
/// <param name="Aim">whom it was cast on, next to the one the creature hits with its weapon</param>
/// <param name="HasNoTarget">neither a unit nor a place, and it hit nobody</param>
/// <param name="IsTwice">two events cast it in the same moment</param>
/// <param name="TargetHealthPct">of somebody else, before the cast. null = not known</param>
/// <param name="InMelee">the target is next to the creature</param>
/// <param name="IsOfDifficulty">the core cast the one of the difficulty for it</param>
public readonly record struct FightCast(uint Spell, long TimeMs, int Packet, float? HealthPct, bool OnSelf, bool HasStart = true, string? Target = null,
    bool OnCreature = false, bool HasBar = false, bool HitNobody = false, CastAim Aim = CastAim.Unknown, bool IsTwice = false, bool HasNoTarget = false,
    float? TargetHealthPct = null, bool IsOfDifficulty = false, bool InMelee = false);

public enum CastAim : byte
{
    /// <summary>It hits nobody with a weapon then, or the cast has no target.</summary>
    Unknown,
    Victim,
    /// <summary>The victim, though others fight with it, too.</summary>
    VictimOfSeveral,
    SomebodyElse
}

/// <summary>A cast right before a fight on a creature with which nobody saw it fighting.</summary>
/// <param name="Caster">its entry</param>
/// <param name="Spell">the spell</param>
/// <param name="Packet">its number</param>
/// <param name="Target">the guid of that creature</param>
/// <param name="FightPacket">the fight begins there</param>
internal readonly record struct BystanderCast(uint Caster, uint Spell, int Packet, string Target, int FightPacket);

/// <summary>How much health it had, in percent.</summary>
public readonly record struct FightHealth(long TimeMs, float Pct);

/// <summary>A part of a fight in which the creature does not attack: it is shielded, or plays a scene.</summary>
/// <param name="Spell">of its aura which lasts as long as that</param>
/// <param name="FromMs">since the beginning of the sniff</param>
/// <param name="ToMs">the same</param>
public readonly record struct FightBreak(uint Spell, long FromMs, long ToMs)
{
    public long LengthMs => ToMs - FromMs;
}

/// <summary>One fight of one creature, as far as the player saw it.</summary>
public sealed class Fight
{
    public required string Guid { get; init; }
    public required int FirstPacket { get; init; }
    /// <summary>null = it was fighting already when the player came.</summary>
    public required long? StartMs { get; set; }
    /// <summary>When the client was told that it fights, when it saw its enemy only later. null = at the start</summary>
    internal long? FlaggedMs { get; set; }
    /// <summary>It saw its enemy: it can be in a fight of its friends before.</summary>
    internal bool HasReacted { get; set; }
    internal List<BystanderCast> OnBystanders { get; } = [];
    /// <summary>Since when the player saw it.</summary>
    public required long SeenFromMs { get; init; }
    public long EndMs { get; set; }
    /// <summary>Of the dungeon, null = not known.</summary>
    public DungeonModes? Mode { get; init; }
    /// <summary>It left without a death.</summary>
    public bool EndsWithDespawn { get; set; }
    public List<FightCast> Casts { get; } = new();
    /// <summary>What it says to all.</summary>
    public List<SniffEvent> Lines { get; } = new();
    /// <summary>The entries of the creatures to which it said some of them, by the packet of the line.</summary>
    internal Dictionary<int, uint> Listeners { get; } = new();
    /// <summary>Who comes into the world right after some of them, by the packet of the line.</summary>
    internal Dictionary<int, CalledCreatures> Called { get; } = new();
    public List<FightEmote> Emotes { get; } = new();
    /// <summary>Every time the player saw that it has less health than before.</summary>
    public List<FightHealth> Health { get; } = new();
    public float? LastHealth => Health is [.., var last] ? last.Pct : null;
    /// <summary>When it saw a new enemy during the fight, the event of the aggro comes again then.</summary>
    public List<long> Reactions { get; } = new();
    /// <summary>When it began again right after its end, or the creature was no longer stunned. Nothing tells if the timers began again, too.</summary>
    internal List<long> WentOn { get; } = [];

    /// <summary>The time between them is no pause of a timer, or perhaps not.</summary>
    internal bool IsInterrupted(long fromMs, long toMs) => WentOn.Exists(again => again > fromMs && again <= toMs);

    /// <summary>In the order of their ends.</summary>
    public List<FightBreak> Breaks { get; } = new();

    /// <summary>How long it could attack in this time.</summary>
    public long ActiveMs(long fromMs, long toMs)
    {
        long active = toMs - fromMs;
        foreach (var pause in Breaks)
            active -= Math.Max(0, Math.Min(pause.ToMs, toMs) - Math.Max(pause.FromMs, fromMs));
        return Math.Max(0, active);
    }

    private const int FewCasts = 4, StopMs = 10_000, MuchLongerThanBefore = 3;
    private long? castsUntilMs;

    /// <summary>Until when it could cast. A creature with several spells which stops with all of them long before the end is stunned, or can't
    /// reach its enemy: then nothing tells that a timer did not come. (known when the fight is over)</summary>
    public long CastsUntilMs => castsUntilMs ??= FindCastsUntil();

    private long FindCastsUntil()
    {
        if (Casts.Count < FewCasts || Casts.TrueForAll(c => c.Spell == Casts[0].Spell))
            return EndMs;
        var longest = Casts[0].TimeMs - SeenFromMs;
        for (int i = 1; i < Casts.Count; ++i)
            longest = Math.Max(longest, Casts[i].TimeMs - Casts[i - 1].TimeMs);
        return EndMs - Casts[^1].TimeMs >= Math.Max(StopMs, MuchLongerThanBefore * longest) ? Casts[^1].TimeMs : EndMs;
    }

    /// <summary>The times of all deaths in the sniff of the fight, in order.</summary>
    internal IReadOnlyList<long> DeathsInSniff { get; init; } = [];
}
