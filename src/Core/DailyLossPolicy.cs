using System;
using System.Globalization;

namespace NinjaTraderRiskControl.Core
{
    public sealed class AccountPnlSnapshot
    {
        public string AccountName { get; set; }
        public double RealizedPnlUsd { get; set; }
        public double UnrealizedPnlUsd { get; set; }
        public double TotalDailyPnlUsd { get; set; }
        public bool IsValid { get; set; }
        public DateTime UpdatedUtc { get; set; }
    }

    public sealed class DailyLossStatus
    {
        public bool IsEnforced { get; set; }
        public bool IsValidPnl { get; set; }
        public bool IsBreached { get; set; }
        public double RealizedPnlUsd { get; set; }
        public double UnrealizedPnlUsd { get; set; }
        public double TotalDailyPnlUsd { get; set; }
        public double MaxDailyLossUsd { get; set; }
        public double RemainingBufferUsd { get; set; }
        public string TradingDayKey { get; set; }
        public DateTime NextResetUtc { get; set; }
        public int SecondsUntilReset { get; set; }
        public string ResetEasternLabel { get; set; }
        public string ResetBeijingLabel { get; set; }
    }

    /// <summary>
    /// Evaluates intraday realized + unrealized P&amp;L against the configured daily loss cap
    /// (default $200 USD), resetting automatically at the Globex daily rollover (US Eastern 17:00).
    /// </summary>
    public static class DailyLossPolicy
    {
        private const double BreachEpsilonUsd = 1e-6;

        public static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        public static DailyLossStatus Evaluate(
            double realizedPnlUsd,
            double unrealizedPnlUsd,
            RiskConfig config,
            DateTime utcNow)
        {
            RiskConfig effectiveConfig = config ?? RiskConfig.CreateDefault();
            double maxLoss = effectiveConfig.MaxDailyLossUsd;
            bool enforced = IsFinite(maxLoss) && maxLoss > 0.0;

            TradingSessionStatus session = TradingSessionPolicy.Evaluate(utcNow, effectiveConfig);
            string tradingDayKey = TradingSessionPolicy.GetTradingDayKey(utcNow, effectiveConfig);
            DateTime nextResetUtc = session.SessionEndUtc;
            DateTime normalizedUtc = utcNow.Kind == DateTimeKind.Utc
                ? utcNow
                : (utcNow.Kind == DateTimeKind.Local ? utcNow.ToUniversalTime() : DateTime.SpecifyKind(utcNow, DateTimeKind.Utc));
            double diffSec = (nextResetUtc - normalizedUtc).TotalSeconds;
            int secondsUntilReset = diffSec > 0.0 ? (int)Math.Ceiling(diffSec) : 0;

            bool validPnl = IsFinite(realizedPnlUsd) && IsFinite(unrealizedPnlUsd);
            double totalPnl = validPnl ? (realizedPnlUsd + unrealizedPnlUsd) : 0.0;
            bool breached = enforced && validPnl && (totalPnl <= (-maxLoss + BreachEpsilonUsd));
            double remainingBuffer = (enforced && validPnl) ? (maxLoss + totalPnl) : 0.0;

            return new DailyLossStatus
            {
                IsEnforced = enforced,
                IsValidPnl = validPnl,
                IsBreached = breached,
                RealizedPnlUsd = validPnl ? realizedPnlUsd : 0.0,
                UnrealizedPnlUsd = validPnl ? unrealizedPnlUsd : 0.0,
                TotalDailyPnlUsd = totalPnl,
                MaxDailyLossUsd = enforced ? maxLoss : 0.0,
                RemainingBufferUsd = remainingBuffer,
                TradingDayKey = tradingDayKey,
                NextResetUtc = nextResetUtc,
                SecondsUntilReset = secondsUntilReset,
                ResetEasternLabel = session.EndEasternLabel,
                ResetBeijingLabel = session.EndBeijingLabel
            };
        }

        public static string BuildAccountBlockReason(
            string accountName,
            RiskConfig config,
            AccountActivityState lockState,
            DateTime utcNow)
        {
            RiskConfig effectiveConfig = config ?? RiskConfig.CreateDefault();
            TradingSessionStatus session = TradingSessionPolicy.Evaluate(utcNow, effectiveConfig);
            DateTime normalizedUtc = utcNow.Kind == DateTimeKind.Utc
                ? utcNow
                : (utcNow.Kind == DateTimeKind.Local ? utcNow.ToUniversalTime() : DateTime.SpecifyKind(utcNow, DateTimeKind.Utc));
            double diffSec = (session.SessionEndUtc - normalizedUtc).TotalSeconds;
            int secondsUntilReset = diffSec > 0.0 ? (int)Math.Ceiling(diffSec) : 0;

            double limitUsd = (lockState != null && lockState.DailyLossLimitUsd > 0.0)
                ? lockState.DailyLossLimitUsd
                : effectiveConfig.MaxDailyLossUsd;
            double triggeredPnl = lockState != null ? lockState.DailyLossTriggeredPnlUsd : -limitUsd;

            return string.Format(
                CultureInfo.InvariantCulture,
                "账户 [{0}] 已触发每日亏损上限 ({1} / 上限 -{2})，当日禁止新开仓（美东 {3} / 北京 {4} 重置，剩余 {5}）",
                accountName,
                FormatSignedUsd(triggeredPnl),
                FormatUnsignedUsd(limitUsd),
                session.EndEasternLabel,
                session.EndBeijingLabel,
                RiskConfig.FormatDuration(secondsUntilReset));
        }

        public static string FormatSignedUsd(double amount)
        {
            if (!IsFinite(amount))
                return "--";
            if (Math.Abs(amount) < 0.005)
                return "$0.00";
            if (amount > 0.0)
                return "+$" + amount.ToString("F2", CultureInfo.InvariantCulture);
            return "-$" + Math.Abs(amount).ToString("F2", CultureInfo.InvariantCulture);
        }

        public static string FormatUnsignedUsd(double amount)
        {
            if (!IsFinite(amount))
                return "--";
            return "$" + Math.Abs(amount).ToString("F2", CultureInfo.InvariantCulture);
        }
    }
}
