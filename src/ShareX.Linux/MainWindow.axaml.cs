using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ShareX.Linux.Core;
using ShareX.Linux.Core.Capture;
using ShareX.Linux.Core.Diagnostics;
using ShareX.Linux.Core.Hotkeys;
using ShareX.Linux.Core.Ipc;
using ShareX.Linux.Core.Models;
using ShareX.Linux.Core.Uploads;
using ShareX.Linux.Services;

namespace ShareX.Linux.Views;

public partial class MainWindow : Window
{
    private readonly ConfigStore _configStore = new();
    private readonly HistoryStore _history;
    private readonly ClipboardService _clipboard;
    private readonly UploadService _uploadService = new();
    private readonly CaptureService _captureService;
    private AppConfig _config;
    private SingleInstance? _instance;
    private bool _capturing;
    private bool _settingsLoading;
    private int _currentUploaderIndex = -1;

    // Controls resolved after InitializeComponent.
    private readonly TextBlock _backendText;
    private readonly TextBlock _portalText;
    private readonly TextBlock _hotkeyText;
    private readonly TextBlock _libraryText;
    private readonly TextBlock _statusText;
    private readonly TextBlock _statusRightText;
    private readonly ProgressBar _busyBar;
    private readonly TextBlock _historyEmptyText;
    private readonly StackPanel _historyList;
    private readonly Border _historyPanel;
    private readonly Image _logoImage;
    private readonly TextBlock _versionText;
    private readonly TextBlock _aboutVersionText;

    private readonly ScrollViewer _capturePage;
    private readonly ScrollViewer _historyPage;
    private readonly ScrollViewer _settingsPage;
    private readonly ScrollViewer _aboutPage;
    private readonly Button _navCapture;
    private readonly Button _navHistory;
    private readonly Button _navSettings;
    private readonly Button _navAbout;

    private readonly NumericUpDown _delayBox;
    private readonly TextBox _captureDirBox;
    private readonly TextBox _filenamePatternBox;
    private readonly TextBox _subfolderPatternBox;
    private readonly ComboBox _afterCaptureCombo;
    private readonly ComboBox _backendCombo;
    private readonly NumericUpDown _historyLimitBox;
    private readonly ComboBox _uploaderCombo;
    private readonly TextBox _endpointBox;
    private readonly TextBox _fieldNameBox;
    private readonly TextBox _headerNameBox;
    private readonly TextBox _headerValueBox;
    private readonly ComboBox _responseModeCombo;
    private readonly TextBox _responsePathBox;
    private readonly NumericUpDown _maxSizeBox;

    public MainWindow()
    {
        InitializeComponent();

        _backendText = C<TextBlock>("BackendText");
        _portalText = C<TextBlock>("PortalText");
        _hotkeyText = C<TextBlock>("HotkeyText");
        _libraryText = C<TextBlock>("LibraryText");
        _statusText = C<TextBlock>("StatusText");
        _statusRightText = C<TextBlock>("StatusRightText");
        _busyBar = C<ProgressBar>("BusyBar");
        _historyEmptyText = C<TextBlock>("HistoryEmptyText");
        _historyList = C<StackPanel>("HistoryList");
        _historyPanel = C<Border>("HistoryPanel");
        _logoImage = C<Image>("LogoImage");
        _versionText = C<TextBlock>("VersionText");
        _aboutVersionText = C<TextBlock>("AboutVersionText");
        _capturePage = C<ScrollViewer>("CapturePage");
        _historyPage = C<ScrollViewer>("HistoryPage");
        _settingsPage = C<ScrollViewer>("SettingsPage");
        _aboutPage = C<ScrollViewer>("AboutPage");
        _navCapture = C<Button>("NavCapture");
        _navHistory = C<Button>("NavHistory");
        _navSettings = C<Button>("NavSettings");
        _navAbout = C<Button>("NavAbout");
        _delayBox = C<NumericUpDown>("DelayBox");
        _captureDirBox = C<TextBox>("CaptureDirBox");
        _filenamePatternBox = C<TextBox>("FilenamePatternBox");
        _subfolderPatternBox = C<TextBox>("SubfolderPatternBox");
        _afterCaptureCombo = C<ComboBox>("AfterCaptureCombo");
        _backendCombo = C<ComboBox>("BackendCombo");
        _historyLimitBox = C<NumericUpDown>("HistoryLimitBox");
        _uploaderCombo = C<ComboBox>("UploaderCombo");
        _endpointBox = C<TextBox>("EndpointBox");
        _fieldNameBox = C<TextBox>("FieldNameBox");
        _headerNameBox = C<TextBox>("HeaderNameBox");
        _headerValueBox = C<TextBox>("HeaderValueBox");
        _responseModeCombo = C<ComboBox>("ResponseModeCombo");
        _responsePathBox = C<TextBox>("ResponsePathBox");
        _maxSizeBox = C<NumericUpDown>("MaxSizeBox");

        var iconUri = new Uri("avares://ShareX.Linux/Assets/sharex.png");
        Icon = new WindowIcon(AssetLoader.Open(iconUri));
        using (Stream logo = AssetLoader.Open(iconUri))
        {
            _logoImage.Source = new Bitmap(logo);
        }

        ConfigLoadResult loaded = _configStore.Load();
        _config = loaded.Config;
        if (loaded.Warnings.Count > 0)
        {
            AppLog.Info(string.Join(" ", loaded.Warnings));
        }

        _history = new HistoryStore();
        _history.PruneMissing();
        _clipboard = new ClipboardService(() => TopLevel.GetTopLevel(this));
        _captureService = new CaptureService(() => _config);

        _versionText.Text = "v" + AppInfo.Version;
        _aboutVersionText.Text = AppInfo.VersionLine;
        _libraryText.Text = PathDisplay.ShortenHome(_config.ResolveCaptureDirectory());

        PopulateCombos();
        LoadSettingsToUi();
        RefreshHistory();
        SetStatus("Ready.");
        Closing += (_, _) =>
        {
            _ = _instance?.DisposeAsync();
            _uploadService.Dispose();
        };

        _ = RefreshEnvironmentAsync();
    }

    public AppConfig Config => _config;

    public void StartAfterShow(string[] args)
    {
        TryStartIpc();

        if (args.Length >= 2 && args[0] == "--capture" &&
            Enum.TryParse(args[1], ignoreCase: true, out CaptureMode mode))
        {
            Dispatcher.UIThread.Post(async () =>
            {
                await Task.Delay(350);
                await CaptureAsync(mode);
            });
        }
        else if (args.Length == 1 &&
                 ArgumentPath.ToLocalPath(args[0]) is { Length: > 0 } localPath &&
                 File.Exists(localPath) &&
                 IsImageFile(localPath))
        {
            Dispatcher.UIThread.Post(async () => await OpenEditorAsync(Path.GetFullPath(localPath)));
        }
    }

    private static bool IsImageFile(string path)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        return extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".ico";
    }

    private T C<T>(string name) where T : Control =>
        this.FindControl<T>(name) ?? throw new InvalidOperationException($"Missing control {name}.");

    private void TryStartIpc()
    {
        try
        {
            _instance = SingleInstance.Start(AppPaths.SocketFile, request =>
            {
                Dispatcher.UIThread.Post(() => _ = HandleIpcAsync(request));
                return Task.FromResult(new IpcResponse(true, "accepted"));
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Net.Sockets.SocketException)
        {
            AppLog.Error("Single-instance socket unavailable", ex);
        }
    }

    private async Task HandleIpcAsync(IpcRequest request)
    {
        try
        {
            switch (request.Command)
            {
                case "show":
                    ShowWindow();
                    break;
                case "capture" when Enum.TryParse(request.Mode, ignoreCase: true, out CaptureMode mode):
                    ShowWindow();
                    await CaptureAsync(mode);
                    break;
                case "open" when request.Path is { Length: > 0 } path && File.Exists(path) && IsImageFile(path):
                    await OpenEditorAsync(Path.GetFullPath(path));
                    break;
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("IPC command failed", ex);
            SetStatus("Command failed: " + ex.Message);
        }
    }

    private void ShowWindow()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void PopulateCombos()
    {
        _afterCaptureCombo.ItemsSource = new[]
        {
            "Edit in ShareX editor",
            "Copy to clipboard",
            "Save only",
            "Upload",
            "Pin to screen",
            "OCR text to clipboard",
        };
        _backendCombo.ItemsSource = new[] { "Automatic", "Desktop portal", "External tool" };
        _responseModeCombo.ItemsSource = new[] { "text (plain URL)", "json (path)" };

        _uploaderCombo.ItemsSource = _config.Uploaders.Select(u => u.Name).ToList();
        _uploaderCombo.SelectedIndex = Math.Max(0, _config.Uploaders.FindIndex(u => u.Id == _config.ActiveUploaderId));
    }

    private void OnNavCapture(object? sender, RoutedEventArgs e) => ShowPage(_capturePage, _navCapture);
    private void OnNavHistory(object? sender, RoutedEventArgs e) => ShowPage(_historyPage, _navHistory);
    private void OnNavSettings(object? sender, RoutedEventArgs e) => ShowPage(_settingsPage, _navSettings);
    private void OnNavAbout(object? sender, RoutedEventArgs e) => ShowPage(_aboutPage, _navAbout);

    private void ShowPage(Control page, Button nav)
    {
        _capturePage.IsVisible = ReferenceEquals(page, _capturePage);
        _historyPage.IsVisible = ReferenceEquals(page, _historyPage);
        _settingsPage.IsVisible = ReferenceEquals(page, _settingsPage);
        _aboutPage.IsVisible = ReferenceEquals(page, _aboutPage);

        foreach (Button button in new[] { _navCapture, _navHistory, _navSettings, _navAbout })
        {
            button.Classes.Remove("active");
        }

        nav.Classes.Add("active");
    }

    private async void OnOpenImage(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = "Open an image in the ShareX editor",
                AllowMultiple = false,
                FileTypeFilter = [Avalonia.Platform.Storage.FilePickerFileTypes.ImageAll],
            });

            if (files.Count > 0 && files[0].Path.LocalPath is { Length: > 0 } path)
            {
                await OpenEditorAsync(path);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Open image failed", ex);
            await Dialogs.ShowAsync(this, "Could not open image", ex.Message);
        }
    }

    private async void OnBrowseCaptureDir(object? sender, RoutedEventArgs e)
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions
            {
                Title = "Choose the capture library folder",
                AllowMultiple = false,
            });
            if (folders.Count > 0 && folders[0].Path.LocalPath is { Length: > 0 } path)
            {
                _captureDirBox.Text = path;
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Folder picker failed", ex);
        }
    }

    private void LoadSettingsToUi()
    {
        _settingsLoading = true;
        _captureDirBox.Text = _config.CaptureDirectory;
        _filenamePatternBox.Text = _config.FilenamePattern;
        _subfolderPatternBox.Text = _config.SubfolderPattern;
        _afterCaptureCombo.SelectedIndex = _config.AfterCapture switch
        {
            AfterCaptureAction.Edit => 0,
            AfterCaptureAction.Copy => 1,
            AfterCaptureAction.Save => 2,
            AfterCaptureAction.Upload => 3,
            AfterCaptureAction.Pin => 4,
            AfterCaptureAction.Ocr => 5,
            _ => 0,
        };
        _backendCombo.SelectedIndex = _config.CaptureBackend switch
        {
            CaptureBackend.Auto => 0,
            CaptureBackend.Portal => 1,
            CaptureBackend.External => 2,
            _ => 0,
        };
        _historyLimitBox.Value = _config.HistoryLimit;
        _currentUploaderIndex = _uploaderCombo.SelectedIndex;
        LoadUploaderFields(_currentUploaderIndex);
        _settingsLoading = false;
    }

    private void LoadUploaderFields(int index)
    {
        if (index < 0 || index >= _config.Uploaders.Count)
        {
            return;
        }

        UploaderSettings uploader = _config.Uploaders[index];
        _endpointBox.Text = uploader.Endpoint;
        _fieldNameBox.Text = uploader.FieldName;
        _headerNameBox.Text = uploader.HeaderName;
        _headerValueBox.Text = uploader.HeaderValue;
        _responseModeCombo.SelectedIndex = uploader.ResponseMode == "json" ? 1 : 0;
        _responsePathBox.Text = uploader.ResponsePath;
        _maxSizeBox.Value = uploader.MaxFileSizeMb;
        _currentUploaderIndex = index;
    }

    private void ApplyUploaderFields(int index)
    {
        if (index < 0 || index >= _config.Uploaders.Count)
        {
            return;
        }

        UploaderSettings uploader = _config.Uploaders[index];
        uploader.Endpoint = _endpointBox.Text?.Trim() ?? "";
        uploader.FieldName = string.IsNullOrWhiteSpace(_fieldNameBox.Text) ? "file" : _fieldNameBox.Text.Trim();
        uploader.HeaderName = _headerNameBox.Text?.Trim() ?? "";
        uploader.HeaderValue = _headerValueBox.Text ?? "";
        uploader.ResponseMode = _responseModeCombo.SelectedIndex == 1 ? "json" : "text";
        uploader.ResponsePath = _responsePathBox.Text?.Trim() ?? "";
        uploader.MaxFileSizeMb = (int)(_maxSizeBox.Value ?? 100);
    }

    private void OnUploaderChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_settingsLoading)
        {
            return;
        }

        ApplyUploaderFields(_currentUploaderIndex);
        LoadUploaderFields(_uploaderCombo.SelectedIndex);
    }

    private async void OnSaveSettings(object? sender, RoutedEventArgs e)
    {
        try
        {
            ApplyUploaderFields(_currentUploaderIndex);
            _config.CaptureDirectory = _captureDirBox.Text?.Trim() ?? "";
            _config.FilenamePattern = _filenamePatternBox.Text?.Trim() ?? "";
            _config.SubfolderPattern = _subfolderPatternBox.Text?.Trim() ?? "";
            _config.AfterCapture = _afterCaptureCombo.SelectedIndex switch
            {
                1 => AfterCaptureAction.Copy,
                2 => AfterCaptureAction.Save,
                3 => AfterCaptureAction.Upload,
                4 => AfterCaptureAction.Pin,
                5 => AfterCaptureAction.Ocr,
                _ => AfterCaptureAction.Edit,
            };
            _config.CaptureBackend = _backendCombo.SelectedIndex switch
            {
                1 => CaptureBackend.Portal,
                2 => CaptureBackend.External,
                _ => CaptureBackend.Auto,
            };
            _config.HistoryLimit = (int)(_historyLimitBox.Value ?? 500);
            if (_uploaderCombo.SelectedIndex >= 0 && _uploaderCombo.SelectedIndex < _config.Uploaders.Count)
            {
                _config.ActiveUploaderId = _config.Uploaders[_uploaderCombo.SelectedIndex].Id;
            }

            _config.Normalize();
            _configStore.Save(_config);
            _libraryText.Text = PathDisplay.ShortenHome(_config.ResolveCaptureDirectory());
            _captureDirBox.Text = _config.CaptureDirectory;
            _uploaderCombo.ItemsSource = _config.Uploaders.Select(u => u.Name).ToList();
            _uploaderCombo.SelectedIndex = _config.Uploaders.FindIndex(u => u.Id == _config.ActiveUploaderId);

            UploaderSettings? active = _config.FindUploader(_config.ActiveUploaderId);
            IReadOnlyList<string> errors = UploadService.Validate(active);
            SetStatus(errors.Count == 0
                ? "Settings saved."
                : "Settings saved. Uploader needs attention: " + string.Join(" ", errors));
            await RefreshEnvironmentAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("Save settings failed", ex);
            await Dialogs.ShowAsync(this, "Could not save settings", ex.Message);
        }
    }

    private async Task RefreshEnvironmentAsync()
    {
        try
        {
            bool portal = await PortalScreenshotBackend.IsAvailableAsync();
            _portalText.Text = portal
                ? "Available — the system capture overlay is used."
                : "Not available — an external screenshot tool is used.";
            _backendText.Text = _config.CaptureBackend switch
            {
                CaptureBackend.Portal => "Desktop portal (forced)",
                CaptureBackend.External => "External tool (forced)",
                _ => portal ? "Desktop portal (automatic)" : "External tool (automatic)",
            };
            _libraryText.Text = PathDisplay.ShortenHome(_config.ResolveCaptureDirectory());
            _hotkeyText.Text = _config.EnableGlobalShortcuts
                ? "Not installed — use Settings → Install GNOME shortcuts."
                : "Disabled.";
            _statusRightText.Text = portal ? "XDG portal" : "external capture";
        }
        catch (Exception ex)
        {
            AppLog.Error("Environment check failed", ex);
            _portalText.Text = "Check failed: " + ex.Message;
        }
    }

    private async void OnInstallShortcuts(object? sender, RoutedEventArgs e)
    {
        try
        {
            string executable = Environment.GetEnvironmentVariable("APPIMAGE") ?? Environment.ProcessPath ?? "";
            if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
            {
                await Dialogs.ShowAsync(this, "Shortcuts unavailable",
                    "The application executable could not be located. Run the AppImage to install shortcuts.");
                return;
            }

            IReadOnlyList<string> existing = await ReadGnomeCustomBindingsAsync();
            ShortcutPlan plan = GnomeShortcutInstaller.BuildPlan(
                executable,
                _config.Hotkeys.CaptureRegion,
                _config.Hotkeys.CaptureWindow,
                _config.Hotkeys.CaptureFullscreen,
                _config.Hotkeys.OpenEditor,
                existing);

            string preview = plan.Summary +
                "\n\nThe shortcuts call " + executable + " and do not replace other applications' shortcuts.";
            if (!await Dialogs.ShowAsync(this, "Install GNOME shortcuts", preview, confirm: true, monospace: true))
            {
                return;
            }

            (bool ok, string output) = await GnomeShortcutInstaller.ApplyAsync(plan);
            if (ok)
            {
                _hotkeyText.Text = "Installed — region Ctrl+Alt+4, window Ctrl+Alt+5, fullscreen Print.";
                SetStatus("GNOME shortcuts installed.");
                await Dialogs.ShowAsync(this, "Shortcuts installed", "The shortcuts were added to GNOME Settings → Keyboard → Custom Shortcuts.");
            }
            else
            {
                await Dialogs.ShowAsync(this, "Shortcuts not installed", output);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Install shortcuts failed", ex);
            await Dialogs.ShowAsync(this, "Shortcuts not installed", ex.Message);
        }
    }

    private static async Task<IReadOnlyList<string>> ReadGnomeCustomBindingsAsync()
    {
        try
        {
            var start = new ProcessStartInfo("gsettings")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            start.ArgumentList.Add("get");
            start.ArgumentList.Add("org.gnome.settings-daemon.plugins.media-keys");
            start.ArgumentList.Add("custom-keybindings");
            using var process = Process.Start(start);
            if (process is null)
            {
                return [];
            }

            string output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            return process.ExitCode == 0 ? GnomeShortcutInstaller.ParseExistingPaths(output) : [];
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return [];
        }
    }

    private async void OnRunSelfTest(object? sender, RoutedEventArgs e)
    {
        try
        {
            SelfTestReport report = await RunSelfTestAsync();
            await Dialogs.ShowAsync(this, "Self-test", report.ToText(), monospace: true);
            SetStatus(report.HasFailure ? "Self-test reported a failure." : "Self-test passed.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Self-test failed", ex);
            await Dialogs.ShowAsync(this, "Self-test failed", ex.Message);
        }
    }

    public Task<SelfTestReport> RunSelfTestAsync() =>
        SelfTest.RunAsync(new SelfTestContext
        {
            PortalCheck = PortalScreenshotBackend.IsAvailableAsync,
            EditorCheck = () => typeof(ShareX.ImageEditor.Presentation.Views.EditorWindow).Assembly.GetName().Name == "ShareX.ImageEditor",
            ClipboardCheck = () => TopLevel.GetTopLevel(this)?.Clipboard is not null,
            OcrCheck = () => OcrService.ModelsAvailable,
            AppImagePath = Environment.GetEnvironmentVariable("APPIMAGE"),
        });

    private void OnOpenConfigFolder(object? sender, RoutedEventArgs e) => OpenPath(AppPaths.ConfigDir);

    private void OnOpenLibrary(object? sender, RoutedEventArgs e)
    {
        string directory = _config.ResolveCaptureDirectory();
        Directory.CreateDirectory(directory);
        OpenPath(directory);
    }

    private void OpenPath(string path)
    {
        try
        {
            var start = new ProcessStartInfo("xdg-open")
            {
                UseShellExecute = false,
            };
            start.ArgumentList.Add(path);
            Process.Start(start);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            SetStatus("Could not open " + path);
        }
    }

    private void SetStatus(string message)
    {
        _statusText.Text = message;
        AppLog.Info(message);
    }

    private void SetBusy(bool busy, string? message = null)
    {
        _busyBar.IsVisible = busy;
        if (message is not null)
        {
            _statusText.Text = message;
        }
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value:0.#} {units[unit]}";
    }
}
