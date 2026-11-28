namespace ShareX.Linux.Core;

/// <summary>Resource limits shared by the OCR entry points.</summary>
public static class OcrLimits
{
    public const long MaxPixels = 40_000_000;
    public const int MaxDimension = 20_000;

    public static bool IsWithinPixelBudget(long width, long height) =>
        width > 0 && height > 0 &&
        width <= MaxDimension && height <= MaxDimension &&
        width * height <= MaxPixels;
}
