using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using ShareX.Linux.Core;
using ShareX.Linux.Core.Capture;
using ShareX.Linux.Services;
using SkiaSharp;

namespace ShareX.Linux.Views;

public partial class MainWindow
{
    private Task? _recordingTask;
    private CancellationTokenSource? _recordingCancel;
    private TaskCompletionSource? _recordingStop;
    private bool _closingAfterRecording;

    private void UpdateRecordingAvailability()
    {
        string? unavailable = _recordingService.UnavailableReason;
        _recordButton.IsEnabled = _recordFormatCombo.IsEnabled = unavailable is null;
        _recordHelpText.Text = unavailable ??
            "Full screen on local X11 · no audio. Stop saves locally; Cancel or closing before Stop discards. " +
            "Closing after Stop waits for the save to finish. Nothing is uploaded automatically.";
    }

    private void SetRecordingNavigationEnabled(bool enabled) =>
        _navHistory.IsEnabled = _navSettings.IsEnabled = _navAbout.IsEnabled = enabled;

    private void OnRecordToggle(object? sender, RoutedEventArgs e)
    {
        if (_scrolling)
        {
            return;
        }

        if (_recordingCancel is { } active)
        {
            // Stop and Cancel/close run on the UI thread. The first decision wins.
            if (!active.IsCancellationRequested && _recordingStop?.TrySetResult() == true)
            {
                _recordButton.IsEnabled = _recordCancelButton.IsEnabled = false;
                _recordStatusText.Text = "Finalizing recording for local save…";
            }
            return;
        }

        RecordingTarget target;
        if (_recordingScope == RecordingScope.Region)
        {
            if (_recordingRegion is not { } region)
            {
                // Prompt once for the region or window before starting.
                bool window = _recordScopeCombo.SelectedIndex == 2;
                _recordSelectRegionButton.IsEnabled = !window;
                _recordSelectWindowButton.IsEnabled = window && X11CaptureBackend.WindowCaptureUnavailableReason is null;
                _recordStatusText.Text = window ? "Choose a window to record." : "Select a region to record.";
                return;
            }
            target = RecordingTarget.Region(region.Left, region.Top, region.Width, region.Height);
        }
        else
        {
            target = RecordingTarget.Fullscreen(0, 0);
        }

        if (_recordingAudioDevice is not null)
        {
            target = target.WithAudio(_recordingAudioDevice);
        }

        var cancel = new CancellationTokenSource();
        _recordingCancel = cancel;
        SetRecordingNavigationEnabled(false);
        _recordButton.IsEnabled = _recordFormatCombo.IsEnabled = false;
        _recordCancelButton.IsVisible = _recordCancelButton.IsEnabled = true;
        _recordStatusText.Text = "Starting ffmpeg…";
        RecordingFormat format = _recordFormatCombo.SelectedIndex == 1 ? RecordingFormat.Gif : RecordingFormat.Mp4;
        string scopeLabel = target.Scope == RecordingScope.Region ? "region" : "full screen";
        _recordingTask = RunRecordingAsync(format, target, cancel);
    }

    private async Task RunRecordingAsync(RecordingFormat format, RecordingTarget target, CancellationTokenSource cancel)
    {
        var stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopwatch = new Stopwatch();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => _recordTimerText.Text = stopwatch.Elapsed.ToString(@"hh\:mm\:ss");
        string formatLabel = format == RecordingFormat.Gif ? "GIF" : "MP4";
        string scopeLabel = target.Scope == RecordingScope.Region
            ? $"region {target.Width}×{target.Height}"
            : "full screen";
        string? failure = null;
        try
        {
            HistoryEntry entry = await Task.Run(() => _recordingService.RecordAsync(format, target, stop.Task,
                () => Dispatcher.UIThread.Post(() =>
                {
                    if (!ReferenceEquals(_recordingCancel, cancel) || cancel.IsCancellationRequested)
                    {
                        return;
                    }

                    _recordingStop = stop;
                    _recordButton.Content = "Stop Recording";
                    _recordButton.Classes.Add("recording");
                    _recordButton.IsEnabled = true;
                    _recordStatusText.Text = $"Recording {scopeLabel} ({formatLabel})";
                    _recordTimerText.Text = "00:00:00";
                    stopwatch.Start();
                    timer.Start();
                    SetStatus($"Recording {scopeLabel} ({formatLabel}) — Stop or Cancel on the Capture page.");
                }), cancel.Token));
            RefreshHistory();
            SetStatus($"Saved {Path.GetFileName(entry.FilePath)} to the library.");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            SetStatus("Recording canceled. No file saved.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Recording failed", ex);
            failure = ex.Message;
            SetStatus("Recording failed. See the recording panel for details.");
        }
        finally
        {
            timer.Stop();
            _recordingStop = null;
            _recordingCancel = null;
            SetRecordingNavigationEnabled(true);
            cancel.Dispose();
            _recordStatusText.Text = "";
            _recordTimerText.Text = "";
            _recordCancelButton.IsVisible = false;
            _recordButton.Classes.Remove("recording");
            _recordButton.Content = "Record Screen";
            UpdateRecordingAvailability();
            if (failure is not null)
            {
                _recordHelpText.Text = "Recording failed: " + failure;
            }
        }
    }

    private void OnRecordCancel(object? sender, RoutedEventArgs e) => CancelRecording();

    private void CancelRecording()
    {
        if (_recordingCancel is not { IsCancellationRequested: false } cancel ||
            _recordingStop?.Task.IsCompletedSuccessfully == true)
        {
            return;
        }

        _recordButton.IsEnabled = _recordCancelButton.IsEnabled = false;
        _recordStatusText.Text = "Discarding recording…";
        cancel.Cancel();
    }

    private void OnRecordScopeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_settingsLoading) return;
        int index = _recordScopeCombo.SelectedIndex;
        _recordingScope = index == 0 ? RecordingScope.Fullscreen : RecordingScope.Region;
        _recordSelectRegionButton.IsEnabled = index == 1;
        _recordSelectWindowButton.IsEnabled = index == 2 && X11CaptureBackend.WindowCaptureUnavailableReason is null;
        if (_recordingScope == RecordingScope.Fullscreen)
        {
            _recordingRegion = null;
            _recordRegionText.Text = "";
        }
    }

    private async void OnRecordSelectRegion(object? sender, RoutedEventArgs e)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            return;
        }
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        using SKBitmap preview = await Task.Run(() => X11CaptureBackend.CaptureScrollingPixels());
        if (await ScrollingCaptureWindow.SelectRegionAsync(preview, screen) is { } region)
        {
            _recordingRegion = region;
            _recordRegionText.Text = $"Region {region.Width}×{region.Height} px at ({region.Left}, {region.Top})";
        }
    }

    private async void OnRecordSelectWindow(object? sender, RoutedEventArgs e)
    {
        try
        {
            IReadOnlyList<X11Window> windows = await Task.Run(() => X11CaptureBackend.ListWindows());
            if (windows.Count == 0)
            {
                _recordRegionText.Text = "No windows found.";
                return;
            }

            X11Window? selected = await ChooseWindowAsync(windows);
            if (selected is not null)
            {
                _recordingRegion = selected.Bounds;
                _recordRegionText.Text =
                    $"Window \"{selected.Title}\" {selected.Bounds.Width}×{selected.Bounds.Height} px";
            }
        }
        catch (CaptureUnavailableException ex)
        {
            SetStatus(ex.Message);
        }
        catch (Exception ex)
        {
            AppLog.Error("Window list failed", ex);
            await Dialogs.ShowAsync(this, "Window list failed", ex.Message);
        }
    }

    private Task<X11Window?> ChooseWindowAsync(IReadOnlyList<X11Window> windows)
    {
        var choices = new StackPanel { Spacing = 8 };
        var cancel = new Button { Content = "Cancel", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        var dialog = new Window
        {
            Title = "Choose window",
            Width = 480,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = "Record one window" },
                    new ScrollViewer { Content = choices, MaxHeight = 320 },
                    cancel,
                },
            },
        };

        foreach (X11Window window in windows)
        {
            var bounds = window.Bounds;
            var button = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = new TextBlock
                {
                    Text = $"{window.Title} · {bounds.Width}×{bounds.Height} px at ({bounds.Left}, {bounds.Top})",
                    TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            };
            button.Click += (_, _) => dialog.Close(window);
            choices.Children.Add(button);
        }

        cancel.Click += (_, _) => dialog.Close();
        return dialog.ShowDialog<X11Window?>(this);
    }

    private async void OnRecordingWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_recordingTask is not { IsCompleted: false } active)
        {
            return;
        }

        e.Cancel = true;
        if (_closingAfterRecording)
        {
            return;
        }

        _closingAfterRecording = true;
        CancelRecording();
        try
        {
            await active;
        }
        finally
        {
            Close();
        }
    }
}
