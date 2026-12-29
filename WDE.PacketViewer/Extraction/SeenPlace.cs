using System.Collections.Generic;

namespace WDE.PacketViewer.Extraction;

/// <summary>A place where one creature or object was seen: the unit, and the ones which came after it.</summary>
public sealed record SeenPlace(Vector3 Position, List<SniffedObject> Units)
{
    /// <summary>Another one of the entry was there at the same time, on the same spot.</summary>
    public bool IsTwin { get; init; }
}
