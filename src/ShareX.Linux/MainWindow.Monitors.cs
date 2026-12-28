using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using ShareX.Linux.Core.Capture;
using ShareX.Linux.Core.Models;

namespace ShareX.Linux.Views;

public partial class MainWindow
{
    private async void OnCaptureActiveMonitor(object? sender, RoutedEventArgs e) =>
        await RunMonitorScreenshotAsync(() => _captureService.CaptureActiveMonitorAsync());

    private async void OnCaptureSelectedMonitor(object? sender, RoutedEventArgs e)
    {
        X11Monitor? selected = null;
        await RunMonitorScreenshotAsync(
            () => _captureService.CaptureSelectedMonitorAsync(selected!),
            prepare: async () =>
            {
                IReadOnlyList<X11Monitor> monitors = await _captureService.ListMonitorsAsync();
                selected = await ChooseMonitorAsync(monitors) ?? throw new CaptureCanceledException("No monitor was selected.");
            });
    }

    private Task RunMonitorScreenshotAsync(Func<Task<CaptureResult>> capture, Func<Task>? prepare = null) =>
        // Require a choice for this capture, even if the legacy setting is Upload.
        RunScreenshotAsync(capture, afterOverride: AfterCaptureAction.Ask, prepare: prepare);

    private Task<X11Monitor?> ChooseMonitorAsync(IReadOnlyList<X11Monitor> monitors)
    {
        var choices = new StackPanel { Spacing = 8 };
        var cancel = new Button { Content = "Cancel", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        var dialog = new Window
        {
            Title = "Choose monitor",
            Width = 380,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = "Capture one monitor" },
                    new ScrollViewer { Content = choices, MaxHeight = 280 },
                    cancel,
                },
            },
        };

        foreach (X11Monitor monitor in monitors.OrderBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top).ThenBy(m => m.Name, StringComparer.Ordinal))
        {
            var bounds = monitor.Bounds;
            var button = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = new TextBlock
                {
                    Text = $"{monitor.Name} · {bounds.Width}×{bounds.Height} px at ({bounds.Left}, {bounds.Top})",
                    TextWrapping = TextWrapping.Wrap,
                },
            };
            button.Click += (_, _) => dialog.Close(monitor);
            choices.Children.Add(button);
        }

        cancel.Click += (_, _) => dialog.Close();
        return dialog.ShowDialog<X11Monitor?>(this);
    }
}
