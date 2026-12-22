using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Animations;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace WoWDatabaseEditorCore.Avalonia.Views
{
    public partial class QuickStartView : UserControl
    {
        private ImplicitAnimationCollection? _implicitAnimations;

        // below this width the recent list no longer fits next to the tiles and goes under them
        private const double TwoColumnsMinWidth = 820;
        private bool? narrowLayout;

        public QuickStartView()
        {
            InitializeComponent();
        }

        protected override void OnSizeChanged(SizeChangedEventArgs e)
        {
            base.OnSizeChanged(e);
            var narrow = e.NewSize.Width < TwoColumnsMinWidth;
            if (narrow == narrowLayout)
                return;
            narrowLayout = narrow;
            Body.ColumnDefinitions = new ColumnDefinitions(narrow ? "*" : "*,340");
            Grid.SetColumn(SideColumn, narrow ? 0 : 1);
            Grid.SetRow(SideColumn, narrow ? 1 : 0);
            SideColumn.Margin = narrow ? new Thickness(0, 24, 0, 0) : new Thickness(24, 0, 0, 0);
        }

        private void EnsureImplicitAnimations()
        {
            if (_implicitAnimations == null)
            {
                var compositor = ElementComposition.GetElementVisual(this)!.Compositor;

                // tiles glide to their new place when the page is resized or filtered
                var offsetAnimation = compositor.CreateVector3KeyFrameAnimation();
                offsetAnimation.Target = "Offset";
                offsetAnimation.InsertExpressionKeyFrame(1.0f, "this.FinalValue");
                offsetAnimation.Duration = TimeSpan.FromMilliseconds(220);

                var animationGroup = compositor.CreateAnimationGroup();
                animationGroup.Add(offsetAnimation);

                _implicitAnimations = compositor.CreateImplicitAnimationCollection();
                _implicitAnimations["Offset"] = animationGroup;
            }
        }

        private void Tile_OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
        {
            // the container is what the panel moves around, so it is the one to animate
            if (sender is Visual tile && tile.GetVisualParent() is { } container &&
                ElementComposition.GetElementVisual(container) is { } compositionVisual)
            {
                EnsureImplicitAnimations();
                compositionVisual.ImplicitAnimations = _implicitAnimations;
            }
        }
    }
}
