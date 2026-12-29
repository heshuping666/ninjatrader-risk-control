using System;
using NinjaTraderRiskControl.Core;

namespace NinjaTraderRiskControl.Rules
{
    /// <summary>
    /// Enforces the intraday daily loss limit (default $200 USD realized + unrealized)
    /// on all monitored accounts (live/prop and simulator; excludes Playback/Backtest).
    /// Once breached for the current Globex trading day (resets at US Eastern 17:00),
    /// blocks all new entries, additions, and reversals while still permitting strictly
    /// closing/reducing orders so automatic or manual liquidation is never obstructed.
    /// </summary>
    public sealed class DailyLossLimitRule : IRiskRule
    {
        private readonly DailyActivityStore activityStore;
        private readonly Func<DateTime> utcNowProvider;

        public string Name
        {
            get { return "DailyLossLimitRule"; }
        }

        public bool IsEnabled
        {
            get { return true; }
        }

        public DailyLossLimitRule(DailyActivityStore activityStore)
            : this(activityStore, null)
        {
        }

        public DailyLossLimitRule(DailyActivityStore activityStore, Func<DateTime> utcNowProvider)
        {
            this.activityStore = activityStore;
            this.utcNowProvider = utcNowProvider ?? (Func<DateTime>)delegate { return DateTime.UtcNow; };
        }

        public RiskDecision EvaluateOrder(OrderEvaluationInput input, RiskConfig config)
        {
            if (config == null || input == null || input.TargetOrder == null || activityStore == null)
                return RiskDecision.Allowed;

            if (input.IsSimulationAccount || config.MaxDailyLossUsd <= 0.0)
                return RiskDecision.Allowed;

            OrderSnapshot target = input.TargetOrder;
            if (target.IsInternalRiskOrder || !target.IsActiveWorking || target.RemainingQuantity <= 0)
                return RiskDecision.Allowed;

            DateTime utcNow = utcNowProvider();
            string tradingDayKey = TradingSessionPolicy.GetTradingDayKey(utcNow, config);
            AccountActivityState lockState;
            if (!activityStore.TryGetDailyLossLock(input.AccountName, tradingDayKey, out lockState))
                return RiskDecision.Allowed;

            int projected = input.NetPosition + (target.DirectionSign * target.RemainingQuantity);
            bool isStrictlyReducing =
                (input.NetPosition > 0 && target.DirectionSign < 0 && projected >= 0) ||
                (input.NetPosition < 0 && target.DirectionSign > 0 && projected <= 0);

            if (isStrictlyReducing)
                return RiskDecision.Allowed;

            string blockReason = DailyLossPolicy.BuildAccountBlockReason(input.AccountName, config, lockState, utcNow);
            string reason = string.Format(
                "{0}，拦截订单 {1} ({2} {3})。",
                blockReason,
                string.IsNullOrEmpty(target.InstrumentFullName) ? target.MasterInstrumentName : target.InstrumentFullName,
                target.DirectionSign > 0 ? "BUY" : "SELL",
                target.RemainingQuantity);

            return RiskDecision.Cancel(Name, reason);
        }
    }
}
