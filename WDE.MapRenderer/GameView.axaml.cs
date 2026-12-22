using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using TheEngine;
using WDE.WorldMap.Extensions;

namespace WDE.MapRenderer
{
    public partial class GameView : UserControl
    {
        private Control? enginePanel;

        public GameView()
        {
            InitializeComponent();
            DataContextChanged += (_, _) => EnsureEnginePanel();
        }


        private void InitializeComponent()
        {
            AvaloniaXamlLoader.Load(this);
        }

        // The engine host control is built in code: the "3D view" settings page picks between the
        // native child window panel and the composition-surface panel. Both expose the same
        // Game property and input surface.
        private static bool SupportsNativeChildWindows()
        {
            // Avalonia's Wayland backend can't embed native child windows (and exposes no window handle)
            return !OperatingSystem.IsLinux() ||
                   Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } window } ||
                   window.TryGetPlatformHandle() != null;
        }

        private void EnsureEnginePanel()
        {
            if (enginePanel != null || DataContext is not GameViewModel vm)
                return;

            if (vm.UseCompositionEnginePanel || !SupportsNativeChildWindows())
            {
                var proper = new ProperTheEnginePanel();
                var gameBinding = proper.Bind(ProperTheEnginePanel.GameProperty, new Binding(nameof(GameViewModel.CurrentGame)));
                proper.InitializationFailed += reason => OnCompositionPanelFailed(vm, proper, gameBinding, reason);
                AddEnginePanel(proper);
            }
            else
                AddEnginePanel(CreateNativePanel());
        }

        private static NativeTheEnginePanel CreateNativePanel()
        {
            var native = new NativeTheEnginePanel();
            native.Bind(NativeTheEnginePanel.GameProperty, new Binding(nameof(GameViewModel.CurrentGame)));
            return native;
        }

        private void OnCompositionPanelFailed(GameViewModel vm, ProperTheEnginePanel failed, IDisposable gameBinding, string reason)
        {
            if (enginePanel != failed)
                return;

            var canSwitch = SupportsNativeChildWindows();
            if (canSwitch)
            {
                // the failed panel must let go of the game, otherwise both panels would dispose it
                gameBinding.Dispose();
                failed.Game = null;
                failed.ContextMenu = null;
                this.GetControl<Panel>("EnginePanelHost").Children.Remove(failed);
                enginePanel = null;

                var native = CreateNativePanel();
                AddEnginePanel(native);
                native.ContextMenu = new ContextMenu();
                native.Focus();
            }
            vm.OnCompositionPanelFailed(reason, canSwitch);
        }

        private void AddEnginePanel(Control panel)
        {
            panel.Name = "TheEnginePanel";
            panel.Focusable = true;
            panel.PointerPressed += TheEnginePanel_OnPointerPressed;
            panel.PointerReleased += TheEnginePanel_OnPointerReleased;
            panel.PointerMoved += TheEnginePanel_OnPointerMoved;
            panel.ContextRequested += TheEnginePanel_OnContextRequested;
            // F1 (shortcuts) and F3 (command palette) are the 3d view's own while it has the focus, the editor's
            // "generate query for all opened" (F3) must not run as well
            WDE.Common.Avalonia.Utils.MenuBind.SetOwnsPlainKeys(panel, true);
            enginePanel = panel;
            this.GetControl<Panel>("EnginePanelHost").Children.Add(panel);
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            EnsureEnginePanel();
            DispatcherTimer.RunOnce(() =>
            {
                enginePanel?.Focus();
            }, TimeSpan.FromMilliseconds(1));
            if (enginePanel != null)
                enginePanel.ContextMenu = new ContextMenu();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            // workaround for https://github.com/AvaloniaUI/Avalonia/issues/8214 (confirmed)
            if (enginePanel != null)
                enginePanel.ContextMenu = null;
        }

        private bool canShowContextMenu = true;
        private Point initialTouch;

        private void TheEnginePanel_OnContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            e.Handled = !canShowContextMenu;
            if (canShowContextMenu)
            {
                var items = ((GameViewModel)DataContext!).CurrentGame!.GenerateContextMenu();
                if (items == null)
                    e.Handled = true;
                else if (enginePanel?.ContextMenu != null)
                {
                    // anchor the menu at the click: with the native (embedded window) panel Avalonia never
                    // sees the pointer, so its default pointer placement would use a stale position
                    if (e.TryGetPosition(enginePanel, out var clickPosition))
                    {
                        enginePanel.ContextMenu.Placement = PlacementMode.BottomEdgeAlignedLeft;
                        enginePanel.ContextMenu.PlacementRect = new Rect(clickPosition, new Size(1, 1));
                    }
                    else
                    {
                        enginePanel.ContextMenu.Placement = PlacementMode.Pointer;
                        enginePanel.ContextMenu.PlacementRect = null;
                    }
                    enginePanel.ContextMenu.ItemsSource = items.Select(i =>
                    {
                        if (i.Item1 == "-")
                            return (object)new Separator();

                        return new MenuItem()
                        {
                            Header = i.Item1,
                            Command = i.Item2,
                            CommandParameter = i.Item3!
                        };
                    }).ToList();
                }
            }
        }

        private void TheEnginePanel_OnPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            // a click in the native (child window) panel never reaches Avalonia's top level input,
            // so on Windows the menu's light dismiss doesn't see it and the menu would stay open
            if (enginePanel?.ContextMenu is { IsOpen: true } menu)
                menu.Close();

            canShowContextMenu = true;
            initialTouch = e.GetPosition(this);
        }

        private void TheEnginePanel_OnPointerReleased(object? sender, PointerReleasedEventArgs e)
        {
        }

        private void TheEnginePanel_OnPointerMoved(object? sender, PointerEventArgs e)
        {
            if (canShowContextMenu)
            {
                var nowTouch = e.GetPosition(this);
                if (nowTouch.Distance(initialTouch) > 2)
                    canShowContextMenu = false;
            }
        }
    }
}
