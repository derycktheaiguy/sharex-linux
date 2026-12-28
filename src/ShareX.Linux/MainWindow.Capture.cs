using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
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

    private async void OnCaptureCustomRegion(object? sender, RoutedEventArgs e)
    {
        if (_config.CustomRegion is not { IsValid: true } region)
        {
            SetStatus("Set a custom region first with Set custom region.");
            return;
        }

        await RunScreenshotAsync(() =>
            _captureService.CaptureRegionRectAsync(region.X, region.Y, region.Width, region.Height));
    }

    private async void OnSetCustomRegion(object? sender, RoutedEventArgs e)
    {
        if (X11CaptureBackend.ScrollingUnavailableReason is not null)
        {
            SetStatus("Setting a custom region requires a local, native X11 session.");
            return;
        }

        try
        {
            var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
            Hide();
            await Task.Delay(350);
            using SKBitmap preview = await Task.Run(() => X11CaptureBackend.CaptureScrollingPixels());
            if (await ScrollingCaptureWindow.SelectRegionAsync(preview, screen) is { } rect)
            {
                _config.CustomRegion = new RegionRect { X = rect.Left, Y = rect.Top, Width = rect.Width, Height = rect.Height };
                _config.LastRegion = new RegionRect { X = rect.Left, Y = rect.Top, Width = rect.Width, Height = rect.Height };
                _configStore.Save(_config);
                SetStatus("Custom region saved.");
            }
            UpdateRegionText();
        }
        catch (Exception ex)
        {
            AppLog.Error("Set custom region failed", ex);
            await Dialogs.ShowAsync(this, "Set custom region failed", ex.Message);
        }
        finally
        {
            ShowWindow();
        }
    }

    private async void OnCaptureLastRegion(object? sender, RoutedEventArgs e)
    {
        if (_config.LastRegion is not { IsValid: true } region)
        {
            SetStatus("No last region yet. Set a custom region first.");
            return;
        }

        await RunScreenshotAsync(() =>
            _captureService.CaptureRegionRectAsync(region.X, region.Y, region.Width, region.Height));
    }

    public void UpdateRegionText()
    {
        string custom = _config.CustomRegion is { IsValid: true } c
            ? $"Custom {c.Width}×{c.Height} at ({c.X}, {c.Y})"
            : "No custom region set";
        string last = _config.LastRegion is { IsValid: true } l
            ? $"Last {l.Width}×{l.Height} at ({l.X}, {l.Y})"
            : "no last region";
        _regionText.Text = $"{custom} · {last}. Native X11 only.";
    }

    public Task CaptureAsync(CaptureMode mode, AfterCaptureAction? afterOverride = null) =>
        RunScreenshotAsync(() => _captureService.CaptureAsync(mode), afterOverride);

    private async Task RunScreenshotAsync(Func<Task<CaptureResult>> capture, AfterCaptureAction? afterOverride = null,
        Func<Task>? prepare = null)
    {
        if (_capturing)
        {
            return;
        }

        _capturing = true;
        SetBusy(true, "Preparing capture…");
        try
        {
            if (prepare is not null)
            {
                await prepare();
            }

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

            CaptureResult result = await capture();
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

            await AfterCaptureDispatcher.RunAsync(_config, afterOverride,
                () => Dialogs.ChooseAfterCaptureAsync(this, Path.GetFileName(result.FilePath)),
                action => ApplyAfterCaptureAsync(result, action));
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
            string provider = string.IsNullOrWhiteSpace(uploader.Name) ? uploader.Id : uploader.Name;
            AfterUploadDispatchResult afterUpload = await AfterUploadDispatcher.RunAsync(
                _config,
                result.Url,
                provider,
                path,
                text => _clipboard.SetTextOrThrowAsync(text),
                target =>
                {
                    OpenValidatedUrl(target);
                    return Task.CompletedTask;
                },
                _shortenerService);

            _history.AttachUrl(path, result.Url, provider, afterUpload.ShortenedUrl);
            RefreshHistory();

            string effectiveUrl = string.IsNullOrWhiteSpace(afterUpload.ResultUrl) ? result.Url : afterUpload.ResultUrl;
            string statusSummary;
            string dialogSummary;
            if (afterUpload.Copied && afterUpload.Opened)
            {
                statusSummary = "URL copied to the clipboard and opened.";
                dialogSummary = "The URL was copied to the clipboard and opened.";
            }
            else if (afterUpload.Copied)
            {
                statusSummary = afterUpload.ShortenedUrl is not null
                    ? "Shortened URL copied to the clipboard."
                    : "URL copied to the clipboard.";
                dialogSummary = afterUpload.ShortenedUrl is not null
                    ? "The shortened URL was copied to the clipboard."
                    : "The URL was copied to the clipboard.";
            }
            else if (afterUpload.Opened)
            {
                statusSummary = "URL opened.";
                dialogSummary = "The URL was opened.";
            }
            else
            {
                statusSummary = "After-upload actions completed.";
                dialogSummary = "After-upload actions completed.";
            }

            string status = "Uploaded. " + statusSummary;
            string dialog = effectiveUrl + Environment.NewLine + Environment.NewLine + dialogSummary;
            if (afterUpload.Warnings.Count > 0)
            {
                string warnings = string.Join(" ", afterUpload.Warnings);
                status += " " + warnings;
                dialog += Environment.NewLine + Environment.NewLine + warnings;
            }

            SetStatus(status);
            await Dialogs.ShowAsync(this, "Upload complete", dialog);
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
            Child = entry.IsRecording ? new TextBlock
            {
                Text = entry.RecordingFormat == RecordingFormat.Gif ? "GIF" : "MP4",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Classes = { "muted" },
            } : BuildThumbnail(entry.FilePath),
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
        if (!string.IsNullOrWhiteSpace(entry.ShortenedUrl) &&
            !string.Equals(entry.ShortenedUrl, entry.Url, StringComparison.Ordinal))
        {
            details.Children.Add(new TextBlock
            {
                Text = "Short: " + entry.ShortenedUrl,
                Foreground = Brush.Parse("#8BD5FF"),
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
        if (entry.IsRecording)
        {
            actions.Children.Add(SmallButton("Open", (_, _) => OpenPath(entry.FilePath)));
        }
        else
        {
            actions.Children.Add(SmallButton("Edit", (_, _) => _ = OpenEditorAsync(entry.FilePath)));
            actions.Children.Add(SmallButton("OCR", (_, _) => _ = RunOcrAsync(entry.FilePath)));
        }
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
        if (!string.IsNullOrWhiteSpace(entry.ShortenedUrl))
        {
            actions.Children.Add(SmallButton("Copy short URL", async (_, _) =>
            {
                await _clipboard.SetTextAsync(entry.ShortenedUrl!);
                SetStatus("Short URL copied.");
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

    private DispatcherTimer? _autoCaptureTimer;
    private int _autoCaptureCount;

    private void OnAutoCaptureToggle(object? sender, RoutedEventArgs e)
    {
        if (_autoCaptureTimer is not null)
        {
            StopAutoCapture();
            return;
        }

        int seconds = Math.Clamp((int)(_autoCaptureIntervalBox.Value ?? 10), 1, 3600);
        _config.AutoCaptureIntervalSeconds = seconds;
        try
        {
            _configStore.Save(_config);
        }
        catch (Exception ex)
        {
            AppLog.Error("Save auto capture interval failed", ex);
        }

        _autoCaptureCount = 0;
        _autoCaptureTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        _autoCaptureTimer.Tick += async (_, _) => await AutoCaptureTickAsync();
        _autoCaptureTimer.Start();
        _autoCaptureButton.Content = "Stop auto capture";
        _autoCaptureButton.Classes.Add("recording");
        _autoCaptureHelp.Text = $"Auto capture running every {seconds}s. Each tick saves a full-screen capture to the library.";
        SetStatus($"Auto capture started (every {seconds}s).");
    }

    private async Task AutoCaptureTickAsync()
    {
        if (_capturing || _recordingCancel is not null || _scrolling)
        {
            return;
        }

        _capturing = true;
        try
        {
            CaptureResult result = await _captureService.CaptureAsync(CaptureMode.Fullscreen);
            _history.Add(new HistoryEntry
            {
                FilePath = result.FilePath,
                Width = result.Width,
                Height = result.Height,
                SizeBytes = new FileInfo(result.FilePath).Length,
            }, _config.HistoryLimit);
            _autoCaptureCount++;
            RefreshHistory();
            SetStatus($"Auto capture: saved {_autoCaptureCount} so far.");
        }
        catch (CaptureCanceledException)
        {
            SetStatus("Auto capture capture was canceled.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Auto capture failed", ex);
            SetStatus("Auto capture failed: " + ex.Message);
        }
        finally
        {
            _capturing = false;
        }
    }

    private void StopAutoCapture()
    {
        _autoCaptureTimer?.Stop();
        _autoCaptureTimer = null;
        _autoCaptureButton.Content = "Start auto capture";
        _autoCaptureButton.Classes.Remove("recording");
        _autoCaptureHelp.Text = "Saves a full-screen capture to the library on each tick until stopped.";
        SetStatus("Auto capture stopped.");
    }

}
