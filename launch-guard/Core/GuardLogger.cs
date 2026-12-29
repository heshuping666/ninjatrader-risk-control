using System;
using System.IO;
using System.Text;

namespace NinjaTraderLaunchGuard.Core
{
    public sealed class GuardLogger
    {
        private readonly object _sync = new object();
        private readonly string _logDirectory;

        public GuardLogger(string baseDirectory)
        {
            string root = string.IsNullOrEmpty(baseDirectory) ? GuardConfig.DefaultInstallDir : baseDirectory;
            _logDirectory = Path.Combine(root, "logs");
        }

        public void Info(string message)
        {
            Write("INFO", message);
        }

        public void Warn(string message)
        {
            Write("WARN", message);
        }

        public void Error(string message)
        {
            Write("ERROR", message);
        }

        private void Write(string level, string message)
        {
            try
            {
                DateTime beijingNow = LaunchGuardSchedule.ConvertUtcToBeijing(DateTime.UtcNow);
                string fileName = string.Format("launch_guard_{0}.log", beijingNow.ToString("yyyyMMdd"));
                string path = Path.Combine(_logDirectory, fileName);
                string line = string.Format(
                    "[{0} BJT] [{1}] {2}\r\n",
                    beijingNow.ToString("yyyy-MM-dd HH:mm:ss"),
                    level,
                    message ?? string.Empty);

                lock (_sync)
                {
                    if (!Directory.Exists(_logDirectory))
                        Directory.CreateDirectory(_logDirectory);
                    File.AppendAllText(path, line, new UTF8Encoding(false));
                }
            }
            catch
            {
                // Logging must never crash the guard service.
            }
        }
    }
}
