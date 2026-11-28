using ShareX.Linux.Core;

namespace ShareX.Linux.Core.Tests;

public sealed class FilenamePatternTests
{
    private static readonly DateTimeOffset Stamp = new(2026, 11, 28, 13, 5, 9, 42, TimeSpan.Zero);

    [Fact]
    public void ExpandsAllSupportedTokens()
    {
        string result = FilenamePattern.Expand(
            "%y-%mo-%d_%h-%mi-%s-%ms_%rand_%widthx%height",
            Stamp,
            1920,
            1080,
            _ => "abcd1234");

        Assert.Equal("2026-11-28_13-05-09-042_abcd1234_1920x1080", result);
    }

    [Fact]
    public void UnknownTokensArePreserved()
    {
        Assert.Equal("shot-%unknown", FilenamePattern.Expand("shot-%unknown", Stamp));
    }

    [Fact]
    public void TraversalAndSeparatorsAreRemoved()
    {
        string path = FilenamePattern.BuildRelativePath("../../etc", "../..//evil:name", "png", Stamp, 1, 1);
        Assert.DoesNotContain("..", path, StringComparison.Ordinal);
        Assert.DoesNotContain("evil:name", path, StringComparison.Ordinal);
        Assert.StartsWith("etc" + Path.DirectorySeparatorChar, path, StringComparison.Ordinal);
        Assert.EndsWith(".png", path, StringComparison.Ordinal);
    }

    [Fact]
    public void LongNamesAreTruncatedBelowFilesystemLimit()
    {
        string name = FilenamePattern.SanitizeFileName(new string('a', 400), "png");
        Assert.True(name.Length < 200);
    }

    [Fact]
    public void DefaultRandomTokenIsAlphanumeric()
    {
        string value = FilenamePattern.Expand("%rand", Stamp);
        Assert.Equal(8, value.Length);
        Assert.All(value, c => Assert.True(char.IsAsciiLetterOrDigit(c)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("./..")]
    [InlineData("///")]
    public void FolderSanitizeNeverEscapesRoot(string input)
    {
        string folder = FilenamePattern.SanitizeFolder(input);
        Assert.DoesNotContain("..", folder, StringComparison.Ordinal);
        Assert.False(Path.IsPathRooted(folder));
    }
}
