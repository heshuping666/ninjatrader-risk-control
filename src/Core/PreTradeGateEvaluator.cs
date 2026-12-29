using System;

namespace NinjaTraderRiskControl.Core
{
    public sealed class PreTradePermissions
    {
        public bool IsAccountBlockedForOpening { get; set; }
        public string AccountBlockReason { get; set; }
        public bool CanBuy { get; set; }
        public bool CanSell { get; set; }
        public bool CanReverse { get; set; }
        public string BuyBlockReason { get; set; }
        public string SellBlockReason { get; set; }
        public string ReverseBlockReason { get; set; }

        public static PreTradePermissions Unrestricted()
        {
            return new PreTradePermissions
            {
                IsAccountBlockedForOpening = false,
                AccountBlockReason = string.Empty,
                CanBuy = true,
                CanSell = true,
                CanReverse = true,
                BuyBlockReason = string.Empty,
                SellBlockReason = string.Empty,
                ReverseBlockReason = string.Empty
            };
        }
    }

    /// <summary>
    /// Evaluates pre-trade UI and AccountStatus permissions before any order is submitted.
    /// Guarantees closing/reducing orders remain available while blocking new entries during cooldown.
    /// </summary>
    public static class PreTradeGateEvaluator
    {
        public static bool IsAccountBlockedForOpening(
            string accountName,
            RiskConfig config,
            DailyActivityStore activityStore,
            DateTime utcNow,
            out string reason)
        {
            return IsAccountBlockedForOpening(accountName, config, activityStore, utcNow, false, out reason);
        }

        public static bool IsAccountBlockedForOpening(
            string accountName,
            RiskConfig config,
            DailyActivityStore activityStore,
            DateTime utcNow,
            bool isExemptAccount,
            out string reason)
        {
            return IsAccountBlockedForOpening(
                accountName,
                config,
                activityStore,
                utcNow,
                isExemptAccount,
                isExemptAccount,
                out reason);
        }

        public static bool IsAccountBlockedForOpening(
            string accountName,
            RiskConfig config,
            DailyActivityStore activityStore,
            DateTime utcNow,
            bool isExemptAccount,
            bool isCooldownExempt,
            out string reason)
        {
            reason = string.Empty;
            if (isExemptAccount || config == null || string.IsNullOrWhiteSpace(accountName))
                return false;

            if (activityStore != null && config.MaxDailyLossUsd > 0.0)
            {
                string tradingDayKey = TradingSessionPolicy.GetTradingDayKey(utcNow, config);
                AccountActivityState dailyLockState;
                if (activityStore.TryGetDailyLossLock(accountName, tradingDayKey, out dailyLockState))
                {
                    reason = DailyLossPolicy.BuildAccountBlockReason(accountName, config, dailyLockState, utcNow);
                    return true;
                }
            }

            if (config.EnforceTradingSession)
            {
                TradingSessionStatus sessionStatus = TradingSessionPolicy.Evaluate(utcNow, config);
                if (!sessionStatus.IsWithinTradingSession)
                {
                    reason = string.Format("账户 [{0}] {1}", accountName, sessionStatus.BlockReason);
                    return true;
                }
            }

            if (!isCooldownExempt && activityStore != null && config.CooldownSeconds > 0)
            {
                int remaining = activityStore.GetRemainingCooldownSeconds(accountName, utcNow);
                if (remaining > 0)
                {
                    reason = string.Format("账户 [{0}] 处于平仓冷静期 (剩余 {1})", accountName, RiskConfig.FormatDuration(remaining));
                    return true;
                }
            }

            return false;
        }

        public static PreTradePermissions Evaluate(
            string accountName,
            int netPosition,
            RiskConfig config,
            DailyActivityStore activityStore,
            DateTime utcNow)
        {
            return Evaluate(accountName, netPosition, 0, config, activityStore, utcNow, false);
        }

        public static PreTradePermissions Evaluate(
            string accountName,
            int netPosition,
            int orderQuantity,
            RiskConfig config,
            DailyActivityStore activityStore,
            DateTime utcNow)
        {
            return Evaluate(accountName, netPosition, orderQuantity, config, activityStore, utcNow, false);
        }

        public static PreTradePermissions Evaluate(
            string accountName,
            int netPosition,
            int orderQuantity,
            RiskConfig config,
            DailyActivityStore activityStore,
            DateTime utcNow,
            bool isExemptAccount)
        {
            return Evaluate(
                accountName,
                netPosition,
                orderQuantity,
                config,
                activityStore,
                utcNow,
                isExemptAccount,
                isExemptAccount);
        }

        public static PreTradePermissions Evaluate(
            string accountName,
            int netPosition,
            int orderQuantity,
            RiskConfig config,
            DailyActivityStore activityStore,
            DateTime utcNow,
            bool isExemptAccount,
            bool isCooldownExempt)
        {
            PreTradePermissions perms = PreTradePermissions.Unrestricted();
            if (isExemptAccount || config == null || string.IsNullOrWhiteSpace(accountName))
                return perms;

            string accountBlockReason;
            bool accountBlocked = IsAccountBlockedForOpening(
                accountName,
                config,
                activityStore,
                utcNow,
                false,
                isCooldownExempt,
                out accountBlockReason);
            perms.IsAccountBlockedForOpening = accountBlocked;
            perms.AccountBlockReason = accountBlockReason;

            if (accountBlocked)
            {
                if (netPosition == 0)
                {
                    perms.CanBuy = false;
                    perms.CanSell = false;
                    perms.CanReverse = false;
                    perms.BuyBlockReason = accountBlockReason;
                    perms.SellBlockReason = accountBlockReason;
                    perms.ReverseBlockReason = accountBlockReason;
                }
                else if (netPosition > 0)
                {
                    perms.CanBuy = false;
                    perms.CanReverse = false;
                    perms.BuyBlockReason = accountBlockReason;
                    perms.ReverseBlockReason = accountBlockReason;
                }
                else
                {
                    perms.CanSell = false;
                    perms.CanReverse = false;
                    perms.SellBlockReason = accountBlockReason;
                    perms.ReverseBlockReason = accountBlockReason;
                }
            }

            if (!isCooldownExempt && config.CooldownSeconds > 0)
            {
                string durationText = RiskConfig.FormatDuration(config.CooldownSeconds);

                if (perms.CanReverse)
                {
                    perms.CanReverse = false;
                    perms.ReverseBlockReason = string.Format(
                        "已开启 {0} 平仓冷静期，禁止直接反手",
                        durationText);
                }

                // Prevent cross-zero reversal via oversized closing orders (e.g., Short 1 -> Buy 2).
                if (orderQuantity > 0)
                {
                    if (netPosition < 0 && orderQuantity > Math.Abs(netPosition) && perms.CanBuy)
                    {
                        int absPos = Math.Abs(netPosition);
                        perms.CanBuy = false;
                        perms.BuyBlockReason = string.Format(
                            "下单数量 ({0}) 大于当前空仓 ({1})，会直接反手绕过 {2} 冷静期，请使用 Close 或将数量调至 <= {1}",
                            orderQuantity,
                            absPos,
                            durationText);
                    }
                    else if (netPosition > 0 && orderQuantity > netPosition && perms.CanSell)
                    {
                        perms.CanSell = false;
                        perms.SellBlockReason = string.Format(
                            "下单数量 ({0}) 大于当前多仓 ({1})，会直接反手绕过 {2} 冷静期，请使用 Close 或将数量调至 <= {1}",
                            orderQuantity,
                            netPosition,
                            durationText);
                    }
                }
            }

            if (config.MaxContracts > 0)
            {
                int maxContracts = config.MaxContracts;
                if (Math.Abs(netPosition) > maxContracts && perms.CanReverse)
                {
                    perms.CanReverse = false;
                    perms.ReverseBlockReason = string.Format("当前持仓 ({0}) 超过最大仓位限制 ({1} 手)，禁止反手",
                        OrderConfirmationPolicy.FormatPosition(netPosition), maxContracts);
                }

                if (orderQuantity > 0)
                {
                    int projectedBuy = netPosition + orderQuantity;
                    bool isBuyStrictlyReducing = netPosition < 0 && projectedBuy <= 0;
                    if (!isBuyStrictlyReducing && Math.Abs(projectedBuy) > maxContracts && perms.CanBuy)
                    {
                        perms.CanBuy = false;
                        perms.BuyBlockReason = netPosition == 0
                            ? string.Format("下单数量 ({0} 手) 超过最大仓位限制 ({1} 手)，请将数量调至 <= {1}", orderQuantity, maxContracts)
                            : string.Format("当前持仓 ({0}) + 买入 ({1} 手) 将达到 {2} 手，超过最大仓位限制 ({3} 手)",
                                OrderConfirmationPolicy.FormatPosition(netPosition), orderQuantity, Math.Abs(projectedBuy), maxContracts);
                    }

                    int projectedSell = netPosition - orderQuantity;
                    bool isSellStrictlyReducing = netPosition > 0 && projectedSell >= 0;
                    if (!isSellStrictlyReducing && Math.Abs(projectedSell) > maxContracts && perms.CanSell)
                    {
                        perms.CanSell = false;
                        perms.SellBlockReason = netPosition == 0
                            ? string.Format("下单数量 ({0} 手) 超过最大仓位限制 ({1} 手)，请将数量调至 <= {1}", orderQuantity, maxContracts)
                            : string.Format("当前持仓 ({0}) + 卖出 ({1} 手) 将达到 {2} 手，超过最大仓位限制 ({3} 手)",
                                OrderConfirmationPolicy.FormatPosition(netPosition), orderQuantity, Math.Abs(projectedSell), maxContracts);
                    }
                }
                else
                {
                    if (netPosition >= maxContracts && perms.CanBuy)
                    {
                        perms.CanBuy = false;
                        perms.BuyBlockReason = string.Format("当前持仓 ({0}) 已达到最大仓位限制 ({1} 手)，禁止继续加仓",
                            OrderConfirmationPolicy.FormatPosition(netPosition), maxContracts);
                    }

                    if (netPosition <= -maxContracts && perms.CanSell)
                    {
                        perms.CanSell = false;
                        perms.SellBlockReason = string.Format("当前持仓 ({0}) 已达到最大仓位限制 ({1} 手)，禁止继续加仓",
                            OrderConfirmationPolicy.FormatPosition(netPosition), maxContracts);
                    }
                }
            }

            return perms;
        }
    }
}
