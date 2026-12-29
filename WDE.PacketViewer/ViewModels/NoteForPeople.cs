using System.Text.RegularExpressions;

namespace WDE.PacketViewer.ViewModels;

/// <summary>The notes name the MCP tools and the kinds of suggestions, for who works with these. People see the names of the window instead.</summary>
internal static partial class NoteForPeople
{
    public static string Of(string note)
    {
        note = KindToLookAt().Replace(note, kind => $" (see '{NameOf(kind)}')");
        note = ToolOfKind().Replace(note, kind => $"the list '{NameOf(kind)}'");
        note = OnlyATool().Replace(note, "");
        note = ApplyTool().Replace(note, "the suggestion of the spell target");
        return Tool().Replace(note, tool => tool.Value switch
        {
            "sniff_events" => "the packets",
            "sniff_scene_draft" => "a scene",
            "sniff_verify_scene" => "the scene in the sniff",
            "sniff_extract_candidates" => "the suggestions",
            "sniff_creature_draft" => "the suggestion of the script",
            "spell_info" => "the page of the spell",
            _ => tool.Value
        });
    }

    private static string NameOf(Match kind) => new SniffSuggestionCategory(kind.Groups["kind"].Value, null).Name;

    [GeneratedRegex(@" \((?:sniff_extract_candidates, |see the suggestions of the )?kind '?(?<kind>\w+)'?\)")]
    private static partial Regex KindToLookAt();

    [GeneratedRegex(@"sniff_extract_candidates of the kind (?<kind>\w+)")]
    private static partial Regex ToolOfKind();

    [GeneratedRegex(@" \((?:sniff_\w+|smart_script_get|spell_info)\)")]
    private static partial Regex OnlyATool();

    [GeneratedRegex(@"sniff_apply_candidates with '[^']+'")]
    private static partial Regex ApplyTool();

    [GeneratedRegex(@"\b(?:sniff_\w+|spell_info)\b")]
    private static partial Regex Tool();
}
