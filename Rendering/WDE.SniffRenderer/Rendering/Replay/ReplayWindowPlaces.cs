using Hexa.NET.ImGui;
using WDE.Module.Attributes;

namespace WDE.SniffRenderer.Rendering;

public enum ReplayWindowKind
{
    Controls,
    Chat,
    Paths
}

/// <summary>Several sniffs can be played at once. Each has windows of its own, in tabs next to the ones of the first.</summary>
[AutoRegister]
[SingleInstance]
public sealed class ReplayWindowPlaces
{
    private static readonly int Kinds = Enum.GetValues<ReplayWindowKind>().Length;
    // so that floating ones don't cover each other
    private const float CascadeOffset = 28;

    /// <summary>What the names of the documents begin with, a tab has no room for it</summary>
    private const string DocumentPrefix = "Sniff ";

    private readonly List<object?> replays = new();
    private readonly uint[] docks = new uint[Kinds];

    /// <summary>The number of the replay, 0 = the first one. The windows of the first one have the names which are in the saved layout</summary>
    public int Take(object replay)
    {
        int free = replays.IndexOf(null);
        if (free < 0)
        {
            free = replays.Count;
            replays.Add(null);
        }
        replays[free] = replay;
        return free;
    }

    public void Release(object replay)
    {
        if (replays.IndexOf(replay) is >= 0 and var number)
            replays[number] = null;
    }

    /// <summary>For the titles</summary>
    public static string ShortName(string sniffName) => sniffName.StartsWith(DocumentPrefix, StringComparison.Ordinal) ? sniffName[DocumentPrefix.Length..] : sniffName;

    /// <summary>To put after the id of a window</summary>
    public static string IdSuffix(int number) => number == 0 ? "" : (number + 1).ToString();

    /// <summary>Before the window begins</summary>
    /// <param name="kind">of the window</param>
    /// <param name="number">of the replay</param>
    /// <param name="place">where the window of the first replay is when nobody moved it</param>
    /// <param name="pivot">which point of the window is there</param>
    public void Place(ReplayWindowKind kind, int number, System.Numerics.Vector2 place, System.Numerics.Vector2 pivot = default)
    {
        // (never both: a window whose place is set leaves its dock)
        if (number > 0 && docks[(int)kind] != 0)
            ImGui.SetNextWindowDockID(docks[(int)kind], ImGuiCond.Appearing);
        else
            ImGui.SetNextWindowPos(place + new System.Numerics.Vector2(number * CascadeOffset), ImGuiCond.FirstUseEver, pivot);
    }

    /// <summary>Right after the window begins</summary>
    public void Began(ReplayWindowKind kind)
    {
        if (ImGui.GetWindowDockID() is not 0 and var dock)
            docks[(int)kind] = dock;
    }
}
