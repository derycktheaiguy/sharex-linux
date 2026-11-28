using ShareX.Linux.Core;
using ShareX.OCR;
using SkiaSharp;

namespace ShareX.Linux.Services;

/// <summary>Offline OCR using the official ShareX PaddleOCR PP-OCRv6 models and the CPU ONNX runtime.</summary>
public static class OcrService
{
    private static readonly object Gate = new();
    private static PaddleOCREngine? _engine;

    public static string ModelsFolder =>
        Environment.GetEnvironmentVariable("SHAREX_OCR_MODELS") is { Length: > 0 } custom
            ? custom
            : Path.Combine(AppContext.BaseDirectory, "Models");

    private static readonly string[] DetectionModels = ["PP-OCRv6_medium_det", "PP-OCRv6_small_det", "PP-OCRv6_tiny_det"];
    private static readonly string[] RecognitionModels = ["PP-OCRv6_medium_rec", "PP-OCRv6_small_rec", "PP-OCRv6_tiny_rec"];
    public static bool ModelsAvailable =>
        DetectionModels.Any(HasModel) && RecognitionModels.Any(HasModel);

    public static async Task<string> RecognizeAsync(string imagePath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(imagePath))
        {
            throw new FileNotFoundException("The image to read does not exist.", imagePath);
        }

        if (!ModelsAvailable)
        {
            throw new InvalidOperationException("OCR models are missing. Reinstall the AppImage or set SHAREX_OCR_MODELS.");
        }

        return await Task.Run(() =>
        {
            ValidateImageSize(imagePath);
            using SKBitmap? bitmap = SKBitmap.Decode(imagePath);
            if (bitmap is null)
            {
                throw new InvalidDataException("The image could not be decoded for OCR.");
            }

            lock (Gate)
            {
                try
                {
                    _engine ??= new PaddleOCREngine(ModelsFolder);
                    return _engine.Recognize(bitmap).GetText();
                }
                catch
                {
                    _engine?.Dispose();
                    _engine = null;
                    throw;
                }
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    private static bool HasModel(string name)
    {
        foreach (string folderName in (string[])[name, name + "_onnx"])
        {
            string folder = Path.Combine(ModelsFolder, folderName);
            if (File.Exists(Path.Combine(folder, "inference.onnx")) &&
                File.Exists(Path.Combine(folder, "inference.yml")))
            {
                return true;
            }
        }

        return false;
    }

    private static void ValidateImageSize(string imagePath)
    {
        using FileStream stream = File.OpenRead(imagePath);
        using SKCodec? codec = SKCodec.Create(stream);
        if (codec is null)
        {
            throw new InvalidDataException("The image format is not supported for OCR.");
        }

        if (!OcrLimits.IsWithinPixelBudget(codec.Info.Width, codec.Info.Height))
        {
            throw new InvalidDataException("The image is too large for OCR (maximum 40 megapixels).");
        }
    }
}
