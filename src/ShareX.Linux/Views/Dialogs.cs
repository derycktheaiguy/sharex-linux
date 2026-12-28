using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ShareX.Linux.Core.Models;

namespace ShareX.Linux.Views;

public static class Dialogs
{
    public static Task<AfterCaptureAction?> ChooseAfterCaptureAsync(Window owner, string fileName)
    {
        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 8 };
        var dialog = new Window
        {
            Title = "After capture",
            Width = 360,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Content = panel,
        };
        panel.Children.Add(new TextBlock { Text = $"Saved: {fileName}", TextTrimming = TextTrimming.CharacterEllipsis });
        panel.Children.Add(new TextBlock { Text = "Choose an action for this capture only." });
        AddChoice("Keep file only", AfterCaptureAction.Save);
        AddChoice("Edit in ShareX editor", AfterCaptureAction.Edit);
        AddChoice("Copy image to clipboard", AfterCaptureAction.Copy);
        AddChoice("Pin to screen", AfterCaptureAction.Pin);
        AddChoice("OCR text to clipboard", AfterCaptureAction.Ocr);
        AddChoice("Upload to configured destination", AfterCaptureAction.Upload);
        dialog.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape)
            {
                e.Handled = true;
                dialog.Close();
            }
        };
        return dialog.ShowDialog<AfterCaptureAction?>(owner);

        void AddChoice(string label, AfterCaptureAction action)
        {
            var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch };
            button.Click += (_, _) => dialog.Close(action);
            panel.Children.Add(button);
        }
    }

    public static async Task<bool> ShowAsync(
        Window owner,
        string title,
        string message,
        bool confirm = false,
        bool monospace = false)
    {
        var dialog = new Window
        {
            Title = title,
            Width = 620,
            MaxHeight = 620,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Background = Brush.Parse("#15181F"),
        };

        var text = new TextBox
        {
            Text = message,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 420,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            FontFamily = monospace ? new FontFamily("monospace") : FontFamily.Default,
            FontSize = 12.5,
        };

        var ok = new Button
        {
            Content = confirm ? "Continue" : "OK",
            MinWidth = 110,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Background = Brush.Parse("#E5484D"),
            Foreground = Brushes.White,
        };
        var cancel = new Button
        {
            Content = "Cancel",
            MinWidth = 100,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };

        bool result = false;
        ok.Click += (_, _) =>
        {
            result = true;
            dialog.Close();
        };
        cancel.Click += (_, _) => dialog.Close();

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10,
            Margin = new Thickness(0, 14, 0, 0),
        };
        if (confirm)
        {
            buttons.Children.Add(cancel);
        }

        buttons.Children.Add(ok);

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(22),
            Spacing = 10,
            Children =
            {
                new TextBlock
                {
                    Text = title,
                    FontSize = 18,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = Brush.Parse("#F2F5FA"),
                },
                new ScrollViewer { Content = text, MaxHeight = 420 },
                buttons,
            },
        };

        await dialog.ShowDialog(owner).ConfigureAwait(true);
        return result;
    }
}
