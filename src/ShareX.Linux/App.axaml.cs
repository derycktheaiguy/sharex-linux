using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using ShareX.AvaloniaUI.Theming;
using ShareX.ImageEditor.Integration;
using ShareX.Linux.Views;

namespace ShareX.Linux;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        ThemeManager.Configure(new ApplicationThemeOptions());
        ImageEditorIntegration.Initialize();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;
            window.Show();
            window.StartAfterShow(Program.StartupArgs);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
