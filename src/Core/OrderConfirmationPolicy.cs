using System;

namespace NinjaTraderRiskControl.Core
{
    public enum OrderConfirmationKind
    {
        None = 0,
        Entry = 1,
        Exit = 2
    }

    public enum OrderConfirmationDirection
    {
        Unknown = 0,
        Buy = 1,
        Sell = -1
    }

    public enum HigherTimeframeTrend
    {
        Unselected = 0,
        Up = 1,
        Down = 2,
        Range = 3
    }

    public enum RangeFiveMinuteSignal
    {
        Unselected = 0,
        TopBearish = 1,
        BottomBullish = 2,
        NoSignal = 3
    }

    public sealed class OrderConfirmationDecision
    {
        public bool IsAllowed { get; set; }
        public bool IsBlockedByRule { get; set; }
        public string Message { get; set; }
        public string SummaryText { get; set; }
    }

    public sealed class OrderConfirmationRequest
    {
        public string AccountName { get; set; }
        public string InstrumentName { get; set; }
        public string ActionLabel { get; set; }
        public int Quantity { get; set; }
        public int NetPosition { get; set; }
        public OrderConfirmationKind Kind { get; set; }
        public OrderConfirmationDirection Direction { get; set; }
    }

    /// <summary>
    /// Classifies order operations into Entry vs Exit and enforces 1-hour trend alignment
    /// (plus 5-minute top/bottom reversal signal validation during 1-hour ranging conditions)
    /// before Entry order submission.
    /// </summary>
    public static class OrderConfirmationPolicy
    {
        /// <summary>
        /// Classifies a directional order (Buy: +1, Sell: -1) against the current net position.
        /// </summary>
        public static OrderConfirmationKind ClassifyDirectionalOrder(int netPosition, int orderDirection, int orderQuantity)
        {
            if (orderDirection == 0)
                return OrderConfirmationKind.Entry;

            if (netPosition == 0)
                return OrderConfirmationKind.Entry;

            if (netPosition > 0)
            {
                if (orderDirection > 0)
                    return OrderConfirmationKind.Entry;

                if (orderQuantity > 0 && orderQuantity > netPosition)
                    return OrderConfirmationKind.Entry;

                return OrderConfirmationKind.Exit;
            }

            // netPosition < 0
            if (orderDirection < 0)
                return OrderConfirmationKind.Entry;

            if (orderQuantity > 0 && orderQuantity > Math.Abs(netPosition))
                return OrderConfirmationKind.Entry;

            return OrderConfirmationKind.Exit;
        }

        public static OrderConfirmationKind ClassifyExplicitExit()
        {
            return OrderConfirmationKind.Exit;
        }

        public static OrderConfirmationKind ClassifyExplicitEntry()
        {
            return OrderConfirmationKind.Entry;
        }

        /// <summary>
        /// Only non-simulation Entry operations require 1-hour trend confirmation.
        /// Exit/closing operations are not blocked by higher-timeframe trend direction.
        /// </summary>
        public static bool ShouldRequireConfirmation(bool isSimulationAccount, OrderConfirmationKind kind)
        {
            return !isSimulationAccount && kind == OrderConfirmationKind.Entry;
        }

        /// <summary>
        /// Evaluates whether the attempted order direction is allowed given the user's
        /// confirmed 1-hour trend and (when ranging) 5-minute range boundary signal.
        /// </summary>
        public static OrderConfirmationDecision EvaluateTrendConfirmation(
            OrderConfirmationDirection direction,
            HigherTimeframeTrend hourlyTrend,
            RangeFiveMinuteSignal fiveMinuteSignal)
        {
            if (direction == OrderConfirmationDirection.Unknown)
            {
                return new OrderConfirmationDecision
                {
                    IsAllowed = false,
                    IsBlockedByRule = true,
                    Message = "无法识别本次下单方向（Buy / Sell），禁止提交。",
                    SummaryText = "方向未知"
                };
            }

            if (hourlyTrend == HigherTimeframeTrend.Unselected)
            {
                return new OrderConfirmationDecision
                {
                    IsAllowed = false,
                    IsBlockedByRule = false,
                    Message = "请先选择当前 1 小时周期趋势。",
                    SummaryText = "未选择1H趋势"
                };
            }

            if (hourlyTrend == HigherTimeframeTrend.Up)
            {
                if (direction == OrderConfirmationDirection.Buy)
                {
                    return new OrderConfirmationDecision
                    {
                        IsAllowed = true,
                        IsBlockedByRule = false,
                        Message = "符合规则：1 小时周期为上涨趋势，允许顺势买入（Buy）。",
                        SummaryText = "1H=上涨"
                    };
                }

                return new OrderConfirmationDecision
                {
                    IsAllowed = false,
                    IsBlockedByRule = true,
                    Message = "禁止操作：1 小时周期为上涨趋势，不允许逆势卖出（Sell）。",
                    SummaryText = "1H=上涨（禁止Sell）"
                };
            }

            if (hourlyTrend == HigherTimeframeTrend.Down)
            {
                if (direction == OrderConfirmationDirection.Sell)
                {
                    return new OrderConfirmationDecision
                    {
                        IsAllowed = true,
                        IsBlockedByRule = false,
                        Message = "符合规则：1 小时周期为下跌趋势，允许顺势卖出（Sell）。",
                        SummaryText = "1H=下跌"
                    };
                }

                return new OrderConfirmationDecision
                {
                    IsAllowed = false,
                    IsBlockedByRule = true,
                    Message = "禁止操作：1 小时周期为下跌趋势，不允许逆势买入（Buy）。",
                    SummaryText = "1H=下跌（禁止Buy）"
                };
            }

            // hourlyTrend == HigherTimeframeTrend.Range
            if (fiveMinuteSignal == RangeFiveMinuteSignal.Unselected)
            {
                return new OrderConfirmationDecision
                {
                    IsAllowed = false,
                    IsBlockedByRule = false,
                    Message = "1 小时周期为震荡，请继续确认当前 5 分钟周期的震荡区间位置与信号。",
                    SummaryText = "1H=震荡（未选择5M信号）"
                };
            }

            if (fiveMinuteSignal == RangeFiveMinuteSignal.TopBearish)
            {
                if (direction == OrderConfirmationDirection.Sell)
                {
                    return new OrderConfirmationDecision
                    {
                        IsAllowed = true,
                        IsBlockedByRule = false,
                        Message = "符合规则：1 小时震荡，5 分钟在区间顶部摸顶后出现下跌信号，允许卖出（Sell）。",
                        SummaryText = "1H=震荡, 5M=顶部摸顶下跌信号"
                    };
                }

                return new OrderConfirmationDecision
                {
                    IsAllowed = false,
                    IsBlockedByRule = true,
                    Message = "禁止操作：当前为震荡区间顶部摸顶后的下跌信号，仅允许卖出，禁止买入（Buy）。",
                    SummaryText = "1H=震荡, 5M=顶部摸顶下跌信号（禁止Buy）"
                };
            }

            if (fiveMinuteSignal == RangeFiveMinuteSignal.BottomBullish)
            {
                if (direction == OrderConfirmationDirection.Buy)
                {
                    return new OrderConfirmationDecision
                    {
                        IsAllowed = true,
                        IsBlockedByRule = false,
                        Message = "符合规则：1 小时震荡，5 分钟在区间底部摸底后出现上涨信号，允许买入（Buy）。",
                        SummaryText = "1H=震荡, 5M=底部摸底上涨信号"
                    };
                }

                return new OrderConfirmationDecision
                {
                    IsAllowed = false,
                    IsBlockedByRule = true,
                    Message = "禁止操作：当前为震荡区间底部摸底后的上涨信号，仅允许买入，禁止卖出（Sell）。",
                    SummaryText = "1H=震荡, 5M=底部摸底上涨信号（禁止Sell）"
                };
            }

            return new OrderConfirmationDecision
            {
                IsAllowed = false,
                IsBlockedByRule = true,
                Message = "禁止操作：1 小时震荡行情下，只有在顶部摸顶出现下跌信号才能卖，或在底部摸底出现上涨信号才能买。",
                SummaryText = "1H=震荡, 5M=无有效顶底信号"
            };
        }

        public static OrderConfirmationRequest BuildRequest(
            string accountName,
            string instrumentName,
            string actionLabel,
            int quantity,
            int netPosition,
            OrderConfirmationKind kind,
            OrderConfirmationDirection direction)
        {
            return new OrderConfirmationRequest
            {
                AccountName = string.IsNullOrWhiteSpace(accountName) ? "未知账户" : accountName,
                InstrumentName = string.IsNullOrWhiteSpace(instrumentName) ? "-" : instrumentName,
                ActionLabel = string.IsNullOrWhiteSpace(actionLabel) ? "订单操作" : actionLabel,
                Quantity = quantity > 0 ? quantity : 0,
                NetPosition = netPosition,
                Kind = kind,
                Direction = direction
            };
        }

        public static string FormatPosition(int netPosition)
        {
            if (netPosition > 0)
                return string.Format("多 {0}", netPosition);
            if (netPosition < 0)
                return string.Format("空 {0}", Math.Abs(netPosition));
            return "空仓 (Flat)";
        }

        public static string FormatDirection(OrderConfirmationDirection direction)
        {
            if (direction == OrderConfirmationDirection.Buy)
                return "买入 (Buy)";
            if (direction == OrderConfirmationDirection.Sell)
                return "卖出 (Sell)";
            return "未知方向";
        }

        public static string GetKindDisplayName(OrderConfirmationKind kind)
        {
            if (kind == OrderConfirmationKind.Entry)
                return "入场操作";
            if (kind == OrderConfirmationKind.Exit)
                return "出场操作";
            return "订单操作";
        }
    }
}
