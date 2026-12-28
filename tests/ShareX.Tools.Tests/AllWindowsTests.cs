using Avalonia.Controls;
using Avalonia.Threading;
using ShareX.Tools;

namespace ShareX.Tools.Tests;

public class AllWindowsTests
{
    [GuiFact]
    public void EveryWindowOpensAndCloses()
    {
        List<string> failures = [], opened = [];
        string current = "";
        Ui.Run(() => Dispatcher.UIThread.UnhandledException += (_, e) => { failures.Add($"{current}: {e.Exception}"); e.Handled = true; });
        IEnumerable<Type> types = typeof(VideoPlayerWindow).Assembly.GetTypes()
            .Where(x => typeof(Window).IsAssignableFrom(x) && !x.IsAbstract).OrderBy(x => x.Name);
        foreach (Type type in types)
        {
            current = type.Name;
            Ui.ForgetGtkWorkaround();
            // The network monitor pings internet hosts once shown, so it is only constructed.
            bool show = type != typeof(NetworkMonitorWindow);
            try
            {
                Window window = Ui.Run(() =>
                {
                    Window w = type == typeof(MouseHighlighterWindow) ? new MouseHighlighterWindow(new(), null) : (Window)Activator.CreateInstance(type)!;
                    if (show) w.Show();
                    return w;
                });
                if (show)
                {
                    Thread.Sleep(450);
                    Assert.True(Ui.Run(() => window.IsVisible), "closed itself");
                    Ui.Shot("window-" + type.Name);
                    opened.Add(type.Name);
                }
                Ui.Run(window.Close);
            }
            catch (Exception ex) { failures.Add($"{current}: {ex}"); }
        }
        Assert.True(failures.Count == 0, string.Join("\n\n", failures));
        Assert.True(opened.Count >= 30, "Only opened: " + string.Join(", ", opened));
    }
}
