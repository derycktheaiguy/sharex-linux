using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using ShareX.AvaloniaUI.Imaging;
using ShareX.Linux.Core.Capture;
using ShareX.Linux.Core.Models;
using ShareX.Linux.Services;
using SkiaSharp;

namespace ShareX.Linux.Views;

internal static class ScrollingCaptureWindow
{
    public static async Task<SKRectI?> SelectRegionAsync(SKBitmap preview, Screen? screen)
    {
        using Bitmap bitmap = BitmapConversionHelpers.ToAvaloniBitmap(preview);
        var completion = new TaskCompletionSource<SKRectI?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = CreateWindow("Scrolling capture — select area", screen, 920, 620);
        var info = Message("Drag around the scrolling content. Leave out fixed headers, scrollbars, and anything that changes.");
        var size = Message("No area selected.");
        var select = new Button { Content = "Use selected area", IsEnabled = false, IsDefault = true };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var surface = new RegionPreview(bitmap, region =>
        {
            select.IsEnabled = region is { } r && ScrollingStitcher.IsViewportSizeSupported(r.Width, r.Height);
            size.Text = region is { } area
                ? $"{area.Width} × {area.Height} px" + (select.IsEnabled ? "" : " — select a supported area (minimum 16 × 32 px, maximum 10 MP).")
                : "No area selected.";
        });
        var footer = new DockPanel { LastChildFill = true };
        var buttons = Buttons(select, cancel);
        DockPanel.SetDock(buttons, Dock.Right);
        size.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(buttons);
        footer.Children.Add(size);
        var layout = new Grid { Margin = new Thickness(16), RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 12 };
        Grid.SetRow(surface, 1);
        Grid.SetRow(footer, 2);
        layout.Children.Add(info);
        layout.Children.Add(surface);
        layout.Children.Add(footer);
        window.Content = layout;

        SKRectI? selected = null;
        select.Click += (_, _) => { selected = surface.Selection; window.Close(); };
        cancel.Click += (_, _) => window.Close();
        window.Closed += (_, _) => completion.TrySetResult(selected);
        window.Show();
        return await completion.Task;
    }

    public static Task<CaptureResult?> CollectAsync(ScrollingStitcher stitcher, SKRectI region, SKSizeI rootSize,
        Screen? screen, AppConfig config)
    {
        var completion = new TaskCompletionSource<CaptureResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = CreateWindow("Scrolling capture — collect viewports", screen, 470, 230);
        window.SizeToContent = SizeToContent.Height;
        var info = Message("Scroll down by hand. Keep at least a quarter of the previous view visible, then click Capture next. " +
            "The panel hides for two seconds, so you can also scroll while it is hidden.");
        var status = Message(Progress("First viewport selected."));
        var next = new Button { Content = "Capture next (2s)" };
        var save = new Button { Content = "Save PNG", IsEnabled = false };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        window.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 14,
            Children = { info, status, Buttons(next, save, cancel) },
        };
        bool closed = false;
        bool saving = false;
        CaptureResult? result = null;
        window.Closing += (_, args) => args.Cancel = saving;
        window.Closed += (_, _) => { closed = true; completion.TrySetResult(result); };
        cancel.Click += (_, _) => window.Close();

        next.Click += async (_, _) =>
        {
            next.IsEnabled = save.IsEnabled = false;
            window.Hide();
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2));
                if (closed)
                {
                    return;
                }
                ViewportResult added = await Task.Run(() =>
                {
                    using SKBitmap viewport = X11CaptureBackend.CaptureScrollingPixels(region, rootSize);
                    return stitcher.AddViewport(viewport);
                });
                status.Text = Progress(added switch
                {
                    ViewportResult.Accepted when stitcher.IsAtLimit => "Limit reached. Save the captured area or cancel.",
                    ViewportResult.Accepted => "Viewport added.",
                    ViewportResult.Duplicate when !stitcher.CanSave && stitcher.Count > 1 => "No change. The previous mismatch is unresolved.",
                    ViewportResult.Duplicate => "No change. Scroll down before trying again.",
                    ViewportResult.Mismatch => "No reliable overlap. Return near the last accepted view and retry with a smaller scroll, or cancel.",
                    _ => "Pixel limit exceeded. Retry with a smaller scroll, or cancel.",
                });
                next.IsEnabled = !stitcher.IsAtLimit;
                save.IsEnabled = stitcher.CanSave;
            }
            catch (Exception ex)
            {
                AppLog.Error("Could not read next scrolling viewport", ex);
                status.Text = "Capture stopped. " + ex.Message + " Cancel to discard this session.";
            }
            finally
            {
                if (!closed)
                {
                    window.Show();
                    window.Activate();
                }
            }
        };

        save.Click += async (_, _) =>
        {
            next.IsEnabled = save.IsEnabled = cancel.IsEnabled = false;
            status.Text = "Saving the stitched PNG to the library…";
            saving = true;
            try
            {
                result = await Task.Run(() => stitcher.SaveToLibrary(config));
            }
            catch (Exception ex)
            {
                AppLog.Error("Could not save scrolling capture", ex);
                status.Text = "Could not save: " + ex.Message;
            }
            finally
            {
                saving = false;
                next.IsEnabled = !stitcher.IsAtLimit;
                save.IsEnabled = cancel.IsEnabled = true;
            }
            if (result is not null)
            {
                window.Close();
            }
        };

        window.Show();
        return completion.Task;

        string Progress(string message) => $"{message}\n{stitcher.Count} accepted · {stitcher.Width} × {stitcher.Height} px";
    }

    private static Window CreateWindow(string title, Screen? screen, double width, double height)
    {
        double scale = screen?.Scaling ?? 1;
        return new Window
        {
            Title = title,
            Background = Brush.Parse("#151820"),
            Width = Math.Min(width, (screen?.WorkingArea.Width ?? width) / scale - (screen is null ? 0 : 32)),
            Height = Math.Min(height, (screen?.WorkingArea.Height ?? height) / scale - (screen is null ? 0 : 48)),
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
        };
    }

    private static TextBlock Message(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static StackPanel Buttons(params Button[] buttons)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        panel.Children.AddRange(buttons);
        return panel;
    }

    private sealed class RegionPreview(Bitmap bitmap, Action<SKRectI?> changed) : Control
    {
        private PixelPoint? _start;
        private IPointer? _drag;
        public SKRectI? Selection { get; private set; }

        private Rect ImageBounds
        {
            get
            {
                double scale = Math.Min(Bounds.Width / bitmap.PixelSize.Width, Bounds.Height / bitmap.PixelSize.Height);
                double width = bitmap.PixelSize.Width * scale;
                double height = bitmap.PixelSize.Height * scale;
                return new Rect((Bounds.Width - width) / 2, (Bounds.Height - height) / 2, width, height);
            }
        }

        public override void Render(DrawingContext context)
        {
            Rect box = ImageBounds;
            context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
            context.DrawImage(bitmap, box);
            if (Selection is { } r)
            {
                double scale = box.Width / bitmap.PixelSize.Width;
                var outline = new Rect(box.X + r.Left * scale, box.Y + r.Top * scale, r.Width * scale, r.Height * scale);
                context.DrawRectangle(null, new Pen(Brushes.Black, 4), outline);
                context.DrawRectangle(null, new Pen(Brushes.Cyan, 2), outline);
            }
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            Point point = e.GetPosition(this);
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && ImageBounds.Contains(point))
            {
                _start = ToPixel(point);
                _drag = e.Pointer;
                e.Pointer.Capture(this);
                UpdateSelection(point);
                e.Handled = true;
            }
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            if (_drag == e.Pointer)
            {
                UpdateSelection(e.GetPosition(this));
            }
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            if (_drag == e.Pointer && e.InitialPressMouseButton == MouseButton.Left)
            {
                UpdateSelection(e.GetPosition(this));
                e.Pointer.Capture(null);
                e.Handled = true;
            }
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            _drag = null;
            _start = null;
        }

        private PixelPoint ToPixel(Point point)
        {
            Rect box = ImageBounds;
            return new PixelPoint(
                (int)Math.Round(Math.Clamp((point.X - box.X) / box.Width, 0, 1) * bitmap.PixelSize.Width),
                (int)Math.Round(Math.Clamp((point.Y - box.Y) / box.Height, 0, 1) * bitmap.PixelSize.Height));
        }

        private void UpdateSelection(Point point)
        {
            if (_start is not { } start || ImageBounds.Width <= 0 || ImageBounds.Height <= 0)
            {
                return;
            }
            PixelPoint end = ToPixel(point);
            Selection = new SKRectI(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y),
                Math.Max(start.X, end.X), Math.Max(start.Y, end.Y));
            changed(Selection);
            InvalidateVisual();
        }
    }
}
