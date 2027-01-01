using System;
using System.Collections.Generic;
using System.Globalization;
using WDE.Common.Services.QueryParser.Models;

namespace WDE.SqlInterpreter.Extensions
{
    public static class StringExtensions
    {
        public static bool IsStringLiteral(this string? str)
        {
            if (str == null)
                return false;
            if (str.StartsWith('`') ||
                str.StartsWith('"') ||
                str.StartsWith('\''))
                return true;
            return false;
        }
    
        public static string? DropQuotes(this string? quotedText)
        {
            if (quotedText == null)
                return null;
            if (quotedText.StartsWith('`') ||
                quotedText.StartsWith('"') ||
                quotedText.StartsWith('\''))
                return quotedText.Substring(1, quotedText.Length - 2);
            return quotedText;
        }
    
        public static object? ToType(this string? str, Dictionary<string, object> variables)
        {
            if (str == null)
                return null;
            if (str == "NULL")
                return null;
            if (str.StartsWith("@") && variables.TryGetValue(str, out var variable))
                return variable;
            if (str.Contains('@') && !str.IsStringLiteral() && TryCombine(str, variables, out var sum))
                return sum;
            if (str.StartsWith("@"))
                return str;
            if (str.IsStringLiteral())
                return str.DropQuotes();
            if (long.TryParse(str, out var lng))
                return lng;
            if (ulong.TryParse(str, out var ulng))
                return ulng;
            if (float.TryParse(str, out var flt))
                return flt;
            if (str.StartsWith("FROM_UNIXTIME(") && long.TryParse(str.Substring(14, str.Length - 15), out var unixTime))
                return unixTime;
            // (one hex literal alone can be binary data)
            if (str.AsSpan().ContainsAny('+', '*', '|') && TryCombine(str, variables, out var number))
                return number;
            return new UnknownSqlThing(str);
        }

        /// <summary>Flags, sums and products of variables and numbers: 0x20|0x40, @GUID+3, -(@GUID+3), @ENTRY*100+1</summary>
        private static bool TryCombine(ReadOnlySpan<char> text, Dictionary<string, object> variables, out long result)
        {
            if (LastOutside(text, '|') is > 0 and var or)
            {
                result = 0;
                if (!TryCombine(text[..or], variables, out var left) || !TryCombine(text[(or + 1)..], variables, out var right))
                    return false;
                result = left | right;
                return true;
            }
            return TryAdd(text, variables, out result);
        }

        private static bool TryAdd(ReadOnlySpan<char> text, Dictionary<string, object> variables, out long sum)
        {
            sum = 0;
            text = text.Trim();
            if (text.IsEmpty)
                return false;
            var sign = 1;
            while (!text.IsEmpty)
            {
                if (text[0] is '+' or '-')
                {
                    sign = text[0] == '-' ? -1 : 1;
                    text = text[1..].TrimStart();
                }
                int length = TermLength(text);
                if (length == 0 || !TryReadTerm(text[..length].Trim(), variables, out var term))
                    return false;
                sum += sign * term;
                text = text[length..];
            }
            return true;
        }

        private static int TermLength(ReadOnlySpan<char> text)
        {
            int depth = 0;
            for (int i = 0; i < text.Length; ++i)
            {
                if (text[i] == '(')
                    ++depth;
                else if (text[i] == ')')
                    --depth;
                else if (depth == 0 && text[i] is '+' or '-')
                    return i;
            }
            return depth == 0 ? text.Length : 0;
        }

        /// <summary>The last one which is not in parentheses</summary>
        private static int LastOutside(ReadOnlySpan<char> term, char what)
        {
            int depth = 0;
            for (int i = term.Length - 1; i >= 0; --i)
            {
                if (term[i] == ')')
                    ++depth;
                else if (term[i] == '(')
                    --depth;
                else if (depth == 0 && term[i] == what)
                    return i;
            }
            return -1;
        }

        private static bool TryReadTerm(ReadOnlySpan<char> term, Dictionary<string, object> variables, out long value)
        {
            value = 0;
            if (LastOutside(term, '*') is > 0 and var times)
            {
                if (!TryReadTerm(term[..times].Trim(), variables, out var left) || !TryReadTerm(term[(times + 1)..].Trim(), variables, out var right))
                    return false;
                value = left * right;
                return true;
            }
            if (term.Length > 2 && term[0] == '(' && term[^1] == ')')
                return TryCombine(term[1..^1], variables, out value);
            if (term.IsEmpty || term[0] != '@')
                return term.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    ? long.TryParse(term[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value)
                    : long.TryParse(term, NumberStyles.None, CultureInfo.InvariantCulture, out value);
            if (!variables.TryGetValue(term.ToString(), out var variable) || variable is not long number)
                return false;
            value = number;
            return true;
        }
    }
}