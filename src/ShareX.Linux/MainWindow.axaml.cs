using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using SkiaSharp;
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
    private readonly UrlShortenerService _shortenerService = new();
    private readonly CaptureService _captureService;
    private readonly RecordingService _recordingService;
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
    private readonly ScrollViewer _toolsPage;
    private readonly Button _navCapture;
    private readonly Button _navHistory;
    private readonly Button _navSettings;
    private readonly Button _navAbout;
    private readonly Button _navTools;

    private readonly NumericUpDown _delayBox;
    private readonly Button _autoCaptureButton;
    private readonly NumericUpDown _autoCaptureIntervalBox;
    private readonly TextBlock _autoCaptureHelp;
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
    private readonly CheckBox _chainCopyCheck;
    private readonly CheckBox _chainEditCheck;
    private readonly CheckBox _chainUploadCheck;
    private readonly CheckBox _chainPinCheck;
    private readonly CheckBox _chainOcrCheck;
    private readonly CheckBox _chainAskCheck;
    private readonly CheckBox _afterUploadShortenCheck;
    private readonly CheckBox _afterUploadCopyCheck;
    private readonly CheckBox _afterUploadOpenCheck;
    private readonly ComboBox _shortenerCombo;
    private readonly StackPanel _customShortenerPanel;
    private readonly ComboBox _shortenerMethodCombo;
    private readonly TextBox _shortenerEndpointBox;
    private readonly TextBox _shortenerUrlParameterBox;
    private readonly ComboBox _shortenerBodyModeCombo;
    private readonly ComboBox _shortenerResponseModeCombo;
    private readonly TextBox _shortenerResponsePathBox;
    private readonly TextBox _shortenerResultFormatBox;
    private readonly TextBox _shortenerHeaderNameBox;
    private readonly TextBox _shortenerHeaderValueBox;
    private readonly NumericUpDown _shortenerTimeoutBox;
    private readonly TextBox _clipboardFormatBox;
    private readonly TextBox _openUrlFormatBox;

    // Recording controls
    private readonly Button _recordButton;
    private readonly Button _recordCancelButton;
    private readonly ComboBox _recordFormatCombo;
    private readonly ComboBox _recordScopeCombo;
    private readonly Button _recordSelectRegionButton;
    private readonly Button _recordSelectWindowButton;
    private readonly TextBlock _recordHelpText;
    private readonly TextBlock _recordStatusText;
    private readonly TextBlock _recordTimerText;
    private readonly TextBlock _recordRegionText;
    private readonly ComboBox _recordAudioDeviceCombo;
    private readonly TextBlock _recordAudioHelp;
    private readonly TextBlock _regionText;

    // Tool page state
    private string? _toolImagePath;
    private string? _toolResultPath;

    // Recording scope state
    private RecordingScope _recordingScope = RecordingScope.Fullscreen;
    private SKRectI? _recordingRegion;
    private string? _recordingAudioDevice;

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
        _toolsPage = C<ScrollViewer>("ToolsPage");
        _navCapture = C<Button>("NavCapture");
        _navHistory = C<Button>("NavHistory");
        _navSettings = C<Button>("NavSettings");
        _navAbout = C<Button>("NavAbout");
        _navTools = C<Button>("NavTools");
        _delayBox = C<NumericUpDown>("DelayBox");
        _autoCaptureButton = C<Button>("AutoCaptureButton");
        _autoCaptureIntervalBox = C<NumericUpDown>("AutoCaptureIntervalBox");
        _autoCaptureHelp = C<TextBlock>("AutoCaptureHelp");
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
        _chainCopyCheck = C<CheckBox>("ChainCopyCheck");
        _chainEditCheck = C<CheckBox>("ChainEditCheck");
        _chainUploadCheck = C<CheckBox>("ChainUploadCheck");
        _chainPinCheck = C<CheckBox>("ChainPinCheck");
        _chainOcrCheck = C<CheckBox>("ChainOcrCheck");
        _chainAskCheck = C<CheckBox>("ChainAskCheck");
        _responsePathBox = C<TextBox>("ResponsePathBox");
        _maxSizeBox = C<NumericUpDown>("MaxSizeBox");
        _afterUploadShortenCheck = C<CheckBox>("AfterUploadShortenCheck");
        _afterUploadCopyCheck = C<CheckBox>("AfterUploadCopyCheck");
        _afterUploadOpenCheck = C<CheckBox>("AfterUploadOpenCheck");
        _shortenerCombo = C<ComboBox>("ShortenerCombo");
        _customShortenerPanel = C<StackPanel>("CustomShortenerPanel");
        _shortenerMethodCombo = C<ComboBox>("ShortenerMethodCombo");
        _shortenerEndpointBox = C<TextBox>("ShortenerEndpointBox");
        _shortenerUrlParameterBox = C<TextBox>("ShortenerUrlParameterBox");
        _shortenerBodyModeCombo = C<ComboBox>("ShortenerBodyModeCombo");
        _shortenerResponseModeCombo = C<ComboBox>("ShortenerResponseModeCombo");
        _shortenerResponsePathBox = C<TextBox>("ShortenerResponsePathBox");
        _shortenerResultFormatBox = C<TextBox>("ShortenerResultFormatBox");
        _shortenerHeaderNameBox = C<TextBox>("ShortenerHeaderNameBox");
        _shortenerHeaderValueBox = C<TextBox>("ShortenerHeaderValueBox");
        _shortenerTimeoutBox = C<NumericUpDown>("ShortenerTimeoutBox");
        _clipboardFormatBox = C<TextBox>("ClipboardFormatBox");
        _openUrlFormatBox = C<TextBox>("OpenUrlFormatBox");

        _recordButton = C<Button>("RecordButton");
        _recordCancelButton = C<Button>("RecordCancelButton");
        _recordFormatCombo = C<ComboBox>("RecordFormatCombo");
        _recordHelpText = C<TextBlock>("RecordHelpText");
        _recordStatusText = C<TextBlock>("RecordStatusText");
        _recordTimerText = C<TextBlock>("RecordTimerText");
        _recordScopeCombo = C<ComboBox>("RecordScopeCombo");
        _recordSelectRegionButton = C<Button>("RecordSelectRegionButton");
        _recordSelectWindowButton = C<Button>("RecordSelectWindowButton");
        _recordRegionText = C<TextBlock>("RecordRegionText");
        _recordAudioDeviceCombo = C<ComboBox>("RecordAudioDeviceCombo");
        _recordAudioHelp = C<TextBlock>("RecordAudioHelp");
        _regionText = C<TextBlock>("RegionText");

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
        _recordingService = new RecordingService(() => _config, _history);
        _recordFormatCombo.SelectedIndex = _config.RecordAsGif ? 1 : 0;
        _recordFormatCombo.SelectionChanged += (_, _) =>
        {
            _config.RecordAsGif = _recordFormatCombo.SelectedIndex == 1;
            try { _configStore.Save(_config); }
            catch (Exception ex) { AppLog.Error("Save recording format failed", ex); }
        };
        UpdateRecordingAvailability();
        PopulateAudioDevices();
        Closing += OnRecordingWindowClosing;
        if (X11CaptureBackend.ScrollingUnavailableReason is { } scrollingUnavailable)
        {
            C<Button>("ScrollingButton").IsEnabled = false;
            C<TextBlock>("ScrollingHelp").Text = scrollingUnavailable;
        }
        if (X11CaptureBackend.MonitorUnavailableReason is { } monitorUnavailable)
        {
            C<Button>("ActiveMonitorButton").IsEnabled = C<Button>("SelectMonitorButton").IsEnabled = false;
            C<TextBlock>("MonitorHelp").Text = monitorUnavailable;
        }

        _versionText.Text = "v" + AppInfo.Version;
        _aboutVersionText.Text = AppInfo.VersionLine;
        _libraryText.Text = PathDisplay.ShortenHome(_config.ResolveCaptureDirectory());

        PopulateCombos();
        LoadSettingsToUi();
        UpdateRegionText();
        RefreshHistory();
        SetStatus("Ready.");
        Closed += (_, _) =>
        {
            _autoCaptureTimer?.Stop();
            _ = _instance?.DisposeAsync();
            _uploadService.Dispose();
            _shortenerService.Dispose();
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
        // Do not surface a ShareX window or start another capture over the scrolling target.
        if (_scrolling)
        {
            return;
        }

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
            "Ask after each capture",
        };
        _backendCombo.ItemsSource = new[] { "Automatic", "Desktop portal", "External tool" };
        _responseModeCombo.ItemsSource = new[] { "text (plain URL)", "json (path)" };
        _shortenerCombo.ItemsSource = new[] { "is.gd", "v.gd", "TinyURL", "Custom" };
        _shortenerMethodCombo.ItemsSource = new[] { "GET", "POST" };
        _shortenerBodyModeCombo.ItemsSource = new[] { "form", "json", "query", "none" };
        _shortenerResponseModeCombo.ItemsSource = new[] { "text", "json" };

        _uploaderCombo.ItemsSource = _config.Uploaders.Select(u => u.Name).ToList();
        _uploaderCombo.SelectedIndex = Math.Max(0, _config.Uploaders.FindIndex(u => u.Id == _config.ActiveUploaderId));
    }

    private void OnNavCapture(object? sender, RoutedEventArgs e) => ShowPage(_capturePage, _navCapture);
    private void OnNavHistory(object? sender, RoutedEventArgs e) => ShowPage(_historyPage, _navHistory);
    private void OnNavSettings(object? sender, RoutedEventArgs e) => ShowPage(_settingsPage, _navSettings);
    private void OnNavAbout(object? sender, RoutedEventArgs e) => ShowPage(_aboutPage, _navAbout);
    private void OnNavTools(object? sender, RoutedEventArgs e) => ShowPage(_toolsPage, _navTools);

    private void ShowPage(Control page, Button nav)
    {
        if (_recordingCancel is not null && !ReferenceEquals(page, _capturePage))
        {
            return;
        }

        _capturePage.IsVisible = ReferenceEquals(page, _capturePage);
        _historyPage.IsVisible = ReferenceEquals(page, _historyPage);
        _settingsPage.IsVisible = ReferenceEquals(page, _settingsPage);
        _aboutPage.IsVisible = ReferenceEquals(page, _aboutPage);
        _toolsPage.IsVisible = ReferenceEquals(page, _toolsPage);

        foreach (Button button in new[] { _navCapture, _navHistory, _navSettings, _navAbout, _navTools })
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
        _autoCaptureIntervalBox.Value = _config.AutoCaptureIntervalSeconds;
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
            AfterCaptureAction.Ask => 6,
            _ => 0,
        };
        _chainCopyCheck.IsChecked = _config.AfterCaptureChain.Contains(AfterCaptureAction.Copy);
        _chainEditCheck.IsChecked = _config.AfterCaptureChain.Contains(AfterCaptureAction.Edit);
        _chainUploadCheck.IsChecked = _config.AfterCaptureChain.Contains(AfterCaptureAction.Upload);
        _chainPinCheck.IsChecked = _config.AfterCaptureChain.Contains(AfterCaptureAction.Pin);
        _chainOcrCheck.IsChecked = _config.AfterCaptureChain.Contains(AfterCaptureAction.Ocr);
        _chainAskCheck.IsChecked = _config.AfterCaptureChain.Contains(AfterCaptureAction.Ask);
        LoadAfterUploadSettingsToUi();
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

    private void LoadAfterUploadSettingsToUi()
    {
        UrlShortenerSettings shortener = _config.Shortener;
        _afterUploadShortenCheck.IsChecked = _config.AfterUploadChain.Contains(AfterUploadAction.ShortenUrl);
        _afterUploadCopyCheck.IsChecked = _config.AfterUploadChain.Contains(AfterUploadAction.CopyUrl);
        _afterUploadOpenCheck.IsChecked = _config.AfterUploadChain.Contains(AfterUploadAction.OpenUrl);

        _shortenerCombo.SelectedIndex = shortener.Id switch
        {
            UrlShortenerIds.VGd => 1,
            UrlShortenerIds.TinyUrl => 2,
            UrlShortenerIds.Custom => 3,
            _ => 0,
        };
        _customShortenerPanel.IsVisible = shortener.Id == UrlShortenerIds.Custom;

        _shortenerEndpointBox.Text = shortener.Custom.Endpoint;
        _shortenerMethodCombo.SelectedIndex = shortener.Custom.Method == "GET" ? 0 : 1;
        _shortenerUrlParameterBox.Text = shortener.Custom.UrlParameterName;
        _shortenerBodyModeCombo.SelectedIndex = shortener.Custom.BodyMode switch
        {
            "json" => 1,
            "query" => 2,
            "none" => 3,
            _ => 0,
        };
        _shortenerResponseModeCombo.SelectedIndex = shortener.Custom.ResponseMode == "json" ? 1 : 0;
        _shortenerResponsePathBox.Text = shortener.Custom.ResponsePath;
        _shortenerResultFormatBox.Text = shortener.Custom.ResultUrlFormat;
        _shortenerHeaderNameBox.Text = shortener.Custom.HeaderName;
        _shortenerHeaderValueBox.Text = shortener.Custom.HeaderValue;
        _shortenerTimeoutBox.Value = shortener.TimeoutSeconds;
        _clipboardFormatBox.Text = shortener.ClipboardFormat;
        _openUrlFormatBox.Text = shortener.OpenUrlFormat;
    }

    private void ApplyAfterUploadSettingsFromUi()
    {
        var chain = new List<AfterUploadAction>();
        if (_afterUploadShortenCheck.IsChecked == true) chain.Add(AfterUploadAction.ShortenUrl);
        if (_afterUploadCopyCheck.IsChecked == true) chain.Add(AfterUploadAction.CopyUrl);
        if (_afterUploadOpenCheck.IsChecked == true) chain.Add(AfterUploadAction.OpenUrl);
        _config.AfterUploadChain = chain;

        _config.Shortener.Id = _shortenerCombo.SelectedIndex switch
        {
            1 => UrlShortenerIds.VGd,
            2 => UrlShortenerIds.TinyUrl,
            3 => UrlShortenerIds.Custom,
            _ => UrlShortenerIds.IsGd,
        };
        _config.Shortener.Custom.Endpoint = _shortenerEndpointBox.Text?.Trim() ?? "";
        _config.Shortener.Custom.Method = _shortenerMethodCombo.SelectedIndex == 0 ? "GET" : "POST";
        _config.Shortener.Custom.UrlParameterName =
            string.IsNullOrWhiteSpace(_shortenerUrlParameterBox.Text) ? "url" : _shortenerUrlParameterBox.Text.Trim();
        _config.Shortener.Custom.BodyMode = _shortenerBodyModeCombo.SelectedIndex switch
        {
            1 => "json",
            2 => "query",
            3 => "none",
            _ => "form",
        };
        _config.Shortener.Custom.ResponseMode = _shortenerResponseModeCombo.SelectedIndex == 1 ? "json" : "text";
        _config.Shortener.Custom.ResponsePath = _shortenerResponsePathBox.Text?.Trim() ?? "";
        _config.Shortener.Custom.ResultUrlFormat = _shortenerResultFormatBox.Text ?? "$result";
        _config.Shortener.Custom.HeaderName = _shortenerHeaderNameBox.Text?.Trim() ?? "";
        _config.Shortener.Custom.HeaderValue = _shortenerHeaderValueBox.Text ?? "";
        _config.Shortener.TimeoutSeconds = (int)(_shortenerTimeoutBox.Value ?? 15);
        _config.Shortener.ClipboardFormat = _clipboardFormatBox.Text ?? "$result";
        _config.Shortener.OpenUrlFormat = _openUrlFormatBox.Text ?? "$result";
        _config.Shortener.Normalize();
    }

    private void OnShortenerChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_settingsLoading)
        {
            return;
        }

        _customShortenerPanel.IsVisible = _shortenerCombo.SelectedIndex == 3;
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
            ApplyAfterUploadSettingsFromUi();
            _config.CaptureDirectory = _captureDirBox.Text?.Trim() ?? "";
            _config.AutoCaptureIntervalSeconds = (int)(_autoCaptureIntervalBox.Value ?? 10);
            _config.FilenamePattern = _filenamePatternBox.Text?.Trim() ?? "";
            _config.SubfolderPattern = _subfolderPatternBox.Text?.Trim() ?? "";
            _config.AfterCapture = _afterCaptureCombo.SelectedIndex switch
            {
                1 => AfterCaptureAction.Copy,
                2 => AfterCaptureAction.Save,
                3 => AfterCaptureAction.Upload,
                4 => AfterCaptureAction.Pin,
                5 => AfterCaptureAction.Ocr,
                6 => AfterCaptureAction.Ask,
                _ => AfterCaptureAction.Edit,
            };
            var chain = new List<AfterCaptureAction>();
            if (_chainCopyCheck.IsChecked == true) chain.Add(AfterCaptureAction.Copy);
            if (_chainEditCheck.IsChecked == true) chain.Add(AfterCaptureAction.Edit);
            if (_chainUploadCheck.IsChecked == true) chain.Add(AfterCaptureAction.Upload);
            if (_chainPinCheck.IsChecked == true) chain.Add(AfterCaptureAction.Pin);
            if (_chainOcrCheck.IsChecked == true) chain.Add(AfterCaptureAction.Ocr);
            if (_chainAskCheck.IsChecked == true) chain.Add(AfterCaptureAction.Ask);
            _config.AfterCaptureChain = chain;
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
            LoadAfterUploadSettingsToUi();

            UploaderSettings? active = _config.FindUploader(_config.ActiveUploaderId);
            IReadOnlyList<string> errors = UploadService.Validate(active);
            IReadOnlyList<string> shortenerErrors = UrlShortenerService.Validate(_config.Shortener);
            if (shortenerErrors.Count > 0)
            {
                errors = [.. errors, .. shortenerErrors];
            }

            SetStatus(errors.Count == 0
                ? "Settings saved."
                : "Settings saved. Settings need attention: " + string.Join(" ", errors));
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

    private static void OpenValidatedUrl(string url)
    {
        Uri uri;
        try
        {
            uri = UrlPolicy.ParseAndValidate(url, nameof(url));
        }
        catch (ArgumentException ex)
        {
            throw new InvalidOperationException(
                "The URL to open must use HTTPS (plain HTTP is allowed only for loopback).", ex);
        }

        try
        {
            var start = new ProcessStartInfo(uri.AbsoluteUri)
            {
                UseShellExecute = true,
            };
            Process.Start(start)?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            throw new InvalidOperationException("Could not open " + uri.AbsoluteUri, ex);
        }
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

    // ---- Tools page ----
    private async void OnToolOpenImage(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = "Open an image to process",
                AllowMultiple = false,
                FileTypeFilter = [Avalonia.Platform.Storage.FilePickerFileTypes.ImageAll],
            });
            if (files.Count > 0 && files[0].Path.LocalPath is { Length: > 0 } path)
            {
                _toolImagePath = path;
                _toolResultPath = null;
                ToolImagePathText.Text = path;
                ToolResultPanel.IsVisible = false;
                ToolResultText.Text = "";
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Open image for tools failed", ex);
            await Dialogs.ShowAsync(this, "Could not open image", ex.Message);
        }
    }

    private bool RequiresToolImage(out string path)
    {
        path = _toolImagePath ?? "";
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            ToolResultText.Text = "Open an image first.";
            ToolResultPanel.IsVisible = false;
            return false;
        }
        return true;
    }

    private async Task<string?> PickOutputFile(string suggestedName, string defaultExtension)
    {
        var fileTypes = new Avalonia.Platform.Storage.FilePickerFileType("Image")
        {
            Patterns = [$".{defaultExtension}", ".png", ".jpg", ".webp", ".bmp"],
        };
        var file = await StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = "Save processed image",
            SuggestedFileName = suggestedName,
            FileTypeChoices = [fileTypes],
            DefaultExtension = defaultExtension,
        });
        return file?.Path.LocalPath;
    }

    private void ShowToolResult(string message, params (string Key, string Value)[] detail)
    {
        ToolResultPanel.IsVisible = true;
        ToolResultDetail.Children.Clear();
        ToolResultDetail.Children.Add(new TextBlock { Text = message, Classes = { "muted" } });
        string? outputPath = null;
        foreach ((string key, string value) in detail)
        {
            ToolResultDetail.Children.Add(new TextBlock { Text = $"{key}: {value}", Classes = { "muted" } });
            if (key == "Output")
            {
                outputPath = value;
            }
        }
        _toolResultPath = outputPath;
        ToolResultText.Text = "Done.";
    }

    private async void OnToolHash(object? sender, RoutedEventArgs e)
    {
        if (!RequiresToolImage(out var path)) return;
        try
        {
            var hash = ShareX.Linux.Core.Tools.FileTools.ComputeHashes(path);
            ShowToolResult("Hashes computed.", ("SHA-256", hash.Sha256), ("SHA-1", hash.Sha1), ("MD5", hash.Md5), ("Size", $"{hash.SizeBytes:N0} bytes"));
        }
        catch (Exception ex)
        {
            AppLog.Error("Hash failed", ex);
            await Dialogs.ShowAsync(this, "Hash failed", ex.Message);
        }
    }

    private async void OnToolConvert(object? sender, RoutedEventArgs e)
    {
        if (!RequiresToolImage(out var input)) return;
        var output = await PickOutputFile(Path.GetFileNameWithoutExtension(input) + "-converted", "png");
        if (output is null) return;
        try
        {
            ShareX.Linux.Core.Tools.FileTools.ConvertImage(input, output);
            ShowToolResult("Image converted.", ("Output", output));
        }
        catch (Exception ex)
        {
            AppLog.Error("Convert failed", ex);
            await Dialogs.ShowAsync(this, "Convert failed", ex.Message);
        }
    }

    private async void OnToolResize(object? sender, RoutedEventArgs e)
    {
        if (!RequiresToolImage(out var input)) return;
        var dims = await PromptIntsAsync("Resize", "Width", "Height");
        if (dims is null) return;
        var output = await PickOutputFile(Path.GetFileNameWithoutExtension(input) + "-resized", "png");
        if (output is null) return;
        try
        {
            ShareX.Linux.Core.Tools.FileTools.ResizeImage(input, output, dims.Value.Item1, dims.Value.Item2);
            ShowToolResult("Image resized.", ("Output", output));
        }
        catch (Exception ex)
        {
            AppLog.Error("Resize failed", ex);
            await Dialogs.ShowAsync(this, "Resize failed", ex.Message);
        }
    }

    private async void OnToolRotate(object? sender, RoutedEventArgs e)
    {
        if (!RequiresToolImage(out var input)) return;
        var degrees = await PromptIntAsync("Rotate", "Degrees (90/180/270)");
        if (degrees is null) return;
        var output = await PickOutputFile(Path.GetFileNameWithoutExtension(input) + "-rotated", "png");
        if (output is null) return;
        try
        {
            ShareX.Linux.Core.Tools.FileTools.RotateImage(input, output, degrees.Value);
            ShowToolResult("Image rotated.", ("Output", output));
        }
        catch (Exception ex)
        {
            AppLog.Error("Rotate failed", ex);
            await Dialogs.ShowAsync(this, "Rotate failed", ex.Message);
        }
    }

    private async void OnToolFlip(object? sender, RoutedEventArgs e)
    {
        if (!RequiresToolImage(out var input)) return;
        var horizontal = await PromptChoiceAsync("Flip", new[] { "Horizontal", "Vertical" }) is 0;
        var output = await PickOutputFile(Path.GetFileNameWithoutExtension(input) + "-flipped", "png");
        if (output is null) return;
        try
        {
            ShareX.Linux.Core.Tools.FileTools.FlipImage(input, output, horizontal);
            ShowToolResult("Image flipped.", ("Output", output));
        }
        catch (Exception ex)
        {
            AppLog.Error("Flip failed", ex);
            await Dialogs.ShowAsync(this, "Flip failed", ex.Message);
        }
    }

    private async void OnToolCrop(object? sender, RoutedEventArgs e)
    {
        if (!RequiresToolImage(out var input)) return;
        var x = await PromptIntAsync("Crop", "X");
        if (x is null) return;
        var y = await PromptIntAsync("Crop", "Y");
        if (y is null) return;
        var w = await PromptIntAsync("Crop", "Width");
        if (w is null) return;
        var h = await PromptIntAsync("Crop", "Height");
        if (h is null) return;
        var output = await PickOutputFile(Path.GetFileNameWithoutExtension(input) + "-cropped", "png");
        if (output is null) return;
        try
        {
            ShareX.Linux.Core.Tools.FileTools.CropImage(input, output, x.Value, y.Value, w.Value, h.Value);
            ShowToolResult("Image cropped.", ("Output", output));
        }
        catch (Exception ex)
        {
            AppLog.Error("Crop failed", ex);
            await Dialogs.ShowAsync(this, "Crop failed", ex.Message);
        }
    }

    private async void OnToolThumbnail(object? sender, RoutedEventArgs e)
    {
        if (!RequiresToolImage(out var input)) return;
        var max = await PromptIntAsync("Thumbnail", "Max dimension");
        if (max is null) return;
        var output = await PickOutputFile(Path.GetFileNameWithoutExtension(input) + "-thumb", "png");
        if (output is null) return;
        try
        {
            ShareX.Linux.Core.Tools.FileTools.ThumbnailImage(input, output, max.Value);
            ShowToolResult("Thumbnail created.", ("Output", output));
        }
        catch (Exception ex)
        {
            AppLog.Error("Thumbnail failed", ex);
            await Dialogs.ShowAsync(this, "Thumbnail failed", ex.Message);
        }
    }

    private async void OnToolColorSample(object? sender, RoutedEventArgs e)
    {
        if (!RequiresToolImage(out var input)) return;
        var x = await PromptIntAsync("Color sample", "X");
        if (x is null) return;
        var y = await PromptIntAsync("Color sample", "Y");
        if (y is null) return;
        try
        {
            var sample = ShareX.Linux.Core.Tools.ColorTools.SampleFile(input, x.Value, y.Value);
            await _clipboard.SetTextAsync(sample.Hex);
            ShowToolResult("Color sampled (copied to clipboard).", ("Color", sample.Hex), ("RGBA", $"({sample.R}, {sample.G}, {sample.B}, {sample.A})"));
        }
        catch (Exception ex)
        {
            AppLog.Error("Color sample failed", ex);
            await Dialogs.ShowAsync(this, "Color sample failed", ex.Message);
        }
    }

    private async void OnToolCombine(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = "Choose images to combine (in order)",
                AllowMultiple = true,
                FileTypeFilter = [Avalonia.Platform.Storage.FilePickerFileTypes.ImageAll],
            });
            var paths = files.Select(f => f.Path.LocalPath).Where(p => !string.IsNullOrEmpty(p)).ToList();
            if (paths.Count < 2)
            {
                ToolResultText.Text = "Combine needs at least two images.";
                return;
            }
            int? layout = await PromptChoiceAsync("Combine layout", new[] { "Horizontal (side by side)", "Vertical (stacked)" });
            if (layout is null) return;
            string? output = await PickOutputFile("combined", "png");
            if (output is null) return;
            ShareX.Linux.Core.Tools.FileTools.CombineImages(paths, output, vertical: layout == 1);
            ShowToolResult("Images combined.", ("Output", output));
        }
        catch (Exception ex)
        {
            AppLog.Error("Combine failed", ex);
            await Dialogs.ShowAsync(this, "Combine failed", ex.Message);
        }
    }

    private async void OnToolSplit(object? sender, RoutedEventArgs e)
    {
        if (!RequiresToolImage(out var input)) return;
        var grid = await PromptIntsAsync("Split grid", "Rows", "Columns");
        if (grid is null) return;
        string? output = await PickOutputFile(Path.GetFileNameWithoutExtension(input) + "-split", "png");
        if (output is null) return;
        try
        {
            IReadOnlyList<string> tiles = ShareX.Linux.Core.Tools.FileTools.SplitImage(input, output, grid.Value.Item1, grid.Value.Item2);
            ShowToolResult($"Split into {tiles.Count} tiles.", ("First tile", tiles.FirstOrDefault() ?? output));
        }
        catch (Exception ex)
        {
            AppLog.Error("Split failed", ex);
            await Dialogs.ShowAsync(this, "Split failed", ex.Message);
        }
    }

    private async void OnToolWatermark(object? sender, RoutedEventArgs e)
    {
        if (!RequiresToolImage(out var input)) return;
        string? text = await PromptTextAsync("Watermark", "Text");
        if (string.IsNullOrWhiteSpace(text)) return;
        int? positionIndex = await PromptChoiceAsync("Watermark position",
            new[] { "Bottom right", "Bottom left", "Top right", "Top left", "Center" });
        if (positionIndex is null) return;
        string[] positions = ["bottom-right", "bottom-left", "top-right", "top-left", "center"];
        string? output = await PickOutputFile(Path.GetFileNameWithoutExtension(input) + "-watermark", "png");
        if (output is null) return;
        try
        {
            ShareX.Linux.Core.Tools.FileTools.WatermarkImage(input, output, text, positions[positionIndex.Value]);
            ShowToolResult("Watermark added.", ("Output", output));
        }
        catch (Exception ex)
        {
            AppLog.Error("Watermark failed", ex);
            await Dialogs.ShowAsync(this, "Watermark failed", ex.Message);
        }
    }

    private async void OnToolBeautify(object? sender, RoutedEventArgs e)
    {
        if (!RequiresToolImage(out var input)) return;
        string? output = await PickOutputFile(Path.GetFileNameWithoutExtension(input) + "-beautified", "png");
        if (output is null) return;
        try
        {
            ShareX.Linux.Core.Tools.FileTools.BeautifyImage(input, output);
            ShowToolResult("Image beautified.", ("Output", output));
        }
        catch (Exception ex)
        {
            AppLog.Error("Beautify failed", ex);
            await Dialogs.ShowAsync(this, "Beautify failed", ex.Message);
        }
    }

    private async void OnToolIcon(object? sender, RoutedEventArgs e)
    {
        if (!RequiresToolImage(out var input)) return;
        string? output = await PickOutputFile(Path.GetFileNameWithoutExtension(input) + ".ico", "ico");
        if (output is null) return;
        try
        {
            IReadOnlyList<int> sizes = ShareX.Linux.Core.Tools.FileTools.ConvertToIcon(input, output);
            ShowToolResult($"Icon with {sizes.Count} sizes written.", ("Output", output));
        }
        catch (Exception ex)
        {
            AppLog.Error("Icon conversion failed", ex);
            await Dialogs.ShowAsync(this, "Icon conversion failed", ex.Message);
        }
    }

    private async void OnToolCompare(object? sender, RoutedEventArgs e)
    {
        if (!RequiresToolImage(out var first)) return;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = "Choose the second image to compare",
                AllowMultiple = false,
                FileTypeFilter = [Avalonia.Platform.Storage.FilePickerFileTypes.ImageAll],
            });
            if (files.Count == 0 || files[0].Path.LocalPath is not { Length: > 0 } second) return;
            string? diff = await PickOutputFile(Path.GetFileNameWithoutExtension(first) + "-diff", "png");
            if (diff is null) return;
            ShareX.Linux.Core.Tools.FileTools.ImageCompareResult result =
                ShareX.Linux.Core.Tools.FileTools.CompareImages(first, second, diff);
            ShowToolResult($"{result.DiffPixels} of {result.TotalPixels} pixels differ ({result.DiffPercent:0.##}%).",
                ("Output", diff));
        }
        catch (Exception ex)
        {
            AppLog.Error("Compare failed", ex);
            await Dialogs.ShowAsync(this, "Compare failed", ex.Message);
        }
    }

    private async void OnToolIndexFolder(object? sender, RoutedEventArgs e)
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions
            {
                Title = "Choose a folder to index",
                AllowMultiple = false,
            });
            if (folders.Count == 0 || folders[0].Path.LocalPath is not { Length: > 0 } folder) return;
            string? output = await PickOutputFile("index", "html");
            if (output is null) return;
            int count = ShareX.Linux.Core.Tools.FileTools.BuildIndexHtml(folder, output);
            ShowToolResult($"Index with {count} images written.", ("Output", output));
        }
        catch (Exception ex)
        {
            AppLog.Error("Index folder failed", ex);
            await Dialogs.ShowAsync(this, "Index folder failed", ex.Message);
        }
    }

    private async void OnToolMetadata(object? sender, RoutedEventArgs e)
    {
        if (!RequiresToolImage(out var input)) return;
        try
        {
            ShareX.Linux.Core.Tools.FileTools.ImageMetadata meta =
                ShareX.Linux.Core.Tools.FileTools.ReadMetadata(input);
            ShowToolResult("Image metadata.",
                ("Dimensions", $"{meta.Width}x{meta.Height}"),
                ("Format", meta.Format),
                ("Color", meta.ColorType),
                ("Alpha", meta.HasAlpha ? "yes" : "no"),
                ("Size", $"{meta.SizeBytes} bytes"));
        }
        catch (Exception ex)
        {
            AppLog.Error("Metadata failed", ex);
            await Dialogs.ShowAsync(this, "Metadata failed", ex.Message);
        }
    }

    private async void OnToolAnalyze(object? sender, RoutedEventArgs e)
    {
        if (!RequiresToolImage(out var input)) return;
        try
        {
            ShareX.Linux.Core.Tools.FileTools.ImageAnalysis analysis =
                ShareX.Linux.Core.Tools.FileTools.AnalyzeImage(input);
            ShowToolResult("Image analysis.",
                ("Dimensions", $"{analysis.Width}x{analysis.Height}"),
                ("Average", analysis.AverageHex),
                ("Luma", $"{analysis.AverageLuma:0.##} (min {analysis.MinLuma:0.##}, max {analysis.MaxLuma:0.##})"),
                ("Transparent", $"{analysis.TransparentPixels} px"));
        }
        catch (Exception ex)
        {
            AppLog.Error("Analyze failed", ex);
            await Dialogs.ShowAsync(this, "Analyze failed", ex.Message);
        }
    }

    private async void OnToolOpenResult(object? sender, RoutedEventArgs e)
    {
        if (_toolResultPath is not null && File.Exists(_toolResultPath)) OpenPath(_toolResultPath);
    }

    private async void OnToolCopyResultPath(object? sender, RoutedEventArgs e)
    {
        if (_toolResultPath is not null)
        {
            await _clipboard.SetTextAsync(_toolResultPath);
            SetStatus("Result path copied.");
        }
    }

    private async Task<bool?> InputDialog(string title, Control content, Button ok, Button cancel)
    {
        var dlg = new Window
        {
            Title = title,
            Width = 420,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Content = new StackPanel
            {
                Spacing = 10,
                Margin = new Thickness(20),
                Children =
                {
                    content,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 10,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Children = { cancel, ok },
                    },
                },
            },
        };
        ok.Click += (_, _) => dlg.Close(true);
        cancel.Click += (_, _) => dlg.Close(false);
        return await dlg.ShowDialog<bool?>(this);
    }

    private async Task<int?> PromptIntAsync(string title, string label)
    {
        var v = new NumericUpDown { Minimum = 1, Maximum = 20000, Value = 100, Width = 140 };
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.SemiBold });
        content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { new TextBlock { Text = label + ":", VerticalAlignment = VerticalAlignment.Center, Width = 100 }, v } });
        var ok = new Button { Content = "OK" };
        var cancel = new Button { Content = "Cancel" };
        bool? pressed = await InputDialog(title, content, ok, cancel);
        return pressed == true ? (int?)v.Value : null;
    }

    private async Task<string?> PromptTextAsync(string title, string label)
    {
        var box = new TextBox { Width = 260 };
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.SemiBold });
        content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { new TextBlock { Text = label + ":", VerticalAlignment = VerticalAlignment.Center, Width = 100 }, box } });
        var ok = new Button { Content = "OK" };
        var cancel = new Button { Content = "Cancel" };
        bool? pressed = await InputDialog(title, content, ok, cancel);
        return pressed == true ? box.Text?.Trim() : null;
    }

    private async Task<(int, int)?> PromptIntsAsync(string title, string label1, string label2)
    {
        var v1 = new NumericUpDown { Minimum = 1, Maximum = 20000, Value = 100, Width = 140 };
        var v2 = new NumericUpDown { Minimum = 1, Maximum = 20000, Value = 100, Width = 140 };
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.SemiBold });
        content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { new TextBlock { Text = label1 + ":", VerticalAlignment = VerticalAlignment.Center, Width = 100 }, v1 } });
        content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { new TextBlock { Text = label2 + ":", VerticalAlignment = VerticalAlignment.Center, Width = 100 }, v2 } });
        var ok = new Button { Content = "OK" };
        var cancel = new Button { Content = "Cancel" };
        bool? pressed = await InputDialog(title, content, ok, cancel);
        if (pressed != true) return null;
        int? a = (int?)v1.Value;
        int? b = (int?)v2.Value;
        return a is { } aa && b is { } bb ? (aa, bb) : null;
    }

    private async Task<int?> PromptChoiceAsync(string title, string[] choices)
    {
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.SemiBold });
        int? result = null;
        var dlg = new Window
        {
            Title = title,
            Width = 400,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Content = panel,
        };
        foreach (var c in choices)
        {
            var b = new Button { Content = c, HorizontalAlignment = HorizontalAlignment.Stretch };
            b.Click += (_, _) => { result = Array.IndexOf(choices, c); dlg.Close(true); };
            panel.Children.Add(b);
        }
        var cancel = new Button { Content = "Cancel" };
        cancel.Click += (_, _) => dlg.Close(false);
        panel.Children.Add(cancel);
        bool? pressed = await dlg.ShowDialog<bool?>(this);
        return pressed == true ? result : null;
    }

    private void PopulateAudioDevices()
    {
        _recordAudioDeviceCombo.Items.Clear();
        _recordAudioDeviceCombo.Items.Add("None");
        _recordAudioDeviceCombo.SelectedIndex = 0;

        foreach (string device in RecordingService.EnumerateAlsaCaptureDevices())
        {
            _recordAudioDeviceCombo.Items.Add(device);
        }

        if (_recordAudioDeviceCombo.Items.Count > 1)
        {
            _recordAudioHelp.Text = $"ALSA capture devices ({_recordAudioDeviceCombo.Items.Count - 1} found). GIF records video only.";
        }
        else
        {
            _recordAudioHelp.Text = "No ALSA capture devices detected. Install alsa-utils or check audio setup. GIF records video only.";
        }
    }

    private void OnRecordAudioDeviceChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_recordAudioDeviceCombo.SelectedItem is string selected)
        {
            _recordingAudioDevice = selected == "None" ? null : selected;
        }
    }
}
