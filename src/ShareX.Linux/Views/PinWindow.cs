using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ShareX.Linux.Core.Capture;
using SkiaSharp;

namespace ShareX.Linux.Views;

/// <summary>A borderless always-on-top image, matching ShareX's "pin to screen".</summary>
public sealed class PinWindow : Window
{
    public PinWindow(SKBitmap source)
    {
        WindowDecorations = Avalonia.Controls.WindowDecorations.None;
        Topmost = true;
        CanResize = true;
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        byte[] png = ImageUtil.EncodePng(source);
        using var stream = new MemoryStream(png);
        var bitmap = new Bitmap(stream);

        double scale = Math.Min(1.0, 900.0 / Math.Max(1, bitmap.PixelSize.Width));
        Width = Math.Max(200, bitmap.PixelSize.Width * scale);
        Height = Math.Max(120, bitmap.PixelSize.Height * scale);

        var image = new Image
        {
            Source = bitmap,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };

        var border = new Border
        {
            BorderBrush = Brush.Parse("#E5484D"),
            BorderThickness = new Thickness(1),
            Background = Brush.Parse("#15181F"),
            Child = image,
        };

        Content = border;
        PointerPressed += OnPointerPressed;
        DoubleTapped += (_, _) => Close();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
        };
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
        {
            Close();
            return;
        }

        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginMoveDrag(e);
        }
    }
}
