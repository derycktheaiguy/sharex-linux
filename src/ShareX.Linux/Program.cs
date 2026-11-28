using Avalonia;
using ShareX.Linux.Core;
using ShareX.Linux.Core.Capture;
using ShareX.Linux.Core.Diagnostics;
using ShareX.Linux.Core.Ipc;
using ShareX.Linux.Services;

namespace ShareX.Linux;

public static class Program
{
    public static string[] StartupArgs { get; private set; } = [];
    private static FileStream? _instanceLock;

    [STAThread]
    public static int Main(string[] args)
    {
        StartupArgs = args;
        AppPaths.EnsureDirectories();

        if (args.Length == 0)
        {
            return StartSingleInstance(args, new IpcRequest("show"));
        }

        switch (args[0])
        {
            case "--help" or "-h":
                PrintHelp();
                return 0;
            case "--version" or "-v":
                Console.WriteLine(AppInfo.VersionLine);
                return 0;
            case "--self-test":
                return RunSelfTest(args.Contains("--json", StringComparer.Ordinal));
            case "--ocr":
                return RunOcr(args.Length > 1 ? args[1] : null);
        }

        if (!HasDisplay())
        {
            Console.Error.WriteLine("No graphical session found (DISPLAY/WAYLAND_DISPLAY is unset).");
            Console.Error.WriteLine("Use --self-test for a headless environment check.");
            return 2;
        }

        IpcRequest? request = BuildIpcRequest(args);
        return StartSingleInstance(args, request ?? new IpcRequest("show"));
    }

    private static int StartSingleInstance(string[] args, IpcRequest request)
    {
        if (SingleInstance.TryForward(AppPaths.SocketFile, request, out IpcResponse? response))
        {
            Console.WriteLine(response?.Message ?? "Forwarded to the running instance.");
            return response?.Ok == false ? 1 : 0;
        }

        if (!TryAcquireInstanceLock())
        {
            // A competing process is starting or shutting down; give it a moment to bind the socket.
            for (int attempt = 0; attempt < 60; attempt++)
            {
                Thread.Sleep(100);
                if (SingleInstance.TryForward(AppPaths.SocketFile, request, out response))
                {
                    Console.WriteLine(response?.Message ?? "Forwarded to the running instance.");
                    return response?.Ok == false ? 1 : 0;
                }
            }

            Console.Error.WriteLine("Another ShareX Linux instance is already running.");
            return 1;
        }

        try
        {
            return StartGui(args);
        }
        finally
        {
            _instanceLock?.Dispose();
            _instanceLock = null;
        }
    }

    private static bool TryAcquireInstanceLock()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.RuntimeDir);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(AppPaths.RuntimeDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            string path = Path.Combine(AppPaths.RuntimeDir, "sharex-linux.lock");
            _instanceLock = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _instanceLock?.Dispose();
            _instanceLock = null;
            return false;
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    private static int StartGui(string[] args)
    {
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ShareX Linux could not start: " + ex.Message);
            return 1;
        }
    }

    private static int RunSelfTest(bool json)
    {
        SelfTestReport report = SelfTest.RunAsync(new SelfTestContext
        {
            PortalCheck = cancellationToken => PortalScreenshotBackend.IsAvailableAsync(cancellationToken),
            EditorCheck = () => typeof(ShareX.ImageEditor.Presentation.Views.EditorWindow).Assembly.GetName().Name == "ShareX.ImageEditor",
            OcrCheck = () => OcrService.ModelsAvailable,
            AppImagePath = Environment.GetEnvironmentVariable("APPIMAGE"),
        }).GetAwaiter().GetResult();

        Console.WriteLine(json ? report.ToJson() : report.ToText());
        return report.HasFailure ? 1 : 0;
    }

    private static int RunOcr(string? argument)
    {
        string? path = ArgumentPath.ToLocalPath(argument);
        if (path is null || !File.Exists(path))
        {
            Console.Error.WriteLine("Usage: sharex-linux --ocr <image>");
            return 2;
        }

        try
        {
            string text = OcrService.RecognizeAsync(path).GetAwaiter().GetResult();
            Console.WriteLine(text);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("OCR failed: " + ex.Message);
            return 1;
        }
    }

    private static bool HasDisplay() =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) ||
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

    private static IpcRequest? BuildIpcRequest(string[] args)
    {
        if (args[0] == "--show")
        {
            return new IpcRequest("show");
        }

        if (args[0] == "--capture")
        {
            string mode = args.Length > 1 ? args[1] : "region";
            if (mode is "region" or "fullscreen" or "window")
            {
                return new IpcRequest("capture", mode);
            }
        }

        string? imagePath = args.Length == 1 ? ArgumentPath.ToLocalPath(args[0]) : null;
        if (imagePath is not null && File.Exists(imagePath) && IsImage(imagePath))
        {
            return new IpcRequest("open", Path: Path.GetFullPath(imagePath));
        }

        return null;
    }

    private static bool IsImage(string path)
    {
        string extension = Path.GetExtension(path);
        return extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".ico";
    }

    private static void PrintHelp()
    {
        Console.WriteLine(AppInfo.VersionLine);
        Console.WriteLine();
        Console.WriteLine("Usage: sharex-linux [options] [image]");
        Console.WriteLine();
        Console.WriteLine("  --capture <region|window|fullscreen>  Capture now (opens the running window if any)");
        Console.WriteLine("  --show                                Show the running window");
        Console.WriteLine("  --self-test [--json]                   Run environment checks without a display");
        Console.WriteLine("  --ocr <image>                         Print the text recognized in an image");
        Console.WriteLine("  --version                              Print the version");
        Console.WriteLine("  --help                                 Print this help");
        Console.WriteLine();
        Console.WriteLine("Global shortcuts: install GNOME custom shortcuts from the Settings page.");
        Console.WriteLine($"Configuration: {AppPaths.ConfigFile}");
    }
}
