using Avalonia.Controls;
using Avalonia.Input;
using WDE.PacketViewer.ViewModels;
namespace WDE.PacketViewer.Avalonia.Views;

public partial class SniffSuggestionsDocumentView : UserControl
{
    public SniffSuggestionsDocumentView()
    {
        InitializeComponent();
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e) => (DataContext as SniffSuggestionsDocumentViewModel)?.GoToPacketCommand.Execute(null);
}
