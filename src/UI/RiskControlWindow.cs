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
            Width = 820;
            Height = 560;
            MinWidth = 680;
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

            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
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

            topSection.Children.Add(CreateSectionLabel("全局冷静期规则"));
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
                Text = "一笔订单平仓结束后，30 分钟内禁止下新单。\n\n• 对所有账户生效\n• 禁止直接反手绕过\n• 不影响已有持仓平仓",
                FontSize = 11.5,
                Foreground = TextPrimaryBrush,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18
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

            border.Child = topSection;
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
                Text = "所有账户冷静期状态（实时倒计时）",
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
                Width = 185,
                DisplayMemberBinding = new Binding("AccountName")
            });
            gv.Columns.Add(new GridViewColumn
            {
                Header = "连接状态",
                Width = 85,
                DisplayMemberBinding = new Binding("ConnectionStatus")
            });
            gv.Columns.Add(new GridViewColumn
            {
                Header = "冷静期状态",
                Width = 220,
                CellTemplate = CreateColoredTextTemplate("CooldownStatus", "StatusBrush")
            });
            gv.Columns.Add(new GridViewColumn
            {
                Header = "上次平仓标的",
                Width = 100,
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

            ruleSummaryText.Text = string.Format(
                "一笔订单平仓结束后，{0} 内禁止下新单。\n\n• 强制执行，不可暂停\n• 对所有账户生效\n• 禁止直接反手绕过\n• 不影响已有持仓平仓",
                RiskConfig.FormatDuration(cfg.CooldownSeconds));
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
            accountRows.Clear();

            for (int i = 0; i < connected.Count; i++)
            {
                Account acc = connected[i];
                int remaining = engine.ActivityStore != null
                    ? engine.ActivityStore.GetRemainingCooldownSeconds(acc.Name, utcNow)
                    : 0;
                AccountActivityState state = engine.ActivityStore != null
                    ? engine.ActivityStore.GetAccountStateSnapshot(acc.Name)
                    : null;

                string statusText;
                Brush statusBrush;
                if (remaining > 0)
                {
                    statusText = string.Format("冷静期中 (剩余 {0})", RiskConfig.FormatDuration(remaining));
                    statusBrush = BlockedBrush;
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
