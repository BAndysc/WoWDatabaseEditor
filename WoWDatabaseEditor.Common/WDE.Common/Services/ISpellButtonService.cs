using System;
using WDE.Module.Attributes;

namespace WDE.Common.Services;

/// <summary>What a button of an action bar has to know of its spell.</summary>
public readonly record struct SpellButton
{
    /// <summary>The file of the icon in the client, null when it is only known by its number</summary>
    public string? IconFile { get; init; }
    /// <summary>The number of the file of the icon in clients which number their files, 0 = none</summary>
    public uint IconFileId { get; init; }
    public TimeSpan Cooldown { get; init; }
    /// <summary>Spells of one category wait for each other, 0 = none</summary>
    public uint Category { get; init; }
    public TimeSpan CategoryCooldown { get; init; }
    /// <summary>For how long all the spells with the same global category wait after this one</summary>
    public TimeSpan GlobalCooldown { get; init; }
    public uint GlobalCategory { get; init; }
    /// <summary>The cooldown doesn't begin with the cast but when the server says so (e.g. when the effect ends)</summary>
    public bool WaitsForEvent { get; init; }
}

[UniqueProvider]
public interface ISpellButtonService
{
    /// <summary>Reads the tables of the client, which are opened by the first call: not for the thread of the UI or of the
    /// 3D view. Null when the client doesn't have the spell.</summary>
    SpellButton? Find(uint spellId);
}

[FallbackAutoRegister]
public class NullSpellButtonService : ISpellButtonService
{
    public SpellButton? Find(uint spellId) => null;
}
