using System;

namespace WDE.PacketViewer.Extraction;

internal static class SpellNames
{
    /// <summary>The names are the same, or one only tells more about it: "Ravenous Claw" and "Claw".</summary>
    public static bool AreAlike(string a, string b) => a == b || EndsWithWord(a, b) || EndsWithWord(b, a);

    private static bool EndsWithWord(string name, string end) =>
        end.Length > 0 && name.Length > end.Length && name.EndsWith(end, StringComparison.Ordinal) && name[^(end.Length + 1)] == ' ';
}
