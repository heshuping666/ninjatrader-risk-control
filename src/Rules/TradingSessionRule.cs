using System;
using NinjaTraderRiskControl.Core;

namespace NinjaTraderRiskControl.Rules
{
    /// <summary>
    /// Enforces European-session start gating (default London 07:00 to Eastern 17:00) on non-simulation
    /// accounts. Blocks new entries, additions, and cross-zero reversals before European session open,
    /// while always allowing strictly reducing/closing orders on existing positions.
    /// </summary>
    public sealed class TradingSessionRule : IRiskRule
    {
        private readonly Func<DateTime> utcNowProvider;

        public string Name
        {
            get { return "TradingSessionRule"; }
        }

        public bool IsEnabled
        {
            get { return true; }
        }

        public TradingSessionRule()
            : this(null)
        {
        }

        public TradingSessionRule(Func<DateTime> utcNowProvider)
        {
            this.utcNowProvider = utcNowProvider ?? (Func<DateTime>)delegate { return DateTime.UtcNow; };
        }

        public RiskDecision EvaluateOrder(OrderEvaluationInput input, RiskConfig config)
        {
            if (config == null || input == null || input.TargetOrder == null)
                return RiskDecision.Allowed;

            if (input.IsSimulationAccount || !config.EnforceTradingSession)
                return RiskDecision.Allowed;

            OrderSnapshot target = input.TargetOrder;
            if (target.IsInternalRiskOrder || !target.IsActiveWorking || target.RemainingQuantity <= 0)
                return RiskDecision.Allowed;

            TradingSessionStatus status = TradingSessionPolicy.Evaluate(utcNowProvider(), config);
            if (status.IsWithinTradingSession)
                return RiskDecision.Allowed;

            int projected = input.NetPosition + (target.DirectionSign * target.RemainingQuantity);
            bool isStrictlyReducing =
                (input.NetPosition > 0 && target.DirectionSign < 0 && projected >= 0) ||
                (input.NetPosition < 0 && target.DirectionSign > 0 && projected <= 0);

            if (isStrictlyReducing)
                return RiskDecision.Allowed;

            string reason = string.Format(
                "[{0}] {1}，拦截订单 {2} ({3} {4})。",
                input.AccountName,
                status.BlockReason,
                target.InstrumentFullName,
                target.DirectionSign > 0 ? "BUY" : "SELL",
                target.RemainingQuantity);

            return RiskDecision.Cancel(Name, reason);
        }
    }
}
