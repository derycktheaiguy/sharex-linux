using ShareX.HelpersLib;
using System.Security.Cryptography;

namespace ShareX.Integration.Tests;

public class SecretStoreTests : TemporaryDesktop
{
    private const string Secret = "hunter2-very-secret";

    public class Account
    {
        [JsonEncrypt] public string? Password { get; set; }
    }

    public class Settings : SettingsBase<Settings>
    {
        [JsonEncrypt] public string? Token { get; set; }
        public string? Name { get; set; }
        public Account Account { get; set; } = new();
    }

    private string SettingsPath => Path.Combine(Root, "Uploaders.json");

    private bool Save(string? token, string? password = null) =>
        new Settings { Token = token, Name = "visible", Account = new() { Password = password }, SupportDPAPIEncryption = true }.Save(SettingsPath);

    [Fact]
    public void SecretsRoundTripAndAreNotStoredInPlainText()
    {
        Assert.True(Save(Secret, "nested-secret"));
        string json = File.ReadAllText(SettingsPath);
        Assert.DoesNotContain(Secret, json);
        Assert.DoesNotContain("nested-secret", json);
        Assert.Contains("visible", json);

        Settings loaded = Settings.Load(SettingsPath);
        Assert.Equal(Secret, loaded.Token);
        Assert.Equal("nested-secret", loaded.Account.Password);
    }

    [Fact]
    public void KeyIsPrivateAndReused()
    {
        string first = DPAPI.Encrypt(Secret);
        byte[] key = File.ReadAllBytes(DesktopSecretStore.KeyPath);
        Assert.StartsWith(Config, DesktopSecretStore.KeyPath);
        Assert.Equal(32, key.Length);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(DesktopSecretStore.KeyPath));

        Assert.NotEqual(first, DPAPI.Encrypt(Secret));
        Assert.Equal(key, File.ReadAllBytes(DesktopSecretStore.KeyPath));
        Assert.Equal(Secret, DPAPI.Decrypt(first));
        Assert.Single(Directory.GetFileSystemEntries(Path.GetDirectoryName(DesktopSecretStore.KeyPath)!));
    }

    [Fact]
    public void LooseKeyPermissionsAreTightened()
    {
        DPAPI.Encrypt(Secret);
        File.SetUnixFileMode(DesktopSecretStore.KeyPath, (UnixFileMode)0b110_100_100);
        DPAPI.Encrypt(Secret);
        Assert.Equal((UnixFileMode)0b110_000_000, File.GetUnixFileMode(DesktopSecretStore.KeyPath));
    }

    [Fact]
    public void DamagedKeyIsKeptAndTheSaveFailsWithoutTouchingTheOldFile()
    {
        Assert.True(Save(Secret));
        string before = File.ReadAllText(SettingsPath);
        File.WriteAllText(DesktopSecretStore.KeyPath, "damaged");

        Assert.False(Save("another-secret"));
        Assert.Equal(before, File.ReadAllText(SettingsPath));
        Assert.Equal("damaged", File.ReadAllText(DesktopSecretStore.KeyPath));
        Assert.All(Directory.GetFiles(Root), path => Assert.DoesNotContain("another-secret", File.ReadAllText(path)));
    }

    [Fact]
    public void SaveFailsWhenTheKeyCannotBeCreated()
    {
        File.WriteAllText(Path.Combine(Config, "ShareX"), "a file where the folder should be");
        Assert.False(Save(Secret));
        Assert.All(Directory.GetFiles(Root), path => Assert.DoesNotContain(Secret, File.ReadAllText(path)));
    }

    [Fact]
    public void MissingKeyDoesNotEraseSavedSecrets()
    {
        Assert.True(Save(Secret, "nested-secret"));
        string hidden = Path.Combine(Root, "hidden.key");
        File.Move(DesktopSecretStore.KeyPath, hidden);

        Settings loaded = Settings.Load(SettingsPath);
        Assert.Null(loaded.Token);
        Assert.False(File.Exists(DesktopSecretStore.KeyPath)); // Reading never creates a key.
        loaded.SupportDPAPIEncryption = true;
        Assert.True(loaded.Save(SettingsPath));

        File.Move(hidden, DesktopSecretStore.KeyPath);
        loaded = Settings.Load(SettingsPath);
        Assert.Equal(Secret, loaded.Token);
        Assert.Equal("nested-secret", loaded.Account.Password);
    }

    [Fact]
    public void ExistingPlainTextIsEncryptedOnTheNextSave()
    {
        File.WriteAllText(SettingsPath, $"{{\"Token\":\"{Secret}\"}}");
        Settings loaded = Settings.Load(SettingsPath);
        Assert.Equal(Secret, loaded.Token);
        loaded.SupportDPAPIEncryption = true;
        Assert.True(loaded.Save(SettingsPath));
        Assert.DoesNotContain(Secret, File.ReadAllText(SettingsPath));
    }

    [Fact]
    public void TamperingAndWrongEntropyAreDetected()
    {
        byte[] sealedData = Convert.FromBase64String(DPAPI.Encrypt(Secret, "entropy"));
        Assert.Equal(Secret, DPAPI.Decrypt(sealedData, "entropy"));
        Assert.ThrowsAny<CryptographicException>(() => DPAPI.Decrypt(sealedData, "other"));
        sealedData[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => DPAPI.Decrypt(sealedData, "entropy"));
    }

    [Fact]
    public void ConcurrentFirstUseAgreesOnOneKey()
    {
        string[] results = new string[32];
        Parallel.For(0, results.Length, i => results[i] = DPAPI.Encrypt(Secret + i));
        for (int i = 0; i < results.Length; i++) Assert.Equal(Secret + i, DPAPI.Decrypt(results[i]));
    }
}
