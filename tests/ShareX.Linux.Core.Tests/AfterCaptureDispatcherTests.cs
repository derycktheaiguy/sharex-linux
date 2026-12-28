using ShareX.Linux.Core.Capture;
using ShareX.Linux.Core.Models;

namespace ShareX.Linux.Core.Tests;

public sealed class AfterCaptureDispatcherTests
{
    private readonly List<AfterCaptureAction> _dispatched = [];

    private Task Dispatch(AfterCaptureAction action)
    {
        _dispatched.Add(action);
        return Task.CompletedTask;
    }

    private static Task<AfterCaptureAction?> UnexpectedChooser() => throw new InvalidOperationException("Unexpected chooser");

    [Theory]
    [InlineData(null)]
    [InlineData(AfterCaptureAction.Save)]
    [InlineData(AfterCaptureAction.Edit)]
    [InlineData(AfterCaptureAction.Copy)]
    [InlineData(AfterCaptureAction.Pin)]
    [InlineData(AfterCaptureAction.Ocr)]
    [InlineData(AfterCaptureAction.Upload)]
    public async Task PromptWaitsThenDispatchesOnlyTheExplicitChoice(AfterCaptureAction? choice)
    {
        var config = new AppConfig { AfterCapture = AfterCaptureAction.Ask, CopyToClipboard = true };
        var answer = new TaskCompletionSource<AfterCaptureAction?>();
        Task capture = AfterCaptureDispatcher.RunAsync(config, null, () => answer.Task, Dispatch);
        Assert.False(capture.IsCompleted);
        Assert.Empty(_dispatched);

        answer.SetResult(choice);
        await capture;
        AfterCaptureAction[] expected = choice is null or AfterCaptureAction.Save ? [] : [choice.Value];
        Assert.Equal(expected, _dispatched);
        Assert.Equal(AfterCaptureAction.Ask, config.AfterCapture);
    }

    [Fact]
    public async Task DefaultEditsWithoutPromptingOrUploading()
    {
        await AfterCaptureDispatcher.RunAsync(new AppConfig(), null, UnexpectedChooser, Dispatch);
        Assert.Equal([AfterCaptureAction.Edit], _dispatched);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(AfterCaptureAction.Save)]
    [InlineData(AfterCaptureAction.Copy)]
    [InlineData(AfterCaptureAction.Upload)]
    public async Task AskOverrideSuppressesLegacyUploadUntilExplicitlyChosen(AfterCaptureAction? choice)
    {
        var config = new AppConfig { AfterCapture = AfterCaptureAction.Upload, CopyToClipboard = true };
        var answer = new TaskCompletionSource<AfterCaptureAction?>();
        Task capture = AfterCaptureDispatcher.RunAsync(config, AfterCaptureAction.Ask, () => answer.Task, Dispatch);
        Assert.False(capture.IsCompleted);
        Assert.Empty(_dispatched);

        answer.SetResult(choice);
        await capture;
        AfterCaptureAction[] expected = choice is null or AfterCaptureAction.Save ? [] : [choice.Value];
        Assert.Equal(expected, _dispatched);
        Assert.Equal(AfterCaptureAction.Upload, config.AfterCapture);
        Assert.True(config.CopyToClipboard);
    }

    [Fact]
    public async Task DedicatedOcrBypassesPromptAndRetainsLegacyClipboardBehavior()
    {
        var config = new AppConfig { AfterCapture = AfterCaptureAction.Ask, CopyToClipboard = true };
        await AfterCaptureDispatcher.RunAsync(config, AfterCaptureAction.Ocr, UnexpectedChooser, Dispatch);
        Assert.Equal([AfterCaptureAction.Copy, AfterCaptureAction.Ocr], _dispatched);
    }

    [Theory]
    [InlineData(AfterCaptureAction.Save)]
    [InlineData(AfterCaptureAction.Copy)]
    [InlineData(AfterCaptureAction.Upload)]
    public async Task LegacyActionsKeepOptionalCopyWithoutDuplicatingIt(AfterCaptureAction action)
    {
        var config = new AppConfig { AfterCapture = action, CopyToClipboard = true };
        await AfterCaptureDispatcher.RunAsync(config, null, UnexpectedChooser, Dispatch);
        AfterCaptureAction[] expected = action == AfterCaptureAction.Upload
            ? [AfterCaptureAction.Copy, AfterCaptureAction.Upload] : [AfterCaptureAction.Copy];
        Assert.Equal(expected, _dispatched);
    }

    [Fact]
    public async Task ChainRunsEveryStepInDeclaredOrder()
    {
        var config = new AppConfig
        {
            AfterCaptureChain =
            [
                AfterCaptureAction.Save,
                AfterCaptureAction.Copy,
                AfterCaptureAction.Upload,
                AfterCaptureAction.Pin,
            ],
        };
        await AfterCaptureDispatcher.RunAsync(config, null, UnexpectedChooser, Dispatch);
        Assert.Equal(
            [AfterCaptureAction.Copy, AfterCaptureAction.Upload, AfterCaptureAction.Pin],
            _dispatched);
    }

    [Fact]
    public async Task ChainIgnoresLegacyClipboardFlagWhenCopyIsOmitted()
    {
        var config = new AppConfig
        {
            CopyToClipboard = true,
            AfterCaptureChain = [AfterCaptureAction.Upload],
        };
        await AfterCaptureDispatcher.RunAsync(config, null, UnexpectedChooser, Dispatch);
        Assert.Equal([AfterCaptureAction.Upload], _dispatched);
    }

    [Fact]
    public async Task DedicatedOverrideBypassesChain()
    {
        var config = new AppConfig
        {
            AfterCaptureChain = [AfterCaptureAction.Upload],
        };
        await AfterCaptureDispatcher.RunAsync(config, AfterCaptureAction.Ocr, UnexpectedChooser, Dispatch);
        Assert.Equal([AfterCaptureAction.Ocr], _dispatched);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(AfterCaptureAction.Pin)]
    [InlineData(AfterCaptureAction.Save)]
    public async Task ChainContainingAskPromptsOnceForASingleAction(AfterCaptureAction? choice)
    {
        var config = new AppConfig
        {
            AfterCaptureChain = [AfterCaptureAction.Ask, AfterCaptureAction.Upload],
        };
        var answer = new TaskCompletionSource<AfterCaptureAction?>();
        Task run = AfterCaptureDispatcher.RunAsync(config, null, () => answer.Task, Dispatch);
        Assert.False(run.IsCompleted);
        Assert.Empty(_dispatched);

        answer.SetResult(choice);
        await run;
        AfterCaptureAction[] expected = choice is null or AfterCaptureAction.Save ? [] : [choice.Value];
        Assert.Equal(expected, _dispatched);
    }

    [Fact]
    public void ChainNormalizesDeduplicatesAndKeepsLegacyDefault()
    {
        var config = new AppConfig
        {
            AfterCaptureChain = [AfterCaptureAction.Copy, AfterCaptureAction.Copy, AfterCaptureAction.Upload],
        };
        config.Normalize();
        Assert.Equal([AfterCaptureAction.Copy, AfterCaptureAction.Upload], config.AfterCaptureChain);

        var legacy = new AppConfig();
        legacy.Normalize();
        Assert.Empty(legacy.AfterCaptureChain);
        Assert.Equal(AfterCaptureAction.Edit, legacy.AfterCapture);
    }

    [Fact]
    public void ChainRoundTripsThroughConfigStore()
    {
        string path = Path.Combine(Path.GetTempPath(), "sharex-chain-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new ShareX.Linux.Core.ConfigStore(path);
            var config = new AppConfig
            {
                AfterCaptureChain = [AfterCaptureAction.Copy, AfterCaptureAction.Upload, AfterCaptureAction.Pin],
            };
            store.Save(config);
            ShareX.Linux.Core.ConfigLoadResult loaded = store.Load();
            Assert.Empty(loaded.Warnings);
            Assert.Equal(config.AfterCaptureChain, loaded.Config.AfterCaptureChain);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
