using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using ShareX.Linux.Core;
using ShareX.Linux.Core.Capture;
using ShareX.Linux.Services;
using SkiaSharp;

namespace ShareX.Linux.Views;

public partial class MainWindow
{
    private bool _scrolling;

    private async void OnScrollingCapture(object? sender, RoutedEventArgs e)
    {
        if (_recordingCancel is not null)
        {
            SetStatus("Stop or cancel the recording before starting scrolling capture.");
            return;
        }
        if (_capturing || X11CaptureBackend.ScrollingUnavailableReason is not null)
        {
            return;
        }
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop &&
            desktop.Windows.Any(window => window != this && window.IsVisible))
        {
            SetStatus("Close other ShareX windows before starting scrolling capture.");
            return;
        }

        _scrolling = _capturing = true;
        try
        {
            var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
            Hide();
            await Task.Delay(350);

            var stitcher = new ScrollingStitcher();
            SKRectI region;
            SKSizeI rootSize;
            using (SKBitmap preview = await Task.Run(() => X11CaptureBackend.CaptureScrollingPixels()))
            {
                rootSize = new SKSizeI(preview.Width, preview.Height);
                if (await ScrollingCaptureWindow.SelectRegionAsync(preview, screen) is not { } selection)
                {
                    SetStatus("Scrolling capture canceled. No file saved.");
                    return;
                }

                region = selection;
                using var first = new SKBitmap(new SKImageInfo(region.Width, region.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
                using SKPixmap source = preview.PeekPixels();
                if (!source.ReadPixels(first.Info, first.GetPixels(), first.RowBytes, region.Left, region.Top) ||
                    stitcher.AddViewport(first) != ViewportResult.Accepted)
                {
                    throw new CaptureUnavailableException("Could not read the selected area from the preview.");
                }
            }

            CaptureResult? result = await ScrollingCaptureWindow.CollectAsync(stitcher, region, rootSize, screen, _config);
            if (result is null)
            {
                SetStatus("Scrolling capture canceled. No file saved.");
                return;
            }

            // Scrolling captures save directly. Do not dispatch screenshot after-capture actions.
            _history.Add(new HistoryEntry
            {
                FilePath = result.FilePath,
                Width = result.Width,
                Height = result.Height,
                SizeBytes = new FileInfo(result.FilePath).Length,
            }, _config.HistoryLimit);
            RefreshHistory();
            SetStatus($"Saved {Path.GetFileName(result.FilePath)} ({result.Width}×{result.Height}) to the library.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Scrolling capture failed", ex);
            ShowWindow();
            SetStatus("Scrolling capture failed: " + ex.Message);
            await Dialogs.ShowAsync(this, "Scrolling capture failed", ex.Message);
        }
        finally
        {
            _scrolling = _capturing = false;
            ShowWindow();
        }
    }
}
