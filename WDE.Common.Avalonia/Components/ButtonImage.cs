using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Classic.CommonControls;
using WDE.Common.Types;
using WDE.Common.Utils;

namespace WDE.Common.Avalonia.Components
{
    public class ButtonImage : ToolBarButton
    {
        private object? image;
        public static readonly DirectProperty<ButtonImage, object?> ImageProperty = AvaloniaProperty.RegisterDirect<ButtonImage, object?>("Image", o => o.Image, (o, v) => o.Image = v);

        protected override Type StyleKeyOverride => typeof(ToolBarButton);

        /// <summary>An ImageUri, or its path.</summary>
        public object? Image
        {
            get => image;
            set => SetAndRaise(ImageProperty, ref image, value);
        }

        static ButtonImage()
        {
            ImageProperty.Changed.AddClassHandler<ButtonImage>(static (button, _) => button.LoadIcons().ListenErrors());
        }

        private async Task LoadIcons()
        {
            var requested = Image;
            ImageUri? uri = requested switch
            {
                ImageUri imageUri => imageUri,
                string path => new ImageUri(path),
                _ => null
            };
            var small = uri is { } usual ? await WdeImage.LoadBitmapAsync(usual) as Bitmap : null;
            // the buttons are bigger than most of the icons
            var large = small != null ? await WdeImage.LoadBigBitmapAsync(uri!.Value) : null;
            if (!Equals(requested, Image))
                return;
            SetOrClear(SmallIconProperty, small);
            SetOrClear(LargeIconProperty, large);
        }

        private void SetOrClear(StyledProperty<Bitmap?> property, Bitmap? bitmap)
        {
            if (bitmap != null)
                SetCurrentValue(property, bitmap);
            else
                ClearValue(property);
        }
    }
}
