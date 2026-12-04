using System;
using System.Threading.Tasks;
using WDE.Common.Managers;
using WDE.Common.Services.MessageBox;
using WDE.Common.Solution;
using WDE.Common.Types;
using WDE.Common.Utils;
using WDE.MVVM;

namespace WoWDatabaseEditorCore.Avalonia.Managers;

public class WindowViewModelDocumentWrapper : ObservableBase, IWindowViewModel, IClosableDialog
{
    private readonly IDocument document;
    private readonly Lazy<IMessageBoxService>? messageBoxService;

    public IDocument Document => document;

    // a database document (table editor, script...) in its own window: it needs Save, and closing it with unsaved
    // changes must ask, like closing its tab does
    public bool IsSaveable => document is ISolutionItemDocument;

    public WindowViewModelDocumentWrapper(IDocument document, Lazy<IMessageBoxService>? messageBoxService = null)
    {
        this.document = document;
        this.messageBoxService = messageBoxService;

        Watch(this.document.ToObservable(x => x.Title), () => Title);
    }

    public int DesiredWidth => 900;
    public int DesiredHeight => 700;
    public string Title => document.Title;
    public bool Resizeable => true;
    public ImageUri? Icon => document.Icon;

    public event Action? Close;

    public void OnClose() => TryClose().ListenErrors();

    private async Task TryClose()
    {
        if (IsSaveable && document.IsModified && messageBoxService != null)
        {
            var answer = await messageBoxService.Value.ShowDialog(new MessageBoxFactory<int>()
                .SetTitle("Document is modified")
                .SetMainInstruction($"Do you want to save the changes of {document.Title}?")
                .SetContent("Your changes will be lost if you don't save them.")
                .WithButton("Save", 1, true)
                .WithButton("Don't save", 2)
                .WithButton("Cancel", 0, false, true) // 0 = also a box closed any other way
                .Build());
            if (answer != 1 && answer != 2)
                return;
            if (answer == 1)
            {
                await document.Save.ExecuteAsync();
                if (document.IsModified) // the save failed (the editor told why): keep the window
                    return;
            }
        }
        Close?.Invoke();
    }
}
