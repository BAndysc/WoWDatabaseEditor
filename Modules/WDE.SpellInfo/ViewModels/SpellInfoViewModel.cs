using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using AsyncAwaitBestPractices.MVVM;
using Prism.Commands;
using PropertyChanged.SourceGenerator;
using WDE.ClientData.Spells;
using WDE.Common.History;
using WDE.Common.Managers;
using WDE.Common.Services;
using WDE.Common.Types;
using WDE.Common.Utils;
using WDE.MVVM;
using WDE.SpellInfo.Model;
using WDE.SpellInfo.Services;

namespace WDE.SpellInfo.ViewModels;

public sealed class SpellSearchResult
{
    public int Id { get; init; }
    public required string Name { get; init; }
    public string? Subtext { get; init; }
    public override string ToString() => $"{Id} {Name}";
}

/// <summary>The spell info document: search spells by id / name, browse them with history, follow spell links.</summary>
public partial class SpellInfoViewModel : ObservableBase, IDocument
{
    private const int MaxResults = 500;

    private readonly ISpellInfoService spellInfoService;
    private readonly IClipboardService clipboardService;
    private readonly Stack<int> back = new();
    private readonly Stack<int> forward = new();
    private CancellationTokenSource? searchCancellation;
    private SpellSchema? schema;

    [Notify] private string searchText = "";
    [Notify] private SpellSearchResult? selectedResult;
    [Notify] private bool isSearchOpen;
    [Notify] private SpellText? text;
    [Notify] private int? spellId;
    [Notify] private string? status;
    [Notify] private bool isLoading = true;
    [Notify] private string loadingText = "Loading client data...";

    public ObservableCollection<SpellSearchResult> Results { get; } = new();

    public DelegateCommand BackCommand { get; }
    public DelegateCommand ForwardCommand { get; }
    public DelegateCommand<int?> OpenSpellCommand { get; }
    public DelegateCommand CopyCommand { get; }

    public DelegateCommand<int?> OpenSpellInNewTabCommand { get; }

    public SpellInfoViewModel(ISpellInfoService spellInfoService, IClipboardService clipboardService, Lazy<ISpellInfoPageService> pageService)
    {
        this.spellInfoService = spellInfoService;
        this.clipboardService = clipboardService;
        OpenSpellInNewTabCommand = new DelegateCommand<int?>(id =>
        {
            if (id.HasValue)
                pageService.Value.OpenNew(id.Value);
        });
        BackCommand = new DelegateCommand(GoBack, () => back.Count > 0);
        ForwardCommand = new DelegateCommand(GoForward, () => forward.Count > 0);
        OpenSpellCommand = new DelegateCommand<int?>(id =>
        {
            if (id.HasValue)
                Navigate(id.Value);
        });
        CopyCommand = new DelegateCommand(() =>
        {
            if (text != null)
                clipboardService.SetText(text.ToString());
        }, () => text != null).ObservesProperty(() => Text);

        On(() => SearchText, text => Search(text).ListenErrors());
        Initialize().ListenErrors();
    }

    /// <summary>Opens a search result (the selected one, else the first): here, or in a new tab.</summary>
    public void OpenResult(SpellSearchResult? result, bool newTab)
    {
        result ??= SelectedResult ?? (Results.Count > 0 ? Results[0] : null);
        if (result == null)
            return;
        IsSearchOpen = false;
        if (newTab)
            OpenSpellInNewTabCommand.Execute(result.Id);
        else
            Navigate(result.Id);
    }

    /// <summary>Moves the highlighted search result (arrow keys in the search box).</summary>
    public void MoveSelection(int delta)
    {
        if (Results.Count == 0)
            return;
        IsSearchOpen = true;
        int index = SelectedResult == null ? (delta > 0 ? 0 : Results.Count - 1) : Results.IndexOf(SelectedResult) + delta;
        SelectedResult = Results[Math.Clamp(index, 0, Results.Count - 1)];
    }

    private int? pendingSpell;
    private int loadingVersion;

    /// <summary>Shows a spell (the document may still be opening the client data).</summary>
    public void Open(int spellId)
    {
        if (schema == null)
            pendingSpell = spellId;
        else
            Navigate(spellId);
    }

    private async Task Initialize()
    {
        LoadingText = "Loading client data...";
        schema = await Task.Run(() => spellInfoService.Schema);
        IsLoading = false;
        if (schema == null)
        {
            Status = "No client data: set the DBC folder in the DBC settings.";
            return;
        }
        Status = null;
        if (pendingSpell is { } pending)
            Navigate(pending);

    }

    // ---- navigation ----------------------------------------------------------------------------------------

    private void Navigate(int spellId)
    {
        if (this.spellId == spellId)
            return;
        if (this.spellId is { } current)
            back.Push(current);
        forward.Clear();
        Show(spellId).ListenErrors();
    }

    private void GoBack()
    {
        if (back.Count == 0)
            return;
        if (spellId is { } current)
            forward.Push(current);
        Show(back.Pop()).ListenErrors();
    }

    private void GoForward()
    {
        if (forward.Count == 0)
            return;
        if (spellId is { } current)
            back.Push(current);
        Show(forward.Pop()).ListenErrors();
    }

    private async Task Show(int id)
    {
        // the first spell also builds the reverse lookups (triggered by, modified by...): a few seconds on retail
        // shown only when it takes a moment: a usual spell renders in milliseconds and shouldn't flash
        LoadingText = Text == null ? "Loading spell data..." : "Loading...";
        var loading = ++loadingVersion;
        _ = Task.Delay(150).ContinueWith(_ =>
        {
            if (loading == loadingVersion)
                IsLoading = true;
        }, TaskScheduler.FromCurrentSynchronizationContext());
        (SpellText? shown, string name) result;
        try
        {
            result = await Task.Run(() => (spellInfoService.GetText(id), spellInfoService.Schema?.GetName(id) ?? ""));
        }
        finally
        {
            ++loadingVersion;
            IsLoading = false;
        }
        var (shown, name) = result;
        BackCommand.RaiseCanExecuteChanged();
        ForwardCommand.RaiseCanExecuteChanged();
        if (shown == null)
        {
            Status = $"Spell {id} doesn't exist in the client data.";
            return;
        }
        Status = null;
        spellName = name;
        SpellId = id;
        Text = shown;
        RaisePropertyChanged(nameof(Title));
    }

    // ---- search --------------------------------------------------------------------------------------------

    private async Task Search(string text)
    {
        if (schema == null)
            return;
        searchCancellation?.Cancel();
        var cancellation = searchCancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var found = await Task.Run(() => Find(schema, text.Trim(), token), token);
        if (token.IsCancellationRequested)
            return;
        Results.Clear();
        foreach (var result in found)
            Results.Add(result);
        SelectedResult = Results.Count > 0 ? Results[0] : null;
        IsSearchOpen = Results.Count > 0 && text.Trim().Length > 0;
    }

    private static string? Subtext(SpellSchema schema, int id)
    {
        var subtext = schema.GetString(id, SpellFields.NameSubtext);
        return subtext.Length > 0 ? subtext : null;
    }

    /// <summary>The spell with the id first, then the spells whose name contains the text, in file order.
    /// Names are compared straight on the mapped bytes: only the matches get strings.</summary>
    private static List<SpellSearchResult> Find(SpellSchema schema, string text, CancellationToken token)
    {
        var results = new List<SpellSearchResult>();
        if (schema.NameTable == null)
            return results;
        var name = schema.NameColumn;
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && schema.Exists(id))
            results.Add(new SpellSearchResult { Id = id, Name = schema.GetName(id), Subtext = Subtext(schema, id) });
        if (text.Length == 0)
            return results;
        int exact = results.Count;
        int checkedRows = 0;
        foreach (var row in schema.AllSpells())
        {
            if ((++checkedRows & 4095) == 0 && token.IsCancellationRequested)
                break;
            if (row.Id == id || !row.StringContains(name, text))
                continue;
            results.Add(new SpellSearchResult { Id = row.Id, Name = row.GetString(name), Subtext = Subtext(schema, row.Id) });
            if (results.Count >= MaxResults)
                break;
        }
        // by id like SpellWork, the exact id match stays first
        results.Sort(exact, results.Count - exact, Comparer<SpellSearchResult>.Create((a, b) => a.Id.CompareTo(b.Id)));
        return results;
    }

    // ---- IDocument -----------------------------------------------------------------------------------------

    private string spellName = "";

    public string Title => spellId is { } id ? (spellName.Length > 0 ? $"{spellName} ({id})" : $"Spell {id}") : "Spell info";
    public ImageUri? Icon => new ImageUri("Icons/document_spell.png");
    public ICommand Undo => AlwaysDisabledCommand.Command;
    public ICommand Redo => AlwaysDisabledCommand.Command;
    public ICommand Copy => CopyCommand;
    public ICommand Cut => AlwaysDisabledCommand.Command;
    public ICommand Paste => AlwaysDisabledCommand.Command;
    public IAsyncCommand Save => AlwaysDisabledAsyncCommand.Command;
    public IAsyncCommand? CloseCommand { get; set; }
    public bool CanClose => true;
    public bool IsModified => false;
    public IHistoryManager? History => null;
}
