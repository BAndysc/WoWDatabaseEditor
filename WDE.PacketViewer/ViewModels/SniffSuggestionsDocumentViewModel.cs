using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reactive.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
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
    private const int MaxPreviews = 40;
    private static readonly JsonSerializerOptions DraftFormat = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly WeakReference<PacketDocumentViewModel> parent;
    private readonly SniffEventIndexService index;
    private readonly SniffExtractionService extraction;
    private readonly ScriptSuggestions scripts;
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
    private List<(WeakReference<PacketDocumentViewModel> Document, SniffEventCollector Sniff)> compared = new();
    private int previewVersion;
    private bool isBulkCheck;
    private bool isCompared;
    private readonly SniffSuggestionCategory everything = new(null, "All suggestions");
    private readonly HashSet<string> expanded = new();

    private IReadOnlyList<SniffSuggestionViewModel> visible = Array.Empty<SniffSuggestionViewModel>();

    [Notify] private ObservableCollection<SniffSuggestionRow> rows = new();
    [Notify] private SniffSuggestionRow? selected;
    [Notify] private IReadOnlyList<SniffSuggestionCategory> categories;
    [Notify] private SniffSuggestionCategory? selectedCategory;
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

    public SniffSuggestionsDocumentViewModel(PacketDocumentViewModel parent, SniffEventIndexService index, SniffExtractionService extraction, ScriptSuggestions scripts,
        IDocumentManager documentManager, ITextDocumentService textDocumentService, IMessageBoxService messageBoxService, IScriptDraftOpener draftOpener,
        IStatusBar statusBar, INativeTextDocument preview, IEnumerable<ISniffPreviewService> preview3D)
    {
        this.parent = new WeakReference<PacketDocumentViewModel>(parent);
        this.index = index;
        this.extraction = extraction;
        this.scripts = scripts;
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
            Packets = row == null ? Array.Empty<SniffSuggestionPacket>() : row.Items.SelectMany(i => (row.IsGroup ? i.Candidate.Packets.Take(1) : i.Candidate.Packets.Distinct())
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
        Status = "Comparing the sniff with the database...";
        try
        {
            var documents = AllSniffs ? documentManager.OpenedDocuments.OfType<PacketDocumentViewModel>().Prepend(document).Distinct().ToList() : new List<PacketDocumentViewModel> { document };
            var sniffs = new List<SniffEventCollector>();
            foreach (var sniff in documents)
                sniffs.Add(await index.Get(sniff));
            var found = await Task.Run(() => extraction.Extract(sniffs, null, null, false, closed.Token), closed.Token);
            var candidates = await scripts.Join(sniffs, found, closed.Token);
            Warning = extraction.WarningOf(sniffs);
            compared = documents.Zip(sniffs, (d, s) => (new WeakReference<PacketDocumentViewModel>(d), s)).ToList();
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
            var previous = SelectedCategory?.Kind;
            Categories = kinds.Values.Prepend(everything).ToList();
            SelectedCategory = Categories.FirstOrDefault(k => k.Kind == previous) ?? everything;
            isCompared = true;
            Filter();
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
        var found = all.Where(a => search.Length == 0 || a.Candidate.Title.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        var inCategory = found.Where(a => SelectedCategory.Kind == null || a.Category == SelectedCategory).ToList();
        HighCount = inCategory.Count(a => a.Confidence == ExtractionConfidence.High);
        MediumCount = inCategory.Count(a => a.Confidence == ExtractionConfidence.Medium);
        LowCount = inCategory.Count(a => a.Confidence == ExtractionConfidence.Low);
        foreach (var category in Categories)
            category.Count = found.Count(a => (category.Kind == null || a.Category == category) && IsShown(a.Confidence));

        visible = inCategory.Where(a => IsShown(a.Confidence)).ToList();
        var selectedKey = Selected == null ? null : KeyOf(Selected);
        var groups = visible.GroupBy(a => a.Candidate.Entry is { } entry ? $"{a.Candidate.Kind}:{entry}:{a.Subject}" : a.Candidate.Id)
            .Select(g => g.OrderByDescending(i => i.Confidence).ToList())
            .OrderBy(g => g[0].Category.Order).ThenByDescending(g => g[0].Confidence).ThenByDescending(g => g.Count).ThenBy(g => g[0].Subject, StringComparer.CurrentCultureIgnoreCase);
        var list = new List<SniffSuggestionRow>();
        foreach (var items in groups)
        {
            if (items.Count == 1)
            {
                items[0].SetGroup(null);
                list.Add(items[0]);
                continue;
            }
            var group = new SniffSuggestionGroup(items[0].Category, items);
            foreach (var item in items)
                item.SetGroup(group);
            list.Add(group);
            if (!expanded.Contains(KeyOf(group)))
                continue;
            group.IsExpanded = true;
            list.AddRange(items);
        }
        Rows = new ObservableCollection<SniffSuggestionRow>(list);
        Selected = selectedKey == null ? null : Rows.FirstOrDefault(r => KeyOf(r) == selectedKey);
        UpdateEmptyText();
        UpdateStatus();
    }

    private bool IsShown(ExtractionConfidence confidence) => confidence switch
    {
        ExtractionConfidence.High => ShowHigh,
        ExtractionConfidence.Medium => ShowMedium,
        _ => ShowLow
    };

    private static string KeyOf(SniffSuggestionRow row) => row.IsGroup ? $"{row.Category.Kind}:{row.Name}" : row.Items[0].Candidate.Id;

    /// <param name="row">a group, or one of its suggestions</param>
    /// <param name="value">null = the other way than now</param>
    public void SetExpanded(SniffSuggestionRow? row, bool? value)
    {
        var group = row as SniffSuggestionGroup ?? (row as SniffSuggestionViewModel)?.Group;
        if (group == null || (value ?? !group.IsExpanded) == group.IsExpanded)
            return;
        var at = Rows.IndexOf(group);
        if (at < 0)
            return;
        group.IsExpanded = !group.IsExpanded;
        if (group.IsExpanded)
        {
            expanded.Add(KeyOf(group));
            for (int i = 0; i < group.Items.Count; ++i)
                Rows.Insert(at + 1 + i, group.Items[i]);
        }
        else
        {
            expanded.Remove(KeyOf(group));
            if (Selected is SniffSuggestionViewModel item && item.Group == group)
                Selected = group;
            for (int i = group.Items.Count; i > 0; --i)
                Rows.RemoveAt(at + i);
        }
    }

    private void ExpandAll(bool value)
    {
        foreach (var group in Rows.OfType<SniffSuggestionGroup>())
            if (value)
                expanded.Add(KeyOf(group));
            else
                expanded.Remove(KeyOf(group));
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
    public IReadOnlyList<string> Summary => Selected is SniffSuggestionViewModel { Candidate.Summary: { Count: > 0 } summary } ? summary : [];
    public bool HasSummary => Summary.Count > 0;
    /// <summary>The summary tells the same with less words.</summary>
    public bool HasDetail => !HasSummary && Selected is { Detail.Length: > 0 };
    public string SummaryCaption => Selected?.Category.Kind switch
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
    public string ApplyText => HasChecked ? $"Apply {CheckedCount} checked" : Selected is { IsGroup: true, HasSql: true } ? $"Apply {Selected.CountText} selected" : "Apply selected";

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
        Notes = row == null ? [] : [.. SniffSuggestionGroup.MergeNotes(row.Items.SelectMany(i => i.Notes)).Take(MaxNotes)];
        RaisePropertyChanged(nameof(HasNotes));
    }

    private async Task ShowDetails(SniffSuggestionRow? row)
    {
        var version = ++previewVersion;
        ShowNotes(row);
        var text = new StringBuilder();
        foreach (var item in row?.Items.Take(MaxPreviews) ?? Array.Empty<SniffSuggestionViewModel>())
        {
            if (text.Length > 0)
                text.Append("\n\n");
            text.Append(await Describe(item.Candidate));
            if (version != previewVersion)
                return;
        }
        if (row?.Items.Count > MaxPreviews)
            text.Append($"\n\n-- and {row.Items.Count - MaxPreviews} more");
        Preview.FromString(text.ToString());
        HasPreview = text.Length > 0;
    }

    private async Task<string> Describe(SniffCandidate candidate)
    {
        if (candidate.CreateQuery is { } create)
            return (await create(false))?.QueryString.Trim() ?? "-- not supported on this core";
        if (await scripts.SqlOfDrafts(candidate) is { } sql)
            return $"-- a draft: the script editor adds it to the script which is there\n{sql}";
        if (candidate.Drafts.Count > 0)
            return string.Join("\n\n", candidate.Drafts.Select(draft => $"-- a draft of a script, as {draft.Tool} takes it\n" + draft.ToReadableText()));
        // (the summary and the notes tell it in words)
        return candidate is { Summary.Count: 0, Notes.Count: 0 } && candidate.Details is { } details ? "-- what was seen\n" + JsonSerializer.Serialize(details, DraftFormat) : "";
    }

    /// <returns>null = there is none, the user was told why</returns>
    private async Task<string?> MakeSql(List<SniffSuggestionViewModel> chosen)
    {
        if (chosen.Count == 0)
        {
            await Message("Nothing is chosen", "Check or select suggestions which have SQL first.");
            return null;
        }
        var sql = new StringBuilder();
        try
        {
            foreach (var item in chosen)
            {
                // true: the document can be executed, so new spawns and paths get ids of the user
                var query = await item.Candidate.CreateQuery!(true);
                if (query == null || string.IsNullOrWhiteSpace(query.QueryString))
                    continue;
                sql.Append("-- ").Append(item.Candidate.Title.Replace('\n', ' ')).Append('\n').Append(query.QueryString.Trim()).Append("\n\n");
            }
        }
        catch (Exception e) when (e is IdSourceNotConfiguredException or NoMoreIdsException or IMySqlExecutor.DatabaseExecutorException or McpToolException)
        {
            await Message("Can't make the SQL", e.Message);
            return null;
        }
        return sql.ToString();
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
        await textDocumentService.ExecuteSqlSaveSession(sql, true);
        // what is in the database now is not a suggestion any more, what failed stays (and stays checked)
        await Refresh();
        // the next one is where the applied one was
        if (position >= 0 && Rows.Count > 0)
            Selected = Rows[Math.Min(position, Rows.Count - 1)];
    }

    private async Task OpenDraft()
    {
        if (DraftToOpen is not { Candidate: var candidate } suggestion)
            return;
        // a scene is read from its sniff again
        int document = -1;
        if (candidate.Scene is { } scene && (!compared[scene.Sniff].Document.TryGetTarget(out var sniff) || (document = documentManager.OpenedDocuments.IndexOf(sniff)) < 0))
        {
            Status = "The sniff is closed";
            return;
        }
        try
        {
            (var sql, suggestion.NotesOfDraft) = await draftOpener.Open(candidate, document);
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

    private Task Message(string title, string content) => messageBoxService.ShowDialog(new MessageBoxFactory<bool>()
        .SetTitle(title).SetMainInstruction(title).SetContent(content).WithOkButton(true).Build());

    /// <param name="row">what to look for</param>
    /// <param name="chosen">one of its packets, null = the best one</param>
    private void GoToPacket(SniffSuggestionRow? row, int? chosen = null)
    {
        if (!TryFindPacket(row, chosen, out var document, out var packet))
            return;
        if (!document.SelectPacket(packet))
        {
            // the user would look at something else and not know it
            document.SelectPacketOrPrevious(packet);
            statusBar.PublishNotification(new PlainNotification(NotificationType.Warning, $"Packet {packet} is hidden by the filter of the sniff"));
        }
        documentManager.ActiveDocument = document;
    }

    private async Task ShowInReplay(SniffSuggestionRow? row)
    {
        if (!TryFindPacket(row, null, out var document, out var packet))
            return;
        // a packet can have many objects: the one which the suggestion is about is selected
        UniversalGuid? actor = null;
        if (row!.Items.First(i => i.HasPackets).Candidate is var candidate && compared.FirstOrDefault(c => c.Document.TryGetTarget(out var d) && d == document).Sniff is { } sniff &&
            SniffCandidatePackets.FindGuid(sniff.Events, candidate, packet) is { } guid)
            foreach (var known in sniff.Objects.Keys)
                if (known.Entry != 0 && known.ToHexString() == guid)
                    actor = known;
        await document.ShowInReplay(packet, actor);
    }

    private bool TryFindPacket(SniffSuggestionRow? row, int? chosen, [NotNullWhen(true)] out PacketDocumentViewModel? document, out int packet)
    {
        document = null;
        packet = 0;
        if (row?.Items.FirstOrDefault(i => i.HasPackets)?.Candidate is not { } candidate)
            return false;
        (var source, packet) = FindPacket(candidate, chosen);
        if (source != null && source.TryGetTarget(out document) && documentManager.OpenedDocuments.Contains(document))
            return true;
        Status = source == null ? $"Packet {packet}, but it is not known of which sniff" : "The sniff is closed";
        return false;
    }

    private (WeakReference<PacketDocumentViewModel>? Document, int Packet) FindPacket(SniffCandidate candidate, int? chosen)
    {
        var (sniff, packet) = SniffCandidatePackets.Find(compared.Select(c => c.Sniff.Events).ToList(), candidate, chosen is { } one ? new[] { one } : candidate.Packets);
        return (sniff is { } i ? compared[i].Document : null, packet);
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
