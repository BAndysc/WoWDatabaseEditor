using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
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
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.ViewModels;

public partial class SniffSuggestionViewModel : ObservableBase
{
    [Notify] private bool isChecked;

    public SniffSuggestionViewModel(SniffCandidate candidate)
    {
        Candidate = candidate;
    }

    public SniffCandidate Candidate { get; }
    public string Kind => Candidate.Kind;
    public string Confidence => Candidate.Confidence.ToString();
    public string Title => Candidate.Title;
    /// <summary>What there is to do with it: a query, a draft of a script, or only something to know.</summary>
    public string Type => Candidate.CreateQuery != null ? "SQL" : Candidate.Draft != null || Candidate.Scene != null ? "script draft" : "note";
}

public sealed record SniffSuggestionKind(string? Kind, string Name)
{
    public override string ToString() => Name;
}

/// <summary>What the sniff has and the database does not: the user picks what to turn into a SQL document.</summary>
[AutoRegister]
public partial class SniffSuggestionsDocumentViewModel : ObservableBase, IDocument
{
    private static readonly SniffSuggestionKind AllKinds = new(null, "All kinds");
    private static readonly JsonSerializerOptions DraftFormat = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly WeakReference<PacketDocumentViewModel> parent;
    private readonly SniffEventIndexService index;
    private readonly SniffExtractionService extraction;
    private readonly IDocumentManager documentManager;
    private readonly ITextDocumentService textDocumentService;
    private readonly IMessageBoxService messageBoxService;
    private readonly IScriptDraftOpener draftOpener;
    private readonly CancellationTokenSource closed = new();

    private List<SniffSuggestionViewModel> all = new();
    private List<(WeakReference<PacketDocumentViewModel> Document, SniffEventCollector Sniff)> compared = new();
    private int previewVersion;
    private bool isBulkCheck;

    [Notify] private IReadOnlyList<SniffSuggestionViewModel> visible = Array.Empty<SniffSuggestionViewModel>();
    [Notify] private SniffSuggestionViewModel? selected;
    [Notify] private IReadOnlyList<SniffSuggestionKind> kinds = new[] { AllKinds };
    [Notify] private SniffSuggestionKind? selectedKind = AllKinds;
    [Notify] private ExtractionConfidence minConfidence = ExtractionConfidence.Medium;
    [Notify] private string searchText = "";
    [Notify] private bool allSniffs;
    [Notify] private bool isLoading;
    [Notify] private string status = "";
    [Notify] private string notes = "";

    public IReadOnlyList<ExtractionConfidence> Confidences { get; } = new[] { ExtractionConfidence.Low, ExtractionConfidence.Medium, ExtractionConfidence.High };
    public INativeTextDocument Preview { get; }

    public IAsyncCommand RefreshCommand { get; }
    public IAsyncCommand OpenSqlCommand { get; }
    public AsyncAutoCommand OpenDraftCommand { get; }
    public ICommand CheckVisibleCommand { get; }
    public ICommand UncheckAllCommand { get; }
    public ICommand GoToPacketCommand { get; }
    public AsyncAutoCommand ShowInReplayCommand { get; }

    public SniffSuggestionsDocumentViewModel(PacketDocumentViewModel parent, SniffEventIndexService index, SniffExtractionService extraction,
        IDocumentManager documentManager, ITextDocumentService textDocumentService, IMessageBoxService messageBoxService, IScriptDraftOpener draftOpener,
        INativeTextDocument preview)
    {
        this.parent = new WeakReference<PacketDocumentViewModel>(parent);
        this.index = index;
        this.extraction = extraction;
        this.documentManager = documentManager;
        this.textDocumentService = textDocumentService;
        this.messageBoxService = messageBoxService;
        this.draftOpener = draftOpener;
        Preview = preview;
        Title = $"{parent.Title} suggestions";
        RefreshCommand = new AsyncAutoCommand(Refresh);
        OpenSqlCommand = new AsyncAutoCommand(OpenSql);
        OpenDraftCommand = new AsyncAutoCommand(OpenDraft, () => Selected?.Candidate is { } candidate && draftOpener.CanOpen(candidate));
        CheckVisibleCommand = new DelegateCommand(() => SetChecked(Visible, true));
        UncheckAllCommand = new DelegateCommand(() => SetChecked(all, false));
        GoToPacketCommand = new DelegateCommand(GoToPacket);
        var canReplay = parent.CanShowInReplay;
        ShowInReplayCommand = new AsyncAutoCommand(ShowInReplay, () => canReplay && Selected?.Candidate is { Packets.Count: > 0 });

        On(() => SelectedKind, _ => Filter());
        On(() => MinConfidence, _ => Filter());
        On(() => SearchText, _ => Filter());
        On(() => Selected, item =>
        {
            OpenDraftCommand.RaiseCanExecuteChanged();
            ShowInReplayCommand.RaiseCanExecuteChanged();
            ShowDetails(item).ListenErrors();
        });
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
        Status = "Comparing the sniff with the database...";
        try
        {
            var documents = AllSniffs ? documentManager.OpenedDocuments.OfType<PacketDocumentViewModel>().Prepend(document).Distinct().ToList() : new List<PacketDocumentViewModel> { document };
            var sniffs = new List<SniffEventCollector>();
            foreach (var sniff in documents)
                sniffs.Add(await index.Get(sniff));
            var candidates = await Task.Run(() => extraction.Extract(sniffs, null, null, false, closed.Token), closed.Token);
            compared = documents.Zip(sniffs, (d, s) => (new WeakReference<PacketDocumentViewModel>(d), s)).ToList();
            var wasChecked = all.Where(a => a.IsChecked).Select(a => a.Candidate.Id).ToHashSet();
            all = candidates.OrderBy(c => c.Kind, StringComparer.Ordinal).ThenByDescending(c => c.Confidence).ThenBy(c => c.Entry)
                .Select(c => new SniffSuggestionViewModel(c) { IsChecked = wasChecked.Contains(c.Id) }).ToList();
            foreach (var item in all)
                item.PropertyChanged += (_, _) =>
                {
                    if (!isBulkCheck)
                        UpdateStatus();
                };
            var previous = SelectedKind?.Kind;
            Kinds = all.GroupBy(a => a.Kind).Select(g => new SniffSuggestionKind(g.Key, $"{g.Key} ({g.Count()})")).Prepend(AllKinds).ToList();
            SelectedKind = Kinds.FirstOrDefault(k => k.Kind == previous) ?? AllKinds;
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
        }
    }

    private void Filter()
    {
        var search = SearchText.Trim();
        Visible = all.Where(a => (SelectedKind?.Kind == null || a.Kind == SelectedKind.Kind) && a.Candidate.Confidence >= MinConfidence &&
                                 (search.Length == 0 || a.Title.Contains(search, StringComparison.OrdinalIgnoreCase))).ToList();
        UpdateStatus();
    }

    private void SetChecked(IReadOnlyList<SniffSuggestionViewModel> items, bool value)
    {
        isBulkCheck = true;
        foreach (var item in items)
            item.IsChecked = value && item.Candidate.CreateQuery != null;
        isBulkCheck = false;
        UpdateStatus();
    }

    private void UpdateStatus() => Status = $"{Visible.Count} of {all.Count} shown, {all.Count(a => a.IsChecked)} checked";

    private async Task ShowDetails(SniffSuggestionViewModel? item)
    {
        var version = ++previewVersion;
        Notes = item == null ? "" : string.Join("\n", item.Candidate.Notes.Select(n => "• " + n));
        string text = "";
        if (item?.Candidate.CreateQuery is { } create)
            text = (await create(false))?.QueryString ?? "-- not supported on this core";
        else if (item?.Candidate.Draft is { } draft)
            text = $"-- a draft of a script, as {draft.Tool} takes it\n" + JsonSerializer.Serialize(draft.Arguments, DraftFormat);
        else if (item?.Candidate.Details is { } details)
            text = "-- what was seen\n" + JsonSerializer.Serialize(details, DraftFormat);
        if (version == previewVersion)
            Preview.FromString(text);
    }

    private async Task OpenSql()
    {
        var chosen = all.Where(a => a.IsChecked && a.Candidate.CreateQuery != null).ToList();
        if (chosen.Count == 0)
        {
            await Message("Nothing to open", "Check the suggestions which have SQL first.");
            return;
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
                sql.Append("-- ").Append(item.Title.Replace('\n', ' ')).Append('\n').Append(query.QueryString.Trim()).Append("\n\n");
            }
        }
        catch (Exception e) when (e is IdSourceNotConfiguredException or NoMoreIdsException or IMySqlExecutor.DatabaseExecutorException)
        {
            await Message("Can't make the SQL", e.Message);
            return;
        }
        documentManager.OpenDocument(textDocumentService.CreateDocument($"{Title} (SQL)", sql.ToString(), "sql", true));
    }

    private async Task OpenDraft()
    {
        if (Selected?.Candidate is not { } candidate)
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
            var sql = await draftOpener.Open(candidate, document);
            if (sql.Length > 0)
                documentManager.OpenDocument(textDocumentService.CreateDocument($"{candidate.Title.Split(" (")[0]} scene (SQL)", "-- for the scripts of the scene, execute it before they are used\n" + sql, "sql", true));
        }
        catch (McpToolException e)
        {
            await Message("Can't open the draft", e.Message);
        }
    }

    private Task Message(string title, string content) => messageBoxService.ShowDialog(new MessageBoxFactory<bool>()
        .SetTitle(title).SetMainInstruction(title).SetContent(content).WithOkButton(true).Build());

    private void GoToPacket()
    {
        if (!TryFindPacketOfSelected(out var document, out var packet))
            return;
        document.SelectPacket(packet);
        documentManager.ActiveDocument = document;
    }

    private async Task ShowInReplay()
    {
        if (TryFindPacketOfSelected(out var document, out var packet))
            await document.ShowInReplay(packet);
    }

    private bool TryFindPacketOfSelected([NotNullWhen(true)] out PacketDocumentViewModel? document, out int packet)
    {
        document = null;
        packet = 0;
        if (Selected?.Candidate is not { Packets.Count: > 0 } candidate)
            return false;
        (var source, packet) = FindPacket(candidate);
        if (source != null && source.TryGetTarget(out document) && documentManager.OpenedDocuments.Contains(document))
            return true;
        Status = source == null ? $"Packet {packet}, but it is not known of which sniff" : "The sniff is closed";
        return false;
    }

    private (WeakReference<PacketDocumentViewModel>? Document, int Packet) FindPacket(SniffCandidate candidate)
    {
        var (sniff, packet) = SniffCandidatePackets.Find(compared.Select(c => c.Sniff.Events).ToList(), candidate);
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
    public IAsyncCommand Save => AlwaysDisabledAsyncCommand.Command;
    public IAsyncCommand? CloseCommand { get; set; }
    public bool CanClose => true;
}
