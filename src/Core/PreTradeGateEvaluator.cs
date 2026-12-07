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
            reason = string.Empty;
            if (config == null || string.IsNullOrWhiteSpace(accountName))
                return false;

            if (activityStore != null && config.CooldownSeconds > 0)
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
            return Evaluate(accountName, netPosition, 0, config, activityStore, utcNow);
        }

        public static PreTradePermissions Evaluate(
            string accountName,
            int netPosition,
            int orderQuantity,
            RiskConfig config,
            DailyActivityStore activityStore,
            DateTime utcNow)
        {
            PreTradePermissions perms = PreTradePermissions.Unrestricted();
            if (config == null || string.IsNullOrWhiteSpace(accountName))
                return perms;

            string accountBlockReason;
            bool accountBlocked = IsAccountBlockedForOpening(accountName, config, activityStore, utcNow, out accountBlockReason);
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

            if (config.CooldownSeconds > 0)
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

            return perms;
        }
    }
}
