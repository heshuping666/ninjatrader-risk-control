using System;
using NinjaTraderRiskControl.Core;

namespace NinjaTraderRiskControl.Rules
{
    /// <summary>
    /// Enforces a global maximum contract size limit (default 1 contract) across all
    /// instruments (e.g., MNQ, MGC, MES) on non-simulation accounts.
    /// Strictly closing/reducing orders are always permitted.
    /// </summary>
    public sealed class MaxPositionSizeRule : IRiskRule
    {
        public string Name
        {
            get { return "MaxPositionSizeRule"; }
        }

        public bool IsEnabled
        {
            get { return true; }
        }

        public RiskDecision EvaluateOrder(OrderEvaluationInput input, RiskConfig config)
        {
            if (config == null || input == null || input.TargetOrder == null)
                return RiskDecision.Allowed;

            if (input.IsSimulationAccount)
                return RiskDecision.Allowed;

            int maxContracts = config.MaxContracts;
            if (maxContracts <= 0)
                return RiskDecision.Allowed;

            OrderSnapshot target = input.TargetOrder;
            if (target.IsInternalRiskOrder || !target.IsActiveWorking || target.RemainingQuantity <= 0)
                return RiskDecision.Allowed;

            int projected = input.NetPosition + (target.DirectionSign * target.RemainingQuantity);
            bool isStrictlyReducing =
                (input.NetPosition > 0 && target.DirectionSign < 0 && projected >= 0) ||
                (input.NetPosition < 0 && target.DirectionSign > 0 && projected <= 0);

            if (isStrictlyReducing)
                return RiskDecision.Allowed;

            if (Math.Abs(projected) > maxContracts)
            {
                string reason = string.Format(
                    "[{0}] 超过最大仓位限制 ({1} 手)：当前持仓 {2}，订单 {3} ({4} {5}) 将导致仓位达到 {6} 手，已拦截。",
                    input.AccountName,
                    maxContracts,
                    OrderConfirmationPolicy.FormatPosition(input.NetPosition),
                    string.IsNullOrEmpty(target.InstrumentFullName) ? target.MasterInstrumentName : target.InstrumentFullName,
                    target.DirectionSign > 0 ? "BUY" : "SELL",
                    target.RemainingQuantity,
                    Math.Abs(projected));
                return RiskDecision.Cancel(Name, reason);
            }

            return RiskDecision.Allowed;
        }
    }
}
