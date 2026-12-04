using System;
using System.Reactive;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Utils;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using WDE.MVVM.Observable;
using WoWDatabaseEditorCore.Services.QuickAccess;

namespace WoWDatabaseEditorCore.Avalonia.Services.QuickAccess;

public partial class QuickAccessView : UserControl
{
    private TextBox searchBox = null!;
    private ListBox resultsList = null!;
    private SelectingItemsControlSelectionAdapter adapter = null!;
    private bool searchBoxMoveToEnd = false;
    
    public QuickAccessView()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
        searchBox = this.GetControl<TextBox>("SearchBox");
        resultsList = this.GetControl<ListBox>("ResultsList");
        adapter = new SelectingItemsControlSelectionAdapter(resultsList);
        adapter.Commit += ResultCommit;
        searchBox.GotFocus += (_, _) =>
        {
            if (searchBoxMoveToEnd)
                searchBox.SelectionEnd = searchBox.SelectionStart = searchBox.Text?.Length ?? 0;
            else
               searchBox.SelectAll();
        };
        searchBox.KeyDown += SearchBox_KeyDown;
        // prefilled text (quick commands open with "/") can arrive after the focus timers below on the first open:
        // the caret stayed in front of it and typing "flag" gave "flag/". Typing a first character leaves the caret at
        // 1, so empty -> text with the caret at 0 is always a programmatic fill
        searchBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty &&
                string.IsNullOrEmpty(e.OldValue as string) &&
                e.NewValue is string { Length: > 0 } text &&
                searchBox.CaretIndex == 0)
                searchBox.SelectionEnd = searchBox.SelectionStart = searchBox.CaretIndex = text.Length;
        };

        this.GetObservable(IsVisibleProperty).SubscribeAction(@is =>
        {
            if (@is)
            {
                DispatcherTimer.RunOnce(() =>
                {
                    searchBox?.Focus();
                }, TimeSpan.FromMilliseconds(1));
                DispatcherTimer.RunOnce(() =>
                {
                    if (searchBox != null && searchBox.Text != null)
                        searchBox.SelectionEnd = searchBox.SelectionStart = searchBox.Text.Length;
                }, TimeSpan.FromMilliseconds(2));
            }
        });
    }

    private void ResultCommit(object? sender, RoutedEventArgs e)
    {
        if (DataContext is QuickAccessViewModel vm)
        {
            var item = adapter.SelectedItem as QuickAccessItemViewModel;
            if (item == null)
            {
                if (vm.Items.Count == 1)
                    item = vm.Items[0];
            }

            if (item != null)
            {
                vm.Commit(item);
                searchBoxMoveToEnd = true;
                searchBox.Focus();
                searchBox.SelectionEnd = searchBox.SelectionStart = searchBox.Text?.Length ?? 0;
                searchBoxMoveToEnd = false;   
            }
        }
    }

    private void SearchBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down || e.Key == Key.Up)
        {
            ArrowDown(e);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            AcceptSelection();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (DataContext is QuickAccessViewModel vm)
                vm.CloseSearch();
            e.Handled = true;
        }
    }

    private int pendingArrowDown;
    private bool pendingEnter;
    private bool timerRunning;
    
    private void AcceptSelection()
    {
        if (DataContext is not QuickAccessViewModel vm)
            return;

        if (vm.IsSearching)
        {
            pendingEnter = true;
            StartTimer();
        }
        else
            ResultCommit(null, null!);
    }

    private void StartTimer()
    {
        if (timerRunning)
            return;

        DispatcherTimer.Run(() =>
        {
            if (DataContext is not QuickAccessViewModel vm)
            {
                timerRunning = false;
                return false;
            }

            if (vm.IsSearching)
                return true;
            
            for (int i = 0; i < pendingArrowDown; ++i)
                adapter.HandleKeyDown(new KeyEventArgs(){Key = Key.Down});
            pendingArrowDown = 0;
            
            if (pendingEnter)
                ResultCommit(null, null!);
            pendingEnter = false;

            timerRunning = false;
            return false;
        }, TimeSpan.FromMilliseconds(1));
    }

    private void ArrowDown(KeyEventArgs e)
    {
        if (DataContext is not QuickAccessViewModel vm)
            return;

        if (vm.IsSearching)
        {
            pendingArrowDown++;
            StartTimer();
        }
        else
            adapter.HandleKeyDown(e);
    }
}