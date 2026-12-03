using System;
using System.Collections.Generic;
using System.Text;

namespace WDE.Mcp.Tools.Sql;

/// <summary>
/// Decides whether a query given to sql_select is really read-only. A prefix check was not enough:
/// "SELECT 1; INSERT ..." ran the INSERT, "SELECT ... INTO OUTFILE" writes a file on the database host and
/// "WITH x AS (...) DELETE ..." starts with an allowed word.
/// </summary>
public static class SqlReadOnlyGuard
{
    private static readonly HashSet<string> AllowedFirstWords = new(StringComparer.OrdinalIgnoreCase)
        { "select", "show", "explain", "describe", "desc", "with", "table", "values" };

    private static readonly HashSet<string> StatementVerbs = new(StringComparer.OrdinalIgnoreCase)
        { "select", "table", "values", "update", "delete", "insert", "replace" };

    /// <summary>null when the query is a single read-only statement, otherwise the reason it is refused.</summary>
    public static string? Check(string query)
    {
        var code = StripLiteralsAndComments(query);
        var tokens = Tokenize(code);
        if (tokens.Count == 0)
            return "The query is empty.";

        // exactly one statement: a ';' may only end the query
        for (int i = 0; i < tokens.Count; ++i)
        {
            if (tokens[i] == ";" && i != tokens.Count - 1)
                return "Only a single statement is allowed here (found ';' followed by another statement); use sql_execute for mutations.";
        }

        if (!AllowedFirstWords.Contains(tokens[0]))
            return "Only SELECT/SHOW/EXPLAIN/DESCRIBE queries are allowed here; use sql_execute for mutations.";

        for (int i = 0; i + 1 < tokens.Count; ++i)
        {
            if (tokens[i].Equals("into", StringComparison.OrdinalIgnoreCase) &&
                (tokens[i + 1].Equals("outfile", StringComparison.OrdinalIgnoreCase) ||
                 tokens[i + 1].Equals("dumpfile", StringComparison.OrdinalIgnoreCase)))
                return "SELECT ... INTO OUTFILE/DUMPFILE writes files and is not allowed here.";
        }

        // EXPLAIN ANALYZE executes the statement - also for UPDATE/DELETE
        if (tokens[0].Equals("explain", StringComparison.OrdinalIgnoreCase) || tokens[0].Equals("desc", StringComparison.OrdinalIgnoreCase) ||
            tokens[0].Equals("describe", StringComparison.OrdinalIgnoreCase))
        {
            int depth = 0;
            for (int i = 1; i < tokens.Count; ++i)
            {
                var t = tokens[i];
                if (t == "(") depth++;
                else if (t == ")") depth--;
                else if (depth == 0 && (t.Equals("update", StringComparison.OrdinalIgnoreCase) || t.Equals("delete", StringComparison.OrdinalIgnoreCase) ||
                                        t.Equals("insert", StringComparison.OrdinalIgnoreCase) || t.Equals("replace", StringComparison.OrdinalIgnoreCase)))
                    return $"EXPLAIN of {t.ToUpperInvariant()} is not allowed here (EXPLAIN ANALYZE would run it); use sql_execute for mutations.";
            }
            return null;
        }

        // WITH cte AS (...) <verb>: the verb outside all parentheses decides
        if (tokens[0].Equals("with", StringComparison.OrdinalIgnoreCase))
        {
            int depth = 0;
            for (int i = 1; i < tokens.Count; ++i)
            {
                var t = tokens[i];
                if (t == "(") depth++;
                else if (t == ")") depth--;
                else if (depth == 0 && StatementVerbs.Contains(t))
                {
                    if (t.Equals("select", StringComparison.OrdinalIgnoreCase) ||
                        t.Equals("table", StringComparison.OrdinalIgnoreCase) ||
                        t.Equals("values", StringComparison.OrdinalIgnoreCase))
                        return null;
                    return $"WITH ... {t.ToUpperInvariant()} modifies data; use sql_execute for mutations.";
                }
            }
            return "Could not find the SELECT of the WITH query.";
        }

        return null;
    }

    /// <summary>Replaces string literals, quoted identifiers and comments with a space, so that their contents
    /// (a ';' in a text, a word in a comment) are not taken for code. MySQL's executable comments
    /// (/*! ... */) ARE code and are kept.</summary>
    private static string StripLiteralsAndComments(string s)
    {
        var sb = new StringBuilder(s.Length);
        int i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            if (c is '\'' or '"' or '`')
            {
                char quote = c;
                i++;
                while (i < s.Length)
                {
                    if (s[i] == '\\' && quote != '`' && i + 1 < s.Length) { i += 2; continue; }
                    if (s[i] == quote)
                    {
                        if (i + 1 < s.Length && s[i + 1] == quote) { i += 2; continue; } // doubled quote
                        i++;
                        break;
                    }
                    i++;
                }
                sb.Append(' ');
            }
            else if (c == '#' || (c == '-' && i + 1 < s.Length && s[i + 1] == '-' &&
                                  (i + 2 >= s.Length || char.IsWhiteSpace(s[i + 2]))))
            {
                while (i < s.Length && s[i] != '\n')
                    i++;
                sb.Append(' ');
            }
            else if (c == '/' && i + 1 < s.Length && s[i + 1] == '*')
            {
                bool executable = i + 2 < s.Length && s[i + 2] == '!';
                if (executable)
                {
                    // keep the contents, drop the markers (and an optional version number)
                    i += 3;
                    while (i < s.Length && char.IsDigit(s[i]))
                        i++;
                    sb.Append(' ');
                    continue;
                }
                i += 2;
                while (i + 1 < s.Length && !(s[i] == '*' && s[i + 1] == '/'))
                    i++;
                i = Math.Min(s.Length, i + 2);
                sb.Append(' ');
            }
            else if (c == '*' && i + 1 < s.Length && s[i + 1] == '/')
            {
                // end of an executable comment
                i += 2;
                sb.Append(' ');
            }
            else
            {
                sb.Append(c);
                i++;
            }
        }
        return sb.ToString();
    }

    private static List<string> Tokenize(string code)
    {
        var tokens = new List<string>();
        int i = 0;
        while (i < code.Length)
        {
            char c = code[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (char.IsLetterOrDigit(c) || c == '_' || c == '@' || c == '$')
            {
                int start = i;
                while (i < code.Length && (char.IsLetterOrDigit(code[i]) || code[i] is '_' or '@' or '$' or '.'))
                    i++;
                tokens.Add(code[start..i]);
                continue;
            }
            tokens.Add(c.ToString());
            i++;
        }
        // a trailing ';' (or several) is fine
        while (tokens.Count > 1 && tokens[^1] == ";" && tokens[^2] == ";")
            tokens.RemoveAt(tokens.Count - 1);
        return tokens;
    }
}
