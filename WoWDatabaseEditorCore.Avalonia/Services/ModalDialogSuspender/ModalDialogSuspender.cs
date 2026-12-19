using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WoWDatabaseEditorCore.Avalonia.Views;

namespace WoWDatabaseEditorCore.Avalonia.Services.ModalDialogSuspender;

[AutoRegister]
[SingleInstance]
public class ModalDialogSuspender : IModalDialogSuspender
{
    public IDisposable SuspendOpenDialogs()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime lifetime)
            return new Resumer(new List<DialogWindow>(), null);

        Window? owner = null;
        var suspended = new List<DialogWindow>();
        foreach (var dialog in lifetime.Windows.OfType<DialogWindow>().ToList())
        {
            var dialogOwner = dialog.Owner as Window;
            if (dialog.SuspendModal())
            {
                suspended.Add(dialog);
                // the outermost owner (the main window) is the one to activate
                if (dialogOwner is not DialogWindow)
                    owner = dialogOwner;
            }
        }
        owner?.Activate();
        return new Resumer(suspended, owner);
    }

    private sealed class Resumer : IDisposable
    {
        private List<DialogWindow>? dialogs;

        public Resumer(List<DialogWindow> dialogs, Window? owner)
        {
            this.dialogs = dialogs;
        }

        public void Dispose()
        {
            if (dialogs == null)
                return;
            // parents before children: a nested dialog re-attaches to an already restored owner
            foreach (var dialog in dialogs)
                dialog.ResumeModal();
            dialogs = null;
        }
    }
}
