using System.Diagnostics;
using System.Text.RegularExpressions;

namespace ShareX.Linux.Core.Hotkeys;

public sealed record GsettingsCommand(string Schema, string? Key, string? Value, string Path = "");

public sealed record ShortcutPlan(IReadOnlyList<GsettingsCommand> Commands, string Summary);

/// <summary>
/// GNOME does not allow an application to grab global keys on Wayland. The supported route is a
/// set of GNOME custom shortcuts that call the app's CLI. This class only proposes the commands;
/// the caller must show them and apply them after an explicit user action.
/// </summary>
public static partial class GnomeShortcutInstaller
{
    private const string MediaKeysSchema = "org.gnome.settings-daemon.plugins.media-keys";
    private const string CustomKeySchema = "org.gnome.settings-daemon.plugins.media-keys.custom-keybinding";
    private const string BasePath = "/org/gnome/settings-daemon/plugins/media-keys/custom-keybindings/";

    public static ShortcutPlan BuildPlan(
        string executablePath,
        string captureRegion,
        string captureWindow,
        string captureFullscreen,
        string openEditor,
        IReadOnlyList<string>? existingPaths = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        string quoted = Quote(executablePath);
        (string Slot, string Command, string Binding)[] shortcuts =
        [
            ("sharex-linux-region", $"{quoted} --capture region", captureRegion),
            ("sharex-linux-window", $"{quoted} --capture window", captureWindow),
            ("sharex-linux-fullscreen", $"{quoted} --capture fullscreen", captureFullscreen),
            ("sharex-linux-editor", $"{quoted} --show", openEditor),
        ];

        List<string> paths = [];
        foreach (string existing in existingPaths ?? [])
        {
            if (!shortcuts.Any(s => string.Equals(PathOf(s.Slot), existing, StringComparison.Ordinal)))
            {
                paths.Add(existing);
            }
        }

        foreach ((string slot, _, _) in shortcuts)
        {
            paths.Add(PathOf(slot));
        }

        List<GsettingsCommand> commands =
        [
            new GsettingsCommand(MediaKeysSchema, "custom-keybindings", BuildGVariantList(paths), ""),
        ];

        foreach ((string slot, string command, string binding) in shortcuts)
        {
            string path = PathOf(slot);
            commands.Add(new GsettingsCommand(CustomKeySchema, "name", $"'{EscapeGvariant(slot)}'", path));
            commands.Add(new GsettingsCommand(CustomKeySchema, "command", $"'{EscapeGvariant(command)}'", path));
            commands.Add(new GsettingsCommand(CustomKeySchema, "binding", $"'{EscapeGvariant(binding)}'", path));
        }

        string summary = string.Join(Environment.NewLine, commands.Select(Format));
        return new ShortcutPlan(commands, summary);
    }

    public static string PathOf(string slot) => BasePath + slot + "/";

    public static string Format(GsettingsCommand command) =>
        command.Key is null
            ? $"gsettings set {command.Schema} {Quote(command.Value ?? "")}"
            : command.Path.Length == 0
                ? $"gsettings set {command.Schema} {command.Key} {Quote(command.Value ?? "")}"
                : $"gsettings set {command.Schema}:{command.Path} {command.Key} {Quote(command.Value ?? "")}";

    public static async Task<(bool Ok, string Output)> ApplyAsync(ShortcutPlan plan, CancellationToken cancellationToken = default)
    {
        List<string> lines = [];
        foreach (GsettingsCommand command in plan.Commands)
        {
            ProcessStartInfo start = new("gsettings")
            {
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };
            if (command.Key is null)
            {
                start.ArgumentList.Add("set");
                start.ArgumentList.Add(command.Schema);
                start.ArgumentList.Add(command.Value ?? "");
            }
            else if (command.Path.Length == 0)
            {
                start.ArgumentList.Add("set");
                start.ArgumentList.Add(command.Schema);
                start.ArgumentList.Add(command.Key);
                start.ArgumentList.Add(command.Value ?? "");
            }
            else
            {
                start.ArgumentList.Add("set");
                start.ArgumentList.Add(command.Schema + ":" + command.Path);
                start.ArgumentList.Add(command.Key);
                start.ArgumentList.Add(command.Value ?? "");
            }

            try
            {
                using var process = Process.Start(start);
                if (process is null)
                {
                    return (false, "gsettings could not be started.");
                }

                string error = await process.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                if (process.ExitCode != 0)
                {
                    return (false, error.Trim());
                }

                lines.Add("ok: " + Format(command));
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or OperationCanceledException)
            {
                return (false, ex.Message);
            }
        }

        return (true, string.Join(Environment.NewLine, lines));
    }

    public static IReadOnlyList<string> ParseExistingPaths(string gvariant)
    {
        return SingleQuotedRegex().Matches(gvariant)
            .Select(m => m.Groups[1].Value)
            .Where(value => value.StartsWith(BasePath, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static string Quote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private static string EscapeGvariant(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("'", "\\'", StringComparison.Ordinal)
        .Replace("\n", " ", StringComparison.Ordinal);

    private static string BuildGVariantList(IEnumerable<string> paths) =>
        "[" + string.Join(", ", paths.Select(p => "'" + EscapeGvariant(p) + "'")) + "]";

    [GeneratedRegex("'([^']*)'", RegexOptions.CultureInvariant)]
    private static partial Regex SingleQuotedRegex();
}
