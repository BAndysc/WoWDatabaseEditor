using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace WDE.CMMySqlDatabase.Sqlite;

/// <summary>One statement SQLite understands</summary>
/// <param name="Sql">Text of the statement, session variables are its parameters</param>
/// <param name="AssignedVariable">The session variable which gets the (only) value the statement returns, or null</param>
/// <param name="Variables">Session variables used by the statement, in the form they have in <paramref name="Sql"/></param>
public record SqliteStatement(string Sql, string? AssignedVariable, IReadOnlyList<string> Variables);

/// <summary>
/// The editor writes queries for MySQL. They are shown, saved and shared that way also when the world database is an SQLite
/// file, so they are translated only when they are executed. It covers what the editor generates and what is common in
/// queries written by hand; anything else is left as it is, for SQLite to accept it or to report it.
/// </summary>
public static class MySqlToSqliteTranslator
{
    private enum TokenType
    {
        Space, // comments as well
        Word,
        Number,
        String,
        QuotedName,
        Variable,
        Symbol
    }

    private readonly record struct Token(TokenType Type, string Text)
    {
        public bool Is(string word) => Type is TokenType.Word or TokenType.Symbol && Text.Equals(word, StringComparison.OrdinalIgnoreCase);
        public static implicit operator Token(string symbol) => new(TokenType.Symbol, symbol);
    }

    // SQLite allows expressions 1000 levels deep and each OR of a chain is one level
    private const int MaxChainOfOrs = 200;

    // these are about the session or are made by the executor: a script is always one transaction
    private static readonly string[] IgnoredStatements = { "START", "BEGIN", "COMMIT", "LOCK", "UNLOCK", "USE" };

    private const string ColumnsOfAllTables =
        "(SELECT m.name AS TABLE_NAME, c.name AS COLUMN_NAME, 'main' AS TABLE_SCHEMA, c.cid + 1 AS ORDINAL_POSITION, " +
        "c.dflt_value AS COLUMN_DEFAULT, CASE WHEN c.\"notnull\" THEN 'NO' ELSE 'YES' END AS IS_NULLABLE, c.type AS DATA_TYPE, " +
        "c.type AS COLUMN_TYPE, CASE WHEN c.pk > 0 THEN 'PRI' ELSE '' END AS COLUMN_KEY " +
        "FROM sqlite_master m JOIN pragma_table_info(m.name) c WHERE m.type = 'table' AND m.name NOT LIKE 'sqlite!_%' ESCAPE '!')";

    private const string AllTables =
        "(SELECT name AS TABLE_NAME, 'main' AS TABLE_SCHEMA FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite!_%' ESCAPE '!')";

    public static List<SqliteStatement> Translate(string script)
    {
        var statements = new List<SqliteStatement>();
        var tokens = new List<Token>();
        foreach (var token in Tokenize(script))
        {
            if (token.Is(";"))
            {
                TranslateStatement(tokens, statements);
                tokens.Clear();
            }
            else if (token.Type != TokenType.Space || (tokens.Count > 0 && tokens[^1].Type != TokenType.Space))
                tokens.Add(token.Type == TokenType.Space ? new Token(TokenType.Space, " ") : token);
        }
        TranslateStatement(tokens, statements);
        return statements;
    }

    private static void TranslateStatement(List<Token> tokens, List<SqliteStatement> output)
    {
        while (tokens.Count > 0 && tokens[^1].Type == TokenType.Space)
            tokens.RemoveAt(tokens.Count - 1);
        if (tokens.Count == 0)
            return;

        var first = tokens[0];
        if (IgnoredStatements.Any(first.Is))
            return;

        // it would have to undo only a part of the script
        if (first.Is("ROLLBACK"))
            throw new NotSupportedException("ROLLBACK inside a query is not supported with an SQLite database");

        if (first.Is("SET"))
        {
            foreach (var assignment in Split(tokens.Skip(1), ","))
            {
                if (TryGetAssignment(assignment, true, out var variable, out var value))
                    output.Add(Build(value.Prepend(new Token(TokenType.Space, " ")).Prepend(new Token(TokenType.Word, "SELECT")).ToList(), variable));
                // others are settings of the MySQL connection: NAMES, FOREIGN_KEY_CHECKS, @@SESSION...
            }
            return;
        }

        if (first.Is("SELECT") && TryGetAssignment(tokens.Skip(1).ToList(), false, out var selected, out var rest))
        {
            output.Add(Build(rest.Prepend(new Token(TokenType.Space, " ")).Prepend(first).ToList(), selected));
            return;
        }

        if (first.Is("SHOW") && tokens.Count > 2 && tokens[2].Is("TABLES"))
        {
            var like = tokens.Skip(3).ToList();
            var show = new List<Token> { "SELECT TABLE_NAME FROM ", AllTables };
            if (like.Any(t => t.Is("LIKE")))
            {
                show.Add(" WHERE TABLE_NAME");
                show.AddRange(like);
            }
            show.Add(" ORDER BY TABLE_NAME");
            output.Add(Build(show, null));
            return;
        }

        if (first.Is("TRUNCATE"))
        {
            var table = tokens.Last(t => t.Type is TokenType.Word or TokenType.QuotedName);
            output.Add(Build(new List<Token> { "DELETE FROM ", table }, null));
            return;
        }

        output.Add(Build(tokens, null));
    }

    /// <summary>`@name := value`, and `@name = value` in SET (in SELECT it compares)</summary>
    private static bool TryGetAssignment(List<Token> tokens, bool isSet, out string variable, out List<Token> value)
    {
        variable = "";
        value = tokens;
        int i = tokens.FindIndex(t => t.Type != TokenType.Space);
        if (i < 0 || tokens[i].Type != TokenType.Variable)
            return false;
        int sign = tokens.FindIndex(i + 1, t => t.Type != TokenType.Space);
        if (sign < 0 || !(tokens[sign].Is(":=") || (isSet && tokens[sign].Is("="))))
            return false;
        variable = tokens[i].Text;
        value = tokens.Skip(sign + 1).SkipWhile(t => t.Type == TokenType.Space).ToList();
        return true;
    }

    private static SqliteStatement Build(List<Token> tokens, string? assignedVariable)
    {
        tokens = BalanceOrs(tokens, 0, tokens.Count);

        var sb = new StringBuilder();
        var variables = new List<string>();
        bool isInsert = tokens[0].Is("INSERT");
        bool afterDuplicateKey = false;
        for (int i = 0; i < tokens.Count; ++i)
        {
            var token = tokens[i];
            switch (token.Type)
            {
                case TokenType.String:
                    AppendString(sb, token.Text);
                    if (token.Text.Contains('\\') && Previous(tokens, i).Is("LIKE"))
                        sb.Append(" ESCAPE '\\'");
                    continue;
                case TokenType.Variable:
                    sb.Append(token.Text);
                    if (!variables.Contains(token.Text))
                        variables.Add(token.Text);
                    continue;
                case TokenType.QuotedName:
                case TokenType.Word when Previous(tokens, i).Is("."):
                    if (IsInformationSchema(token.Text) && Next(tokens, i, out var dot).Is("."))
                    {
                        var name = Next(tokens, dot, out var end);
                        if (Unquote(name.Text).Equals("COLUMNS", StringComparison.OrdinalIgnoreCase))
                            sb.Append(ColumnsOfAllTables);
                        else if (Unquote(name.Text).Equals("TABLES", StringComparison.OrdinalIgnoreCase))
                            sb.Append(AllTables);
                        else
                            goto default;
                        i = end;
                        continue;
                    }
                    goto default;
                case TokenType.Word when IsInformationSchema(token.Text) && Next(tokens, i, out _).Is("."):
                    goto case TokenType.QuotedName;
                case TokenType.Word when token.Is("IGNORE") && (Previous(tokens, i).Is("INSERT") || Previous(tokens, i).Is("UPDATE")):
                    sb.Append("OR IGNORE");
                    continue;
                case TokenType.Word when isInsert && token.Is("DUPLICATE") && Previous(tokens, i).Is("ON"):
                    // KEY UPDATE
                    Next(tokens, i, out var key);
                    Next(tokens, key, out i);
                    sb.Append("CONFLICT DO UPDATE SET");
                    afterDuplicateKey = true;
                    continue;
                case TokenType.Word when afterDuplicateKey && token.Is("VALUES") && Next(tokens, i, out var open).Is("("):
                    sb.Append("excluded.").Append(Next(tokens, open, out var column).Text);
                    Next(tokens, column, out i);
                    continue;
                case TokenType.Word when token.Is("RLIKE"):
                    sb.Append("REGEXP");
                    continue;
                case TokenType.Word when token.Is("LAST_INSERT_ID"):
                    sb.Append("last_insert_rowid");
                    continue;
                case TokenType.Word when token.Is("DIV"):
                    sb.Append('/');
                    continue;
                case TokenType.Word when token.Is("MOD") && !Next(tokens, i, out _).Is("("):
                    sb.Append('%');
                    continue;
                case TokenType.Symbol when token.Text == "&&":
                    sb.Append(" AND ");
                    continue;
                case TokenType.Symbol when token.Text == "||":
                    sb.Append(" OR ");
                    continue;
                case TokenType.Symbol when token.Text == "<=>":
                    sb.Append(" IS ");
                    continue;
                case TokenType.Symbol when token.Text == "/":
                    // it is not a division of integers in MySQL
                    sb.Append("* 1.0 /");
                    continue;
                default:
                    sb.Append(token.Text);
                    continue;
            }
        }
        return new SqliteStatement(sb.ToString(), assignedVariable, variables);
    }

    private static bool IsInformationSchema(string name) => Unquote(name).Equals("information_schema", StringComparison.OrdinalIgnoreCase);

    private static string Unquote(string name) => name.Trim('`');

    private static Token Previous(List<Token> tokens, int i)
    {
        do i--; while (i >= 0 && tokens[i].Type == TokenType.Space);
        return i >= 0 ? tokens[i] : default;
    }

    private static Token Next(List<Token> tokens, int i, out int index)
    {
        do i++; while (i < tokens.Count && tokens[i].Type == TokenType.Space);
        index = i;
        return i < tokens.Count ? tokens[i] : default;
    }

    private static void AppendString(StringBuilder sb, string value)
    {
        // a text of an SQLite query can't have \0
        sb.Append('\'').Append(value.Replace("\0", "").Replace("'", "''")).Append('\'');
    }

    /// <summary>
    /// The editor deletes and selects many rows with `key1 OR key2 OR key3...`. For the parser it is as deep as it is long
    /// and SQLite has a limit, so a long chain gets parentheses which make it a balanced tree.
    /// </summary>
    private static List<Token> BalanceOrs(List<Token> tokens, int start, int end)
    {
        var output = new List<Token>(end - start);
        // operands of the chain found so far at this level
        var operands = new List<List<Token>>();
        var ors = new List<Token>();
        var current = new List<Token>();
        // a chain can start only after one of these
        int prefix = 0;

        void Flush()
        {
            if (operands.Count >= MaxChainOfOrs)
            {
                output.AddRange(operands[0].Take(prefix));
                operands[0].RemoveRange(0, prefix);
                operands.Add(current);
                AppendBalanced(output, operands, 0, operands.Count);
            }
            else
            {
                for (int i = 0; i < operands.Count; ++i)
                {
                    output.AddRange(operands[i]);
                    output.Add(ors[i]);
                }
                output.AddRange(current);
            }
            operands.Clear();
            ors.Clear();
            current = new List<Token>();
            prefix = 0;
        }

        for (int i = start; i < end; ++i)
        {
            var token = tokens[i];
            if (token.Is("("))
            {
                int close = FindClosing(tokens, i, end);
                current.Add(token);
                current.AddRange(BalanceOrs(tokens, i + 1, close));
                if (close < end)
                    current.Add(tokens[close]);
                i = close;
            }
            else if (token.Is("OR") || token.Is("||"))
            {
                operands.Add(current);
                ors.Add(token);
                current = new List<Token>();
            }
            else if (EndsExpression(token))
            {
                Flush();
                current.Add(token);
                prefix = 1;
            }
            else
                current.Add(token);
        }
        Flush();
        return output;
    }

    private static bool EndsExpression(Token token) =>
        token.Is(",") || token.Is("WHERE") || token.Is("ON") || token.Is("HAVING") || token.Is("SELECT") || token.Is("ORDER") ||
        token.Is("GROUP") || token.Is("LIMIT") || token.Is("UNION") || token.Is("FROM") || token.Is("SET") || token.Is("JOIN") ||
        token.Is("LEFT") || token.Is("INNER") || token.Is("CROSS") || token.Is("CASE") || token.Is("WHEN") || token.Is("THEN") ||
        token.Is("ELSE") || token.Is("END") || token.Is("AS");

    private static void AppendBalanced(List<Token> output, List<List<Token>> operands, int from, int to)
    {
        if (to - from == 1)
        {
            output.AddRange(operands[from]);
            return;
        }
        int middle = (from + to) / 2;
        output.Add(" (");
        AppendBalanced(output, operands, from, middle);
        output.Add(" OR ");
        AppendBalanced(output, operands, middle, to);
        output.Add(") ");
    }

    private static int FindClosing(List<Token> tokens, int open, int end)
    {
        int depth = 0;
        for (int i = open; i < end; ++i)
        {
            if (tokens[i].Is("("))
                depth++;
            else if (tokens[i].Is(")") && --depth == 0)
                return i;
        }
        return end;
    }

    private static IEnumerable<List<Token>> Split(IEnumerable<Token> tokens, string separator)
    {
        var part = new List<Token>();
        int depth = 0;
        foreach (var token in tokens)
        {
            if (token.Is("("))
                depth++;
            else if (token.Is(")"))
                depth--;
            if (depth == 0 && token.Is(separator))
            {
                yield return part;
                part = new List<Token>();
            }
            else
                part.Add(token);
        }
        yield return part;
    }

    private static IEnumerable<Token> Tokenize(string text)
    {
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            char next = i + 1 < text.Length ? text[i + 1] : '\0';
            int start = i;
            if (char.IsWhiteSpace(c))
            {
                while (i < text.Length && char.IsWhiteSpace(text[i]))
                    i++;
                yield return new Token(TokenType.Space, " ");
            }
            // MySQL needs a white space after --, `5--3` is a subtraction
            else if (c == '#' || (c == '-' && next == '-' && (i + 2 >= text.Length || char.IsWhiteSpace(text[i + 2]))))
            {
                while (i < text.Length && text[i] != '\n')
                    i++;
                yield return new Token(TokenType.Space, " ");
            }
            else if (c == '/' && next == '*')
            {
                int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + 2;
                yield return new Token(TokenType.Space, " ");
            }
            else if (c is '\'' or '"')
            {
                yield return new Token(TokenType.String, ReadString(text, ref i));
            }
            else if (c == '`')
            {
                i = text.IndexOf('`', i + 1);
                i = i < 0 ? text.Length : i + 1;
                yield return new Token(TokenType.QuotedName, text[start..i]);
            }
            else if (c == '@' && next != '@')
            {
                i++;
                while (i < text.Length && IsWordCharacter(text[i]))
                    i++;
                yield return new Token(TokenType.Variable, text[start..i].ToLowerInvariant().Replace('$', '_'));
            }
            else if (char.IsDigit(c) || (c == '.' && char.IsDigit(next)))
            {
                i = ReadNumber(text, i);
                // names can start with a digit
                bool isName = i < text.Length && IsWordCharacter(text[i]);
                while (i < text.Length && IsWordCharacter(text[i]))
                    i++;
                yield return isName ? new Token(TokenType.QuotedName, $"`{text[start..i]}`") : new Token(TokenType.Number, text[start..i]);
            }
            else if (IsWordCharacter(c))
            {
                while (i < text.Length && IsWordCharacter(text[i]))
                    i++;
                yield return new Token(TokenType.Word, text[start..i]);
            }
            else
            {
                i += SymbolLength(text.AsSpan(i));
                yield return new Token(TokenType.Symbol, text[start..i]);
                // -- without a space is a comment for SQLite
                if (c == '-' && next == '-')
                    yield return new Token(TokenType.Space, " ");
            }
        }
    }

    private static int SymbolLength(ReadOnlySpan<char> text)
    {
        if (text.StartsWith("<=>"))
            return 3;
        if (text.StartsWith(":=") || text.StartsWith("&&") || text.StartsWith("||") || text.StartsWith("<=") || text.StartsWith(">=") ||
            text.StartsWith("<>") || text.StartsWith("!=") || text.StartsWith("<<") || text.StartsWith(">>") || text.StartsWith("@@"))
            return 2;
        return 1;
    }

    private static int ReadNumber(string text, int i)
    {
        if (text[i] == '0' && i + 2 < text.Length && text[i + 1] is 'x' or 'X' && char.IsAsciiHexDigit(text[i + 2]))
        {
            i += 2;
            while (i < text.Length && char.IsAsciiHexDigit(text[i]))
                i++;
            return i;
        }
        while (i < text.Length && (char.IsDigit(text[i]) || text[i] == '.'))
            i++;
        if (i < text.Length && text[i] is 'e' or 'E')
        {
            int exponent = i + 1;
            if (exponent < text.Length && text[exponent] is '+' or '-')
                exponent++;
            if (exponent < text.Length && char.IsDigit(text[exponent]))
            {
                i = exponent;
                while (i < text.Length && char.IsDigit(text[i]))
                    i++;
            }
        }
        return i;
    }

    private static string ReadString(string text, ref int i)
    {
        char quote = text[i++];
        var sb = new StringBuilder();
        while (i < text.Length)
        {
            char c = text[i++];
            if (c == quote)
            {
                if (i >= text.Length || text[i] != quote)
                    return sb.ToString();
                i++;
                sb.Append(quote);
            }
            else if (c == '\\' && i < text.Length)
            {
                char escaped = text[i++];
                switch (escaped)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case '0': sb.Append('\0'); break;
                    case 'Z': sb.Append('\x1A'); break;
                    // these are for LIKE
                    case '%': sb.Append("\\%"); break;
                    case '_': sb.Append("\\_"); break;
                    default: sb.Append(escaped); break;
                }
            }
            else
                sb.Append(c);
        }
        throw new FormatException("A text in the query is not closed");
    }

    private static bool IsWordCharacter(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';
}
