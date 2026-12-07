using System;
using System.Collections.Generic;
using NinjaTrader.Cbi;
using NinjaTraderRiskControl.Rules;

namespace NinjaTraderRiskControl.Core
{
    /// <summary>
    /// Core risk control coordinator. Enforces the global post-trade cooldown rule across all accounts.
    /// </summary>
    public sealed class RiskEngine
    {
        public const string InternalOrderNamePrefix = "RiskCtrl_";
        private static readonly TimeSpan CancelThrottleWindow = TimeSpan.FromSeconds(5);

        private readonly object syncRoot = new object();
        private readonly RiskConfig config;
        private readonly RiskLogger logger;
        private readonly DailyActivityStore activityStore;
        private readonly List<IRiskRule> rules = new List<IRiskRule>();
        private readonly Dictionary<string, DateTime> pendingCancels = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly HashSet<string> managedLiquidationAccounts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public long InterceptedOrdersCount { get; private set; }

        public event Action StatsChanged;

        public RiskEngine(RiskConfig config, RiskLogger logger, DailyActivityStore activityStore)
        {
            this.config = config ?? RiskConfig.CreateDefault();
            this.logger = logger;
            this.activityStore = activityStore ?? new DailyActivityStore(null);
            RegisterRule(new TradeCooldownRule(this.activityStore));
        }

        public RiskConfig Config
        {
            get { return config; }
        }

        public RiskLogger Logger
        {
            get { return logger; }
        }

        public DailyActivityStore ActivityStore
        {
            get { return activityStore; }
        }

        public int GetNetPosition(Account account, string masterName)
        {
            if (account == null || string.IsNullOrWhiteSpace(masterName))
                return 0;
            return GetNetPositionForMasterInstrument(account, masterName);
        }

        /// <summary>
        /// Synchronizes NinjaTrader's native Account.AccountStatus (LiquidationOnly vs Enabled)
        /// so accounts in cooldown reject new opening orders BEFORE submission.
        /// </summary>
        public void SyncAccountPreTradeStatus(Account account)
        {
            if (account == null || string.IsNullOrEmpty(account.Name))
                return;

            string reason;
            bool shouldBlock = PreTradeGateEvaluator.IsAccountBlockedForOpening(
                account.Name,
                config,
                activityStore,
                DateTime.UtcNow,
                out reason);

            if (shouldBlock)
            {
                bool needSet = false;
                lock (syncRoot)
                {
                    if (account.AccountStatus == AccountStatus.Enabled)
                    {
                        managedLiquidationAccounts.Add(account.Name);
                        needSet = true;
                    }
                }

                if (needSet)
                {
                    try
                    {
                        account.AccountStatus = AccountStatus.LiquidationOnly;
                        if (logger != null)
                            logger.Violation(string.Format("[发单前拦截已开启] {0} -> 账户已切换为 LiquidationOnly（仅允许平仓，禁止发新单）。", reason));
                    }
                    catch (Exception ex)
                    {
                        if (logger != null)
                            logger.Error(string.Format("Failed to set LiquidationOnly on {0}: {1}", account.Name, ex.Message));
                    }
                }
            }
            else
            {
                bool shouldRestore = false;
                lock (syncRoot)
                {
                    if (managedLiquidationAccounts.Remove(account.Name))
                        shouldRestore = true;
                }

                if (shouldRestore && account.AccountStatus == AccountStatus.LiquidationOnly)
                {
                    try
                    {
                        account.AccountStatus = AccountStatus.Enabled;
                        if (logger != null)
                            logger.Info(string.Format("[{0}] 冷静期已结束，账户恢复为 Enabled（允许正常下单）。", account.Name));
                    }
                    catch (Exception ex)
                    {
                        if (logger != null)
                            logger.Error(string.Format("Failed to restore Enabled status on {0}: {1}", account.Name, ex.Message));
                    }
                }
            }
        }

        public void RestoreAllManagedAccountStatuses()
        {
            List<string> names;
            lock (syncRoot)
            {
                names = new List<string>(managedLiquidationAccounts);
                managedLiquidationAccounts.Clear();
            }

            if (names.Count == 0)
                return;

            List<Account> allAccounts = new List<Account>();
            lock (Account.All)
            {
                for (int i = 0; i < Account.All.Count; i++)
                {
                    if (Account.All[i] != null)
                        allAccounts.Add(Account.All[i]);
                }
            }

            for (int i = 0; i < allAccounts.Count; i++)
            {
                Account acc = allAccounts[i];
                for (int j = 0; j < names.Count; j++)
                {
                    if (string.Equals(acc.Name, names[j], StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            if (acc.AccountStatus == AccountStatus.LiquidationOnly)
                                acc.AccountStatus = AccountStatus.Enabled;
                        }
                        catch
                        {
                            // Ignore errors during shutdown.
                        }
                        break;
                    }
                }
            }
        }

        public void RegisterRule(IRiskRule rule)
        {
            if (rule == null)
                return;

            lock (syncRoot)
            {
                rules.Add(rule);
            }
        }

        public void HandleOrderUpdate(Account account, OrderEventArgs e)
        {
            if (account == null || e == null || e.Order == null)
                return;

            Order order = e.Order;
            OrderState state = e.OrderState;

            if (IsTerminalOrCancellingState(state))
            {
                ClearPendingCancel(account.Name, order);
                return;
            }

            if (!IsActiveEvaluatableState(state))
                return;

            Instrument instrument = order.Instrument;
            if (instrument == null || instrument.MasterInstrument == null)
                return;

            string masterName = instrument.MasterInstrument.Name;
            if (string.IsNullOrWhiteSpace(masterName))
                return;

            if (IsInternalOrder(order))
                return;

            int netPosition = GetNetPositionForMasterInstrument(account, masterName);
            OrderSnapshot targetSnapshot = CreateOrderSnapshot(order, state, e.Quantity, e.Filled);
            OrderEvaluationInput input = new OrderEvaluationInput(account.Name, targetSnapshot, netPosition);

            List<IRiskRule> rulesSnapshot = GetRulesSnapshotList();
            for (int i = 0; i < rulesSnapshot.Count; i++)
            {
                IRiskRule rule = rulesSnapshot[i];
                if (!rule.IsEnabled)
                    continue;

                RiskDecision decision = rule.EvaluateOrder(input, config);
                if (decision != null && decision.IsViolation)
                {
                    if (decision.Action == RiskRuleAction.CancelOrder)
                    {
                        ExecuteOrderCancel(account, order, decision);
                        return;
                    }
                    else if (decision.Action == RiskRuleAction.Alert)
                    {
                        if (logger != null)
                            logger.Violation(decision.Reason);
                    }
                }
            }
        }

        public void HandleSimulationAccountReset(Account account)
        {
            if (account == null)
                return;

            if (activityStore != null && activityStore.ResetAccount(account.Name))
            {
                if (logger != null)
                    logger.Info(string.Format("[{0}] 检测到模拟账户重置，已重置冷静期状态。", account.Name));
                SyncAccountPreTradeStatus(account);
                NotifyStatsChanged();
            }
        }

        public void HandleExecutionUpdate(Account account, ExecutionEventArgs e)
        {
            if (account == null || e == null || e.Execution == null)
                return;

            if (e.Operation != Operation.Add || e.IsSod)
                return;

            ProcessExecution(account, e.Execution);
        }

        private void ProcessExecution(Account account, Execution execution)
        {
            if (account == null || execution == null || execution.IsSod)
                return;

            if (IsInternalOrder(execution.Order))
                return;

            if (config.CooldownSeconds <= 0)
                return;

            DateTime utcNow = DateTime.UtcNow;
            bool isInitialEntry = execution.IsInitialEntry ||
                (execution.IsEntry && execution.Position != 0 && Math.Abs(execution.Position) == execution.Quantity);
            bool isExitToFlat = execution.IsLastExit ||
                (execution.IsExit && execution.Position == 0);

            string masterName = (execution.Instrument != null && execution.Instrument.MasterInstrument != null)
                ? execution.Instrument.MasterInstrument.Name
                : string.Empty;

            if (isInitialEntry)
            {
                int remainingCooldown = activityStore.GetRemainingCooldownSeconds(account.Name, utcNow);
                if (remainingCooldown > 0 && !string.IsNullOrEmpty(masterName))
                {
                    if (logger != null)
                        logger.Violation(string.Format("[{0}] 警报：冷静期内 (剩余 {1}) 检测到 {2} 成交（未自动反手平仓，请确认来源）。",
                            account.Name, RiskConfig.FormatDuration(remainingCooldown), masterName));
                    SyncAccountPreTradeStatus(account);
                    return;
                }
            }

            if (isExitToFlat)
            {
                int cooldownSec = config.CooldownSeconds;
                activityStore.RecordExitToFlat(account.Name, masterName, utcNow, cooldownSec);
                if (logger != null)
                    logger.Info(string.Format("[{0}] 订单 ({1}) 已平仓结束，进入 {2} 冷静期（已阻止新单下发）。",
                        account.Name, masterName, RiskConfig.FormatDuration(cooldownSec)));
                SyncAccountPreTradeStatus(account);
                NotifyStatsChanged();
            }
        }

        private void ExecuteOrderCancel(Account account, Order order, RiskDecision decision)
        {
            string cancelKey = BuildOrderKey(account.Name, order);
            DateTime now = DateTime.UtcNow;

            lock (syncRoot)
            {
                DateTime lastAttempt;
                if (pendingCancels.TryGetValue(cancelKey, out lastAttempt))
                {
                    if (now - lastAttempt < CancelThrottleWindow)
                        return;
                }
                pendingCancels[cancelKey] = now;
                CleanupStaleEntries(pendingCancels, now, TimeSpan.FromMinutes(10));
            }

            try
            {
                if (logger != null)
                    logger.Violation(decision.Reason + " -> Cancelling order.");
                account.Cancel(new[] { order });
                lock (syncRoot)
                {
                    InterceptedOrdersCount++;
                }
                NotifyStatsChanged();
            }
            catch (Exception ex)
            {
                if (logger != null)
                    logger.Error(string.Format("Failed to cancel order {0} on {1}: {2}", order.OrderId, account.Name, ex.Message));
            }
        }

        private List<IRiskRule> GetRulesSnapshotList()
        {
            lock (syncRoot)
            {
                return new List<IRiskRule>(rules);
            }
        }

        private void ClearPendingCancel(string accountName, Order order)
        {
            string key = BuildOrderKey(accountName, order);
            lock (syncRoot)
            {
                pendingCancels.Remove(key);
            }
        }

        private static OrderSnapshot CreateOrderSnapshot(Order order, OrderState state, int eventQty, int filledQty)
        {
            int rawQty;
            if (state == OrderState.ChangePending || state == OrderState.ChangeSubmitted)
                rawQty = order.QuantityChanged > 0 ? order.QuantityChanged : eventQty;
            else
                rawQty = eventQty > 0 ? eventQty : order.Quantity;

            int remaining = Math.Max(0, rawQty - filledQty);
            int direction = (order.OrderAction == OrderAction.Buy || order.OrderAction == OrderAction.BuyToCover) ? 1 : -1;
            string masterName = (order.Instrument != null && order.Instrument.MasterInstrument != null)
                ? order.Instrument.MasterInstrument.Name
                : string.Empty;
            string fullName = order.Instrument != null ? order.Instrument.FullName : string.Empty;
            bool isActive = IsActiveEvaluatableState(state);
            bool isInternal = IsInternalOrder(order);

            return new OrderSnapshot(
                order.OrderId,
                masterName,
                fullName,
                direction,
                remaining,
                isActive,
                isInternal);
        }

        private static int GetNetPositionForMasterInstrument(Account account, string masterName)
        {
            int net = 0;
            List<Position> positions = SnapshotPositions(account);
            for (int i = 0; i < positions.Count; i++)
            {
                Position pos = positions[i];
                if (pos == null || pos.Instrument == null || pos.Instrument.MasterInstrument == null)
                    continue;
                if (!string.Equals(pos.Instrument.MasterInstrument.Name, masterName, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (pos.MarketPosition == MarketPosition.Long)
                    net += pos.Quantity;
                else if (pos.MarketPosition == MarketPosition.Short)
                    net -= pos.Quantity;
            }
            return net;
        }

        private static List<Position> SnapshotPositions(Account account)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    lock (account.Positions)
                    {
                        return new List<Position>(account.Positions);
                    }
                }
                catch (InvalidOperationException)
                {
                    // Retry if mutated concurrently by adapter thread.
                }
            }
            return new List<Position>();
        }

        private static bool IsInternalOrder(Order order)
        {
            return order != null &&
                   !string.IsNullOrEmpty(order.Name) &&
                   order.Name.StartsWith(InternalOrderNamePrefix, StringComparison.Ordinal);
        }

        private static bool IsActiveEvaluatableState(OrderState state)
        {
            switch (state)
            {
                case OrderState.Submitted:
                case OrderState.Accepted:
                case OrderState.Working:
                case OrderState.TriggerPending:
                case OrderState.ChangePending:
                case OrderState.ChangeSubmitted:
                case OrderState.PartFilled:
                case OrderState.AcceptedByRisk:
                case OrderState.Suspended:
                    return true;
                default:
                    return false;
            }
        }

        private static bool IsTerminalOrCancellingState(OrderState state)
        {
            switch (state)
            {
                case OrderState.CancelPending:
                case OrderState.CancelSubmitted:
                case OrderState.Cancelled:
                case OrderState.Filled:
                case OrderState.Rejected:
                case OrderState.Unknown:
                    return true;
                default:
                    return false;
            }
        }

        private static string BuildOrderKey(string accountName, Order order)
        {
            string id = !string.IsNullOrEmpty(order.OrderId) ? order.OrderId : order.Id.ToString();
            return (accountName ?? string.Empty) + "|" + id;
        }

        private static void CleanupStaleEntries(Dictionary<string, DateTime> dict, DateTime now, TimeSpan maxAge)
        {
            if (dict.Count < 64)
                return;

            List<string> staleKeys = null;
            foreach (KeyValuePair<string, DateTime> kv in dict)
            {
                if (now - kv.Value > maxAge)
                {
                    if (staleKeys == null)
                        staleKeys = new List<string>();
                    staleKeys.Add(kv.Key);
                }
            }

            if (staleKeys != null)
            {
                for (int i = 0; i < staleKeys.Count; i++)
                    dict.Remove(staleKeys[i]);
            }
        }

        private void NotifyStatsChanged()
        {
            Action handler = StatsChanged;
            if (handler != null)
            {
                try
                {
                    handler();
                }
                catch
                {
                    // Ignore UI notification errors.
                }
            }
        }
    }
}
