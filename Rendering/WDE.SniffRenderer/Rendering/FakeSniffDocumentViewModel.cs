using System.Windows.Input;
using AsyncAwaitBestPractices.MVVM;
using Prism.Ioc;
using WDE.Common.History;
using WDE.Common.Managers;
using WDE.Common.Utils;
using WDE.MapRenderer;
using WDE.Module.Attributes;
using WDE.MVVM;
using WDE.MVVM.Observable;
using WDE.PacketViewer.Services;
using WDE.PacketViewer.ViewModels;

namespace WDE.SniffRenderer.Rendering;

[AutoRegister]
// not opened as a tab any more (it was a blank one, only keeping the replay alive): shown in the 3D view, closed
// with the "Sniff Replay" window's close button or with the sniff document
public class FakeSniffDocumentViewModel : ObservableBase, IDocument, WDE.PacketViewer.Processing.ISniffReplayResult
{
    private readonly WDE.Common.Services.IGameViewService gameViewService;
    private readonly WDE.Common.Tasks.IMainThread mainThread;
    private readonly IDocumentManager documentManager;
    private Moment? askedMoment;
    private readonly int[] playedPackets;
    private volatile bool filterChanged;

    /// <summary>A time of the replay to go to, and who to look at there</summary>
    public sealed record Moment(long Time, WowPacketParser.Proto.UniversalGuid? Actor);

    public SniffReplay Replay { get; }
    public ICommand Undo => AlwaysDisabledCommand.Command;
    public ICommand Redo => AlwaysDisabledCommand.Command;
    public IHistoryManager? History => null;
    public bool IsModified => false;
    public string Title { get; }
    public ICommand Copy => AlwaysDisabledCommand.Command;
    public ICommand Cut => AlwaysDisabledCommand.Command;
    public ICommand Paste => AlwaysDisabledCommand.Command;
    public IAsyncCommand Save => AlwaysDisabledAsyncCommand.Command;
    public IAsyncCommand? CloseCommand { get; set; }
    public bool CanClose => true;

    private WeakReference<PacketDocumentViewModel>? document;

    public string SniffName { get; }

    public FakeSniffDocumentViewModel(SniffReplay replay,
        PacketDocumentViewModel? packetDocument,
        IGameView gameView,
        IContainerProvider containerProvider,
        WDE.Common.Services.IGameViewService gameViewService,
        WDE.Common.Tasks.IMainThread mainThread,
        IDocumentManager documentManager)
    {
        this.gameViewService = gameViewService;
        this.mainThread = mainThread;
        this.documentManager = documentManager;
        document = packetDocument == null ? null : new WeakReference<PacketDocumentViewModel>(packetDocument);
        playedPackets = packetDocument?.FilteredPackets.Select(p => p.Id).ToArray() ?? [];
        if (packetDocument != null)
            AutoDispose(packetDocument.ToObservable(p => p.FilteringInProgress).SubscribeAction(_ => OnPacketsFiltered()));
        Replay = replay;
        Title = packetDocument == null ? "Sniff reply" : $"{packetDocument.Title} Replay";
        SniffName = packetDocument == null ? "Sniff" : packetDocument.Title;
        AutoDispose(gameView.RegisterGameModule((c) => c.Resolve<SniffGameModule>((typeof(FakeSniffDocumentViewModel), this))));
    }

    public void Show()
    {
        WDE.Common.USAGE.Count("3d_action", ("action", "sniff_replay_open"));
        gameViewService.Open();
    }

    public void ShowMoment(DateTime time, WowPacketParser.Proto.UniversalGuid? actor)
    {
        // the game thread takes it: the module may not be there yet
        Interlocked.Exchange(ref askedMoment, new Moment((long)(time - Replay.StartTime).TotalMilliseconds, actor));
        gameViewService.Open();
    }

    /// <summary>For the game thread: the moment which was asked for since the last call.</summary>
    public Moment? TakeAskedMoment() => askedMoment == null ? null : Interlocked.Exchange(ref askedMoment, null);

    public bool HasPacketDocument => document != null && document.TryGetTarget(out _);

    /// <summary>From the game thread: shows a packet in the packet list of the sniff.</summary>
    public void ShowPacket(int packetNumber) => mainThread.Dispatch(() =>
    {
        if (!TryGetPackets(out var packets))
            return;
        packets.SelectPacketOrPrevious(packetNumber);
        documentManager.ActiveDocument = packets;
    });

    /// <summary>From the UI thread: does the filter of the sniff name whom to show?</summary>
    public bool FilterShowsOnlySome => TryGetPackets(out var packets) && packets.FilterData.ShowsOnlySome();

    /// <summary>From the UI thread: changes who the filter of the sniff lets through. The replay stays as it is until it
    /// is asked to play again.</summary>
    public void ChangeFilter(FilterChange change, WowPacketParser.Proto.UniversalGuid guid)
    {
        if (TryGetPackets(out var packets))
            packets.ChangeFilter(change, [guid]).ListenErrors();
    }

    /// <summary>The same from the game thread</summary>
    public void RequestFilterChange(FilterChange change, WowPacketParser.Proto.UniversalGuid guid) => mainThread.Dispatch(() => ChangeFilter(change, guid));

    /// <summary>From the UI thread: shows the sniff with what belongs to what an object does at a time of the replay</summary>
    public void FindRelated(WowPacketParser.Proto.UniversalGuid guid, long time)
    {
        if (!TryGetPackets(out var packets))
            return;
        documentManager.ActiveDocument = packets;
        packets.FindRelatedTo(guid, Replay.StartTime.AddMilliseconds(time)).ListenErrors();
    }

    /// <summary>For the game thread: the filter of the sniff lets something else through than what is played</summary>
    public bool FilterChanged => filterChanged;

    /// <summary>From the game thread: plays what the filter lets through now, from the same time on.</summary>
    public void PlayAgain(long time) => mainThread.Dispatch(() =>
    {
        if (TryGetPackets(out var packets))
            packets.ReplayAgain(Replay.StartTime.AddMilliseconds(time)).ListenErrors();
    });

    private bool TryGetPackets([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out PacketDocumentViewModel? packets)
    {
        packets = null;
        return document != null && document.TryGetTarget(out packets) && documentManager.OpenedDocuments.Contains(packets);
    }

    // the packets are put in again after each filtering
    private void OnPacketsFiltered()
    {
        if (document != null && document.TryGetTarget(out var packets) && !packets.LoadingInProgress)
            filterChanged = !IsPlayed(packets);
    }

    private bool IsPlayed(PacketDocumentViewModel packets)
    {
        var now = packets.FilteredPackets;
        if (now.Count != playedPackets.Length)
            return false;
        for (int i = 0; i < playedPackets.Length; ++i)
            if (now[i].Id != playedPackets[i])
                return false;
        return true;
    }

    /// <summary>From the game thread (the replay window's close button): unregisters on the UI thread, not inside
    /// the module's own frame.</summary>
    public void RequestClose() => mainThread.Dispatch(Dispose);

    public event Action? Disposed;

    public override void Dispose()
    {
        base.Dispose();
        var disposed = Disposed;
        Disposed = null;
        disposed?.Invoke();
    }
}