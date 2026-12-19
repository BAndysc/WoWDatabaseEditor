using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace WDE.Common.Avalonia.Controls;

public enum EventBadgeKind
{
    Flag,
    Phase
}

/// <summary>Monochrome vector icons drawn inside a badge instead of text.</summary>
public enum EventBadgeIcon
{
    None,
    Repeat,
    Once,
    Bug,
    Heart,
    Lock,
    Template,
    Clock,
    Link,
    Alert,
    Hourglass,
    Swords,
    Dice,
    Sword,
    Arrow
}

/// <summary>
/// Small rounded "pills" shown next to a script event (flags, phases). Badges wrap into rows,
/// right-aligned, at most MaxRowWidth wide. Text layouts are built only when the badges change.
/// </summary>
public class EventBadges : Control
{
    public const double BadgeHeight = 14;
    private const double BadgeFontSize = 10;
    private const double HorizontalPadding = 4;
    private const double Spacing = 2;

    public static readonly StyledProperty<IBrush?> FlagBackgroundProperty =
        AvaloniaProperty.Register<EventBadges, IBrush?>(nameof(FlagBackground), Brushes.SteelBlue);

    public static readonly StyledProperty<IBrush?> PhaseBackgroundProperty =
        AvaloniaProperty.Register<EventBadges, IBrush?>(nameof(PhaseBackground), Brushes.Teal);

    public static readonly StyledProperty<IBrush?> BadgeForegroundProperty =
        AvaloniaProperty.Register<EventBadges, IBrush?>(nameof(BadgeForeground), Brushes.White);

    public static readonly StyledProperty<double> MaxRowWidthProperty =
        AvaloniaProperty.Register<EventBadges, double>(nameof(MaxRowWidth), 110);

    public IBrush? FlagBackground
    {
        get => GetValue(FlagBackgroundProperty);
        set => SetValue(FlagBackgroundProperty, value);
    }

    public IBrush? PhaseBackground
    {
        get => GetValue(PhaseBackgroundProperty);
        set => SetValue(PhaseBackgroundProperty, value);
    }

    public IBrush? BadgeForeground
    {
        get => GetValue(BadgeForegroundProperty);
        set => SetValue(BadgeForegroundProperty, value);
    }

    public double MaxRowWidth
    {
        get => GetValue(MaxRowWidthProperty);
        set => SetValue(MaxRowWidthProperty, value);
    }

    static EventBadges()
    {
        AffectsRender<EventBadges>(FlagBackgroundProperty, PhaseBackgroundProperty);
        AffectsMeasure<EventBadges>(MaxRowWidthProperty);
        BadgeForegroundProperty.Changed.AddClassHandler<EventBadges>((b, _) => b.RebuildLayouts());
    }

    private struct Badge
    {
        public string Text;
        public EventBadgeKind Kind;
        public EventBadgeIcon Icon;
        public TextLayout? Layout;
        public double Width;
        public Point Position;
    }

    private readonly struct IconShape
    {
        public readonly Geometry? Stroke;
        public readonly Geometry? Fill;

        public IconShape(string? stroke, string? fill)
        {
            Stroke = stroke == null ? null : Geometry.Parse(stroke);
            Fill = fill == null ? null : Geometry.Parse(fill);
        }
    }

    // all icons are designed in a 14x14 box (the badge is a 14x14 circle for icon badges)
    private static readonly IconShape[] Icons =
    {
        default, // None
        // Repeat: 3/4 circle with an arrow head
        new("M 7,3.5 A 3.5,3.5 0 1 1 3.5,7", "M 3.5,5 L 5.6,8.2 L 1.4,8.2 Z"),
        // Once: arrow into a stop bar
        new("M 3,7 L 9.5,7 M 7.3,4.8 L 9.5,7 L 7.3,9.2 M 11,4 L 11,10", null),
        // Bug: legs + filled body and head
        new("M 4.8,6.6 L 3,5.6 M 4.6,8.4 L 2.8,8.4 M 4.8,10.2 L 3.2,11.2 M 9.2,6.6 L 11,5.6 M 9.4,8.4 L 11.2,8.4 M 9.2,10.2 L 10.8,11.2",
            "M 7,5.4 C 8.6,5.4 9.3,7 9.3,8.4 C 9.3,10 8.3,11.3 7,11.3 C 5.7,11.3 4.7,10 4.7,8.4 C 4.7,7 5.4,5.4 7,5.4 Z M 7,2.6 A 1.4,1.4 0 1 1 6.99,2.6 Z"),
        // Heart
        new(null, "M 7,11.2 C 2.2,7.8 2.4,3.4 5,3.4 C 6,3.4 6.6,4 7,4.8 C 7.4,4 8,3.4 9,3.4 C 11.6,3.4 11.8,7.8 7,11.2 Z"),
        // Lock: shackle + body
        new("M 5.2,6.6 L 5.2,5.2 A 1.8,1.8 0 0 1 8.8,5.2 L 8.8,6.6", "M 3.8,6.6 L 10.2,6.6 L 10.2,11 L 3.8,11 Z"),
        // Template: a sheet with lines
        new("M 4.4,2.9 L 8.4,2.9 L 9.9,4.4 L 9.9,11.1 L 4.4,11.1 Z M 5.9,6.6 L 8.4,6.6 M 5.9,8.6 L 8.4,8.6", null),
        // Clock
        new("M 7,3.4 A 3.7,3.7 0 1 1 6.99,3.4 Z M 7,5.1 L 7,7.1 L 8.5,8.1", null),
        // Link: two chain links
        new("M 6.2,7.8 L 7.8,6.2 M 7.4,4.7 L 8.4,3.7 A 1.9,1.9 0 0 1 11.1,6.4 L 9.6,7.9 A 1.9,1.9 0 0 1 7.2,8.1 M 6.6,9.3 L 5.6,10.3 A 1.9,1.9 0 0 1 2.9,7.6 L 4.4,6.1 A 1.9,1.9 0 0 1 6.8,5.9", null),
        // Alert: exclamation mark
        new("M 7,3.2 L 7,8.2", "M 7,9.6 A 0.9,0.9 0 1 1 6.99,9.6 Z"),
        // Hourglass
        new("M 4.4,3.2 L 9.6,3.2 M 4.4,10.8 L 9.6,10.8 M 5,3.2 L 5,4.6 L 9,9.4 L 9,10.8 M 9,3.2 L 9,4.6 L 5,9.4 L 5,10.8", null),
        // Swords: two crossed blades with guards
        new("M 3.4,3.4 L 9.6,9.6 M 10.6,3.4 L 4.4,9.6 M 8.2,10.9 L 10.9,8.2 M 3.1,8.2 L 5.8,10.9", null),
        // Dice: rounded square + pips
        new("M 4.6,3.6 L 9.4,3.6 A 1,1 0 0 1 10.4,4.6 L 10.4,9.4 A 1,1 0 0 1 9.4,10.4 L 4.6,10.4 A 1,1 0 0 1 3.6,9.4 L 3.6,4.6 A 1,1 0 0 1 4.6,3.6 Z",
            "M 5.6,5 A 0.75,0.75 0 1 1 5.59,5 Z M 7,6.4 A 0.75,0.75 0 1 1 6.99,6.4 Z M 8.4,7.8 A 0.75,0.75 0 1 1 8.39,7.8 Z"),
        // Sword: blade + guard + pommel
        new("M 10.6,3.4 L 5.2,8.8 M 3.6,7.4 L 6.6,10.4 M 5,9 L 3.4,10.6", null),
        // Arrow: shaft + head + fletching
        new("M 3.6,10.4 L 10.4,3.6 M 7.2,3.6 L 10.4,3.6 L 10.4,6.8 M 3.4,8.2 L 4.8,9.2 L 5.8,10.6", null),
    };

    private readonly List<Badge> badges = new();
    private Pen? iconPen;

    public int Count => badges.Count;

    public void Clear()
    {
        foreach (var b in badges)
            b.Layout?.Dispose();
        badges.Clear();
        InvalidateMeasure();
        InvalidateVisual();
    }

    public void Add(string text, EventBadgeKind kind, EventBadgeIcon icon = EventBadgeIcon.None)
    {
        var badge = new Badge { Text = text, Kind = kind, Icon = icon };
        BuildLayout(ref badge);
        badges.Add(badge);
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void BuildLayout(ref Badge badge)
    {
        badge.Layout?.Dispose();
        if (badge.Icon != EventBadgeIcon.None)
        {
            badge.Layout = null;
            badge.Width = BadgeHeight;
            return;
        }
        badge.Layout = new TextLayout(badge.Text, new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold),
            BadgeFontSize, BadgeForeground, TextAlignment.Left);
        badge.Width = Math.Max(BadgeHeight, Math.Ceiling(badge.Layout.WidthIncludingTrailingWhitespace) + HorizontalPadding * 2);
    }

    private void RebuildLayouts()
    {
        iconPen = null;
        var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(badges);
        for (int i = 0; i < span.Length; ++i)
            BuildLayout(ref span[i]);
        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (badges.Count == 0)
            return default;

        double maxRow = MaxRowWidth;
        var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(badges);

        // first pass: assign rows, widest row decides the control width
        double rowWidth = 0, width = 0;
        int rows = 1;
        for (int i = 0; i < span.Length; ++i)
        {
            double w = span[i].Width;
            if (rowWidth > 0 && rowWidth + Spacing + w > maxRow)
            {
                width = Math.Max(width, rowWidth);
                rowWidth = 0;
                rows++;
            }
            rowWidth += (rowWidth > 0 ? Spacing : 0) + w;
        }
        width = Math.Max(width, rowWidth);

        // second pass: right-align every row
        int rowStart = 0;
        double y = 0;
        rowWidth = 0;
        for (int i = 0; i <= span.Length; ++i)
        {
            bool newRow = i == span.Length || (rowWidth > 0 && rowWidth + Spacing + span[i].Width > maxRow);
            if (newRow)
            {
                double x = width - rowWidth;
                for (int j = rowStart; j < i; ++j)
                {
                    span[j].Position = new Point(x, y);
                    x += span[j].Width + Spacing;
                }
                if (i == span.Length)
                    break;
                rowStart = i;
                rowWidth = 0;
                y += BadgeHeight + Spacing;
            }
            rowWidth += (rowWidth > 0 ? Spacing : 0) + span[i].Width;
        }

        return new Size(width, rows * BadgeHeight + (rows - 1) * Spacing);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(badges);
        for (int i = 0; i < span.Length; ++i)
        {
            ref var b = ref span[i];
            var rect = new Rect(b.Position.X, b.Position.Y, b.Width, BadgeHeight);
            var background = b.Kind == EventBadgeKind.Phase ? PhaseBackground : FlagBackground;
            context.DrawRectangle(background, null, rect, BadgeHeight / 2, BadgeHeight / 2);

            if (b.Icon != EventBadgeIcon.None)
            {
                ref readonly var shape = ref Icons[(int)b.Icon];
                iconPen ??= new Pen(BadgeForeground, 1.3, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
                using (context.PushTransform(Matrix.CreateTranslation(b.Position.X, b.Position.Y)))
                {
                    if (shape.Stroke != null)
                        context.DrawGeometry(null, iconPen, shape.Stroke);
                    if (shape.Fill != null)
                        context.DrawGeometry(BadgeForeground, null, shape.Fill);
                }
            }
            else if (b.Layout != null)
            {
                b.Layout.Draw(context, new Point(b.Position.X + (b.Width - b.Layout.WidthIncludingTrailingWhitespace) / 2,
                    b.Position.Y + (BadgeHeight - b.Layout.Height) / 2));
            }
        }
    }
}
