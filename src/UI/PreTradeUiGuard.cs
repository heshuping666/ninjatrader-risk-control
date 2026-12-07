using System;
using System.Collections.Generic;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NinjaTrader.Cbi;
using NinjaTrader.Gui.Chart;
using NinjaTrader.Gui.SuperDom;
using NinjaTrader.Gui.Tools;
using NinjaTraderRiskControl.Core;

namespace NinjaTraderRiskControl.UI
{
    /// <summary>
    /// Background WPF pre-trade guard that enforces the post-trade cooldown directly on open
    /// ChartTrader and SuperDOM controls across all NinjaTrader UI dispatcher threads before
    /// any order is submitted, and periodically synchronizes native Account.AccountStatus.
    /// </summary>
    public sealed class PreTradeUiGuard
    {
        private sealed class DisabledButtonState
        {
            public object OriginalToolTip;
            public double OriginalOpacity;
        }

        private static readonly string[] ChartBuyButtons = { "btnBuyMkt", "btnBuyAsk", "btnBuyBid" };
        private static readonly string[] ChartSellButtons = { "btnSellMkt", "btnSellAsk", "btnSellBid" };
        private static readonly string[] ChartReverseButtons = { "btnReverse" };

        private static readonly string[] SuperDomBuyButtons = { "btnBuyMkt", "btnBuyAsk", "btnBuyBid" };
        private static readonly string[] SuperDomSellButtons = { "btnSellMkt", "btnSellAsk", "btnSellBid" };
        private static readonly string[] SuperDomReverseButtons = { "btnRev" };

        private const double DisabledButtonOpacity = 0.35;
        private const string BlockTooltipPrefix = "风控拦截: ";

        private readonly object stateLock = new object();
        private readonly Dictionary<Button, DisabledButtonState> disabledButtons = new Dictionary<Button, DisabledButtonState>();
        private readonly HashSet<SuperDomControl> hookedSuperDoms = new HashSet<SuperDomControl>();
        private readonly HashSet<Window> inFlightWindows = new HashSet<Window>();

        private DispatcherTimer syncTimer;
        private int tickCounter;
        private DateTime lastBlockLogUtc = DateTime.MinValue;
        private volatile bool isRunning;

        public void Start()
        {
            Dispatcher mainDisp = GetMainDispatcher();
            if (mainDisp == null)
                return;

            mainDisp.BeginInvoke(new Action(delegate
            {
                if (isRunning)
                    return;

                isRunning = true;
                syncTimer = new DispatcherTimer(DispatcherPriority.Normal, mainDisp);
                syncTimer.Interval = TimeSpan.FromMilliseconds(250);
                syncTimer.Tick += OnSyncTimerTick;
                syncTimer.Start();

                DispatchSyncAllWindows(true);
            }));
        }

        public void RequestSync()
        {
            if (!isRunning)
                return;

            Dispatcher mainDisp = GetMainDispatcher();
            if (mainDisp == null)
                return;

            mainDisp.BeginInvoke(new Action(delegate
            {
                if (isRunning)
                    DispatchSyncAllWindows(true);
            }));
        }

        public void OnWindowClosed(Window window)
        {
            if (window == null)
                return;

            lock (stateLock)
            {
                inFlightWindows.Remove(window);
            }
        }

        public void Stop()
        {
            isRunning = false;

            Dispatcher mainDisp = GetMainDispatcher();
            if (mainDisp != null)
            {
                mainDisp.BeginInvoke(new Action(delegate
                {
                    if (syncTimer != null)
                    {
                        syncTimer.Stop();
                        syncTimer.Tick -= OnSyncTimerTick;
                        syncTimer = null;
                    }
                }));
            }

            RestoreAllUiElements();
            UnhookAllSuperDoms();

            lock (stateLock)
            {
                inFlightWindows.Clear();
            }
        }

        private static Dispatcher GetMainDispatcher()
        {
            Application app = Application.Current;
            if (app != null && app.Dispatcher != null)
                return app.Dispatcher;
            return NinjaTrader.Core.Globals.MainThreadDispatcher;
        }

        private void OnSyncTimerTick(object sender, EventArgs e)
        {
            if (!isRunning)
                return;

            tickCounter++;
            bool syncAccounts = (tickCounter % 4 == 0); // Every ~1 second
            DispatchSyncAllWindows(syncAccounts);
        }

        private void DispatchSyncAllWindows(bool syncAccountStatuses)
        {
            RiskEngine engine = RiskControlRuntime.Engine;
            if (engine == null)
            {
                RestoreAllUiElements();
                return;
            }

            if (syncAccountStatuses)
                RiskControlRuntime.SyncAllAccountsPreTradeStatus();

            List<Window> windows = SnapshotAllWindows();
            for (int i = 0; i < windows.Count; i++)
            {
                Window w = windows[i];
                if (w == null)
                    continue;

                if (!(w is Chart) && !(w is SuperDom))
                    continue;

                Dispatcher disp = w.Dispatcher;
                if (disp == null || disp.HasShutdownStarted || disp.HasShutdownFinished)
                    continue;

                lock (stateLock)
                {
                    if (inFlightWindows.Contains(w))
                        continue;
                    inFlightWindows.Add(w);
                }

                Window capturedWindow = w;
                try
                {
                    disp.BeginInvoke(new Action(delegate
                    {
                        try
                        {
                            if (isRunning)
                                SyncSingleWindowOnOwnThread(capturedWindow);
                        }
                        catch
                        {
                            // Ignore transient UI errors while a window is loading or closing.
                        }
                        finally
                        {
                            lock (stateLock)
                            {
                                inFlightWindows.Remove(capturedWindow);
                            }
                        }
                    }), DispatcherPriority.Normal);
                }
                catch
                {
                    lock (stateLock)
                    {
                        inFlightWindows.Remove(capturedWindow);
                    }
                }
            }
        }

        private static List<Window> SnapshotAllWindows()
        {
            List<Window> result = new List<Window>();

            // NinjaTrader 8 hosts Chart and SuperDOM windows on separate UI dispatcher threads.
            // Globals.AllWindows tracks windows across all UI threads, whereas Application.Current.Windows
            // only contains windows owned by the main UI thread.
            if (NinjaTrader.Core.Globals.AllWindows != null)
            {
                lock (NinjaTrader.Core.Globals.AllWindows)
                {
                    for (int i = 0; i < NinjaTrader.Core.Globals.AllWindows.Count; i++)
                    {
                        Window w = NinjaTrader.Core.Globals.AllWindows[i];
                        if (w != null)
                            result.Add(w);
                    }
                }
            }

            return result;
        }

        private void SyncSingleWindowOnOwnThread(Window w)
        {
            if (w == null || !w.IsLoaded)
                return;

            RiskEngine engine = RiskControlRuntime.Engine;
            if (engine == null)
                return;

            DateTime utcNow = DateTime.UtcNow;

            Chart chart = w as Chart;
            if (chart != null && chart.ChartTrader != null)
            {
                ApplyToChartTrader(chart.ChartTrader, engine, utcNow);
                return;
            }

            SuperDom superDom = w as SuperDom;
            if (superDom != null)
            {
                List<SuperDomControl> controls = FindVisualChildren<SuperDomControl>(superDom);
                for (int i = 0; i < controls.Count; i++)
                {
                    EnsureSuperDomHooked(controls[i]);
                    ApplyToSuperDomControl(controls[i], engine, utcNow);
                }
            }
        }

        private void ApplyToChartTrader(ChartTrader chartTrader, RiskEngine engine, DateTime utcNow)
        {
            Account account = chartTrader.Account;
            Instrument instrument = chartTrader.Instrument;
            if (account == null)
                return;

            string masterName = (instrument != null && instrument.MasterInstrument != null)
                ? instrument.MasterInstrument.Name
                : string.Empty;

            int netPos = !string.IsNullOrEmpty(masterName)
                ? engine.GetNetPosition(account, masterName)
                : 0;

            int orderQty = Math.Max(0, chartTrader.Quantity);

            PreTradePermissions perms = PreTradeGateEvaluator.Evaluate(
                account.Name,
                netPos,
                orderQty,
                engine.Config,
                engine.ActivityStore,
                utcNow);

            ApplyButtonPermissions(chartTrader, ChartBuyButtons, perms.CanBuy, perms.BuyBlockReason);
            ApplyButtonPermissions(chartTrader, ChartSellButtons, perms.CanSell, perms.SellBlockReason);
            ApplyButtonPermissions(chartTrader, ChartReverseButtons, perms.CanReverse, perms.ReverseBlockReason);
        }

        private void ApplyToSuperDomControl(SuperDomControl sdc, RiskEngine engine, DateTime utcNow)
        {
            if (sdc == null)
                return;

            Account account = sdc.Account;
            Instrument instrument = sdc.Instrument;
            if (account == null)
                return;

            string masterName = (instrument != null && instrument.MasterInstrument != null)
                ? instrument.MasterInstrument.Name
                : string.Empty;

            int netPos = !string.IsNullOrEmpty(masterName)
                ? engine.GetNetPosition(account, masterName)
                : 0;

            int orderQty = GetSuperDomQuantity(sdc);

            PreTradePermissions perms = PreTradeGateEvaluator.Evaluate(
                account.Name,
                netPos,
                orderQty,
                engine.Config,
                engine.ActivityStore,
                utcNow);

            ApplyButtonPermissions(sdc, SuperDomBuyButtons, perms.CanBuy, perms.BuyBlockReason);
            ApplyButtonPermissions(sdc, SuperDomSellButtons, perms.CanSell, perms.SellBlockReason);
            ApplyButtonPermissions(sdc, SuperDomReverseButtons, perms.CanReverse, perms.ReverseBlockReason);
        }

        private void ApplyButtonPermissions(FrameworkElement container, string[] buttonNames, bool allowed, string blockReason)
        {
            for (int i = 0; i < buttonNames.Length; i++)
            {
                Button btn = FindNamedButton(container, buttonNames[i]);
                if (btn == null)
                    continue;

                if (!allowed)
                {
                    lock (stateLock)
                    {
                        if (!disabledButtons.ContainsKey(btn))
                        {
                            string currentTip = btn.ToolTip as string;
                            bool isStaleTip = !string.IsNullOrEmpty(currentTip) &&
                                currentTip.StartsWith(BlockTooltipPrefix, StringComparison.Ordinal);
                            double origOpacity = (btn.Opacity <= DisabledButtonOpacity + 0.05) ? 1.0 : btn.Opacity;

                            disabledButtons[btn] = new DisabledButtonState
                            {
                                OriginalToolTip = isStaleTip ? null : btn.ToolTip,
                                OriginalOpacity = origOpacity
                            };
                        }
                    }

                    if (btn.IsEnabled)
                        btn.IsEnabled = false;

                    if (Math.Abs(btn.Opacity - DisabledButtonOpacity) > 0.01)
                        btn.Opacity = DisabledButtonOpacity;

                    string tip = BlockTooltipPrefix + blockReason;
                    if (!string.Equals(btn.ToolTip as string, tip, StringComparison.Ordinal))
                        btn.ToolTip = tip;
                }
                else
                {
                    DisabledButtonState origState = null;
                    bool wasDisabled = false;
                    lock (stateLock)
                    {
                        if (disabledButtons.TryGetValue(btn, out origState))
                        {
                            disabledButtons.Remove(btn);
                            wasDisabled = true;
                        }
                    }

                    if (wasDisabled && origState != null)
                    {
                        btn.IsEnabled = true;
                        btn.ToolTip = origState.OriginalToolTip;
                        btn.Opacity = origState.OriginalOpacity;
                    }
                    else
                    {
                        // Self-heal buttons left disabled/dimmed by a previous AddOn instance across F5 recompilation.
                        string currentTip = btn.ToolTip as string;
                        bool hasStaleBlockTip = !string.IsNullOrEmpty(currentTip) &&
                            currentTip.StartsWith(BlockTooltipPrefix, StringComparison.Ordinal);
                        bool hasStaleDimmedState = Math.Abs(btn.Opacity - DisabledButtonOpacity) < 0.05;

                        if (hasStaleBlockTip || hasStaleDimmedState)
                        {
                            btn.IsEnabled = true;
                            btn.Opacity = 1.0;
                            if (hasStaleBlockTip)
                                btn.ToolTip = null;
                        }
                    }
                }
            }
        }

        private void EnsureSuperDomHooked(SuperDomControl sdc)
        {
            if (sdc == null)
                return;

            lock (stateLock)
            {
                if (hookedSuperDoms.Contains(sdc))
                    return;
                hookedSuperDoms.Add(sdc);
            }

            CommandManager.AddPreviewExecutedHandler(sdc, OnSuperDomPreviewExecuted);
        }

        private void OnSuperDomPreviewExecuted(object sender, ExecutedRoutedEventArgs e)
        {
            SuperDomControl sdc = sender as SuperDomControl;
            RiskEngine engine = RiskControlRuntime.Engine;
            if (sdc == null || engine == null || e == null || e.Command == null)
                return;

            Account account = sdc.Account;
            if (account == null)
                return;

            Instrument instrument = sdc.Instrument;
            string masterName = (instrument != null && instrument.MasterInstrument != null)
                ? instrument.MasterInstrument.Name
                : string.Empty;

            int netPos = !string.IsNullOrEmpty(masterName)
                ? engine.GetNetPosition(account, masterName)
                : 0;

            int orderQty = GetSuperDomQuantity(sdc);

            PreTradePermissions perms = PreTradeGateEvaluator.Evaluate(
                account.Name,
                netPos,
                orderQty,
                engine.Config,
                engine.ActivityStore,
                DateTime.UtcNow);

            ICommand cmd = e.Command;
            if (IsSuperDomBuyCommand(cmd) && !perms.CanBuy)
            {
                e.Handled = true;
                LogPreTradeBlock(engine, perms.BuyBlockReason);
            }
            else if (IsSuperDomSellCommand(cmd) && !perms.CanSell)
            {
                e.Handled = true;
                LogPreTradeBlock(engine, perms.SellBlockReason);
            }
            else if (IsSuperDomPriceClickCommand(cmd) && !perms.CanBuy && !perms.CanSell)
            {
                e.Handled = true;
                LogPreTradeBlock(engine, !string.IsNullOrEmpty(perms.BuyBlockReason) ? perms.BuyBlockReason : perms.SellBlockReason);
            }
        }

        private void LogPreTradeBlock(RiskEngine engine, string reason)
        {
            DateTime now = DateTime.UtcNow;
            lock (stateLock)
            {
                if (now - lastBlockLogUtc < TimeSpan.FromSeconds(1))
                    return;
                lastBlockLogUtc = now;
            }

            if (engine != null && engine.Logger != null && !string.IsNullOrEmpty(reason))
                engine.Logger.Violation("[发单前拦截] " + reason);
        }

        private static bool IsSuperDomBuyCommand(ICommand cmd)
        {
            return cmd == SuperDomLadderCommands.BuyColumnLeftClick ||
                   cmd == SuperDomLadderCommands.BuyColumnCtrlLeftClick ||
                   cmd == SuperDomLadderCommands.BuyColumnMiddleClick ||
                   cmd == SuperDomLadderCommands.BuyColumnCtrlMiddleClick ||
                   cmd == SuperDomLadderCommands.BuyColumnRightClick ||
                   cmd == SuperDomLadderCommands.BuyMitColumnLeftClick ||
                   cmd == SuperDomLadderCommands.BuySubmitStopLimitFromOffsetOverlay;
        }

        private static bool IsSuperDomSellCommand(ICommand cmd)
        {
            return cmd == SuperDomLadderCommands.SellColumnLeftClick ||
                   cmd == SuperDomLadderCommands.SellColumnCtrlLeftClick ||
                   cmd == SuperDomLadderCommands.SellColumnMiddleClick ||
                   cmd == SuperDomLadderCommands.SellColumnCtrlMiddleClick ||
                   cmd == SuperDomLadderCommands.SellColumnRightClick ||
                   cmd == SuperDomLadderCommands.SellMitColumnLeftClick ||
                   cmd == SuperDomLadderCommands.SellSubmitStopLimitFromOffsetOverlay;
        }

        private static bool IsSuperDomPriceClickCommand(ICommand cmd)
        {
            return cmd == SuperDomLadderCommands.PriceColumnLeftClick ||
                   cmd == SuperDomLadderCommands.PriceColumnCtrlLeftClick ||
                   cmd == SuperDomLadderCommands.PriceColumnMiddleClick ||
                   cmd == SuperDomLadderCommands.PriceColumnCtrlMiddleClick ||
                   cmd == SuperDomLadderCommands.PriceColumnRightClick;
        }

        private void RestoreAllUiElements()
        {
            List<KeyValuePair<Button, DisabledButtonState>> snapshot;
            lock (stateLock)
            {
                snapshot = new List<KeyValuePair<Button, DisabledButtonState>>(disabledButtons);
                disabledButtons.Clear();
            }

            for (int i = 0; i < snapshot.Count; i++)
            {
                Button btn = snapshot[i].Key;
                DisabledButtonState origState = snapshot[i].Value;
                if (btn == null)
                    continue;

                Dispatcher disp = btn.Dispatcher;
                if (disp == null || disp.HasShutdownStarted || disp.HasShutdownFinished)
                    continue;

                Button capturedBtn = btn;
                DisabledButtonState capturedState = origState;
                try
                {
                    disp.BeginInvoke(new Action(delegate
                    {
                        try
                        {
                            capturedBtn.IsEnabled = true;
                            if (capturedState != null)
                            {
                                capturedBtn.ToolTip = capturedState.OriginalToolTip;
                                capturedBtn.Opacity = capturedState.OriginalOpacity;
                            }
                        }
                        catch
                        {
                            // Ignore unloaded controls.
                        }
                    }));
                }
                catch
                {
                    // Ignore shutdown dispatcher errors.
                }
            }
        }

        private void UnhookAllSuperDoms()
        {
            List<SuperDomControl> snapshot;
            lock (stateLock)
            {
                snapshot = new List<SuperDomControl>(hookedSuperDoms);
                hookedSuperDoms.Clear();
            }

            for (int i = 0; i < snapshot.Count; i++)
            {
                SuperDomControl sdc = snapshot[i];
                if (sdc == null)
                    continue;

                Dispatcher disp = sdc.Dispatcher;
                if (disp == null || disp.HasShutdownStarted || disp.HasShutdownFinished)
                    continue;

                SuperDomControl capturedSdc = sdc;
                try
                {
                    disp.BeginInvoke(new Action(delegate
                    {
                        try
                        {
                            CommandManager.RemovePreviewExecutedHandler(capturedSdc, OnSuperDomPreviewExecuted);
                        }
                        catch
                        {
                            // Ignore unloaded controls.
                        }
                    }));
                }
                catch
                {
                    // Ignore shutdown dispatcher errors.
                }
            }
        }

        private static int GetSuperDomQuantity(SuperDomControl sdc)
        {
            if (sdc == null)
                return 0;

            try
            {
                QuantityUpDown qud = sdc.FindName("qudQuantity") as QuantityUpDown;
                if (qud == null)
                {
                    FieldInfo field = sdc.GetType().GetField("qudQuantity", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    if (field != null)
                        qud = field.GetValue(sdc) as QuantityUpDown;
                }
                if (qud != null && qud.Value > 0)
                    return qud.Value;
            }
            catch
            {
                // Ignore UI lookup errors.
            }

            return 0;
        }

        private static Button FindNamedButton(FrameworkElement root, string name)
        {
            if (root == null || string.IsNullOrEmpty(name))
                return null;

            Button found = root.FindName(name) as Button;
            if (found != null)
                return found;

            found = FindVisualChildByName<Button>(root, name);
            if (found != null)
                return found;

            try
            {
                FieldInfo field = root.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (field != null)
                    return field.GetValue(root) as Button;
            }
            catch
            {
                // Ignore reflection errors.
            }

            return null;
        }

        private static T FindVisualChildByName<T>(DependencyObject parent, string name) where T : FrameworkElement
        {
            if (parent == null)
                return null;

            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                T typed = child as T;
                if (typed != null && string.Equals(typed.Name, name, StringComparison.Ordinal))
                    return typed;

                T nested = FindVisualChildByName<T>(child, name);
                if (nested != null)
                    return nested;
            }
            return null;
        }

        private static List<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
        {
            List<T> results = new List<T>();
            CollectVisualChildren(parent, results);
            return results;
        }

        private static void CollectVisualChildren<T>(DependencyObject parent, List<T> results) where T : DependencyObject
        {
            if (parent == null)
                return;

            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                T typed = child as T;
                if (typed != null)
                    results.Add(typed);

                CollectVisualChildren(child, results);
            }
        }
    }
}
