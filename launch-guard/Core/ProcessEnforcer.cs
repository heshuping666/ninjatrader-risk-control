using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace NinjaTraderLaunchGuard.Core
{
    public static class ProcessEnforcer
    {
        public static int TerminateMatchingProcesses(IList<string> targetExecutables, Action<string> log)
        {
            if (targetExecutables == null || targetExecutables.Count == 0)
                return 0;

            HashSet<string> targetExeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> targetProcNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < targetExecutables.Count; i++)
            {
                string exe = Path.GetFileName((targetExecutables[i] ?? string.Empty).Trim());
                if (string.IsNullOrEmpty(exe))
                    continue;
                if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    exe = exe + ".exe";

                targetExeNames.Add(exe);
                targetProcNames.Add(Path.GetFileNameWithoutExtension(exe));
            }

            if (targetExeNames.Count == 0)
                return 0;

            int currentPid = Process.GetCurrentProcess().Id;
            int killedCount = 0;
            Process[] processes;

            try
            {
                processes = Process.GetProcesses();
            }
            catch (Exception ex)
            {
                if (log != null)
                    log("[ProcessEnforcer] Failed to enumerate processes: " + ex.Message);
                return 0;
            }

            for (int i = 0; i < processes.Length; i++)
            {
                Process proc = processes[i];
                try
                {
                    if (proc.Id == currentPid || proc.Id <= 4)
                        continue;

                    string matchReason = GetMatchReason(proc, targetExeNames, targetProcNames);
                    if (matchReason == null)
                        continue;

                    string name = SafeGetProcessName(proc);
                    int pid = proc.Id;

                    proc.Kill();
                    try
                    {
                        proc.WaitForExit(3000);
                    }
                    catch
                    {
                        // Best-effort wait after kill.
                    }

                    killedCount++;
                    if (log != null)
                    {
                        log(string.Format(
                            "[ProcessEnforcer] Terminated {0} (PID={1}, Reason={2}).",
                            name,
                            pid,
                            matchReason));
                    }
                }
                catch (Exception ex)
                {
                    if (log != null)
                    {
                        log(string.Format(
                            "[ProcessEnforcer] Failed to terminate PID={0}: {1}",
                            SafeGetPid(proc),
                            ex.Message));
                    }
                }
                finally
                {
                    try { proc.Dispose(); } catch { }
                }
            }

            return killedCount;
        }

        private static string GetMatchReason(
            Process proc,
            HashSet<string> targetExeNames,
            HashSet<string> targetProcNames)
        {
            string procName = SafeGetProcessName(proc);
            if (!string.IsNullOrEmpty(procName) && targetProcNames.Contains(procName))
                return "ProcessName:" + procName;

            // Also detect renamed copies of NinjaTrader.exe via MainModule & FileVersionInfo.
            string modulePath = null;
            try
            {
                if (proc.MainModule != null)
                    modulePath = proc.MainModule.FileName;
            }
            catch
            {
                return null;
            }

            if (string.IsNullOrEmpty(modulePath))
                return null;

            string fileName = Path.GetFileName(modulePath);
            if (!string.IsNullOrEmpty(fileName) && targetExeNames.Contains(fileName))
                return "FileName:" + fileName;

            try
            {
                FileVersionInfo versionInfo = FileVersionInfo.GetVersionInfo(modulePath);
                if (versionInfo != null && !string.IsNullOrEmpty(versionInfo.OriginalFilename))
                {
                    string origName = Path.GetFileName(versionInfo.OriginalFilename.Trim());
                    if (targetExeNames.Contains(origName))
                        return "OriginalFilename:" + origName + " (Path=" + modulePath + ")";
                }
            }
            catch
            {
                // Ignore inaccessible version info.
            }

            return null;
        }

        private static string SafeGetProcessName(Process proc)
        {
            try { return proc.ProcessName; }
            catch { return string.Empty; }
        }

        private static int SafeGetPid(Process proc)
        {
            try { return proc.Id; }
            catch { return -1; }
        }
    }
}
