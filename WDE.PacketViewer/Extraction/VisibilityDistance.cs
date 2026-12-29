namespace WDE.PacketViewer.Extraction;

/// <summary>The ranges which the cores know, with the values of the column in the database.</summary>
public enum VisibilityDistance : uint
{
    Normal,
    Tiny,
    Small,
    Large,
    Gigantic,
    Infinite
}
