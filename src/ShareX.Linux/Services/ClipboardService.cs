using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ShareX.ImageEditor.Integration;
using ShareX.Linux.Core.Capture;
using SkiaSharp;

namespace ShareX.Linux.Services;

/// <summary>
/// Avalonia clipboard with a wl-copy/xclip fallback. The editor's IClipboardService is
/// synchronous, so SetImage snapshots the pixels before handing them to the dispatcher.
/// </summary>
public sealed class ClipboardService : IClipboardService
{
    private readonly Func<TopLevel?> _topLevel;
    private byte[]? _lastPng;

    public ClipboardService(Func<TopLevel?> topLevel)
    {
        _topLevel = topLevel;
    }

    public void SetImage(SKBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        byte[] png = ImageUtil.EncodePng(bitmap);
        _lastPng = png;
        Dispatcher.UIThread.Post(() => _ = SetPngAsync(png));
    }

    public async Task SetImageAsync(SKBitmap bitmap)
    {
        byte[] png = ImageUtil.EncodePng(bitmap);
        _lastPng = png;
        await SetPngAsync(png).ConfigureAwait(true);
    }

    public Task SetTextAsync(string text) => SetTextCoreAsync(text, throwOnFailure: false);

    public Task SetTextOrThrowAsync(string text) => SetTextCoreAsync(text, throwOnFailure: true);

    private async Task SetTextCoreAsync(string text, bool throwOnFailure)
    {
        try
        {
            IClipboard? clipboard = _topLevel()?.Clipboard;
            if (clipboard is null)
            {
                throw new InvalidOperationException("No clipboard.");
            }

            var transfer = new DataTransfer();
            transfer.Add(DataTransferItem.CreateText(text));
            await clipboard.SetDataAsync(transfer).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or PlatformNotSupportedException)
        {
            bool copied = await TryExternalTextAsync(text).ConfigureAwait(true);
            if (!copied && throwOnFailure)
            {
                throw new InvalidOperationException("The clipboard is unavailable.", ex);
            }
        }
    }

    public SKBitmap? GetImage()
    {
        // The editor calls this synchronously on the UI thread; return the last image we placed.
        return _lastPng is null ? null : SKBitmap.Decode(_lastPng);
    }

    private async Task SetPngAsync(byte[] png)
    {
        try
        {
            IClipboard? clipboard = _topLevel()?.Clipboard;
            if (clipboard is null)
            {
                throw new InvalidOperationException("No clipboard.");
            }

            using var stream = new MemoryStream(png, writable: false);
            var bitmap = new Bitmap(stream);
            var transfer = new DataTransfer();
            transfer.Add(DataTransferItem.Create(DataFormat.Bitmap, bitmap));
            await clipboard.SetDataAsync(transfer).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or PlatformNotSupportedException or ArgumentException)
        {
            if (!await TryExternalPngAsync(png).ConfigureAwait(true))
            {
                AppLog.Error("Clipboard image could not be set", ex);
            }
        }
    }

    private static async Task<bool> TryExternalPngAsync(byte[] png)
    {
        string? tool = ExternalToolCaptureBackend.FindOnPath("wl-copy");
        if (tool is not null)
        {
            return await RunWithInputAsync(tool, ["--type", "image/png"], png).ConfigureAwait(false);
        }

        tool = ExternalToolCaptureBackend.FindOnPath("xclip");
        return tool is not null &&
               await RunWithInputAsync(tool, ["-selection", "clipboard", "-t", "image/png", "-i"], png).ConfigureAwait(false);
    }

    private static async Task<bool> TryExternalTextAsync(string text)
    {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(text);
        string? tool = ExternalToolCaptureBackend.FindOnPath("wl-copy");
        if (tool is not null)
        {
            return await RunWithInputAsync(tool, [], bytes).ConfigureAwait(false);
        }

        tool = ExternalToolCaptureBackend.FindOnPath("xclip");
        return tool is not null &&
               await RunWithInputAsync(tool, ["-selection", "clipboard", "-i"], bytes).ConfigureAwait(false);
    }

    private static async Task<bool> RunWithInputAsync(string file, IReadOnlyList<string> arguments, byte[] input)
    {
        try
        {
            var start = new ProcessStartInfo(file)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            };
            foreach (string argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            using var process = Process.Start(start);
            if (process is null)
            {
                return false;
            }

            await process.StandardInput.BaseStream.WriteAsync(input).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync().ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return false;
        }
    }
}
