using ShareX.Linux.Core.Models;

namespace ShareX.Linux.Core.Capture;

public static class AfterCaptureDispatcher
{
    /// <summary>
    /// Runs follow-up actions for an already saved capture. A dedicated override (OCR/editor flows)
    /// or a legacy single action behaves as before; a non-empty ordered
    /// <see cref="AppConfig.AfterCaptureChain"/> runs every step in order. A prompt never changes
    /// the saved settings, and dismissing the chooser is a terminal no-op.
    /// </summary>
    public static async Task RunAsync(AppConfig config, AfterCaptureAction? afterOverride,
        Func<Task<AfterCaptureAction?>> choose, Func<AfterCaptureAction, Task> dispatch)
    {
        // Dedicated capture flows and legacy configurations keep single-action semantics.
        if (afterOverride is not null || config.AfterCaptureChain.Count == 0)
        {
            await RunLegacyAsync(config, afterOverride, choose, dispatch).ConfigureAwait(false);
            return;
        }

        await RunChainAsync(config, choose, dispatch).ConfigureAwait(false);
    }

    private static async Task RunLegacyAsync(AppConfig config, AfterCaptureAction? afterOverride,
        Func<Task<AfterCaptureAction?>> choose, Func<AfterCaptureAction, Task> dispatch)
    {
        AfterCaptureAction? action = afterOverride ?? config.AfterCapture;
        if (action == AfterCaptureAction.Ask)
        {
            action = await choose().ConfigureAwait(false);
        }
        else if (config.CopyToClipboard && action != AfterCaptureAction.Copy)
        {
            await dispatch(AfterCaptureAction.Copy).ConfigureAwait(false);
        }

        // Save already happened. Closing the chooser is also a terminal no-op.
        if (action is { } selected && selected != AfterCaptureAction.Save && selected != AfterCaptureAction.Ask)
        {
            await dispatch(selected).ConfigureAwait(false);
        }
    }

    private static async Task RunChainAsync(AppConfig config,
        Func<Task<AfterCaptureAction?>> choose, Func<AfterCaptureAction, Task> dispatch)
    {
        // A chain that contains Ask is a single discrete prompt, not a multi-step run.
        if (config.AfterCaptureChain.Contains(AfterCaptureAction.Ask))
        {
            AfterCaptureAction? action = await choose().ConfigureAwait(false);
            if (action is { } chosen && chosen != AfterCaptureAction.Save && chosen != AfterCaptureAction.Ask)
            {
                await dispatch(chosen).ConfigureAwait(false);
            }
            return;
        }

        // The file is already saved before this runs; Save is a recorded no-op step.
        foreach (AfterCaptureAction step in config.AfterCaptureChain)
        {
            if (step is AfterCaptureAction.Save or AfterCaptureAction.Ask)
            {
                continue;
            }

            await dispatch(step).ConfigureAwait(false);
        }
    }
}
