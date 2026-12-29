using System;
using System.Collections.Generic;
using System.Globalization;

namespace NinjaTraderRiskControl.Core
{
    public enum StopLossAdjustmentReason
    {
        Unselected = 0,
        TrendStructureConfirmed = 1,
        NoneSatisfied = 2
    }

    public enum StopLossMoveDirection
    {
        Unknown = 0,
        TightenTowardProfit = 1,
        WidenTowardLoss = 2,
        Unchanged = 3
    }

    public sealed class StopLossAdjustmentRequest
    {
        public string AccountName { get; set; }
        public string InstrumentName { get; set; }
        public string ActionLabel { get; set; }
        public int NetPosition { get; set; }
        public double EntryPrice { get; set; }
        public double InitialStopPrice { get; set; }
        public double CurrentStopPrice { get; set; }
        public double TargetStopPrice { get; set; }
        public double CurrentMarketPrice { get; set; }
        public double TickSize { get; set; }
        public int AdjustmentNumber { get; set; }
        public StopLossMoveDirection MoveDirection { get; set; }
        public bool HasValidFloatingR { get; set; }
        public double OneRDistance { get; set; }
        public double FloatingR { get; set; }
    }

    public sealed class StopLossAdjustmentDecision
    {
        public bool IsAllowed { get; set; }
        public bool IsBlockedByRule { get; set; }
        public string Message { get; set; }
        public string SummaryText { get; set; }
    }

    /// <summary>
    /// Policy governing ATM stop-loss line adjustments on charts:
    /// - Profit target lines are never restricted.
    /// - The 1st adjustment of an ATM stop-loss order is allowed without confirmation so the trader
    ///   can move the preset ATM stop to their planned initial stop price (establishing 1R).
    /// - Starting from the 2nd adjustment, a confirmation dialog is required and only one condition
    ///   is allowed:
    ///     * Long: trend formed a higher high (HH) -> move stop to the new low.
    ///     * Short: trend formed a lower low (LL) -> move stop to the most recent high.
    /// </summary>
    public static class StopLossAdjustmentPolicy
    {
        public static bool HasSignificantPriceChange(double priceA, double priceB, double tickSize)
        {
            if (double.IsNaN(priceA) || double.IsInfinity(priceA) ||
                double.IsNaN(priceB) || double.IsInfinity(priceB))
                return false;

            if (priceA <= 0.0 || priceB <= 0.0)
                return false;

            double threshold = tickSize > 0.0 ? tickSize * 0.45 : 1e-6;
            return Math.Abs(priceA - priceB) >= threshold;
        }

        public static bool ShouldRequireConfirmation(
            bool isSimulationAccount,
            bool isAtmStopOrder,
            int completedAdjustmentCount,
            bool hasSignificantPriceChange)
        {
            if (isSimulationAccount || !isAtmStopOrder || !hasSignificantPriceChange)
                return false;

            // Allow the 1st adjustment (completedAdjustmentCount == 0) freely;
            // enforce confirmation starting from the 2nd adjustment (completedAdjustmentCount >= 1).
            return completedAdjustmentCount >= 1;
        }

        public static StopLossMoveDirection ClassifyMoveDirection(
            int netPosition,
            double currentStopPrice,
            double targetStopPrice,
            double tickSize)
        {
            if (!HasSignificantPriceChange(currentStopPrice, targetStopPrice, tickSize))
                return StopLossMoveDirection.Unchanged;

            if (netPosition > 0)
                return targetStopPrice > currentStopPrice
                    ? StopLossMoveDirection.TightenTowardProfit
                    : StopLossMoveDirection.WidenTowardLoss;

            if (netPosition < 0)
                return targetStopPrice < currentStopPrice
                    ? StopLossMoveDirection.TightenTowardProfit
                    : StopLossMoveDirection.WidenTowardLoss;

            return StopLossMoveDirection.Unknown;
        }

        public static bool TryCalculateFloatingR(
            int netPosition,
            double entryPrice,
            double initialStopPrice,
            double currentMarketPrice,
            out double oneRDistance,
            out double floatingR)
        {
            oneRDistance = 0.0;
            floatingR = 0.0;

            if (netPosition == 0 ||
                entryPrice <= 0.0 || double.IsNaN(entryPrice) || double.IsInfinity(entryPrice) ||
                initialStopPrice <= 0.0 || double.IsNaN(initialStopPrice) || double.IsInfinity(initialStopPrice) ||
                currentMarketPrice <= 0.0 || double.IsNaN(currentMarketPrice) || double.IsInfinity(currentMarketPrice))
            {
                return false;
            }

            if (netPosition > 0)
            {
                oneRDistance = entryPrice - initialStopPrice;
                if (oneRDistance <= 1e-9)
                    return false;

                floatingR = (currentMarketPrice - entryPrice) / oneRDistance;
                return true;
            }

            // Short position
            oneRDistance = initialStopPrice - entryPrice;
            if (oneRDistance <= 1e-9)
                return false;

            floatingR = (entryPrice - currentMarketPrice) / oneRDistance;
            return true;
        }

        public static StopLossAdjustmentRequest BuildRequest(
            string accountName,
            string instrumentName,
            string actionLabel,
            int netPosition,
            double entryPrice,
            double initialStopPrice,
            double currentStopPrice,
            double targetStopPrice,
            double currentMarketPrice,
            double tickSize,
            int completedAdjustmentCount)
        {
            double oneR;
            double floatingR;
            bool hasFloatingR = TryCalculateFloatingR(
                netPosition,
                entryPrice,
                initialStopPrice,
                currentMarketPrice,
                out oneR,
                out floatingR);

            StopLossMoveDirection moveDir = ClassifyMoveDirection(
                netPosition,
                currentStopPrice,
                targetStopPrice,
                tickSize);

            return new StopLossAdjustmentRequest
            {
                AccountName = string.IsNullOrWhiteSpace(accountName) ? "未知账户" : accountName,
                InstrumentName = string.IsNullOrWhiteSpace(instrumentName) ? "-" : instrumentName,
                ActionLabel = string.IsNullOrWhiteSpace(actionLabel) ? "调整 ATM 止损线" : actionLabel,
                NetPosition = netPosition,
                EntryPrice = entryPrice,
                InitialStopPrice = initialStopPrice,
                CurrentStopPrice = currentStopPrice,
                TargetStopPrice = targetStopPrice,
                CurrentMarketPrice = currentMarketPrice,
                TickSize = tickSize,
                AdjustmentNumber = Math.Max(2, completedAdjustmentCount + 1),
                MoveDirection = moveDir,
                HasValidFloatingR = hasFloatingR,
                OneRDistance = oneR,
                FloatingR = floatingR
            };
        }

        public static StopLossAdjustmentDecision Evaluate(
            StopLossAdjustmentRequest request,
            StopLossAdjustmentReason reason)
        {
            bool isLong = request != null && request.NetPosition > 0;
            bool isShort = request != null && request.NetPosition < 0;

            switch (reason)
            {
                case StopLossAdjustmentReason.Unselected:
                    return new StopLossAdjustmentDecision
                    {
                        IsAllowed = false,
                        IsBlockedByRule = false,
                        Message = isLong
                            ? "请确认多单是否已形成更高的高点（HH），且本次将止损移至新的低点。"
                            : (isShort
                                ? "请确认空单是否已形成更低的低点（LL），且本次将止损移至最近的高点。"
                                : "请确认本次移动止损是否满足唯一允许条件。"),
                        SummaryText = "未选择条件"
                    };

                case StopLossAdjustmentReason.TrendStructureConfirmed:
                    return new StopLossAdjustmentDecision
                    {
                        IsAllowed = true,
                        IsBlockedByRule = false,
                        Message = isLong
                            ? "符合规则：做多趋势已形成更高的高点（HH），允许将止损移至新的低点。"
                            : (isShort
                                ? "符合规则：做空趋势已形成更低的低点（LL），允许将止损移至最近的高点。"
                                : "符合规则：趋势已形成更高高点 / 更低低点，允许将止损移至对应的新低点 / 最近高点。"),
                        SummaryText = isLong
                            ? "做多：形成更高高点，止损移至新低点"
                            : (isShort
                                ? "做空：形成更低低点，止损移至最近高点"
                                : "趋势形成新高/新低，止损移至对应结构点")
                    };

                case StopLossAdjustmentReason.NoneSatisfied:
                default:
                    return new StopLossAdjustmentDecision
                    {
                        IsAllowed = false,
                        IsBlockedByRule = true,
                        Message = isLong
                            ? "禁止操作：多单尚未形成更高的高点（HH），禁止过早逼近或移动止损，避免被正常回撤扫出场损失利润。"
                            : (isShort
                                ? "禁止操作：空单尚未形成更低的低点（LL），禁止过早逼近或移动止损，避免被正常回撤扫出场损失利润。"
                                : "禁止操作：未满足趋势形成更高高点 / 更低低点的唯一条件，禁止过早逼近或移动止损。"),
                        SummaryText = "未满足唯一条件（禁止调整止损）"
                    };
            }
        }

        public static string FormatPrice(double price, double tickSize)
        {
            if (price <= 0.0 || double.IsNaN(price) || double.IsInfinity(price))
                return "-";

            int decimals = GetDecimalsFromTickSize(tickSize);
            return price.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        }

        public static string FormatR(double rValue)
        {
            if (double.IsNaN(rValue) || double.IsInfinity(rValue))
                return "-";

            string sign = rValue > 0.0 ? "+" : string.Empty;
            return sign + rValue.ToString("0.00", CultureInfo.InvariantCulture) + " R";
        }

        public static string FormatMoveDirection(StopLossMoveDirection direction)
        {
            switch (direction)
            {
                case StopLossMoveDirection.TightenTowardProfit:
                    return "向保本 / 盈利方向收紧";
                case StopLossMoveDirection.WidenTowardLoss:
                    return "向亏损方向扩大（风险增加）";
                case StopLossMoveDirection.Unchanged:
                    return "价格未变化";
                default:
                    return "调整止损价位";
            }
        }

        private static int GetDecimalsFromTickSize(double tickSize)
        {
            if (tickSize <= 0.0 || double.IsNaN(tickSize) || double.IsInfinity(tickSize))
                return 2;

            string text = tickSize.ToString("0.########", CultureInfo.InvariantCulture);
            int dot = text.IndexOf('.');
            if (dot < 0)
                return 0;

            return Math.Min(6, text.Length - dot - 1);
        }
    }

    /// <summary>
    /// Thread-safe tracker for per-order stop-loss modification counts and 1R initial stop prices.
    /// Deduplicates UI-recorded commits against subsequent broker OrderUpdate echoes at the same price.
    /// </summary>
    public sealed class StopLossAdjustmentTracker
    {
        private sealed class OrderStopState
        {
            public double InitialAtmStopPrice;
            public double BaselineStopPrice;
            public double LastKnownStopPrice;
            public double PreviousPriceBeforePending;
            public double PendingTargetPrice;
            public DateTime PendingUntilUtc;
            public double TickSize;
            public int CompletedAdjustments;
            public DateTime LastUpdatedUtc;
        }

        private static readonly TimeSpan PendingCommitWindow = TimeSpan.FromSeconds(5);

        private readonly object syncRoot = new object();
        private readonly Dictionary<string, OrderStopState> states =
            new Dictionary<string, OrderStopState>(StringComparer.Ordinal);

        public void ObserveActiveStopOrder(string orderKey, double stopPrice, double tickSize)
        {
            ObserveActiveStopOrder(orderKey, stopPrice, tickSize, DateTime.UtcNow);
        }

        public void ObserveActiveStopOrder(string orderKey, double stopPrice, double tickSize, DateTime utcNow)
        {
            if (string.IsNullOrEmpty(orderKey) || stopPrice <= 0.0 || double.IsNaN(stopPrice) || double.IsInfinity(stopPrice))
                return;

            lock (syncRoot)
            {
                OrderStopState state;
                if (!states.TryGetValue(orderKey, out state))
                {
                    states[orderKey] = new OrderStopState
                    {
                        InitialAtmStopPrice = stopPrice,
                        BaselineStopPrice = stopPrice,
                        LastKnownStopPrice = stopPrice,
                        TickSize = tickSize > 0.0 ? tickSize : 0.0,
                        CompletedAdjustments = 0,
                        LastUpdatedUtc = utcNow
                    };
                    CleanupStaleLocked(utcNow);
                    return;
                }

                if (tickSize > 0.0)
                    state.TickSize = tickSize;

                double effectiveTick = state.TickSize > 0.0 ? state.TickSize : tickSize;

                if (state.PendingTargetPrice > 0.0)
                {
                    if (!StopLossAdjustmentPolicy.HasSignificantPriceChange(state.PendingTargetPrice, stopPrice, effectiveTick))
                    {
                        // Broker confirmed the pending UI adjustment.
                        state.PendingTargetPrice = 0.0;
                        state.PreviousPriceBeforePending = 0.0;
                        state.PendingUntilUtc = DateTime.MinValue;
                        state.LastKnownStopPrice = stopPrice;
                        state.LastUpdatedUtc = utcNow;
                        return;
                    }

                    if (utcNow <= state.PendingUntilUtc &&
                        state.PreviousPriceBeforePending > 0.0 &&
                        !StopLossAdjustmentPolicy.HasSignificantPriceChange(state.PreviousPriceBeforePending, stopPrice, effectiveTick))
                    {
                        // Ignore stale pre-change echo arriving while the broker change is still in flight.
                        state.LastUpdatedUtc = utcNow;
                        return;
                    }

                    // Pending window expired or order moved to an unrelated price; clear pending guard.
                    state.PendingTargetPrice = 0.0;
                    state.PreviousPriceBeforePending = 0.0;
                    state.PendingUntilUtc = DateTime.MinValue;
                }

                if (StopLossAdjustmentPolicy.HasSignificantPriceChange(state.LastKnownStopPrice, stopPrice, effectiveTick))
                {
                    state.CompletedAdjustments++;
                    if (state.CompletedAdjustments == 1)
                        state.BaselineStopPrice = stopPrice;
                    state.LastKnownStopPrice = stopPrice;
                }

                state.LastUpdatedUtc = utcNow;
            }
        }

        public int RecordCommittedAdjustment(string orderKey, double previousStopPrice, double newStopPrice, double tickSize)
        {
            return RecordCommittedAdjustment(orderKey, previousStopPrice, newStopPrice, tickSize, DateTime.UtcNow);
        }

        public int RecordCommittedAdjustment(
            string orderKey,
            double previousStopPrice,
            double newStopPrice,
            double tickSize,
            DateTime utcNow)
        {
            if (string.IsNullOrEmpty(orderKey))
                return 0;

            lock (syncRoot)
            {
                OrderStopState state;
                if (!states.TryGetValue(orderKey, out state))
                {
                    double seedPrice = previousStopPrice > 0.0 ? previousStopPrice : newStopPrice;
                    state = new OrderStopState
                    {
                        InitialAtmStopPrice = seedPrice,
                        BaselineStopPrice = seedPrice,
                        LastKnownStopPrice = seedPrice,
                        TickSize = tickSize > 0.0 ? tickSize : 0.0,
                        CompletedAdjustments = 0,
                        LastUpdatedUtc = utcNow
                    };
                    states[orderKey] = state;
                    CleanupStaleLocked(utcNow);
                }

                if (tickSize > 0.0)
                    state.TickSize = tickSize;

                double effectiveTick = state.TickSize > 0.0 ? state.TickSize : tickSize;
                if (StopLossAdjustmentPolicy.HasSignificantPriceChange(previousStopPrice, newStopPrice, effectiveTick) &&
                    StopLossAdjustmentPolicy.HasSignificantPriceChange(state.LastKnownStopPrice, newStopPrice, effectiveTick))
                {
                    state.PreviousPriceBeforePending = state.LastKnownStopPrice;
                    state.PendingTargetPrice = newStopPrice;
                    state.PendingUntilUtc = utcNow.Add(PendingCommitWindow);
                    state.CompletedAdjustments++;
                    if (state.CompletedAdjustments == 1)
                        state.BaselineStopPrice = newStopPrice;
                    state.LastKnownStopPrice = newStopPrice;
                }

                state.LastUpdatedUtc = utcNow;
                return state.CompletedAdjustments;
            }
        }

        public int GetCompletedAdjustments(string orderKey)
        {
            if (string.IsNullOrEmpty(orderKey))
                return 0;

            lock (syncRoot)
            {
                OrderStopState state;
                return states.TryGetValue(orderKey, out state) ? state.CompletedAdjustments : 0;
            }
        }

        public double GetBaselineStopPrice(string orderKey, double fallbackPrice)
        {
            if (string.IsNullOrEmpty(orderKey))
                return fallbackPrice;

            lock (syncRoot)
            {
                OrderStopState state;
                if (states.TryGetValue(orderKey, out state) && state.BaselineStopPrice > 0.0)
                    return state.BaselineStopPrice;
                return fallbackPrice;
            }
        }

        public void RemoveOrder(string orderKey)
        {
            if (string.IsNullOrEmpty(orderKey))
                return;

            lock (syncRoot)
            {
                states.Remove(orderKey);
            }
        }

        public void Clear()
        {
            lock (syncRoot)
            {
                states.Clear();
            }
        }

        private void CleanupStaleLocked(DateTime now)
        {
            if (states.Count < 128)
                return;

            List<string> stale = null;
            foreach (KeyValuePair<string, OrderStopState> kv in states)
            {
                if (now - kv.Value.LastUpdatedUtc > TimeSpan.FromHours(24))
                {
                    if (stale == null)
                        stale = new List<string>();
                    stale.Add(kv.Key);
                }
            }

            if (stale != null)
            {
                for (int i = 0; i < stale.Count; i++)
                    states.Remove(stale[i]);
            }
        }
    }
}
