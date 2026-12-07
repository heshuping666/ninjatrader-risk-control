using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace NinjaTraderRiskControl.Core
{
    public enum RiskLogLevel
    {
        Info,
        Warning,
        Violation,
        Error
    }

    public sealed class RiskLogEntry
    {
        public DateTime Timestamp { get; private set; }
        public RiskLogLevel Level { get; private set; }
        public string Message { get; private set; }
        public string FormattedLine { get; private set; }

        public RiskLogEntry(DateTime timestamp, RiskLogLevel level, string message)
        {
            Timestamp = timestamp;
            Level = level;
            Message = message ?? string.Empty;
            FormattedLine = string.Format("[{0:yyyy-MM-dd HH:mm:ss.fff}] [{1}] {2}", Timestamp, Level.ToString().ToUpperInvariant(), Message);
        }
    }

    /// <summary>
    /// Thread-safe logger writing to an optional external sink (e.g., NinjaTrader Output window),
    /// an in-memory ring buffer for UI display, and a daily log file.
    /// </summary>
    public sealed class RiskLogger
    {
        private const int MaxEntries = 500;
        private readonly object syncRoot = new object();
        private readonly LinkedList<RiskLogEntry> entries = new LinkedList<RiskLogEntry>();
        private readonly string logDirectory;
        private readonly Action<string> externalSink;

        public event Action<RiskLogEntry> EntryAdded;

        public RiskLogger(string logDirectory, Action<string> externalSink)
        {
            this.logDirectory = logDirectory;
            this.externalSink = externalSink;
        }

        public void Info(string message)
        {
            Write(RiskLogLevel.Info, message);
        }

        public void Warn(string message)
        {
            Write(RiskLogLevel.Warning, message);
        }

        public void Violation(string message)
        {
            Write(RiskLogLevel.Violation, message);
        }

        public void Error(string message)
        {
            Write(RiskLogLevel.Error, message);
        }

        public void Write(RiskLogLevel level, string message)
        {
            RiskLogEntry entry = new RiskLogEntry(DateTime.Now, level, message);

            lock (syncRoot)
            {
                entries.AddLast(entry);
                while (entries.Count > MaxEntries)
                    entries.RemoveFirst();

                AppendToFile(entry);
            }

            if (externalSink != null)
            {
                try
                {
                    externalSink("[RiskControl] " + entry.FormattedLine);
                }
                catch
                {
                    // Ignore sink errors so risk evaluation is never interrupted.
                }
            }

            Action<RiskLogEntry> handler = EntryAdded;
            if (handler != null)
            {
                try
                {
                    handler(entry);
                }
                catch
                {
                    // Ignore UI subscriber errors.
                }
            }
        }

        public List<RiskLogEntry> GetSnapshot()
        {
            lock (syncRoot)
            {
                return new List<RiskLogEntry>(entries);
            }
        }

        public void ClearMemory()
        {
            lock (syncRoot)
            {
                entries.Clear();
            }
        }

        private void AppendToFile(RiskLogEntry entry)
        {
            if (string.IsNullOrWhiteSpace(logDirectory))
                return;

            try
            {
                if (!Directory.Exists(logDirectory))
                    Directory.CreateDirectory(logDirectory);

                string fileName = string.Format("risk_control_{0:yyyyMMdd}.log", entry.Timestamp);
                string filePath = Path.Combine(logDirectory, fileName);
                File.AppendAllText(filePath, entry.FormattedLine + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // Ignore disk I/O issues to prevent blocking trading/order handling.
            }
        }
    }
}
