using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Tasks;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.ViewModels;

/// <summary>Writes suggestions as SQL, or as what was seen.</summary>
/// <param name="scripts">for the drafts</param>
internal sealed class SniffSuggestionTexts(ScriptSuggestions scripts)
{
    private const int MaxPreviews = 40;
    private static readonly JsonSerializerOptions DraftFormat = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>For the preview: nothing takes ids of the user.</summary>
    /// <param name="items">the selected ones</param>
    /// <param name="isWanted">false = the user selected something else in the meantime</param>
    /// <returns>null = it is not wanted any more</returns>
    public async Task<string?> Preview(IReadOnlyList<SniffSuggestionViewModel> items, Func<bool> isWanted)
    {
        var text = new StringBuilder();
        foreach (var item in items.Take(MaxPreviews))
        {
            string description;
            try
            {
                description = await Describe(item.Candidate);
            }
            catch (McpToolException e)
            {
                description = "-- the script tool does not take the draft: " + e.Message.Replace("\n", "\n-- ");
            }
            if (text.Length > 0 && description.Length > 0)
                text.Append("\n\n");
            text.Append(description);
            if (!isWanted())
                return null;
        }
        if (items.Count > MaxPreviews)
            text.Append($"\n\n-- and {items.Count - MaxPreviews} more");
        return text.ToString();
    }

    private async Task<string> Describe(SniffCandidate candidate)
    {
        if (candidate.CreateQuery is { } create)
        {
            var query = (await create(false))?.QueryString.Trim() ?? "-- not supported on this core";
            return !candidate.NeedsQueryFirst ? query
                : $"{query}\n\n-- drafts which need the rows above and are not applied with them: open them in the script editor afterwards\n{await scripts.SqlOfDrafts(candidate) ?? TextOf(candidate.Drafts)}";
        }
        if (await scripts.SqlOfDrafts(candidate) is { } sql)
            return $"-- a draft: the script editor adds it to the script which is there\n{sql}";
        if (candidate.Drafts.Count > 0)
            return TextOf(candidate.Drafts);
        // (the summary and the notes tell it in words)
        return candidate is { Summary.Count: 0, Notes.Count: 0 } && candidate.Details is { } details ? "-- what was seen\n" + JsonSerializer.Serialize(details, DraftFormat) : "";
    }

    private static string TextOf(IReadOnlyList<SniffScriptDraft> drafts) => string.Join("\n\n", drafts.Select(draft => $"-- a draft of a script, as {draft.Tool} takes it\n" + draft.ToReadableText()));

    /// <summary>To execute: new spawns and paths get ids of the user.</summary>
    /// <param name="items">all have SQL</param>
    public static async Task<string> Sql(IReadOnlyList<SniffSuggestionViewModel> items)
    {
        var sql = new StringBuilder();
        foreach (var item in items)
            if (await item.Candidate.CreateQuery!(true) is { } query && !string.IsNullOrWhiteSpace(query.QueryString))
                sql.Append("-- ").Append(item.Candidate.Title.Replace('\n', ' ')).Append('\n').Append(query.QueryString.Trim()).Append("\n\n");
        return sql.ToString();
    }
}
