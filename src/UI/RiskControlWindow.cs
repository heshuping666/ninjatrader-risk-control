using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Xml.Linq;
using NinjaTrader.Cbi;
using NinjaTrader.Gui.Tools;
using NinjaTraderRiskControl.Core;

namespace NinjaTraderRiskControl.UI
{
    /// <summary>
    /// Native NinjaTrader 8 NTWindow hosting the Risk Control cooldown monitoring UI.
    /// </summary>
    public sealed class RiskControlWindow : NTWindow, IWorkspacePersistence
    {
        private readonly TabControl tabControl;

        public WorkspaceOptions WorkspaceOptions { get; set; }

        public RiskControlWindow()
        {
            Caption = "Risk Control";
            Width = 960;
            Height = 580;
            MinWidth = 780;
            MinHeight = 460;

            tabControl = new TabControl();
            TabControlManager.SetIsMovable(tabControl, false);
            TabControlManager.SetCanAddTabs(tabControl, false);
            TabControlManager.SetCanRemoveTabs(tabControl, false);
            TabControlManager.SetCanDuplicateTabs(tabControl, false);
            TabControlManager.SetFactory(tabControl, new RiskControlTabFactory());

            Content = tabControl;

            tabControl.AddNTTabPage(new RiskControlTabPage(), -1);
            WorkspaceOptions = new WorkspaceOptions("RiskControlWindow-" + Guid.NewGuid().ToString("N"), this);
        }

        public void Restore(XDocument document, XElement element)
        {
            if (tabControl != null && element != null)
                tabControl.RestoreFromXElement(element);
        }

        public void Save(XDocument document, XElement element)
        {
            if (tabControl != null && element != null)
                tabControl.SaveToXElement(element);
        }
    }

    public sealed class RiskControlTabFactory : INTTabFactory
    {
        public NTWindow CreateParentWindow()
        {
            return new RiskControlWindow();
        }

        public NTTabPage CreateTabPage(string typeName, bool isNewWindow)
        {
            return new RiskControlTabPage();
        }
    }

    public sealed class AccountCooldownRow
    {
        public string AccountName { get; set; }
        public string ConnectionStatus { get; set; }
        public string DailyPnlText { get; set; }
        public Brush DailyPnlBrush { get; set; }
        public string CooldownStatus { get; set; }
        public Brush StatusBrush { get; set; }
        public string LastExitInstrument { get; set; }
    }

    public sealed class LogRow
    {
        public string Text { get; set; }
        public Brush Foreground { get; set; }
    }

    /// <summary>
    /// Minimal light-themed monitoring panel for the global 30-minute post-trade cooldown rule.
    /// </summary>
    public sealed class RiskControlTabPage : NTTabPage
    {
        private static readonly Brush WindowBgBrush = CreateFrozenBrush(255, 255, 255);
        private static readonly Brush SidebarBgBrush = CreateFrozenBrush(250, 250, 250);
        private static readonly Brush HeaderBgBrush = CreateFrozenBrush(244, 245, 247);
        private static readonly Brush OuterBorderBrush = CreateFrozenBrush(64, 64, 64);
        private static readonly Brush InnerBorderBrush = CreateFrozenBrush(196, 200, 206);
        private static readonly Brush TextPrimaryBrush = CreateFrozenBrush(24, 26, 30);
        private static readonly Brush TextMutedBrush = CreateFrozenBrush(96, 102, 112);
        private static readonly Brush PrimaryButtonBgBrush = CreateFrozenBrush(106, 106, 106);
        private static readonly Brush SecondaryButtonBgBrush = CreateFrozenBrush(228, 230, 234);
        private static readonly Brush DotActiveBrush = CreateFrozenBrush(46, 158, 91);
        private static readonly Brush DotLockedBrush = CreateFrozenBrush(214, 54, 56);
        private static readonly Brush ReadyBrush = CreateFrozenBrush(24, 134, 66);
        private static readonly Brush BlockedBrush = CreateFrozenBrush(204, 42, 46);
        private static readonly Brush WarningBrush = CreateFrozenBrush(184, 108, 0);

        private readonly ObservableCollection<AccountCooldownRow> accountRows = new ObservableCollection<AccountCooldownRow>();
        private readonly ObservableCollection<LogRow> logRows = new ObservableCollection<LogRow>();

        private Ellipse engineStatusDot;
        private TextBlock engineStatusText;
        private TextBlock ruleSummaryText;
        private TextBlock interceptedStatText;
        private ListView accountsListView;
        private ListBox logListBox;

        private RiskEngine engine;
        private DispatcherTimer liveRefreshTimer;

        public RiskControlTabPage()
        {
            TabName = "Risk Control";
            BuildUi();
            BindToRuntime();
        }

        private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
        {
            SolidColorBrush brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        private void BuildUi()
        {
            Grid root = new Grid
            {
                Background = WindowBgBrush,
                Margin = new Thickness(8)
            };

            ApplyLightControlResources(root);

            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(235) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border sidebarBorder = BuildLeftSidebar();
            Grid.SetColumn(sidebarBorder, 0);
            root.Children.Add(sidebarBorder);

            Grid rightGrid = new Grid();
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(210) });
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            Border accountsPanel = BuildAccountsPanel();
            Grid.SetRow(accountsPanel, 0);
            rightGrid.Children.Add(accountsPanel);

            Border logPanel = BuildLogPanel();
            Grid.SetRow(logPanel, 2);
            rightGrid.Children.Add(logPanel);

            Grid.SetColumn(rightGrid, 2);
            root.Children.Add(rightGrid);

            Content = root;
        }

        private static void ApplyLightControlResources(FrameworkElement root)
        {
            Style columnHeaderStyle = new Style(typeof(GridViewColumnHeader));
            columnHeaderStyle.Setters.Add(new Setter(Control.BackgroundProperty, HeaderBgBrush));
            columnHeaderStyle.Setters.Add(new Setter(Control.ForegroundProperty, TextPrimaryBrush));
            columnHeaderStyle.Setters.Add(new Setter(Control.BorderBrushProperty, InnerBorderBrush));
            columnHeaderStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
            columnHeaderStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 5, 8, 5)));
            columnHeaderStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Left));
            columnHeaderStyle.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
            columnHeaderStyle.Setters.Add(new Setter(Control.FontSizeProperty, 12.0));
            root.Resources[typeof(GridViewColumnHeader)] = columnHeaderStyle;

            Style listViewItemStyle = new Style(typeof(ListViewItem));
            listViewItemStyle.Setters.Add(new Setter(Control.ForegroundProperty, TextPrimaryBrush));
            listViewItemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(2, 4, 2, 4)));
            listViewItemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            root.Resources[typeof(ListViewItem)] = listViewItemStyle;
        }

        private Border BuildLeftSidebar()
        {
            Border border = CreateBoxPanel(SidebarBgBrush, OuterBorderBrush);
            border.Padding = new Thickness(12, 10, 12, 10);

            StackPanel topSection = new StackPanel();

            topSection.Children.Add(CreateSectionLabel("风控状态"));

            StackPanel statusRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 2, 0, 16)
            };
            engineStatusDot = new Ellipse
            {
                Width = 10,
                Height = 10,
                Fill = DotActiveBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0)
            };
            engineStatusText = new TextBlock
            {
                Text = "强制执行中 (ACTIVE)",
                FontSize = 12.5,
                FontWeight = FontWeights.Bold,
                Foreground = TextPrimaryBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            statusRow.Children.Add(engineStatusDot);
            statusRow.Children.Add(engineStatusText);
            topSection.Children.Add(statusRow);

            topSection.Children.Add(CreateSectionLabel("风控规则"));
            Border ruleBox = new Border
            {
                Background = HeaderBgBrush,
                BorderBrush = InnerBorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 7, 8, 7),
                Margin = new Thickness(0, 2, 0, 16)
            };
            ruleSummaryText = new TextBlock
            {
                Text = "1. 每日亏损上限：当日盈亏（已实现+浮动）触及 -$200.00 时自动强平、撤单并锁定账户，至美东 17:00（Globex 日切）自动重置。\n\n2. 欧盘交易时段：仅允许伦敦 07:00 至美东 17:00 开仓，欧盘前禁止开新单（不影响平仓）。\n\n3. 最大仓位限制：所有品种（含 MNQ/MGC/MES）最多 1 手，超手数禁止开仓/加仓（不影响平仓）。\n\n4. 平仓冷静期：平仓结束后 30 分钟内禁止下新单（仅实盘/资金方账户，模拟账户已关闭）。\n\n5. 下单大周期确认：\n• 1H 上涨：仅允许 Buy，禁止 Sell\n• 1H 下跌：仅允许 Sell，禁止 Buy\n• 1H 震荡：仅允许 5M 摸顶下跌卖 / 摸底上涨买\n\n6. 止损调整确认（第2次起）：\n• 做多：形成更高高点后移至新低点\n• 做空：形成更低低点后移至最近高点\n\n• 模拟账户（Sim101/SIM01）：除冷静期外全部生效\n• 回放账户（Playback101）：已排除",
                FontSize = 11.5,
                Foreground = TextPrimaryBrush,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 17
            };
            ruleBox.Child = ruleSummaryText;
            topSection.Children.Add(ruleBox);

            topSection.Children.Add(CreateSectionLabel("操作与统计"));
            Button refreshBtn = CreateActionButton("刷新账户状态", false);
            refreshBtn.Height = 28;
            refreshBtn.Margin = new Thickness(0, 2, 0, 10);
            refreshBtn.Click += OnRefreshAllClick;
            topSection.Children.Add(refreshBtn);

            interceptedStatText = new TextBlock
            {
                Text = "拦截订单: 0",
                FontSize = 12,
                Foreground = TextMutedBrush,
                Margin = new Thickness(0, 2, 0, 0)
            };
            topSection.Children.Add(interceptedStatText);

            ScrollViewer sidebarScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = topSection
            };
            border.Child = sidebarScroll;
            return border;
        }

        private Border BuildAccountsPanel()
        {
            Border border = CreateBoxPanel(WindowBgBrush, OuterBorderBrush);
            border.Padding = new Thickness(10, 8, 10, 8);

            Grid grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            TextBlock title = new TextBlock
            {
                Text = "受控账户风控状态（实时倒计时）",
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                Foreground = TextPrimaryBrush,
                Margin = new Thickness(0, 0, 0, 6)
            };
            Grid.SetRow(title, 0);
            grid.Children.Add(title);

            accountsListView = new ListView
            {
                ItemsSource = accountRows,
                Background = WindowBgBrush,
                Foreground = TextPrimaryBrush,
                BorderBrush = InnerBorderBrush,
                BorderThickness = new Thickness(1)
            };

            GridView gv = new GridView();
            gv.Columns.Add(new GridViewColumn
            {
                Header = "账户",
                Width = 155,
                DisplayMemberBinding = new Binding("AccountName")
            });
            gv.Columns.Add(new GridViewColumn
            {
                Header = "连接状态",
                Width = 70,
                DisplayMemberBinding = new Binding("ConnectionStatus")
            });
            gv.Columns.Add(new GridViewColumn
            {
                Header = "当日盈亏 / 上限",
                Width = 155,
                CellTemplate = CreateColoredTextTemplate("DailyPnlText", "DailyPnlBrush")
            });
            gv.Columns.Add(new GridViewColumn
            {
                Header = "风控状态",
                Width = 240,
                CellTemplate = CreateColoredTextTemplate("CooldownStatus", "StatusBrush")
            });
            gv.Columns.Add(new GridViewColumn
            {
                Header = "上次平仓标的",
                Width = 85,
                DisplayMemberBinding = new Binding("LastExitInstrument")
            });

            accountsListView.View = gv;
            Grid.SetRow(accountsListView, 1);
            grid.Children.Add(accountsListView);

            border.Child = grid;
            return border;
        }

        private Border BuildLogPanel()
        {
            Border border = CreateBoxPanel(WindowBgBrush, OuterBorderBrush);
            border.Padding = new Thickness(10, 8, 10, 8);

            Grid grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            Grid header = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock title = new TextBlock
            {
                Text = "实时风控日志",
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                Foreground = TextPrimaryBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(title, 0);
            header.Children.Add(title);

            Button clearBtn = CreateActionButton("清空视图", false);
            clearBtn.Width = 74;
            clearBtn.Height = 22;
            clearBtn.FontSize = 11.5;
            clearBtn.Click += OnClearLogClick;
            Grid.SetColumn(clearBtn, 1);
            header.Children.Add(clearBtn);

            Grid.SetRow(header, 0);
            grid.Children.Add(header);

            logListBox = new ListBox
            {
                ItemsSource = logRows,
                Background = WindowBgBrush,
                BorderBrush = InnerBorderBrush,
                BorderThickness = new Thickness(1),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11.5,
                Template = CreateScrollableListBoxTemplate(),
                ItemTemplate = CreateColoredTextTemplate("Text", "Foreground")
            };
            ScrollViewer.SetVerticalScrollBarVisibility(logListBox, ScrollBarVisibility.Visible);
            ScrollViewer.SetHorizontalScrollBarVisibility(logListBox, ScrollBarVisibility.Auto);
            ScrollViewer.SetCanContentScroll(logListBox, false);
            Grid.SetRow(logListBox, 1);
            grid.Children.Add(logListBox);

            border.Child = grid;
            return border;
        }

        private static Border CreateBoxPanel(Brush background, Brush borderBrush)
        {
            return new Border
            {
                Background = background,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(0)
            };
        }

        private static TextBlock CreateSectionLabel(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = TextPrimaryBrush,
                Margin = new Thickness(0, 0, 0, 4)
            };
        }

        private static Button CreateActionButton(string text, bool isPrimary)
        {
            return new Button
            {
                Content = text,
                Background = isPrimary ? PrimaryButtonBgBrush : SecondaryButtonBgBrush,
                Foreground = isPrimary ? Brushes.White : TextPrimaryBrush,
                BorderBrush = InnerBorderBrush,
                BorderThickness = new Thickness(1),
                FontWeight = FontWeights.SemiBold,
                FontSize = 12,
                Cursor = System.Windows.Input.Cursors.Hand
            };
        }

        private static ControlTemplate CreateScrollableListBoxTemplate()
        {
            ControlTemplate template = new ControlTemplate(typeof(ListBox));

            FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
            border.SetBinding(Border.BackgroundProperty, new Binding("Background")
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
            });
            border.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush")
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
            });
            border.SetBinding(Border.BorderThicknessProperty, new Binding("BorderThickness")
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
            });
            border.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

            FrameworkElementFactory scrollViewer = new FrameworkElementFactory(typeof(ScrollViewer));
            scrollViewer.SetValue(FrameworkElement.FocusableProperty, false);
            scrollViewer.SetValue(Control.PaddingProperty, new Thickness(2));
            scrollViewer.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Visible);
            scrollViewer.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            scrollViewer.SetValue(ScrollViewer.CanContentScrollProperty, false);

            FrameworkElementFactory itemsPresenter = new FrameworkElementFactory(typeof(ItemsPresenter));
            itemsPresenter.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

            scrollViewer.AppendChild(itemsPresenter);
            border.AppendChild(scrollViewer);
            template.VisualTree = border;
            return template;
        }

        private static DataTemplate CreateColoredTextTemplate(string textProperty, string brushProperty)
        {
            DataTemplate template = new DataTemplate();
            FrameworkElementFactory tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetBinding(TextBlock.TextProperty, new Binding(textProperty));
            tb.SetBinding(TextBlock.ForegroundProperty, new Binding(brushProperty));
            tb.SetValue(TextBlock.TextWrappingProperty, TextWrapping.NoWrap);
            template.VisualTree = tb;
            return template;
        }

        private void BindToRuntime()
        {
            engine = RiskControlRuntime.Engine;

            if (engine == null)
            {
                engineStatusDot.Fill = DotLockedBrush;
                engineStatusText.Text = "未初始化";
                return;
            }

            engine.StatsChanged += OnEngineStatsChanged;
            RiskControlRuntime.AccountsChanged += OnAccountsChanged;
            if (engine.ActivityStore != null)
                engine.ActivityStore.ActivityChanged += OnActivityChanged;

            if (engine.Logger != null)
            {
                engine.Logger.EntryAdded += OnLoggerEntryAdded;
                List<RiskLogEntry> existingLogs = engine.Logger.GetSnapshot();
                for (int i = 0; i < existingLogs.Count; i++)
                    logRows.Add(CreateLogRow(existingLogs[i]));
                if (logRows.Count > 0)
                    logListBox.ScrollIntoView(logRows[logRows.Count - 1]);
            }

            RefreshFromConfig();
            RefreshStats();
            RefreshAccountsTable();

            liveRefreshTimer = new DispatcherTimer();
            liveRefreshTimer.Interval = TimeSpan.FromSeconds(1);
            liveRefreshTimer.Tick += OnLiveRefreshTimerTick;
            liveRefreshTimer.Start();
        }

        private void OnLiveRefreshTimerTick(object sender, EventArgs e)
        {
            RefreshAccountsTable();
        }

        private void RefreshFromConfig()
        {
            if (engine == null)
                return;

            RiskConfig cfg = engine.Config;
            engineStatusDot.Fill = DotActiveBrush;
            engineStatusText.Text = "强制执行中 (ACTIVE)";

            DateTime utcNow = DateTime.UtcNow;
            TradingSessionStatus session = TradingSessionPolicy.Evaluate(utcNow, cfg);
            string dailyLossLine = cfg.MaxDailyLossUsd > 0.0
                ? string.Format("1. 每日亏损上限：当日总盈亏（已实现+浮动）触及 -{0} 时自动强平、撤单并锁定账户，美东 {1}（北京 {2}）自动重置。",
                    DailyLossPolicy.FormatUnsignedUsd(cfg.MaxDailyLossUsd),
                    session.EndEasternLabel,
                    session.EndBeijingLabel)
                : "1. 每日亏损上限：已关闭。";

            string sessionLine = cfg.EnforceTradingSession
                ? string.Format("2. 欧盘交易时段：{0}，欧盘前禁止开新单（自动适配夏/冬令时，不影响平仓）。",
                    TradingSessionPolicy.FormatSessionWindowSummary(utcNow, cfg))
                : "2. 欧盘交易时段：已关闭。";

            ruleSummaryText.Text = string.Format(
                "{0}\n\n{1}\n\n3. 最大仓位限制：所有品种（含 MNQ/MGC/MES）最多 {3} 手，超手数禁止开仓/加仓（不影响平仓）。\n\n4. 平仓冷静期：平仓结束后 {2} 内禁止下新单（仅实盘/资金方账户，模拟账户已关闭）。\n\n5. 下单大周期确认：\n• 1H 上涨：仅允许 Buy，禁止 Sell\n• 1H 下跌：仅允许 Sell，禁止 Buy\n• 1H 震荡：仅允许 5M 摸顶下跌卖 / 摸底上涨买\n\n6. 止损调整确认（第2次起）：\n• 做多：形成更高高点后移至新低点\n• 做空：形成更低低点后移至最近高点\n\n• 强制执行，不可暂停\n• 模拟账户（Sim101/SIM01）：除冷静期外全部生效\n• 回放账户（Playback101）：已排除",
                dailyLossLine,
                sessionLine,
                RiskConfig.FormatDuration(cfg.CooldownSeconds),
                cfg.MaxContracts);
        }

        private void RefreshStats()
        {
            if (engine == null)
                return;

            interceptedStatText.Text = "拦截订单: " + engine.InterceptedOrdersCount;
        }

        private void RefreshAccountsTable()
        {
            if (engine == null)
                return;

            List<Account> connected = new List<Account>();
            lock (Account.All)
            {
                for (int i = 0; i < Account.All.Count; i++)
                {
                    Account acc = Account.All[i];
                    if (RiskControlRuntime.IsMonitorableAccount(acc))
                        connected.Add(acc);
                }
            }

            connected.Sort(delegate(Account a, Account b)
            {
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            DateTime utcNow = DateTime.UtcNow;
            TradingSessionStatus sessionStatus = TradingSessionPolicy.Evaluate(utcNow, engine.Config);
            string tradingDayKey = TradingSessionPolicy.GetTradingDayKey(utcNow, engine.Config);
            double maxDailyLoss = engine.Config.MaxDailyLossUsd;
            int secondsUntilReset = (sessionStatus.SessionEndUtc > utcNow)
                ? (int)Math.Ceiling((sessionStatus.SessionEndUtc - utcNow).TotalSeconds)
                : 0;
            accountRows.Clear();

            for (int i = 0; i < connected.Count; i++)
            {
                Account acc = connected[i];
                bool isCooldownExempt = RiskControlRuntime.IsCooldownExemptAccount(acc);
                int remaining = (!isCooldownExempt && engine.ActivityStore != null)
                    ? engine.ActivityStore.GetRemainingCooldownSeconds(acc.Name, utcNow)
                    : 0;
                AccountActivityState state = engine.ActivityStore != null
                    ? engine.ActivityStore.GetAccountStateSnapshot(acc.Name)
                    : null;

                AccountActivityState dailyLockState = null;
                bool isDailyLossLocked = maxDailyLoss > 0.0 &&
                    engine.ActivityStore != null &&
                    engine.ActivityStore.TryGetDailyLossLock(acc.Name, tradingDayKey, out dailyLockState);

                AccountPnlSnapshot pnl = engine.GetAccountPnlSnapshot(acc.Name);
                string dailyPnlText;
                Brush dailyPnlBrush;
                if (maxDailyLoss > 0.0)
                {
                    string limitLabel = "-" + DailyLossPolicy.FormatUnsignedUsd(maxDailyLoss);
                    if (pnl != null && pnl.IsValid)
                    {
                        dailyPnlText = string.Format("{0} / {1}",
                            DailyLossPolicy.FormatSignedUsd(pnl.TotalDailyPnlUsd),
                            limitLabel);
                        if (isDailyLossLocked || pnl.TotalDailyPnlUsd <= -(maxDailyLoss * 0.75))
                            dailyPnlBrush = BlockedBrush;
                        else if (pnl.TotalDailyPnlUsd < 0.0)
                            dailyPnlBrush = WarningBrush;
                        else
                            dailyPnlBrush = ReadyBrush;
                    }
                    else if (isDailyLossLocked && dailyLockState != null)
                    {
                        dailyPnlText = string.Format("{0} / {1}",
                            DailyLossPolicy.FormatSignedUsd(dailyLockState.DailyLossTriggeredPnlUsd),
                            limitLabel);
                        dailyPnlBrush = BlockedBrush;
                    }
                    else
                    {
                        dailyPnlText = "-- / " + limitLabel;
                        dailyPnlBrush = TextMutedBrush;
                    }
                }
                else
                {
                    dailyPnlText = (pnl != null && pnl.IsValid)
                        ? DailyLossPolicy.FormatSignedUsd(pnl.TotalDailyPnlUsd) + " (无上限)"
                        : "已关闭";
                    dailyPnlBrush = TextMutedBrush;
                }

                string statusText;
                Brush statusBrush;
                bool sessionBlocked = sessionStatus.IsEnforced && !sessionStatus.IsWithinTradingSession;
                if (isDailyLossLocked)
                {
                    statusText = string.Format("日亏锁仓 (北京 {0} 重置，剩余 {1})",
                        sessionStatus.EndBeijingLabel,
                        RiskConfig.FormatDuration(secondsUntilReset));
                    statusBrush = BlockedBrush;
                }
                else if (sessionBlocked && remaining > 0)
                {
                    statusText = string.Format("等待欧盘 ({0}) / 冷静期 ({1})",
                        RiskConfig.FormatDuration(sessionStatus.SecondsUntilSessionOpen),
                        RiskConfig.FormatDuration(remaining));
                    statusBrush = BlockedBrush;
                }
                else if (sessionBlocked)
                {
                    statusText = string.Format("等待欧盘 (北京 {0} 开放，剩余 {1})",
                        sessionStatus.StartBeijingLabel,
                        RiskConfig.FormatDuration(sessionStatus.SecondsUntilSessionOpen));
                    statusBrush = BlockedBrush;
                }
                else if (remaining > 0)
                {
                    statusText = string.Format("冷静期中 (剩余 {0})", RiskConfig.FormatDuration(remaining));
                    statusBrush = BlockedBrush;
                }
                else if (isCooldownExempt)
                {
                    statusText = "可正常下单（模拟账户·无冷静期）";
                    statusBrush = ReadyBrush;
                }
                else
                {
                    statusText = "可正常下单";
                    statusBrush = ReadyBrush;
                }

                string lastInstr = (state != null && !string.IsNullOrEmpty(state.LastExitInstrument))
                    ? state.LastExitInstrument
                    : "-";

                accountRows.Add(new AccountCooldownRow
                {
                    AccountName = acc.Name,
                    ConnectionStatus = "已连接",
                    DailyPnlText = dailyPnlText,
                    DailyPnlBrush = dailyPnlBrush,
                    CooldownStatus = statusText,
                    StatusBrush = statusBrush,
                    LastExitInstrument = lastInstr
                });
            }
        }

        private void OnRefreshAllClick(object sender, RoutedEventArgs e)
        {
            RiskControlRuntime.EnsureAllAccountsSubscribed();
            RiskControlRuntime.RequestPreTradeSync();
            RefreshAccountsTable();
        }

        private void OnClearLogClick(object sender, RoutedEventArgs e)
        {
            logRows.Clear();
        }

        private static LogRow CreateLogRow(RiskLogEntry entry)
        {
            Brush brush = TextPrimaryBrush;
            if (entry.Level == RiskLogLevel.Violation || entry.Level == RiskLogLevel.Error)
                brush = BlockedBrush;
            else if (entry.Level == RiskLogLevel.Warning)
                brush = WarningBrush;

            return new LogRow
            {
                Text = entry.FormattedLine,
                Foreground = brush
            };
        }

        private void OnEngineStatsChanged()
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                RefreshStats();
                RefreshAccountsTable();
            }));
        }

        private void OnActivityChanged()
        {
            Dispatcher.BeginInvoke(new Action(RefreshAccountsTable));
        }

        private void OnAccountsChanged()
        {
            Dispatcher.BeginInvoke(new Action(RefreshAccountsTable));
        }

        private void OnLoggerEntryAdded(RiskLogEntry entry)
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                logRows.Add(CreateLogRow(entry));
                while (logRows.Count > 500)
                    logRows.RemoveAt(0);
                if (logRows.Count > 0)
                    logListBox.ScrollIntoView(logRows[logRows.Count - 1]);
            }));
        }

        protected override string GetHeaderPart(string variable)
        {
            return "Risk Control";
        }

        protected override void Restore(XElement element)
        {
        }

        protected override void Save(XElement element)
        {
        }

        public override void Cleanup()
        {
            if (liveRefreshTimer != null)
            {
                liveRefreshTimer.Stop();
                liveRefreshTimer.Tick -= OnLiveRefreshTimerTick;
                liveRefreshTimer = null;
            }

            if (engine != null)
            {
                engine.StatsChanged -= OnEngineStatsChanged;
                if (engine.ActivityStore != null)
                    engine.ActivityStore.ActivityChanged -= OnActivityChanged;
                if (engine.Logger != null)
                    engine.Logger.EntryAdded -= OnLoggerEntryAdded;
            }
            RiskControlRuntime.AccountsChanged -= OnAccountsChanged;

            base.Cleanup();
        }
    }
}
