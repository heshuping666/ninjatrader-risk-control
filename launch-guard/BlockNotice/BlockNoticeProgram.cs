using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using NinjaTraderLaunchGuard.Core;

namespace NinjaTraderLaunchGuard.BlockNotice
{
    internal sealed class BlockNoticeForm : Form
    {
        private readonly GuardConfig _config;
        private readonly TrustedClock _clock;
        private readonly Label _titleLabel;
        private readonly Label _windowLabel;
        private readonly Label _timeLabel;
        private readonly Label _countdownLabel;
        private readonly Label _hintLabel;
        private readonly Panel _accentBar;
        private readonly Button _okButton;
        private readonly System.Windows.Forms.Timer _refreshTimer;

        public BlockNoticeForm(GuardConfig config, TrustedClock clock)
        {
            _config = config;
            _clock = clock;

            Text = "NinjaTrader 启动拦截 - 个人风控守护";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            ShowInTaskbar = true;
            ClientSize = new Size(460, 265);
            BackColor = Color.FromArgb(24, 28, 36);
            ForeColor = Color.FromArgb(236, 240, 248);
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular);

            _accentBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 6,
                BackColor = Color.FromArgb(220, 68, 68)
            };

            _titleLabel = new Label
            {
                AutoSize = false,
                Location = new Point(24, 24),
                Size = new Size(412, 34),
                Font = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold),
                ForeColor = Color.FromArgb(255, 118, 118),
                Text = "禁止打开 NinjaTrader"
            };

            _windowLabel = new Label
            {
                AutoSize = false,
                Location = new Point(24, 66),
                Size = new Size(412, 24),
                Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Regular),
                ForeColor = Color.FromArgb(215, 222, 235)
            };

            _timeLabel = new Label
            {
                AutoSize = false,
                Location = new Point(24, 96),
                Size = new Size(412, 24),
                Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular),
                ForeColor = Color.FromArgb(165, 178, 198)
            };

            _countdownLabel = new Label
            {
                AutoSize = false,
                Location = new Point(24, 132),
                Size = new Size(412, 36),
                Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold),
                ForeColor = Color.FromArgb(255, 206, 86)
            };

            _hintLabel = new Label
            {
                AutoSize = false,
                Location = new Point(24, 174),
                Size = new Size(412, 36),
                Font = new Font("Microsoft YaHei UI", 8.8f, FontStyle.Regular),
                ForeColor = Color.FromArgb(148, 160, 180),
                Text = "系统已启用 NTP 校时与后台守护，请耐心等待至解锁时间后再看盘交易。"
            };

            _okButton = new Button
            {
                Text = "我知道了",
                DialogResult = DialogResult.OK,
                Location = new Point(328, 216),
                Size = new Size(108, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(52, 62, 82),
                ForeColor = Color.White,
                Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold)
            };
            _okButton.FlatAppearance.BorderColor = Color.FromArgb(88, 102, 130);
            _okButton.Click += delegate { Close(); };

            AcceptButton = _okButton;
            CancelButton = _okButton;

            Controls.Add(_accentBar);
            Controls.Add(_titleLabel);
            Controls.Add(_windowLabel);
            Controls.Add(_timeLabel);
            Controls.Add(_countdownLabel);
            Controls.Add(_hintLabel);
            Controls.Add(_okButton);

            UpdateDisplay();

            _refreshTimer = new System.Windows.Forms.Timer();
            _refreshTimer.Interval = 1000;
            _refreshTimer.Tick += delegate { UpdateDisplay(); };
            _refreshTimer.Start();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_refreshTimer != null)
            {
                _refreshTimer.Stop();
                _refreshTimer.Dispose();
            }
            base.OnFormClosed(e);
        }

        private void UpdateDisplay()
        {
            TrustedTimeSnapshot snapshot = _clock.GetCurrentTime(_config.NtpRefreshMinutes);
            LaunchGuardDecision decision = LaunchGuardSchedule.Evaluate(snapshot.UtcNow, _config);

            string sourceLabel = snapshot.IsNtpVerified ? "NTP 网络校准" : "本地单调时钟";
            _windowLabel.Text = string.Format(
                "禁止打开时段：每日北京时间 {0} - {1}",
                decision.BlockStartLabel,
                decision.UnlockLabel);
            _timeLabel.Text = string.Format(
                "当前北京时间：{0}（{1}）",
                decision.CurrentBeijingTime.ToString("yyyy-MM-dd HH:mm:ss"),
                sourceLabel);

            if (decision.IsBlocked)
            {
                _accentBar.BackColor = Color.FromArgb(220, 68, 68);
                _titleLabel.ForeColor = Color.FromArgb(255, 118, 118);
                _titleLabel.Text = "当前禁止打开 NinjaTrader";
                _countdownLabel.ForeColor = Color.FromArgb(255, 206, 86);
                _countdownLabel.Text = string.Format(
                    "距离 {0} 解锁还剩：{1}",
                    decision.UnlockLabel,
                    GuardConfig.FormatDurationChinese(decision.SecondsUntilUnlock));
            }
            else
            {
                _accentBar.BackColor = Color.FromArgb(46, 190, 110);
                _titleLabel.ForeColor = Color.FromArgb(92, 232, 152);
                _titleLabel.Text = "已到达解锁时间";
                _countdownLabel.ForeColor = Color.FromArgb(92, 232, 152);
                _countdownLabel.Text = "后台服务正在解除拦截，请 3 秒后重新打开 NinjaTrader";
                _hintLabel.Text = "如果 3 秒后仍弹出本窗口，请检查 NinjaTraderLaunchGuard 服务是否正在运行。";
            }
        }
    }

    internal static class BlockNoticeProgram
    {
        [STAThread]
        private static int Main(string[] args)
        {
            bool createdNew;
            using (Mutex mutex = new Mutex(true, @"Local\NinjaTraderLaunchGuard_BlockNoticeUi", out createdNew))
            {
                if (!createdNew)
                    return 0;

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                string installDir = ResolveInstallDir();
                string configPath = Path.Combine(installDir, GuardConfig.DefaultConfigFileName);
                GuardConfig config = GuardConfig.LoadOrCreate(configPath, false);

                // Use only the top 2 fast NTP servers with a short timeout so UI startup stays snappy even offline.
                int uiNtpTimeout = Math.Min(config.NtpTimeoutMs, 600);
                System.Collections.Generic.List<string> fastServers = new System.Collections.Generic.List<string>();
                for (int i = 0; i < config.NtpServers.Count && i < 2; i++)
                    fastServers.Add(config.NtpServers[i]);
                TrustedClock clock = new TrustedClock(fastServers, uiNtpTimeout, null);

                using (BlockNoticeForm form = new BlockNoticeForm(config, clock))
                {
                    Application.Run(form);
                }
            }

            return 0;
        }

        private static string ResolveInstallDir()
        {
            try
            {
                string exeDir = AppDomain.CurrentDomain.BaseDirectory;
                if (!string.IsNullOrEmpty(exeDir))
                {
                    string candidate = Path.Combine(exeDir, GuardConfig.DefaultConfigFileName);
                    if (File.Exists(candidate))
                        return exeDir.TrimEnd('\\');
                }
            }
            catch
            {
            }

            return GuardConfig.DefaultInstallDir;
        }
    }
}
