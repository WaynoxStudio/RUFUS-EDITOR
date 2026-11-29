using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using RufusMapEditor.Domain.Maps;
using RufusMapEditor.LegacyCompatibility.World;

namespace RufusMapEditor.App.Controls;

/// <summary>Editor-only guide; never modifies exports, cells or input routing.</summary>
internal static class FixedClientViewportGuide
{
    internal static void Draw(Canvas canvas, MapDocument map, Rect image, double zoom, bool playablePreview = false)
    {
        if (WorldGeometry.GetFixedClientViewport(map, image.Width, image.Height, playablePreview) is not { } crop)
            return;
        var visible = new Rect(image.X + crop.X, image.Y + crop.Y, crop.Width, crop.Height);
        var shade = new SolidColorBrush(Color.FromArgb(78, 0, 0, 0));
        AddShade(new Rect(image.Left, image.Top, image.Width, visible.Top - image.Top));
        AddShade(new Rect(image.Left, visible.Top, visible.Left - image.Left, visible.Height));
        AddShade(new Rect(visible.Right, visible.Top, image.Right - visible.Right, visible.Height));
        AddShade(new Rect(image.Left, visible.Bottom, image.Width, image.Bottom - visible.Bottom));
        var frame = new Rectangle
        {
            Width = visible.Width, Height = visible.Height,
            Stroke = Brushes.DarkOrange, StrokeThickness = 2 / Math.Max(zoom, 0.1),
            StrokeDashArray = [4, 3], IsHitTestVisible = false,
        };
        Canvas.SetLeft(frame, visible.Left); Canvas.SetTop(frame, visible.Top);
        canvas.Children.Add(frame);
        if (zoom >= 0.35)
        {
            var label = new TextBlock
            {
                Text = "Vista del cliente · recorte fijo",
                Foreground = Brushes.White,
                Background = new SolidColorBrush(Color.FromArgb(190, 35, 26, 15)),
                FontSize = 11 / zoom, Padding = new Thickness(4 / zoom, 2 / zoom, 4 / zoom, 2 / zoom),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(label, visible.Left + 6 / zoom);
            Canvas.SetTop(label, visible.Top + 6 / zoom);
            canvas.Children.Add(label);
        }
        void AddShade(Rect rect)
        {
            if (rect.Width <= 0.001 || rect.Height <= 0.001) return;
            var shape = new Rectangle
            {
                Width = rect.Width, Height = rect.Height, Fill = shade, IsHitTestVisible = false,
            };
            Canvas.SetLeft(shape, rect.Left); Canvas.SetTop(shape, rect.Top);
            canvas.Children.Add(shape);
        }
    }
}
