using System;
using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Notes which doubt how a draft is built: nobody should use it before they are answered. They are marked where they are written, the score can't tell them.</summary>
public static class DraftQuestion
{
    private const string Mark = "Decide first: ";

    public static string Of(string note) => Mark + note;

    public static bool Is(string note) => note.StartsWith(Mark, StringComparison.Ordinal);

    /// <summary>Each note once: the ones which are only told and are a question for another suggestion become one.</summary>
    /// <param name="notes">get the others</param>
    /// <param name="others">of another suggestion</param>
    public static void Add(List<string> notes, IReadOnlyCollection<string> others)
    {
        var questions = In(others);
        notes.RemoveAll(questions.Contains);
        notes.AddRange([.. others.Where(note => !notes.Contains(note) && !notes.Contains(Of(note)))]);
    }

    /// <summary>Without the mark.</summary>
    public static IReadOnlyList<string> In(IEnumerable<string> notes) => [.. notes.Where(Is).Select(note => note[Mark.Length..]).Distinct()];
}
