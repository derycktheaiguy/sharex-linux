// Replaces DPAPI on Linux. Secrets are sealed with AES-256-GCM using a random key that only the user can read.
#nullable enable
#pragma warning disable CA1416 // These files are only used on Linux.

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace ShareX.HelpersLib
{
    public static class DesktopSecretStore
    {
        private const byte Version = 1;
        private const int KeySize = 32;
        private const int NonceSize = 12;
        private const int TagSize = 16;
        private const int HeaderSize = 1 + NonceSize + TagSize;
        private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        public static string KeyPath => Path.Combine(DesktopIntegration.ConfigHome, "ShareX", "secret.key");

        public static byte[] Protect(byte[] data, byte[]? entropy)
        {
            byte[] result = new byte[HeaderSize + data.Length];
            result[0] = Version;
            Span<byte> nonce = result.AsSpan(1, NonceSize);
            RandomNumberGenerator.Fill(nonce);

            using AesGcm aes = new(GetKey(true), TagSize);
            aes.Encrypt(nonce, data, result.AsSpan(HeaderSize), result.AsSpan(1 + NonceSize, TagSize), entropy);
            return result;
        }

        public static byte[] Unprotect(byte[] data, byte[]? entropy)
        {
            if (data.Length < HeaderSize || data[0] != Version)
            {
                throw new CryptographicException("The secret was not encrypted by ShareX on Linux.");
            }

            byte[] result = new byte[data.Length - HeaderSize];
            using AesGcm aes = new(GetKey(false), TagSize);
            aes.Decrypt(data.AsSpan(1, NonceSize), data.AsSpan(HeaderSize), data.AsSpan(1 + NonceSize, TagSize), result, entropy);
            return result;
        }

        private static byte[] GetKey(bool create)
        {
            string path = KeyPath;

            if (create && !Path.Exists(path))
            {
                CreateKey(path);
            }

            byte[] key = File.ReadAllBytes(path);

            // A damaged key is left alone, because replacing it would make every saved secret unreadable for good.
            if (key.Length != KeySize)
            {
                throw new CryptographicException($"The ShareX secret key is damaged: {path}");
            }

            if (File.GetUnixFileMode(path) != PrivateFile)
            {
                File.SetUnixFileMode(path, PrivateFile);
            }

            return key;
        }

        [DllImport("libc", EntryPoint = "link", SetLastError = true)]
        private static extern int Link([MarshalAs(UnmanagedType.LPUTF8Str)] string existingPath,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath);

        private static void CreateKey(string path)
        {
            string directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory, PrivateFile | UnixFileMode.UserExecute);
            string temporaryPath = Path.Combine(directory, $".secret.key.{Guid.NewGuid():N}");

            try
            {
                using (FileStream file = new(temporaryPath, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    UnixCreateMode = PrivateFile
                }))
                {
                    file.Write(RandomNumberGenerator.GetBytes(KeySize));
                    file.Flush(true);
                }

                // File.Move checks for the target and then renames, so two instances could each install a key.
                // link() fails if the target exists, which makes the first key win.
                if (Link(temporaryPath, path) != 0 && !Path.Exists(path))
                {
                    // Some file systems have no hard links.
                    File.Move(temporaryPath, path, false);
                }
            }
            catch (IOException) when (Path.Exists(path))
            {
                // Another instance created the key first. The caller reads that one.
            }
            finally
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
