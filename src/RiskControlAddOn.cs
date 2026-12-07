using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using NinjaTrader.Cbi;
using NinjaTrader.Code;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Tools;
using NinjaTrader.NinjaScript;
using NinjaTraderRiskControl.Core;
using NinjaTraderRiskControl.UI;

namespace NinjaTraderRiskControl.Core
{
    /// <summary>
    /// Process-wide singleton coordinator shared between RiskControlAddOn and RiskControlWindow.
    /// </summary>
    public static class RiskControlRuntime
    {
        private static readonly object syncRoot = new object();
        private static readonly HashSet<Account> subscribedAccounts = new HashSet<Account>();
        private static PreTradeUiGuard uiGuard;
        private static bool initialized;

        public static RiskEngine Engine { get; private set; }
        public static DailyActivityStore ActivityStore { get; private set; }
        public static string BaseDirectory { get; private set; }
        public static string ConfigFilePath { get; private set; }
        public static string ActivityFilePath { get; private set; }

        public static event Action AccountsChanged;

        public static void Initialize()
        {
            lock (syncRoot)
            {
                if (initialized)
                    return;

                string userDir = NinjaTrader.Core.Globals.UserDataDir;
                BaseDirectory = Path.Combine(userDir, "RiskControl");
                ConfigFilePath = Path.Combine(BaseDirectory, "config.json");
                ActivityFilePath = Path.Combine(BaseDirectory, "activity.json");
                string logDir = Path.Combine(BaseDirectory, "logs");

                RiskConfig config = RiskConfig.LoadOrCreate(ConfigFilePath);
                DailyActivityStore activityStore = new DailyActivityStore(ActivityFilePath);
                RiskLogger logger = new RiskLogger(logDir, delegate(string msg)
                {
                    Output.Process(msg, PrintTo.OutputTab1);
                });

                ActivityStore = activityStore;
                Engine = new RiskEngine(config, logger, activityStore);
                uiGuard = new PreTradeUiGuard();
                initialized = true;

                activityStore.ActivityChanged += RequestPreTradeSync;
                Account.AccountStatusUpdate += OnAccountStatusUpdate;
                Account.SimulationAccountReset += OnAccountSimulationReset;
                Connection.ConnectionStatusUpdate += OnConnectionStatusUpdate;

                EnsureAllAccountsSubscribedLocked();
                uiGuard.Start();
                logger.Info(string.Format(
                    "RiskControl 插件已启动：所有账户平仓结束后强制冷静期 {0}（发单前拦截已开启）。配置文件: {1}",
                    RiskConfig.FormatDuration(config.CooldownSeconds),
                    ConfigFilePath));
            }
        }

        public static void RequestPreTradeSync()
        {
            PreTradeUiGuard guard = uiGuard;
            if (guard != null)
                guard.RequestSync();
        }

        public static void NotifyWindowClosed(Window window)
        {
            PreTradeUiGuard guard = uiGuard;
            if (guard != null)
                guard.OnWindowClosed(window);
        }

        public static void SyncAllAccountsPreTradeStatus()
        {
            RiskEngine engine = Engine;
            if (engine == null)
                return;

            List<Account> snapshot = new List<Account>();
            lock (Account.All)
            {
                for (int i = 0; i < Account.All.Count; i++)
                {
                    if (IsMonitorableAccount(Account.All[i]))
                        snapshot.Add(Account.All[i]);
                }
            }

            for (int i = 0; i < snapshot.Count; i++)
                engine.SyncAccountPreTradeStatus(snapshot[i]);
        }

        public static void EnsureAllAccountsSubscribed()
        {
            lock (syncRoot)
            {
                if (!initialized)
                    return;
                EnsureAllAccountsSubscribedLocked();
            }
        }

        public static void Shutdown()
        {
            lock (syncRoot)
            {
                if (!initialized)
                    return;

                if (ActivityStore != null)
                    ActivityStore.ActivityChanged -= RequestPreTradeSync;

                Account.AccountStatusUpdate -= OnAccountStatusUpdate;
                Account.SimulationAccountReset -= OnAccountSimulationReset;
                Connection.ConnectionStatusUpdate -= OnConnectionStatusUpdate;

                if (uiGuard != null)
                {
                    uiGuard.Stop();
                    uiGuard = null;
                }

                if (Engine != null)
                    Engine.RestoreAllManagedAccountStatuses();

                foreach (Account acc in subscribedAccounts)
                {
                    if (acc != null)
                    {
                        acc.OrderUpdate -= OnAccountOrderUpdate;
                        acc.ExecutionUpdate -= OnAccountExecutionUpdate;
                    }
                }
                subscribedAccounts.Clear();

                if (Engine != null && Engine.Logger != null)
                    Engine.Logger.Info("RiskControl 插件已卸载。");

                Engine = null;
                ActivityStore = null;
                initialized = false;
            }
        }

        public static bool IsMonitorableAccount(Account account)
        {
            if (account == null || string.IsNullOrEmpty(account.Name))
                return false;
            if (string.Equals(account.Name, "Backtest", StringComparison.OrdinalIgnoreCase))
                return false;
            if (account.AccountStatus == AccountStatus.Disabled || account.AccountStatus == AccountStatus.Excluded)
                return false;
            return account.ConnectionStatus == ConnectionStatus.Connected;
        }

        private static void EnsureAllAccountsSubscribedLocked()
        {
            List<Account> snapshot = new List<Account>();
            lock (Account.All)
            {
                for (int i = 0; i < Account.All.Count; i++)
                {
                    if (Account.All[i] != null)
                        snapshot.Add(Account.All[i]);
                }
            }

            List<Account> toRemove = null;
            foreach (Account sub in subscribedAccounts)
            {
                if (!IsMonitorableAccount(sub))
                {
                    if (toRemove == null)
                        toRemove = new List<Account>();
                    toRemove.Add(sub);
                }
            }

            if (toRemove != null)
            {
                for (int i = 0; i < toRemove.Count; i++)
                {
                    Account acc = toRemove[i];
                    acc.OrderUpdate -= OnAccountOrderUpdate;
                    acc.ExecutionUpdate -= OnAccountExecutionUpdate;
                    subscribedAccounts.Remove(acc);
                }
            }

            for (int i = 0; i < snapshot.Count; i++)
            {
                if (IsMonitorableAccount(snapshot[i]))
                    SubscribeAccountLocked(snapshot[i]);
            }
        }

        private static void SubscribeAccountLocked(Account account)
        {
            if (!IsMonitorableAccount(account) || subscribedAccounts.Contains(account))
                return;

            account.OrderUpdate += OnAccountOrderUpdate;
            account.ExecutionUpdate += OnAccountExecutionUpdate;
            subscribedAccounts.Add(account);

            if (Engine != null)
            {
                if (Engine.Logger != null)
                    Engine.Logger.Info("已挂载账户冷静期监控: " + account.Name);
                Engine.SyncAccountPreTradeStatus(account);
            }
        }

        private static void OnAccountStatusUpdate(object sender, AccountStatusEventArgs e)
        {
            lock (syncRoot)
            {
                if (!initialized)
                    return;

                EnsureAllAccountsSubscribedLocked();
            }
            NotifyAccountsChanged();
        }

        private static void OnConnectionStatusUpdate(object sender, ConnectionStatusEventArgs e)
        {
            lock (syncRoot)
            {
                if (!initialized)
                    return;
                EnsureAllAccountsSubscribedLocked();
            }
            NotifyAccountsChanged();
        }

        private static void NotifyAccountsChanged()
        {
            Action handler = AccountsChanged;
            if (handler != null)
            {
                try
                {
                    handler();
                }
                catch
                {
                    // Ignore UI callback errors.
                }
            }
        }

        private static void OnAccountOrderUpdate(object sender, OrderEventArgs e)
        {
            RiskEngine engine = Engine;
            Account account = sender as Account;
            if (engine != null && account != null)
                engine.HandleOrderUpdate(account, e);
        }

        private static void OnAccountExecutionUpdate(object sender, ExecutionEventArgs e)
        {
            RiskEngine engine = Engine;
            Account account = sender as Account;
            if (engine != null && account != null)
                engine.HandleExecutionUpdate(account, e);
        }

        private static void OnAccountSimulationReset(object sender, EventArgs e)
        {
            RiskEngine engine = Engine;
            Account account = sender as Account;
            if (engine != null && account != null)
                engine.HandleSimulationAccountReset(account);
        }
    }
}

namespace NinjaTrader.NinjaScript.AddOns
{
    /// <summary>
    /// NinjaTrader 8 AddOn entrypoint. Automatically monitors all connected accounts on startup
    /// and enforces a 30-minute post-trade cooldown after every closed trade.
    /// </summary>
    public sealed class RiskControlAddOn : AddOnBase
    {
        private readonly Dictionary<ControlCenter, MenuRegistration> menuRegistrations = new Dictionary<ControlCenter, MenuRegistration>();

        private sealed class MenuRegistration
        {
            public NTMenuItem ParentMenu;
            public NTMenuItem Item;
        }

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "RiskControlAddOn";
                Description = "Personal risk control plugin for NinjaTrader 8 (enforces 30-minute post-trade cooldown across all accounts).";
            }
            else if (State == State.Active)
            {
                RiskControlRuntime.Initialize();
                AttachToExistingControlCenters();
            }
            else if (State == State.Terminated)
            {
                DetachAllMenus();
                RiskControlRuntime.Shutdown();
            }
        }

        protected override void OnWindowCreated(Window window)
        {
            RiskControlRuntime.RequestPreTradeSync();

            ControlCenter cc = window as ControlCenter;
            if (cc == null)
                return;

            AttachMenuToControlCenter(cc);
        }

        protected override void OnWindowDestroyed(Window window)
        {
            RiskControlRuntime.NotifyWindowClosed(window);

            ControlCenter cc = window as ControlCenter;
            if (cc == null)
                return;

            DetachMenuFromControlCenter(cc);
        }

        private void AttachToExistingControlCenters()
        {
            Application app = Application.Current;
            if (app == null || app.Dispatcher == null)
                return;

            app.Dispatcher.BeginInvoke(new Action(delegate
            {
                if (Application.Current == null)
                    return;

                foreach (Window w in Application.Current.Windows)
                {
                    ControlCenter cc = w as ControlCenter;
                    if (cc != null)
                        AttachMenuToControlCenter(cc);
                }
            }));
        }

        private void AttachMenuToControlCenter(ControlCenter cc)
        {
            if (cc == null || menuRegistrations.ContainsKey(cc))
                return;

            NTMenuItem newMenu = cc.FindFirst("ControlCenterMenuItemNew") as NTMenuItem;
            if (newMenu == null)
                return;

            for (int i = 0; i < newMenu.Items.Count; i++)
            {
                NTMenuItem existing = newMenu.Items[i] as NTMenuItem;
                if (existing != null && string.Equals(existing.Tag as string, "RiskControlAddOnMenuItem", StringComparison.Ordinal))
                {
                    newMenu.Items.RemoveAt(i);
                    break;
                }
            }

            NTMenuItem riskMenuItem = new NTMenuItem
            {
                Header = "Risk Control",
                Tag = "RiskControlAddOnMenuItem",
                Style = Application.Current != null
                    ? Application.Current.TryFindResource("MainMenuItem") as Style
                    : null
            };
            riskMenuItem.Click += OnRiskMenuClick;

            newMenu.Items.Add(riskMenuItem);
            menuRegistrations[cc] = new MenuRegistration
            {
                ParentMenu = newMenu,
                Item = riskMenuItem
            };
        }

        private void DetachMenuFromControlCenter(ControlCenter cc)
        {
            MenuRegistration reg;
            if (!menuRegistrations.TryGetValue(cc, out reg))
                return;

            if (reg.Item != null)
            {
                reg.Item.Click -= OnRiskMenuClick;
                if (reg.ParentMenu != null)
                    reg.ParentMenu.Items.Remove(reg.Item);
            }

            menuRegistrations.Remove(cc);
        }

        private void DetachAllMenus()
        {
            List<ControlCenter> centers = new List<ControlCenter>(menuRegistrations.Keys);
            for (int i = 0; i < centers.Count; i++)
                DetachMenuFromControlCenter(centers[i]);
        }

        private void OnRiskMenuClick(object sender, RoutedEventArgs e)
        {
            RiskControlRuntime.Initialize();

            Application app = Application.Current;
            if (app == null || app.Dispatcher == null)
                return;

            app.Dispatcher.BeginInvoke(new Action(delegate
            {
                if (Application.Current != null)
                {
                    foreach (Window w in Application.Current.Windows)
                    {
                        RiskControlWindow existing = w as RiskControlWindow;
                        if (existing != null)
                        {
                            if (existing.WindowState == WindowState.Minimized)
                                existing.WindowState = WindowState.Normal;
                            existing.Activate();
                            return;
                        }
                    }
                }

                RiskControlWindow window = new RiskControlWindow();
                window.Show();
            }));
        }
    }
}
