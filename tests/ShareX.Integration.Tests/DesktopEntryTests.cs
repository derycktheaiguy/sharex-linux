using ShareX.HelpersLib;

namespace ShareX.Integration.Tests;

public class DesktopEntryTests : TemporaryDesktop
{
    private const string Awkward = "odd $HOME `x` \"q\" 'a' \\b app";

    private string Autostart => Path.Combine(Config, "autostart", "ShareX.desktop");

    // Tools are linked into the empty PATH only when a test needs the real one.
    private void UseReal(string tool) => File.CreateSymbolicLink(Path.Combine(Folder("bin"), tool), "/usr/bin/" + tool);

    [Fact]
    public void StartupIsAnAutostartEntryThatStartsSilently()
    {
        Assert.Equal(StartupState.Disabled, StartupManager.State);
        StartupManager.State = StartupState.Enabled;
        Assert.Equal(StartupState.Enabled, StartupManager.State);
        Assert.Contains($"Exec=\"{Environment.ProcessPath}\" -silent", File.ReadAllLines(Autostart));

        // Switched off by the desktop's own startup settings, then on again from ShareX.
        File.AppendAllText(Autostart, "X-GNOME-Autostart-enabled=false\n");
        Assert.Equal(StartupState.Disabled, StartupManager.State);
        StartupManager.State = StartupState.Enabled;
        Assert.Equal(StartupState.Enabled, StartupManager.State);

        StartupManager.State = StartupState.Disabled;
        Assert.False(File.Exists(Autostart));
        Assert.Equal(StartupState.Disabled, StartupManager.State);
    }

    [Fact]
    public void AppImageIsLaunchedByItsFileInsteadOfItsMountPoint()
    {
        string appImage = Fake("ShareX.AppImage");
        Set("APPIMAGE", appImage);
        Set("APPDIR", "/some/other/app");
        Assert.Equal(Environment.ProcessPath, DesktopIntegration.ExecutablePath);
        Set("APPDIR", Path.GetDirectoryName(Environment.ProcessPath));
        Assert.Equal(appImage, DesktopIntegration.ExecutablePath);
    }

    [Fact]
    public void GioLaunchesAnAwkwardPathWithTheFileAsOneArgument()
    {
        if (!File.Exists("/usr/bin/gio")) return;
        string target = Fake("target", folder: Folder(Awkward));
        string file = Path.Combine(Root, "a file; $(touch pwned).sxcu");
        File.WriteAllText(file, "{}");
        DesktopEntries.SetApplication(true, "test", target, "-CustomUploader", "Test", "application/x-test");

        var result = RunTool("/usr/bin/gio", "launch", Path.Combine(Data, "applications", "test.desktop"), file);
        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Equal(["-CustomUploader", file], Log("target"));
    }

    [Fact]
    public void UploadScriptPassesAbsolutePaths()
    {
        string target = Fake("target", folder: Folder(Awkward));
        DesktopEntries.SetUploadMenu(true, target, "Upload with ShareX");
        Assert.True(DesktopEntries.CheckUploadMenu(target));
        Assert.False(DesktopEntries.CheckUploadMenu("/elsewhere"));

        RunTool(Path.Combine(Data, "nautilus", "scripts", "Upload with ShareX"), "/abs/one two", "rel $x");
        Assert.Equal(["/abs/one two", Environment.CurrentDirectory + "/rel $x"], Log("target"));

        DesktopEntries.SetUploadMenu(false, target, "");
        Assert.False(DesktopEntries.CheckUploadMenu(target));
        Assert.Empty(Directory.GetFiles(Data, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void FileTypesAreRegisteredOnceAndResolveThroughTheMimeDatabase()
    {
        UseReal("update-mime-database");
        UseReal("update-desktop-database");
        FileTypeRegistration.RegisterMissingExtensions();
        Assert.True(IntegrationHelpers.CheckCustomUploaderExtension());
        Assert.True(IntegrationHelpers.CheckImageEffectExtension());
        Assert.False(File.Exists(Path.Combine(Config, "mimeapps.list")));

        Assert.Equal("application/x-sharex-custom-uploader", MimeTypes.GetMimeTypeFromFileName("a.sxcu"));
        Assert.Contains("application/x-sharex-image-effect=sharex-image-effect.desktop",
            File.ReadAllText(Path.Combine(Data, "applications", "mimeinfo.cache")));

        if (File.Exists("/usr/bin/gio"))
        {
            Assert.Contains("sharex-custom-uploader.desktop", RunTool("/usr/bin/gio", "mime", "application/x-sharex-custom-uploader").Output);
        }

        IntegrationHelpers.CreateCustomUploaderExtension(false);
        Assert.False(IntegrationHelpers.CheckCustomUploaderExtension());
        Assert.True(IntegrationHelpers.CheckImageEffectExtension());
    }

    [Fact]
    public void EveryMenuEntryCanBeSwitchedOnAndOff()
    {
        (Action<bool> Set, Func<bool> Check)[] entries =
        [
            (IntegrationHelpers.CreateShellContextMenuButton, IntegrationHelpers.CheckShellContextMenuButton),
            (IntegrationHelpers.CreateEditShellContextMenuButton, IntegrationHelpers.CheckEditShellContextMenuButton),
            (IntegrationHelpers.CreatePhotoEditorShellContextMenuButton, IntegrationHelpers.CheckPhotoEditorShellContextMenuButton),
            (x => IntegrationHelpers.CreateSendToMenuButton(x), IntegrationHelpers.CheckSendToMenuButton)
        ];

        foreach (var entry in entries)
        {
            Assert.False(entry.Check());
            entry.Set(true);
            Assert.True(entry.Check());
        }

        IntegrationHelpers.Uninstall();
        Assert.All(entries, entry => Assert.False(entry.Check()));
        Assert.Empty(Directory.GetFiles(Data, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void BrowserHostNeedsTheHostProgramAndGetsAnAbsolutePath()
    {
        string manifest = Path.Combine(Root, "host-manifest-firefox.json");
        string installed = Path.Combine(Root, ".mozilla", "native-messaging-hosts", "ShareX.json");
        File.WriteAllText(manifest, "{\"name\":\"ShareX\",\"path\":\"ShareX_NativeMessagingHost.exe\"}");

        Assert.Throws<FileNotFoundException>(() => DesktopEntries.SetBrowserHost(true, true, manifest));
        Assert.False(File.Exists(installed));

        string host = Fake("ShareX_NativeMessagingHost", folder: Root);
        DesktopEntries.SetBrowserHost(true, true, manifest);
        Assert.True(DesktopEntries.CheckBrowserHost(true, manifest));
        Assert.Contains(host, File.ReadAllText(installed));
        DesktopEntries.SetBrowserHost(false, true, manifest);
        Assert.False(DesktopEntries.CheckBrowserHost(true, manifest));
    }
}
