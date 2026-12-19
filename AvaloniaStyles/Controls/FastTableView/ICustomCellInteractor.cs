using Avalonia;

namespace AvaloniaStyles.Controls.FastTableView;

public interface ICustomCellInteractor
{
    bool PointerDown(ITableRow row, ITableCell cell, Rect cellRect, Point mouse, bool leftButton, bool rightButton, int clickCount);
    bool PointerUp(ITableRow row, ITableCell cell, Rect cellRect, Point mouse, bool leftButton, bool rightButton);
    bool SpawnEditorFor(ITableRow row, string? initialText, Visual parent, Rect rect, ITableCell cell) => false;
    /// <summary>Ctrl / Cmd + click on a cell: true when the interactor acted on it (e.g. opened the value's spell
    /// info) - the click then selects just that cell instead of toggling the row's multi-selection.</summary>
    bool ControlClick(ITableRow row, ITableCell cell) => false;
}