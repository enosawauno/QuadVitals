using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace QuadVitals.Core
{
    public static class UpdateHashing
    {
        public const int Sha256HexLength = 64;

        public static bool IsSha256Hex(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length != Sha256HexLength) return false;
            foreach (char c in text)
            {
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            return true;
        }

        public static string ComputeFileSha256(string path)
        {
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                return ComputeStreamSha256(stream);
            }
        }

        /// <summary>Hashes the stream from its current position; the caller keeps ownership.</summary>
        public static string ComputeStreamSha256(Stream stream)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(stream);
                StringBuilder text = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) text.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return text.ToString();
            }
        }

        public static bool Matches(string expected, string actual)
        {
            if (!IsSha256Hex(expected) || !IsSha256Hex(actual)) return false;
            return string.Equals(expected.ToLowerInvariant(), actual.ToLowerInvariant(), StringComparison.Ordinal);
        }
    }

    /// <summary>Local side of the update: where the package lands, whether it is trustworthy, how it starts.</summary>
    public static class UpdateInstaller
    {
        public const string InstallerExtension = ".exe";

        public static string UpdatesDirectory()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "QuadVitals", "updates");
        }

        public static string InstallerPath(UpdateManifest manifest)
        {
            if (manifest == null) throw new ArgumentNullException("manifest");
            return Path.Combine(UpdatesDirectory(), manifest.SetupName);
        }

        /// <summary>
        /// A manifest name is joined onto a directory and later executed, so it must be a bare
        /// file name ending in .exe — no separators, no drive/stream colons, no control characters.
        /// </summary>
        public static bool IsSafeInstallerName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 128) return false;
            if (!name.EndsWith(InstallerExtension, StringComparison.OrdinalIgnoreCase)) return false;

            foreach (char c in name)
            {
                if (c < 0x20 || c == 0x7F) return false;
                switch (c)
                {
                    case '/':
                    case '\\':
                    case ':':
                    case '*':
                    case '?':
                    case '"':
                    case '<':
                    case '>':
                    case '|':
                        return false;
                }
            }

            string stem = name.Substring(0, name.Length - InstallerExtension.Length);
            if (stem.Trim().Length == 0) return false;
            if (stem.Trim('.').Length == 0) return false;
            return true;
        }

        /// <summary>Size first (cheap, catches a truncated transfer), then SHA-256 against the manifest.</summary>
        public static bool Verify(UpdateManifest manifest, string filePath, out string actualSha256, out string error)
        {
            actualSha256 = string.Empty;
            error = string.Empty;
            if (manifest == null) { error = "no-manifest"; return false; }

            FileInfo info;
            try
            {
                info = new FileInfo(filePath);
                if (!info.Exists) { error = "installer-missing"; return false; }
            }
            catch (Exception ex)
            {
                error = "installer-unreadable:" + ex.GetType().Name;
                return false;
            }

            if (manifest.SetupSize > 0 && info.Length != manifest.SetupSize)
            {
                error = "size-mismatch";
                return false;
            }

            try
            {
                actualSha256 = UpdateHashing.ComputeFileSha256(filePath);
            }
            catch (Exception ex)
            {
                error = "hash-failed:" + ex.GetType().Name;
                return false;
            }

            if (!UpdateHashing.Matches(manifest.SetupSha256, actualSha256))
            {
                error = "hash-mismatch";
                return false;
            }
            return true;
        }

        /// <summary>
        /// Opens the downloaded file, hashes it through the same handle, and keeps that handle open
        /// with <see cref="FileShare.Read"/> until the installer image has been loaded. Without the
        /// handle, a local process could replace the file between the hash check and the launch.
        /// The handle does not stop a same-user process from writing the file before this open; that
        /// write makes the hash fail, which is the intended outcome.
        /// </summary>
        public static VerifiedInstaller OpenVerified(UpdateManifest manifest, string filePath, out string error)
        {
            error = string.Empty;
            if (manifest == null) { error = "no-manifest"; return null; }

            FileStream stream;
            try
            {
                stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            }
            catch (FileNotFoundException) { error = "installer-missing"; return null; }
            catch (DirectoryNotFoundException) { error = "installer-missing"; return null; }
            catch (Exception ex)
            {
                error = "installer-unreadable:" + ex.GetType().Name;
                return null;
            }

            try
            {
                if (manifest.SetupSize > 0 && stream.Length != manifest.SetupSize)
                {
                    error = "size-mismatch";
                    stream.Dispose();
                    return null;
                }

                string actual;
                try
                {
                    actual = UpdateHashing.ComputeStreamSha256(stream);
                }
                catch (Exception ex)
                {
                    error = "hash-failed:" + ex.GetType().Name;
                    stream.Dispose();
                    return null;
                }

                if (!UpdateHashing.Matches(manifest.SetupSha256, actual))
                {
                    error = "hash-mismatch";
                    stream.Dispose();
                    return null;
                }

                stream.Position = 0;
                return new VerifiedInstaller(filePath, actual, stream);
            }
            catch (Exception ex)
            {
                error = "hash-failed:" + ex.GetType().Name;
                stream.Dispose();
                return null;
            }
        }

        /// <summary>
        /// Starts the verified installer with the user's own rights. The wizard elevates for the
        /// scheduled task itself; launching it elevated here would hand Explorer restart an
        /// administrator desktop.
        /// </summary>
        public static bool Launch(string installerPath, out string error)
        {
            return StartInstaller(installerPath, out error);
        }

        internal static bool StartInstaller(string installerPath, out string error)
        {
            error = string.Empty;
            try
            {
                if (!File.Exists(installerPath))
                {
                    error = "installer-missing";
                    return false;
                }
                ProcessStartInfo info = new ProcessStartInfo(installerPath)
                {
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(installerPath) ?? string.Empty
                };
                Process.Start(info);
                return true;
            }
            catch (Exception ex)
            {
                error = "launch-failed:" + ex.GetType().Name;
                return false;
            }
        }
    }

    /// <summary>
    /// A downloaded installer whose hash was checked through the handle that stays open until the
    /// image is loaded. The handle denies write and delete sharing, so the path cannot be swapped
    /// between verification and launch.
    /// </summary>
    public sealed class VerifiedInstaller : IDisposable
    {
        private FileStream _stream;
        private bool _disposed;

        internal VerifiedInstaller(string path, string sha256, FileStream stream)
        {
            Path = path;
            Sha256 = sha256;
            _stream = stream;
        }

        public string Path { get; private set; }
        public string Sha256 { get; private set; }

        /// <summary>Starts the installer and holds the handle briefly so the image is mapped first.</summary>
        public bool Launch(out string error)
        {
            try
            {
                if (_disposed || _stream == null)
                {
                    error = "installer-closed";
                    return false;
                }

                bool started = UpdateInstaller.StartInstaller(Path, out error);
                if (started)
                {
                    // ShellExecute returns before the new process has necessarily opened its image;
                    // keeping the share-deny handle for a moment closes the replacement window.
                    Thread.Sleep(1500);
                }
                return started;
            }
            finally
            {
                Dispose();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_stream != null) { _stream.Dispose(); _stream = null; }
        }
    }
}
