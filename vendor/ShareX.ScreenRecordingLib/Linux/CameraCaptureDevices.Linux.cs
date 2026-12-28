// ShareX Linux: Video4Linux device list in place of Media Foundation. GPL-3.0-or-later.
namespace ShareX.ScreenRecordingLib;

/// <summary>A camera. Id is a persistent /dev/v4l/by-id link when udev provides one, otherwise /dev/videoN.</summary>
public sealed record CameraCaptureDevice(string Id, string Name);

public static class CameraCaptureDevices
{
    public static IReadOnlyList<CameraCaptureDevice> GetCameras() => GetCameras("/sys/class/video4linux", "/dev");

    /// <summary>Reads sysfs only. Device nodes are not opened, so cameras stay off.</summary>
    internal static IReadOnlyList<CameraCaptureDevice> GetCameras(string sysfs, string dev)
    {
        if (!Directory.Exists(sysfs)) return [];
        Dictionary<string, string> links = [];
        string byId = Path.Combine(dev, "v4l/by-id");
        if (Directory.Exists(byId))
        {
            foreach (string link in Directory.EnumerateFileSystemEntries(byId).Order(StringComparer.Ordinal))
                if (File.ResolveLinkTarget(link, true)?.FullName is string target) links.TryAdd(target, link);
        }
        List<(int Number, CameraCaptureDevice Device)> cameras = [];
        foreach (string entry in Directory.EnumerateFileSystemEntries(sysfs))
        {
            string node = Path.GetFileName(entry);
            if (!node.StartsWith("video", StringComparison.Ordinal) || !int.TryParse(node.AsSpan(5), out int number)) continue;
            // UVC cameras also expose a metadata node, which has a nonzero index.
            if (Read(Path.Combine(entry, "index")) is string index && index != "0") continue;
            string path = Path.Combine(dev, node);
            cameras.Add((number, new(links.GetValueOrDefault(path, path), Read(Path.Combine(entry, "name")) ?? node)));
        }
        return cameras.OrderBy(camera => camera.Number).Select(camera => camera.Device).ToArray();
    }

    private static string? Read(string path)
    {
        try { return File.ReadAllText(path).Trim() is { Length: > 0 } text ? text : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}

public enum CameraOverlayPosition { TopLeft, TopRight, BottomLeft, BottomRight }
public enum CameraOverlayShape { Rectangle, Circle }
public enum CameraCaptureResolution { Size640x480, Size1280x720, Size1920x1080 }

/// <summary>The requested camera mode. The V4L2 driver can deliver the closest mode it supports instead.</summary>
public sealed record CameraCaptureInfo(string Name, int Width, int Height, double FramesPerSecond, string PixelFormat);
