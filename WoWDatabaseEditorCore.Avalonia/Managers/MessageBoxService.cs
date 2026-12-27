using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Prism.Events;
using WDE.Common;
using WDE.Common.Events;
using WDE.Common.Services.MessageBox;
using WDE.Common.Tasks;
using WDE.Common.Utils;
using WDE.Module.Attributes;
using WDE.MVVM.Observable;
using WoWDatabaseEditorCore.Avalonia.Controls;
using WoWDatabaseEditorCore.Avalonia.Services.MessageBoxService;
using WoWDatabaseEditorCore.Avalonia.Views;

namespace WoWDatabaseEditorCore.Avalonia.Managers
{
    [SingleInstance]
    [AutoRegister]
    public class MessageBoxService : IMessageBoxService, IOpenMessageBoxService
    {
        private readonly IMainWindowHolder mainWindowHolder;
        private volatile OpenMessageBox? openMessageBox;
        private bool loaded;
        private bool started; // the delayed start after the first activation ran

        private void StartNextIfIdle()
        {
            if (pending.Count > 0 && dialogOpened.Count == 0)
            {
                var first = pending[0];
                pending.RemoveAt(0);
                first.Item1().ListenErrors();
            }
        }
        private HashSet<Window> dialogOpened = new();
        private List<(Func<Task>, Window?)> pending = new();

        // Completed whenever no message box is open or waiting. Other dialogs wait for it before they open
        // (WindowManager.ShowDialog): a dialog opened over a message box hid the box behind it - on the first run
        // the consent question sat invisible under the first time wizard.
        private static TaskCompletionSource? idle;

        public static Task WhenIdle() => idle?.Task ?? Task.CompletedTask;

        private void MarkBusy() => idle ??= new TaskCompletionSource();

        private void MarkIdleIfNothingLeft()
        {
            if (dialogOpened.Count == 0 && pending.Count == 0 && idle is { } tcs)
            {
                idle = null;
                tcs.TrySetResult();
            }
        }

        public OpenMessageBox? OpenMessageBox => openMessageBox;

        private volatile int requestedCount;
        public int RequestedCount => requestedCount;

        public MessageBoxService(IMainWindowHolder mainWindowHolder,
            IEventAggregator eventAggregator)
        {
            this.mainWindowHolder = mainWindowHolder;
            eventAggregator.GetEvent<AllModulesLoaded>()
                .Subscribe(OnLoaded, true);
        }

        private void OnLoaded()
        {
            try
            {
                if (mainWindowHolder.RootWindow != null)
                    mainWindowHolder.RootWindow.Activated += WindowOnActivated;
            }
            catch (Exception e)
            {
                LOG.LogError(e);
                throw;
            }
        }

        private void WindowOnActivated(object? sender, EventArgs e)
        {
            if (loaded)
                return;
            loaded = true;
            // one message box at a time (see ShowDialog): start the first, each one starts the next when it closes.
            // Not right inside the first activation: on macOS the main window's menu (File, Edit, View...) is exported
            // by a background dispatcher job after it - a box opened before that left the menu bar with only the
            // application menu for the whole run
            DispatcherTimer.RunOnce(() =>
            {
                started = true;
                StartNextIfIdle();
            }, TimeSpan.FromMilliseconds(300));
        }

        private async Task<T?> ShowNow<T>(IMessageBox<T> messageBox, Window owner)
        {
            Debug.Assert(!dialogOpened.Contains(owner));
            dialogOpened.Add(owner);
            MarkBusy();
            var viewModel = new MessageBoxViewModel<T>(messageBox);
            openMessageBox = new OpenMessageBox(messageBox.Title, messageBox.MainInstruction, messageBox.Content, messageBox.Buttons.Select(b => b.Name).ToList());
            try
            {
                if (GlobalApplication.SingleView)
                {
                    var view = new MessageBoxControlView() { DataContext = viewModel };
                    viewModel.Close += () =>
                    {
                    };
                    Control? visualRoot;

                    if (Application.Current!.ApplicationLifetime is ISingleViewApplicationLifetime viewApp)
                        visualRoot = viewApp.MainView;
                    else
                        visualRoot = mainWindowHolder.RootWindow.GetLogicalChildren().FirstOrDefault(x => x is MainWebView) as MainWebView;

                    var panel = visualRoot!.GetControl<PseudoWindowsPanel>("PART_WindowsContainer");

                    await panel.ShowDialog(new FakeWindow()
                    {
                        Content = view,
                        DataContext = viewModel
                    });
                }
                else
                {
                    MessageBoxView view = new MessageBoxView();
                    view.DataContext = viewModel;
                    await mainWindowHolder.ShowDialog<bool>(view);
                }
            }
            finally
            {
                // all of this must happen even when showing fails: a stuck entry would queue every later message
                // box (and every dialog waiting for WhenIdle) forever
                dialogOpened.Remove(owner);
                openMessageBox = null;
                if (pending.Count > 0 && dialogOpened.Count == 0)
                {
                    var pendingTask = pending[0];
                    pending.RemoveAt(0);
                    pendingTask.Item1().ListenErrors(); // no await! this is another dialog
                }
                MarkIdleIfNothingLeft();
            }

            return viewModel.SelectedOption;
        }
        
        public Task<T?> ShowDialog<T>(IMessageBox<T> messageBox)
        {
            var topWindow = mainWindowHolder.TopWindow;
            requestedCount++;

            // Only one message box is shown at a time, whatever window it would belong to. They used to be queued per
            // owner window, and as the "top window" changes while dialogs open, the first run showed the error
            // reporting question, the usage statistics question and the first time wizard all at once, stacked.
            // pending.Count == 0: during the delayed start after the first activation the earlier boxes still wait,
            // a new one must not jump ahead of them
            if (loaded && topWindow != null && dialogOpened.Count == 0 && pending.Count == 0)
            {
                return ShowNow(messageBox, topWindow);
            }

            TaskCompletionSource<T?> completionSource = new();
            Func<Task> f = async () =>
            {
                try
                {
                    // the owner is whatever is on top when its turn comes
                    var result = await ShowNow(messageBox, mainWindowHolder.TopWindow ?? mainWindowHolder.RootWindow);
                    completionSource.SetResult(result);
                }
                catch (Exception e)
                {
                    completionSource.SetException(e);
                }
            };
            pending.Add((f, topWindow));
            MarkBusy();
            // nothing open to start the queue when it closes (a box queued while there was no top window, or right
            // behind such a box): start the oldest waiting one now, or the queue - and every later box - stays stuck
            if (started)
                StartNextIfIdle();
            return completionSource.Task;
        }
    }
}