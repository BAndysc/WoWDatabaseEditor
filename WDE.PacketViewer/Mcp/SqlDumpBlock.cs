using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Mcp;

/// <summary>The statements of one object, e.g. of the texts of a creature: the dumpers write blank lines between them.</summary>
/// <param name="Title">its comment, or its first line</param>
/// <param name="Sql">with the comment</param>
/// <param name="Ids">what it is about</param>
internal sealed record SqlDumpBlock(string Title, string Sql, IReadOnlySet<long> Ids)
{
    /// <summary>In characters.</summary>
    private const int MaxTitle = 80;

    /// <summary>Lines with nothing but comments are the header of the next block.</summary>
    /// <param name="text">all what the dumper wrote</param>
    public static List<SqlDumpBlock> Split(string text)
    {
        var blocks = new List<SqlDumpBlock>();
        var (header, current) = (new List<string>(), new List<string>());
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n').Append(""))
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                current.Add(line);
                continue;
            }
            if (current.Count == 0)
                continue;
            if (current.TrueForAll(SqlDumpStatement.IsCommentLine))
                header.AddRange(current);
            else
            {
                blocks.Add(Create(header, current));
                header.Clear();
            }
            current.Clear();
        }
        return blocks;
    }

    private static SqlDumpBlock Create(List<string> header, List<string> statements)
    {
        var title = header.Select(h => h.Trim().TrimStart('-').Trim()).FirstOrDefault(h => h.Length > 0) ?? statements[0].Trim();
        List<string> lines = [.. header, .. statements];
        return new SqlDumpBlock(title.Length > MaxTitle ? title[..MaxTitle] : title, string.Join('\n', lines), SqlDumpStatement.IdsOf(lines));
    }

    /// <summary>A block can hold many objects, e.g. all gossip menus: only the statements and rows of the ids are left.</summary>
    /// <returns>null = nothing is about them</returns>
    public SqlDumpBlock? Of(IReadOnlySet<long> ids)
    {
        if (!Ids.Overlaps(ids))
            return null;
        var lines = SqlDumpStatement.Filter(SqlDumpStatement.Parse(Sql), ids).ToList();
        return lines.TrueForAll(l => l.Length == 0 || SqlDumpStatement.IsCommentLine(l)) ? null : this with { Sql = string.Join('\n', lines) };
    }
}
