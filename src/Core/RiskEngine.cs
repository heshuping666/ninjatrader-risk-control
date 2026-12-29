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
        private static readonly TimeSpan FlattenThrottleWindow = TimeSpan.FromSeconds(5);

        private readonly object syncRoot = new object();
        private readonly RiskConfig config;
        private readonly RiskLogger logger;
        private readonly DailyActivityStore activityStore;
        private readonly List<IRiskRule> rules = new List<IRiskRule>();
        private readonly Dictionary<string, DateTime> pendingCancels = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly Dictionary<string, DateTime> lastFlattenAttempts = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, AccountPnlSnapshot> latestPnlSnapshots = new Dictionary<string, AccountPnlSnapshot>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> managedLiquidationAccounts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly StopLossAdjustmentTracker stopLossTracker = new StopLossAdjustmentTracker();

        public long InterceptedOrdersCount { get; private set; }

        public event Action StatsChanged;

        public RiskEngine(RiskConfig config, RiskLogger logger, DailyActivityStore activityStore)
        {
            this.config = config ?? RiskConfig.CreateDefault();
            this.logger = logger;
            this.activityStore = activityStore ?? new DailyActivityStore(null);
            RegisterRule(new DailyLossLimitRule(this.activityStore));
            RegisterRule(new TradingSessionRule());
            RegisterRule(new MaxPositionSizeRule());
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

        public StopLossAdjustmentTracker StopLossTracker
        {
            get { return stopLossTracker; }
        }

        public AccountPnlSnapshot GetAccountPnlSnapshot(string accountName)
        {
            if (string.IsNullOrWhiteSpace(accountName))
                return null;

            lock (syncRoot)
            {
                AccountPnlSnapshot snapshot;
                if (!latestPnlSnapshots.TryGetValue(accountName.Trim(), out snapshot) || snapshot == null)
                    return null;

                return new AccountPnlSnapshot
                {
                    AccountName = snapshot.AccountName,
                    RealizedPnlUsd = snapshot.RealizedPnlUsd,
                    UnrealizedPnlUsd = snapshot.UnrealizedPnlUsd,
                    TotalDailyPnlUsd = snapshot.TotalDailyPnlUsd,
                    IsValid = snapshot.IsValid,
                    UpdatedUtc = snapshot.UpdatedUtc
                };
            }
        }

        public void HandleAccountItemUpdate(Account account, AccountItemEventArgs e)
        {
            if (account == null)
                return;

            if (e != null &&
                e.AccountItem != AccountItem.RealizedProfitLoss &&
                e.AccountItem != AccountItem.UnrealizedProfitLoss &&
                e.AccountItem != AccountItem.NetLiquidation)
                return;

            CheckDailyLossLimit(account);
        }

        public void HandlePositionUpdate(Account account, PositionEventArgs e)
        {
            if (account == null)
                return;

            CheckDailyLossLimit(account);
        }

        public void CheckDailyLossLimit(Account account)
        {
            if (account == null || string.IsNullOrEmpty(account.Name))
                return;

            if (RiskControlRuntime.IsCompletelyExemptAccount(account))
                return;

            if (account.ConnectionStatus != ConnectionStatus.Connected)
                return;

            double realized = ReadAccountUsdItem(account, AccountItem.RealizedProfitLoss);
            double unrealized = ReadAccountUsdItem(account, AccountItem.UnrealizedProfitLoss);
            DateTime utcNow = DateTime.UtcNow;

            DailyLossStatus status = DailyLossPolicy.Evaluate(realized, unrealized, config, utcNow);

            lock (syncRoot)
            {
                latestPnlSnapshots[account.Name] = new AccountPnlSnapshot
                {
                    AccountName = account.Name,
                    RealizedPnlUsd = status.RealizedPnlUsd,
                    UnrealizedPnlUsd = status.UnrealizedPnlUsd,
                    TotalDailyPnlUsd = status.TotalDailyPnlUsd,
                    IsValid = status.IsValidPnl,
                    UpdatedUtc = utcNow
                };
            }

            if (!status.IsEnforced || activityStore == null)
                return;

            bool alreadyLocked = activityStore.IsDailyLossLocked(account.Name, status.TradingDayKey);
            if (!alreadyLocked)
            {
                if (!status.IsBreached)
                    return;

                bool newlyLocked = activityStore.RecordDailyLossBreach(
                    account.Name,
                    status.TradingDayKey,
                    utcNow,
                    status.TotalDailyPnlUsd,
                    config.MaxDailyLossUsd);

                if (newlyLocked)
                {
                    if (logger != null)
                    {
                        logger.Violation(string.Format(
                            "[{0}] 触发每日亏损上限！当日总盈亏 {1}（已实现 {2} + 浮动 {3}）触及上限 -{4} -> 自动强平并撤单，账户锁定至美东 {5}（北京 {6}）自动重置。",
                            account.Name,
                            DailyLossPolicy.FormatSignedUsd(status.TotalDailyPnlUsd),
                            DailyLossPolicy.FormatSignedUsd(status.RealizedPnlUsd),
                            DailyLossPolicy.FormatSignedUsd(status.UnrealizedPnlUsd),
                            DailyLossPolicy.FormatUnsignedUsd(config.MaxDailyLossUsd),
                            status.ResetEasternLabel,
                            status.ResetBeijingLabel));
                    }

                    SyncAccountPreTradeStatus(account);
                    LiquidateAndCancelAccount(account, "触发每日亏损上限", false);
                    RiskControlRuntime.RequestPreTradeSync();
                    NotifyStatsChanged();
                }
            }
            else
            {
                LiquidateAndCancelAccount(account, "日亏锁仓期间清理残留持仓/挂单", true);
            }
        }

        public int GetNetPosition(Account account, string masterName)
        {
            if (account == null || string.IsNullOrWhiteSpace(masterName))
                return 0;
            return GetNetPositionForMasterInstrument(account, masterName);
        }

        public void GetPositionSummary(Account account, string masterName, out int netPosition, out double averagePrice)
        {
            netPosition = 0;
            averagePrice = 0.0;
            if (account == null || string.IsNullOrWhiteSpace(masterName))
                return;

            List<Position> positions = SnapshotPositions(account);
            double weightedPriceSum = 0.0;
            int totalAbsQty = 0;

            for (int i = 0; i < positions.Count; i++)
            {
                Position pos = positions[i];
                if (pos == null || pos.Instrument == null || pos.Instrument.MasterInstrument == null)
                    continue;
                if (!string.Equals(pos.Instrument.MasterInstrument.Name, masterName, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (pos.MarketPosition == MarketPosition.Long && pos.Quantity > 0)
                {
                    netPosition += pos.Quantity;
                    if (pos.AveragePrice > 0.0)
                    {
                        weightedPriceSum += pos.AveragePrice * pos.Quantity;
                        totalAbsQty += pos.Quantity;
                    }
                }
                else if (pos.MarketPosition == MarketPosition.Short && pos.Quantity > 0)
                {
                    netPosition -= pos.Quantity;
                    if (pos.AveragePrice > 0.0)
                    {
                        weightedPriceSum += pos.AveragePrice * pos.Quantity;
                        totalAbsQty += pos.Quantity;
                    }
                }
            }

            if (totalAbsQty > 0)
                averagePrice = weightedPriceSum / totalAbsQty;
        }

        public static string GetOrderTrackingKey(string accountName, Order order)
        {
            if (order == null)
                return string.Empty;
            return BuildOrderKey(accountName, order);
        }

        /// <summary>
        /// Synchronizes NinjaTrader's native Account.AccountStatus (LiquidationOnly vs Enabled)
        /// so accounts in cooldown reject new opening orders BEFORE submission.
        /// </summary>
        public void SyncAccountPreTradeStatus(Account account)
        {
            if (account == null || string.IsNullOrEmpty(account.Name))
                return;

            bool isExemptAccount = RiskControlRuntime.IsCompletelyExemptAccount(account);
            bool isCooldownExempt = RiskControlRuntime.IsCooldownExemptAccount(account);
            string reason;
            bool shouldBlock = PreTradeGateEvaluator.IsAccountBlockedForOpening(
                account.Name,
                config,
                activityStore,
                DateTime.UtcNow,
                isExemptAccount,
                isCooldownExempt,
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
                            logger.Info(string.Format("[{0}] 风控拦截已解除，账户恢复为 Enabled（允许正常下单）。", account.Name));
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

            if (RiskControlRuntime.IsCompletelyExemptAccount(account))
                return;

            Order order = e.Order;
            OrderState state = e.OrderState;

            if (IsTerminalOrCancellingState(state))
            {
                ClearPendingCancel(account.Name, order);
                if (state == OrderState.Cancelled || state == OrderState.Filled || state == OrderState.Rejected || state == OrderState.Unknown)
                    stopLossTracker.RemoveOrder(BuildOrderKey(account.Name, order));
                return;
            }

            if ((state == OrderState.Working || state == OrderState.Accepted) &&
                (order.OrderType == OrderType.StopMarket || order.OrderType == OrderType.StopLimit) &&
                order.StopPrice > 0.0)
            {
                double tickSize = (order.Instrument != null && order.Instrument.MasterInstrument != null)
                    ? order.Instrument.MasterInstrument.TickSize
                    : 0.0;
                stopLossTracker.ObserveActiveStopOrder(BuildOrderKey(account.Name, order), order.StopPrice, tickSize);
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
            bool isCooldownExempt = RiskControlRuntime.IsCooldownExemptAccount(account);
            OrderEvaluationInput input = new OrderEvaluationInput(account.Name, targetSnapshot, netPosition, false, isCooldownExempt);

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

            lock (syncRoot)
            {
                lastFlattenAttempts.Remove(account.Name);
                latestPnlSnapshots.Remove(account.Name);
            }

            if (activityStore != null && activityStore.ResetAccount(account.Name))
            {
                if (logger != null)
                    logger.Info(string.Format("[{0}] 检测到模拟账户重置，已重置冷静期与每日亏损锁定状态。", account.Name));
                SyncAccountPreTradeStatus(account);
                NotifyStatsChanged();
            }
        }

        public void HandleExecutionUpdate(Account account, ExecutionEventArgs e)
        {
            if (account == null || e == null || e.Execution == null)
                return;

            if (RiskControlRuntime.IsCompletelyExemptAccount(account))
                return;

            if (e.Operation != Operation.Add || e.IsSod)
                return;

            CheckDailyLossLimit(account);

            if (RiskControlRuntime.IsCooldownExemptAccount(account))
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

        private void LiquidateAndCancelAccount(Account account, string triggerLabel, bool respectThrottle)
        {
            if (account == null || string.IsNullOrEmpty(account.Name))
                return;

            List<Position> positions = SnapshotPositions(account);
            List<Instrument> openInstruments = new List<Instrument>();
            HashSet<string> openInstrumentKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < positions.Count; i++)
            {
                Position pos = positions[i];
                if (pos == null || pos.Instrument == null)
                    continue;
                if (pos.MarketPosition == MarketPosition.Flat || pos.Quantity == 0)
                    continue;

                string fullName = !string.IsNullOrEmpty(pos.Instrument.FullName)
                    ? pos.Instrument.FullName
                    : (pos.Instrument.MasterInstrument != null ? pos.Instrument.MasterInstrument.Name : string.Empty);

                if (string.IsNullOrEmpty(fullName) || openInstrumentKeys.Add(fullName))
                    openInstruments.Add(pos.Instrument);
            }

            List<Order> orders = SnapshotOrders(account);
            List<Order> activeOrders = new List<Order>();
            List<Order> nonPositionActiveOrders = new List<Order>();

            for (int i = 0; i < orders.Count; i++)
            {
                Order ord = orders[i];
                if (ord == null || IsTerminalOrCancellingState(ord.OrderState))
                    continue;

                activeOrders.Add(ord);

                string ordInstr = ord.Instrument != null ? ord.Instrument.FullName : string.Empty;
                if (string.IsNullOrEmpty(ordInstr) || !openInstrumentKeys.Contains(ordInstr))
                    nonPositionActiveOrders.Add(ord);
            }

            if (openInstruments.Count == 0 && activeOrders.Count == 0)
                return;

            DateTime now = DateTime.UtcNow;
            lock (syncRoot)
            {
                DateTime lastAttempt;
                if (respectThrottle && lastFlattenAttempts.TryGetValue(account.Name, out lastAttempt))
                {
                    if (now - lastAttempt < FlattenThrottleWindow)
                        return;
                }
                lastFlattenAttempts[account.Name] = now;
            }

            if (openInstruments.Count > 0)
            {
                try
                {
                    account.Flatten(openInstruments);
                    if (logger != null)
                        logger.Violation(string.Format("[{0}] {1} -> 已执行自动强平并撤销相关挂单（涉及 {2} 个持仓合约）。",
                            account.Name, triggerLabel, openInstruments.Count));
                }
                catch (Exception ex)
                {
                    if (logger != null)
                        logger.Error(string.Format("Failed to flatten positions on {0}: {1}", account.Name, ex.Message));
                }
            }

            List<Order> ordersToCancel = openInstruments.Count > 0 ? nonPositionActiveOrders : activeOrders;
            if (ordersToCancel.Count > 0)
            {
                try
                {
                    account.Cancel(ordersToCancel);
                    lock (syncRoot)
                    {
                        InterceptedOrdersCount += ordersToCancel.Count;
                    }
                    if (logger != null)
                        logger.Violation(string.Format("[{0}] {1} -> 已自动撤销 {2} 笔未成交活动挂单。",
                            account.Name, triggerLabel, ordersToCancel.Count));
                    NotifyStatsChanged();
                }
                catch (Exception ex)
                {
                    if (logger != null)
                        logger.Error(string.Format("Failed to cancel active orders on {0}: {1}", account.Name, ex.Message));
                }
            }
        }

        private static double ReadAccountUsdItem(Account account, AccountItem item)
        {
            if (account == null)
                return double.NaN;

            try
            {
                double val = account.Get(item, Currency.UsDollar);
                if (DailyLossPolicy.IsFinite(val))
                    return val;

                if (account.Denomination != Currency.UsDollar)
                {
                    double fallback = account.Get(item, account.Denomination);
                    if (DailyLossPolicy.IsFinite(fallback))
                        return fallback;
                }
            }
            catch
            {
                // Account data may be unavailable during connection transitions.
            }

            return double.NaN;
        }

        private static List<Order> SnapshotOrders(Account account)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    lock (account.Orders)
                    {
                        return new List<Order>(account.Orders);
                    }
                }
                catch (InvalidOperationException)
                {
                    // Retry if mutated concurrently by adapter thread.
                }
            }
            return new List<Order>();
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
