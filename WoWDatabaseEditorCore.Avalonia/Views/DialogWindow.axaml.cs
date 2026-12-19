using System;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using AvaloniaStyles.Controls;
using WDE.Common.Avalonia.Utils;
using WDE.Common.Managers;

namespace WoWDatabaseEditorCore.Avalonia.Views
{
    /// <summary>
    ///     Interaction logic for ModulesConfigView.xaml
    /// </summary>
    public partial class DialogWindow : ExtendedWindow
    {
        private bool reallyCloseNow = false;

        private WindowBase? suspendedOwner;
        private PixelPoint suspendedPosition;
        private bool suspendedHidden;

        private bool InvokeNative(string method, params object[] args)
        {
            try
            {
                var impl = PlatformImpl;
                var m = impl?.GetType().GetInterfaces()
                    .SelectMany(i => i.GetMethods())
                    .FirstOrDefault(x => x.Name == method && x.GetParameters().Length == args.Length);
                if (impl == null || m == null)
                    return false;
                m.Invoke(impl, args);
                return true;
            }
            catch (Exception e)
            {
                Console.WriteLine($"DialogWindow: native {method} failed: {e.Message}");
                return false;
            }
        }

        /// <summary>Moves the open modal dialog aside without closing it: detached from its owner (the owner takes
        /// input again - Avalonia re-enables it when its last modal child is gone) and out of sight. Hide() would
        /// end ShowDialog as cancelled, this keeps the dialog's task and its unsaved values.</summary>
        public bool SuspendModal()
        {
            if (!IsDialog || Owner == null || suspendedOwner != null)
                return false;
            suspendedOwner = Owner;
            suspendedPosition = Position;
            Owner = null;
            // Avalonia's Hide() would end the dialog and moving it off-screen isn't allowed everywhere (macOS keeps a
            // strip on screen): hide only the native window. Its interface is internal in Avalonia 12 - if that ever
            // changes, minimizing is the public fallback.
            suspendedHidden = InvokeNative("Hide");
            if (!suspendedHidden)
                WindowState = WindowState.Minimized;
            return true;
        }

        /// <summary>Undoes <see cref="SuspendModal"/>: back in place and modal to its owner again.</summary>
        public void ResumeModal()
        {
            if (suspendedOwner == null)
                return;
            if (suspendedHidden)
                InvokeNative("Show", true, true);
            else
                WindowState = WindowState.Normal;
            Position = suspendedPosition;
            Owner = suspendedOwner;
            suspendedOwner = null;
            Activate();
        }
        
        public DialogWindow()
        {
            InitializeComponent();
            Activated += OnActivated;
            Deactivated += OnDeactivated;
        }

        private void OnDeactivated(object? sender, EventArgs e)
        {
            foreach (var logicalChild in LogicalChildren)
            {
                if (logicalChild is IDialogWindowActivatedListener listener)
                    listener.OnDeactivated();
            }
        }

        private void OnActivated(object? sender, EventArgs e)
        {
            foreach (var logicalChild in LogicalChildren)
            {
                if (logicalChild is IDialogWindowActivatedListener listener)
                    listener.OnActivated();
            }
        }

        protected override void OnOpened(EventArgs e)
        {
            base.OnOpened(e);
            if (DataContext is IDialogWindowBase windowBase)
                windowBase.OnWindowOpened();
            //(Content as IInputElement)?.Focus();
        }

        private IDialog? boundDialog;
        private IClosableDialog? boundWindow;
        
        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            if (boundDialog != null)
            {
                boundDialog.CloseCancel -= DialogWindowOnCloseCancel;
                boundDialog.CloseOk -= DialogWindowOnCloseOk;
                boundDialog = null;
            }
            if (boundWindow != null)
            {
                boundWindow.Close -= WindowOnClose;
                boundWindow = null;
            }
            if (DataContext is IDialog dialogWindow)
            {
                dialogWindow.CloseCancel += DialogWindowOnCloseCancel;
                dialogWindow.CloseOk += DialogWindowOnCloseOk;
                boundDialog = dialogWindow;
            }
            if (DataContext is IClosableDialog closable)
            {
                closable.Close += WindowOnClose;
                boundWindow = closable;
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            if (boundDialog != null)
            {
                boundDialog.CloseCancel -= DialogWindowOnCloseCancel;
                boundDialog.CloseOk -= DialogWindowOnCloseOk;
                boundDialog = null;
            }
            if (boundWindow != null)
            {
                boundWindow.Close -= WindowOnClose;
                boundWindow = null;
            }
            base.OnClosed(e);
        }
        
        private void WindowOnClose()
        {
            reallyCloseNow = true;
            Close(true);
        }
        
        private void DialogWindowOnCloseOk()
        {
            reallyCloseNow = true;
            Close(true);
        }

        private void DialogWindowOnCloseCancel()
        {
            reallyCloseNow = true;
            Close(false);
        }

        protected override void OnClosing(WindowClosingEventArgs e)
        {
            base.OnClosing(e);
            if (reallyCloseNow)
                return;
            
            if (DataContext is IClosableDialog closable)
            {
                e.Cancel = true;
                closable.OnClose();
            }
        }

        protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
        {
            base.OnApplyTemplate(e);
            var visualLayerManager = this.FindDescendantOfType<VisualLayerManager>();

            // this ia bug in Avalonia 11
            // if you add a TextBox to adorner layer and it will be focused and no textbox has been ever focused
            // then visualLayerManager.TextSelectorLayer property will be accessed from within VisualLayerManager
            // Measure (or Arrange) causing Collection was modified; enumeration operation may not execute.
            // until this is fixed, we workaround that by fetching this property here, so that a getter invoked in
            // Measure will not create a layer
            // https://github.com/AvaloniaUI/Avalonia/issues/14483
            if (visualLayerManager != null)
            {
                // todo: Avalonia 12 not needed?
                // var layer = visualLayerManager.TextSelectorLayer;
            }
        }
    }
}