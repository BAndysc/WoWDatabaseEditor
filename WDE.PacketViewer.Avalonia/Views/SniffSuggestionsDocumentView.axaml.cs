using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using WDE.PacketViewer.ViewModels;

namespace WDE.PacketViewer.Avalonia.Views;

public partial class SniffSuggestionsDocumentView : UserControl
{
    public SniffSuggestionsDocumentView()
    {
        InitializeComponent();
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        // two fast clicks on a check box or an arrow are not for the row, nor are those on the empty space
        if (e.Source is not Visual source || source.FindAncestorOfType<ToggleButton>(true) != null || source.FindAncestorOfType<ListBoxItem>(true) == null)
            return;
        Open();
        e.Handled = true;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not SniffSuggestionsDocumentViewModel { Selected: { } row } viewModel)
            return;
        switch (e.Key)
        {
            case Key.Enter:
                Open();
                break;
            case Key.Space:
                row.IsChecked = row.IsChecked != true;
                break;
            case Key.Left:
                viewModel.SetExpanded(row, false);
                break;
            case Key.Right when row.IsGroup:
                viewModel.SetExpanded(row, true);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void Open()
    {
        if (DataContext is not SniffSuggestionsDocumentViewModel { Selected: { } row } viewModel)
            return;
        if (row.IsGroup)
            viewModel.SetExpanded(row, null);
        else
            viewModel.GoToPacketCommand.Execute(row);
    }
}
