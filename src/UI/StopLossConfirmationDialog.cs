using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NinjaTraderRiskControl.Core;

namespace NinjaTraderRiskControl.UI
{
    /// <summary>
    /// Modal WPF confirmation dialog shown starting from the 2nd adjustment of an ATM stop-loss line.
    /// Enforces a single trend-structure condition:
    /// - Long: higher high formed -> move stop to the new low.
    /// - Short: lower low formed -> move stop to the most recent high.
    /// </summary>
    public sealed class StopLossConfirmationDialog : Window
    {
        private static readonly Brush WindowBgBrush = CreateFrozenBrush(255, 255, 255);
        private static readonly Brush InfoBoxBgBrush = CreateFrozenBrush(244, 245, 247);
        private static readonly Brush BorderBrushColor = CreateFrozenBrush(196, 200, 206);
        private static readonly Brush TextPrimaryBrush = CreateFrozenBrush(24, 26, 30);
        private static readonly Brush TextMutedBrush = CreateFrozenBrush(96, 102, 112);
        private static readonly Brush AccentBrush = CreateFrozenBrush(196, 112, 16);
        private static readonly Brush ProfitBrush = CreateFrozenBrush(18, 112, 56);
        private static readonly Brush WarningBrush = CreateFrozenBrush(192, 54, 48);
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

        private readonly StopLossAdjustmentRequest request;

        private RadioButton trendStructureRadio;
        private RadioButton noneSatisfiedRadio;

        private Border feedbackBorder;
        private TextBlock feedbackText;
        private Button confirmButton;

        public bool Confirmed { get; private set; }
        public StopLossAdjustmentDecision Decision { get; private set; }

        public StopLossConfirmationDialog(StopLossAdjustmentRequest request)
        {
            if (request == null)
                throw new ArgumentNullException("request");

            this.request = request;

            Title = string.Format("风控止损确认 - 第 {0} 次调整", request.AdjustmentNumber);
            Width = 520;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Background = WindowBgBrush;

            BuildUi();
            EvaluateAndRefreshUi();
        }

        public static bool ShowConfirmation(
            Window owner,
            StopLossAdjustmentRequest request,
            out StopLossAdjustmentDecision decision)
        {
            decision = null;
            if (request == null)
                return true;

            StopLossConfirmationDialog dialog = new StopLossConfirmationDialog(request);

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

        private void BuildUi()
        {
            StackPanel root = new StackPanel
            {
                Background = WindowBgBrush
            };

            // Colored top banner
            Border banner = new Border
            {
                Background = AccentBrush,
                Padding = new Thickness(16, 12, 16, 12)
            };
            StackPanel bannerStack = new StackPanel();
            bannerStack.Children.Add(new TextBlock
            {
                Text = string.Format("止损调整风控确认 · 第 {0} 次调整", request.AdjustmentNumber),
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White
            });
            bannerStack.Children.Add(new TextBlock
            {
                Text = "防止过早逼近止损被扫出场：仅在满足以下唯一趋势结构条件时，才允许移动止损线",
                FontSize = 11.5,
                Foreground = Brushes.White,
                Opacity = 0.94,
                Margin = new Thickness(0, 3, 0, 0)
            });
            banner.Child = bannerStack;
            root.Children.Add(banner);

            StackPanel body = new StackPanel
            {
                Margin = new Thickness(16, 14, 16, 16)
            };

            // Summary info box
            Border infoBox = new Border
            {
                Background = InfoBoxBgBrush,
                BorderBrush = BorderBrushColor,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 14)
            };

            Grid infoGrid = new Grid();
            infoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
            infoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            int row = 0;
            AddInfoRow(infoGrid, row++, "账户 / 标的", request.AccountName + "  |  " + request.InstrumentName, TextPrimaryBrush);
            AddInfoRow(infoGrid, row++, "当前持仓", OrderConfirmationPolicy.FormatPosition(request.NetPosition), TextPrimaryBrush);

            if (request.EntryPrice > 0.0)
            {
                string entrySummary = StopLossAdjustmentPolicy.FormatPrice(request.EntryPrice, request.TickSize);
                if (request.InitialStopPrice > 0.0)
                {
                    entrySummary += "  |  初始止损(1R): " + StopLossAdjustmentPolicy.FormatPrice(request.InitialStopPrice, request.TickSize);
                }
                AddInfoRow(infoGrid, row++, "入场均价", entrySummary, TextPrimaryBrush);
            }

            string stopChangeText = string.Format(
                "{0}  →  {1}  ({2})",
                StopLossAdjustmentPolicy.FormatPrice(request.CurrentStopPrice, request.TickSize),
                StopLossAdjustmentPolicy.FormatPrice(request.TargetStopPrice, request.TickSize),
                StopLossAdjustmentPolicy.FormatMoveDirection(request.MoveDirection));
            Brush stopChangeBrush = request.MoveDirection == StopLossMoveDirection.WidenTowardLoss
                ? WarningBrush
                : TextPrimaryBrush;
            AddInfoRow(infoGrid, row++, "止损变动", stopChangeText, stopChangeBrush);

            if (request.HasValidFloatingR)
            {
                string rStatus = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}  （当前价 {1}）",
                    StopLossAdjustmentPolicy.FormatR(request.FloatingR),
                    StopLossAdjustmentPolicy.FormatPrice(request.CurrentMarketPrice, request.TickSize));
                Brush rBrush = request.FloatingR > 0.0
                    ? ProfitBrush
                    : (request.FloatingR < 0.0 ? WarningBrush : TextPrimaryBrush);
                AddInfoRow(infoGrid, row++, "当前浮盈", rStatus, rBrush);
            }
            else if (request.CurrentMarketPrice > 0.0)
            {
                AddInfoRow(
                    infoGrid,
                    row++,
                    "当前价格",
                    StopLossAdjustmentPolicy.FormatPrice(request.CurrentMarketPrice, request.TickSize),
                    TextPrimaryBrush);
            }

            infoBox.Child = infoGrid;
            body.Children.Add(infoBox);

            // Condition choices (single allowed condition only)
            body.Children.Add(new TextBlock
            {
                Text = "请确认本次移动止损是否满足唯一允许条件：",
                FontSize = 12.5,
                FontWeight = FontWeights.Bold,
                Foreground = TextPrimaryBrush,
                Margin = new Thickness(0, 0, 0, 8)
            });

            string conditionTitle;
            string conditionSubtitle;
            if (request.NetPosition > 0)
            {
                conditionTitle = "已满足：趋势已形成更高的高点（HH），将止损移至新的低点";
                conditionSubtitle = "当前为多单：确认趋势已创出更高的高点，本次仅将止损移至对应的新低点位置";
            }
            else if (request.NetPosition < 0)
            {
                conditionTitle = "已满足：趋势已形成更低的低点（LL），将止损移至最近的高点";
                conditionSubtitle = "当前为空单：确认趋势已创出更低的低点，本次仅将止损移至对应的最近一个高点位置";
            }
            else
            {
                conditionTitle = "已满足：趋势已形成更高高点 / 更低低点，将止损移至新低点 / 最近高点";
                conditionSubtitle = "做多须已形成更高的高点并移至新低点；做空须已形成更低的低点并移至最近高点";
            }

            trendStructureRadio = CreateRadioOptionCard(
                body,
                "StopLossReasonGroup",
                conditionTitle,
                conditionSubtitle,
                OnReasonSelectionChanged);

            noneSatisfiedRadio = CreateRadioOptionCard(
                body,
                "StopLossReasonGroup",
                "未满足上述条件（禁止调整）",
                "不要因为担心回撤而过早逼近止损损失利润，点击取消后止损线将自动退回原位",
                OnReasonSelectionChanged);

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
                Content = "取消调整",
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
                Content = "确认修改止损",
                Width = 124,
                Height = 32,
                IsEnabled = false,
                Background = AccentBrush,
                Foreground = Brushes.White,
                BorderBrush = AccentBrush,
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

        private StopLossAdjustmentReason GetSelectedReason()
        {
            if (trendStructureRadio != null && trendStructureRadio.IsChecked == true)
                return StopLossAdjustmentReason.TrendStructureConfirmed;
            if (noneSatisfiedRadio != null && noneSatisfiedRadio.IsChecked == true)
                return StopLossAdjustmentReason.NoneSatisfied;
            return StopLossAdjustmentReason.Unselected;
        }

        private void OnReasonSelectionChanged(object sender, RoutedEventArgs e)
        {
            EvaluateAndRefreshUi();
        }

        private void EvaluateAndRefreshUi()
        {
            StopLossAdjustmentDecision decision = StopLossAdjustmentPolicy.Evaluate(
                request,
                GetSelectedReason());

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
            StopLossAdjustmentDecision decision = StopLossAdjustmentPolicy.Evaluate(
                request,
                GetSelectedReason());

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
