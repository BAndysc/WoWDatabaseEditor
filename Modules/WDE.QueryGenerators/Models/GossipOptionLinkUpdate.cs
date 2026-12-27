namespace WDE.QueryGenerators.Models;

/// <summary>The menu which an existing option opens.</summary>
public struct GossipOptionLinkUpdate
{
    public uint MenuId { get; init; }
    public uint OptionIndex { get; init; }
    public uint ActionMenuId { get; init; }
    // ReSharper disable once InconsistentNaming
    public string? __comment { get; init; }
}
