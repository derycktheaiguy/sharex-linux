using Avalonia;
using ShareX.Linux.Core;
using ShareX.Linux.Core.Capture;
using ShareX.Linux.Core.Diagnostics;
using ShareX.Linux.Core.Ipc;
using ShareX.Linux.Core.Models;
using ShareX.Linux.Core.Uploads;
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
            case "--hash":
                return RunHash(args.Length > 1 ? args[1] : null);
            case "--convert":
                return RunConvert(args.Length > 2 ? args[1] : null, args.Length > 2 ? args[2] : null);
            case "--resize":
                return RunResize(args.Length > 3 ? args[1] : null, args.Length > 3 ? args[2] : null,
                    args.Length > 3 ? args[3] : null);
            case "--rotate":
                return RunRotate(args.Length > 3 ? args[1] : null, args.Length > 3 ? args[2] : null,
                    args.Length > 3 ? args[3] : null);
            case "--flip":
                return RunFlip(args.Length > 3 ? args[1] : null, args.Length > 3 ? args[2] : null,
                    args.Length > 3 ? args[3] : null);
            case "--crop":
                return RunCrop(args);
            case "--thumbnail":
                return RunThumbnail(args.Length > 3 ? args[1] : null, args.Length > 3 ? args[2] : null,
                    args.Length > 3 ? args[3] : null);
            case "--color":
                return RunColor(args.Length > 3 ? args[1] : null, args.Length > 3 ? args[2] : null,
                    args.Length > 3 ? args[3] : null);
            case "--shorten":
                return RunShorten(args.Length > 1 ? args[1] : null);
            case "--combine":
                return RunCombine(args);
            case "--split":
                return RunSplit(args);
            case "--watermark":
                return RunWatermark(args);
            case "--beautify":
                return RunBeautify(args);
            case "--icon":
                return RunIcon(args);
            case "--compare":
                return RunCompare(args);
            case "--index-folder":
                return RunIndexFolder(args);
            case "--video-thumbnail":
                return RunVideoThumbnail(args);
            case "--video-convert":
                return RunVideoConvert(args);
            case "--video-trim":
                return RunVideoTrim(args);
            case "--video-gif":
                return RunVideoGif(args);
            case "--metadata":
                return RunMetadata(args.Length > 1 ? args[1] : null);
            case "--analyze":
                return RunAnalyze(args.Length > 1 ? args[1] : null);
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

    private static int RunShorten(string? url)
    {
        ConfigLoadResult loaded = new ConfigStore().Load();
        foreach (string warning in loaded.Warnings)
        {
            Console.Error.WriteLine(warning);
        }

        return ShortenCommand.RunAsync(url, loaded.Config, Console.Out, Console.Error)
            .GetAwaiter().GetResult();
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

    private static int RunHash(string? argument)
    {
        string? path = ArgumentPath.ToLocalPath(argument);
        if (path is null || !File.Exists(path))
        {
            Console.Error.WriteLine("Usage: sharex-linux --hash <file>");
            return 2;
        }

        try
        {
            ShareX.Linux.Core.Tools.FileTools.HashResult hash = ShareX.Linux.Core.Tools.FileTools.ComputeHashes(path);
            Console.WriteLine($"SHA-256: {hash.Sha256}");
            Console.WriteLine($"SHA-1:   {hash.Sha1}");
            Console.WriteLine($"MD5:     {hash.Md5}");
            Console.WriteLine($"Size:    {hash.SizeBytes} bytes");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Hash failed: " + ex.Message);
            return 1;
        }
    }

    private static int RunConvert(string? source, string? destination)
    {
        string? input = ArgumentPath.ToLocalPath(source);
        string? output = ArgumentPath.ToLocalPath(destination);
        if (input is null || output is null || !File.Exists(input))
        {
            Console.Error.WriteLine("Usage: sharex-linux --convert <input> <output>");
            return 2;
        }

        try
        {
            ShareX.Linux.Core.Tools.FileTools.ConvertImage(input, output);
            Console.WriteLine("Converted to " + output);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Convert failed: " + ex.Message);
            return 1;
        }
    }

    private static int RunResize(string? source, string? dimensions, string? destination)
    {
        string? input = ArgumentPath.ToLocalPath(source);
        string? output = ArgumentPath.ToLocalPath(destination);
        string? size = dimensions;
        if (input is null || output is null || size is null || !File.Exists(input))
        {
            Console.Error.WriteLine("Usage: sharex-linux --resize <input> <width>x<height> <output>");
            return 2;
        }

        string[] parts = size.Split('x', StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || !int.TryParse(parts[0], out int width) || !int.TryParse(parts[1], out int height))
        {
            Console.Error.WriteLine("Dimensions must look like 1280x720.");
            return 2;
        }

        try
        {
            ShareX.Linux.Core.Tools.FileTools.ResizeImage(input, output, width, height);
            Console.WriteLine($"Resized to {width}x{height} at {output}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Resize failed: " + ex.Message);
            return 1;
        }
    }

    private static int RunRotate(string? source, string? degrees, string? destination)
    {
        string? input = ArgumentPath.ToLocalPath(source);
        string? output = ArgumentPath.ToLocalPath(destination);
        if (input is null || output is null || !File.Exists(input) || !int.TryParse(degrees, out int angle))
        {
            Console.Error.WriteLine("Usage: sharex-linux --rotate <input> <90|180|270> <output>");
            return 2;
        }

        return RunTool("Rotate", () => ShareX.Linux.Core.Tools.FileTools.RotateImage(input, output, angle));
    }

    private static int RunFlip(string? source, string? direction, string? destination)
    {
        string? input = ArgumentPath.ToLocalPath(source);
        string? output = ArgumentPath.ToLocalPath(destination);
        if (input is null || output is null || !File.Exists(input) || direction is not ("horizontal" or "vertical"))
        {
            Console.Error.WriteLine("Usage: sharex-linux --flip <input> <horizontal|vertical> <output>");
            return 2;
        }

        return RunTool("Flip", () => ShareX.Linux.Core.Tools.FileTools.FlipImage(input, output, direction == "horizontal"));
    }

    private static int RunCrop(string[] args)
    {
        string? input = args.Length > 5 ? ArgumentPath.ToLocalPath(args[1]) : null;
        string? output = args.Length > 5 ? ArgumentPath.ToLocalPath(args[5]) : null;
        if (input is null || output is null || !File.Exists(input) ||
            !int.TryParse(args[2], out int x) || !int.TryParse(args[3], out int y) ||
            !int.TryParse(args[4].Split('x')[0], out int width) ||
            !int.TryParse(args[4].Split('x').ElementAtOrDefault(1), out int height))
        {
            Console.Error.WriteLine("Usage: sharex-linux --crop <input> <x> <y> <WxH> <output>");
            return 2;
        }

        return RunTool("Crop", () => ShareX.Linux.Core.Tools.FileTools.CropImage(input, output, x, y, width, height));
    }

    private static int RunThumbnail(string? source, string? maxDimension, string? destination)
    {
        string? input = ArgumentPath.ToLocalPath(source);
        string? output = ArgumentPath.ToLocalPath(destination);
        if (input is null || output is null || !File.Exists(input) || !int.TryParse(maxDimension, out int max))
        {
            Console.Error.WriteLine("Usage: sharex-linux --thumbnail <input> <maxDimension> <output>");
            return 2;
        }

        return RunTool("Thumbnail", () => ShareX.Linux.Core.Tools.FileTools.ThumbnailImage(input, output, max));
    }

    private static int RunColor(string? imagePath, string? xText, string? yText)
    {
        string? input = ArgumentPath.ToLocalPath(imagePath);
        if (input is null || !File.Exists(input) || !int.TryParse(xText, out int x) || !int.TryParse(yText, out int y))
        {
            Console.Error.WriteLine("Usage: sharex-linux --color <image> <x> <y>");
            return 2;
        }

        try
        {
            ShareX.Linux.Core.Tools.ColorTools.ColorSample sample = ShareX.Linux.Core.Tools.ColorTools.SampleFile(input, x, y);
            Console.WriteLine($"{sample.Hex}  (R={sample.R} G={sample.G} B={sample.B} A={sample.A})");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Color sample failed: " + ex.Message);
            return 1;
        }
    }

    private static int RunCombine(string[] args)
    {
        // --combine <horizontal|vertical> <output> <input1> <input2> [...]
        if (args.Length < 5 || args[1] is not ("horizontal" or "vertical"))
        {
            Console.Error.WriteLine("Usage: sharex-linux --combine <horizontal|vertical> <output> <input1> <input2> [...]");
            return 2;
        }

        string? output = ArgumentPath.ToLocalPath(args[2]);
        var inputs = new List<string>();
        for (int i = 3; i < args.Length; i++)
        {
            string? path = ArgumentPath.ToLocalPath(args[i]);
            if (path is null || !File.Exists(path))
            {
                Console.Error.WriteLine("Input image not found: " + args[i]);
                return 2;
            }
            inputs.Add(path);
        }

        if (output is null)
        {
            Console.Error.WriteLine("Output path is required.");
            return 2;
        }

        return RunTool("Combine", () =>
            ShareX.Linux.Core.Tools.FileTools.CombineImages(inputs, output, vertical: args[1] == "vertical"));
    }

    private static int RunSplit(string[] args)
    {
        // --split <input> <rows>x<columns> <output>
        if (args.Length < 4)
        {
            Console.Error.WriteLine("Usage: sharex-linux --split <input> <rows>x<columns> <output>");
            return 2;
        }

        string? input = ArgumentPath.ToLocalPath(args[1]);
        string? output = ArgumentPath.ToLocalPath(args[3]);
        string[] parts = args[2].Split('x');
        if (input is null || output is null || !File.Exists(input) ||
            parts.Length != 2 || !int.TryParse(parts[0], out int rows) || !int.TryParse(parts[1], out int columns))
        {
            Console.Error.WriteLine("Usage: sharex-linux --split <input> <rows>x<columns> <output>");
            return 2;
        }

        return RunTool("Split", () =>
        {
            IReadOnlyList<string> tiles = ShareX.Linux.Core.Tools.FileTools.SplitImage(input, output, rows, columns);
            Console.WriteLine($"Wrote {tiles.Count} tiles.");
        });
    }

    private static int RunWatermark(string[] args)
    {
        // --watermark <input> <output> <text> [position] [opacity]
        if (args.Length < 4)
        {
            Console.Error.WriteLine("Usage: sharex-linux --watermark <input> <output> <text> [position] [opacity]");
            return 2;
        }

        string? input = ArgumentPath.ToLocalPath(args[1]);
        string? output = ArgumentPath.ToLocalPath(args[2]);
        string text = args[3];
        string position = args.Length > 4 ? args[4] : "bottom-right";
        float opacity = args.Length > 5 && float.TryParse(args[5], System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out float parsed) ? parsed : 0.6f;
        if (input is null || output is null || !File.Exists(input))
        {
            Console.Error.WriteLine("Usage: sharex-linux --watermark <input> <output> <text> [position] [opacity]");
            return 2;
        }

        return RunTool("Watermark", () =>
            ShareX.Linux.Core.Tools.FileTools.WatermarkImage(input, output, text, position, opacity));
    }

    private static int RunBeautify(string[] args)
    {
        // --beautify <input> <output> [padding]
        if (args.Length < 3)
        {
            Console.Error.WriteLine("Usage: sharex-linux --beautify <input> <output> [padding]");
            return 2;
        }

        string? input = ArgumentPath.ToLocalPath(args[1]);
        string? output = ArgumentPath.ToLocalPath(args[2]);
        int padding = 24;
        if (args.Length > 3 && (!int.TryParse(args[3], out padding) || padding < 0 || padding > 1000))
        {
            Console.Error.WriteLine("Padding must be between 0 and 1000.");
            return 2;
        }

        if (input is null || output is null || !File.Exists(input))
        {
            Console.Error.WriteLine("Usage: sharex-linux --beautify <input> <output> [padding]");
            return 2;
        }

        return RunTool("Beautify", () =>
            ShareX.Linux.Core.Tools.FileTools.BeautifyImage(input, output, padding));
    }

    private static int RunIcon(string[] args)
    {
        // --icon <input> <output.ico>
        if (args.Length < 3)
        {
            Console.Error.WriteLine("Usage: sharex-linux --icon <input> <output.ico>");
            return 2;
        }

        string? input = ArgumentPath.ToLocalPath(args[1]);
        string? output = ArgumentPath.ToLocalPath(args[2]);
        if (input is null || output is null || !File.Exists(input))
        {
            Console.Error.WriteLine("Usage: sharex-linux --icon <input> <output.ico>");
            return 2;
        }

        return RunTool("Icon", () =>
        {
            IReadOnlyList<int> sizes = ShareX.Linux.Core.Tools.FileTools.ConvertToIcon(input, output);
            Console.WriteLine($"Icon with {sizes.Count} sizes written to {output}.");
        });
    }

    private static int RunCompare(string[] args)
    {
        // --compare <first> <second> [diff-output]
        if (args.Length < 3)
        {
            Console.Error.WriteLine("Usage: sharex-linux --compare <first> <second> [diff-output]");
            return 2;
        }

        string? first = ArgumentPath.ToLocalPath(args[1]);
        string? second = ArgumentPath.ToLocalPath(args[2]);
        string? diff = args.Length > 3 ? ArgumentPath.ToLocalPath(args[3]) : null;
        if (first is null || second is null || !File.Exists(first) || !File.Exists(second))
        {
            Console.Error.WriteLine("Usage: sharex-linux --compare <first> <second> [diff-output]");
            return 2;
        }

        return RunTool("Compare", () =>
        {
            ShareX.Linux.Core.Tools.FileTools.ImageCompareResult result =
                ShareX.Linux.Core.Tools.FileTools.CompareImages(first, second, diff);
            Console.WriteLine($"{result.DiffPixels} of {result.TotalPixels} pixels differ ({result.DiffPercent:0.##}%)");
        });
    }

    private static int RunIndexFolder(string[] args)
    {
        // --index-folder <folder> <output.html>
        if (args.Length < 3)
        {
            Console.Error.WriteLine("Usage: sharex-linux --index-folder <folder> <output.html>");
            return 2;
        }

        string? folder = ArgumentPath.ToLocalPath(args[1]);
        string? output = ArgumentPath.ToLocalPath(args[2]);
        if (folder is null || output is null || !Directory.Exists(folder))
        {
            Console.Error.WriteLine("Usage: sharex-linux --index-folder <folder> <output.html>");
            return 2;
        }

        return RunTool("Index folder", () =>
        {
            int count = ShareX.Linux.Core.Tools.FileTools.BuildIndexHtml(folder, output);
            Console.WriteLine($"Index with {count} images written to {output}.");
        });
    }

    private static int RunVideoThumbnail(string[] args)
    {
        // --video-thumbnail <video> <output.png> [seconds]
        if (args.Length < 3)
        {
            Console.Error.WriteLine("Usage: sharex-linux --video-thumbnail <video> <output.png> [seconds]");
            return 2;
        }

        string? input = ArgumentPath.ToLocalPath(args[1]);
        string? output = ArgumentPath.ToLocalPath(args[2]);
        if (input is null || output is null || !File.Exists(input))
        {
            Console.Error.WriteLine("Usage: sharex-linux --video-thumbnail <video> <output.png> [seconds]");
            return 2;
        }

        double at = 0;
        if (args.Length > 3 && (!double.TryParse(args[3], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out at) || at < 0))
        {
            Console.Error.WriteLine("Seconds must be a non-negative number.");
            return 2;
        }

        return RunTool("Video thumbnail", () =>
            ShareX.Linux.Core.Tools.VideoTools.ExtractThumbnail(input, output, args.Length > 3 ? at : null));
    }

    private static int RunVideoConvert(string[] args)
    {
        if (args.Length < 3)
        {
            Console.Error.WriteLine("Usage: sharex-linux --video-convert <input> <output>");
            return 2;
        }

        string? input = ArgumentPath.ToLocalPath(args[1]);
        string? output = ArgumentPath.ToLocalPath(args[2]);
        if (input is null || output is null || !File.Exists(input))
        {
            Console.Error.WriteLine("Usage: sharex-linux --video-convert <input> <output>");
            return 2;
        }

        return RunTool("Video convert", () => ShareX.Linux.Core.Tools.VideoTools.ConvertVideo(input, output));
    }

    private static int RunVideoTrim(string[] args)
    {
        // --video-trim <input> <start> <duration> <output>
        if (args.Length < 5)
        {
            Console.Error.WriteLine("Usage: sharex-linux --video-trim <input> <start> <duration> <output>");
            return 2;
        }

        string? input = ArgumentPath.ToLocalPath(args[1]);
        string? output = ArgumentPath.ToLocalPath(args[4]);
        if (input is null || output is null || !File.Exists(input) ||
            !double.TryParse(args[2], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double start) ||
            !double.TryParse(args[3], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double duration) ||
            start < 0 || duration <= 0)
        {
            Console.Error.WriteLine("Usage: sharex-linux --video-trim <input> <start> <duration> <output>");
            return 2;
        }

        return RunTool("Video trim", () => ShareX.Linux.Core.Tools.VideoTools.TrimVideo(input, output, start, duration));
    }

    private static int RunVideoGif(string[] args)
    {
        // --video-gif <input> <output.gif> [fps] [width]
        if (args.Length < 3)
        {
            Console.Error.WriteLine("Usage: sharex-linux --video-gif <input> <output.gif> [fps] [width]");
            return 2;
        }

        string? input = ArgumentPath.ToLocalPath(args[1]);
        string? output = ArgumentPath.ToLocalPath(args[2]);
        int fps = 10;
        int width = 480;
        if (args.Length > 3 && (!int.TryParse(args[3], out fps) || fps < 1 || fps > 50))
        {
            Console.Error.WriteLine("GIF fps must be between 1 and 50.");
            return 2;
        }

        if (args.Length > 4 && (!int.TryParse(args[4], out width) || width < 16 || width > 4000))
        {
            Console.Error.WriteLine("GIF width must be between 16 and 4000.");
            return 2;
        }

        if (input is null || output is null || !File.Exists(input))
        {
            Console.Error.WriteLine("Usage: sharex-linux --video-gif <input> <output.gif> [fps] [width]");
            return 2;
        }

        return RunTool("Video GIF", () => ShareX.Linux.Core.Tools.VideoTools.CreateGif(input, output, fps, width));
    }

    private static int RunMetadata(string? imagePath)
    {
        string? input = ArgumentPath.ToLocalPath(imagePath);
        if (input is null || !File.Exists(input))
        {
            Console.Error.WriteLine("Usage: sharex-linux --metadata <image>");
            return 2;
        }

        try
        {
            ShareX.Linux.Core.Tools.FileTools.ImageMetadata meta =
                ShareX.Linux.Core.Tools.FileTools.ReadMetadata(input);
            Console.WriteLine($"Width:    {meta.Width}");
            Console.WriteLine($"Height:   {meta.Height}");
            Console.WriteLine($"Format:   {meta.Format}");
            Console.WriteLine($"Color:    {meta.ColorType}");
            Console.WriteLine($"Alpha:    {(meta.HasAlpha ? "yes" : "no")}");
            Console.WriteLine($"Size:     {meta.SizeBytes} bytes");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Metadata failed: " + ex.Message);
            return 1;
        }
    }

    private static int RunAnalyze(string? imagePath)
    {
        string? input = ArgumentPath.ToLocalPath(imagePath);
        if (input is null || !File.Exists(input))
        {
            Console.Error.WriteLine("Usage: sharex-linux --analyze <image>");
            return 2;
        }

        try
        {
            ShareX.Linux.Core.Tools.FileTools.ImageAnalysis analysis =
                ShareX.Linux.Core.Tools.FileTools.AnalyzeImage(input);
            Console.WriteLine($"Dimensions: {analysis.Width}x{analysis.Height} ({analysis.TotalPixels} px)");
            Console.WriteLine($"Average:    {analysis.AverageHex}  luma {analysis.AverageLuma:0.##} (min {analysis.MinLuma:0.##}, max {analysis.MaxLuma:0.##})");
            Console.WriteLine($"Transparent: {analysis.TransparentPixels} px");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Analyze failed: " + ex.Message);
            return 1;
        }
    }

    private static int RunTool(string name, Action action)
    {
        try
        {
            action();
            Console.WriteLine(name + " complete.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(name + " failed: " + ex.Message);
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
        Console.WriteLine("  --hash <file>                          Print SHA-256, SHA-1 and MD5 of a file");
        Console.WriteLine("  --convert <input> <output>             Convert an image (png/jpg/webp by extension)");
        Console.WriteLine("  --resize <input> <WxH> <output>        Resize an image to the given pixel size");
        Console.WriteLine("  --rotate <input> <90|180|270> <output> Rotate an image clockwise");
        Console.WriteLine("  --flip <input> <horizontal|vertical> <output>  Flip an image");
        Console.WriteLine("  --crop <input> <x> <y> <WxH> <output> Crop an image to a rectangle");
        Console.WriteLine("  --thumbnail <input> <max> <output>    Scale an image to fit a square bound");
        Console.WriteLine("  --color <image> <x> <y>                Print the hex color at a pixel");
        Console.WriteLine("  --shorten <url>                       Shorten a URL using configured settings (headless)");
        Console.WriteLine("  --combine <horizontal|vertical> <output> <in1> <in2> [...]  Join images");
        Console.WriteLine("  --split <input> <rows>x<columns> <output>  Split an image into a grid");
        Console.WriteLine("  --watermark <input> <output> <text> [position] [opacity]  Add a text watermark");
        Console.WriteLine("  --beautify <input> <output> [padding]  Add a padding background and rounded corners");
        Console.WriteLine("  --icon <input> <output.ico>            Convert an image to a multi-size icon");
        Console.WriteLine("  --compare <first> <second> [diff]      Compare two images and optionally write a diff");
        Console.WriteLine("  --index-folder <folder> <output.html>  Build an HTML index of images in a folder");
        Console.WriteLine("  --video-thumbnail <video> <out.png> [seconds]  Extract one frame as an image");
        Console.WriteLine("  --video-convert <input> <output>       Convert a video with ffmpeg");
        Console.WriteLine("  --video-trim <input> <start> <duration> <output>  Trim a video with ffmpeg");
        Console.WriteLine("  --video-gif <input> <output.gif> [fps] [width]  Turn a video into an animated GIF");
        Console.WriteLine("  --metadata <image>                     Print image dimensions, format and size");
        Console.WriteLine("  --analyze <image>                      Print brightness and transparency statistics");
        Console.WriteLine("  --version                              Print the version");
        Console.WriteLine("  --help                                 Print this help");
        Console.WriteLine();
        Console.WriteLine("Global shortcuts: install GNOME custom shortcuts from the Settings page.");
        Console.WriteLine($"Configuration: {AppPaths.ConfigFile}");
    }
}
