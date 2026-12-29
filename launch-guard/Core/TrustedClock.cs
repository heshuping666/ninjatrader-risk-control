using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace NinjaTraderLaunchGuard.Core
{
    public sealed class TrustedTimeSnapshot
    {
        public DateTime UtcNow { get; set; }
        public bool IsNtpVerified { get; set; }
        public string Source { get; set; }
        public bool ClockJumpDetected { get; set; }
        public double SystemClockDriftSeconds { get; set; }
    }

    /// <summary>
    /// Provides a tamper-resistant UTC clock by anchoring NTP network time to the monotonic
    /// hardware performance counter (Stopwatch). Manual Windows system clock changes are ignored
    /// and trigger an immediate NTP re-verification.
    /// </summary>
    public sealed class TrustedClock
    {
        private readonly object _sync = new object();
        private readonly Func<DateTime> _getSystemUtc;
        private readonly Func<long> _getStopwatchTicks;
        private readonly long _stopwatchFrequency;
        private readonly Func<DateTime?> _queryNtpUtc;
        private readonly Action<string> _log;

        private bool _initialized;
        private bool _isNtpVerified;
        private string _source;
        private DateTime _anchorUtc;
        private long _anchorTicks;
        private long _lastNtpAttemptTicks;
        private long _lastNtpSuccessTicks;

        private const double ClockJumpThresholdSeconds = 30.0;
        private const double MinNtpRetryGapSeconds = 15.0;
        private const double OfflineNtpRetrySeconds = 60.0;

        public TrustedClock(
            IList<string> ntpServers,
            int ntpTimeoutMs,
            Action<string> log)
            : this(
                () => DateTime.UtcNow,
                () => Stopwatch.GetTimestamp(),
                Stopwatch.Frequency,
                () => QueryAnyNtpServer(ntpServers, ntpTimeoutMs, log),
                log)
        {
        }

        public TrustedClock(
            Func<DateTime> getSystemUtc,
            Func<long> getStopwatchTicks,
            long stopwatchFrequency,
            Func<DateTime?> queryNtpUtc,
            Action<string> log)
        {
            _getSystemUtc = getSystemUtc ?? (() => DateTime.UtcNow);
            _getStopwatchTicks = getStopwatchTicks ?? (() => Stopwatch.GetTimestamp());
            _stopwatchFrequency = stopwatchFrequency > 0 ? stopwatchFrequency : Stopwatch.Frequency;
            _queryNtpUtc = queryNtpUtc;
            _log = log;
            _source = "Uninitialized";
        }

        public TrustedTimeSnapshot GetCurrentTime(int ntpRefreshMinutes)
        {
            int refreshMinutes = ntpRefreshMinutes < 1 ? 1 : ntpRefreshMinutes;

            lock (_sync)
            {
                long nowTicks = _getStopwatchTicks();
                DateTime systemUtc = NormalizeUtc(_getSystemUtc());

                if (!_initialized)
                {
                    _initialized = true;
                    _lastNtpAttemptTicks = nowTicks;

                    DateTime? initialNtp = TryQueryNtp();
                    if (initialNtp.HasValue)
                    {
                        _anchorUtc = initialNtp.Value;
                        _anchorTicks = nowTicks;
                        _lastNtpSuccessTicks = nowTicks;
                        _isNtpVerified = true;
                        _source = "NTP";
                        Log("Initial NTP sync succeeded: UTC " + _anchorUtc.ToString("yyyy-MM-dd HH:mm:ss"));
                    }
                    else
                    {
                        _anchorUtc = systemUtc;
                        _anchorTicks = nowTicks;
                        _isNtpVerified = false;
                        _source = "LocalMonotonicFallback";
                        Log("Initial NTP sync failed; anchored to local clock with monotonic anti-jump guard.");
                    }

                    double initDrift = (systemUtc - _anchorUtc).TotalSeconds;
                    return new TrustedTimeSnapshot
                    {
                        UtcNow = _anchorUtc,
                        IsNtpVerified = _isNtpVerified,
                        Source = _source,
                        ClockJumpDetected = Math.Abs(initDrift) > ClockJumpThresholdSeconds,
                        SystemClockDriftSeconds = initDrift
                    };
                }

                double elapsedSinceAnchor = Math.Max(0.0, (nowTicks - _anchorTicks) / (double)_stopwatchFrequency);
                DateTime monotonicUtc = _anchorUtc.AddSeconds(elapsedSinceAnchor);
                double driftSeconds = (systemUtc - monotonicUtc).TotalSeconds;
                bool clockJumpDetected = Math.Abs(driftSeconds) > ClockJumpThresholdSeconds;

                double secondsSinceLastAttempt = Math.Max(0.0, (nowTicks - _lastNtpAttemptTicks) / (double)_stopwatchFrequency);
                double secondsSinceLastSuccess = Math.Max(0.0, (nowTicks - _lastNtpSuccessTicks) / (double)_stopwatchFrequency);

                bool periodicRefreshDue = _isNtpVerified
                    ? secondsSinceLastSuccess >= refreshMinutes * 60.0
                    : secondsSinceLastAttempt >= OfflineNtpRetrySeconds;

                bool jumpRefreshDue = clockJumpDetected && secondsSinceLastAttempt >= MinNtpRetryGapSeconds;

                if (periodicRefreshDue || jumpRefreshDue)
                {
                    if (clockJumpDetected)
                    {
                        Log(string.Format(
                            "System clock drift detected ({0:+0.0;-0.0;0.0}s vs monotonic anchor); verifying via NTP.",
                            driftSeconds));
                    }

                    _lastNtpAttemptTicks = nowTicks;
                    DateTime? refreshedNtp = TryQueryNtp();
                    if (refreshedNtp.HasValue)
                    {
                        _anchorUtc = refreshedNtp.Value;
                        _anchorTicks = nowTicks;
                        _lastNtpSuccessTicks = nowTicks;
                        _isNtpVerified = true;
                        _source = "NTP";
                        monotonicUtc = _anchorUtc;
                        driftSeconds = (systemUtc - monotonicUtc).TotalSeconds;
                        clockJumpDetected = Math.Abs(driftSeconds) > ClockJumpThresholdSeconds;
                    }
                    else if (clockJumpDetected)
                    {
                        Log("NTP unreachable during system clock jump; ignoring local clock change and holding monotonic anchor.");
                    }
                }

                return new TrustedTimeSnapshot
                {
                    UtcNow = monotonicUtc,
                    IsNtpVerified = _isNtpVerified,
                    Source = _source,
                    ClockJumpDetected = clockJumpDetected,
                    SystemClockDriftSeconds = driftSeconds
                };
            }
        }

        public static DateTime? QueryAnyNtpServer(IList<string> servers, int timeoutMs, Action<string> log)
        {
            if (servers == null || servers.Count == 0)
                return null;

            int effectiveTimeout = timeoutMs < 500 ? 500 : timeoutMs;
            for (int i = 0; i < servers.Count; i++)
            {
                string server = servers[i];
                if (string.IsNullOrWhiteSpace(server))
                    continue;

                DateTime? result = TryQuerySingleNtpServer(server.Trim(), effectiveTimeout);
                if (result.HasValue)
                    return result.Value;
            }

            if (log != null)
                log("All configured NTP servers timed out or failed.");

            return null;
        }

        public static DateTime? TryQuerySingleNtpServer(string host, int timeoutMs)
        {
            try
            {
                byte[] ntpData = new byte[48];
                ntpData[0] = 0x1B; // LI = 0, VN = 3, Mode = 3 (client)

                IPAddress[] addresses = Dns.GetHostAddresses(host);
                IPAddress targetIp = null;
                for (int i = 0; i < addresses.Length; i++)
                {
                    if (addresses[i].AddressFamily == AddressFamily.InterNetwork)
                    {
                        targetIp = addresses[i];
                        break;
                    }
                }
                if (targetIp == null && addresses.Length > 0)
                    targetIp = addresses[0];
                if (targetIp == null)
                    return null;

                IPEndPoint endpoint = new IPEndPoint(targetIp, 123);
                using (Socket socket = new Socket(targetIp.AddressFamily, SocketType.Dgram, ProtocolType.Udp))
                {
                    socket.SendTimeout = timeoutMs;
                    socket.ReceiveTimeout = timeoutMs;
                    socket.Connect(endpoint);
                    socket.Send(ntpData);
                    int received = socket.Receive(ntpData);
                    if (received < 48)
                        return null;
                }

                const byte serverReplyTimeOffset = 40;
                ulong intPart =
                    ((ulong)ntpData[serverReplyTimeOffset] << 24) |
                    ((ulong)ntpData[serverReplyTimeOffset + 1] << 16) |
                    ((ulong)ntpData[serverReplyTimeOffset + 2] << 8) |
                    ntpData[serverReplyTimeOffset + 3];

                ulong fractPart =
                    ((ulong)ntpData[serverReplyTimeOffset + 4] << 24) |
                    ((ulong)ntpData[serverReplyTimeOffset + 5] << 16) |
                    ((ulong)ntpData[serverReplyTimeOffset + 6] << 8) |
                    ntpData[serverReplyTimeOffset + 7];

                if (intPart == 0)
                    return null;

                ulong milliseconds = (intPart * 1000UL) + ((fractPart * 1000UL) / 0x100000000UL);
                DateTime utc = new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds((double)milliseconds);

                // Sanity check: year between 2020 and 2099
                if (utc.Year < 2020 || utc.Year > 2099)
                    return null;

                return utc;
            }
            catch
            {
                return null;
            }
        }

        private DateTime? TryQueryNtp()
        {
            if (_queryNtpUtc == null)
                return null;
            try
            {
                DateTime? raw = _queryNtpUtc();
                return raw.HasValue ? NormalizeUtc(raw.Value) : (DateTime?)null;
            }
            catch
            {
                return null;
            }
        }

        private static DateTime NormalizeUtc(DateTime value)
        {
            if (value.Kind == DateTimeKind.Utc)
                return value;
            if (value.Kind == DateTimeKind.Local)
                return value.ToUniversalTime();
            return DateTime.SpecifyKind(value, DateTimeKind.Utc);
        }

        private void Log(string message)
        {
            if (_log != null)
                _log("[TrustedClock] " + message);
        }
    }
}
