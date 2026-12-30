using System;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>To where a move without a place goes.</summary>
public enum RelativeDirection
{
    /// <summary>To where it looks</summary>
    Ahead,
    /// <summary>Straight up in the air</summary>
    Up
}

/// <summary>A move from where the creature is: right for each spawn, and not only for the one which was seen.</summary>
/// <param name="Yards">how far</param>
/// <param name="Direction">to where</param>
public readonly record struct RelativeMove(float Yards, RelativeDirection Direction)
{
    /// <returns>null = it goes to the side, down or nowhere</returns>
    public static RelativeMove? Of(float ahead, float right, float up) => (ahead, right, up) switch
    {
        (> 0, 0, 0) => new RelativeMove(ahead, RelativeDirection.Ahead),
        (0, 0, > 0) => new RelativeMove(up, RelativeDirection.Up),
        _ => null
    };

    public override string ToString() => FormattableString.Invariant($"{Yards:0.#} yd {(Direction == RelativeDirection.Up ? "up" : "ahead")}");
}
