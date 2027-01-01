namespace WDE.SniffRenderer.Rendering;

/// <summary>A creature becomes another one, or itself again.</summary>
/// <param name="Entry">which it has from then on</param>
/// <param name="Packet">which tells it</param>
public readonly record struct EntryChange(uint Entry, int Packet);
