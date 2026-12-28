using ShareX.Tools;
using SkiaSharp;
using System.Text;

namespace ShareX.Tools.Tests;

public class BackgroundRemovalTests
{
    [Theory]
    [InlineData(BackgroundRemovalDevice.Auto)]
    [InlineData(BackgroundRemovalDevice.CPU)]
    public void RunsAModelOnTheCpu(BackgroundRemovalDevice device)
    {
        using TempFolder folder = new();
        using BackgroundRemovalService service = new();
        BackgroundRemovalResult result = service.RemoveBackground(HalfWhite(), Model(folder), device);
        using SKBitmap image = result.Image;
        Assert.Equal("CPU", result.ExecutionDevice);
        // The test model's mask is the image's brightness: the black half disappears and the white half stays.
        Assert.Equal(0, image.GetPixel(2, 8).Alpha);
        Assert.Equal(255, image.GetPixel(13, 8).Alpha);
    }

    [Fact]
    public void GpuExplainsItselfAndIsNotOffered()
    {
        using TempFolder folder = new();
        using BackgroundRemovalService service = new();
        Assert.Contains("Linux", Assert.Throws<NotSupportedException>(() =>
            service.RemoveBackground(HalfWhite(), Model(folder), BackgroundRemovalDevice.GPU)).Message, StringComparison.Ordinal);
        BackgroundRemoverViewModel model = new(folder.Path, new BackgroundRemoverOptions { SelectedDevice = BackgroundRemovalDevice.GPU });
        Assert.Equal(BackgroundRemovalDevice.Auto, model.SelectedDevice);
        Assert.DoesNotContain(BackgroundRemovalDevice.GPU, model.AvailableDevices);
    }

    private static SKBitmap HalfWhite()
    {
        SKBitmap bitmap = new(new SKImageInfo(16, 16, SKColorType.Bgra8888, SKAlphaType.Premul));
        using SKCanvas canvas = new(bitmap);
        canvas.Clear(SKColors.Black);
        canvas.DrawRect(8, 0, 8, 16, new SKPaint { Color = SKColors.White });
        return bitmap;
    }

    // A one-node ONNX file, ReduceMean over the channels, written as protobuf by hand so no model has to be downloaded.
    private static BackgroundRemovalModel Model(TempFolder folder)
    {
        static byte[] Bytes(int field, byte[] data) => [(byte)(field << 3 | 2), (byte)(data.Length & 127 | 128), (byte)(data.Length >> 7), .. data];
        static byte[] Text(int field, string text) => Bytes(field, Encoding.ASCII.GetBytes(text));
        static byte[] Number(int field, byte value) => [(byte)(field << 3), value];
        static byte[] Value(string name, params byte[] shape) => [.. Text(1, name), .. Bytes(2, Bytes(1,
            [.. Number(1, 1), .. Bytes(2, shape.SelectMany(size => Bytes(1, Number(1, size))).ToArray())]))];
        byte[] axes = [.. Text(1, "axes"), .. Number(8, 1), 0xA0, 0x01, 7]; // ints = [1], type = INTS
        byte[] node = [.. Text(1, "x"), .. Text(2, "y"), .. Text(4, "ReduceMean"), .. Bytes(5, axes)];
        byte[] graph = [.. Bytes(1, node), .. Text(2, "g"), .. Bytes(11, Value("x", 1, 3, 16, 16)), .. Bytes(12, Value("y", 1, 1, 16, 16))];
        byte[] model = [.. Number(1, 7), .. Bytes(7, graph), .. Bytes(8, Number(2, 13))];
        string path = folder.File("model.onnx");
        File.WriteAllBytes(path, model);
        return new BackgroundRemovalModel { FilePath = path, FileName = "model.onnx", FileSize = model.Length };
    }
}
