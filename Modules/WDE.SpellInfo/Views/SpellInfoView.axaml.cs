using System;
using System.Collections.Generic;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using WDE.SpellInfo.Model;
using WDE.SpellInfo.ViewModels;

namespace WDE.SpellInfo.Views;

public partial class SpellInfoView : UserControl
{
    private SpellInfoViewModel? viewModel;
    // character ranges of the spell links in the text block, for clicks: start, end (exclusive), spell
    private readonly List<(int start, int end, int spell)> links = new();

    public SpellInfoView()
    {
        InitializeComponent();
        SpellTextBlock.PointerMoved += OnTextPointerMoved;
        SpellTextBlock.PointerReleased += OnTextPointerReleased;
        SpellTextBlock.KeyDown += OnTextKeyDown;
        SearchBox.AddHandler(KeyDownEvent, OnSearchKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        SearchBox.GotFocus += (_, _) =>
        {
            if (viewModel is { Results.Count: > 0 } vm && !string.IsNullOrWhiteSpace(vm.SearchText))
                vm.IsSearchOpen = true;
        };
        ResultsList.AddHandler(PointerReleasedEvent, OnResultReleased, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
        ActualThemeVariantChanged += (_, _) => Rebuild();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (viewModel != null)
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        viewModel = DataContext as SpellInfoViewModel;
        if (viewModel != null)
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Rebuild();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SpellInfoViewModel.Text))
        {
            Rebuild();
            // every shown spell starts at its header
            Dispatcher.UIThread.Post(() => Details.Offset = new Vector(0, 0), DispatcherPriority.Loaded);
        }
    }

    // SpellWork's colors; its blue / red are unreadable on a dark background, so the dark theme gets lighter ones
    private IBrush? BrushOf(SpellTextStyle style)
    {
        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        return style switch
        {
            SpellTextStyle.Blue or SpellTextStyle.BlueBold => dark ? new SolidColorBrush(Color.FromRgb(0x7A, 0xA7, 0xFF)) : Brushes.Blue,
            SpellTextStyle.Red => dark ? new SolidColorBrush(Color.FromRgb(0xFF, 0x70, 0x70)) : Brushes.Red,
            SpellTextStyle.Purple => dark ? new SolidColorBrush(Color.FromRgb(0xB8, 0xA2, 0xF0)) : Brushes.MediumPurple,
            _ => null // the theme's text color
        };
    }

    private void Rebuild()
    {
        var inlines = new InlineCollection();
        links.Clear();
        int position = 0;
        if (viewModel?.Text is { } text)
        {
            foreach (var run in text.Runs)
            {
                var inline = new Run(run.Text)
                {
                    FontWeight = run.Style is SpellTextStyle.Bold or SpellTextStyle.BlueBold ? FontWeight.Bold : FontWeight.Normal
                };
                if (BrushOf(run.Style) is { } brush)
                    inline.Foreground = brush;
                inlines.Add(inline);
                if (run.SpellLink != 0)
                    links.Add((position, position + run.Text.Length, run.SpellLink));
                position += run.Text.Length;
            }
        }
        SpellTextBlock.Inlines = inlines;
    }

    private int LinkAt(Point point)
    {
        if (links.Count == 0)
            return 0;
        var padding = SpellTextBlock.Padding;
        var hit = SpellTextBlock.TextLayout.HitTestPoint(new Point(point.X - padding.Left, point.Y - padding.Top));
        if (!hit.IsInside)
            return 0;
        var index = hit.TextPosition;
        foreach (var (start, end, spell) in links)
            if (index >= start && index < end)
                return spell;
        return 0;
    }

    private void OnTextPointerMoved(object? sender, PointerEventArgs e)
    {
        SpellTextBlock.Cursor = LinkAt(e.GetPosition(SpellTextBlock)) != 0 ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
    }

    private void OnTextPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        // a click (not a selection drag) on a spell name opens the spell here; Ctrl / Cmd + click or the middle
        // button opens it in a new tab
        bool middle = e.InitialPressMouseButton == MouseButton.Middle;
        if ((e.InitialPressMouseButton != MouseButton.Left && !middle) || SpellTextBlock.SelectionStart != SpellTextBlock.SelectionEnd)
            return;
        var spell = LinkAt(e.GetPosition(SpellTextBlock));
        if (spell == 0 || viewModel == null)
            return;
        if (middle || (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0)
            viewModel.OpenSpellInNewTabCommand.Execute(spell);
        else
            viewModel.OpenSpellCommand.Execute(spell);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // an empty tab is for searching
        if (viewModel?.SpellId == null)
            Dispatcher.UIThread.Post(() => SearchBox.Focus(), DispatcherPriority.Loaded);
    }

    private static bool NewTabModifier(KeyModifiers modifiers) => (modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (viewModel == null)
            return;
        switch (e.Key)
        {
            case Key.Down:
                viewModel.MoveSelection(1);
                break;
            case Key.Up:
                viewModel.MoveSelection(-1);
                break;
            case Key.PageDown:
                viewModel.MoveSelection(10);
                break;
            case Key.PageUp:
                viewModel.MoveSelection(-10);
                break;
            case Key.Enter:
                viewModel.OpenResult(null, NewTabModifier(e.KeyModifiers));
                break;
            case Key.Escape:
                viewModel.IsSearchOpen = false;
                break;
            default:
                return;
        }
        if (viewModel.SelectedResult != null)
            ResultsList.ScrollIntoView(viewModel.SelectedResult);
        e.Handled = true;
    }

    private void OnResultReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (viewModel == null || e.InitialPressMouseButton is not (MouseButton.Left or MouseButton.Middle))
            return;
        // the item under the pointer (selection follows the press, released after it)
        if ((e.Source as Control)?.FindAncestorOfType<ListBoxItem>(true)?.DataContext is not SpellSearchResult result)
            return;
        viewModel.OpenResult(result, e.InitialPressMouseButton == MouseButton.Middle || NewTabModifier(e.KeyModifiers));
        e.Handled = true;
    }

    private void OnTextKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.A && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0)
        {
            SpellTextBlock.SelectAll();
            e.Handled = true;
        }
    }
}
