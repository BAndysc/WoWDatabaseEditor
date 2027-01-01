using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using WDE.Common.Types;
using WDE.MVVM;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.ViewModels;

/// <summary>A row of the list: one suggestion, or all of a creature together.</summary>
public abstract class SniffSuggestionRow : ObservableBase
{
    private bool isExpanded;

    protected SniffSuggestionRow(SniffSuggestionCategory category) => Category = category;

    public SniffSuggestionCategory Category { get; }
    public virtual ImageUri Icon => Category.Icon;
    public abstract string Name { get; }
    public abstract string Detail { get; }
    public abstract ExtractionConfidence Confidence { get; }
    public abstract IReadOnlyList<SniffSuggestionViewModel> Items { get; }
    public abstract bool? IsChecked { get; set; }

    public bool IsExpanded
    {
        get => isExpanded;
        set => SetProperty(ref isExpanded, value);
    }

    /// <summary>The same when the list is made again</summary>
    public abstract string Key { get; }
    /// <summary>The row which this one is below of</summary>
    public SniffSuggestionParent? Parent { get; protected set; }
    /// <summary>The row with the arrow which hides this one, or shows it</summary>
    public SniffSuggestionParent? Group => IsGroup ? this as SniffSuggestionParent : Parent?.Group;
    /// <summary>What it does, or what happens, in words</summary>
    public virtual IReadOnlyList<string> Summary => [];
    /// <summary>The moment which it is about, null = the ones of its suggestions</summary>
    public virtual PacketOfSniff? At => null;

    public virtual bool IsGroup => false;
    public virtual bool IsChild => false;
    /// <summary>It stands above others</summary>
    public virtual bool IsTitle => !IsChild;
    public bool IsTopLevel => !IsChild;
    public virtual bool HasIcon => IsTopLevel;
    public bool HasSql => Items.Any(i => i.Candidate.CreateQuery != null);
    public bool HasPackets => At != null || Items.Any(i => i.Candidate.Packets.Count > 0);
    public string? CountText => IsGroup ? Items.Count.ToString() : null;
    // a group can have all of them
    public bool HasHigh => Items.Any(i => i.Confidence == ExtractionConfidence.High);
    public bool HasMedium => Items.Any(i => i.Confidence == ExtractionConfidence.Medium);
    public bool HasLow => Items.Any(i => i.Confidence == ExtractionConfidence.Low);
    /// <summary>What there is to do with it when it is not SQL.</summary>
    public string? Type => HasSql ? Items.All(i => i.Candidate is { HasWholeScripts: true, NeedsQueryFirst: false }) ? "script" : null : Items.Any(i => i.Candidate.Drafts.Count > 0 || i.Candidate.Scene != null) ? "script draft" : "note";

    /// <summary>The checks of what is below or above this row changed.</summary>
    public void RaiseChecked()
    {
        RaisePropertyChanged(nameof(IsChecked));
        Parent?.RaiseChecked();
    }
}

/// <summary>A row for several suggestions.</summary>
public abstract class SniffSuggestionParent(SniffSuggestionCategory category, IReadOnlyList<SniffSuggestionViewModel> items) : SniffSuggestionRow(category)
{
    public override IReadOnlyList<SniffSuggestionViewModel> Items { get; } = items;
    /// <summary>The rows below it when it is expanded</summary>
    public abstract IReadOnlyList<SniffSuggestionRow> Children { get; }
    public override ExtractionConfidence Confidence { get; } = items.Select(i => i.Confidence).DefaultIfEmpty().Max();

    public override bool? IsChecked
    {
        get
        {
            var count = Items.Count(i => i.IsChecked == true);
            return count == 0 ? false : count == Items.Count(i => i.HasSql) ? true : null;
        }
        set
        {
            foreach (var item in Items)
                item.IsChecked = value ?? false;
            RaiseChecked();
        }
    }
}

public class SniffSuggestionViewModel : SniffSuggestionRow
{
    private static readonly ImageUri GameObjectIcon = new("Icons/document_gameobjects.png");

    private readonly string name;
    private readonly string detail;
    private bool isChecked;
    private bool isChild;
    private string own = "";

    public SniffSuggestionViewModel(SniffCandidate candidate, SniffSuggestionCategory category) : base(category)
    {
        Candidate = candidate;
        Items = new[] { this };
        (Subject, name, detail) = Split(candidate);
    }

    public SniffCandidate Candidate { get; }
    /// <summary>What is known about its draft since that was opened.</summary>
    public IReadOnlyList<string> NotesOfDraft { get; set; } = [];
    public IEnumerable<string> Notes => NotesOfDraft.Concat(Candidate.Notes).Select(NoteForPeople.Of);
    /// <summary>Why it is a part of its story, null = it is in none</summary>
    public string? WhyInStory { get; private set; }
    public override string Key => Candidate.Id;
    public override IReadOnlyList<string> Summary => Candidate.Summary;
    public override ImageUri Icon => Candidate.IsGameObject ? GameObjectIcon : base.Icon;
    /// <summary>The creature, object or quest it is about.</summary>
    public string Subject { get; }
    /// <summary>What is wrong, without the spawn it is about.</summary>
    public string Finding => detail;
    /// <summary>The group shows the creature already: there only the spawn is left to say.</summary>
    public override string Name => !isChild || WhyInStory != null ? Subject : name.Length > 0 ? name : own;
    public override string Detail => WhyInStory != null ? $"{Category.Name}: {(name.Length > 0 ? $"{name}, " : "")}{detail}".TrimEnd(':', ' ') : !isChild ? (name.Length > 0 ? $"{name}: {detail}" : detail) : name.Length > 0 ? detail : "";
    public override ExtractionConfidence Confidence => Candidate.Confidence;
    public override IReadOnlyList<SniffSuggestionViewModel> Items { get; }
    public override bool IsChild => isChild;
    /// <summary>The suggestions of a story are of many kinds.</summary>
    public override bool HasIcon => !isChild || WhyInStory != null;

    /// <summary>Only what has SQL can be checked: it is what is done with the checked ones.</summary>
    public override bool? IsChecked
    {
        get => isChecked;
        set
        {
            isChecked = value == true && HasSql;
            RaiseChecked();
        }
    }

    public void SetGroup(SniffSuggestionGroup? group)
    {
        Parent = group;
        WhyInStory = null;
        isChild = group != null;
        // the group says "is not in the database", here "(1 2 3, map 0)" is left of it
        own = group != null && detail.Length > group.Detail.Length && detail.StartsWith(group.Detail, StringComparison.Ordinal) ? detail[group.Detail.Length..].Trim(' ', ',', '(', ')', ':') : detail;
        RaisePlaceChanged();
    }

    /// <param name="parent">the chapter, or the whole story</param>
    /// <param name="why">it is a part of it</param>
    public void SetStory(SniffSuggestionParent parent, string why)
    {
        Parent = parent;
        WhyInStory = why;
        isChild = true;
        RaisePlaceChanged();
    }

    private void RaisePlaceChanged()
    {
        RaisePropertyChanged(nameof(Name));
        RaisePropertyChanged(nameof(Detail));
        RaisePropertyChanged(nameof(IsChild));
        RaisePropertyChanged(nameof(IsTopLevel));
        RaisePropertyChanged(nameof(IsTitle));
        RaisePropertyChanged(nameof(HasIcon));
    }

    /// <summary>"Kobold (6) guid 5: emote 10" is about the Kobold (6), of it guid 5 and says: emote 10.</summary>
    internal static (string subject, string name, string detail) Split(SniffCandidate candidate)
    {
        var title = candidate.Title;
        foreach (var prefix in new[] { "Creature ", "Gameobject " })
            if (title.StartsWith(prefix, StringComparison.Ordinal))
                title = title[prefix.Length..];

        int end = candidate.Subject is { } subject && title.StartsWith(subject, StringComparison.Ordinal) ? subject.Length : -1;
        if (end < 0 && candidate.Entry is { } entry && title.IndexOf($" ({entry})", StringComparison.Ordinal) is var at and > 0)
        {
            end = at + $" ({entry})".Length;
            if (end < title.Length && title[end] == ',')
                end = -1; // several creatures
        }
        if (end < 0)
            end = title.IndexOf(": ", StringComparison.Ordinal);
        if (end < 0)
            return (title, "", "");

        var rest = title[end..].TrimStart(':', ' ');
        var name = "";
        if (candidate.DatabaseGuid is { } guid && rest.StartsWith($"guid {guid}: ", StringComparison.Ordinal))
        {
            name = $"guid {guid}";
            rest = rest[(name.Length + 2)..];
        }
        return (title[..end], name, rest);
    }
}

/// <summary>Suggestions of one kind for one creature or object.</summary>
public partial class SniffSuggestionGroup : SniffSuggestionParent
{
    private const int MaxFindings = 3;

    public SniffSuggestionGroup(SniffSuggestionCategory category, IReadOnlyList<SniffSuggestionViewModel> items) : base(category, items)
    {
        Name = items[0].Subject;
        Detail = Summarize(items.Select(i => i.Finding).Distinct().ToList());
    }

    /// <summary>Notes which differ only in numbers ("It runs (12.6 yd/s)" of every spawn) are one note.</summary>
    internal static IEnumerable<string> MergeNotes(IEnumerable<string> notes) =>
        notes.Distinct().GroupBy(note => Numbers().Replace(note, "#")).Select(same => same.Count() == 1 ? same.First() : $"{same.First()}, {same.Count() - 1} more like this");

    /// <summary>A line per creature or object and kind, a single suggestion with its whole title.</summary>
    internal static List<string> Summarize(IEnumerable<SniffSuggestionViewModel> items) =>
        items.GroupBy(i => (i.Category, i.Subject)).Select(same => same.ToList()).Select(same => same.Count == 1
            ? same[0].Candidate.Title
            : $"{same[0].Subject} ×{same.Count}: {Summarize(same.Select(i => i.Finding).Distinct().ToList())}").ToList();

    /// <summary>Not the ones behind names, "Wolf (8)" is always the same creature.</summary>
    [GeneratedRegex(@"(?<![\d(.])\d+(\.\d+)?")]
    private static partial Regex OwnNumbers();

    /// <summary>At the end of the titles of spawns.</summary>
    [GeneratedRegex(@" \(-?\d+ -?\d+ -?\d+, map \d+\)")]
    private static partial Regex Place();

    [GeneratedRegex(@"\d+(\.\d+)?")]
    private static partial Regex Numbers();

    public override string Key => $"{Category.Kind}:{Name}";
    public override string Name { get; }
    public override string Detail { get; }
    public override IReadOnlyList<SniffSuggestionRow> Children => Items;
    public override ImageUri Icon => Items[0].Icon;
    public override bool IsGroup => true;

    private static string WithoutPlace(string finding) => OwnNumbers().Replace(Place().Replace(finding, ""), "…");

    /// <summary>Longer lists, e.g. of guids, tell nothing.</summary>
    private const int LongestNumbers = 12;

    /// <summary>One text for findings which only differ in their numbers and places: "is in phase 181/182, and its spawn in 179".</summary>
    private static string Together(IReadOnlyCollection<string> alike)
    {
        List<string> texts = [.. alike.Select(f => Place().Replace(f, ""))];
        var numbers = texts.Select(t => OwnNumbers().Matches(t)).ToList();
        var position = 0;
        return OwnNumbers().Replace(texts[0], _ =>
        {
            var values = string.Join('/', numbers.Select(n => n[position].Value).Distinct());
            ++position;
            return values.Length <= LongestNumbers ? values : "…";
        });
    }

    internal static string Summarize(IReadOnlyList<string> findings)
    {
        if (findings.Count == 1)
            return findings[0];
        // "can appear at the spawn 5 of Wolf (7) (1 2 3, map 0)": what they have in common does not tell whose spawns it are
        var arePlaces = findings.All(f => Place().IsMatch(f));
        if (arePlaces && findings.Select(WithoutPlace).Distinct().ToList() is [_])
            return Together(findings);
        // "is not in the database (1 2 3)" and "... (4 5 6)": what they have in common says enough
        var common = findings[0].Length;
        foreach (var finding in findings)
        {
            common = Math.Min(common, finding.Length);
            for (int i = 0; i < common; ++i)
                if (finding[i] != findings[0][i])
                    common = i;
        }
        var start = findings[0][..common];
        if (common < findings[0].Length && start.LastIndexOf(' ') is var space)
            start = start[..Math.Max(space, 0)];
        start = start.TrimEnd(' ', ',', '(', ':');
        const int enough = 10;
        if (!arePlaces && start.Length >= enough)
            return start;
        // "aura 5, 8 spawns" says "aura 5" already
        var different = findings.Where(f => !findings.Any(other => other.StartsWith(f + ", ", StringComparison.Ordinal))).ToList();
        // "is not in the database (1 2 3, map 0)" three times and something else once: count what is only at another place
        different = [.. different.GroupBy(f => Place().IsMatch(f) ? WithoutPlace(f) : f).OrderByDescending(alike => alike.Count())
            .Select(alike => alike.Count() > 1 ? $"{(Place().IsMatch(alike.First()) ? Together([.. alike]) : alike.Key)} ×{alike.Count()}" : alike.First())];
        return string.Join(" / ", different.Take(MaxFindings)) + (different.Count > MaxFindings ? " / ..." : "");
    }
}
