using System;
using System.Text.RegularExpressions;

namespace WDE.Common.Services.Mcp;

/// <summary>The filters of the search tools: a regex, or a plain text when it is no valid one. The case doesn't matter.</summary>
public static class McpTextFilter
{
    private static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(1);

    /// <returns>an empty filter lets everything through, others no missing text</returns>
    public static Func<string?, bool> Of(string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
            return static _ => true;
        try
        {
            var regex = new Regex(filter, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MaxTime);
            return text => text != null && IsMatch(regex, text);
        }
        catch (ArgumentException)
        {
            return text => text != null && text.Contains(filter, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static bool IsMatch(Regex regex, string text)
    {
        try
        {
            return regex.IsMatch(text);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }
}
