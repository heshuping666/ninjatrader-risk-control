using System;
using System.IO;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using NinjaTraderLaunchGuard.Core;

namespace NinjaTraderLaunchGuard.Service
{
    public sealed class GuardEngine
    {
        private readonly string _installDir;
        private readonly string _configPath;
        private readonly string _statusPath;
        private readonly string _blockNoticeExePath;
        private readonly GuardLogger _logger;

        private GuardConfig _config;
        private DateTime _lastConfigWriteUtc;
        private TrustedClock _clock;
        private bool? _lastBlockedState;
        private DateTime _lastStatusWriteUtc;

        public GuardEngine(string installDir)
        {
            _installDir = string.IsNullOrEmpty(installDir) ? GuardConfig.DefaultInstallDir : installDir;
            _configPath = Path.Combine(_installDir, GuardConfig.DefaultConfigFileName);
            _statusPath = Path.Combine(_installDir, "status.json");
            _blockNoticeExePath = Path.Combine(_installDir, "NinjaTraderBlockNotice.exe");
            _logger = new GuardLogger(_installDir);

            ReloadConfig(true);
            _clock = new TrustedClock(_config.NtpServers, _config.NtpTimeoutMs, _logger.Info);
        }

        public int CheckIntervalMs
        {
            get { return _config != null ? _config.CheckIntervalMs : 3000; }
        }

        public GuardLogger Logger
        {
            get { return _logger; }
        }

        public void RunTick()
        {
            ReloadConfig(false);

            TrustedTimeSnapshot timeSnapshot = _clock.GetCurrentTime(_config.NtpRefreshMinutes);
            LaunchGuardDecision decision = LaunchGuardSchedule.Evaluate(timeSnapshot.UtcNow, _config);

            bool stateChanged = !_lastBlockedState.HasValue || _lastBlockedState.Value != decision.IsBlocked;
            if (stateChanged)
            {
                _lastBlockedState = decision.IsBlocked;
                _logger.Info(string.Format(
                    "State transition -> Blocked={0} | Source={1} | BJT={2} | {3}",
                    decision.IsBlocked,
                    timeSnapshot.Source,
                    decision.CurrentBeijingTime.ToString("yyyy-MM-dd HH:mm:ss"),
                    decision.Summary));
            }

            if (decision.IsBlocked)
            {
                if (_config.EnableIfeoBlock)
                    IfeoManager.EnsureBlocked(_config.TargetExecutables, _blockNoticeExePath, _logger.Info);
                else
                    IfeoManager.EnsureUnblocked(_config.TargetExecutables, _logger.Info);

                if (_config.EnableProcessKill)
                    ProcessEnforcer.TerminateMatchingProcesses(_config.TargetExecutables, _logger.Warn);
            }
            else
            {
                IfeoManager.EnsureUnblocked(_config.TargetExecutables, _logger.Info);
            }

            DateTime nowUtc = DateTime.UtcNow;
            if (stateChanged || (nowUtc - _lastStatusWriteUtc).TotalSeconds >= 20)
            {
                _lastStatusWriteUtc = nowUtc;
                WriteStatusSnapshot(timeSnapshot, decision);
            }
        }

        public void ClearIfeoAll()
        {
            ReloadConfig(false);
            IfeoManager.EnsureUnblocked(_config.TargetExecutables, _logger.Info);
        }

        public void PrintStatusToConsole()
        {
            ReloadConfig(false);
            TrustedTimeSnapshot timeSnapshot = _clock.GetCurrentTime(_config.NtpRefreshMinutes);
            LaunchGuardDecision decision = LaunchGuardSchedule.Evaluate(timeSnapshot.UtcNow, _config);

            Console.WriteLine("=== NinjaTrader Launch Guard Status ===");
            Console.WriteLine("Config Path     : " + _configPath);
            Console.WriteLine("Enabled         : " + _config.Enabled);
            Console.WriteLine("Block Window    : " + decision.BlockStartLabel + " - " + decision.UnlockLabel + " (Beijing Time)");
            Console.WriteLine("Trusted BJT     : " + decision.CurrentBeijingTime.ToString("yyyy-MM-dd HH:mm:ss") + " (" + timeSnapshot.Source + ")");
            Console.WriteLine("Clock Drift (s) : " + timeSnapshot.SystemClockDriftSeconds.ToString("+0.0;-0.0;0.0"));
            Console.WriteLine("Currently Locked: " + (decision.IsBlocked ? "YES (BLOCKED)" : "NO (ALLOWED)"));
            if (decision.IsBlocked)
                Console.WriteLine("Unlock In       : " + GuardConfig.FormatDurationChinese(decision.SecondsUntilUnlock));

            for (int i = 0; i < _config.TargetExecutables.Count; i++)
            {
                string exe = _config.TargetExecutables[i];
                string dbg64 = IfeoManager.ReadDebuggerValue(exe, RegistryView.Registry64);
                string dbg32 = IfeoManager.ReadDebuggerValue(exe, RegistryView.Registry32);
                Console.WriteLine("IFEO [" + exe + "] x64: " + (string.IsNullOrEmpty(dbg64) ? "(none)" : dbg64));
                Console.WriteLine("IFEO [" + exe + "] x86: " + (string.IsNullOrEmpty(dbg32) ? "(none)" : dbg32));
            }
        }

        private void ReloadConfig(bool force)
        {
            try
            {
                if (!File.Exists(_configPath))
                {
                    if (force || _config == null)
                    {
                        _config = GuardConfig.LoadOrCreate(_configPath, true);
                        _lastConfigWriteUtc = File.Exists(_configPath)
                            ? File.GetLastWriteTimeUtc(_configPath)
                            : DateTime.MinValue;
                    }
                    return;
                }

                DateTime writeUtc = File.GetLastWriteTimeUtc(_configPath);
                if (!force && _config != null && writeUtc == _lastConfigWriteUtc)
                    return;

                GuardConfig loaded = GuardConfig.LoadOrCreate(_configPath, false);
                _config = loaded;
                _lastConfigWriteUtc = writeUtc;

                if (!force)
                {
                    _logger.Info(string.Format(
                        "Reloaded config: Enabled={0}, Window={1}-{2} BJT, IFEO={3}, ProcessKill={4}",
                        _config.Enabled,
                        _config.BlockStartBeijingTime,
                        _config.UnlockBeijingTime,
                        _config.EnableIfeoBlock,
                        _config.EnableProcessKill));
                    _clock = new TrustedClock(_config.NtpServers, _config.NtpTimeoutMs, _logger.Info);
                }
            }
            catch (Exception ex)
            {
                if (_config == null)
                    _config = GuardConfig.CreateDefault();
                _logger.Error("Failed to reload config: " + ex.Message);
            }
        }

        private void WriteStatusSnapshot(TrustedTimeSnapshot timeSnapshot, LaunchGuardDecision decision)
        {
            try
            {
                if (!Directory.Exists(_installDir))
                    Directory.CreateDirectory(_installDir);

                StringBuilder sb = new StringBuilder();
                sb.AppendLine("{");
                sb.AppendFormat("  \"UpdatedBeijingTime\": \"{0}\",\r\n", decision.CurrentBeijingTime.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendFormat("  \"IsBlocked\": {0},\r\n", decision.IsBlocked ? "true" : "false");
                sb.AppendFormat("  \"TimeSource\": \"{0}\",\r\n", timeSnapshot.Source);
                sb.AppendFormat("  \"IsNtpVerified\": {0},\r\n", timeSnapshot.IsNtpVerified ? "true" : "false");
                sb.AppendFormat("  \"ClockJumpDetected\": {0},\r\n", timeSnapshot.ClockJumpDetected ? "true" : "false");
                sb.AppendFormat("  \"BlockWindow\": \"{0}-{1}\",\r\n", decision.BlockStartLabel, decision.UnlockLabel);
                sb.AppendFormat("  \"SecondsUntilUnlock\": {0}\r\n", decision.SecondsUntilUnlock);
                sb.AppendLine("}");

                File.WriteAllText(_statusPath, sb.ToString(), new UTF8Encoding(false));
            }
            catch
            {
                // Non-fatal status file update.
            }
        }
    }

    public sealed class NinjaTraderGuardWindowsService : ServiceBase
    {
        private readonly string _installDir;
        private GuardEngine _engine;
        private ManualResetEvent _stopEvent;
        private Thread _workerThread;

        public NinjaTraderGuardWindowsService(string installDir)
        {
            ServiceName = GuardConfig.DefaultServiceName;
            CanStop = true;
            CanPauseAndContinue = false;
            CanShutdown = true;
            AutoLog = true;
            _installDir = installDir;
        }

        protected override void OnStart(string[] args)
        {
            _engine = new GuardEngine(_installDir);
            _engine.Logger.Info("Service starting (InstallDir=" + _installDir + ").");
            _stopEvent = new ManualResetEvent(false);
            _workerThread = new Thread(WorkerLoop);
            _workerThread.IsBackground = true;
            _workerThread.Name = "NinjaTraderLaunchGuardWorker";
            _workerThread.Start();
        }

        protected override void OnStop()
        {
            if (_engine != null)
                _engine.Logger.Info("Service stopping.");

            if (_stopEvent != null)
                _stopEvent.Set();

            if (_workerThread != null && _workerThread.IsAlive)
                _workerThread.Join(5000);

            if (_stopEvent != null)
            {
                _stopEvent.Close();
                _stopEvent = null;
            }
        }

        protected override void OnShutdown()
        {
            OnStop();
        }

        private void WorkerLoop()
        {
            while (true)
            {
                try
                {
                    _engine.RunTick();
                }
                catch (Exception ex)
                {
                    if (_engine != null)
                        _engine.Logger.Error("Unhandled error in guard loop: " + ex);
                }

                int delay = _engine != null ? _engine.CheckIntervalMs : 3000;
                if (_stopEvent.WaitOne(delay))
                    break;
            }
        }
    }

    internal static class GuardServiceProgram
    {
        private static int Main(string[] args)
        {
            if (Environment.UserInteractive)
            {
                try { Console.OutputEncoding = Encoding.UTF8; } catch { }
            }

            string installDir = ResolveInstallDir();

            if (args != null && args.Length > 0)
            {
                string cmd = (args[0] ?? string.Empty).Trim().ToLowerInvariant();
                if (cmd == "--console")
                    return RunConsoleMode(installDir);
                if (cmd == "--apply-once")
                    return RunApplyOnce(installDir);
                if (cmd == "--clear-ifeo")
                    return RunClearIfeo(installDir);
                if (cmd == "--status")
                    return RunStatus(installDir);
            }

            if (Environment.UserInteractive)
            {
                return RunStatus(installDir);
            }

            ServiceBase.Run(new NinjaTraderGuardWindowsService(installDir));
            return 0;
        }

        private static int RunConsoleMode(string installDir)
        {
            GuardEngine engine = new GuardEngine(installDir);
            Console.WriteLine("NinjaTrader Launch Guard running in console mode. Press Ctrl+C to stop.");
            ManualResetEvent exitEvent = new ManualResetEvent(false);
            Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e)
            {
                e.Cancel = true;
                exitEvent.Set();
            };

            while (true)
            {
                engine.RunTick();
                if (exitEvent.WaitOne(engine.CheckIntervalMs))
                    break;
            }
            return 0;
        }

        private static int RunApplyOnce(string installDir)
        {
            GuardEngine engine = new GuardEngine(installDir);
            engine.RunTick();
            engine.PrintStatusToConsole();
            return 0;
        }

        private static int RunClearIfeo(string installDir)
        {
            GuardEngine engine = new GuardEngine(installDir);
            engine.ClearIfeoAll();
            Console.WriteLine("Cleared IFEO Debugger entries for configured target executables.");
            return 0;
        }

        private static int RunStatus(string installDir)
        {
            GuardEngine engine = new GuardEngine(installDir);
            engine.PrintStatusToConsole();
            return 0;
        }

        private static string ResolveInstallDir()
        {
            try
            {
                string exeDir = AppDomain.CurrentDomain.BaseDirectory;
                if (!string.IsNullOrEmpty(exeDir))
                {
                    string candidate = Path.Combine(exeDir, GuardConfig.DefaultConfigFileName);
                    if (File.Exists(candidate))
                        return exeDir.TrimEnd('\\');
                }
            }
            catch
            {
                // Fall back to ProgramData directory.
            }

            return GuardConfig.DefaultInstallDir;
        }
    }
}
