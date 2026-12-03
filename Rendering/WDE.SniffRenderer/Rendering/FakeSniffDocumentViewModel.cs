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
public class FakeSniffDocumentViewModel : ObservableBase, IDocument
{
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
        IContainerProvider containerProvider)
    {
        document = packetDocument == null ? null : new WeakReference<PacketDocumentViewModel>(packetDocument);
        Replay = replay;
        Title = packetDocument == null ? "Sniff reply" : $"{packetDocument.Title} Replay";
        SniffName = packetDocument == null ? "Sniff" : packetDocument.Title;
        AutoDispose(gameView.RegisterGameModule((c) => c.Resolve<SniffGameModule>((typeof(FakeSniffDocumentViewModel), this))));
    }
}