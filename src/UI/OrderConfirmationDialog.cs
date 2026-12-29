using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NinjaTraderRiskControl.Core;

namespace NinjaTraderRiskControl.UI
{
    /// <summary>
    /// Modal WPF confirmation dialog enforcing 1-hour higher-timeframe trend alignment
    /// and 5-minute range top/bottom signal validation before Entry order submission.
    /// </summary>
    public sealed class OrderConfirmationDialog : Window
    {
        private static readonly Brush WindowBgBrush = CreateFrozenBrush(255, 255, 255);
        private static readonly Brush InfoBoxBgBrush = CreateFrozenBrush(244, 245, 247);
        private static readonly Brush BorderBrushColor = CreateFrozenBrush(196, 200, 206);
        private static readonly Brush TextPrimaryBrush = CreateFrozenBrush(24, 26, 30);
        private static readonly Brush TextMutedBrush = CreateFrozenBrush(96, 102, 112);
        private static readonly Brush BuyAccentBrush = CreateFrozenBrush(22, 118, 72);
        private static readonly Brush SellAccentBrush = CreateFrozenBrush(192, 54, 48);
        private static readonly Brush NeutralAccentBrush = CreateFrozenBrush(26, 95, 180);
        private static readonly Brush CancelButtonBgBrush = CreateFrozenBrush(232, 234, 238);

        private static readonly Brush FeedbackNeutralBgBrush = CreateFrozenBrush(244, 245, 247);
        private static readonly Brush FeedbackNeutralBorderBrush = CreateFrozenBrush(196, 200, 206);
        private static readonly Brush FeedbackNeutralTextBrush = CreateFrozenBrush(72, 78, 88);

        private static readonly Brush FeedbackAllowBgBrush = CreateFrozenBrush(232, 246, 238);
        private static readonly Brush FeedbackAllowBorderBrush = CreateFrozenBrush(46, 158, 91);
        private static readonly Brush FeedbackAllowTextBrush = CreateFrozenBrush(18, 112, 56);

        private static readonly Brush FeedbackBlockBgBrush = CreateFrozenBrush(253, 236, 236);
        private static readonly Brush FeedbackBlockBorderBrush = CreateFrozenBrush(214, 54, 56);
        private static readonly Brush FeedbackBlockTextBrush = CreateFrozenBrush(176, 30, 34);

        private readonly OrderConfirmationRequest request;

        private RadioButton trendUpRadio;
        private RadioButton trendDownRadio;
        private RadioButton trendRangeRadio;

        private StackPanel rangeSignalPanel;
        private RadioButton rangeTopBearishRadio;
        private RadioButton rangeBottomBullishRadio;
        private RadioButton rangeNoSignalRadio;

        private Border feedbackBorder;
        private TextBlock feedbackText;
        private Button confirmButton;

        public bool Confirmed { get; private set; }
        public OrderConfirmationDecision Decision { get; private set; }

        public OrderConfirmationDialog(OrderConfirmationRequest request)
        {
            if (request == null)
                throw new ArgumentNullException("request");

            this.request = request;

            Title = "风控大周期确认 - " + OrderConfirmationPolicy.FormatDirection(request.Direction);
            Width = 480;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Background = WindowBgBrush;

            BuildUi();
            EvaluateAndRefreshUi();
        }

        public static bool ShowConfirmation(Window owner, OrderConfirmationRequest request, out OrderConfirmationDecision decision)
        {
            decision = null;
            if (request == null)
                return true;

            OrderConfirmationDialog dialog = new OrderConfirmationDialog(request);

            if (owner != null && owner.IsLoaded && owner.IsVisible && owner.Dispatcher == dialog.Dispatcher)
            {
                dialog.Owner = owner;
                dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            bool? result = dialog.ShowDialog();
            decision = dialog.Decision;
            return result == true && dialog.Confirmed;
        }

        private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
        {
            SolidColorBrush brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        private Brush GetDirectionAccentBrush()
        {
            if (request.Direction == OrderConfirmationDirection.Buy)
                return BuyAccentBrush;
            if (request.Direction == OrderConfirmationDirection.Sell)
                return SellAccentBrush;
            return NeutralAccentBrush;
        }

        private void BuildUi()
        {
            Brush accentBrush = GetDirectionAccentBrush();

            StackPanel root = new StackPanel
            {
                Background = WindowBgBrush
            };

            // Colored top banner
            Border banner = new Border
            {
                Background = accentBrush,
                Padding = new Thickness(16, 12, 16, 12)
            };
            StackPanel bannerStack = new StackPanel();
            bannerStack.Children.Add(new TextBlock
            {
                Text = "下单大周期方向确认 · " + OrderConfirmationPolicy.FormatDirection(request.Direction),
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White
            });
            bannerStack.Children.Add(new TextBlock
            {
                Text = "请先确认 1 小时周期趋势，5 分钟操作不可违背 1 小时大周期方向",
                FontSize = 11.5,
                Foreground = Brushes.White,
                Opacity = 0.92,
                Margin = new Thickness(0, 3, 0, 0)
            });
            banner.Child = bannerStack;
            root.Children.Add(banner);

            StackPanel body = new StackPanel
            {
                Margin = new Thickness(16, 14, 16, 16)
            };

            // Order summary box
            Border infoBox = new Border
            {
                Background = InfoBoxBgBrush,
                BorderBrush = BorderBrushColor,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 14)
            };

            Grid infoGrid = new Grid();
            infoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
            infoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            int row = 0;
            AddInfoRow(infoGrid, row++, "账户", request.AccountName, TextPrimaryBrush);
            AddInfoRow(infoGrid, row++, "标的", request.InstrumentName, TextPrimaryBrush);
            AddInfoRow(infoGrid, row++, "操作", request.ActionLabel, TextPrimaryBrush);
            AddInfoRow(infoGrid, row++, "下单方向", OrderConfirmationPolicy.FormatDirection(request.Direction), accentBrush);
            if (request.Quantity > 0)
                AddInfoRow(infoGrid, row++, "数量", request.Quantity.ToString(), TextPrimaryBrush);
            AddInfoRow(infoGrid, row++, "当前持仓", OrderConfirmationPolicy.FormatPosition(request.NetPosition), TextPrimaryBrush);

            infoBox.Child = infoGrid;
            body.Children.Add(infoBox);

            // Step 1: 1H trend selection
            body.Children.Add(new TextBlock
            {
                Text = "1. 请选择当前 1 小时周期趋势（必选）：",
                FontSize = 12.5,
                FontWeight = FontWeights.Bold,
                Foreground = TextPrimaryBrush,
                Margin = new Thickness(0, 0, 0, 8)
            });

            trendUpRadio = CreateRadioOptionCard(
                body,
                "HourlyTrendGroup",
                "上涨趋势",
                "仅允许买入（Buy），禁止卖出（Sell）",
                OnHourlyTrendChanged);

            trendDownRadio = CreateRadioOptionCard(
                body,
                "HourlyTrendGroup",
                "下跌趋势",
                "仅允许卖出（Sell），禁止买入（Buy）",
                OnHourlyTrendChanged);

            trendRangeRadio = CreateRadioOptionCard(
                body,
                "HourlyTrendGroup",
                "震荡行情",
                "需进一步确认 5 分钟周期震荡区间的摸顶下跌 / 摸底上涨信号",
                OnHourlyTrendChanged);

            // Step 2: 5M range signal selection (only visible when 1H trend == Range)
            rangeSignalPanel = new StackPanel
            {
                Visibility = Visibility.Collapsed,
                Margin = new Thickness(0, 6, 0, 0)
            };

            rangeSignalPanel.Children.Add(new TextBlock
            {
                Text = "2. 1 小时周期为震荡，请确认当前 5 分钟周期信号（必选）：",
                FontSize = 12.5,
                FontWeight = FontWeights.Bold,
                Foreground = TextPrimaryBrush,
                Margin = new Thickness(0, 0, 0, 8)
            });

            rangeTopBearishRadio = CreateRadioOptionCard(
                rangeSignalPanel,
                "Range5MSignalGroup",
                "震荡区间顶部摸顶后，出现下跌信号",
                "仅允许卖出（Sell），禁止买入（Buy）",
                OnRangeSignalChanged);

            rangeBottomBullishRadio = CreateRadioOptionCard(
                rangeSignalPanel,
                "Range5MSignalGroup",
                "震荡区间底部摸底后，出现上涨信号",
                "仅允许买入（Buy），禁止卖出（Sell）",
                OnRangeSignalChanged);

            rangeNoSignalRadio = CreateRadioOptionCard(
                rangeSignalPanel,
                "Range5MSignalGroup",
                "无明确顶底反转信号 / 处于区间中部",
                "不允许操作",
                OnRangeSignalChanged);

            body.Children.Add(rangeSignalPanel);

            // Decision feedback banner
            feedbackBorder = new Border
            {
                Background = FeedbackNeutralBgBrush,
                BorderBrush = FeedbackNeutralBorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 6, 0, 4)
            };
            feedbackText = new TextBlock
            {
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = FeedbackNeutralTextBrush,
                TextWrapping = TextWrapping.Wrap
            };
            feedbackBorder.Child = feedbackText;
            body.Children.Add(feedbackBorder);

            // Action buttons row
            StackPanel buttonRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };

            Button cancelButton = new Button
            {
                Content = "取消操作",
                Width = 104,
                Height = 32,
                IsCancel = true,
                Background = CancelButtonBgBrush,
                Foreground = TextPrimaryBrush,
                BorderBrush = BorderBrushColor,
                BorderThickness = new Thickness(1),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand,
                Margin = new Thickness(0, 0, 10, 0)
            };
            cancelButton.Click += OnCancelClick;

            confirmButton = new Button
            {
                Content = "确认执行",
                Width = 114,
                Height = 32,
                IsEnabled = false,
                Background = accentBrush,
                Foreground = Brushes.White,
                BorderBrush = accentBrush,
                BorderThickness = new Thickness(1),
                FontSize = 12.5,
                FontWeight = FontWeights.Bold,
                Cursor = Cursors.Hand
            };
            confirmButton.Click += OnConfirmClick;

            buttonRow.Children.Add(cancelButton);
            buttonRow.Children.Add(confirmButton);
            body.Children.Add(buttonRow);

            root.Children.Add(body);
            Content = root;
        }

        private static RadioButton CreateRadioOptionCard(
            Panel parent,
            string groupName,
            string title,
            string subtitle,
            RoutedEventHandler checkedHandler)
        {
            Border card = new Border
            {
                Background = WindowBgBrush,
                BorderBrush = BorderBrushColor,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 8)
            };

            StackPanel labelStack = new StackPanel();
            labelStack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                TextWrapping = TextWrapping.Wrap
            });
            if (!string.IsNullOrEmpty(subtitle))
            {
                labelStack.Children.Add(new TextBlock
                {
                    Text = subtitle,
                    FontSize = 11.5,
                    Foreground = TextMutedBrush,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }

            RadioButton rb = new RadioButton
            {
                GroupName = groupName,
                Content = labelStack,
                VerticalContentAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand
            };
            rb.Checked += checkedHandler;

            card.Child = rb;
            parent.Children.Add(card);
            return rb;
        }

        private static void AddInfoRow(Grid grid, int rowIndex, string label, string value, Brush valueBrush)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            TextBlock labelBlock = new TextBlock
            {
                Text = label + "：",
                FontSize = 12,
                Foreground = TextMutedBrush,
                Margin = new Thickness(0, 2, 6, 2)
            };
            Grid.SetRow(labelBlock, rowIndex);
            Grid.SetColumn(labelBlock, 0);
            grid.Children.Add(labelBlock);

            TextBlock valueBlock = new TextBlock
            {
                Text = value ?? "-",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = valueBrush ?? TextPrimaryBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 2)
            };
            Grid.SetRow(valueBlock, rowIndex);
            Grid.SetColumn(valueBlock, 1);
            grid.Children.Add(valueBlock);
        }

        private HigherTimeframeTrend GetSelectedHourlyTrend()
        {
            if (trendUpRadio != null && trendUpRadio.IsChecked == true)
                return HigherTimeframeTrend.Up;
            if (trendDownRadio != null && trendDownRadio.IsChecked == true)
                return HigherTimeframeTrend.Down;
            if (trendRangeRadio != null && trendRangeRadio.IsChecked == true)
                return HigherTimeframeTrend.Range;
            return HigherTimeframeTrend.Unselected;
        }

        private RangeFiveMinuteSignal GetSelectedRangeSignal()
        {
            if (rangeTopBearishRadio != null && rangeTopBearishRadio.IsChecked == true)
                return RangeFiveMinuteSignal.TopBearish;
            if (rangeBottomBullishRadio != null && rangeBottomBullishRadio.IsChecked == true)
                return RangeFiveMinuteSignal.BottomBullish;
            if (rangeNoSignalRadio != null && rangeNoSignalRadio.IsChecked == true)
                return RangeFiveMinuteSignal.NoSignal;
            return RangeFiveMinuteSignal.Unselected;
        }

        private void ClearRangeSignalSelection()
        {
            if (rangeTopBearishRadio != null) rangeTopBearishRadio.IsChecked = false;
            if (rangeBottomBullishRadio != null) rangeBottomBullishRadio.IsChecked = false;
            if (rangeNoSignalRadio != null) rangeNoSignalRadio.IsChecked = false;
        }

        private void OnHourlyTrendChanged(object sender, RoutedEventArgs e)
        {
            HigherTimeframeTrend trend = GetSelectedHourlyTrend();
            if (trend == HigherTimeframeTrend.Range)
            {
                rangeSignalPanel.Visibility = Visibility.Visible;
            }
            else
            {
                rangeSignalPanel.Visibility = Visibility.Collapsed;
                ClearRangeSignalSelection();
            }

            EvaluateAndRefreshUi();
        }

        private void OnRangeSignalChanged(object sender, RoutedEventArgs e)
        {
            EvaluateAndRefreshUi();
        }

        private void EvaluateAndRefreshUi()
        {
            OrderConfirmationDecision decision = OrderConfirmationPolicy.EvaluateTrendConfirmation(
                request.Direction,
                GetSelectedHourlyTrend(),
                GetSelectedRangeSignal());

            Decision = decision;
            feedbackText.Text = decision.Message;

            if (decision.IsAllowed)
            {
                feedbackBorder.Background = FeedbackAllowBgBrush;
                feedbackBorder.BorderBrush = FeedbackAllowBorderBrush;
                feedbackText.Foreground = FeedbackAllowTextBrush;
            }
            else if (decision.IsBlockedByRule)
            {
                feedbackBorder.Background = FeedbackBlockBgBrush;
                feedbackBorder.BorderBrush = FeedbackBlockBorderBrush;
                feedbackText.Foreground = FeedbackBlockTextBrush;
            }
            else
            {
                feedbackBorder.Background = FeedbackNeutralBgBrush;
                feedbackBorder.BorderBrush = FeedbackNeutralBorderBrush;
                feedbackText.Foreground = FeedbackNeutralTextBrush;
            }

            confirmButton.IsEnabled = decision.IsAllowed;
            confirmButton.Opacity = decision.IsAllowed ? 1.0 : 0.4;
        }

        private void OnConfirmClick(object sender, RoutedEventArgs e)
        {
            OrderConfirmationDecision decision = OrderConfirmationPolicy.EvaluateTrendConfirmation(
                request.Direction,
                GetSelectedHourlyTrend(),
                GetSelectedRangeSignal());

            Decision = decision;
            if (!decision.IsAllowed)
            {
                EvaluateAndRefreshUi();
                return;
            }

            Confirmed = true;
            DialogResult = true;
            Close();
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            Confirmed = false;
            DialogResult = false;
            Close();
        }
    }
}
