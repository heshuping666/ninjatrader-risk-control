using System;
using System.Collections.Generic;
using Microsoft.Win32;

namespace NinjaTraderLaunchGuard.Core
{
    public static class IfeoManager
    {
        private const string IfeoRootPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
        private const string DebuggerValueName = "Debugger";

        public static bool EnsureBlocked(IList<string> targetExecutables, string debuggerExePath, Action<string> log)
        {
            if (targetExecutables == null || targetExecutables.Count == 0 || string.IsNullOrEmpty(debuggerExePath))
                return false;

            bool anyChanged = false;
            RegistryView[] views = new[] { RegistryView.Registry64, RegistryView.Registry32 };

            for (int i = 0; i < targetExecutables.Count; i++)
            {
                string exeName = NormalizeExeName(targetExecutables[i]);
                if (string.IsNullOrEmpty(exeName))
                    continue;

                string subKeyPath = IfeoRootPath + @"\" + exeName;

                for (int v = 0; v < views.Length; v++)
                {
                    try
                    {
                        using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, views[v]))
                        using (RegistryKey key = baseKey.CreateSubKey(subKeyPath))
                        {
                            if (key == null)
                                continue;

                            string existing = key.GetValue(DebuggerValueName) as string;
                            if (!string.Equals(existing, debuggerExePath, StringComparison.OrdinalIgnoreCase))
                            {
                                key.SetValue(DebuggerValueName, debuggerExePath, RegistryValueKind.String);
                                anyChanged = true;
                                if (log != null)
                                {
                                    log(string.Format(
                                        "[IFEO] Enabled launch block for {0} ({1}) -> {2}",
                                        exeName,
                                        views[v],
                                        debuggerExePath));
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        if (log != null)
                        {
                            log(string.Format(
                                "[IFEO] Failed to set block for {0} ({1}): {2}",
                                exeName,
                                views[v],
                                ex.Message));
                        }
                    }
                }
            }

            return anyChanged;
        }

        public static bool EnsureUnblocked(IList<string> targetExecutables, Action<string> log)
        {
            if (targetExecutables == null || targetExecutables.Count == 0)
                return false;

            bool anyChanged = false;
            RegistryView[] views = new[] { RegistryView.Registry64, RegistryView.Registry32 };

            for (int i = 0; i < targetExecutables.Count; i++)
            {
                string exeName = NormalizeExeName(targetExecutables[i]);
                if (string.IsNullOrEmpty(exeName))
                    continue;

                string subKeyPath = IfeoRootPath + @"\" + exeName;

                for (int v = 0; v < views.Length; v++)
                {
                    try
                    {
                        using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, views[v]))
                        using (RegistryKey key = baseKey.OpenSubKey(subKeyPath, true))
                        {
                            if (key == null)
                                continue;

                            object existing = key.GetValue(DebuggerValueName);
                            if (existing != null)
                            {
                                key.DeleteValue(DebuggerValueName, false);
                                anyChanged = true;
                                if (log != null)
                                {
                                    log(string.Format(
                                        "[IFEO] Removed launch block for {0} ({1}).",
                                        exeName,
                                        views[v]));
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        if (log != null)
                        {
                            log(string.Format(
                                "[IFEO] Failed to remove block for {0} ({1}): {2}",
                                exeName,
                                views[v],
                                ex.Message));
                        }
                    }
                }
            }

            return anyChanged;
        }

        public static string ReadDebuggerValue(string exeName, RegistryView view)
        {
            string normalized = NormalizeExeName(exeName);
            if (string.IsNullOrEmpty(normalized))
                return null;

            string subKeyPath = IfeoRootPath + @"\" + normalized;
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                using (RegistryKey key = baseKey.OpenSubKey(subKeyPath, false))
                {
                    if (key == null)
                        return null;
                    return key.GetValue(DebuggerValueName) as string;
                }
            }
            catch
            {
                return null;
            }
        }

        private static string NormalizeExeName(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;
            string trimmed = System.IO.Path.GetFileName(value.Trim());
            if (!trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                trimmed = trimmed + ".exe";
            return trimmed;
        }
    }
}
