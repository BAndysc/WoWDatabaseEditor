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

    private void OnDoubleTapped(object? sender, TappedEventArgs e) => GoToPacket();

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        GoToPacket();
        e.Handled = true;
    }

    private void GoToPacket() => (DataContext as SniffSuggestionsDocumentViewModel)?.GoToPacketCommand.Execute(null);
}
