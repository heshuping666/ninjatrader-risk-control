using System;
using System.Collections.Generic;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NinjaTrader.Cbi;
using NinjaTrader.Gui;
using NinjaTrader.Gui.AccountData;
using NinjaTrader.Gui.BasicEntry;
using NinjaTrader.Gui.Chart;
using NinjaTrader.Gui.OrderTicket;
using NinjaTrader.Gui.SuperDom;
using NinjaTrader.Gui.Tools;
using NinjaTraderRiskControl.Core;

namespace NinjaTraderRiskControl.UI
{
    /// <summary>
    /// Background WPF pre-trade guard that:
    /// 1. Enforces the post-trade cooldown directly on open trading windows before order submission;
    /// 2. Enforces mandatory Entry/Exit confirmation dialogs on all monitored order operations;
    /// 3. Periodically synchronizes native Account.AccountStatus.
    /// </summary>
    public sealed class PreTradeUiGuard
    {
        private sealed class DisabledButtonState
        {
            public object OriginalToolTip;
            public double OriginalOpacity;
        }

        private enum ButtonActionRole
        {
            DirectionalBuy = 1,
            DirectionalSell = 2,
            ExplicitEntryBuy = 3,
            ExplicitEntrySell = 4,
            ExplicitExit = 5,
            Reverse = 6
        }

        private sealed class HookedButtonBinding
        {
            public FrameworkElement Container;
            public ButtonActionRole Role;
            public string ActionLabel;
        }

        private sealed class HookedMenuItemBinding
        {
            public FrameworkElement Container;
            public ButtonActionRole Role;
            public string ActionLabel;
        }

        private sealed class HookedChartControlState
        {
            public ChartTrader ChartTrader;
            public bool MouseDownHadOrderInMotion;
            public Point MouseDownPoint;
        }

        private static readonly string[] ChartBuyButtons = { "btnBuyMkt", "btnBuyAsk", "btnBuyBid" };
        private static readonly string[] ChartSellButtons = { "btnSellMkt", "btnSellAsk", "btnSellBid" };
        private static readonly string[] ChartReverseButtons = { "btnReverse" };
        private static readonly string[] ChartCloseButtons = { "btnClose" };

        private static readonly string[] SuperDomBuyButtons = { "btnBuyMkt", "btnBuyAsk", "btnBuyBid" };
        private static readonly string[] SuperDomSellButtons = { "btnSellMkt", "btnSellAsk", "btnSellBid" };
        private static readonly string[] SuperDomReverseButtons = { "btnRev" };
        private static readonly string[] SuperDomCloseButtons = { "btnClose" };

        private static readonly string[] BasicEntryBuyButtons = { "btnBuyMkt", "btnBuyAsk", "btnBuyBid", "btnBuy" };
        private static readonly string[] BasicEntrySellButtons = { "btnSellMkt", "btnSellAsk", "btnSellBid", "btnSell" };
        private static readonly string[] BasicEntryReverseButtons = { "btnRev" };
        private static readonly string[] BasicEntryCloseButtons = { "btnClose" };

        private static readonly string[] OrderTicketBuyButtons = { "btnBuy" };
        private static readonly string[] OrderTicketSellButtons = { "btnSell" };
        private static readonly string[] OrderTicketShortButtons = { "btnShort" };
        private static readonly string[] OrderTicketCoverButtons = { "btnCover" };

        private const double DisabledButtonOpacity = 0.35;
        private const string BlockTooltipPrefix = "风控拦截: ";

        private static readonly MethodInfo ButtonOnClickMethod = typeof(Button).GetMethod(
            "OnClick", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo MenuItemOnClickMethod = typeof(MenuItem).GetMethod(
            "OnClick", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly PropertyInfo ChartTraderOrderInMotionProp = typeof(ChartTrader).GetProperty(
            "OrderInMotion", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly PropertyInfo ChartTraderLastSeenPriceProp = typeof(ChartTrader).GetProperty(
            "LastSeenPrice", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly MethodInfo ChartTraderIsOwnedByAtmStrategyMethod = typeof(ChartTrader).GetMethod(
            "IsOwnedByAtmStrategy", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly MethodInfo ChartControlCancelMovingOrdersMethod = typeof(ChartControl).GetMethod(
            "CancelMovingOrders", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo ChartControlOneClickToleranceField = typeof(ChartControl).GetField(
            "OneClickTolerance", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

        private static PropertyInfo orderInMotionOrderStackProp;
        private static PropertyInfo orderInMotionFlyingPriceProp;
        private static PropertyInfo orderStackAtmStrategyProp;
        private static PropertyInfo orderStackIsStopMarketProp;
        private static PropertyInfo orderStackIsStopLimitProp;
        private static PropertyInfo orderStackStopPriceProp;
        private static PropertyInfo orderStackOrdersProp;

        [ThreadStatic]
        private static bool isConfirmationDialogOpen;

        [ThreadStatic]
        private static bool isReplayingConfirmedAction;

        private readonly object stateLock = new object();
        private readonly Dictionary<Button, DisabledButtonState> disabledButtons = new Dictionary<Button, DisabledButtonState>();
        private readonly Dictionary<Button, HookedButtonBinding> hookedButtons = new Dictionary<Button, HookedButtonBinding>();
        private readonly Dictionary<MenuItem, HookedMenuItemBinding> hookedMenuItems = new Dictionary<MenuItem, HookedMenuItemBinding>();
        private readonly Dictionary<ContextMenu, ChartTrader> hookedChartContextMenus = new Dictionary<ContextMenu, ChartTrader>();
        private readonly Dictionary<ChartControl, HookedChartControlState> hookedChartControls = new Dictionary<ChartControl, HookedChartControlState>();
        private readonly HashSet<UIElement> hookedCommandHosts = new HashSet<UIElement>();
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
            UnhookAllButtons();
            UnhookAllMenuItems();
            UnhookAllChartContextMenus();
            UnhookAllChartControls();
            UnhookAllCommandHosts();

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

                if (!(w is Chart) && !(w is SuperDom) && !(w is BasicEntry) && !(w is OrderTicket) && !(w is ControlCenter))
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
                EnsureCommandHostHooked(chart.ChartTrader);
                EnsureChartContextMenuHooked(chart);
                EnsureChartControlStopGuardHooked(chart.ActiveChartControl, chart.ChartTrader);
                ApplyToChartTrader(chart.ChartTrader, engine, utcNow);
                return;
            }

            SuperDom superDom = w as SuperDom;
            if (superDom != null)
            {
                List<SuperDomControl> controls = FindVisualChildren<SuperDomControl>(superDom);
                for (int i = 0; i < controls.Count; i++)
                {
                    EnsureCommandHostHooked(controls[i]);
                    ApplyToSuperDomControl(controls[i], engine, utcNow);
                }
                return;
            }

            BasicEntry basicEntry = w as BasicEntry;
            if (basicEntry != null)
            {
                List<BasicEntryControl> controls = FindVisualChildren<BasicEntryControl>(basicEntry);
                for (int i = 0; i < controls.Count; i++)
                {
                    EnsureCommandHostHooked(controls[i]);
                    ApplyToBasicEntryControl(controls[i], engine, utcNow);
                }
                return;
            }

            OrderTicket orderTicket = w as OrderTicket;
            if (orderTicket != null)
            {
                List<OrderTicketControl> controls = FindVisualChildren<OrderTicketControl>(orderTicket);
                for (int i = 0; i < controls.Count; i++)
                {
                    ApplyToOrderTicketControl(controls[i], engine, utcNow);
                }
                return;
            }

            ControlCenter controlCenter = w as ControlCenter;
            if (controlCenter != null)
            {
                EnsureCommandHostHooked(controlCenter);
            }
        }

        private void ApplyToChartTrader(ChartTrader chartTrader, RiskEngine engine, DateTime utcNow)
        {
            EnsureButtonsHooked(chartTrader, ChartBuyButtons, ButtonActionRole.DirectionalBuy);
            EnsureButtonsHooked(chartTrader, ChartSellButtons, ButtonActionRole.DirectionalSell);
            EnsureButtonsHooked(chartTrader, ChartReverseButtons, ButtonActionRole.Reverse);
            EnsureButtonsHooked(chartTrader, ChartCloseButtons, ButtonActionRole.ExplicitExit);
            EnsureMenuItemHooked(chartTrader, "mnuFlattenEverythingItem", ButtonActionRole.ExplicitExit, "全平 (Flatten Everything)");

            Account account = chartTrader.Account;
            if (account == null)
                return;

            string masterName = GetMasterInstrumentName(chartTrader.Instrument);
            int netPos = !string.IsNullOrEmpty(masterName) ? engine.GetNetPosition(account, masterName) : 0;
            int orderQty = Math.Max(0, chartTrader.Quantity);

            PreTradePermissions perms = PreTradeGateEvaluator.Evaluate(
                account.Name,
                netPos,
                orderQty,
                engine.Config,
                engine.ActivityStore,
                utcNow,
                RiskControlRuntime.IsCompletelyExemptAccount(account),
                RiskControlRuntime.IsCooldownExemptAccount(account));

            ApplyButtonPermissions(chartTrader, ChartBuyButtons, perms.CanBuy, perms.BuyBlockReason);
            ApplyButtonPermissions(chartTrader, ChartSellButtons, perms.CanSell, perms.SellBlockReason);
            ApplyButtonPermissions(chartTrader, ChartReverseButtons, perms.CanReverse, perms.ReverseBlockReason);
        }

        private void ApplyToSuperDomControl(SuperDomControl sdc, RiskEngine engine, DateTime utcNow)
        {
            if (sdc == null)
                return;

            EnsureButtonsHooked(sdc, SuperDomBuyButtons, ButtonActionRole.DirectionalBuy);
            EnsureButtonsHooked(sdc, SuperDomSellButtons, ButtonActionRole.DirectionalSell);
            EnsureButtonsHooked(sdc, SuperDomReverseButtons, ButtonActionRole.Reverse);
            EnsureButtonsHooked(sdc, SuperDomCloseButtons, ButtonActionRole.ExplicitExit);
            EnsureMenuItemHooked(sdc, "mnuFlattenEverything", ButtonActionRole.ExplicitExit, "全平 (Flatten Everything)");

            Account account = sdc.Account;
            if (account == null)
                return;

            string masterName = GetMasterInstrumentName(sdc.Instrument);
            int netPos = !string.IsNullOrEmpty(masterName) ? engine.GetNetPosition(account, masterName) : 0;
            int orderQty = GetQuantityUpDownValue(sdc);

            PreTradePermissions perms = PreTradeGateEvaluator.Evaluate(
                account.Name,
                netPos,
                orderQty,
                engine.Config,
                engine.ActivityStore,
                utcNow,
                RiskControlRuntime.IsCompletelyExemptAccount(account),
                RiskControlRuntime.IsCooldownExemptAccount(account));

            ApplyButtonPermissions(sdc, SuperDomBuyButtons, perms.CanBuy, perms.BuyBlockReason);
            ApplyButtonPermissions(sdc, SuperDomSellButtons, perms.CanSell, perms.SellBlockReason);
            ApplyButtonPermissions(sdc, SuperDomReverseButtons, perms.CanReverse, perms.ReverseBlockReason);
        }

        private void ApplyToBasicEntryControl(BasicEntryControl bec, RiskEngine engine, DateTime utcNow)
        {
            if (bec == null)
                return;

            EnsureButtonsHooked(bec, BasicEntryBuyButtons, ButtonActionRole.DirectionalBuy);
            EnsureButtonsHooked(bec, BasicEntrySellButtons, ButtonActionRole.DirectionalSell);
            EnsureButtonsHooked(bec, BasicEntryReverseButtons, ButtonActionRole.Reverse);
            EnsureButtonsHooked(bec, BasicEntryCloseButtons, ButtonActionRole.ExplicitExit);
            EnsureMenuItemHooked(bec, "mnuFlattenEverything", ButtonActionRole.ExplicitExit, "全平 (Flatten Everything)");

            Account account = GetContainerAccount(bec);
            if (account == null)
                return;

            string masterName = GetMasterInstrumentName(bec.Instrument);
            int netPos = !string.IsNullOrEmpty(masterName) ? engine.GetNetPosition(account, masterName) : 0;
            int orderQty = GetQuantityUpDownValue(bec);

            PreTradePermissions perms = PreTradeGateEvaluator.Evaluate(
                account.Name,
                netPos,
                orderQty,
                engine.Config,
                engine.ActivityStore,
                utcNow,
                RiskControlRuntime.IsCompletelyExemptAccount(account),
                RiskControlRuntime.IsCooldownExemptAccount(account));

            ApplyButtonPermissions(bec, BasicEntryBuyButtons, perms.CanBuy, perms.BuyBlockReason);
            ApplyButtonPermissions(bec, BasicEntrySellButtons, perms.CanSell, perms.SellBlockReason);
            ApplyButtonPermissions(bec, BasicEntryReverseButtons, perms.CanReverse, perms.ReverseBlockReason);
        }

        private void ApplyToOrderTicketControl(OrderTicketControl otc, RiskEngine engine, DateTime utcNow)
        {
            if (otc == null)
                return;

            EnsureButtonsHooked(otc, OrderTicketBuyButtons, ButtonActionRole.DirectionalBuy);
            EnsureButtonsHooked(otc, OrderTicketSellButtons, ButtonActionRole.DirectionalSell);
            EnsureButtonsHooked(otc, OrderTicketShortButtons, ButtonActionRole.ExplicitEntrySell);
            EnsureButtonsHooked(otc, OrderTicketCoverButtons, ButtonActionRole.ExplicitExit);

            Account account = otc.Account;
            if (account == null)
                return;

            string masterName = GetMasterInstrumentName(otc.Instrument);
            int netPos = !string.IsNullOrEmpty(masterName) ? engine.GetNetPosition(account, masterName) : 0;
            int orderQty = GetQuantityUpDownValue(otc);

            PreTradePermissions perms = PreTradeGateEvaluator.Evaluate(
                account.Name,
                netPos,
                orderQty,
                engine.Config,
                engine.ActivityStore,
                utcNow,
                RiskControlRuntime.IsCompletelyExemptAccount(account),
                RiskControlRuntime.IsCooldownExemptAccount(account));

            ApplyButtonPermissions(otc, OrderTicketBuyButtons, perms.CanBuy, perms.BuyBlockReason);
            ApplyButtonPermissions(otc, OrderTicketSellButtons, perms.CanSell, perms.SellBlockReason);
            ApplyButtonPermissions(otc, OrderTicketShortButtons, perms.CanSell, perms.SellBlockReason);
            ApplyButtonPermissions(otc, OrderTicketCoverButtons, perms.CanBuy, perms.BuyBlockReason);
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

        private void EnsureButtonsHooked(FrameworkElement container, string[] buttonNames, ButtonActionRole role)
        {
            for (int i = 0; i < buttonNames.Length; i++)
            {
                Button btn = FindNamedButton(container, buttonNames[i]);
                if (btn == null)
                    continue;

                lock (stateLock)
                {
                    if (hookedButtons.ContainsKey(btn))
                        continue;

                    hookedButtons[btn] = new HookedButtonBinding
                    {
                        Container = container,
                        Role = role,
                        ActionLabel = FormatButtonActionLabel(buttonNames[i], btn.Content)
                    };
                }

                btn.PreviewMouseLeftButtonDown += OnOrderButtonPreviewMouseLeftButtonDown;
                btn.PreviewKeyDown += OnOrderButtonPreviewKeyDown;
            }
        }

        private void EnsureMenuItemHooked(FrameworkElement container, string fieldOrName, ButtonActionRole role, string actionLabel)
        {
            MenuItem mi = FindNamedMenuItem(container, fieldOrName);
            if (mi == null)
                return;

            lock (stateLock)
            {
                if (hookedMenuItems.ContainsKey(mi))
                    return;

                hookedMenuItems[mi] = new HookedMenuItemBinding
                {
                    Container = container,
                    Role = role,
                    ActionLabel = actionLabel
                };
            }

            mi.PreviewMouseLeftButtonDown += OnOrderMenuItemPreviewMouseLeftButtonDown;
        }

        private void EnsureChartContextMenuHooked(Chart chart)
        {
            if (chart == null || chart.ChartTrader == null || chart.ActiveChartControl == null)
                return;

            ContextMenu ctxMenu = GetFieldValue<ContextMenu>(chart.ActiveChartControl, "contextMenuChartTrader");
            if (ctxMenu == null)
                return;

            lock (stateLock)
            {
                if (hookedChartContextMenus.ContainsKey(ctxMenu))
                    return;
                hookedChartContextMenus[ctxMenu] = chart.ChartTrader;
            }

            ctxMenu.PreviewMouseLeftButtonDown += OnChartContextMenuPreviewMouseLeftButtonDown;
        }

        private void EnsureChartControlStopGuardHooked(ChartControl chartControl, ChartTrader chartTrader)
        {
            if (chartControl == null || chartTrader == null)
                return;

            lock (stateLock)
            {
                HookedChartControlState existing;
                if (hookedChartControls.TryGetValue(chartControl, out existing))
                {
                    existing.ChartTrader = chartTrader;
                    return;
                }

                hookedChartControls[chartControl] = new HookedChartControlState
                {
                    ChartTrader = chartTrader,
                    MouseDownHadOrderInMotion = false,
                    MouseDownPoint = new Point(0.0, 0.0)
                };
            }

            chartControl.PreviewMouseLeftButtonDown += OnChartControlPreviewMouseLeftButtonDown;
            chartControl.PreviewMouseLeftButtonUp += OnChartControlPreviewMouseLeftButtonUp;
        }

        private void OnChartControlPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            ChartControl chartControl = sender as ChartControl;
            if (chartControl == null || !isRunning || isReplayingConfirmedAction)
                return;

            if (isConfirmationDialogOpen)
            {
                e.Handled = true;
                return;
            }

            HookedChartControlState state;
            lock (stateLock)
            {
                if (!hookedChartControls.TryGetValue(chartControl, out state) || state == null)
                    return;
            }

            ChartTrader chartTrader = ResolveChartTrader(state, chartControl);
            if (chartTrader == null)
                return;

            object orderInMotion = GetOrderInMotion(chartTrader);
            state.MouseDownPoint = e.GetPosition(chartControl);

            if (orderInMotion == null)
            {
                state.MouseDownHadOrderInMotion = false;
                return;
            }

            state.MouseDownHadOrderInMotion = true;

            // Click-move-click mode: the 2nd click inside a ChartPanel commits OrderInMotion.
            if (!IsClickInsideChartPanel(e.OriginalSource as DependencyObject))
                return;

            TryInterceptAtmStopLineMove(chartControl, chartTrader, orderInMotion, e);
        }

        private void OnChartControlPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            ChartControl chartControl = sender as ChartControl;
            if (chartControl == null || !isRunning || isReplayingConfirmedAction)
                return;

            if (isConfirmationDialogOpen)
            {
                e.Handled = true;
                return;
            }

            HookedChartControlState state;
            lock (stateLock)
            {
                if (!hookedChartControls.TryGetValue(chartControl, out state) || state == null)
                    return;
            }

            // If OrderInMotion was already active before MouseDown, Click-Move-Click handled it on MouseDown.
            if (state.MouseDownHadOrderInMotion)
            {
                state.MouseDownHadOrderInMotion = false;
                return;
            }

            ChartTrader chartTrader = ResolveChartTrader(state, chartControl);
            if (chartTrader == null)
                return;

            object orderInMotion = GetOrderInMotion(chartTrader);
            if (orderInMotion == null)
                return;

            // Click-and-drag mode: NT8 commits on MouseUp only if cursor moved beyond OneClickTolerance.
            Point upPoint = e.GetPosition(chartControl);
            double dx = upPoint.X - state.MouseDownPoint.X;
            double dy = upPoint.Y - state.MouseDownPoint.Y;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            double tolerance = GetOneClickTolerance();
            if (distance <= tolerance)
                return;

            TryInterceptAtmStopLineMove(chartControl, chartTrader, orderInMotion, e);
        }

        private void TryInterceptAtmStopLineMove(
            ChartControl chartControl,
            ChartTrader chartTrader,
            object orderInMotion,
            RoutedEventArgs e)
        {
            RiskEngine engine = RiskControlRuntime.Engine;
            if (engine == null || chartControl == null || chartTrader == null || orderInMotion == null)
                return;

            Account account = chartTrader.Account;
            if (account == null)
                return;

            bool isExempt = RiskControlRuntime.IsCompletelyExemptAccount(account);
            Instrument instrument = chartTrader.Instrument;
            double tickSize = (instrument != null && instrument.MasterInstrument != null)
                ? instrument.MasterInstrument.TickSize
                : 0.0;

            object orderStack = GetOrderInMotionOrderStack(orderInMotion);
            if (orderStack == null)
                return;

            double targetStopPrice = GetOrderInMotionFlyingPrice(orderInMotion);
            if (targetStopPrice <= 0.0 || double.IsNaN(targetStopPrice) || double.IsInfinity(targetStopPrice))
                return;

            // Only monitor ATM Stop Loss orders; Profit Target (Limit / MIT) lines are completely unrestricted.
            List<Order> atmStopOrders = ExtractAtmStopOrders(chartTrader, orderStack);
            if (atmStopOrders.Count == 0)
                return;

            double stackStopPrice = GetOrderStackStopPrice(orderStack);
            double currentStopPrice = atmStopOrders[0].StopPrice > 0.0 ? atmStopOrders[0].StopPrice : stackStopPrice;
            if (!StopLossAdjustmentPolicy.HasSignificantPriceChange(currentStopPrice, targetStopPrice, tickSize))
                return;

            int maxCompletedAdjustments = 0;
            double baselineStopPrice = currentStopPrice;
            for (int i = 0; i < atmStopOrders.Count; i++)
            {
                Order ord = atmStopOrders[i];
                string orderKey = RiskEngine.GetOrderTrackingKey(account.Name, ord);
                if (ord.StopPrice > 0.0)
                    engine.StopLossTracker.ObserveActiveStopOrder(orderKey, ord.StopPrice, tickSize);

                int count = engine.StopLossTracker.GetCompletedAdjustments(orderKey);
                if (count > maxCompletedAdjustments)
                    maxCompletedAdjustments = count;

                if (i == 0)
                    baselineStopPrice = engine.StopLossTracker.GetBaselineStopPrice(orderKey, currentStopPrice);
            }

            if (!StopLossAdjustmentPolicy.ShouldRequireConfirmation(isExempt, true, maxCompletedAdjustments, true))
            {
                // 1st adjustment of the initial ATM stop loss is allowed without confirmation,
                // and establishes the trader's planned 1R initial stop price.
                if (!isExempt)
                {
                    for (int i = 0; i < atmStopOrders.Count; i++)
                    {
                        Order ord = atmStopOrders[i];
                        string orderKey = RiskEngine.GetOrderTrackingKey(account.Name, ord);
                        double prevPrice = ord.StopPrice > 0.0 ? ord.StopPrice : currentStopPrice;
                        engine.StopLossTracker.RecordCommittedAdjustment(orderKey, prevPrice, targetStopPrice, tickSize);
                    }

                    if (engine.Logger != null)
                    {
                        engine.Logger.Info(string.Format(
                            "[止损首次调整放行] 账户 [{0}] 标的 [{1}] 初始 ATM 止损 {2} → {3}（已记录为 1R 基准止损，后续调整将弹窗确认）",
                            account.Name,
                            GetDisplayInstrumentName(instrument),
                            StopLossAdjustmentPolicy.FormatPrice(currentStopPrice, tickSize),
                            StopLossAdjustmentPolicy.FormatPrice(targetStopPrice, tickSize)));
                    }
                }
                return;
            }

            // 2nd+ adjustment: intercept before NT8 sends the order modification.
            e.Handled = true;
            if (Mouse.Captured != null)
                Mouse.Capture(null);

            string masterName = GetMasterInstrumentName(instrument);
            string displayInstrument = GetDisplayInstrumentName(instrument);
            int netPos;
            double entryPrice;
            engine.GetPositionSummary(account, masterName, out netPos, out entryPrice);
            double currentMarketPrice = GetCurrentMarketPrice(chartTrader, instrument);

            StopLossAdjustmentRequest request = StopLossAdjustmentPolicy.BuildRequest(
                account.Name,
                displayInstrument,
                "图表拖动 / 点击调整 ATM 止损线",
                netPos,
                entryPrice,
                baselineStopPrice,
                currentStopPrice,
                targetStopPrice,
                currentMarketPrice,
                tickSize,
                maxCompletedAdjustments);

            bool confirmed = ShowStopLossConfirmationModal(Window.GetWindow(chartControl), request, engine);
            CancelOrderInMotion(chartControl);
            if (!confirmed)
                return;

            double appliedStopPrice;
            if (!SubmitStopLossPriceChange(account, instrument, atmStopOrders, targetStopPrice, engine, out appliedStopPrice))
                return;

            for (int i = 0; i < atmStopOrders.Count; i++)
            {
                Order ord = atmStopOrders[i];
                string orderKey = RiskEngine.GetOrderTrackingKey(account.Name, ord);
                double prevPrice = ord.StopPrice > 0.0 ? ord.StopPrice : currentStopPrice;
                engine.StopLossTracker.RecordCommittedAdjustment(orderKey, prevPrice, appliedStopPrice, tickSize);
            }
        }

        private void EnsureCommandHostHooked(UIElement host)
        {
            if (host == null)
                return;

            lock (stateLock)
            {
                if (hookedCommandHosts.Contains(host))
                    return;
                hookedCommandHosts.Add(host);
            }

            CommandManager.AddPreviewExecutedHandler(host, OnCommandHostPreviewExecuted);
        }

        private void OnOrderButtonPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            Button btn = sender as Button;
            if (btn == null || !btn.IsEnabled)
                return;

            HandleOrderButtonActivation(btn, e);
        }

        private void OnOrderButtonPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e == null || (e.Key != Key.Space && e.Key != Key.Enter))
                return;

            Button btn = sender as Button;
            if (btn == null || !btn.IsEnabled)
                return;

            HandleOrderButtonActivation(btn, e);
        }

        private void HandleOrderButtonActivation(Button btn, RoutedEventArgs e)
        {
            if (!isRunning || isReplayingConfirmedAction)
                return;

            if (isConfirmationDialogOpen)
            {
                e.Handled = true;
                return;
            }

            HookedButtonBinding binding;
            lock (stateLock)
            {
                if (!hookedButtons.TryGetValue(btn, out binding))
                    return;
            }

            RiskEngine engine = RiskControlRuntime.Engine;
            if (engine == null || binding == null || binding.Container == null)
                return;

            Account account = GetContainerAccount(binding.Container);
            if (account == null)
                return;

            bool isExempt = RiskControlRuntime.IsCompletelyExemptAccount(account);
            bool isCooldownExempt = RiskControlRuntime.IsCooldownExemptAccount(account);
            Instrument instrument = GetContainerInstrument(binding.Container);
            string masterName = GetMasterInstrumentName(instrument);
            string displayInstrument = GetDisplayInstrumentName(instrument);
            int netPos = !string.IsNullOrEmpty(masterName) ? engine.GetNetPosition(account, masterName) : 0;
            int orderQty = GetContainerQuantity(binding.Container);

            PreTradePermissions perms = PreTradeGateEvaluator.Evaluate(
                account.Name,
                netPos,
                orderQty,
                engine.Config,
                engine.ActivityStore,
                DateTime.UtcNow,
                isExempt,
                isCooldownExempt);

            string preTradeBlockReason;
            if (IsRoleBlockedByPreTrade(binding.Role, perms, out preTradeBlockReason))
            {
                e.Handled = true;
                LogPreTradeBlock(engine, preTradeBlockReason);
                return;
            }

            OrderConfirmationKind kind = ResolveRoleConfirmationKind(binding.Role, netPos, orderQty);
            if (!OrderConfirmationPolicy.ShouldRequireConfirmation(isExempt, kind))
                return;

            // Stop the raw click and run mandatory confirmation modal
            e.Handled = true;

            OrderConfirmationDirection direction = ResolveRoleDirection(binding.Role, netPos);
            OrderConfirmationRequest request = OrderConfirmationPolicy.BuildRequest(
                account.Name,
                displayInstrument,
                binding.ActionLabel,
                binding.Role == ButtonActionRole.ExplicitExit ? 0 : orderQty,
                netPos,
                kind,
                direction);

            bool confirmed = ShowConfirmationModal(Window.GetWindow(btn), request, engine);
            if (!confirmed)
                return;

            ReplayButtonClick(btn);
        }

        private void OnOrderMenuItemPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            MenuItem mi = sender as MenuItem;
            if (mi == null || !mi.IsEnabled || !isRunning || isReplayingConfirmedAction)
                return;

            if (isConfirmationDialogOpen)
            {
                e.Handled = true;
                return;
            }

            HookedMenuItemBinding binding;
            lock (stateLock)
            {
                if (!hookedMenuItems.TryGetValue(mi, out binding))
                    return;
            }

            RiskEngine engine = RiskControlRuntime.Engine;
            if (engine == null || binding == null || binding.Container == null)
                return;

            Account account = GetContainerAccount(binding.Container);
            if (account == null)
                return;

            bool isExempt = RiskControlRuntime.IsCompletelyExemptAccount(account);
            bool isCooldownExempt = RiskControlRuntime.IsCooldownExemptAccount(account);
            Instrument instrument = GetContainerInstrument(binding.Container);
            string masterName = GetMasterInstrumentName(instrument);
            string displayInstrument = GetDisplayInstrumentName(instrument);
            int netPos = !string.IsNullOrEmpty(masterName) ? engine.GetNetPosition(account, masterName) : 0;
            int orderQty = GetContainerQuantity(binding.Container);

            PreTradePermissions perms = PreTradeGateEvaluator.Evaluate(
                account.Name,
                netPos,
                orderQty,
                engine.Config,
                engine.ActivityStore,
                DateTime.UtcNow,
                isExempt,
                isCooldownExempt);

            string preTradeBlockReason;
            if (IsRoleBlockedByPreTrade(binding.Role, perms, out preTradeBlockReason))
            {
                e.Handled = true;
                LogPreTradeBlock(engine, preTradeBlockReason);
                return;
            }

            OrderConfirmationKind kind = ResolveRoleConfirmationKind(binding.Role, netPos, orderQty);
            if (!OrderConfirmationPolicy.ShouldRequireConfirmation(isExempt, kind))
                return;

            e.Handled = true;
            CloseParentContextMenu(mi);

            OrderConfirmationDirection direction = ResolveRoleDirection(binding.Role, netPos);
            OrderConfirmationRequest request = OrderConfirmationPolicy.BuildRequest(
                account.Name,
                displayInstrument,
                binding.ActionLabel,
                0,
                netPos,
                kind,
                direction);

            bool confirmed = ShowConfirmationModal(Window.GetWindow(binding.Container), request, engine);
            if (!confirmed)
                return;

            ReplayMenuItemClick(mi);
        }

        private void OnChartContextMenuPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            ContextMenu ctxMenu = sender as ContextMenu;
            if (ctxMenu == null || !isRunning || isReplayingConfirmedAction)
                return;

            if (isConfirmationDialogOpen)
            {
                e.Handled = true;
                return;
            }

            ChartTrader chartTrader;
            lock (stateLock)
            {
                if (!hookedChartContextMenus.TryGetValue(ctxMenu, out chartTrader))
                    return;
            }

            MenuItem clickedItem = FindVisualAncestor<MenuItem>(e.OriginalSource as DependencyObject);
            if (clickedItem == null || !clickedItem.IsEnabled || clickedItem.HasItems)
                return;

            string headerText = ExtractCleanHeaderText(clickedItem.Header);
            ButtonActionRole role;
            if (!TryClassifyContextMenuOrderItem(headerText, out role))
                return;

            RiskEngine engine = RiskControlRuntime.Engine;
            if (engine == null || chartTrader == null || chartTrader.Account == null)
                return;

            Account account = chartTrader.Account;
            bool isExempt = RiskControlRuntime.IsCompletelyExemptAccount(account);
            bool isCooldownExempt = RiskControlRuntime.IsCooldownExemptAccount(account);
            Instrument instrument = chartTrader.Instrument;
            string masterName = GetMasterInstrumentName(instrument);
            string displayInstrument = GetDisplayInstrumentName(instrument);
            int netPos = !string.IsNullOrEmpty(masterName) ? engine.GetNetPosition(account, masterName) : 0;
            int orderQty = Math.Max(0, chartTrader.Quantity);

            PreTradePermissions perms = PreTradeGateEvaluator.Evaluate(
                account.Name,
                netPos,
                orderQty,
                engine.Config,
                engine.ActivityStore,
                DateTime.UtcNow,
                isExempt,
                isCooldownExempt);

            string preTradeBlockReason;
            if (IsRoleBlockedByPreTrade(role, perms, out preTradeBlockReason))
            {
                e.Handled = true;
                ctxMenu.IsOpen = false;
                LogPreTradeBlock(engine, preTradeBlockReason);
                return;
            }

            OrderConfirmationKind kind = ResolveRoleConfirmationKind(role, netPos, orderQty);
            if (!OrderConfirmationPolicy.ShouldRequireConfirmation(isExempt, kind))
                return;

            e.Handled = true;
            ctxMenu.IsOpen = false;

            OrderConfirmationDirection direction = ResolveRoleDirection(role, netPos);
            OrderConfirmationRequest request = OrderConfirmationPolicy.BuildRequest(
                account.Name,
                displayInstrument,
                "图表右键下单: " + headerText,
                role == ButtonActionRole.ExplicitExit ? 0 : orderQty,
                netPos,
                kind,
                direction);

            bool confirmed = ShowConfirmationModal(Window.GetWindow(chartTrader), request, engine);
            if (!confirmed)
                return;

            ReplayMenuItemClick(clickedItem);
        }

        private void OnCommandHostPreviewExecuted(object sender, ExecutedRoutedEventArgs e)
        {
            if (!isRunning || isReplayingConfirmedAction || e == null || e.Command == null)
                return;

            if (isConfirmationDialogOpen)
            {
                e.Handled = true;
                return;
            }

            RiskEngine engine = RiskControlRuntime.Engine;
            if (engine == null)
                return;

            SuperDomControl sdc = sender as SuperDomControl;
            if (sdc != null)
            {
                HandleSuperDomPreviewExecuted(sdc, engine, e);
                return;
            }

            ChartTrader chartTrader = sender as ChartTrader;
            if (chartTrader != null)
            {
                if (e.Command == ChartTraderCommands.CloseAtmPosition)
                    HandleExplicitExitCommand(chartTrader, engine, e, "平仓 ATM 持仓 (Close ATM Position)");
                else if (e.Command == ChartTraderCommands.StrategyBreakeven)
                    HandleChartTraderBreakevenCommand(chartTrader, engine, e);
                return;
            }

            BasicEntryControl bec = sender as BasicEntryControl;
            if (bec != null)
            {
                if (e.Command == BasicEntryCommands.CloseAtmPosition)
                    HandleExplicitExitCommand(bec, engine, e, "平仓 ATM 持仓 (Close ATM Position)");
                return;
            }

            ControlCenter cc = sender as ControlCenter;
            if (cc != null)
            {
                HandleControlCenterPreviewExecuted(cc, engine, e);
            }
        }

        private void HandleSuperDomPreviewExecuted(SuperDomControl sdc, RiskEngine engine, ExecutedRoutedEventArgs e)
        {
            Account account = sdc.Account;
            if (account == null)
                return;

            bool isExempt = RiskControlRuntime.IsCompletelyExemptAccount(account);
            bool isCooldownExempt = RiskControlRuntime.IsCooldownExemptAccount(account);
            Instrument instrument = sdc.Instrument;
            string masterName = GetMasterInstrumentName(instrument);
            string displayInstrument = GetDisplayInstrumentName(instrument);
            int netPos = !string.IsNullOrEmpty(masterName) ? engine.GetNetPosition(account, masterName) : 0;
            int orderQty = GetQuantityUpDownValue(sdc);

            PreTradePermissions perms = PreTradeGateEvaluator.Evaluate(
                account.Name,
                netPos,
                orderQty,
                engine.Config,
                engine.ActivityStore,
                DateTime.UtcNow,
                isExempt,
                isCooldownExempt);

            ICommand cmd = e.Command;
            if (IsSuperDomBuyCommand(cmd))
            {
                if (!perms.CanBuy)
                {
                    e.Handled = true;
                    LogPreTradeBlock(engine, perms.BuyBlockReason);
                    return;
                }

                OrderConfirmationKind kind = OrderConfirmationPolicy.ClassifyDirectionalOrder(netPos, 1, orderQty);
                if (!OrderConfirmationPolicy.ShouldRequireConfirmation(isExempt, kind))
                    return;

                OrderConfirmationRequest req = OrderConfirmationPolicy.BuildRequest(
                    account.Name, displayInstrument, "SuperDOM 买入下单", orderQty, netPos, kind, OrderConfirmationDirection.Buy);
                if (!ShowConfirmationModal(Window.GetWindow(sdc), req, engine))
                    e.Handled = true;
            }
            else if (IsSuperDomSellCommand(cmd))
            {
                if (!perms.CanSell)
                {
                    e.Handled = true;
                    LogPreTradeBlock(engine, perms.SellBlockReason);
                    return;
                }

                OrderConfirmationKind kind = OrderConfirmationPolicy.ClassifyDirectionalOrder(netPos, -1, orderQty);
                if (!OrderConfirmationPolicy.ShouldRequireConfirmation(isExempt, kind))
                    return;

                OrderConfirmationRequest req = OrderConfirmationPolicy.BuildRequest(
                    account.Name, displayInstrument, "SuperDOM 卖出下单", orderQty, netPos, kind, OrderConfirmationDirection.Sell);
                if (!ShowConfirmationModal(Window.GetWindow(sdc), req, engine))
                    e.Handled = true;
            }
            else if (IsSuperDomPriceClickCommand(cmd))
            {
                if (!perms.CanBuy && !perms.CanSell)
                {
                    e.Handled = true;
                    LogPreTradeBlock(engine, !string.IsNullOrEmpty(perms.BuyBlockReason) ? perms.BuyBlockReason : perms.SellBlockReason);
                    return;
                }

                OrderConfirmationKind kind = OrderConfirmationPolicy.ClassifyExplicitEntry();
                if (!OrderConfirmationPolicy.ShouldRequireConfirmation(isExempt, kind))
                    return;

                OrderConfirmationRequest req = OrderConfirmationPolicy.BuildRequest(
                    account.Name, displayInstrument, "SuperDOM 价格列下单", orderQty, netPos, kind, OrderConfirmationDirection.Unknown);
                if (!ShowConfirmationModal(Window.GetWindow(sdc), req, engine))
                    e.Handled = true;
            }
            else if (cmd == SuperDomCommands.CloseAtmPosition)
            {
                HandleExplicitExitCommand(sdc, engine, e, "平仓 ATM 持仓 (Close ATM Position)");
            }
        }

        private void HandleExplicitExitCommand(FrameworkElement container, RiskEngine engine, ExecutedRoutedEventArgs e, string actionLabel)
        {
            Account account = GetContainerAccount(container);
            if (account == null)
                return;

            bool isExempt = RiskControlRuntime.IsCompletelyExemptAccount(account);
            OrderConfirmationKind kind = OrderConfirmationPolicy.ClassifyExplicitExit();
            if (!OrderConfirmationPolicy.ShouldRequireConfirmation(isExempt, kind))
                return;

            Instrument instrument = GetContainerInstrument(container);
            string masterName = GetMasterInstrumentName(instrument);
            string displayInstrument = GetDisplayInstrumentName(instrument);
            int netPos = !string.IsNullOrEmpty(masterName) ? engine.GetNetPosition(account, masterName) : 0;

            OrderConfirmationRequest req = OrderConfirmationPolicy.BuildRequest(
                account.Name, displayInstrument, actionLabel, 0, netPos, kind, OrderConfirmationDirection.Unknown);
            if (!ShowConfirmationModal(Window.GetWindow(container), req, engine))
                e.Handled = true;
        }

        private void HandleControlCenterPreviewExecuted(ControlCenter cc, RiskEngine engine, ExecutedRoutedEventArgs e)
        {
            ICommand cmd = e.Command;
            bool isClosePosition = (cmd == PositionGridCommands.ClosePosition);
            bool isCloseAccountPositions = (cmd == AccountGridCommands.ClosePositions);
            if (!isClosePosition && !isCloseAccountPositions)
                return;

            Account targetAccount = null;
            string instrumentName = "-";
            int netPos = 0;

            Position posParam = e.Parameter as Position;
            if (posParam != null)
            {
                targetAccount = posParam.Account;
                instrumentName = GetDisplayInstrumentName(posParam.Instrument);
                if (posParam.MarketPosition == MarketPosition.Long)
                    netPos = posParam.Quantity;
                else if (posParam.MarketPosition == MarketPosition.Short)
                    netPos = -posParam.Quantity;
            }
            else
            {
                Account accParam = e.Parameter as Account;
                if (accParam != null)
                    targetAccount = accParam;
            }

            if (targetAccount != null)
            {
                if (RiskControlRuntime.IsCompletelyExemptAccount(targetAccount))
                    return;
            }
            else if (!HasAnyMonitorableAccount())
            {
                return;
            }

            if (!OrderConfirmationPolicy.ShouldRequireConfirmation(false, OrderConfirmationKind.Exit))
                return;

            string accountLabel = targetAccount != null ? targetAccount.Name : "受控实盘/资金方账户";
            string actionLabel = isClosePosition ? "Control Center 平仓 (Close Position)" : "Control Center 账户全平 (Close Positions)";
            OrderConfirmationRequest req = OrderConfirmationPolicy.BuildRequest(
                accountLabel, instrumentName, actionLabel, 0, netPos, OrderConfirmationKind.Exit, OrderConfirmationDirection.Unknown);

            if (!ShowConfirmationModal(cc, req, engine))
                e.Handled = true;
        }

        private void HandleChartTraderBreakevenCommand(ChartTrader chartTrader, RiskEngine engine, ExecutedRoutedEventArgs e)
        {
            if (chartTrader == null || engine == null)
                return;

            Account account = chartTrader.Account;
            Instrument instrument = chartTrader.Instrument;
            if (account == null || instrument == null)
                return;

            bool isExempt = RiskControlRuntime.IsCompletelyExemptAccount(account);
            if (isExempt)
                return;

            string masterName = GetMasterInstrumentName(instrument);
            int netPos;
            double entryPrice;
            engine.GetPositionSummary(account, masterName, out netPos, out entryPrice);
            if (netPos == 0 || entryPrice <= 0.0)
                return;

            double tickSize = instrument.MasterInstrument != null ? instrument.MasterInstrument.TickSize : 0.0;
            List<Order> activeAtmStops = FindActiveAtmStopOrders(account, chartTrader, masterName);
            if (activeAtmStops.Count == 0)
                return;

            double currentStopPrice = activeAtmStops[0].StopPrice;
            if (!StopLossAdjustmentPolicy.HasSignificantPriceChange(currentStopPrice, entryPrice, tickSize))
                return;

            int maxCompleted = 0;
            double baselineStop = currentStopPrice;
            for (int i = 0; i < activeAtmStops.Count; i++)
            {
                Order ord = activeAtmStops[i];
                string orderKey = RiskEngine.GetOrderTrackingKey(account.Name, ord);
                if (ord.StopPrice > 0.0)
                    engine.StopLossTracker.ObserveActiveStopOrder(orderKey, ord.StopPrice, tickSize);

                int count = engine.StopLossTracker.GetCompletedAdjustments(orderKey);
                if (count > maxCompleted)
                    maxCompleted = count;
                if (i == 0)
                    baselineStop = engine.StopLossTracker.GetBaselineStopPrice(orderKey, currentStopPrice);
            }

            if (!StopLossAdjustmentPolicy.ShouldRequireConfirmation(false, true, maxCompleted, true))
            {
                for (int i = 0; i < activeAtmStops.Count; i++)
                {
                    Order ord = activeAtmStops[i];
                    string orderKey = RiskEngine.GetOrderTrackingKey(account.Name, ord);
                    engine.StopLossTracker.RecordCommittedAdjustment(orderKey, ord.StopPrice, entryPrice, tickSize);
                }
                return;
            }

            double currentMarketPrice = GetCurrentMarketPrice(chartTrader, instrument);
            StopLossAdjustmentRequest request = StopLossAdjustmentPolicy.BuildRequest(
                account.Name,
                GetDisplayInstrumentName(instrument),
                "ATM 一键保本 (Strategy Breakeven)",
                netPos,
                entryPrice,
                baselineStop,
                currentStopPrice,
                entryPrice,
                currentMarketPrice,
                tickSize,
                maxCompleted);

            bool confirmed = ShowStopLossConfirmationModal(Window.GetWindow(chartTrader), request, engine);
            if (!confirmed)
            {
                e.Handled = true;
                return;
            }

            for (int i = 0; i < activeAtmStops.Count; i++)
            {
                Order ord = activeAtmStops[i];
                string orderKey = RiskEngine.GetOrderTrackingKey(account.Name, ord);
                engine.StopLossTracker.RecordCommittedAdjustment(orderKey, ord.StopPrice, entryPrice, tickSize);
            }
        }

        private bool ShowStopLossConfirmationModal(Window owner, StopLossAdjustmentRequest request, RiskEngine engine)
        {
            bool confirmed;
            StopLossAdjustmentDecision decision = null;
            try
            {
                isConfirmationDialogOpen = true;
                confirmed = StopLossConfirmationDialog.ShowConfirmation(owner, request, out decision);
            }
            finally
            {
                isConfirmationDialogOpen = false;
            }

            if (engine != null && engine.Logger != null && request != null)
            {
                string summary = (decision != null && !string.IsNullOrEmpty(decision.SummaryText))
                    ? decision.SummaryText
                    : string.Empty;
                string priceChange = string.Format(
                    "{0} -> {1}",
                    StopLossAdjustmentPolicy.FormatPrice(request.CurrentStopPrice, request.TickSize),
                    StopLossAdjustmentPolicy.FormatPrice(request.TargetStopPrice, request.TickSize));
                string floatingRText = request.HasValidFloatingR
                    ? StopLossAdjustmentPolicy.FormatR(request.FloatingR)
                    : "N/A";

                if (confirmed)
                {
                    engine.Logger.Info(string.Format(
                        "[止损调整确认通过] 账户 [{0}] 标的 [{1}] 第{2}次调整 ({3}, 浮盈 {4}) - {5}",
                        request.AccountName,
                        request.InstrumentName,
                        request.AdjustmentNumber,
                        priceChange,
                        floatingRText,
                        summary));
                }
                else if (decision != null && decision.IsBlockedByRule)
                {
                    engine.Logger.Violation(string.Format(
                        "[止损调整风控拦截] 账户 [{0}] 标的 [{1}] 第{2}次调整 ({3}, 浮盈 {4}) - {5}",
                        request.AccountName,
                        request.InstrumentName,
                        request.AdjustmentNumber,
                        priceChange,
                        floatingRText,
                        decision.Message));
                }
                else
                {
                    engine.Logger.Warn(string.Format(
                        "[止损调整取消] 账户 [{0}] 标的 [{1}] 第{2}次调整 ({3}, 浮盈 {4})（用户取消，止损线已退回原位）",
                        request.AccountName,
                        request.InstrumentName,
                        request.AdjustmentNumber,
                        priceChange,
                        floatingRText));
                }
            }

            return confirmed;
        }

        private static bool IsClickInsideChartPanel(DependencyObject originalSource)
        {
            return FindVisualAncestor<ChartPanel>(originalSource) != null;
        }

        private static ChartTrader ResolveChartTrader(HookedChartControlState state, ChartControl chartControl)
        {
            if (state != null && state.ChartTrader != null)
                return state.ChartTrader;

            if (chartControl != null)
            {
                Chart chartWindow = Window.GetWindow(chartControl) as Chart;
                if (chartWindow != null)
                    return chartWindow.ChartTrader;
            }

            return null;
        }

        private static object GetOrderInMotion(ChartTrader chartTrader)
        {
            if (chartTrader == null || ChartTraderOrderInMotionProp == null)
                return null;

            try
            {
                return ChartTraderOrderInMotionProp.GetValue(chartTrader, null);
            }
            catch
            {
                return null;
            }
        }

        private static object GetOrderInMotionOrderStack(object orderInMotion)
        {
            if (orderInMotion == null)
                return null;

            try
            {
                if (orderInMotionOrderStackProp == null)
                    orderInMotionOrderStackProp = orderInMotion.GetType().GetProperty("OrderStack", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                return orderInMotionOrderStackProp != null ? orderInMotionOrderStackProp.GetValue(orderInMotion, null) : null;
            }
            catch
            {
                return null;
            }
        }

        private static double GetOrderInMotionFlyingPrice(object orderInMotion)
        {
            if (orderInMotion == null)
                return 0.0;

            try
            {
                if (orderInMotionFlyingPriceProp == null)
                    orderInMotionFlyingPriceProp = orderInMotion.GetType().GetProperty("FlyingPrice", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (orderInMotionFlyingPriceProp == null)
                    return 0.0;
                object val = orderInMotionFlyingPriceProp.GetValue(orderInMotion, null);
                return val is double ? (double)val : 0.0;
            }
            catch
            {
                return 0.0;
            }
        }

        private static double GetOrderStackStopPrice(object orderStack)
        {
            if (orderStack == null)
                return 0.0;

            try
            {
                EnsureOrderStackPropertiesCached(orderStack);
                if (orderStackStopPriceProp == null)
                    return 0.0;
                object val = orderStackStopPriceProp.GetValue(orderStack, null);
                return val is double ? (double)val : 0.0;
            }
            catch
            {
                return 0.0;
            }
        }

        private static List<Order> ExtractAtmStopOrders(ChartTrader chartTrader, object orderStack)
        {
            List<Order> result = new List<Order>();
            if (orderStack == null)
                return result;

            try
            {
                EnsureOrderStackPropertiesCached(orderStack);

                bool isStopStack = false;
                if (orderStackIsStopMarketProp != null)
                {
                    object val = orderStackIsStopMarketProp.GetValue(orderStack, null);
                    if (val is bool && (bool)val)
                        isStopStack = true;
                }
                if (!isStopStack && orderStackIsStopLimitProp != null)
                {
                    object val = orderStackIsStopLimitProp.GetValue(orderStack, null);
                    if (val is bool && (bool)val)
                        isStopStack = true;
                }

                object stackAtmStrategy = orderStackAtmStrategyProp != null
                    ? orderStackAtmStrategyProp.GetValue(orderStack, null)
                    : null;

                List<Order> orders = orderStackOrdersProp != null
                    ? orderStackOrdersProp.GetValue(orderStack, null) as List<Order>
                    : null;
                if (orders == null || orders.Count == 0)
                    return result;

                for (int i = 0; i < orders.Count; i++)
                {
                    Order ord = orders[i];
                    if (ord == null)
                        continue;

                    bool isStopOrder = ord.OrderType == OrderType.StopMarket || ord.OrderType == OrderType.StopLimit;
                    if (!isStopOrder && !isStopStack)
                        continue;
                    if (!isStopOrder)
                        continue;

                    bool isAtmOwned = stackAtmStrategy != null || IsOrderOwnedByAtmStrategy(chartTrader, ord);
                    if (isAtmOwned)
                        result.Add(ord);
                }
            }
            catch
            {
                // Ignore reflection errors and fall back to non-interception.
            }

            return result;
        }

        private static List<Order> FindActiveAtmStopOrders(Account account, ChartTrader chartTrader, string masterName)
        {
            List<Order> result = new List<Order>();
            if (account == null || string.IsNullOrWhiteSpace(masterName))
                return result;

            List<Order> snapshot = new List<Order>();
            try
            {
                lock (account.Orders)
                {
                    for (int i = 0; i < account.Orders.Count; i++)
                    {
                        if (account.Orders[i] != null)
                            snapshot.Add(account.Orders[i]);
                    }
                }
            }
            catch
            {
                return result;
            }

            for (int i = 0; i < snapshot.Count; i++)
            {
                Order ord = snapshot[i];
                if (ord == null || ord.Instrument == null || ord.Instrument.MasterInstrument == null)
                    continue;
                if (!string.Equals(ord.Instrument.MasterInstrument.Name, masterName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (ord.OrderType != OrderType.StopMarket && ord.OrderType != OrderType.StopLimit)
                    continue;
                if (ord.OrderState != OrderState.Working && ord.OrderState != OrderState.Accepted && ord.OrderState != OrderState.TriggerPending)
                    continue;
                if (!IsOrderOwnedByAtmStrategy(chartTrader, ord))
                    continue;

                result.Add(ord);
            }

            return result;
        }

        private static void EnsureOrderStackPropertiesCached(object orderStack)
        {
            if (orderStack == null || orderStackOrdersProp != null)
                return;

            Type t = orderStack.GetType();
            BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            orderStackAtmStrategyProp = t.GetProperty("AtmStrategy", flags);
            orderStackIsStopMarketProp = t.GetProperty("IsStopMarket", flags);
            orderStackIsStopLimitProp = t.GetProperty("IsStopLimit", flags);
            orderStackStopPriceProp = t.GetProperty("StopPrice", flags);
            orderStackOrdersProp = t.GetProperty("Orders", flags);
        }

        private static bool IsOrderOwnedByAtmStrategy(ChartTrader chartTrader, Order order)
        {
            if (chartTrader == null || order == null || ChartTraderIsOwnedByAtmStrategyMethod == null)
                return false;

            try
            {
                object res = ChartTraderIsOwnedByAtmStrategyMethod.Invoke(chartTrader, new object[] { order });
                if (res is bool)
                    return (bool)res;
            }
            catch
            {
                // Ignore reflection errors.
            }

            return false;
        }

        private static double GetOneClickTolerance()
        {
            try
            {
                if (ChartControlOneClickToleranceField != null)
                {
                    object val = ChartControlOneClickToleranceField.GetValue(null);
                    if (val is double && (double)val > 0.0)
                        return (double)val;
                }
            }
            catch
            {
                // Ignore reflection errors.
            }

            return 4.0;
        }

        private static double GetCurrentMarketPrice(ChartTrader chartTrader, Instrument instrument)
        {
            try
            {
                if (instrument != null && instrument.MarketData != null)
                {
                    if (instrument.MarketData.Last != null && instrument.MarketData.Last.Price > 0.0)
                        return instrument.MarketData.Last.Price;

                    double bid = instrument.MarketData.Bid != null ? instrument.MarketData.Bid.Price : 0.0;
                    double ask = instrument.MarketData.Ask != null ? instrument.MarketData.Ask.Price : 0.0;
                    if (bid > 0.0 && ask > 0.0)
                        return (bid + ask) * 0.5;
                    if (bid > 0.0)
                        return bid;
                    if (ask > 0.0)
                        return ask;
                }
            }
            catch
            {
                // Ignore market data access errors.
            }

            try
            {
                if (chartTrader != null && ChartTraderLastSeenPriceProp != null)
                {
                    object val = ChartTraderLastSeenPriceProp.GetValue(chartTrader, null);
                    if (val is double && (double)val > 0.0)
                        return (double)val;
                }
            }
            catch
            {
                // Ignore reflection errors.
            }

            return 0.0;
        }

        private static bool SubmitStopLossPriceChange(
            Account account,
            Instrument instrument,
            List<Order> atmStopOrders,
            double targetStopPrice,
            RiskEngine engine,
            out double appliedStopPrice)
        {
            appliedStopPrice = targetStopPrice;
            if (account == null || atmStopOrders == null || atmStopOrders.Count == 0 || targetStopPrice <= 0.0)
                return false;

            try
            {
                double roundedStopPrice = (instrument != null && instrument.MasterInstrument != null)
                    ? instrument.MasterInstrument.RoundToTickSize(targetStopPrice)
                    : targetStopPrice;
                appliedStopPrice = roundedStopPrice;

                List<Order> ordersToChange = new List<Order>();
                for (int i = 0; i < atmStopOrders.Count; i++)
                {
                    Order ord = atmStopOrders[i];
                    if (ord == null)
                        continue;

                    if (ord.OrderState != OrderState.Working &&
                        ord.OrderState != OrderState.Accepted &&
                        ord.OrderState != OrderState.TriggerPending &&
                        ord.OrderState != OrderState.PartFilled)
                        continue;

                    ord.QuantityChanged = ord.Quantity;
                    ord.StopPriceChanged = roundedStopPrice;
                    if (ord.OrderType == OrderType.StopLimit)
                    {
                        double offset = (ord.LimitPrice > 0.0 && ord.StopPrice > 0.0)
                            ? (ord.LimitPrice - ord.StopPrice)
                            : 0.0;
                        double newLimit = roundedStopPrice + offset;
                        ord.LimitPriceChanged = (instrument != null && instrument.MasterInstrument != null)
                            ? instrument.MasterInstrument.RoundToTickSize(newLimit)
                            : newLimit;
                    }
                    else
                    {
                        ord.LimitPriceChanged = ord.LimitPrice;
                    }

                    ordersToChange.Add(ord);
                }

                if (ordersToChange.Count == 0)
                {
                    if (engine != null && engine.Logger != null)
                        engine.Logger.Warn("[止损修改未执行] 目标止损单当前已不在可修改状态（Working/Accepted）。");
                    return false;
                }

                isReplayingConfirmedAction = true;
                account.Change(ordersToChange);
                return true;
            }
            catch (Exception ex)
            {
                if (engine != null && engine.Logger != null)
                    engine.Logger.Error("[止损修改失败] 调用 Account.Change 提交新止损价失败: " + ex.Message);
                return false;
            }
            finally
            {
                isReplayingConfirmedAction = false;
            }
        }

        private static void CancelOrderInMotion(ChartControl chartControl)
        {
            if (chartControl == null || ChartControlCancelMovingOrdersMethod == null)
                return;

            try
            {
                ChartControlCancelMovingOrdersMethod.Invoke(chartControl, null);
            }
            catch
            {
                // Ignore transient chart UI errors.
            }
        }

        private bool ShowConfirmationModal(Window owner, OrderConfirmationRequest request, RiskEngine engine)
        {
            bool confirmed;
            OrderConfirmationDecision decision = null;
            try
            {
                isConfirmationDialogOpen = true;
                confirmed = OrderConfirmationDialog.ShowConfirmation(owner, request, out decision);
            }
            finally
            {
                isConfirmationDialogOpen = false;
            }

            if (engine != null && engine.Logger != null && request != null)
            {
                string directionText = OrderConfirmationPolicy.FormatDirection(request.Direction);
                string summary = (decision != null && !string.IsNullOrEmpty(decision.SummaryText))
                    ? decision.SummaryText
                    : string.Empty;

                if (confirmed)
                {
                    engine.Logger.Info(string.Format(
                        "[下单确认通过] 账户 [{0}] 标的 [{1}] {2} - {3} ({4})",
                        request.AccountName,
                        request.InstrumentName,
                        directionText,
                        request.ActionLabel,
                        summary));
                }
                else if (decision != null && decision.IsBlockedByRule)
                {
                    engine.Logger.Violation(string.Format(
                        "[下单大周期拦截] 账户 [{0}] 标的 [{1}] {2} - {3} ({4})",
                        request.AccountName,
                        request.InstrumentName,
                        directionText,
                        request.ActionLabel,
                        decision.Message));
                }
                else
                {
                    engine.Logger.Warn(string.Format(
                        "[下单确认取消] 账户 [{0}] 标的 [{1}] {2} - {3}（用户取消执行）",
                        request.AccountName,
                        request.InstrumentName,
                        directionText,
                        request.ActionLabel));
                }
            }

            return confirmed;
        }

        private static void ReplayButtonClick(Button btn)
        {
            if (btn == null || !btn.IsEnabled)
                return;

            try
            {
                isReplayingConfirmedAction = true;
                if (ButtonOnClickMethod != null)
                    ButtonOnClickMethod.Invoke(btn, null);
                else
                    btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, btn));
            }
            finally
            {
                isReplayingConfirmedAction = false;
            }
        }

        private static void ReplayMenuItemClick(MenuItem mi)
        {
            if (mi == null || !mi.IsEnabled)
                return;

            try
            {
                isReplayingConfirmedAction = true;
                if (MenuItemOnClickMethod != null)
                    MenuItemOnClickMethod.Invoke(mi, null);
                else
                    mi.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, mi));
            }
            finally
            {
                isReplayingConfirmedAction = false;
            }
        }

        private static void CloseParentContextMenu(DependencyObject element)
        {
            ContextMenu cm = FindVisualAncestor<ContextMenu>(element);
            if (cm != null)
                cm.IsOpen = false;
        }

        private static bool IsRoleBlockedByPreTrade(ButtonActionRole role, PreTradePermissions perms, out string blockReason)
        {
            blockReason = string.Empty;
            if (perms == null)
                return false;

            switch (role)
            {
                case ButtonActionRole.DirectionalBuy:
                case ButtonActionRole.ExplicitEntryBuy:
                    if (!perms.CanBuy)
                    {
                        blockReason = perms.BuyBlockReason;
                        return true;
                    }
                    return false;
                case ButtonActionRole.DirectionalSell:
                case ButtonActionRole.ExplicitEntrySell:
                    if (!perms.CanSell)
                    {
                        blockReason = perms.SellBlockReason;
                        return true;
                    }
                    return false;
                case ButtonActionRole.Reverse:
                    if (!perms.CanReverse)
                    {
                        blockReason = perms.ReverseBlockReason;
                        return true;
                    }
                    return false;
                default:
                    return false;
            }
        }

        private static OrderConfirmationKind ResolveRoleConfirmationKind(ButtonActionRole role, int netPos, int orderQty)
        {
            switch (role)
            {
                case ButtonActionRole.DirectionalBuy:
                    return OrderConfirmationPolicy.ClassifyDirectionalOrder(netPos, 1, orderQty);
                case ButtonActionRole.DirectionalSell:
                    return OrderConfirmationPolicy.ClassifyDirectionalOrder(netPos, -1, orderQty);
                case ButtonActionRole.ExplicitEntryBuy:
                case ButtonActionRole.ExplicitEntrySell:
                case ButtonActionRole.Reverse:
                    return OrderConfirmationPolicy.ClassifyExplicitEntry();
                case ButtonActionRole.ExplicitExit:
                    return OrderConfirmationPolicy.ClassifyExplicitExit();
                default:
                    return OrderConfirmationKind.None;
            }
        }

        private static OrderConfirmationDirection ResolveRoleDirection(ButtonActionRole role, int netPos)
        {
            switch (role)
            {
                case ButtonActionRole.DirectionalBuy:
                case ButtonActionRole.ExplicitEntryBuy:
                    return OrderConfirmationDirection.Buy;
                case ButtonActionRole.DirectionalSell:
                case ButtonActionRole.ExplicitEntrySell:
                    return OrderConfirmationDirection.Sell;
                case ButtonActionRole.Reverse:
                    if (netPos > 0)
                        return OrderConfirmationDirection.Sell;
                    if (netPos < 0)
                        return OrderConfirmationDirection.Buy;
                    return OrderConfirmationDirection.Unknown;
                default:
                    return OrderConfirmationDirection.Unknown;
            }
        }

        private static bool TryClassifyContextMenuOrderItem(string headerText, out ButtonActionRole role)
        {
            role = ButtonActionRole.DirectionalBuy;
            if (string.IsNullOrWhiteSpace(headerText))
                return false;

            string trimmed = headerText.Trim();
            if (trimmed.StartsWith("Buy ", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "Buy", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("买", StringComparison.Ordinal))
            {
                role = ButtonActionRole.DirectionalBuy;
                return true;
            }

            if (trimmed.StartsWith("Sell ", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "Sell", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("卖", StringComparison.Ordinal))
            {
                role = ButtonActionRole.DirectionalSell;
                return true;
            }

            if (trimmed.IndexOf("Close", StringComparison.OrdinalIgnoreCase) >= 0 ||
                trimmed.IndexOf("Flatten", StringComparison.OrdinalIgnoreCase) >= 0 ||
                trimmed.IndexOf("平仓", StringComparison.Ordinal) >= 0)
            {
                role = ButtonActionRole.ExplicitExit;
                return true;
            }

            if (trimmed.IndexOf("Reverse", StringComparison.OrdinalIgnoreCase) >= 0 ||
                trimmed.IndexOf("反手", StringComparison.Ordinal) >= 0)
            {
                role = ButtonActionRole.Reverse;
                return true;
            }

            return false;
        }

        private static string ExtractCleanHeaderText(object header)
        {
            if (header == null)
                return string.Empty;

            string text = header as string;
            if (text == null)
            {
                TextBlock tb = header as TextBlock;
                if (tb != null)
                    text = tb.Text;
                else
                    text = header.ToString();
            }

            return string.IsNullOrEmpty(text) ? string.Empty : text.Replace("_", string.Empty).Trim();
        }

        private static string FormatButtonActionLabel(string buttonName, object content)
        {
            string label = ExtractCleanHeaderText(content);
            if (!string.IsNullOrEmpty(label))
                return label;

            switch (buttonName)
            {
                case "btnBuyMkt": return "Buy Mkt";
                case "btnBuyAsk": return "Buy Ask";
                case "btnBuyBid": return "Buy Bid";
                case "btnBuy": return "Buy";
                case "btnSellMkt": return "Sell Mkt";
                case "btnSellAsk": return "Sell Ask";
                case "btnSellBid": return "Sell Bid";
                case "btnSell": return "Sell";
                case "btnShort": return "Short";
                case "btnCover": return "Cover";
                case "btnClose": return "Close";
                case "btnReverse":
                case "btnRev": return "Reverse";
                default: return buttonName ?? "Order";
            }
        }

        private static Account GetContainerAccount(FrameworkElement container)
        {
            ChartTrader ct = container as ChartTrader;
            if (ct != null)
                return ct.Account;

            SuperDomControl sdc = container as SuperDomControl;
            if (sdc != null)
                return sdc.Account;

            OrderTicketControl otc = container as OrderTicketControl;
            if (otc != null)
                return otc.Account;

            BasicEntryControl bec = container as BasicEntryControl;
            if (bec != null)
            {
                AccountSelector selector = FindNamedElement<AccountSelector>(bec, "cbxAccounts");
                if (selector != null)
                    return selector.SelectedAccount;
            }

            return null;
        }

        private static Instrument GetContainerInstrument(FrameworkElement container)
        {
            ChartTrader ct = container as ChartTrader;
            if (ct != null)
                return ct.Instrument;

            SuperDomControl sdc = container as SuperDomControl;
            if (sdc != null)
                return sdc.Instrument;

            OrderTicketControl otc = container as OrderTicketControl;
            if (otc != null)
                return otc.Instrument;

            BasicEntryControl bec = container as BasicEntryControl;
            if (bec != null)
                return bec.Instrument;

            return null;
        }

        private static int GetContainerQuantity(FrameworkElement container)
        {
            ChartTrader ct = container as ChartTrader;
            if (ct != null)
                return Math.Max(0, ct.Quantity);

            return GetQuantityUpDownValue(container);
        }

        private static string GetMasterInstrumentName(Instrument instrument)
        {
            return (instrument != null && instrument.MasterInstrument != null)
                ? instrument.MasterInstrument.Name
                : string.Empty;
        }

        private static string GetDisplayInstrumentName(Instrument instrument)
        {
            if (instrument == null)
                return "-";
            if (!string.IsNullOrEmpty(instrument.FullName))
                return instrument.FullName;
            if (instrument.MasterInstrument != null && !string.IsNullOrEmpty(instrument.MasterInstrument.Name))
                return instrument.MasterInstrument.Name;
            return "-";
        }

        private static bool HasAnyMonitorableAccount()
        {
            lock (Account.All)
            {
                for (int i = 0; i < Account.All.Count; i++)
                {
                    if (RiskControlRuntime.IsMonitorableAccount(Account.All[i]))
                        return true;
                }
            }
            return false;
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

        private void UnhookAllButtons()
        {
            List<Button> snapshot;
            lock (stateLock)
            {
                snapshot = new List<Button>(hookedButtons.Keys);
                hookedButtons.Clear();
            }

            for (int i = 0; i < snapshot.Count; i++)
            {
                Button btn = snapshot[i];
                if (btn == null)
                    continue;

                Dispatcher disp = btn.Dispatcher;
                if (disp == null || disp.HasShutdownStarted || disp.HasShutdownFinished)
                    continue;

                Button capturedBtn = btn;
                try
                {
                    disp.BeginInvoke(new Action(delegate
                    {
                        try
                        {
                            capturedBtn.PreviewMouseLeftButtonDown -= OnOrderButtonPreviewMouseLeftButtonDown;
                            capturedBtn.PreviewKeyDown -= OnOrderButtonPreviewKeyDown;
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

        private void UnhookAllMenuItems()
        {
            List<MenuItem> snapshot;
            lock (stateLock)
            {
                snapshot = new List<MenuItem>(hookedMenuItems.Keys);
                hookedMenuItems.Clear();
            }

            for (int i = 0; i < snapshot.Count; i++)
            {
                MenuItem mi = snapshot[i];
                if (mi == null)
                    continue;

                Dispatcher disp = mi.Dispatcher;
                if (disp == null || disp.HasShutdownStarted || disp.HasShutdownFinished)
                    continue;

                MenuItem capturedMi = mi;
                try
                {
                    disp.BeginInvoke(new Action(delegate
                    {
                        try
                        {
                            capturedMi.PreviewMouseLeftButtonDown -= OnOrderMenuItemPreviewMouseLeftButtonDown;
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

        private void UnhookAllChartContextMenus()
        {
            List<ContextMenu> snapshot;
            lock (stateLock)
            {
                snapshot = new List<ContextMenu>(hookedChartContextMenus.Keys);
                hookedChartContextMenus.Clear();
            }

            for (int i = 0; i < snapshot.Count; i++)
            {
                ContextMenu cm = snapshot[i];
                if (cm == null)
                    continue;

                Dispatcher disp = cm.Dispatcher;
                if (disp == null || disp.HasShutdownStarted || disp.HasShutdownFinished)
                    continue;

                ContextMenu capturedCm = cm;
                try
                {
                    disp.BeginInvoke(new Action(delegate
                    {
                        try
                        {
                            capturedCm.PreviewMouseLeftButtonDown -= OnChartContextMenuPreviewMouseLeftButtonDown;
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

        private void UnhookAllChartControls()
        {
            List<ChartControl> snapshot;
            lock (stateLock)
            {
                snapshot = new List<ChartControl>(hookedChartControls.Keys);
                hookedChartControls.Clear();
            }

            for (int i = 0; i < snapshot.Count; i++)
            {
                ChartControl cc = snapshot[i];
                if (cc == null)
                    continue;

                Dispatcher disp = cc.Dispatcher;
                if (disp == null || disp.HasShutdownStarted || disp.HasShutdownFinished)
                    continue;

                ChartControl capturedCc = cc;
                try
                {
                    disp.BeginInvoke(new Action(delegate
                    {
                        try
                        {
                            capturedCc.PreviewMouseLeftButtonDown -= OnChartControlPreviewMouseLeftButtonDown;
                            capturedCc.PreviewMouseLeftButtonUp -= OnChartControlPreviewMouseLeftButtonUp;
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

        private void UnhookAllCommandHosts()
        {
            List<UIElement> snapshot;
            lock (stateLock)
            {
                snapshot = new List<UIElement>(hookedCommandHosts);
                hookedCommandHosts.Clear();
            }

            for (int i = 0; i < snapshot.Count; i++)
            {
                UIElement host = snapshot[i];
                if (host == null)
                    continue;

                Dispatcher disp = host.Dispatcher;
                if (disp == null || disp.HasShutdownStarted || disp.HasShutdownFinished)
                    continue;

                UIElement capturedHost = host;
                try
                {
                    disp.BeginInvoke(new Action(delegate
                    {
                        try
                        {
                            CommandManager.RemovePreviewExecutedHandler(capturedHost, OnCommandHostPreviewExecuted);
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

        private static int GetQuantityUpDownValue(FrameworkElement container)
        {
            if (container == null)
                return 0;

            try
            {
                QuantityUpDown qud = FindNamedElement<QuantityUpDown>(container, "qudQuantity");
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
            return FindNamedElement<Button>(root, name);
        }

        private static MenuItem FindNamedMenuItem(FrameworkElement root, string name)
        {
            return FindNamedElement<MenuItem>(root, name);
        }

        private static T FindNamedElement<T>(FrameworkElement root, string name) where T : FrameworkElement
        {
            if (root == null || string.IsNullOrEmpty(name))
                return null;

            T found = root.FindName(name) as T;
            if (found != null)
                return found;

            found = FindVisualChildByName<T>(root, name);
            if (found != null)
                return found;

            return GetFieldValue<T>(root, name);
        }

        private static T GetFieldValue<T>(object target, string fieldName) where T : class
        {
            if (target == null || string.IsNullOrEmpty(fieldName))
                return null;

            try
            {
                FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (field != null)
                    return field.GetValue(target) as T;
            }
            catch
            {
                // Ignore reflection errors.
            }

            return null;
        }

        private static T FindVisualAncestor<T>(DependencyObject current) where T : DependencyObject
        {
            while (current != null)
            {
                T typed = current as T;
                if (typed != null)
                    return typed;

                DependencyObject parent = VisualTreeHelper.GetParent(current);
                if (parent == null)
                    parent = LogicalTreeHelper.GetParent(current);
                current = parent;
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
