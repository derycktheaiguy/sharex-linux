using Microsoft.Win32;
using ShareX.HelpersLib;
using SkiaSharp;
using System.Text;

namespace ShareX.Integration.Tests;

public class DesktopIntegrationTests : TemporaryDesktop
{
    private string CreateFile(string name)
    {
        string path = Path.Combine(Root, name);
        File.WriteAllText(path, "content");
        return path;
    }

    [Fact]
    public void RegistryCallsDoNothing()
    {
        RegistryHelpers.CreateRegistry(@"Software\Test", "value");
        RegistryHelpers.CreateRegistry(@"Software\Test", "name", 1);
        RegistryHelpers.RemoveRegistry(@"Software\Test");
        Assert.Null(RegistryHelpers.GetValue(@"Software\Test", null, RegistryHive.LocalMachine));
        Assert.Null(RegistryHelpers.GetValueDWord(@"Software\Test"));
        Assert.False(RegistryHelpers.CheckStringValue(@"Software\Test"));
        Assert.Null(RegistryHelpers.SearchProgramPath("mspaint.exe"));
        string program = Fake("gimp");
        Assert.Equal(program, RegistryHelpers.SearchProgramPath("gimp.exe"));
    }

    [Fact]
    public void ActionsFindProgramsByName()
    {
        string program = Fake("convert-image", "/bin/cp \"$1\" \"$2\"");
        string input = Path.Combine(Root, "a file.png");
        File.WriteAllText(input, "image");
        var action = new ExternalProgram("test", "convert-image") { Args = "\"$input\" \"$output\"", OutputExtension = "jpg" };

        Assert.Equal(program, action.GetFullPath());
        string output = Path.Combine(Root, "a file.jpg");
        Assert.Equal(output, action.Run(input));
        Assert.Equal("image", File.ReadAllText(output));
        Assert.Equal([input, output], Log("convert-image"));

        Assert.Null(new ExternalProgram("missing", "not-installed").Run(input));
        Assert.Equal("/opt/app/tool", new ExternalProgram("path", "/opt/app/tool").GetFullPath());
    }

    [Fact]
    public void AdministratorOptionsWinOverUserOptions()
    {
        File.WriteAllText(Path.Combine(Folder("etc/ShareX"), "system.conf"), "DisableUpload=true\n");
        File.WriteAllText(Path.Combine(Folder("config/ShareX"), "system.conf"), "DisableUpload=false\nDisableLogging=1\nPersonalPath=/data/ShareX\n");
        SystemOptions.UpdateSystemOptions();
        Assert.True(SystemOptions.DisableUpload);
        Assert.True(SystemOptions.DisableLogging);
        Assert.False(SystemOptions.DisableUpdateCheck);
        Assert.Equal("/data/ShareX", SystemOptions.PersonalPath);
    }

    [Fact]
    public void RevealSelectsTheFileThroughTheFileManager()
    {
        Fake("gdbus");
        string file = CreateFile("it's 100% #1.png");
        Assert.True(FileHelpers.OpenFolderWithFile(file));
        string[] log = Log("gdbus");
        Assert.Equal($"['file://{Root}/it%27s%20100%25%20%231.png']", log[^2]);
        Assert.Equal("org.freedesktop.FileManager1.ShowItems", log[^3]);
    }

    [Fact]
    public void RevealOpensTheFolderWhenTheFileManagerCannotSelect()
    {
        Fake("gdbus", "exit 1");
        Fake("xdg-open");
        Assert.True(FileHelpers.OpenFolderWithFile(CreateFile("a.png")));
        Assert.Equal([Root], Log("xdg-open"));
    }

    [Fact]
    public void OpenUsesTheDefaultApplicationAndNeverRunsTheFile()
    {
        string file = Fake("script.sh", folder: Root);
        Assert.False(FileHelpers.OpenFile(file)); // xdg-open is missing.
        Fake("xdg-open");
        Assert.True(FileHelpers.OpenFile(file));
        Assert.Equal([file], Log("xdg-open"));
        Assert.False(File.Exists(Path.Combine(Root, "script.sh.log")));
    }

    [Fact]
    public void SoundFallsBackToTheNextPlayerAndCleansUp()
    {
        Fake("pw-play", "exit 1");
        Fake("aplay", $"cp \"$1\" '{Root}/played'; exit 0");
        // The tests have no PATH, so the fake player needs cp by name.
        File.CreateSymbolicLink(Path.Combine(Folder("bin"), "cp"), "/usr/bin/cp");
        DesktopIntegration.PlaySound(new MemoryStream(Encoding.ASCII.GetBytes("RIFF")));
        Assert.Equal("RIFF", File.ReadAllText(Path.Combine(Root, "played")));
        Assert.Equal(Log("pw-play"), Log("aplay"));
        Assert.False(File.Exists(Log("aplay")[0]));
    }

    [Fact]
    public void PrintingSendsAPdfToTheChosenPrinter()
    {
        Fake("lpstat", "echo Office; echo Home");
        Fake("lp", $"/usr/bin/cat > '{Root}/job.pdf'");
        using SKBitmap image = new(400, 200);
        image.Erase(SKColors.Red);
        using PrintHelper helper = new(image) { Settings = new() { ShowPrintDialog = false, DefaultPrinterOverride = "Home" } };
        Assert.True(helper.Print());
        Assert.Equal(["-t", "ShareX", "-o", "fit-to-page", "-d", "Home"], Log("lp"));
        Assert.StartsWith("%PDF", Encoding.ASCII.GetString(File.ReadAllBytes(Path.Combine(Root, "job.pdf")), 0, 4));
    }

    [Fact]
    public void LongTextPrintsOnSeveralPages()
    {
        using PrintHelper helper = new(string.Join('\n', Enumerable.Range(1, 200))) { Settings = new() { ShowPrintDialog = false } };
        List<SKBitmap> pages = helper.RenderPages().ToList();
        Assert.InRange(pages.Count, 3, 10);
        string pdf = Encoding.Latin1.GetString(DesktopPrinter.CreatePdf(pages));
        Assert.Contains($"/Count {pages.Count}", pdf);
    }

    [Fact]
    public void TrashKeepsTheFileAndItsOrigin()
    {
        foreach (string content in new[] { "one", "two" })
        {
            string file = Path.Combine(Root, "my shot.png");
            File.WriteAllText(file, content);
            Assert.True(FileHelpers.DeleteFile(file, true));
            Assert.False(File.Exists(file));
        }

        string trash = Path.Combine(Data, "Trash");
        Assert.Equal("one", File.ReadAllText(Path.Combine(trash, "files", "my shot.png")));
        Assert.Equal("two", File.ReadAllText(Path.Combine(trash, "files", "my shot.2.png")));
        Assert.Contains($"Path={Root}/my%20shot.png", File.ReadAllText(Path.Combine(trash, "info", "my shot.2.png.trashinfo")));
    }

    [Fact]
    public void MimeTypesFallBackToTheSharedDatabase()
    {
        File.WriteAllText(Path.Combine(Folder("share/mime"), "globs2"), "# comment\n50:text/low:*.zzz\n60:text/high:*.zzz\n");
        Assert.Equal("text/high", MimeTypes.GetMimeTypeFromFileName("a.ZZZ"));
        Assert.Equal("image/png", MimeTypes.GetMimeTypeFromFileName("a.png"));
        Assert.Equal(MimeTypes.DefaultMimeType, MimeTypes.GetMimeTypeFromFileName("a.unknown"));
    }

    [Fact]
    public void SystemIsNotMistakenForWindows()
    {
        Assert.DoesNotContain("Windows", Helpers.GetOperatingSystemProductName());
        Assert.False(Helpers.IsWindowsVistaOrGreater());
        Assert.False(Helpers.IsWindows7OrGreater());
        Assert.False(Helpers.IsWindows10OrGreater());
        Assert.False(Helpers.IsDefaultInstallDir());
        Assert.False(Helpers.IsTabletMode());
    }

    [Fact]
    public void WallpaperFollowsTheColorScheme()
    {
        Fake("gsettings", "case $3 in color-scheme) echo \"'prefer-dark'\";; picture-uri-dark) echo \"'file:///a%20b.png'\";; esac");
        Assert.Equal("/a b.png", Helpers.GetDesktopWallpaperFilePath());
    }

    [Fact]
    public void FolderVariablesRoundTrip()
    {
        string path = Path.Combine(Root, "Shots", "a.png");
        string variable = FileHelpers.GetVariableFolderPath(path);
        Assert.StartsWith("%", variable);
        Assert.Equal(path, FileHelpers.ExpandFolderVariables(variable));
    }
}
