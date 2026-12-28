using System.Drawing;
using ShareX.ScreenRecordingLib;

namespace ShareX.ScreenRecording.Tests;

public class UnitTests
{
    private const string Dump = """
        [ { "id": 40, "info": { "props": { "media.class": "Audio/Sink", "node.name": "alsa_output.a", "node.description": "Speakers" } } },
          { "id": 41, "info": { "props": { "media.class": "Audio/Source", "node.name": "alsa_input.b", "node.description": "Headset" } } },
          { "id": 42, "info": { "props": { "media.class": "Stream/Output/Audio", "node.name": "player" } } },
          { "id": 43, "info": null },
          { "id": 44, "metadata": [ { "key": "default.audio.sink", "value": { "name": "alsa_output.a" } },
            { "key": "default.audio.source", "value": { "name": "gone" } } ] } ]
        """;

    [Fact]
    public void AudioDevicesComeFromPipeWire()
    {
        Assert.Equal([new AudioCaptureDevice("alsa_output.a", "Speakers")], AudioCaptureDevices.Parse(Dump, "Audio/Sink"));
        Assert.Equal([new AudioCaptureDevice("alsa_input.b", "Headset")], AudioCaptureDevices.Parse(Dump, "Audio/Source"));
        Assert.Equal("Speakers", AudioCaptureDevices.ParseDefault(Dump, "Audio/Sink", "default.audio.sink")?.Name);
        Assert.Null(AudioCaptureDevices.ParseDefault(Dump, "Audio/Source", "default.audio.source"));
        Assert.Empty(AudioCaptureDevices.Parse("", "Audio/Sink"));
    }

    [Fact]
    public void CamerasSkipMetadataNodesAndPreferPersistentLinks()
    {
        using TestFolder folder = new();
        foreach ((string node, string index, string name) in new[] { ("video0", "0", "Webcam"), ("video1", "1", "Webcam"), ("video10", "0", "Second"), ("video2", "0", "First") })
        {
            Directory.CreateDirectory(folder.File("sys/" + node));
            File.WriteAllText(folder.File($"sys/{node}/index"), index + "\n");
            File.WriteAllText(folder.File($"sys/{node}/name"), name + "\n");
        }
        Directory.CreateDirectory(folder.File("dev/v4l/by-id"));
        File.WriteAllText(folder.File("dev/video0"), "");
        File.CreateSymbolicLink(folder.File("dev/v4l/by-id/usb-cam-index0"), "../../video0");
        IReadOnlyList<CameraCaptureDevice> cameras = CameraCaptureDevices.GetCameras(folder.File("sys"), folder.File("dev"));
        Assert.Equal(["Webcam", "First", "Second"], cameras.Select(camera => camera.Name));
        Assert.Equal(folder.File("dev/v4l/by-id/usb-cam-index0"), cameras[0].Id);
        Assert.Equal(folder.File("dev/video2"), cameras[1].Id);
    }

    [Fact]
    public void PortalStreamsMapToX11Pixels()
    {
        static (uint, IDictionary<string, object>) Stream(uint node, int x, int y, int w, int h) =>
            (node, new Dictionary<string, object> { ["position"] = (x, y), ["size"] = (w, h) });
        // A logical 1920x1080 monitor beside another, with XWayland scaled by two.
        IReadOnlyList<PortalStream> scaled = PortalScreenCast.MapStreams([Stream(7, 1280, 0, 1920, 1080)], [new(0, 0, 2560, 1440), new(2560, 0, 3840, 2160)]);
        Assert.Equal(new Rectangle(2560, 0, 3840, 2160), scaled[0].Bounds);
        Assert.Equal(new Rectangle(1280, 0, 1920, 1080), PortalScreenCast.MapStreams([Stream(7, 1280, 0, 1920, 1080)], [])[0].Bounds);
    }

    [Fact]
    public void PortalCaptureCropsOneMonitorAndCompositesSeveral()
    {
        RecordingOptions options = new() { OutputPath = "/x.mp4", Region = new(1900, 10, 100, 50), CaptureSystemAudio = false };
        PortalStream left = new(5, new(0, 0, 1920, 1080)), right = new(6, new(1920, 0, 1280, 1024));
        string both = string.Join(' ', CaptureSegment.PortalArguments(options, [left, right], options.Region, 100, 50, 9, "/fifo"));
        Assert.Contains("sink_0::xpos=0 sink_0::ypos=0 sink_1::xpos=20 sink_1::ypos=0", both);
        Assert.Contains("videocrop left=1900 top=10 right=0 bottom=1020", both);
        Assert.Contains("videocrop left=0 top=10 right=1200 bottom=964", both);
        string one = string.Join(' ', CaptureSegment.PortalArguments(options, [left, right], new(100, 10, 100, 50), 100, 50, 9, "/fifo"));
        Assert.DoesNotContain("compositor", one);
        Assert.Contains("pipewiresrc fd=9 path=5", one);
        Assert.Contains("videocrop left=100 top=10 right=1720 bottom=1020", one);
    }

    [Theory]
    [InlineData(CameraOverlayPosition.TopLeft, CameraOverlayShape.Rectangle, 10, 10, false)]
    [InlineData(CameraOverlayPosition.BottomRight, CameraOverlayShape.Circle, 230, 150, false)]
    [InlineData(CameraOverlayPosition.BottomRight, CameraOverlayShape.Rectangle, 230, 185, true)]
    public void CameraOverlayIsPlacedAndMasked(CameraOverlayPosition position, CameraOverlayShape shape, int x, int y, bool gif)
    {
        using TestFolder folder = new();
        // A red test source stands in for the camera, which is never opened here.
        RecordingOptions options = new() { OutputPath = gif ? "/x.gif" : "/x.mp4", CameraPosition = position, CameraShape = shape, CameraWidthPercent = 25, CameraMargin = 10 };
        Rectangle bounds = CaptureSegment.GetCameraBounds(options, CaptureSegment.GetCameraInfo(options, "", ""), 320, 240);
        CaptureSegment.WriteCircleMask(folder.File("mask.pgm"), bounds.Width);
        bool circle = shape == CameraOverlayShape.Circle;
        string graph = CaptureSegment.CameraGraph(options, gif ? "format=bgr0" : "scale=out_color_matrix=bt709:out_range=tv,format=yuv420p", bounds, 1, circle ? 2 : null);
        Media.Run("ffmpeg", "-v", "error", "-nostdin", "-f", "lavfi", "-i", "color=blue:s=320x240:r=30:d=1", "-f", "lavfi", "-i", "color=red:s=1280x720:r=15:d=1",
            "-i", folder.File("mask.pgm"), "-filter_complex", graph + ",format=bgr0[v]", "-map", "[v]", "-c:v", "libx264rgb", "-qp", "0", folder.File("out.mkv"));
        Color Pixel(int left, int top) => Media.At(folder.File("out.mkv"), 0.5, new(left, top, 4, 4));
        Media.AssertColor(0xFF0000, Pixel(x + 38, y + 18), 40);
        Media.AssertColor(circle ? 0x0000FFu : 0xFF0000u, Pixel(x + 2, y + 2), 40);
        Media.AssertColor(0x0000FF, Pixel(150, 110), 40);
        Media.AssertColor(0x0000FF, Pixel(x - 6, y + 18), 40);
    }
}
