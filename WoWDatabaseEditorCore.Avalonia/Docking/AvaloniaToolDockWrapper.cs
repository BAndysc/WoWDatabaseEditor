using System;
using Dock.Controls.DeferredContentControl;
using Dock.Model.Core;
using Dock.Model.Mvvm.Controls;
using WDE.Common.Managers;
using WDE.Common.Windows;
using ITool = WDE.Common.Windows.ITool;

namespace WoWDatabaseEditorCore.Avalonia.Docking
{
    public class AvaloniaToolDockWrapper : Tool, IDockableFocusable, IDeferredContentPresentation
    {
        private readonly IDocumentManager documentManager;
        public ITool ViewModel { get; }
        public bool IsClosed { get; private set; }

        bool IDeferredContentPresentation.DeferContentPresentation => false;
        
        public AvaloniaToolDockWrapper(IDocumentManager documentManager, ITool tool)
        {
            this.documentManager = documentManager;
            Id = tool.UniqueId;
            Title = tool.Title;
            ViewModel = tool;
            CanFloat = true;
            CanPin = true;
            CanClose = true;
        }

        public override bool OnClose()
        {
            if (!ViewModel.CanClose())
                return false;
            
            IsClosed = true;
            ViewModel.Visibility = false;
            return true;
        }

        public override void OnSelected()
        {
            // a tool is selected also when the layout is restored: without the focus it doesn't take the place of the open document
            if (ViewModel is IFocusableTool focusable && Owner is IDock { IsActive: true })
                documentManager.ActiveTool = focusable;
            documentManager.SelectedTool = ViewModel;
        }

        public void OnFocus()
        {
            OnSelected();
        }
    }
}