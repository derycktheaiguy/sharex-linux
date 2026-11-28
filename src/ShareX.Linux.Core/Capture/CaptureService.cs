using ShareX.Linux.Core.Models;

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

        try
        {
            CaptureResult result = CaptureLibrary.Import(rawPath, config);
            return result with { Backend = backend.Name };
        }
        finally
        {
            CaptureLibrary.TryDeleteTemporarySource(rawPath);
            CaptureLibrary.CleanupTemporaryContainer(rawPath);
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
