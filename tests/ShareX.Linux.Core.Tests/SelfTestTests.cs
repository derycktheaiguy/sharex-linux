using System.Text.Json;
using ShareX.Linux.Core.Diagnostics;

namespace ShareX.Linux.Core.Tests;

public sealed class SelfTestTests
{
    [Fact]
    public void ReportSerializesStatusEnumsAndRendersTextSummary()
    {
        var report = new SelfTestReport(
            new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero),
            AppInfo.Version,
            [
                new CheckResult("config.roundtrip", CheckStatus.Pass, "ok"),
                new CheckResult("capture.portal", CheckStatus.Warn, "missing"),
            ]);

        Assert.False(report.HasFailure);

        using var document = JsonDocument.Parse(report.ToJson());
        JsonElement checks = document.RootElement.GetProperty("Checks");
        Assert.Equal("pass", checks[0].GetProperty("Status").GetString());
        Assert.Equal("warn", checks[1].GetProperty("Status").GetString());

        string text = report.ToText();
        Assert.Contains("[PASS]", text, StringComparison.Ordinal);
        Assert.Contains("config.roundtrip", text, StringComparison.Ordinal);
        Assert.Contains("[WARN]", text, StringComparison.Ordinal);
        Assert.Contains("capture.portal", text, StringComparison.Ordinal);
        Assert.Contains("RESULT: PASS", text, StringComparison.Ordinal);
    }

    [Fact]
    public void FailedCheckMarksTheReportAsFailed()
    {
        var report = new SelfTestReport(
            DateTimeOffset.UtcNow,
            AppInfo.Version,
            [new CheckResult("editor.assembly", CheckStatus.Fail, "missing")]);

        Assert.True(report.HasFailure);
        Assert.Contains("RESULT: FAIL", report.ToText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task HeadlessSelfTestPassesCoreChecks()
    {
        SelfTestReport report = await SelfTest.RunAsync(new SelfTestContext
        {
            PortalCheck = _ => Task.FromResult(false),
        });

        Assert.False(report.HasFailure);
        foreach (string name in new[] { "config.roundtrip", "image.codec", "filenames", "history.roundtrip", "uploaders.validation" })
        {
            Assert.Contains(report.Checks, c => c.Name == name && c.Status == CheckStatus.Pass);
        }

        Assert.Contains(report.Checks, c => c.Name == "capture.portal" && c.Status == CheckStatus.Warn);
        Assert.Contains(report.Checks, c => c.Name == "editor.assembly" && c.Status == CheckStatus.Skip);
        Assert.Contains(report.Checks, c => c.Name == "clipboard" && c.Status == CheckStatus.Skip);
    }
}
