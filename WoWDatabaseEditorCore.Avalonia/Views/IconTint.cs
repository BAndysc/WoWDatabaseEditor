using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using WDE.Common.Avalonia.Components;
using WDE.Common.Utils;
using WDE.Common.Types;

namespace WoWDatabaseEditorCore.Avalonia.Views
{
    /// <summary>
    /// A soft gradient in the main color of an icon, to put behind that icon (a quest tile glows
    /// orange, a spell tile blue). Draws nothing for colorless icons. Opacity sets the strength.
    /// </summary>
    public class IconTint : Control
    {
        // one color per icon, null for icons without a color of their own
        private static readonly Dictionary<ImageUri, Color?> Colors = new();

        public static readonly StyledProperty<ImageUri> ImageProperty =
            AvaloniaProperty.Register<IconTint, ImageUri>(nameof(Image));

        public static readonly StyledProperty<CornerRadius> CornerRadiusProperty =
            Border.CornerRadiusProperty.AddOwner<IconTint>();

        private IBrush? brush;

        public ImageUri Image
        {
            get => GetValue(ImageProperty);
            set => SetValue(ImageProperty, value);
        }

        public CornerRadius CornerRadius
        {
            get => GetValue(CornerRadiusProperty);
            set => SetValue(CornerRadiusProperty, value);
        }

        static IconTint()
        {
            AffectsRender<IconTint>(CornerRadiusProperty);
            ImageProperty.Changed.AddClassHandler<IconTint>((tint, _) => tint.LoadColor().ListenErrors());
        }

        private async Task LoadColor()
        {
            var image = Image;
            if (!Colors.TryGetValue(image, out var color))
            {
                var bitmap = await WdeImage.LoadBitmapAsync(image) as Bitmap;
                color = Colors[image] = bitmap == null ? null : MainColor(bitmap);
                if (image != Image)
                    return;
            }

            brush = color is { } c
                ? new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop(c, 0),
                        new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1)
                    }
                }
                : null;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            if (brush != null)
                context.DrawRectangle(brush, null, new RoundedRect(new Rect(Bounds.Size), CornerRadius));
        }

        /// <summary>the average color of the icon, where vivid pixels count more than grey ones</summary>
        private static Color? MainColor(Bitmap bitmap)
        {
            var size = bitmap.PixelSize;
            if (size.Width <= 0 || size.Height <= 0 || size.Width > 512 || size.Height > 512)
                return null;

            var stride = size.Width * 4;
            var bytes = stride * size.Height;
            var buffer = Marshal.AllocHGlobal(bytes);
            try
            {
                bitmap.CopyPixels(new PixelRect(size), buffer, bytes, stride);
                // red and blue are swapped in Rgba8888, which doesn't matter until the very end
                var swap = bitmap.Format == PixelFormat.Rgba8888;
                var pixels = new byte[bytes];
                Marshal.Copy(buffer, pixels, 0, bytes);
                double r = 0, g = 0, b = 0, weights = 0;
                int opaque = 0;
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    if (pixels[i + 3] < 128)
                        continue;
                    opaque++;
                    int max = Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2]));
                    int min = Math.Min(pixels[i], Math.Min(pixels[i + 1], pixels[i + 2]));
                    double weight = (max - min) / 255.0;
                    weight *= weight;
                    b += pixels[i] * weight;
                    g += pixels[i + 1] * weight;
                    r += pixels[i + 2] * weight;
                    weights += weight;
                }

                // (almost) no colored pixels: a black and white icon
                if (opaque == 0 || weights / opaque < 0.01)
                    return null;

                var color = swap
                    ? Color.FromRgb((byte)(b / weights), (byte)(g / weights), (byte)(r / weights))
                    : Color.FromRgb((byte)(r / weights), (byte)(g / weights), (byte)(b / weights));
                // same strength for every icon, only the hue comes from it
                var hsl = color.ToHsl();
                return new HslColor(1, hsl.H, Math.Max(hsl.S, 0.6), 0.55).ToRgb();
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    /// <summary>picks one of a few accent colors by the index of a group</summary>
    public class GroupAccentConverter : global::Avalonia.Data.Converters.IValueConverter
    {
        private static readonly IBrush[] Palette =
        {
            Brush.Parse("#4C9AFF"), Brush.Parse("#F5A524"), Brush.Parse("#3FB950"), Brush.Parse("#E5534B"),
            Brush.Parse("#A371F7"), Brush.Parse("#2CB5C9"), Brush.Parse("#E275AD"), Brush.Parse("#9E8A5C")
        };

        public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
            => Palette[(value is int i ? i : 0) % Palette.Length];

        public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
            => throw new NotSupportedException();
    }
}
