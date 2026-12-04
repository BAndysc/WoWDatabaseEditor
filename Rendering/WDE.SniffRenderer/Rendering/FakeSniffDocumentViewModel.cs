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
public class FakeSniffDocumentViewModel : ObservableBase, IDocument, WDE.PacketViewer.Processing.IBackgroundDumperResult
{
    private readonly WDE.Common.Services.IGameViewService gameViewService;
    private readonly WDE.Common.Tasks.IMainThread mainThread;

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
        WDE.Common.Tasks.IMainThread mainThread)
    {
        this.gameViewService = gameViewService;
        this.mainThread = mainThread;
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