using ShareX.Linux.Core.Hotkeys;

namespace ShareX.Linux.Core.Tests;

public sealed class GnomeShortcutInstallerTests
{
    private const string BasePath = "/org/gnome/settings-daemon/plugins/media-keys/custom-keybindings/";

    [Fact]
    public void BuildPlanPreservesExistingBindingsAndDoesNotDuplicateOwnSlots()
    {
        string region = GnomeShortcutInstaller.PathOf("sharex-linux-region");
        string[] existing =
        [
            BasePath + "custom0/",
            region, // already present from a previous run
            BasePath + "custom1/",
        ];

        ShortcutPlan plan = GnomeShortcutInstaller.BuildPlan(
            "/opt/ShareX-Linux.AppImage",
            "<Control><Alt>4",
            "<Control><Alt>5",
            "Print",
            "<Control><Alt>6",
            existing);

        GsettingsCommand keybindings = plan.Commands[0];
        Assert.Equal("custom-keybindings", keybindings.Key);
        string value = keybindings.Value ?? "";
        Assert.Contains(BasePath + "custom0/", value, StringComparison.Ordinal);
        Assert.Contains(BasePath + "custom1/", value, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(value, region));
        foreach (string slot in new[] { "sharex-linux-region", "sharex-linux-window", "sharex-linux-fullscreen", "sharex-linux-editor" })
        {
            Assert.Equal(1, CountOccurrences(value, GnomeShortcutInstaller.PathOf(slot)));
        }

        // One list write plus name/command/binding for each of the four shortcuts.
        Assert.Equal(1 + (4 * 3), plan.Commands.Count);
    }

    [Fact]
    public void ParseExistingPathsKeepsOnlyTheMediaKeysBaseAndDeduplicates()
    {
        string custom0 = BasePath + "custom0/";
        string region = GnomeShortcutInstaller.PathOf("sharex-linux-region");
        string gvariant =
            $"['{custom0}', '{custom0}', '/org/gnome/other/thing/', '{region}']";

        IReadOnlyList<string> paths = GnomeShortcutInstaller.ParseExistingPaths(gvariant);

        Assert.Equal(2, paths.Count);
        Assert.Contains(custom0, paths);
        Assert.Contains(region, paths);
        Assert.DoesNotContain("/org/gnome/other/thing/", paths);
    }

    [Fact]
    public void BuildPlanEscapesQuotesAndStripsNewlinesFromGVariantValues()
    {
        ShortcutPlan plan = GnomeShortcutInstaller.BuildPlan(
            "/home/a b/it's sharex.AppImage",
            "Print",
            "Print",
            "Print",
            "Print\nInjected: yes",
            existingPaths: null);

        foreach (GsettingsCommand command in plan.Commands)
        {
            string value = command.Value ?? "";
            Assert.DoesNotContain('\n', value);
            Assert.DoesNotContain('\r', value);
        }

        foreach (GsettingsCommand command in plan.Commands.Where(c => c.Key != "custom-keybindings"))
        {
            string value = command.Value ?? "";
            Assert.StartsWith("'", value, StringComparison.Ordinal);
            Assert.EndsWith("'", value, StringComparison.Ordinal);
        }

        GsettingsCommand regionCommand = plan.Commands.Single(c =>
            c.Key == "command" && c.Path == GnomeShortcutInstaller.PathOf("sharex-linux-region"));
        Assert.Contains("--capture region", regionCommand.Value, StringComparison.Ordinal);
        Assert.Contains("it", regionCommand.Value, StringComparison.Ordinal);
        Assert.Contains("\\'", regionCommand.Value, StringComparison.Ordinal); // apostrophe escaped for GVariant

        GsettingsCommand editorBinding = plan.Commands.Single(c =>
            c.Key == "binding" && c.Path == GnomeShortcutInstaller.PathOf("sharex-linux-editor"));
        Assert.Equal("'Print Injected: yes'", editorBinding.Value);
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        int count = 0;
        int index = 0;
        while ((index = haystack.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }
}
