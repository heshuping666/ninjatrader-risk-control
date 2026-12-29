using System;

namespace NinjaTraderLaunchGuard.Core
{
    public sealed class LaunchGuardDecision
    {
        public bool IsEnabled { get; set; }
        public bool IsBlocked { get; set; }
        public DateTime CurrentUtc { get; set; }
        public DateTime CurrentBeijingTime { get; set; }
        public DateTime? NextUnlockBeijingTime { get; set; }
        public int SecondsUntilUnlock { get; set; }
        public string BlockStartLabel { get; set; }
        public string UnlockLabel { get; set; }
        public string Summary { get; set; }
    }

    /// <summary>
    /// Evaluates whether launching/running NinjaTrader is currently blocked based on Beijing Time (UTC+8).
    /// Supports both daytime windows (e.g. 06:00 -> 14:30) and overnight wrap-around windows (e.g. 23:00 -> 14:30).
    /// </summary>
    public static class LaunchGuardSchedule
    {
        private static readonly TimeZoneInfo BeijingTimeZone = ResolveBeijingTimeZone();

        public static DateTime ConvertUtcToBeijing(DateTime utcTime)
        {
            DateTime normalized = NormalizeUtc(utcTime);
            return TimeZoneInfo.ConvertTimeFromUtc(normalized, BeijingTimeZone);
        }

        public static LaunchGuardDecision Evaluate(DateTime utcNow, GuardConfig config)
        {
            GuardConfig effective = config ?? GuardConfig.CreateDefault();
            effective.Normalize();

            DateTime normalizedUtc = NormalizeUtc(utcNow);
            DateTime beijingNow = ConvertUtcToBeijing(normalizedUtc);

            TimeSpan blockStart;
            if (!GuardConfig.TryParseTimeOfDay(effective.BlockStartBeijingTime, out blockStart))
                blockStart = new TimeSpan(6, 0, 0);

            TimeSpan unlockTime;
            if (!GuardConfig.TryParseTimeOfDay(effective.UnlockBeijingTime, out unlockTime))
                unlockTime = new TimeSpan(14, 30, 0);

            string startLabel = GuardConfig.FormatTimeOfDay(blockStart);
            string unlockLabel = GuardConfig.FormatTimeOfDay(unlockTime);

            if (!effective.Enabled || blockStart == unlockTime)
            {
                return new LaunchGuardDecision
                {
                    IsEnabled = effective.Enabled,
                    IsBlocked = false,
                    CurrentUtc = normalizedUtc,
                    CurrentBeijingTime = beijingNow,
                    NextUnlockBeijingTime = null,
                    SecondsUntilUnlock = 0,
                    BlockStartLabel = startLabel,
                    UnlockLabel = unlockLabel,
                    Summary = "启动限制未启用，当前允许打开 NinjaTrader。"
                };
            }

            TimeSpan nowTod = beijingNow.TimeOfDay;
            bool isBlocked;
            DateTime nextUnlockBeijing;

            if (blockStart < unlockTime)
            {
                // Standard intraday window, e.g. 06:00 -> 14:30
                isBlocked = nowTod >= blockStart && nowTod < unlockTime;
                nextUnlockBeijing = beijingNow.Date.Add(unlockTime);
            }
            else
            {
                // Overnight wrap-around window, e.g. 23:00 -> 14:30 next day
                isBlocked = nowTod >= blockStart || nowTod < unlockTime;
                nextUnlockBeijing = (nowTod >= blockStart)
                    ? beijingNow.Date.AddDays(1).Add(unlockTime)
                    : beijingNow.Date.Add(unlockTime);
            }

            if (!isBlocked)
            {
                return new LaunchGuardDecision
                {
                    IsEnabled = true,
                    IsBlocked = false,
                    CurrentUtc = normalizedUtc,
                    CurrentBeijingTime = beijingNow,
                    NextUnlockBeijingTime = null,
                    SecondsUntilUnlock = 0,
                    BlockStartLabel = startLabel,
                    UnlockLabel = unlockLabel,
                    Summary = string.Format(
                        "当前北京时间 {0} 处于允许运行窗口（禁止时段为每日 {1} - {2}）。",
                        beijingNow.ToString("yyyy-MM-dd HH:mm:ss"),
                        startLabel,
                        unlockLabel)
                };
            }

            double diffSeconds = (nextUnlockBeijing - beijingNow).TotalSeconds;
            int secondsRemaining = diffSeconds > 0 ? (int)Math.Ceiling(diffSeconds) : 0;

            return new LaunchGuardDecision
            {
                IsEnabled = true,
                IsBlocked = true,
                CurrentUtc = normalizedUtc,
                CurrentBeijingTime = beijingNow,
                NextUnlockBeijingTime = nextUnlockBeijing,
                SecondsUntilUnlock = secondsRemaining,
                BlockStartLabel = startLabel,
                UnlockLabel = unlockLabel,
                Summary = string.Format(
                    "当前北京时间 {0} 处于禁止打开时段（每日 {1} - {2}），距离解锁还剩 {3}。",
                    beijingNow.ToString("yyyy-MM-dd HH:mm:ss"),
                    startLabel,
                    unlockLabel,
                    GuardConfig.FormatDurationChinese(secondsRemaining))
            };
        }

        private static DateTime NormalizeUtc(DateTime value)
        {
            if (value.Kind == DateTimeKind.Utc)
                return value;
            if (value.Kind == DateTimeKind.Local)
                return value.ToUniversalTime();
            return DateTime.SpecifyKind(value, DateTimeKind.Utc);
        }

        private static TimeZoneInfo ResolveBeijingTimeZone()
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");
            }
            catch
            {
                return TimeZoneInfo.CreateCustomTimeZone(
                    "China Standard Time",
                    TimeSpan.FromHours(8),
                    "(UTC+08:00) Beijing",
                    "China Standard Time");
            }
        }
    }
}
