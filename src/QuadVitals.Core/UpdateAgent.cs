using System;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;

namespace QuadVitals.Core
{
    /// <summary>
    /// Where an elevated download lands. The directory is created by the agent with a DACL that
    /// lets this user read and execute the package but not write or delete it, so a local process
    /// cannot swap the file after the agent's hash check.
    /// </summary>
    public static class UpdateStore
    {
        public const string RootFolderName = "QuadVitals";
        public const string UpdatesFolderName = "updates";

        public static string ProgramDataUpdatesDirectory()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                RootFolderName, UpdatesFolderName);
        }

        /// <summary>Session/user-scoped pipe name: two accounts never share an update server.</summary>
        public static string PipeName()
        {
            SecurityIdentifier user = WindowsIdentity.GetCurrent().User;
            string sid = user == null ? "unknown" : user.Value;
            return "QuadVitals.Update." + sid + ".v1";
        }

        public static string InstallerPath(string updatesDirectory, UpdateManifest manifest)
        {
            if (manifest == null) throw new ArgumentNullException("manifest");
            return Path.Combine(updatesDirectory, manifest.SetupName);
        }

        /// <summary>Old downloads lived under LocalAppData; remove them when the secure path is used.</summary>
        public static void CleanLegacyLocalUpdates()
        {
            try
            {
                string directory = UpdateInstaller.UpdatesDirectory();
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
            catch (Exception)
            {
                // A file in use or a missing directory is not worth failing an update over.
            }
        }
    }

    /// <summary>
    /// Line protocol between the dashboard and the elevated update server. Only a version crosses
    /// the pipe: URLs, hashes and paths stay inside the agent, so a same-user process cannot ask it
    /// to write arbitrary content into ProgramData.
    /// </summary>
    public static class UpdateAgentProtocol
    {
        public const string Download = "download";
        public const string Checking = "checking";
        public const string Progress = "progress";
        public const string Done = "done";
        public const string Error = "error";

        public static string FormatRequest(string version)
        {
            return Download + " " + (version ?? string.Empty);
        }

        public static bool TryParseRequest(string line, out string version)
        {
            version = string.Empty;
            if (string.IsNullOrEmpty(line)) return false;
            string[] parts = line.Trim().Split(new[] { ' ' }, 2);
            if (parts.Length != 2 || !string.Equals(parts[0], Download, StringComparison.Ordinal)) return false;
            if (!UpdateVersions.TryParse(parts[1], out int major, out int minor, out int patch)) return false;
            version = major + "." + minor + "." + patch;
            return true;
        }

        public static string FormatProgress(UpdateProgress progress)
        {
            if (progress == null) return Progress + " 0 -1 0";
            return string.Format(CultureInfo.InvariantCulture, "{0} {1} {2} {3}",
                Progress, progress.Received, progress.Total, (long)progress.BytesPerSecond);
        }

        public static bool TryParseProgress(string line, out long received, out long total, out double bytesPerSecond)
        {
            received = 0;
            total = -1;
            bytesPerSecond = 0;
            if (string.IsNullOrEmpty(line)) return false;
            string[] parts = line.Trim().Split(' ');
            if (parts.Length != 4 || !string.Equals(parts[0], Progress, StringComparison.Ordinal)) return false;
            long parsedTotal;
            double parsedRate;
            if (!long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out received)) return false;
            if (!long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedTotal)) return false;
            if (!double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out parsedRate)) return false;
            total = parsedTotal;
            bytesPerSecond = parsedRate;
            return true;
        }

        public static string FormatDone(string path)
        {
            return Done + " " + (path ?? string.Empty);
        }

        public static bool TryParseDone(string line, out string path)
        {
            path = string.Empty;
            if (string.IsNullOrEmpty(line)) return false;
            string prefix = Done + " ";
            if (!line.StartsWith(prefix, StringComparison.Ordinal)) return false;
            path = line.Substring(prefix.Length);
            return path.Length > 0;
        }

        public static string FormatError(string code, string message)
        {
            string safeCode = string.IsNullOrEmpty(code) ? "unknown" : code.Replace(' ', '-');
            return Error + " " + safeCode + " " + (message ?? string.Empty);
        }

        public static bool TryParseError(string line, out string code, out string message)
        {
            code = string.Empty;
            message = string.Empty;
            if (string.IsNullOrEmpty(line)) return false;
            string[] parts = line.Trim().Split(new[] { ' ' }, 3);
            if (parts.Length < 2 || !string.Equals(parts[0], Error, StringComparison.Ordinal)) return false;
            code = parts[1];
            message = parts.Length > 2 ? parts[2] : string.Empty;
            return true;
        }
    }

    /// <summary>
    /// Dashboard side of the update pipe. The agent owns the download; this class only sends the
    /// requested version and forwards progress. A closed connection cancels the download because
    /// the server's next progress write fails.
    /// </summary>
    public sealed class UpdateAgentClient : IDisposable
    {
        private NamedPipeClientStream _pipe;
        private StreamReader _reader;
        private StreamWriter _writer;
        private bool _disposed;

        private UpdateAgentClient(NamedPipeClientStream pipe)
        {
            _pipe = pipe;
            _reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, true);
            _writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, true) { AutoFlush = true, NewLine = "\n" };
        }

        public static bool TryConnect(int timeoutMs, out UpdateAgentClient client, out string error)
        {
            return TryConnect(UpdateStore.PipeName(), timeoutMs, out client, out error);
        }

        public static bool TryConnect(string pipeName, int timeoutMs, out UpdateAgentClient client, out string error)
        {
            client = null;
            error = string.Empty;
            if (string.IsNullOrEmpty(pipeName)) { error = "agent-unavailable"; return false; }

            NamedPipeClientStream pipe = null;
            try
            {
                pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
                    PipeOptions.None, TokenImpersonationLevel.Identification);
                pipe.Connect(timeoutMs);
                client = new UpdateAgentClient(pipe);
                return true;
            }
            catch (TimeoutException)
            {
                error = "agent-unavailable";
            }
            catch (IOException)
            {
                error = "agent-unavailable";
            }
            catch (UnauthorizedAccessException)
            {
                error = "agent-unavailable";
            }
            catch (Exception ex)
            {
                error = "agent-unavailable:" + ex.GetType().Name;
            }
            if (pipe != null) { try { pipe.Dispose(); } catch (Exception) { } }
            return false;
        }

        public bool RequestDownload(string version, Action<UpdateProgress> onProgress,
                                    Func<bool> cancelled, out string path, out string error)
        {
            path = string.Empty;
            error = string.Empty;
            try
            {
                _writer.WriteLine(UpdateAgentProtocol.FormatRequest(version));
            }
            catch (Exception ex)
            {
                error = "agent-closed:" + ex.GetType().Name;
                return false;
            }

            try
            {
                while (true)
                {
                    if (cancelled != null && cancelled())
                    {
                        error = "cancelled";
                        return false;
                    }

                    string line = _reader.ReadLine();
                    if (line == null) { error = "agent-closed"; return false; }
                    line = line.Trim();
                    if (line.Length == 0) continue;
                    if (line == UpdateAgentProtocol.Checking) continue;

                    string code;
                    string message;
                    if (UpdateAgentProtocol.TryParseError(line, out code, out message))
                    {
                        error = message.Length == 0 ? code : code + ": " + message;
                        return false;
                    }
                    if (UpdateAgentProtocol.TryParseDone(line, out path))
                    {
                        error = string.Empty;
                        return true;
                    }

                    long received;
                    long total;
                    double rate;
                    if (UpdateAgentProtocol.TryParseProgress(line, out received, out total, out rate))
                    {
                        if (onProgress != null)
                        {
                            onProgress(new UpdateProgress
                            {
                                Received = received,
                                Total = total,
                                BytesPerSecond = rate
                            });
                        }
                        continue;
                    }

                    // Unknown line: ignore it so an older/newer agent can add status lines.
                }
            }
            catch (Exception ex)
            {
                error = (cancelled != null && cancelled()) ? "cancelled" : "agent-closed:" + ex.GetType().Name;
                return false;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_writer != null) { try { _writer.Dispose(); } catch (Exception) { } _writer = null; }
            if (_reader != null) { try { _reader.Dispose(); } catch (Exception) { } _reader = null; }
            if (_pipe != null) { try { _pipe.Dispose(); } catch (Exception) { } _pipe = null; }
        }
    }
}
