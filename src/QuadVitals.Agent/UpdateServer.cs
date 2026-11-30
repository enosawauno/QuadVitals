using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using QuadVitals.Core;

namespace QuadVitals.Agent
{
    /// <summary>
    /// Elevated download service for the dashboard. The dashboard sends only a version; this
    /// server fetches the manifest itself, downloads the asset to ProgramData, verifies size and
    /// SHA-256, and returns the path. URLs, hashes and paths never cross the pipe, so a same-user
    /// process cannot turn the agent into an arbitrary file writer.
    ///
    /// The pipe DACL is the current user plus SYSTEM/Administrators. A same-user process can ask
    /// for a download; it cannot make the agent execute the package, and the package still has to
    /// match the manifest the agent fetched.
    /// </summary>
    internal sealed class UpdateServer : IDisposable
    {
        private readonly string _pipeName;
        private readonly string _rootDirectory;
        private readonly string _updatesDirectory;
        private readonly IUpdateTransport _transport;
        private readonly string _baseUrl;
        private readonly string _currentVersion;
        private readonly bool _secureDirectory;
        private readonly Thread _thread;
        private readonly ManualResetEventSlim _stop = new ManualResetEventSlim(false);
        private NamedPipeServerStream _listener;
        private bool _disposed;

        public static UpdateServer Start()
        {
            string root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                UpdateStore.RootFolderName);
            string updates = Path.Combine(root, UpdateStore.UpdatesFolderName);
            return new UpdateServer(UpdateStore.PipeName(), root, updates,
                new HttpUpdateTransport(), UpdateFeed.BaseUrl(), ProductVersion.SemVer, true);
        }

        public UpdateServer(string pipeName, string rootDirectory, string updatesDirectory,
                            IUpdateTransport transport, string baseUrl, string currentVersion,
                            bool secureDirectory)
        {
            _pipeName = pipeName;
            _rootDirectory = rootDirectory;
            _updatesDirectory = updatesDirectory;
            _transport = transport;
            _baseUrl = baseUrl;
            _currentVersion = currentVersion;
            _secureDirectory = secureDirectory;

            _thread = new Thread(Loop)
            {
                IsBackground = true,
                Name = "QuadVitals.Update"
            };
            _thread.Start();
        }

        private void Loop()
        {
            while (!_stop.IsSet)
            {
                NamedPipeServerStream server = null;
                try
                {
                    server = CreatePipe();
                    _listener = server;
                    server.WaitForConnection();
                    Handle(server);
                }
                catch (Exception)
                {
                    if (_stop.IsSet) return;
                    // A dropped client must not take the server down; reopen after a short pause.
                    _stop.Wait(200);
                }
                finally
                {
                    _listener = null;
                    if (server != null)
                    {
                        try { server.Dispose(); } catch (Exception) { }
                    }
                }
            }
        }

        private NamedPipeServerStream CreatePipe()
        {
            PipeSecurity security = new PipeSecurity();
            SecurityIdentifier user = WindowsIdentity.GetCurrent().User;
            if (user != null)
            {
                security.AddAccessRule(new PipeAccessRule(
                    user, PipeAccessRights.FullControl, AccessControlType.Allow));
            }
            security.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                PipeAccessRights.FullControl, AccessControlType.Allow));

            return new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.None, 0, 0, security);
        }

        private void Handle(NamedPipeServerStream server)
        {
            using (StreamReader reader = new StreamReader(server, Encoding.UTF8, false, 1024, true))
            using (StreamWriter writer = new StreamWriter(server, new UTF8Encoding(false), 1024, true)
                   { AutoFlush = true, NewLine = "\n" })
            {
                string version;
                if (!UpdateAgentProtocol.TryParseRequest(reader.ReadLine(), out version))
                {
                    TryWrite(writer, UpdateAgentProtocol.FormatError("bad-request", string.Empty));
                    return;
                }

                if (!TryWrite(writer, UpdateAgentProtocol.Checking)) return;
                UpdateCheckOutcome outcome = UpdateChecker.Check(_transport, _baseUrl, _currentVersion);
                if (outcome.Status != UpdateCheckStatus.Available || outcome.Manifest == null)
                {
                    TryWrite(writer, UpdateAgentProtocol.FormatError("not-available", outcome.Error));
                    return;
                }
                if (!string.Equals(outcome.LatestVersion, version, StringComparison.Ordinal))
                {
                    TryWrite(writer, UpdateAgentProtocol.FormatError("version-changed",
                        "feed now offers " + outcome.LatestVersion));
                    return;
                }

                UpdateManifest manifest = outcome.Manifest;
                if (!UpdateInstaller.IsSafeInstallerName(manifest.SetupName))
                {
                    TryWrite(writer, UpdateAgentProtocol.FormatError("bad-manifest", "unusable installer name"));
                    return;
                }

                try
                {
                    EnsureDirectory();
                }
                catch (Exception ex)
                {
                    TryWrite(writer, UpdateAgentProtocol.FormatError("store-failed", ex.GetType().Name));
                    return;
                }

                string destination = UpdateStore.InstallerPath(_updatesDirectory, manifest);
                string url;
                try
                {
                    url = UpdateFeed.InstallerUrl(_baseUrl, manifest.SetupName);
                }
                catch (ArgumentException)
                {
                    TryWrite(writer, UpdateAgentProtocol.FormatError("bad-manifest", "unusable installer url"));
                    return;
                }

                bool cancelled = false;
                UpdateDownloadResult download = UpdateDownloader.Download(_transport, url, destination,
                    progress =>
                    {
                        if (!TryWrite(writer, UpdateAgentProtocol.FormatProgress(progress))) cancelled = true;
                    },
                    () => cancelled,
                    null);

                if (cancelled || download.Cancelled)
                {
                    TryDelete(destination);
                    return;
                }
                if (!download.Ok)
                {
                    TryWrite(writer, UpdateAgentProtocol.FormatError("download-failed", download.Error));
                    return;
                }

                string verifyError;
                using (VerifiedInstaller verified = UpdateInstaller.OpenVerified(manifest, destination, out verifyError))
                {
                    if (verified == null)
                    {
                        TryDelete(destination);
                        TryWrite(writer, UpdateAgentProtocol.FormatError("verify-failed", verifyError));
                        return;
                    }
                    TryWrite(writer, UpdateAgentProtocol.FormatDone(destination));
                }
            }
        }

        /// <summary>
        /// ProgramData\QuadVitals is admin-owned and the updates folder is readable by Users but
        /// writable only by SYSTEM/Administrators. The dashboard can read and execute the package;
        /// a local process cannot replace it.
        /// </summary>
        private void EnsureDirectory()
        {
            if (!_secureDirectory)
            {
                Directory.CreateDirectory(_updatesDirectory);
                return;
            }

            Directory.CreateDirectory(_rootDirectory);
            ApplyDirectoryAcl(_rootDirectory);
            Directory.CreateDirectory(_updatesDirectory);
            ApplyDirectoryAcl(_updatesDirectory);
        }

        private static void ApplyDirectoryAcl(string path)
        {
            DirectoryInfo directory = new DirectoryInfo(path);
            DirectorySecurity security = directory.GetAccessControl();
            security.SetAccessRuleProtection(true, false);
            AddRule(security, WellKnownSidType.LocalSystemSid, FileSystemRights.FullControl);
            AddRule(security, WellKnownSidType.BuiltinAdministratorsSid, FileSystemRights.FullControl);
            AddRule(security, WellKnownSidType.BuiltinUsersSid, FileSystemRights.ReadAndExecute);
            directory.SetAccessControl(security);
        }

        private static void AddRule(DirectorySecurity security, WellKnownSidType sidType, FileSystemRights rights)
        {
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(sidType, null), rights,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
        }

        private static bool TryWrite(StreamWriter writer, string line)
        {
            try
            {
                writer.WriteLine(line);
                return true;
            }
            catch (Exception)
            {
                // The dashboard closed the pipe (cancel); the download callback flips its flag.
                return false;
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception)
            {
                // A locked partial file is harmless; the next attempt overwrites it.
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _stop.Set();
            NamedPipeServerStream listener = _listener;
            if (listener != null)
            {
                try { listener.Dispose(); } catch (Exception) { }
            }
            if (_thread != null && _thread.IsAlive) _thread.Join(2000);
            _stop.Dispose();
        }
    }
}
