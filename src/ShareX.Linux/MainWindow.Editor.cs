using Avalonia.Controls;
using Avalonia.Platform.Storage;
using ShareX.ImageEditor.Integration;
using ShareX.ImageEditor.Presentation.ViewModels;
using ShareX.ImageEditor.Presentation.Views;
using ShareX.Linux.Core;
using ShareX.Linux.Core.Capture;
using ShareX.Linux.Services;
using SkiaSharp;

namespace ShareX.Linux.Views;

public partial class MainWindow
{
    private readonly List<Window> _editorWindows = [];

    public async Task OpenEditorAsync(string path)
    {
        if (_scrolling)
        {
            return;
        }

        try
        {
            if (!File.Exists(path))
            {
                await Dialogs.ShowAsync(this, "Image not found", path);
                return;
            }

            EditorServices.Clipboard = _clipboard;
            var options = new ImageEditorOptions
            {
                ShowExitConfirmation = false,
                RememberWindowState = false,
                ZoomToFitOnOpen = true,
                ShowNotifications = false,
                AutoCopyImageToClipboard = false,
                QuickCrop = true,
            };

            var window = new EditorWindow(options);
            window.LoadImage(path);

            if (window.DataContext is MainViewModel vm)
            {
                vm.ImageFilePath = path;
                vm.ShowFileMenu = true;
                vm.ShowTaskButtons = false;
                vm.UseContinueWorkflow = false;
                vm.ShowBottomToolbar = true;
                vm.ShowStartScreen = false;
                vm.HasHostCopyHandler = true;
                vm.HasHostSaveHandler = true;
                vm.HasHostSaveAsHandler = true;

                vm.CopyRequested += async () =>
                {
                    using SKBitmap? result = window.GetResultBitmap();
                    if (result is not null)
                    {
                        await _clipboard.SetImageAsync(result);
                        SetStatus("Copied to the clipboard.");
                    }
                };

                vm.SaveRequested += async () =>
                {
                    using SKBitmap? result = window.GetResultBitmap();
                    if (result is null)
                    {
                        return null;
                    }

                    string target = vm.ImageFilePath ?? path;
                    SaveBitmap(result, target);
                    vm.ImageFilePath = target;
                    vm.IsDirty = false;
                    SetStatus("Saved " + target);
                    return target;
                };

                vm.SaveAsRequested += async () =>
                {
                    using SKBitmap? result = window.GetResultBitmap();
                    if (result is null)
                    {
                        return null;
                    }

                    string suggested = Path.GetFileName(vm.ImageFilePath ?? path);
                    IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                    {
                        Title = "Save image as",
                        SuggestedFileName = suggested,
                        DefaultExtension = "png",
                        FileTypeChoices =
                        [
                            new FilePickerFileType("PNG image") { Patterns = ["*.png"] },
                            new FilePickerFileType("JPEG image") { Patterns = ["*.jpg", "*.jpeg"] },
                            new FilePickerFileType("WebP image") { Patterns = ["*.webp"] },
                        ],
                    });

                    if (file?.Path.LocalPath is not { Length: > 0 } target)
                    {
                        return null;
                    }

                    SaveBitmap(result, target);
                    vm.ImageFilePath = target;
                    vm.IsDirty = false;
                    SetStatus("Saved " + target);
                    return target;
                };

                vm.UploadRequested += () => _ = UploadEditorAsync(window, vm);
                vm.PinRequested += () =>
                {
                    using SKBitmap? result = window.GetResultBitmap();
                    if (result is not null)
                    {
                        var pin = new PinWindow(result);
                        pin.Show();
                    }
                };
                vm.CaptureRegionHandler = () => CaptureForEditorAsync(CaptureMode.Region, window);
                vm.CaptureFullscreenHandler = () => CaptureForEditorAsync(CaptureMode.Fullscreen, window);
            }

            _editorWindows.Add(window);
            window.Closed += (_, _) => _editorWindows.Remove(window);
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            window.Show(this);
            window.Activate();
        }
        catch (Exception ex)
        {
            AppLog.Error("Editor failed to open", ex);
            await Dialogs.ShowAsync(this, "Editor could not open", ex.Message);
        }
    }

    private async Task UploadEditorAsync(EditorWindow window, MainViewModel vm)
    {
        string? temporary = null;
        try
        {
            using SKBitmap? result = window.GetResultBitmap();
            if (result is null)
            {
                return;
            }

            string path = vm.ImageFilePath ?? "";
            if (string.IsNullOrWhiteSpace(path))
            {
                temporary = Path.Combine(AppPaths.CacheDir, "upload-" + Guid.NewGuid().ToString("N") + ".png");
                Directory.CreateDirectory(AppPaths.CacheDir);
                path = temporary;
            }

            // Upload what the user sees, including unsaved annotations.
            AtomicFile.WriteAllBytes(path, ImageUtil.EncodeForPath(result, path),
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
            if (temporary is null)
            {
                vm.ImageFilePath = path;
                vm.IsDirty = false;
            }

            await UploadPathAsync(path);
        }
        catch (Exception ex)
        {
            AppLog.Error("Editor upload failed", ex);
            SetStatus("Upload failed: " + ex.Message);
        }
        finally
        {
            if (temporary is not null && File.Exists(temporary))
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    private static void SaveBitmap(SKBitmap bitmap, string path)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        byte[] bytes = ImageUtil.EncodeForPath(bitmap, path);
        AtomicFile.WriteAllBytes(path, bytes, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}
