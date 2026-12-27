using System;
using System.Collections.Generic;
using WDE.Common.Database;

namespace WDE.MySqlDatabaseCommon.Database.World;

/// <summary>Finds broadcast texts by what is said, two ints per text. The same line often has many ids, and the line ends
/// are written in different ways.</summary>
public sealed class BroadcastTextIndex
{
    private readonly struct Entry
    {
        public readonly int Text;
        public readonly int Next;
        public Entry(int text, int next)
        {
            Text = text;
            Next = next;
        }
    }

    private readonly IReadOnlyList<IBroadcastText> texts;
    private readonly Dictionary<int, int> firstByHash;
    private readonly List<Entry> entries;

    public BroadcastTextIndex(IReadOnlyList<IBroadcastText> texts)
    {
        this.texts = texts;
        firstByHash = new Dictionary<int, int>(texts.Count);
        entries = new List<Entry>(texts.Count);
        // from the last one, so that the chains begin with the first one
        for (int i = texts.Count - 1; i >= 0; --i)
        {
            Add(i, texts[i].Text);
            if (texts[i].Text1 != texts[i].Text)
                Add(i, texts[i].Text1);
        }
    }

    private void Add(int index, string? text)
    {
        if (string.IsNullOrEmpty(text))
            return;
        var hash = HashOf(text);
        entries.Add(new Entry(index, firstByHash.TryGetValue(hash, out var next) ? next : -1));
        firstByHash[hash] = entries.Count - 1;
    }

    public List<IBroadcastText> Find(string text)
    {
        var result = new List<IBroadcastText>();
        for (var at = firstByHash.TryGetValue(HashOf(text), out var first) ? first : -1; at != -1; at = entries[at].Next)
        {
            var found = texts[entries[at].Text];
            if ((IsSame(found.Text, text) || IsSame(found.Text1, text)) && (result.Count == 0 || result[^1] != found))
                result.Add(found);
        }
        return result;
    }

    private static int HashOf(string text)
    {
        var hash = new HashCode();
        foreach (var c in text.AsSpan().TrimEnd())
            if (c != '\r')
                hash.Add(c);
        return hash.ToHashCode();
    }

    private static bool IsSame(string? a, string b)
    {
        var left = a.AsSpan().TrimEnd();
        var right = b.AsSpan().TrimEnd();
        int i = 0, j = 0;
        while (true)
        {
            while (i < left.Length && left[i] == '\r')
                ++i;
            while (j < right.Length && right[j] == '\r')
                ++j;
            if (i == left.Length || j == right.Length)
                return i == left.Length && j == right.Length;
            if (left[i++] != right[j++])
                return false;
        }
    }
}
