using System;
using System.Windows.Input;
using AsyncAwaitBestPractices.MVVM;
using Prism.Commands;
using WDE.Common.History;
using WDE.Common.Managers;
using WDE.Common.Types;
using WDE.Common.Utils;
using WDE.MVVM;
using WDE.WhatsNew.Services;

namespace WDE.WhatsNew.ViewModels;

public class WhatsNewViewModel : ObservableBase, IDocument
{
    private readonly IWindowManager windowManager;

    public WhatsNewViewModel(IWindowManager windowManager)
    {
        this.windowManager = windowManager;
        OpenInBrowserCommand = new DelegateCommand(() => OpenExternal(PageUri(isDark: false)));
    }

    public string Title => "What's new";
    public ImageUri? Icon => new ImageUri("Icons/document_party.png");
    public ICommand Undo => AlwaysDisabledCommand.Command;
    public ICommand Redo => AlwaysDisabledCommand.Command;
    public ICommand Copy => AlwaysDisabledCommand.Command;
    public ICommand Cut => AlwaysDisabledCommand.Command;
    public ICommand Paste => AlwaysDisabledCommand.Command;
    public IAsyncCommand Save => AlwaysDisabledAsyncCommand.Command;
    public IAsyncCommand? CloseCommand { get; set; }
    public bool CanClose => true;
    public bool IsModified => false;
    public IHistoryManager? History => null;

    public ICommand OpenInBrowserCommand { get; }

    /// <summary>the page follows the editor's theme (the page can't see it: prefers-color-scheme is the system's)</summary>
    public Uri PageUri(bool isDark) => new Uri(new Uri(WhatsNewService.IndexPath).AbsoluteUri + (isDark ? "?theme=dark" : "?theme=light"));

    /// <summary>links to the web (GitHub, Discord...) open in the system browser, never inside the tab</summary>
    public void OpenExternal(Uri uri)
    {
        try
        {
            windowManager.OpenUrl(uri.IsFile ? uri.LocalPath : uri.AbsoluteUri);
        }
        catch (Exception e)
        {
            Console.WriteLine("Couldn't open " + uri + ": " + e.Message);
        }
    }

}
