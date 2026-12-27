using System;
using Avalonia;
using Avalonia.Controls;

namespace AvaloniaStyles.Controls;

public class ThreeSidesPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        double totalWidth = 0;
        double maxHeight = 0;
        foreach (var child in Children)
        {
            child.Measure(availableSize);
            maxHeight = Math.Max(maxHeight, child.DesiredSize.Height);
            totalWidth += child.DesiredSize.Width;
        }
        return new Size(totalWidth, maxHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double leftDesiredWidth = 0;
        double rightDesiredWidth = 0;
        double centerDesiredWidth = 0;
        Control? leftChild = null, centerChild = null, rightChild = null;
        for (var index = 0; index < Children.Count; index++)
        {
            var child = Children[index];
            var desiredWidth = child.DesiredSize.Width;
            if (index == 0)
            {
                leftDesiredWidth = desiredWidth;
                leftChild = child;
            }
            else if (index == 1)
            {
                rightDesiredWidth = desiredWidth;
                rightChild = child;
            }
            else if (index == 2)
            {
                centerDesiredWidth = 400;//desiredWidth;
                centerChild = child;
            }
        }

        var totalWidth = finalSize.Width;

        leftDesiredWidth = Math.Max(0, Math.Min(totalWidth - rightDesiredWidth, leftDesiredWidth));
        centerDesiredWidth = Math.Min(Math.Max(0, totalWidth - leftDesiredWidth - rightDesiredWidth), centerDesiredWidth);

        leftChild?.Arrange(new Rect(0, 0, leftDesiredWidth, finalSize.Height));
        var rightRect = new Rect(totalWidth - rightDesiredWidth, 0, rightDesiredWidth, finalSize.Height);
        // in the middle of the window, unless a side needs the place
        var centerX = Math.Max(leftDesiredWidth, Math.Min(rightRect.Left - centerDesiredWidth, totalWidth / 2 - centerDesiredWidth / 2));
        var centerRect = new Rect(centerX, 0, centerDesiredWidth, finalSize.Height);
        centerChild?.Arrange(centerRect);
        rightChild?.Arrange(rightRect);

        return finalSize;
    }
}