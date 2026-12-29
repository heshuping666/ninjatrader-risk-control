using System;
using NinjaTraderRiskControl.Core;

namespace NinjaTraderRiskControl.Rules
{
    /// <summary>
    /// Enforces a global post-trade cooldown period (default 30 minutes) across all accounts
    /// after closing a trade back to flat, and blocks direct cross-zero reversal orders so
    /// traders cannot bypass cooldown via Reverse.
    /// </summary>
    public sealed class TradeCooldownRule : IRiskRule
    {
        private readonly DailyActivityStore activityStore;
        private readonly Func<DateTime> utcNowProvider;

        public string Name
        {
            get { return "TradeCooldownRule"; }
        }

        public bool IsEnabled
        {
            get { return true; }
        }

        public TradeCooldownRule(DailyActivityStore activityStore)
            : this(activityStore, null)
        {
        }

        public TradeCooldownRule(DailyActivityStore activityStore, Func<DateTime> utcNowProvider)
        {
            this.activityStore = activityStore;
            this.utcNowProvider = utcNowProvider ?? (Func<DateTime>)delegate { return DateTime.UtcNow; };
        }

        public RiskDecision EvaluateOrder(OrderEvaluationInput input, RiskConfig config)
        {
            if (config == null || input == null || input.TargetOrder == null || activityStore == null)
                return RiskDecision.Allowed;

            if (input.IsSimulationAccount || input.IsCooldownExempt)
                return RiskDecision.Allowed;

            OrderSnapshot target = input.TargetOrder;
            if (target.IsInternalRiskOrder || !target.IsActiveWorking || target.RemainingQuantity <= 0)
                return RiskDecision.Allowed;

            int cooldownSeconds = config.CooldownSeconds;
            if (cooldownSeconds <= 0)
                return RiskDecision.Allowed;

            int projected = input.NetPosition + (target.DirectionSign * target.RemainingQuantity);
            bool isCrossZeroReversal =
                (input.NetPosition > 0 && projected < 0) ||
                (input.NetPosition < 0 && projected > 0);

            if (isCrossZeroReversal)
            {
                string reverseReason = string.Format(
                    "[{0}] 已开启平仓冷静期 ({1})，禁止直接反手开仓 ({2})，请先平仓并等待冷静期结束。",
                    input.AccountName,
                    RiskConfig.FormatDuration(cooldownSeconds),
                    target.InstrumentFullName);
                return RiskDecision.Cancel(Name, reverseReason);
            }

            int remaining = activityStore.GetRemainingCooldownSeconds(input.AccountName, utcNowProvider());
            if (remaining <= 0)
                return RiskDecision.Allowed;

            bool isStrictlyReducing =
                (input.NetPosition > 0 && target.DirectionSign < 0 && projected >= 0) ||
                (input.NetPosition < 0 && target.DirectionSign > 0 && projected <= 0);

            if (isStrictlyReducing)
                return RiskDecision.Allowed;

            string reason = string.Format(
                "[{0}] 处于交易冷静期 (剩余 {1} / 设定 {2})，拦截订单 {3} ({4} {5})。",
                input.AccountName,
                RiskConfig.FormatDuration(remaining),
                RiskConfig.FormatDuration(cooldownSeconds),
                target.InstrumentFullName,
                target.DirectionSign > 0 ? "BUY" : "SELL",
                target.RemainingQuantity);

            return RiskDecision.Cancel(Name, reason);
        }
    }
}
