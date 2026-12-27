using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace AvaloniaStyles.Utils;

/// <summary>
/// A tooltip which doesn't fit below the pointer is flipped above it, but its vertical offset is not flipped: it ends
/// up under the pointer and takes the click which was meant for the button. Such tooltips are put above their control.
/// </summary>
public static class ToolTipAtScreenBottom
{
    // the height of a tooltip isn't known before it is open
    private const double SpaceForToolTip = 120;
    // above a high control the tooltip would be far away from the pointer
    private const double HighestControl = 100;

    private static readonly AttachedProperty<bool> IsMovedProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsMoved", typeof(ToolTipAtScreenBottom));

    private static bool registered;

    public static void Register()
    {
        if (registered)
            return;
        registered = true;
        ToolTip.ToolTipOpeningEvent.AddClassHandler<Control>(OnOpening);
    }

    private static void OnOpening(Control control, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, control))
            return;

        bool isMoved = control.GetValue(IsMovedProperty);
        // a placement chosen by the view stays
        if (!isMoved && (control.IsSet(ToolTip.PlacementProperty) || control.IsSet(ToolTip.VerticalOffsetProperty)))
            return;

        bool move = !FitsBelow(control);
        if (move == isMoved)
            return;

        control.SetValue(IsMovedProperty, move);
        if (move)
        {
            ToolTip.SetPlacement(control, PlacementMode.Top);
            ToolTip.SetVerticalOffset(control, 0);
        }
        else
        {
            control.ClearValue(ToolTip.PlacementProperty);
            control.ClearValue(ToolTip.VerticalOffsetProperty);
        }
    }

    private static bool FitsBelow(Control control)
    {
        if (control.Bounds.Height > HighestControl || TopLevel.GetTopLevel(control) is not WindowBase window)
            return true;
        var bottom = control.PointToScreen(new Point(0, control.Bounds.Height));
        if (window.Screens.ScreenFromPoint(bottom) is not { } screen)
            return true;
        return bottom.Y + SpaceForToolTip * window.DesktopScaling <= screen.WorkingArea.Bottom;
    }
}
