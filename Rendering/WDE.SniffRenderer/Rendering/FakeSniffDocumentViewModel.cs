using System.Windows.Input;
using AsyncAwaitBestPractices.MVVM;
using Prism.Ioc;
using WDE.Common.History;
using WDE.Common.Managers;
using WDE.Common.Utils;
using WDE.MapRenderer;
using WDE.Module.Attributes;
using WDE.MVVM;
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
        if (document == null || !document.TryGetTarget(out var packets) || !documentManager.OpenedDocuments.Contains(packets))
            return;
        packets.SelectPacketOrPrevious(packetNumber);
        documentManager.ActiveDocument = packets;
    });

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