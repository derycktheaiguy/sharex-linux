#region License Information (GPL v3)

/*
    ShareX - A program that allows you to take screenshots and share any file type
    Copyright (c) 2007-2026 ShareX Team

    This program is free software; you can redistribute it and/or
    modify it under the terms of the GNU General Public License
    as published by the Free Software Foundation; either version 2
    of the License, or (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program; if not, write to the Free Software
    Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.

    Optionally you can also view the license at <http://www.gnu.org/licenses/>.
*/

#endregion License Information (GPL v3)

using ShareX.HelpersLib;
using ShareX.Localization;
using System;
using System.IO;
using MessageBox = ShareX.AvaloniaUI.MessageBox;
using MessageBoxButtons = ShareX.AvaloniaUI.MessageBoxButtons;
using MessageBoxIcon = ShareX.AvaloniaUI.MessageBoxIcon;

namespace ShareX
{
    public static class IntegrationHelpers
    {
        private static readonly string ApplicationPath = $"\"{Environment.ProcessPath}\"";
        private static readonly string FileIconPath = $"\"{FileHelpers.GetAbsolutePath("ShareX_File_Icon.ico")}\"";

        private static readonly string ShellExtMenuName = "ShareX";
        private static readonly string ShellExtMenuFiles = $@"Software\Classes\*\shell\{ShellExtMenuName}";
        private static readonly string ShellExtMenuFilesCmd = $@"{ShellExtMenuFiles}\command";
        private static readonly string ShellExtMenuDirectory = $@"Software\Classes\Directory\shell\{ShellExtMenuName}";
        private static readonly string ShellExtMenuDirectoryCmd = $@"{ShellExtMenuDirectory}\command";
        private static readonly string ShellExtDesc = Strings.IntegrationHelpers_UploadWithShareX;
        private static readonly string ShellExtIcon = $"{ApplicationPath},0";
        private static readonly string ShellExtPath = $"{ApplicationPath} \"%1\"";

        private static readonly string ShellExtEditName = "ShareXImageEditor";
        private static readonly string ShellExtEditImage = $@"Software\Classes\SystemFileAssociations\image\shell\{ShellExtEditName}";
        private static readonly string ShellExtEditImageCmd = $@"{ShellExtEditImage}\command";
        private static readonly string ShellExtEditDesc = Strings.IntegrationHelpers_EditWithShareX;
        private static readonly string ShellExtEditIcon = $"{ApplicationPath},0";
        private static readonly string ShellExtEditPath = $"{ApplicationPath} -ImageEditor \"%1\"";

        private static readonly string ShellExtPhotoEditorName = "ShareXPhotoEditor";
        private static readonly string ShellExtPhotoEditorImage = $@"Software\Classes\SystemFileAssociations\image\shell\{ShellExtPhotoEditorName}";
        private static readonly string ShellExtPhotoEditorImageCmd = $@"{ShellExtPhotoEditorImage}\command";
        private static readonly string ShellExtPhotoEditorDesc = Strings.IntegrationHelpers_EditWithShareXPhotoEditor;
        private static readonly string ShellExtPhotoEditorIcon = $"{ApplicationPath},0";
        private static readonly string ShellExtPhotoEditorPath = $"{ApplicationPath} -PhotoEditor \"%1\"";

        private static readonly string ShellCustomUploaderExtensionPath = @"Software\Classes\.sxcu";
        private static readonly string ShellCustomUploaderExtensionValue = "ShareX.sxcu";
        private static readonly string ShellCustomUploaderAssociatePath = $@"Software\Classes\{ShellCustomUploaderExtensionValue}";
        private static readonly string ShellCustomUploaderAssociateValue = "ShareX custom uploader";
        private static readonly string ShellCustomUploaderIconPath = $@"{ShellCustomUploaderAssociatePath}\DefaultIcon";
        private static readonly string ShellCustomUploaderIconValue = $"{FileIconPath}";
        private static readonly string ShellCustomUploaderCommandPath = $@"{ShellCustomUploaderAssociatePath}\shell\open\command";
        private static readonly string ShellCustomUploaderCommandValue = $"{ApplicationPath} -CustomUploader \"%1\"";

        private static readonly string ShellImageEffectExtensionPath = @"Software\Classes\.sxie";
        private static readonly string ShellImageEffectExtensionValue = "ShareX.sxie";
        private static readonly string ShellImageEffectAssociatePath = $@"Software\Classes\{ShellImageEffectExtensionValue}";
        private static readonly string ShellImageEffectAssociateValue = "ShareX image effect";
        private static readonly string ShellImageEffectIconPath = $@"{ShellImageEffectAssociatePath}\DefaultIcon";
        private static readonly string ShellImageEffectIconValue = $"{FileIconPath}";
        private static readonly string ShellImageEffectCommandPath = $@"{ShellImageEffectAssociatePath}\shell\open\command";
        private static readonly string ShellImageEffectCommandValue = $"{ApplicationPath} -ImageEffect \"%1\"";

        private static readonly string ChromeNativeMessagingHosts = @"SOFTWARE\Google\Chrome\NativeMessagingHosts\com.getsharex.sharex";
        private static readonly string FirefoxNativeMessagingHosts = @"SOFTWARE\Mozilla\NativeMessagingHosts\ShareX";
        private static readonly string ChromeHostManifestFilePath = FileHelpers.GetAbsolutePath("host-manifest-chrome.json");
        private static readonly string FirefoxHostManifestFilePath = FileHelpers.GetAbsolutePath("host-manifest-firefox.json");

        // Application IDs and file types used on Linux in place of the registry keys above.
        private const string LinuxImageEditorId = "sharex-image-editor";
        private const string LinuxPhotoEditorId = "sharex-photo-editor";
        private const string LinuxCustomUploaderId = "sharex-custom-uploader";
        private const string LinuxImageEffectId = "sharex-image-effect";
        private const string LinuxImageTypes = "image/png;image/jpeg;image/gif;image/bmp;image/webp";

        public static bool CheckShellContextMenuButton()
        {
            try
            {
                if (!OperatingSystem.IsWindows()) return DesktopEntries.CheckUploadMenu(DesktopIntegration.ExecutablePath);

                return RegistryHelpers.CheckStringValue(ShellExtMenuFilesCmd, null, ShellExtPath) &&
                    RegistryHelpers.CheckStringValue(ShellExtMenuDirectoryCmd, null, ShellExtPath);
            }
            catch (Exception e)
            {
                DebugHelper.WriteException(e);
            }

            return false;
        }

        public static void CreateShellContextMenuButton(bool create)
        {
            try
            {
                if (create)
                {
                    UnregisterShellContextMenuButton();
                    RegisterShellContextMenuButton();
                }
                else
                {
                    UnregisterShellContextMenuButton();
                }
            }
            catch (Exception e)
            {
                DebugHelper.WriteException(e);
            }
        }

        private static void RegisterShellContextMenuButton()
        {
            if (!OperatingSystem.IsWindows())
            {
                DesktopEntries.SetUploadMenu(true, DesktopIntegration.ExecutablePath, ShellExtDesc);
                return;
            }

            RegistryHelpers.CreateRegistry(ShellExtMenuFiles, ShellExtDesc);
            RegistryHelpers.CreateRegistry(ShellExtMenuFiles, "Icon", ShellExtIcon);
            RegistryHelpers.CreateRegistry(ShellExtMenuFilesCmd, ShellExtPath);

            RegistryHelpers.CreateRegistry(ShellExtMenuDirectory, ShellExtDesc);
            RegistryHelpers.CreateRegistry(ShellExtMenuDirectory, "Icon", ShellExtIcon);
            RegistryHelpers.CreateRegistry(ShellExtMenuDirectoryCmd, ShellExtPath);
        }

        private static void UnregisterShellContextMenuButton()
        {
            if (!OperatingSystem.IsWindows())
            {
                DesktopEntries.SetUploadMenu(false, null, null);
                return;
            }

            RegistryHelpers.RemoveRegistry(ShellExtMenuFiles);
            RegistryHelpers.RemoveRegistry(ShellExtMenuDirectory);
        }

        public static bool CheckEditShellContextMenuButton()
        {
            try
            {
                if (!OperatingSystem.IsWindows()) return DesktopEntries.CheckApplication(LinuxImageEditorId, DesktopIntegration.ExecutablePath);

                return RegistryHelpers.CheckStringValue(ShellExtEditImageCmd, null, ShellExtEditPath);
            }
            catch (Exception e)
            {
                DebugHelper.WriteException(e);
            }

            return false;
        }

        public static void CreateEditShellContextMenuButton(bool create)
        {
            try
            {
                if (create)
                {
                    UnregisterEditShellContextMenuButton();
                    RegisterEditShellContextMenuButton();
                }
                else
                {
                    UnregisterEditShellContextMenuButton();
                }
            }
            catch (Exception e)
            {
                DebugHelper.WriteException(e);
            }
        }

        private static void RegisterEditShellContextMenuButton()
        {
            if (!OperatingSystem.IsWindows())
            {
                DesktopEntries.SetApplication(true, LinuxImageEditorId, DesktopIntegration.ExecutablePath, "-ImageEditor", ShellExtEditDesc, LinuxImageTypes);
                return;
            }

            RegistryHelpers.CreateRegistry(ShellExtEditImage, ShellExtEditDesc);
            RegistryHelpers.CreateRegistry(ShellExtEditImage, "Icon", ShellExtEditIcon);
            RegistryHelpers.CreateRegistry(ShellExtEditImageCmd, ShellExtEditPath);
        }

        private static void UnregisterEditShellContextMenuButton()
        {
            if (!OperatingSystem.IsWindows())
            {
                DesktopEntries.SetApplication(false, LinuxImageEditorId, null, null, null, null);
                return;
            }

            RegistryHelpers.RemoveRegistry(ShellExtEditImage);
        }

        public static bool CheckPhotoEditorShellContextMenuButton()
        {
            try
            {
                if (!OperatingSystem.IsWindows()) return DesktopEntries.CheckApplication(LinuxPhotoEditorId, DesktopIntegration.ExecutablePath);

                return RegistryHelpers.CheckStringValue(ShellExtPhotoEditorImageCmd, null, ShellExtPhotoEditorPath);
            }
            catch (Exception e)
            {
                DebugHelper.WriteException(e);
            }

            return false;
        }

        public static void CreatePhotoEditorShellContextMenuButton(bool create)
        {
            try
            {
                UnregisterPhotoEditorShellContextMenuButton();

                if (create)
                {
                    RegisterPhotoEditorShellContextMenuButton();
                }
            }
            catch (Exception e)
            {
                DebugHelper.WriteException(e);
            }
        }

        private static void RegisterPhotoEditorShellContextMenuButton()
        {
            if (!OperatingSystem.IsWindows())
            {
                DesktopEntries.SetApplication(true, LinuxPhotoEditorId, DesktopIntegration.ExecutablePath, "-PhotoEditor", ShellExtPhotoEditorDesc, LinuxImageTypes);
                return;
            }

            RegistryHelpers.CreateRegistry(ShellExtPhotoEditorImage, ShellExtPhotoEditorDesc);
            RegistryHelpers.CreateRegistry(ShellExtPhotoEditorImage, "Icon", ShellExtPhotoEditorIcon);
            RegistryHelpers.CreateRegistry(ShellExtPhotoEditorImageCmd, ShellExtPhotoEditorPath);
        }

        private static void UnregisterPhotoEditorShellContextMenuButton()
        {
            if (!OperatingSystem.IsWindows())
            {
                DesktopEntries.SetApplication(false, LinuxPhotoEditorId, null, null, null, null);
                return;
            }

            RegistryHelpers.RemoveRegistry(ShellExtPhotoEditorImage);
        }

        public static bool CheckCustomUploaderExtension()
        {
            try
            {
                if (!OperatingSystem.IsWindows()) return DesktopEntries.CheckFileType(LinuxCustomUploaderId, DesktopIntegration.ExecutablePath);

                return RegistryHelpers.CheckStringValue(ShellCustomUploaderExtensionPath, null, ShellCustomUploaderExtensionValue) &&
                    RegistryHelpers.CheckStringValue(ShellCustomUploaderCommandPath, null, ShellCustomUploaderCommandValue);
            }
            catch (Exception e)
            {
                DebugHelper.WriteException(e);
            }

            return false;
        }

        public static void CreateCustomUploaderExtension(bool create)
        {
            try
            {
                if (create)
                {
                    UnregisterCustomUploaderExtension();
                    RegisterCustomUploaderExtension();
                }
                else
                {
                    UnregisterCustomUploaderExtension();
                }
            }
            catch (Exception e)
            {
                DebugHelper.WriteException(e);
            }
        }

        private static void RegisterCustomUploaderExtension()
        {
            if (!OperatingSystem.IsWindows())
            {
                DesktopEntries.SetFileType(true, LinuxCustomUploaderId, DesktopIntegration.ExecutablePath, "-CustomUploader",
                    ShellCustomUploaderAssociateValue, "sxcu", "application/json");
                return;
            }

            RegistryHelpers.CreateRegistry(ShellCustomUploaderExtensionPath, ShellCustomUploaderExtensionValue);
            RegistryHelpers.CreateRegistry(ShellCustomUploaderAssociatePath, ShellCustomUploaderAssociateValue);
            RegistryHelpers.CreateRegistry(ShellCustomUploaderIconPath, ShellCustomUploaderIconValue);
            RegistryHelpers.CreateRegistry(ShellCustomUploaderCommandPath, ShellCustomUploaderCommandValue);

            NativeMethods.SHChangeNotify(HChangeNotifyEventID.SHCNE_ASSOCCHANGED, HChangeNotifyFlags.SHCNF_FLUSH, IntPtr.Zero, IntPtr.Zero);
        }

        private static void UnregisterCustomUploaderExtension()
        {
            if (!OperatingSystem.IsWindows())
            {
                DesktopEntries.SetFileType(false, LinuxCustomUploaderId, null, null, null, null, null);
                return;
            }

            RegistryHelpers.RemoveRegistry(ShellCustomUploaderExtensionPath);
            RegistryHelpers.RemoveRegistry(ShellCustomUploaderAssociatePath);
        }

        public static bool CheckImageEffectExtension()
        {
            try
            {
                if (!OperatingSystem.IsWindows()) return DesktopEntries.CheckFileType(LinuxImageEffectId, DesktopIntegration.ExecutablePath);

                return RegistryHelpers.CheckStringValue(ShellImageEffectExtensionPath, null, ShellImageEffectExtensionValue) &&
                    RegistryHelpers.CheckStringValue(ShellImageEffectCommandPath, null, ShellImageEffectCommandValue);
            }
            catch (Exception e)
            {
                DebugHelper.WriteException(e);
            }

            return false;
        }

        public static void CreateImageEffectExtension(bool create)
        {
            try
            {
                if (create)
                {
                    UnregisterImageEffectExtension();
                    RegisterImageEffectExtension();
                }
                else
                {
                    UnregisterImageEffectExtension();
                }
            }
            catch (Exception e)
            {
                DebugHelper.WriteException(e);
            }
        }

        private static void RegisterImageEffectExtension()
        {
            if (!OperatingSystem.IsWindows())
            {
                DesktopEntries.SetFileType(true, LinuxImageEffectId, DesktopIntegration.ExecutablePath, "-ImageEffect",
                    ShellImageEffectAssociateValue, "sxie", "application/zip");
                return;
            }

            RegistryHelpers.CreateRegistry(ShellImageEffectExtensionPath, ShellImageEffectExtensionValue);
            RegistryHelpers.CreateRegistry(ShellImageEffectAssociatePath, ShellImageEffectAssociateValue);
            RegistryHelpers.CreateRegistry(ShellImageEffectIconPath, ShellImageEffectIconValue);
            RegistryHelpers.CreateRegistry(ShellImageEffectCommandPath, ShellImageEffectCommandValue);

            NativeMethods.SHChangeNotify(HChangeNotifyEventID.SHCNE_ASSOCCHANGED, HChangeNotifyFlags.SHCNF_FLUSH, IntPtr.Zero, IntPtr.Zero);
        }

        private static void UnregisterImageEffectExtension()
        {
            if (!OperatingSystem.IsWindows())
            {
                DesktopEntries.SetFileType(false, LinuxImageEffectId, null, null, null, null, null);
                return;
            }

            RegistryHelpers.RemoveRegistry(ShellImageEffectExtensionPath);
            RegistryHelpers.RemoveRegistry(ShellImageEffectAssociatePath);
        }

        public static bool CheckChromeExtensionSupport()
        {
            try
            {
                if (!OperatingSystem.IsWindows()) return DesktopEntries.CheckBrowserHost(false, ChromeHostManifestFilePath);

                return RegistryHelpers.CheckStringValue(ChromeNativeMessagingHosts, null, ChromeHostManifestFilePath) && File.Exists(ChromeHostManifestFilePath);
            }
            catch (Exception e)
            {
                DebugHelper.WriteException(e);
            }

            return false;
        }

        public static void CreateChromeExtensionSupport(bool create)
        {
            try
            {
                if (create)
                {
                    UnregisterChromeExtensionSupport();
                    RegisterChromeExtensionSupport();
                }
                else
                {
                    UnregisterChromeExtensionSupport();
                }
            }
            catch (Exception e)
            {
                DebugHelper.WriteException(e);
            }
        }

        private static void RegisterChromeExtensionSupport()
        {
            if (!OperatingSystem.IsWindows())
            {
                DesktopEntries.SetBrowserHost(true, false, ChromeHostManifestFilePath);
                return;
            }

            RegistryHelpers.CreateRegistry(ChromeNativeMessagingHosts, ChromeHostManifestFilePath);
        }

        private static void UnregisterChromeExtensionSupport()
        {
            if (!OperatingSystem.IsWindows())
            {
                DesktopEntries.SetBrowserHost(false, false, null);
                return;
            }

            RegistryHelpers.RemoveRegistry(ChromeNativeMessagingHosts);
        }

        public static bool CheckFirefoxAddonSupport()
        {
            try
            {
                if (!OperatingSystem.IsWindows()) return DesktopEntries.CheckBrowserHost(true, FirefoxHostManifestFilePath);

                return RegistryHelpers.CheckStringValue(FirefoxNativeMessagingHosts, null, FirefoxHostManifestFilePath) && File.Exists(FirefoxHostManifestFilePath);
            }
            catch (Exception e)
            {
                DebugHelper.WriteException(e);
            }

            return false;
        }

        public static void CreateFirefoxAddonSupport(bool create)
        {
            try
            {
                if (create)
                {
                    UnregisterFirefoxAddonSupport();
                    RegisterFirefoxAddonSupport();
                }
                else
                {
                    UnregisterFirefoxAddonSupport();
                }
            }
            catch (Exception e)
            {
                DebugHelper.WriteException(e);
            }
        }

        private static void RegisterFirefoxAddonSupport()
        {
            if (!OperatingSystem.IsWindows())
            {
                DesktopEntries.SetBrowserHost(true, true, FirefoxHostManifestFilePath);
                return;
            }

            RegistryHelpers.CreateRegistry(FirefoxNativeMessagingHosts, FirefoxHostManifestFilePath);
        }

        private static void UnregisterFirefoxAddonSupport()
        {
            if (!OperatingSystem.IsWindows())
            {
                DesktopEntries.SetBrowserHost(false, true, null);
                return;
            }

            RegistryHelpers.RemoveRegistry(FirefoxNativeMessagingHosts);
        }

        public static bool CheckSendToMenuButton()
        {
            return ShortcutHelpers.CheckShortcut(Environment.SpecialFolder.SendTo, "ShareX", DesktopIntegration.ExecutablePath);
        }

        public static bool CreateSendToMenuButton(bool create)
        {
            return ShortcutHelpers.SetShortcut(create, Environment.SpecialFolder.SendTo, "ShareX", DesktopIntegration.ExecutablePath);
        }

        public static bool CheckSteamShowInApp()
        {
            return File.Exists(AppPaths.SteamInAppFilePath);
        }

        public static void SteamShowInApp(bool showInApp)
        {
            string path = AppPaths.SteamInAppFilePath;

            try
            {
                if (showInApp)
                {
                    FileHelpers.CreateEmptyFile(path);
                }
                else if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception e)
            {
                DebugHelper.WriteException(e);
                e.ShowError();
                return;
            }

            MessageBox.Show(Strings.ApplicationSettingsForm_cbSteamShowInApp_CheckedChanged_For_settings_to_take_effect_ShareX_needs_to_be_reopened_from_Steam_,
                "ShareX", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        public static void Uninstall()
        {
            StartupManager.State = StartupState.Disabled;
            CreateShellContextMenuButton(false);
            CreateEditShellContextMenuButton(false);
            CreatePhotoEditorShellContextMenuButton(false);
            CreateCustomUploaderExtension(false);
            CreateImageEffectExtension(false);
            CreateSendToMenuButton(false);
            UnregisterChromeExtensionSupport();
            UnregisterFirefoxAddonSupport();
        }
    }
}
