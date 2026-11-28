using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ShareX.Linux.Core;
using ShareX.Linux.Core.Capture;
using ShareX.Linux.Core.Models;
using ShareX.Linux.Core.Uploads;
using ShareX.Linux.Services;
using SkiaSharp;

namespace ShareX.Linux.Views;

public partial class MainWindow
{
    private async void OnCaptureRegion(object? sender, RoutedEventArgs e) => await CaptureAsync(CaptureMode.Region);

    private async void OnCaptureWindow(object? sender, RoutedEventArgs e) => await CaptureAsync(CaptureMode.Window);

    private async void OnCaptureFullscreen(object? sender, RoutedEventArgs e) => await CaptureAsync(CaptureMode.Fullscreen);

    private async void OnCaptureOcr(object? sender, RoutedEventArgs e) =>
        await CaptureAsync(CaptureMode.Region, AfterCaptureAction.Ocr);

    public async Task CaptureAsync(CaptureMode mode, AfterCaptureAction? afterOverride = null)
    {
        if (_capturing)
        {
            return;
        }

        _capturing = true;
        SetBusy(true, "Preparing capture…");
        try
        {
            int delay = (int)(_delayBox.Value ?? 0);
            if (delay > 0)
            {
                for (int remaining = delay; remaining > 0; remaining--)
                {
                    SetBusy(true, $"Capturing in {remaining}s…");
                    await Task.Delay(1000);
                }
            }

            Hide();
            await Task.Delay(250);

            CaptureResult result = await _captureService.CaptureAsync(mode);
            ShowWindow();

            var entry = new HistoryEntry
            {
                FilePath = result.FilePath,
                Width = result.Width,
                Height = result.Height,
                SizeBytes = new FileInfo(result.FilePath).Length,
            };
            _history.Add(entry, _config.HistoryLimit);
            RefreshHistory();

            await ApplyAfterCaptureAsync(result, afterOverride ?? _config.AfterCapture);
            SetStatus($"Captured {Path.GetFileName(result.FilePath)} ({result.Width}×{result.Height}) via {result.Backend}.");
        }
        catch (CaptureCanceledException)
        {
            ShowWindow();
            SetStatus("Capture canceled.");
        }
        catch (Exception ex)
        {
            ShowWindow();
            AppLog.Error("Capture failed", ex);
            SetStatus("Capture failed: " + ex.Message);
            await Dialogs.ShowAsync(this, "Capture failed", ex.Message);
        }
        finally
        {
            _capturing = false;
            SetBusy(false);
        }
    }

    private async Task ApplyAfterCaptureAsync(CaptureResult result, AfterCaptureAction action)
    {
        if (action != AfterCaptureAction.Copy && _config.CopyToClipboard)
        {
            await CopyImageFileAsync(result.FilePath);
        }

        switch (action)
        {
            case AfterCaptureAction.Edit:
                await OpenEditorAsync(result.FilePath);
                break;
            case AfterCaptureAction.Copy:
                await CopyImageFileAsync(result.FilePath);
                break;
            case AfterCaptureAction.Upload:
                await UploadPathAsync(result.FilePath);
                break;
            case AfterCaptureAction.Pin:
                ShowPin(result.FilePath);
                break;
            case AfterCaptureAction.Ocr:
                await RunOcrAsync(result.FilePath);
                break;
            case AfterCaptureAction.Save:
            default:
                break;
        }
    }

    private async Task RunOcrAsync(string path)
    {
        SetBusy(true, "Reading text…");
        try
        {
            string text = await OcrService.RecognizeAsync(path);
            if (string.IsNullOrWhiteSpace(text))
            {
                SetStatus("OCR found no text.");
                await Dialogs.ShowAsync(this, "OCR", "No text was found in this image.");
                return;
            }

            await _clipboard.SetTextAsync(text);
            SetStatus("OCR text copied to the clipboard.");
            await Dialogs.ShowAsync(this, "OCR result", text + Environment.NewLine + Environment.NewLine + "The text was copied to the clipboard.", monospace: true);
        }
        catch (Exception ex)
        {
            AppLog.Error("OCR failed", ex);
            SetStatus("OCR failed: " + ex.Message);
            await Dialogs.ShowAsync(this, "OCR failed", ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task CopyImageFileAsync(string path)
    {
        try
        {
            using SKBitmap? bitmap = SKBitmap.Decode(path);
            if (bitmap is null)
            {
                throw new InvalidDataException("The image could not be decoded.");
            }

            await _clipboard.SetImageAsync(bitmap);
            SetStatus("Image copied to the clipboard.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Copy image failed", ex);
            SetStatus("Copy failed: " + ex.Message);
        }
    }

    private void ShowPin(string path)
    {
        try
        {
            using SKBitmap? bitmap = SKBitmap.Decode(path);
            if (bitmap is null)
            {
                throw new InvalidDataException("The image could not be decoded.");
            }

            var pin = new PinWindow(bitmap);
            pin.Show();
            SetStatus("Pinned to screen. Drag to move; double-click or right-click to close.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Pin failed", ex);
            SetStatus("Pin failed: " + ex.Message);
        }
    }

    private async Task UploadPathAsync(string path)
    {
        UploaderSettings? uploader = _config.FindUploader(_config.ActiveUploaderId)
            ?? _config.Uploaders.FirstOrDefault(u => u.Enabled);
        IReadOnlyList<string> errors = UploadService.Validate(uploader);
        if (uploader is null || errors.Count > 0)
        {
            SetStatus("Uploader is not configured.");
            await Dialogs.ShowAsync(this, "Uploader not configured",
                (errors.Count > 0 ? string.Join(Environment.NewLine, errors) : "Select an uploader in Settings.") +
                Environment.NewLine + Environment.NewLine + "Open Settings → Upload destination to fix this.");
            ShowPage(_settingsPage, _navSettings);
            return;
        }

        SetBusy(true, $"Uploading to {uploader.Name}…");
        try
        {
            UploadResult result = await _uploadService.UploadFileAsync(uploader, path);
            _history.AttachUrl(path, result.Url, uploader.Name);
            RefreshHistory();
            await _clipboard.SetTextAsync(result.Url);
            SetStatus("Uploaded. URL copied to the clipboard.");
            await Dialogs.ShowAsync(this, "Upload complete", result.Url + Environment.NewLine + Environment.NewLine + "The URL was copied to the clipboard.");
        }
        catch (UploadException ex)
        {
            AppLog.Error("Upload failed", ex);
            SetStatus("Upload failed: " + ex.Message);
            await Dialogs.ShowAsync(this, "Upload failed", ex.Message);
        }
        catch (Exception ex)
        {
            AppLog.Error("Upload failed", ex);
            SetStatus("Upload failed: " + ex.Message);
            await Dialogs.ShowAsync(this, "Upload failed", "The upload did not complete. Check your network and uploader settings.");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void OnRefreshHistory(object? sender, RoutedEventArgs e)
    {
        _history.PruneMissing();
        RefreshHistory();
        SetStatus("History refreshed.");
    }

    private void RefreshHistory()
    {
        _historyList.Children.Clear();
        List<HistoryEntry> entries = _history.Entries
            .Where(e => File.Exists(e.FilePath))
            .Take(100)
            .ToList();
        _historyEmptyText.IsVisible = entries.Count == 0;
        _historyPanel.IsVisible = entries.Count > 0;

        foreach (HistoryEntry entry in entries)
        {
            _historyList.Children.Add(BuildHistoryRow(entry));
        }
    }

    private Control BuildHistoryRow(HistoryEntry entry)
    {
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("84,*,Auto"),
            Margin = new Thickness(0, 0, 0, 4),
        };

        var thumbnailBorder = new Border
        {
            Width = 74,
            Height = 50,
            CornerRadius = new CornerRadius(6),
            Background = Brush.Parse("#0E1116"),
            ClipToBounds = true,
            Child = BuildThumbnail(entry.FilePath),
        };
        Grid.SetColumn(thumbnailBorder, 0);
        row.Children.Add(thumbnailBorder);

        var details = new StackPanel
        {
            Spacing = 2,
            Margin = new Thickness(12, 4, 8, 4),
            VerticalAlignment = VerticalAlignment.Center,
        };
        details.Children.Add(new TextBlock
        {
            Text = Path.GetFileName(entry.FilePath),
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush.Parse("#E8ECF4"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        string dimensions = entry.Width > 0 ? $"{entry.Width}×{entry.Height} · " : "";
        details.Children.Add(new TextBlock
        {
            Text = $"{dimensions}{FormatBytes(entry.SizeBytes)} · {entry.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}",
            Classes = { "muted" },
            FontSize = 11.5,
        });
        if (!string.IsNullOrWhiteSpace(entry.Url))
        {
            details.Children.Add(new TextBlock
            {
                Text = entry.Url,
                Foreground = Brush.Parse("#6CCB5F"),
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }

        Grid.SetColumn(details, 1);
        row.Children.Add(details);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        actions.Children.Add(SmallButton("Edit", (_, _) => _ = OpenEditorAsync(entry.FilePath)));
        actions.Children.Add(SmallButton("OCR", (_, _) => _ = RunOcrAsync(entry.FilePath)));
        actions.Children.Add(SmallButton("Copy path", async (_, _) =>
        {
            await _clipboard.SetTextAsync(entry.FilePath);
            SetStatus("Path copied.");
        }));
        actions.Children.Add(SmallButton("Upload", (_, _) => _ = UploadPathAsync(entry.FilePath)));
        if (!string.IsNullOrWhiteSpace(entry.Url))
        {
            actions.Children.Add(SmallButton("Copy URL", async (_, _) =>
            {
                await _clipboard.SetTextAsync(entry.Url!);
                SetStatus("URL copied.");
            }));
        }

        actions.Children.Add(SmallButton("Delete", async (_, _) =>
        {
            bool confirmed = !_config.ConfirmOnDelete ||
                await Dialogs.ShowAsync(this, "Delete capture",
                    "Delete this capture and its file from disk?" + Environment.NewLine + entry.FilePath, confirm: true);
            if (!confirmed)
            {
                return;
            }

            _history.Remove(entry.Id, deleteFile: true, _config.ResolveCaptureDirectory());
            RefreshHistory();
            SetStatus("Capture deleted.");
        }, danger: true));

        Grid.SetColumn(actions, 2);
        row.Children.Add(actions);

        return new Border
        {
            Background = Brush.Parse("#12151C"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8),
            Child = row,
        };
    }

    private static Button SmallButton(string label, EventHandler<RoutedEventArgs> handler, bool danger = false)
    {
        var button = new Button
        {
            Content = label,
            Padding = new Thickness(10, 5),
            FontSize = 12,
            CornerRadius = new CornerRadius(6),
            Background = Brush.Parse(danger ? "#3A1D21" : "#232833"),
            Foreground = Brush.Parse(danger ? "#FF8A8F" : "#DDE3EC"),
        };
        button.Click += handler;
        return button;
    }

    private static Control BuildThumbnail(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            Bitmap bitmap = Bitmap.DecodeToWidth(stream, 160);
            return new Image
            {
                Source = bitmap,
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException)
        {
            return new TextBlock
            {
                Text = "?",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Brush.Parse("#98A2B3"),
            };
        }
    }

    /// <summary>Capture for the editor's "capture into canvas" button without running after-capture actions.</summary>
    public async Task<SKBitmap?> CaptureForEditorAsync(CaptureMode mode, Window editor)
    {
        try
        {
            editor.Hide();
            await Task.Delay(200);
            CaptureResult result = await _captureService.CaptureAsync(mode);
            editor.Show();
            var entry = new HistoryEntry
            {
                FilePath = result.FilePath,
                Width = result.Width,
                Height = result.Height,
                SizeBytes = new FileInfo(result.FilePath).Length,
            };
            _history.Add(entry, _config.HistoryLimit);
            RefreshHistory();
            return SKBitmap.Decode(result.FilePath);
        }
        catch (CaptureCanceledException)
        {
            editor.Show();
            return null;
        }
        catch (Exception ex)
        {
            editor.Show();
            AppLog.Error("Editor capture failed", ex);
            SetStatus("Capture failed: " + ex.Message);
            return null;
        }
    }
}
