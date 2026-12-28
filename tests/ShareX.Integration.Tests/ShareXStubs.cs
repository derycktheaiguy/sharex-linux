// The few application members that the linked files need.
namespace ShareX.Localization
{
    internal static class Strings
    {
        public const string IntegrationHelpers_UploadWithShareX = "Upload with ShareX";
        public const string IntegrationHelpers_EditWithShareX = "Edit with ShareX";
        public const string IntegrationHelpers_EditWithShareXPhotoEditor = "Edit with ShareX Photo Editor";
        public const string ApplicationSettingsForm_cbSteamShowInApp_CheckedChanged_For_settings_to_take_effect_ShareX_needs_to_be_reopened_from_Steam_ = "";
    }
}

namespace ShareX
{
    public enum StartupState
    {
        Disabled,
        DisabledByUser,
        Enabled,
        DisabledByPolicy,
        EnabledByPolicy
    }

    internal static class AppPaths
    {
        public static string SteamInAppFilePath => throw new NotSupportedException();
    }

    internal static class StartupOptions
    {
        public static bool Portable { get; set; }
    }
}
