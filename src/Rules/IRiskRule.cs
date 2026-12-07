using NinjaTraderRiskControl.Core;

namespace NinjaTraderRiskControl.Rules
{
    public enum RiskRuleAction
    {
        Allow = 0,
        CancelOrder = 1,
        Alert = 2
    }

    public sealed class RiskDecision
    {
        public static readonly RiskDecision Allowed = new RiskDecision(RiskRuleAction.Allow, string.Empty, string.Empty);

        public RiskRuleAction Action { get; private set; }
        public string RuleName { get; private set; }
        public string Reason { get; private set; }

        public bool IsViolation
        {
            get { return Action != RiskRuleAction.Allow; }
        }

        public RiskDecision(RiskRuleAction action, string ruleName, string reason)
        {
            Action = action;
            RuleName = ruleName ?? string.Empty;
            Reason = reason ?? string.Empty;
        }

        public static RiskDecision Cancel(string ruleName, string reason)
        {
            return new RiskDecision(RiskRuleAction.CancelOrder, ruleName, reason);
        }

        public static RiskDecision Alert(string ruleName, string reason)
        {
            return new RiskDecision(RiskRuleAction.Alert, ruleName, reason);
        }
    }

    public interface IRiskRule
    {
        string Name { get; }
        bool IsEnabled { get; }

        RiskDecision EvaluateOrder(OrderEvaluationInput input, RiskConfig config);
    }
}
