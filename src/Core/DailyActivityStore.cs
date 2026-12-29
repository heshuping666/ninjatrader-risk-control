using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace NinjaTraderRiskControl.Core
{
    public sealed class AccountActivityState
    {
        public string AccountName { get; set; }
        public long CooldownUntilUtcTicks { get; set; }
        public long LastExitUtcTicks { get; set; }
        public string LastExitInstrument { get; set; }
        public string DailyLossLockedTradingDay { get; set; }
        public long DailyLossLockedUtcTicks { get; set; }
        public double DailyLossTriggeredPnlUsd { get; set; }
        public double DailyLossLimitUsd { get; set; }
    }

    /// <summary>
    /// Thread-safe persistent store tracking per-account post-trade cooldown timers (activity.json).
    /// </summary>
    public sealed class DailyActivityStore
    {
        private readonly object syncRoot = new object();
        private readonly string filePath;
        private readonly Dictionary<string, AccountActivityState> states =
            new Dictionary<string, AccountActivityState>(StringComparer.OrdinalIgnoreCase);

        public event Action ActivityChanged;

        public DailyActivityStore(string filePath)
        {
            this.filePath = filePath;
            LoadFromDisk();
        }

        public int GetRemainingCooldownSeconds(string accountName, DateTime utcNow)
        {
            if (string.IsNullOrWhiteSpace(accountName))
                return 0;

            long nowTicks = ToUtcTicks(utcNow);
            lock (syncRoot)
            {
                AccountActivityState state;
                if (!states.TryGetValue(accountName.Trim(), out state))
                    return 0;

                if (state.CooldownUntilUtcTicks <= nowTicks)
                    return 0;

                double remainingSeconds = TimeSpan.FromTicks(state.CooldownUntilUtcTicks - nowTicks).TotalSeconds;
                return (int)Math.Ceiling(remainingSeconds);
            }
        }

        public AccountActivityState GetAccountStateSnapshot(string accountName)
        {
            if (string.IsNullOrWhiteSpace(accountName))
                return null;

            lock (syncRoot)
            {
                AccountActivityState state;
                if (!states.TryGetValue(accountName.Trim(), out state))
                    return null;

                return new AccountActivityState
                {
                    AccountName = state.AccountName,
                    CooldownUntilUtcTicks = state.CooldownUntilUtcTicks,
                    LastExitUtcTicks = state.LastExitUtcTicks,
                    LastExitInstrument = state.LastExitInstrument,
                    DailyLossLockedTradingDay = state.DailyLossLockedTradingDay,
                    DailyLossLockedUtcTicks = state.DailyLossLockedUtcTicks,
                    DailyLossTriggeredPnlUsd = state.DailyLossTriggeredPnlUsd,
                    DailyLossLimitUsd = state.DailyLossLimitUsd
                };
            }
        }

        public bool IsDailyLossLocked(string accountName, string tradingDayKey)
        {
            AccountActivityState unused;
            return TryGetDailyLossLock(accountName, tradingDayKey, out unused);
        }

        public bool TryGetDailyLossLock(string accountName, string tradingDayKey, out AccountActivityState lockState)
        {
            lockState = null;
            if (string.IsNullOrWhiteSpace(accountName) || string.IsNullOrWhiteSpace(tradingDayKey))
                return false;

            lock (syncRoot)
            {
                AccountActivityState state;
                if (!states.TryGetValue(accountName.Trim(), out state))
                    return false;

                if (!string.Equals(state.DailyLossLockedTradingDay, tradingDayKey.Trim(), StringComparison.Ordinal))
                    return false;

                lockState = new AccountActivityState
                {
                    AccountName = state.AccountName,
                    CooldownUntilUtcTicks = state.CooldownUntilUtcTicks,
                    LastExitUtcTicks = state.LastExitUtcTicks,
                    LastExitInstrument = state.LastExitInstrument,
                    DailyLossLockedTradingDay = state.DailyLossLockedTradingDay,
                    DailyLossLockedUtcTicks = state.DailyLossLockedUtcTicks,
                    DailyLossTriggeredPnlUsd = state.DailyLossTriggeredPnlUsd,
                    DailyLossLimitUsd = state.DailyLossLimitUsd
                };
                return true;
            }
        }

        public bool RecordDailyLossBreach(
            string accountName,
            string tradingDayKey,
            DateTime utcNow,
            double triggeredPnlUsd,
            double limitUsd)
        {
            if (string.IsNullOrWhiteSpace(accountName) || string.IsNullOrWhiteSpace(tradingDayKey))
                return false;

            string key = accountName.Trim();
            string dayKey = tradingDayKey.Trim();
            long nowTicks = ToUtcTicks(utcNow);
            bool newlyLocked = false;

            lock (syncRoot)
            {
                AccountActivityState state = GetOrCreateStateLocked(key);
                if (!string.Equals(state.DailyLossLockedTradingDay, dayKey, StringComparison.Ordinal))
                {
                    state.DailyLossLockedTradingDay = dayKey;
                    state.DailyLossLockedUtcTicks = nowTicks;
                    state.DailyLossTriggeredPnlUsd = triggeredPnlUsd;
                    state.DailyLossLimitUsd = limitUsd;
                    newlyLocked = true;
                }
            }

            if (newlyLocked)
            {
                SaveToDisk();
                NotifyChanged();
            }

            return newlyLocked;
        }

        public bool ClearDailyLossLock(string accountName)
        {
            if (string.IsNullOrWhiteSpace(accountName))
                return false;

            bool changed = false;
            lock (syncRoot)
            {
                AccountActivityState state;
                if (states.TryGetValue(accountName.Trim(), out state) &&
                    (!string.IsNullOrEmpty(state.DailyLossLockedTradingDay) || state.DailyLossLockedUtcTicks > 0))
                {
                    state.DailyLossLockedTradingDay = string.Empty;
                    state.DailyLossLockedUtcTicks = 0;
                    state.DailyLossTriggeredPnlUsd = 0.0;
                    state.DailyLossLimitUsd = 0.0;
                    changed = true;
                }
            }

            if (changed)
            {
                SaveToDisk();
                NotifyChanged();
            }

            return changed;
        }

        public void RecordExitToFlat(string accountName, string instrumentName, DateTime utcNow, int cooldownSeconds)
        {
            if (string.IsNullOrWhiteSpace(accountName) || cooldownSeconds <= 0)
                return;

            string key = accountName.Trim();
            long nowTicks = ToUtcTicks(utcNow);
            long untilTicks = ToUtcTicks(utcNow.AddSeconds(cooldownSeconds));

            lock (syncRoot)
            {
                AccountActivityState state = GetOrCreateStateLocked(key);
                state.LastExitUtcTicks = nowTicks;
                state.LastExitInstrument = instrumentName ?? string.Empty;
                if (untilTicks > state.CooldownUntilUtcTicks)
                    state.CooldownUntilUtcTicks = untilTicks;
            }

            SaveToDisk();
            NotifyChanged();
        }

        public bool ClearCooldown(string accountName)
        {
            if (string.IsNullOrWhiteSpace(accountName))
                return false;

            bool changed = false;
            lock (syncRoot)
            {
                AccountActivityState state;
                if (states.TryGetValue(accountName.Trim(), out state) && state.CooldownUntilUtcTicks > 0)
                {
                    state.CooldownUntilUtcTicks = 0;
                    changed = true;
                }
            }

            if (changed)
            {
                SaveToDisk();
                NotifyChanged();
            }
            return changed;
        }

        public bool ResetAccount(string accountName)
        {
            if (string.IsNullOrWhiteSpace(accountName))
                return false;

            bool changed = false;
            lock (syncRoot)
            {
                AccountActivityState state;
                if (states.TryGetValue(accountName.Trim(), out state))
                {
                    if (state.CooldownUntilUtcTicks > 0 ||
                        state.LastExitUtcTicks > 0 ||
                        !string.IsNullOrEmpty(state.DailyLossLockedTradingDay) ||
                        state.DailyLossLockedUtcTicks > 0)
                        changed = true;
                    state.CooldownUntilUtcTicks = 0;
                    state.LastExitUtcTicks = 0;
                    state.LastExitInstrument = string.Empty;
                    state.DailyLossLockedTradingDay = string.Empty;
                    state.DailyLossLockedUtcTicks = 0;
                    state.DailyLossTriggeredPnlUsd = 0.0;
                    state.DailyLossLimitUsd = 0.0;
                }
            }

            if (changed)
            {
                SaveToDisk();
                NotifyChanged();
            }
            return changed;
        }

        private AccountActivityState GetOrCreateStateLocked(string accountName)
        {
            AccountActivityState state;
            if (!states.TryGetValue(accountName, out state))
            {
                state = new AccountActivityState
                {
                    AccountName = accountName,
                    CooldownUntilUtcTicks = 0,
                    LastExitUtcTicks = 0,
                    LastExitInstrument = string.Empty,
                    DailyLossLockedTradingDay = string.Empty,
                    DailyLossLockedUtcTicks = 0,
                    DailyLossTriggeredPnlUsd = 0.0,
                    DailyLossLimitUsd = 0.0
                };
                states[accountName] = state;
            }
            return state;
        }

        private static long ToUtcTicks(DateTime dt)
        {
            DateTime utc = dt.Kind == DateTimeKind.Utc ? dt : dt.ToUniversalTime();
            return utc.Ticks;
        }

        private void LoadFromDisk()
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return;

            try
            {
                string json = File.ReadAllText(filePath);
                if (string.IsNullOrWhiteSpace(json))
                    return;

                JavaScriptSerializer serializer = new JavaScriptSerializer();
                List<AccountActivityState> list = serializer.Deserialize<List<AccountActivityState>>(json);
                if (list == null)
                    return;

                lock (syncRoot)
                {
                    states.Clear();
                    for (int i = 0; i < list.Count; i++)
                    {
                        AccountActivityState item = list[i];
                        if (item != null && !string.IsNullOrWhiteSpace(item.AccountName))
                            states[item.AccountName.Trim()] = item;
                    }
                }
            }
            catch
            {
                // Ignore corrupted activity file rather than interrupting startup.
            }
        }

        private void SaveToDisk()
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return;

            try
            {
                string dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                List<AccountActivityState> snapshot;
                lock (syncRoot)
                {
                    snapshot = new List<AccountActivityState>(states.Values);
                }

                JavaScriptSerializer serializer = new JavaScriptSerializer();
                File.WriteAllText(filePath, serializer.Serialize(snapshot));
            }
            catch
            {
                // Ignore disk errors.
            }
        }

        private void NotifyChanged()
        {
            Action handler = ActivityChanged;
            if (handler != null)
            {
                try
                {
                    handler();
                }
                catch
                {
                    // Ignore UI callback errors.
                }
            }
        }
    }
}
