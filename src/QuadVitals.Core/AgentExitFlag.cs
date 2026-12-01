using System;
using System.Globalization;
using System.IO;

namespace QuadVitals.Core
{
    /// <summary>
    /// Remembers that the user quit the product from the tray.
    ///
    /// Why: the dashboard recovers a dead agent on its own after two missed ticks, because a crashed
    /// agent would otherwise leave the offline state on screen until the next sign-in. That same
    /// recovery turned a deliberate quit into a restart two seconds later. A crash leaves no flag, so
    /// recovery keeps working for the case it was built for; a quit leaves one and the dashboard waits
    /// for the user. The next start clears it.
    /// </summary>
    public static class AgentExitFlag
    {
        public static string FlagPath
        {
            get
            {
                // Same escape hatch as the settings file: the suites must not touch the real profile.
                string overrideRoot = Environment.GetEnvironmentVariable("QUADVITALS_APPDATA");
                string appData = string.IsNullOrEmpty(overrideRoot)
                    ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
                    : overrideRoot;
                return Path.Combine(Path.Combine(appData, "QuadVitals"), "agent-exited");
            }
        }

        public static void Mark(DateTime utcNow)
        {
            try
            {
                string path = FlagPath;
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                File.WriteAllText(path, utcNow.ToString("o", CultureInfo.InvariantCulture));
            }
            catch (Exception)
            {
                // A quit that cannot leave a note is still a quit.
            }
        }

        public static bool IsSet()
        {
            DateTime ignored;
            return TryRead(out ignored);
        }

        public static bool TryRead(out DateTime exitedUtc)
        {
            exitedUtc = DateTime.MinValue;
            try
            {
                string path = FlagPath;
                if (!File.Exists(path)) return false;
                string text = File.ReadAllText(path);
                return DateTime.TryParse(text, CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out exitedUtc);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static void Clear()
        {
            try
            {
                string path = FlagPath;
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception)
            {
                // A leftover note only costs one automatic recovery attempt.
            }
        }
    }
}
