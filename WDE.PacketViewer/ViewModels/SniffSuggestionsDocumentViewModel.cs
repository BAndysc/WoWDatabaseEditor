using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using AsyncAwaitBestPractices.MVVM;
using Microsoft.Extensions.Logging;
using Prism.Commands;
using PropertyChanged.SourceGenerator;
using WDE.Common;
using WDE.Common.Database;
using WDE.Common.History;
using WDE.Common.Managers;
using WDE.Common.Services;
using WDE.Common.Services.IdGenerator;
using WDE.Common.Services.Mcp;
using WDE.Common.Services.MessageBox;
using WDE.Common.Types;
using WDE.Common.Utils;
using WDE.Module.Attributes;
using WDE.MVVM;
using WDE.MVVM.Observable;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Stories;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Solutions;
using WDE.SqlQueryGenerator;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.ViewModels;

/// <summary>A packet in which the suggestion was seen.</summary>
public sealed record SniffSuggestionPacket(int Packet, ICommand GoTo);

/// <summary>What the sniff has and the database does not: the user picks what to turn into a SQL document.</summary>
[AutoRegister]
public partial class SniffSuggestionsDocumentViewModel : ObservableBase, ISolutionItemDocument, ISolutionItemManualUpdateSessionOnSave
{
    private const int MaxPackets = 8;
    private const int MaxNotes = 20;

    private readonly WeakReference<PacketDocumentViewModel> parent;
    private readonly SniffEventIndexService index;
    private readonly SniffExtractionService extraction;
    private readonly ScriptSuggestions scripts;
    private readonly SniffStories sniffStories;
    private readonly SniffSuggestionTexts texts;
    private readonly IDocumentManager documentManager;
    private readonly ITextDocumentService textDocumentService;
    private readonly IMessageBoxService messageBoxService;
    private readonly IScriptDraftOpener draftOpener;
    private readonly IStatusBar statusBar;
    private readonly ISniffPreviewService? preview3D;
    /// <summary>More new spawns at once are not to be checked one by one.</summary>
    private const int MaxIn3D = 50;
    private readonly CancellationTokenSource closed = new();

    private List<SniffSuggestionViewModel> all = new();
    private ComparedSniffs compared = ComparedSniffs.None;
    private int previewVersion;
    private bool isBulkCheck;
    private bool isCompared;
    private readonly SniffSuggestionCategory everything = new(null, "All suggestions");
    private readonly HashSet<string> expanded = new();
    private IReadOnlyList<SniffStory> stories = [];
    /// <summary>The suggestions which only the stories have.</summary>
    private IReadOnlyList<SniffSuggestionViewModel> ofStories = [];
    private IReadOnlyList<SniffSuggestionCategory> kindCategories = [];
    private readonly IReadOnlyDictionary<StoryKind, SniffSuggestionCategory> storyCategories = Enum.GetValues<StoryKind>().ToDictionary(kind => kind, kind => new SniffSuggestionCategory(kind));

    private IReadOnlyList<SniffSuggestionViewModel> visible = Array.Empty<SniffSuggestionViewModel>();

    [Notify] private ObservableCollection<SniffSuggestionRow> rows = new();
    [Notify] private SniffSuggestionRow? selected;
    [Notify] private IReadOnlyList<SniffSuggestionCategory> categories;
    [Notify] private SniffSuggestionCategory? selectedCategory;
    /// <summary>false = the suggestions are sorted by their kind, true = all which a quest, a scene or a creature needs are together</summary>
    [Notify] [AlsoNotify(nameof(IsByKind))] private bool isByStory;
    [Notify] private bool showHigh = true;
    [Notify] private bool showMedium = true;
    [Notify] private bool showLow;
    [Notify] private int highCount;
    [Notify] private int mediumCount;
    [Notify] private int lowCount;
    [Notify] private string searchText = "";
    [Notify] private bool allSniffs;
    [Notify] private bool isLoading;
    [Notify] private string status = "";
    [Notify] private string? emptyText;
    [Notify] private string? warning;
    [Notify] private IReadOnlyList<string> notes = Array.Empty<string>();
    [Notify] private IReadOnlyList<SniffSuggestionPacket> packets = Array.Empty<SniffSuggestionPacket>();

    public bool IsByKind
    {
        get => !IsByStory;
        set => IsByStory = !value;
    }

    public INativeTextDocument Preview { get; }

    public IAsyncCommand RefreshCommand { get; }
    public IAsyncCommand OpenSqlCommand { get; }
    public AsyncAutoCommand OpenDraftCommand { get; }
    public ICommand UncheckAllCommand { get; }
    public ICommand ToggleExpandCommand { get; }
    public ICommand ExpandAllCommand { get; }
    public ICommand CollapseAllCommand { get; }
    /// <summary>For a row, or for the selected one.</summary>
    public ICommand GoToPacketCommand { get; }
    public AsyncAutoCommand ShowIn3DCommand { get; }
    /// <inheritdoc cref="GoToPacketCommand"/>
    public ICommand ShowInReplayCommand { get; }
    public bool CanShowInReplay { get; }

    public SniffSuggestionsDocumentViewModel(PacketDocumentViewModel parent, SniffEventIndexService index, SniffExtractionService extraction, ScriptSuggestions scripts, SniffStories sniffStories,
        IDocumentManager documentManager, ITextDocumentService textDocumentService, IMessageBoxService messageBoxService, IScriptDraftOpener draftOpener,
        IStatusBar statusBar, INativeTextDocument preview, IEnumerable<ISniffPreviewService> preview3D)
    {
        this.parent = new WeakReference<PacketDocumentViewModel>(parent);
        this.index = index;
        this.extraction = extraction;
        this.scripts = scripts;
        this.sniffStories = sniffStories;
        texts = new SniffSuggestionTexts(scripts);
        this.documentManager = documentManager;
        this.textDocumentService = textDocumentService;
        this.messageBoxService = messageBoxService;
        this.draftOpener = draftOpener;
        this.statusBar = statusBar;
        Preview = preview;
        this.preview3D = preview3D.FirstOrDefault();
        ShowIn3DCommand = new AsyncAutoCommand(() => this.preview3D?.Show(Previews) ?? Task.CompletedTask, () => HasPreview3D);
        Title = $"{parent.Title} suggestions";
        RefreshCommand = new AsyncAutoCommand(Refresh);
        OpenSqlCommand = new AsyncAutoCommand(OpenSql);
        Save = new AsyncAutoCommand(Apply);
        SolutionItem = new SniffSuggestionsSolutionItem(Title, GenerateQuery);
        OpenDraftCommand = new AsyncAutoCommand(OpenDraft, () => HasDraft);
        UncheckAllCommand = new DelegateCommand(() => SetChecked(all, false));
        ToggleExpandCommand = new DelegateCommand<SniffSuggestionRow>(row => SetExpanded(row ?? Selected, null));
        ExpandAllCommand = new DelegateCommand(() => ExpandAll(true));
        CollapseAllCommand = new DelegateCommand(() => ExpandAll(false));
        GoToPacketCommand = new DelegateCommand<SniffSuggestionRow>(row => GoToPacket(row ?? Selected));
        CanShowInReplay = parent.CanShowInReplay;
        ShowInReplayCommand = new DelegateCommand<SniffSuggestionRow>(row => ShowInReplay(row ?? Selected).ListenErrors());
        categories = new[] { everything };
        selectedCategory = everything;

        On(() => IsByStory, _ => ShowCategories());
        On(() => SelectedCategory, _ => Filter());
        On(() => ShowHigh, _ => Filter());
        On(() => ShowMedium, _ => Filter());
        On(() => ShowLow, _ => Filter());
        On(() => SearchText, _ => Filter());
        On(() => Selected, row =>
        {
            OpenDraftCommand.RaiseCanExecuteChanged();
            Previews = row?.Items.Select(i => i.Candidate.Preview).OfType<SniffPreview>().Take(MaxIn3D).ToList() ?? new List<SniffPreview>();
            Previews.RemoveAll(p => p.Map != Previews[0].Map);
            ShowIn3DCommand.RaiseCanExecuteChanged();
            RaisePropertyChanged(nameof(HasPreview3D));
            RaisePropertyChanged(nameof(ShowIn3DText));
            RaisePropertyChanged(nameof(ShowIn3DTip));
            Packets = row == null ? Array.Empty<SniffSuggestionPacket>()
                : row is SniffStoryRow story && story.At != null ? story.Moments.DistinctBy(m => m.Packet).Take(MaxPackets).Select(m => new SniffSuggestionPacket(m.Packet, new DelegateCommand(() => GoToPacket(m)))).ToList()
                : row.At is { } moment ? [new SniffSuggestionPacket(moment.Packet, new DelegateCommand(() => GoToPacket(moment)))]
                : row.Items.SelectMany(i => (row.IsGroup ? i.Candidate.Packets.Take(1) : i.Candidate.Packets.Distinct())
                .Select(packet => new SniffSuggestionPacket(packet, new DelegateCommand(() => GoToPacket(i, packet))))).DistinctBy(p => p.Packet).Take(MaxPackets).ToList();
            RaiseChosenChanged();
            ShowDetails(row).ListenErrors();
        });
        // the packets get other numbers
        AutoDispose(parent.ToObservable(p => p.SplitUpdate).Skip(1).SubscribeAction(_ => RefreshCommand.ExecuteAsync().ListenErrors()));
        RefreshCommand.ExecuteAsync().ListenErrors();
    }

    private async Task Refresh()
    {
        if (!parent.TryGetTarget(out var document))
        {
            Status = "The sniff is closed";
            return;
        }
        IsLoading = true;
        UpdateEmptyText();
        using var fullSpeed = FullSpeed.Begin("Comparing a sniff with the database");
        try
        {
            var documents = AllSniffs ? documentManager.OpenedDocuments.OfType<PacketDocumentViewModel>().Prepend(document).Distinct().ToList() : new List<PacketDocumentViewModel> { document };
            var sniffs = new List<SniffEventCollector>();
            if (documents.Exists(d => !d.Loading.IsCompleted))
            {
                Status = "Waiting until the sniff is loaded...";
                await Task.WhenAll(documents.Select(d => d.Loading)).WaitAsync(closed.Token);
            }
            if (documents.TrueForAll(d => d.TotalPacketCount == 0))
            {
                Status = document.LoadError ?? "The sniff has no packets";
                return;
            }
            Status = "Comparing the sniff with the database...";
            foreach (var sniff in documents)
                sniffs.Add(await index.Get(sniff));
            var found = await Task.Run(() => extraction.Extract(sniffs, null, null, false, closed.Token), closed.Token);
            var candidates = await scripts.Join(sniffs, found, closed.Token);
            Warning = extraction.WarningOf(sniffs);
            compared = new ComparedSniffs(documents, sniffs);
            var wasChecked = all.Where(a => a.IsChecked == true).Select(a => a.Candidate.Id).ToHashSet();
            var kinds = candidates.Select(ScriptSuggestions.KindOf).Distinct().Select(k => new SniffSuggestionCategory(k, extraction.Extractors.FirstOrDefault(e => e.Kind == k)?.Description))
                .OrderBy(c => c.Order).ToDictionary(c => c.Kind!);
            all = candidates.Select(c => new SniffSuggestionViewModel(c, kinds[ScriptSuggestions.KindOf(c)]) { IsChecked = wasChecked.Contains(c.Id) }).ToList();
            foreach (var item in all)
                item.PropertyChanged += (_, e) =>
                {
                    if (!isBulkCheck && e.PropertyName == nameof(SniffSuggestionRow.IsChecked))
                        UpdateStatus();
                };
            stories = await sniffStories.Build(sniffs, candidates, closed.Token);
            var known = candidates.ToHashSet();
            ofStories = [.. stories.SelectMany(s => s.Chapters).SelectMany(c => c.Parts).Where(p => !known.Contains(p.Candidate))
                .Select(p => new SniffSuggestionViewModel(p.Candidate, kinds.GetValueOrDefault(p.Candidate.Kind) ?? new SniffSuggestionCategory(p.Candidate.Kind, null)))];
            kindCategories = [.. kinds.Values];
            isCompared = true;
            ShowCategories();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            LOG.LogError(e, "Error while comparing a sniff with the database");
            Status = "It did not work: " + e.Message;
        }
        finally
        {
            IsLoading = false;
            UpdateEmptyText();
        }
    }

    private void ShowCategories()
    {
        var previous = SelectedCategory?.Kind;
        Categories = [everything, .. IsByStory ? stories.Select(s => s.Kind).Distinct().Order().Select(kind => storyCategories[kind]) : kindCategories];
        SelectedCategory = Categories.FirstOrDefault(k => k.Kind == previous) ?? everything;
        Filter();
    }

    /// <summary>Why the list is empty, nothing as long as that is not known (the status tells what goes on).</summary>
    private void UpdateEmptyText() => EmptyText = Rows.Count > 0 || !isCompared || IsLoading
        ? null
        : all.Count == 0 ? "The database has everything which is in the sniff" : "Nothing matches the filters";

    private void Filter()
    {
        // the list box clears the selection for a moment when it gets new categories
        if (SelectedCategory == null)
            return;
        var search = SearchText.Trim();
        var selectedKey = Selected?.Key;
        var list = new List<SniffSuggestionRow>();
        foreach (var row in IsByStory ? FindStories(search) : FindKinds(search))
        {
            list.Add(row);
            if (row is not SniffSuggestionParent parent || !expanded.Contains(parent.Key))
                continue;
            parent.IsExpanded = true;
            list.AddRange(parent.Children);
        }
        Rows = new ObservableCollection<SniffSuggestionRow>(list);
        Selected = selectedKey == null ? null : Rows.FirstOrDefault(r => r.Key == selectedKey);
        UpdateEmptyText();
        UpdateStatus();
    }

    private static bool Matches(string text, string search) => search.Length == 0 || text.Contains(search, StringComparison.OrdinalIgnoreCase);

    private void Count(IReadOnlyList<SniffSuggestionViewModel> inCategory)
    {
        HighCount = inCategory.Count(a => a.Confidence == ExtractionConfidence.High);
        MediumCount = inCategory.Count(a => a.Confidence == ExtractionConfidence.Medium);
        LowCount = inCategory.Count(a => a.Confidence == ExtractionConfidence.Low);
        visible = inCategory.Where(a => IsShown(a.Confidence)).ToList();
    }

    /// <summary>The suggestions of the selected kind, the ones of the same creature together.</summary>
    private IEnumerable<SniffSuggestionRow> FindKinds(string search)
    {
        var found = all.Where(a => Matches(a.Candidate.Title, search)).ToList();
        Count(found.Where(a => SelectedCategory!.Kind == null || a.Category == SelectedCategory).ToList());
        foreach (var category in Categories)
            category.Count = found.Count(a => (category.Kind == null || a.Category == category) && IsShown(a.Confidence));
        return visible.GroupBy(a => a.Candidate.Entry is { } entry ? $"{a.Candidate.Kind}:{entry}:{a.Subject}" : a.Candidate.Id)
            .Select(g => g.OrderByDescending(i => i.Confidence).ToList())
            .OrderBy(g => g[0].Category.Order).ThenByDescending(g => g[0].Confidence).ThenByDescending(g => g.Count).ThenBy(g => g[0].Subject, StringComparer.CurrentCultureIgnoreCase)
            .Select(MakeRow);
    }

    private static SniffSuggestionRow MakeRow(List<SniffSuggestionViewModel> items)
    {
        var group = items.Count == 1 ? null : new SniffSuggestionGroup(items[0].Category, items);
        foreach (var item in items)
            item.SetGroup(group);
        return (SniffSuggestionRow?)group ?? items[0];
    }

    /// <summary>The stories of the selected kind.</summary>
    private List<SniffSuggestionRow> FindStories(string search)
    {
        // (a suggestion which was applied is gone until the sniff is compared again)
        var items = all.Concat(ofStories).ToDictionary(a => a.Candidate);
        var inCategory = new List<SniffSuggestionViewModel>();
        var rows = new List<SniffSuggestionRow>();
        foreach (var category in Categories)
            category.Count = 0;
        foreach (var story in stories)
        {
            // the name of a quest finds all of it
            var isWhole = Matches(story.Name, search);
            var found = story.Chapters.SelectMany(c => c.Parts).Select(p => items.GetValueOrDefault(p.Candidate)).OfType<SniffSuggestionViewModel>()
                .Where(i => isWhole || Matches(i.Candidate.Title, search)).ToList();
            var shown = found.Where(i => IsShown(i.Confidence)).ToDictionary(i => i.Candidate);
            var category = storyCategories[story.Kind];
            if (shown.Count > 0)
            {
                everything.Count++;
                category.Count++;
            }
            if (SelectedCategory!.Kind != null && SelectedCategory != category)
                continue;
            inCategory.AddRange(found);
            if (shown.Count > 0)
                rows.Add(new SniffStoryRow(category, story, shown, isWhole));
        }
        Count(inCategory);
        return rows;
    }

    private bool IsShown(ExtractionConfidence confidence) => confidence switch
    {
        ExtractionConfidence.High => ShowHigh,
        ExtractionConfidence.Medium => ShowMedium,
        _ => ShowLow
    };

    /// <param name="row">a group, or one of its suggestions</param>
    /// <param name="value">null = the other way than now</param>
    public void SetExpanded(SniffSuggestionRow? row, bool? value)
    {
        var group = row?.Group;
        if (group == null || (value ?? !group.IsExpanded) == group.IsExpanded)
            return;
        var at = Rows.IndexOf(group);
        if (at < 0)
            return;
        group.IsExpanded = !group.IsExpanded;
        if (group.IsExpanded)
        {
            expanded.Add(group.Key);
            for (int i = 0; i < group.Children.Count; ++i)
                Rows.Insert(at + 1 + i, group.Children[i]);
        }
        else
        {
            expanded.Remove(group.Key);
            if (Selected != null && Selected.Group == group)
                Selected = group;
            for (int i = group.Children.Count; i > 0; --i)
                Rows.RemoveAt(at + i);
        }
    }

    private void ExpandAll(bool value)
    {
        foreach (var group in Rows.OfType<SniffSuggestionParent>().Where(row => row.IsGroup))
            if (value)
                expanded.Add(group.Key);
            else
                expanded.Remove(group.Key);
        Filter();
    }

    private void SetChecked(IReadOnlyList<SniffSuggestionViewModel> items, bool value)
    {
        isBulkCheck = true;
        foreach (var item in items)
            item.IsChecked = value;
        isBulkCheck = false;
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        if (!isCompared)
            return; // the status tells what goes on
        var count = CheckedCount;
        var hidden = count - visible.Count(a => a.IsChecked == true);
        Status = count == 0 ? $"{visible.Count} of {all.Count} suggestions shown" : $"{count} checked{(hidden > 0 ? $", {hidden} of them hidden by the filters" : "")}";
        RaiseChosenChanged();
    }

    private void RaiseChosenChanged()
    {
        RaisePropertyChanged(nameof(AreShownChecked));
        RaisePropertyChanged(nameof(CanCheckShown));
        RaisePropertyChanged(nameof(HasChecked));
        RaisePropertyChanged(nameof(HasChosen));
        RaisePropertyChanged(nameof(ApplyText));
        RaisePropertyChanged(nameof(HasSelected));
        RaisePropertyChanged(nameof(Heading));
        RaisePropertyChanged(nameof(SubHeading));
        RaisePropertyChanged(nameof(PreviewCaption));
        RaisePropertyChanged(nameof(HasPackets));
        RaisePropertyChanged(nameof(HasDraft));
        RaisePropertyChanged(nameof(OpenDraftText));
        RaisePropertyChanged(nameof(HasNotes));
        RaisePropertyChanged(nameof(Summary));
        RaisePropertyChanged(nameof(HasSummary));
        RaisePropertyChanged(nameof(HasDetail));
        RaisePropertyChanged(nameof(SummaryCaption));
        OpenDraftCommand.RaiseCanExecuteChanged();
    }

    /// <summary>Whether everything shown is checked, null = a part of it.</summary>
    public bool? AreShownChecked
    {
        get
        {
            var count = visible.Count(v => v.IsChecked == true);
            return count == 0 ? false : count == visible.Count(v => v.HasSql) ? true : null;
        }
        set => SetChecked(visible, value ?? false);
    }

    private int CheckedCount => all.Count(a => a.IsChecked == true);
    public bool CanCheckShown => visible.Any(v => v.HasSql);
    public bool HasChecked => all.Any(a => a.IsChecked == true);
    public bool HasSelected => Selected != null;
    public string Heading => Selected is SniffSuggestionViewModel item ? item.Subject : Selected?.Name ?? "";
    public string SubHeading => Selected == null ? "" : Selected.Category.Name + (Selected.IsGroup ? $", {Selected.CountText} suggestions" : "") +
        ", " + string.Join(" / ", new[] { Selected.HasHigh ? "sure" : null, Selected.HasMedium ? "likely" : null, Selected.HasLow ? "a guess" : null }.OfType<string>());
    public string PreviewCaption => Selected is { HasSql: false } && !(HasDraft && !Selected.IsGroup) ? "WHAT WAS SEEN" : "SQL";
    public bool HasPackets => Selected?.HasPackets ?? false;
    /// <summary>What the selected suggestion does, in words.</summary>
    public IReadOnlyList<string> Summary => Selected?.Summary ?? [];
    public bool HasSummary => Summary.Count > 0;
    /// <summary>The summary tells the same with less words.</summary>
    public bool HasDetail => !HasSummary && Selected is { Detail.Length: > 0 };
    public string SummaryCaption => Selected is SniffStoryRow or SniffChapterRow || Selected != null && ofStories.Contains(Selected) ? "WHAT HAPPENS" : Selected?.Category.Kind switch
    {
        ScriptSuggestions.Correction => HasDraft ? "WHAT CHANGES IN THE SCRIPT" : "WHAT DIFFERS FROM THE SNIFF",
        SceneExtractor.KindName => "WHAT THEY SAY",
        _ => "WHAT THE SCRIPT DOES"
    };
    public bool HasNotes => Notes.Count > 0;
    /// <summary>What the 3D view can open of the selected row, all on one map.</summary>
    private List<SniffPreview> Previews { get; set; } = new();
    public bool HasPreview3D => preview3D != null && Previews.Count > 0;
    public string ShowIn3DText => Previews.FirstOrDefault() is SniffPreview.Path ? "Edit path in 3D" : Previews.Count > 1 ? $"Place {Previews.Count} spawns in 3D" : "Place spawn in 3D";
    public string ShowIn3DTip => Previews.FirstOrDefault() is SniffPreview.Path
        ? "Opens the proposed path in the waypoint tool of the 3D view" + (Previews.Count > 1 ? ", the other ones are only drawn" : "") + ". Change it there as you like, nothing is saved before you save it"
        : "Adds it as a new spawn in the 3D view. Move it there as you like, nothing is saved before you save it";

    /// <summary>What the button opens: of a group the first one which we are the most sure of.</summary>
    private SniffSuggestionViewModel? DraftToOpen => Selected?.Items.OrderByDescending(i => i.Confidence).FirstOrDefault(i => draftOpener.CanOpen(i.Candidate));
    public bool HasDraft => DraftToOpen != null;
    public string OpenDraftText => Selected is { IsGroup: true } group && group.Items.Count(i => draftOpener.CanOpen(i.Candidate)) is > 1 and var count ? $"Open the best of {count} in script editor" : "Open in script editor";
    public bool HasChosen => HasChecked || Selected is { HasSql: true };
    public string ApplyText => HasChecked ? $"Apply {CheckedCount} checked" : Selected?.Items.Count(i => i.HasSql) is > 1 and var count ? $"Apply {count} selected" : "Apply selected";

    /// <summary>What a command is about: the checked ones, without them the selected ones.</summary>
    private List<SniffSuggestionViewModel> GetChosen()
    {
        var chosen = all.Where(a => a.IsChecked == true).ToList();
        if (chosen.Count == 0 && Selected != null)
            chosen.AddRange(Selected.Items.Where(i => i.HasSql));
        // the paths after the spawns which they need
        return chosen.OrderBy(c => c.Category.Order).ToList();
    }

    [Notify] private bool hasPreview;

    private void ShowNotes(SniffSuggestionRow? row)
    {
        // the notes of different creatures say nothing without their names
        Notes = row is null or SniffStoryRow or SniffChapterRow ? [] : [.. row is SniffSuggestionViewModel { WhyInStory: { Length: > 0 } why } ? new[] { $"It is here because {why}" } : [], .. SniffSuggestionGroup.MergeNotes(row.Items.SelectMany(i => i.Notes)).Take(MaxNotes)];
        RaisePropertyChanged(nameof(HasNotes));
    }

    private async Task ShowDetails(SniffSuggestionRow? row)
    {
        var version = ++previewVersion;
        ShowNotes(row);
        if (await texts.Preview(row?.Items ?? [], () => version == previewVersion) is not { } text)
            return;
        Preview.FromString(text);
        HasPreview = text.Length > 0;
    }

    /// <returns>null = there is none, the user was told why</returns>
    private async Task<string?> MakeSql(List<SniffSuggestionViewModel> chosen)
    {
        if (chosen.Count == 0)
        {
            await Message("Nothing is chosen", "Check or select suggestions which have SQL first.");
            return null;
        }
        try
        {
            return await SniffSuggestionTexts.Sql(chosen);
        }
        catch (Exception e) when (e is IdSourceNotConfiguredException or NoMoreIdsException or IMySqlExecutor.DatabaseExecutorException or McpToolException)
        {
            await Message("Can't make the SQL", e.Message);
            return null;
        }
    }

    private async Task OpenSql()
    {
        if (await MakeSql(GetChosen()) is { } sql)
            documentManager.OpenDocument(textDocumentService.CreateDocument($"{Title} (SQL)", sql, "sql", true));
    }

    public async Task<IQuery> GenerateQuery() => Queries.Raw(DataDatabaseType.World, await MakeSql(GetChosen()) ?? "");

    private async Task Apply()
    {
        const int maxLines = 15;
        var chosen = GetChosen();
        var lines = SniffSuggestionGroup.Summarize(chosen);
        if (chosen.Count > 0 && !await messageBoxService.ShowDialog(new MessageBoxFactory<bool>()
                .SetTitle("Apply suggestions")
                .SetMainInstruction(chosen.Count == 1 ? "Apply this suggestion to the database?" : $"Apply {chosen.Count} suggestions to the database?")
                .SetContent(string.Join("\n", lines.Take(maxLines).Select(line => "• " + line)) + (lines.Count > maxLines ? $"\n... and {lines.Count - maxLines} more" : ""))
                .WithButton("Apply", true, true)
                .WithCancelButton(false)
                .Build()))
            return;
        if (await MakeSql(chosen) is not { Length: > 0 } sql)
            return;
        var position = Selected == null ? -1 : Rows.IndexOf(Selected);
        // what is in the database now is not a suggestion any more, what failed stays (and stays checked)
        if (await textDocumentService.ExecuteSqlSaveSession(sql, true))
        {
            all.RemoveAll(new HashSet<SniffSuggestionViewModel>(chosen).Contains);
            Filter();
            // the next one is where the applied one was
            if (position >= 0 && Rows.Count > 0)
                Selected ??= Rows[Math.Min(position, Rows.Count - 1)];
        }
        // (others can depend on the applied ones)
        await Refresh();
    }

    private async Task OpenDraft()
    {
        if (DraftToOpen is not { Candidate: var candidate } suggestion)
            return;
        // a scene is read from its sniff again
        int document = -1;
        if (candidate.Scene is { } scene && (compared.DocumentOf(scene.Sniff) is not { } sniff || (document = documentManager.OpenedDocuments.IndexOf(sniff)) < 0))
        {
            Status = "The sniff is closed";
            return;
        }
        try
        {
            if (await draftOpener.Open(candidate, document, AskAboutDraft) is not { } opened)
                return;
            (var sql, suggestion.NotesOfDraft) = opened;
            if (sql.Length > 0)
            {
                var why = candidate.Scene != null ? "-- for the scripts of the scene, execute it before they are used" : "-- this belongs to tables and not into a script: review it and execute it";
                documentManager.OpenDocument(textDocumentService.CreateDocument($"{candidate.Title.Split(" (")[0]} (SQL)", $"{why}\n{sql}", "sql", true));
            }
            ShowNotes(Selected);
            // the user is in the script editor now and does not see the notes
            if (DraftQuestion.In(suggestion.NotesOfDraft) is { Count: > 0 } questions)
                await Message("Decide before you save the draft", string.Join("\n\n", questions.Select(NoteForPeople.Of)) + (suggestion.NotesOfDraft.Count > questions.Count ? "\n\nWhat else there is to know about the draft is shown with the suggestion." : ""));
        }
        catch (McpToolException e)
        {
            await Message("Can't open the draft", e.Message);
        }
    }

    /// <summary>Something speaks against the draft: mostly the database plays the scene already, and with the draft it would run twice.</summary>
    private Task<DraftChoice> AskAboutDraft(DraftObjection objection)
    {
        var box = new MessageBoxFactory<DraftChoice>().SetTitle("The draft must not be used as it is").SetMainInstruction("The draft must not be used as it is")
            .SetContent(NoteForPeople.Of(objection.Why) + (objection.Corrections.Count > 0 ? $"\n\nIts pauses are other ones than in the sniff:\n{string.Join("\n", objection.Corrections)}" : ""));
        if (objection.Corrections.Count > 0)
            box = box.WithButton("Open it with the times of the sniff", DraftChoice.CorrectedScripts, isDefault: true);
        if (objection.HasScripts)
            box = box.WithButton("Open the existing script", DraftChoice.ExistingScripts, isDefault: objection.Corrections.Count == 0);
        return messageBoxService.ShowDialog(box.WithButton("Open the draft anyway", DraftChoice.DraftAnyway).WithButton("Cancel", DraftChoice.Nothing, isCancel: true).Build());
    }

    private Task Message(string title, string content) => messageBoxService.ShowDialog(new MessageBoxFactory<bool>()
        .SetTitle(title).SetMainInstruction(title).SetContent(content).WithOkButton(true).Build());

    /// <param name="row">what to look for</param>
    /// <param name="chosen">one of its packets, null = the best one</param>
    private void GoToPacket(SniffSuggestionRow? row, int? chosen = null)
    {
        if (!TryFindPacket(row, chosen, out var document, out var packet, out var actor))
            return;
        Select(document, packet, actor);
    }

    private void Select(PacketDocumentViewModel document, int packet, UniversalGuid? actor)
    {
        if (document.SelectPacket(packet))
        {
            if (actor is { } shown)
                document.ShowInSelectedPacket(shown);
        }
        else
        {
            // the user would look at something else and not know it
            document.SelectPacketOrPrevious(packet);
            statusBar.PublishNotification(new PlainNotification(NotificationType.Warning, $"Packet {packet} is hidden by the filter of the sniff"));
        }
        documentManager.ActiveDocument = document;
    }

    private void GoToPacket(PacketOfSniff place)
    {
        if (!TryGetDocument(place, out var document))
            return;
        Select(document, place.Packet, null);
    }

    private async Task ShowInReplay(SniffSuggestionRow? row)
    {
        if (TryFindPacket(row, null, out var document, out var packet, out var actor))
            await document.ShowInReplay(packet, actor);
    }

    private bool TryFindPacket(SniffSuggestionRow? row, int? chosen, [NotNullWhen(true)] out PacketDocumentViewModel? document, out int packet, out UniversalGuid? actor)
    {
        document = null;
        packet = 0;
        actor = null;
        if (chosen == null && row?.At is { } moment)
        {
            packet = moment.Packet;
            return TryGetDocument(moment, out document);
        }
        if (row?.Items.FirstOrDefault(i => i.HasPackets)?.Candidate is not { } candidate)
            return false;
        var place = compared.Find(candidate, chosen);
        packet = place.Packet;
        if (!TryGetDocument(place, out document))
            return false;
        actor = compared.ActorIn(place.Sniff!.Value, candidate, packet);
        return true;
    }

    private bool TryGetDocument(PacketOfSniff place, [NotNullWhen(true)] out PacketDocumentViewModel? document)
    {
        document = place.Sniff is { } found ? compared.DocumentOf(found) : null;
        if (document != null && documentManager.OpenedDocuments.Contains(document))
            return true;
        Status = place.Sniff == null ? $"Packet {place.Packet}, but it is not known of which sniff" : "The sniff is closed";
        return false;
    }

    public override void Dispose()
    {
        closed.Cancel();
        base.Dispose();
    }

    public string Title { get; }
    public ImageUri? Icon { get; } = new("Icons/document_sniff_search.png");
    public ICommand Undo => AlwaysDisabledCommand.Command;
    public ICommand Redo => AlwaysDisabledCommand.Command;
    public IHistoryManager? History => null;
    public bool IsModified => false;
    public ICommand Copy => AlwaysDisabledCommand.Command;
    public ICommand Cut => AlwaysDisabledCommand.Command;
    public ICommand Paste => AlwaysDisabledCommand.Command;
    /// <summary>Applies the chosen suggestions.</summary>
    public IAsyncCommand Save { get; }
    public ISolutionItem SolutionItem { get; }
    public IAsyncCommand? CloseCommand { get; set; }
    public bool CanClose => true;
}
