namespace TheEngine.Utils;

/// <summary>
/// The size of an array which has to hold more than it does. With room to spare: an array of the exact size is
/// made again each time the count goes up by one, which is in every frame while a map is being loaded.
/// </summary>
public static class ArrayGrowth
{
    public static int For(int needed) => needed + needed / 2;
}
