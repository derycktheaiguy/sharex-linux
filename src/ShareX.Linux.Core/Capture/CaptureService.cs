using ShareX.Linux.Core.Models;
using SkiaSharp;

namespace ShareX.Linux.Core.Capture;

/// <summary>Selects a capture backend, then imports the result into the configured library.</summary>
public sealed class CaptureService : ICaptureService
{
    private readonly Func<AppConfig> _config;
    private readonly ICaptureBackend? _portal;
    private readonly ICaptureBackend? _external;

    public CaptureService(
        Func<AppConfig> config,
        ICaptureBackend? portal = null,
        ICaptureBackend? external = null)
    {
        _config = config;
        _portal = portal;
        _external = external;
    }

    public async Task<CaptureResult> CaptureAsync(CaptureMode mode, CancellationToken cancellationToken = default)
    {
        AppConfig config = _config();
        ICaptureBackend backend = await SelectBackendAsync(config, mode, cancellationToken).ConfigureAwait(false);
        string rawPath = await backend.CaptureAsync(mode, cancellationToken).ConfigureAwait(false);
        return ImportScreenshot(rawPath, config, backend.Name);
    }

    public Task<IReadOnlyList<X11Monitor>> ListMonitorsAsync(CancellationToken cancellationToken = default) =>
        new X11CaptureBackend().ListMonitorsAsync(cancellationToken);

    public Task<CaptureResult> CaptureActiveMonitorAsync(CancellationToken cancellationToken = default) =>
        CaptureMonitorCoreAsync(null, cancellationToken);

    public Task<CaptureResult> CaptureSelectedMonitorAsync(X11Monitor monitor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        return CaptureMonitorCoreAsync(monitor, cancellationToken);
    }

    private async Task<CaptureResult> CaptureMonitorCoreAsync(X11Monitor? monitor, CancellationToken cancellationToken)
    {
        // Portal/external tools cannot guarantee the requested monitor. Never route a monitor shot through fallback.
        AppConfig config = _config();
        var backend = new X11CaptureBackend();
        string rawPath = await backend.CaptureMonitorAsync(monitor, cancellationToken).ConfigureAwait(false);
        return ImportScreenshot(rawPath, config, backend.Name, cancellationToken);
    }

    /// <summary>Captures a fixed root-relative rectangle directly on native X11.</summary>
    public Task<CaptureResult> CaptureRegionRectAsync(int x, int y, int width, int height,
        CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            AppConfig config = _config();
            var region = new SKRectI(x, y, x + width, y + height);
            string rawPath = X11CaptureBackend.CaptureRegionPng(region);
            return ImportScreenshot(rawPath, config, "x11-region", cancellationToken);
        }, cancellationToken);

    private static CaptureResult ImportScreenshot(string rawPath, AppConfig config, string backend, CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            CaptureResult result = CaptureLibrary.Import(rawPath, config);
            return result with { Backend = backend };
        }
        finally
        {
            CaptureLibrary.TryDeleteTemporarySource(rawPath);
        }
    }

    public async Task<ICaptureBackend> SelectBackendAsync(
        AppConfig config,
        CaptureMode mode,
        CancellationToken cancellationToken = default)
    {
        ICaptureBackend portal = _portal ?? new PortalScreenshotBackend();
        ICaptureBackend external = _external ?? new ExternalToolCaptureBackend();
        ICaptureBackend x11 = new X11CaptureBackend();

        switch (config.CaptureBackend)
        {
            case CaptureBackend.Portal:
                return portal;
            case CaptureBackend.External:
                return mode == CaptureMode.Fullscreen && X11CaptureBackend.IsApplicable() ? x11 : external;
            default:
                if (await PortalScreenshotBackend.IsAvailableAsync(cancellationToken).ConfigureAwait(false))
                {
                    return portal;
                }

                if (mode == CaptureMode.Fullscreen && X11CaptureBackend.IsApplicable())
                {
                    return x11;
                }

                return external;
        }
    }
}
