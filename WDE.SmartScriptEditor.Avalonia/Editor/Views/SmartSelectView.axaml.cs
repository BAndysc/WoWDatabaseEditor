using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaStyles.Controls;
using WDE.Common.Avalonia.Controls;
using WDE.Common.Avalonia.Utils;
using WDE.SmartScriptEditor.Editor.ViewModels;

namespace WDE.SmartScriptEditor.Avalonia.Editor.Views
{
    /// <summary>
    ///     Interaction logic for SmartSelectView.xaml
    /// </summary>
    public partial class SmartSelectView : DialogViewBase, IDialogWindowActivatedListener
    {
        public SmartSelectView()
        {
            InitializeComponent();
            SearchTextBox.AddHandler(KeyDownEvent, InputElement_OnKeyDown, RoutingStrategies.Tunnel);
        }

        // down arrow focus first element
        private void InputElement_OnKeyDown(object? sender, KeyEventArgs e)
        {
            var textBox = (TextBox)sender!;
            if (!(e.Key == Key.Down || e.Key == Key.Right && textBox.SelectionStart == textBox.Text?.Length))
                return;

            if (DataContext is SmartSelectViewModel vm)
            {
                vm.SelectFirstVisible();
                if (ListBox != null)
                {
                    var index = ListBox.SelectedIndex;
                    if (index < 0 || index >= ListBox.ItemCount)
                        index = 0;
                    ListBox.ContainerFromIndex(index)!.Focus(NavigationMethod.Tab);
                }
                e.Handled = true;
            }
        }

        private bool isActivated;
        private IDisposable? gotFocusDisposable;

        public void OnActivated()
        {
            gotFocusDisposable = GotFocusEvent.AddClassHandler<InputElement>(OnGlobalGotFocus);
            isActivated = true;
            SearchTextBox.Focus(NavigationMethod.Tab);
        }

        private void OnGlobalGotFocus(InputElement sender, FocusChangedEventArgs e)
        {
            // a class handler sees the event on every element it bubbles through, up to the TopLevelHost above the
            // window (which has no Window ancestor): only the element that got the focus tells where the focus is,
            // otherwise every focus move inside this dialog (i.e. arrows in the list) sent it back to the search box
            if (!isActivated || !ReferenceEquals(sender, e.Source))
                return;

            var focusedTopLevel = TopLevel.GetTopLevel(sender);
            var thisTopLevel = TopLevel.GetTopLevel(this);
            if (thisTopLevel != null && focusedTopLevel != thisTopLevel)
            {
                DispatcherTimer.RunOnce(() =>
                {
                    if (isActivated)
                        SearchTextBox.Focus(NavigationMethod.Tab);
                }, TimeSpan.FromMilliseconds(1));
            }
        }

        public void OnDeactivated()
        {
            gotFocusDisposable?.Dispose();
            isActivated = false;
        }
    }
}
