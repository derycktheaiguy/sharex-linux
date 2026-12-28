using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using ShareX.ScreenRecordingLib;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace ShareX.ScreenRecording.Tests;

/// <summary>Skips unless run-isolated.sh started the test, so the real desktop can never be recorded.</summary>
public sealed class IsolatedFactAttribute : FactAttribute
{
    public IsolatedFactAttribute()
    {
        string? display = Environment.GetEnvironmentVariable("SHAREX_TEST_DISPLAY");
        if (string.IsNullOrEmpty(display) || display != Environment.GetEnvironmentVariable("DISPLAY") ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            Skip = "Needs the private display from run-isolated.sh.";
    }
}

/// <summary>A solid X11 window on the private display.</summary>
internal sealed class ColorWindow : IDisposable
{
    private readonly nint display = XOpenDisplay(Environment.GetEnvironmentVariable("SHAREX_TEST_DISPLAY")!);
    public nint Id { get; }

    /// <param name="managed">Let the window manager decorate and place the window.</param>
    public ColorWindow(Rectangle bounds, uint color, bool managed = false)
    {
        nint root = XDefaultRootWindow(display);
        Id = XCreateSimpleWindow(display, root, bounds.X, bounds.Y, (uint)bounds.Width, (uint)bounds.Height, 0, 0, color);
        if (!managed)
        {
            // XSetWindowAttributes.override_redirect is at offset 88 on LP64.
            nint attributes = Marshal.AllocHGlobal(112);
            Marshal.Copy(new byte[112], 0, attributes, 112);
            Marshal.WriteInt32(attributes, 88, 1);
            XChangeWindowAttributes(display, Id, 1 << 9, attributes);
            Marshal.FreeHGlobal(attributes);
        }
        XMapWindow(display, Id);
        XSync(display, 0);
        Thread.Sleep(managed ? 500 : 100);
    }

    public void SetColor(uint color) { XSetWindowBackground(display, Id, color); XClearWindow(display, Id); XSync(display, 0); }
    public void MovePointer(int x, int y) { XWarpPointer(display, 0, XDefaultRootWindow(display), 0, 0, 0, 0, x, y); XSync(display, 0); }
    public void Close() { XDestroyWindow(display, Id); XSync(display, 0); }
    public void Dispose() => XCloseDisplay(display);

    private const string Lib = "libX11.so.6";
    [DllImport(Lib)] private static extern nint XOpenDisplay(string name);
    [DllImport(Lib)] private static extern int XCloseDisplay(nint d);
    [DllImport(Lib)] private static extern nint XDefaultRootWindow(nint d);
    [DllImport(Lib)] private static extern nint XCreateSimpleWindow(nint d, nint parent, int x, int y, uint w, uint h, uint border, nuint borderColor, nuint background);
    [DllImport(Lib)] private static extern int XChangeWindowAttributes(nint d, nint w, nuint mask, nint attributes);
    [DllImport(Lib)] private static extern int XSetWindowBackground(nint d, nint w, nuint color);
    [DllImport(Lib)] private static extern int XClearWindow(nint d, nint w);
    [DllImport(Lib)] private static extern int XMapWindow(nint d, nint w);
    [DllImport(Lib)] private static extern int XDestroyWindow(nint d, nint w);
    [DllImport(Lib)] private static extern int XSync(nint d, int discard);
    [DllImport(Lib)] private static extern int XWarpPointer(nint d, nint from, nint to, int sx, int sy, uint sw, uint sh, int x, int y);
}

internal sealed class TestFolder : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("sharex-rec-").FullName;
    public string File(string name) => Path.Combine(Root, name);
    public string[] Entries => Directory.GetFileSystemEntries(Root).Select(entry => Path.GetFileName(entry)!).Order().ToArray();
    public void Dispose() => Directory.Delete(Root, true);
}

internal static class Media
{
    private static (byte[] Output, string Errors) Start(string tool, string[] arguments)
    {
        ProcessStartInfo info = new(ToolProcess.Require(tool, "The test")) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        using Process process = Process.Start(info)!;
        Task<string> errors = process.StandardError.ReadToEndAsync();
        using MemoryStream output = new();
        process.StandardOutput.BaseStream.CopyTo(output);
        process.WaitForExit();
        string text = errors.GetAwaiter().GetResult();
        Assert.True(process.ExitCode == 0, text);
        return (output.ToArray(), text);
    }

    public static byte[] Run(string tool, params string[] arguments) => Start(tool, arguments).Output;

    public static string Probe(string path, string stream, string entries) => Encoding.UTF8.GetString(
        Run("ffprobe", "-v", "error", "-count_packets", "-select_streams", stream, "-show_entries", entries, "-of", "csv=p=0", path)).Trim();

    public static double Duration(string path) => double.Parse(Encoding.UTF8.GetString(
        Run("ffprobe", "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", path)), CultureInfo.InvariantCulture);

    /// <summary>Average color of an area in the first frame at or after a time.</summary>
    public static Color At(string path, double seconds, Rectangle area)
    {
        byte[] rgb = Run("ffmpeg", "-v", "error", "-nostdin", "-i", path, "-ss", seconds.ToString(CultureInfo.InvariantCulture), "-frames:v", "1",
            "-vf", $"format=gbrp,crop={area.Width}:{area.Height}:{area.X}:{area.Y}:exact=1", "-f", "rawvideo", "-pix_fmt", "rgb24", "pipe:1");
        Assert.Equal(area.Width * area.Height * 3, rgb.Length);
        int Average(int channel) => (int)Enumerable.Range(0, rgb.Length / 3).Average(i => rgb[i * 3 + channel]);
        return Color.FromArgb(Average(0), Average(1), Average(2));
    }

    public static void AssertColor(uint expected, Color actual, int tolerance = 12)
    {
        Color color = Color.FromArgb((int)expected);
        Assert.True(Math.Abs(color.R - actual.R) <= tolerance && Math.Abs(color.G - actual.G) <= tolerance && Math.Abs(color.B - actual.B) <= tolerance,
            $"Expected {expected:X6}, got {actual}");
    }

    /// <summary>Mean volume in dB.</summary>
    public static double Volume(string path) => double.Parse(Regex.Match(
        Start("ffmpeg", ["-hide_banner", "-nostdin", "-i", path, "-map", "0:a", "-af", "volumedetect", "-f", "null", "-"]).Errors,
        @"mean_volume: (\S+) dB").Groups[1].Value, CultureInfo.InvariantCulture);

    /// <summary>Times in seconds at which a detection filter reports the key.</summary>
    public static double[] Times(string path, string option, string filter, string key) => Regex.Matches(
        Start("ffmpeg", ["-hide_banner", "-nostdin", "-i", path, option, filter, "-f", "null", "-"]).Errors, key + @": ?(-?[\d.]+)")
        .Select(match => double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)).ToArray();
}
