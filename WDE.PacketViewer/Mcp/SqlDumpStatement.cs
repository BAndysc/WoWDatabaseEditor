using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace WDE.PacketViewer.Mcp;

/// <summary>A statement which a dumper wrote, or a comment between two of them.</summary>
internal sealed partial class SqlDumpStatement(IReadOnlyList<string> lines, bool isComment)
{
    private const string Comment = "--";
    private const string Delete = "DELETE", Insert = "INSERT";
    private const string ConditionsTable = "conditions";

    public IReadOnlyList<string> Lines => lines;
    public bool IsComment => isComment;

    private string? Table => TableRegex().Match(lines[0]) is { Success: true } match ? match.Groups["table"].Value : null;

    private bool Is(string kind) => !isComment && lines[0].TrimStart().StartsWith(kind, StringComparison.OrdinalIgnoreCase);

    /// <summary>The first value of a row on the line of the INSERT itself, e.g. 963 of <c>INSERT ... VALUES (963, 1631);</c></summary>
    private long? InlineRowId => InlineRowRegex().Match(string.Join(" ", lines)) is { Success: true } match ? long.Parse(match.Groups["id"].Value) : null;

    private int RowCount => lines.Count(l => RowLineRegex().IsMatch(l)) is var rows and > 0 ? rows : InlineRowId != null ? 1 : 0;

    public static bool IsCommentLine(string line) => line.TrimStart().StartsWith(Comment, StringComparison.Ordinal);

    public static List<SqlDumpStatement> Parse(string sql)
    {
        var result = new List<SqlDumpStatement>();
        var statement = new List<string>();
        foreach (var line in sql.Split('\n'))
        {
            if (statement.Count == 0 && (string.IsNullOrWhiteSpace(line) || IsCommentLine(line)))
            {
                result.Add(new SqlDumpStatement([line], true));
                continue;
            }
            statement.Add(line);
            if (!IsLastLine(line))
                continue;
            result.Add(new SqlDumpStatement(statement, false));
            statement = new List<string>();
        }
        if (statement.Count > 0)
            result.Add(new SqlDumpStatement(statement, false));
        return result;
    }

    private static bool IsLastLine(string line)
    {
        // (a row can have a comment in one of its texts)
        if (RowLineRegex().Match(line) is { Success: true } row)
            return row.Groups["end"].Value == ";";
        var code = line.Trim();
        if (!code.StartsWith('(') && code.IndexOf(Comment, StringComparison.Ordinal) is >= 0 and var comment)
            code = code[..comment].TrimEnd();
        return code.EndsWith(';');
    }

    /// <summary>The ids in the conditions and the first values of the rows.</summary>
    public static HashSet<long> IdsOf(IReadOnlyList<string> lines)
    {
        var ids = new HashSet<long>(IdsOfConditions(lines));
        foreach (var line in lines.Where(l => !IsCommentLine(l)))
        {
            if (RowStartRegex().Match(line) is { Success: true } row)
                ids.Add(long.Parse(row.Groups["id"].Value));
            foreach (Match inline in InlineRowRegex().Matches(line))
                ids.Add(long.Parse(inline.Groups["id"].Value));
        }
        return ids;
    }

    private static IEnumerable<long> IdsOfConditions(IReadOnlyList<string> lines) =>
        WhereRegex().Matches(string.Join('\n', lines)).SelectMany(where => NumberRegex().Matches(where.Groups["condition"].Value)).Select(number => long.Parse(number.Value));

    /// <summary>
    /// Only what is about the ids:<br/>
    /// - a DELETE and the INSERT of its rows are kept or left out together: the row of <c>creature_template_gossip</c> begins with the creature, so its
    /// first value alone would keep the DELETE of a menu without the INSERT<br/>
    /// - of the other INSERTs the rows whose first value is one of the ids<br/>
    /// - the other statements whose conditions name one of the ids
    /// </summary>
    public static IEnumerable<string> Filter(IReadOnlyList<SqlDumpStatement> statements, IReadOnlySet<long> ids)
    {
        for (int i = 0; i < statements.Count; ++i)
        {
            var statement = statements[i];
            if (i + 1 < statements.Count && statement.IsReplacedBy(statements[i + 1]))
            {
                var insert = statements[++i];
                if (statement.HasConditionOf(ids) || insert.RowsOf(ids) != null)
                    foreach (var line in statement.Lines.Concat(insert.Lines))
                        yield return line;
            }
            else if (statement.Of(ids) is { } kept)
                foreach (var line in kept)
                    yield return line;
        }
    }

    /// <summary>Several rows can be of several DELETEs: the dumper of the gossip menus writes one for each menu, and then all rows at once.
    /// But conditions are always written for one source, and their rows begin with its type.</summary>
    private bool IsReplacedBy(SqlDumpStatement next) => Is(Delete) && next.Is(Insert) && next.Table == Table && (next.RowCount == 1 || Table == ConditionsTable);

    /// <returns>null = it is not about them</returns>
    private IReadOnlyList<string>? Of(IReadOnlySet<long> ids) => isComment ? lines : Is(Insert) ? RowsOf(ids) : HasConditionOf(ids) ? lines : null;

    private bool HasConditionOf(IReadOnlySet<long> ids) => IdsOfConditions(lines).Any(ids.Contains);

    /// <returns>the INSERT with only the rows of the ids, null = there are none</returns>
    private IReadOnlyList<string>? RowsOf(IReadOnlySet<long> ids)
    {
        var head = lines.TakeWhile(l => !RowLineRegex().IsMatch(l)).ToList();
        var rows = lines.Skip(head.Count).Select(l => RowLineRegex().Match(l))
            .Where(m => m.Success && RowStartRegex().Match(m.Groups["row"].Value) is { Success: true } start && ids.Contains(long.Parse(start.Groups["id"].Value))).ToList();
        if (rows.Count == 0)
            return InlineRowId is { } inline && ids.Contains(inline) ? lines : null;
        for (int i = 0; i < rows.Count; ++i)
        {
            var comment = rows[i].Groups["comment"] is { Success: true } text ? " " + text.Value : "";
            head.Add(rows[i].Groups["row"].Value + (i == rows.Count - 1 ? ";" : ",") + comment);
        }
        return head;
    }

    [GeneratedRegex(@"\bWHERE\b(?<condition>[^;]*)", RegexOptions.IgnoreCase)]
    private static partial Regex WhereRegex();
    [GeneratedRegex(@"(?<![\w.@])-?\d+(?![\w.])")]
    private static partial Regex NumberRegex();
    [GeneratedRegex(@"^\s*\(\s*(?<id>-?\d+)\s*,")]
    private static partial Regex RowStartRegex();
    [GeneratedRegex(@"^(?<row>\s*\(.*\))\s*(?<end>[,;])\s*(?<comment>--.*)?$")]
    private static partial Regex RowLineRegex();
    [GeneratedRegex(@"\bVALUES\s*\(\s*(?<id>-?\d+)\s*,", RegexOptions.IgnoreCase)]
    private static partial Regex InlineRowRegex();
    [GeneratedRegex(@"^\s*(?:DELETE\s+FROM|INSERT\s+(?:IGNORE\s+)?INTO|UPDATE)\s+`?(?<table>\w+)`?", RegexOptions.IgnoreCase)]
    private static partial Regex TableRegex();
}
