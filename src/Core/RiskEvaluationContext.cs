using System;

namespace NinjaTraderRiskControl.Core
{
    public sealed class OrderSnapshot
    {
        public string OrderId { get; private set; }
        public string MasterInstrumentName { get; private set; }
        public string InstrumentFullName { get; private set; }
        public int DirectionSign { get; private set; }
        public int RemainingQuantity { get; private set; }
        public bool IsActiveWorking { get; private set; }
        public bool IsInternalRiskOrder { get; private set; }

        public OrderSnapshot(
            string orderId,
            string masterInstrumentName,
            string instrumentFullName,
            int directionSign,
            int remainingQuantity,
            bool isActiveWorking,
            bool isInternalRiskOrder)
        {
            OrderId = orderId ?? string.Empty;
            MasterInstrumentName = masterInstrumentName ?? string.Empty;
            InstrumentFullName = instrumentFullName ?? string.Empty;
            DirectionSign = directionSign >= 0 ? 1 : -1;
            RemainingQuantity = Math.Max(0, remainingQuantity);
            IsActiveWorking = isActiveWorking;
            IsInternalRiskOrder = isInternalRiskOrder;
        }
    }

    public sealed class OrderEvaluationInput
    {
        public string AccountName { get; private set; }
        public OrderSnapshot TargetOrder { get; private set; }
        public int NetPosition { get; private set; }
        public bool IsSimulationAccount { get; private set; }
        public bool IsCooldownExempt { get; private set; }

        public OrderEvaluationInput(
            string accountName,
            OrderSnapshot targetOrder,
            int netPosition)
            : this(accountName, targetOrder, netPosition, false, false)
        {
        }

        public OrderEvaluationInput(
            string accountName,
            OrderSnapshot targetOrder,
            int netPosition,
            bool isExemptAccount)
            : this(accountName, targetOrder, netPosition, isExemptAccount, isExemptAccount)
        {
        }

        public OrderEvaluationInput(
            string accountName,
            OrderSnapshot targetOrder,
            int netPosition,
            bool isExemptAccount,
            bool isCooldownExempt)
        {
            AccountName = accountName ?? string.Empty;
            TargetOrder = targetOrder;
            NetPosition = netPosition;
            IsSimulationAccount = isExemptAccount;
            IsCooldownExempt = isExemptAccount || isCooldownExempt;
        }
    }
}
