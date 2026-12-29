using System;
using System.IO;
using NinjaTraderLaunchGuard.Core;

namespace NinjaTraderLaunchGuard.Tests
{
    internal static class LaunchGuardTests
    {
        private static int _passed;
        private static int _failed;

        private static int Main()
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;

            RunTest("DefaultWindow_AllowsEarlyMorningUsSession", TestDefaultWindowAllowsUsSession);
            RunTest("DefaultWindow_BlocksExactStart0600", TestDefaultWindowBlocksAt0600);
            RunTest("DefaultWindow_BlocksMidMorningWithExactCountdown", TestDefaultWindowBlocksMidMorning);
            RunTest("DefaultWindow_BlocksAt142959AndUnlocksAt143000", TestDefaultWindowBoundary1430);
            RunTest("DefaultWindow_AllowsEveningAndMidnight", TestDefaultWindowAllowsEvening);
            RunTest("OvernightWrapAroundWindow_2300To1430", TestOvernightWrapAroundWindow);
            RunTest("DisabledConfig_AlwaysAllows", TestDisabledConfigAlwaysAllows);
            RunTest("TrustedClock_IgnoresManualForwardClockTamper", TestTrustedClockIgnoresManualClockTamper);
            RunTest("TrustedClock_OfflineMonotonicBlocksClockJump", TestTrustedClockOfflineBlocksClockJump);
            RunTest("GuardConfig_SaveAndReloadRoundTrip", TestGuardConfigRoundTrip);

            Console.WriteLine();
            Console.WriteLine(string.Format("LaunchGuardTests complete: {0} passed, {1} failed.", _passed, _failed));
            return _failed == 0 ? 0 : 1;
        }

        private static void RunTest(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name + " -> " + ex.Message);
            }
        }

        private static DateTime BeijingToUtc(int year, int month, int day, int hour, int minute, int second)
        {
            // Beijing Time is permanently UTC+8 (no DST).
            return new DateTime(year, month, day, hour, minute, second, DateTimeKind.Utc).AddHours(-8);
        }

        private static void TestDefaultWindowAllowsUsSession()
        {
            GuardConfig cfg = GuardConfig.CreateDefault(); // 06:00 - 14:30 BJT

            LaunchGuardDecision d1 = LaunchGuardSchedule.Evaluate(BeijingToUtc(2026, 12, 23, 0, 30, 0), cfg);
            AssertFalse(d1.IsBlocked, "00:30 BJT (US session) must be allowed.");

            LaunchGuardDecision d2 = LaunchGuardSchedule.Evaluate(BeijingToUtc(2026, 12, 23, 5, 59, 59), cfg);
            AssertFalse(d2.IsBlocked, "05:59:59 BJT must be allowed.");
        }

        private static void TestDefaultWindowBlocksAt0600()
        {
            GuardConfig cfg = GuardConfig.CreateDefault();
            LaunchGuardDecision decision = LaunchGuardSchedule.Evaluate(BeijingToUtc(2026, 12, 23, 6, 0, 0), cfg);
            AssertTrue(decision.IsBlocked, "06:00:00 BJT must be blocked.");
            AssertEqual(8 * 3600 + 30 * 60, decision.SecondsUntilUnlock, "Countdown from 06:00 to 14:30 should be 8h30m.");
        }

        private static void TestDefaultWindowBlocksMidMorning()
        {
            GuardConfig cfg = GuardConfig.CreateDefault();
            LaunchGuardDecision decision = LaunchGuardSchedule.Evaluate(BeijingToUtc(2026, 12, 23, 10, 30, 0), cfg);
            AssertTrue(decision.IsBlocked, "10:30:00 BJT must be blocked.");
            AssertEqual(4 * 3600, decision.SecondsUntilUnlock, "Countdown from 10:30 to 14:30 should be 4 hours.");
            AssertTrue(decision.NextUnlockBeijingTime.HasValue, "NextUnlockBeijingTime must be populated.");
            AssertEqual(14, decision.NextUnlockBeijingTime.Value.Hour, "Unlock hour must be 14.");
            AssertEqual(30, decision.NextUnlockBeijingTime.Value.Minute, "Unlock minute must be 30.");
        }

        private static void TestDefaultWindowBoundary1430()
        {
            GuardConfig cfg = GuardConfig.CreateDefault();

            LaunchGuardDecision before = LaunchGuardSchedule.Evaluate(BeijingToUtc(2026, 12, 23, 14, 29, 59), cfg);
            AssertTrue(before.IsBlocked, "14:29:59 BJT must still be blocked.");
            AssertEqual(1, before.SecondsUntilUnlock, "14:29:59 BJT should have 1s remaining.");

            LaunchGuardDecision exact = LaunchGuardSchedule.Evaluate(BeijingToUtc(2026, 12, 23, 14, 30, 0), cfg);
            AssertFalse(exact.IsBlocked, "14:30:00 BJT must be unlocked.");
            AssertEqual(0, exact.SecondsUntilUnlock, "Unlocked countdown should be 0.");
        }

        private static void TestDefaultWindowAllowsEvening()
        {
            GuardConfig cfg = GuardConfig.CreateDefault();

            LaunchGuardDecision evening = LaunchGuardSchedule.Evaluate(BeijingToUtc(2026, 12, 23, 21, 30, 0), cfg);
            AssertFalse(evening.IsBlocked, "21:30 BJT (US open) must be allowed.");

            LaunchGuardDecision midnight = LaunchGuardSchedule.Evaluate(BeijingToUtc(2026, 12, 24, 0, 0, 0), cfg);
            AssertFalse(midnight.IsBlocked, "00:00 BJT must be allowed.");
        }

        private static void TestOvernightWrapAroundWindow()
        {
            GuardConfig cfg = GuardConfig.CreateDefault();
            cfg.BlockStartBeijingTime = "23:00";
            cfg.UnlockBeijingTime = "14:30";

            LaunchGuardDecision beforeStart = LaunchGuardSchedule.Evaluate(BeijingToUtc(2026, 12, 23, 22, 59, 0), cfg);
            AssertFalse(beforeStart.IsBlocked, "22:59 should be allowed before 23:00 block start.");

            LaunchGuardDecision afterStart = LaunchGuardSchedule.Evaluate(BeijingToUtc(2026, 12, 23, 23, 30, 0), cfg);
            AssertTrue(afterStart.IsBlocked, "23:30 should be blocked in 23:00-14:30 window.");
            AssertEqual(15 * 3600, afterStart.SecondsUntilUnlock, "23:30 -> next day 14:30 is 15 hours.");
            AssertEqual(24, afterStart.NextUnlockBeijingTime.Value.Day, "Unlock date should roll over to next day.");

            LaunchGuardDecision afterMidnight = LaunchGuardSchedule.Evaluate(BeijingToUtc(2026, 12, 24, 2, 0, 0), cfg);
            AssertTrue(afterMidnight.IsBlocked, "02:00 should be blocked in 23:00-14:30 window.");
            AssertEqual(24, afterMidnight.NextUnlockBeijingTime.Value.Day, "Unlock date should be same day.");

            LaunchGuardDecision unlocked = LaunchGuardSchedule.Evaluate(BeijingToUtc(2026, 12, 24, 14, 30, 0), cfg);
            AssertFalse(unlocked.IsBlocked, "14:30 should unlock.");
        }

        private static void TestDisabledConfigAlwaysAllows()
        {
            GuardConfig cfg = GuardConfig.CreateDefault();
            cfg.Enabled = false;

            LaunchGuardDecision decision = LaunchGuardSchedule.Evaluate(BeijingToUtc(2026, 12, 23, 10, 0, 0), cfg);
            AssertFalse(decision.IsBlocked, "Disabled guard must not block.");
        }

        private static void TestTrustedClockIgnoresManualClockTamper()
        {
            DateTime fakeSystemUtc = BeijingToUtc(2026, 12, 23, 10, 0, 0);
            DateTime realNtpUtc = BeijingToUtc(2026, 12, 23, 10, 0, 0);
            long fakeTicks = 1000;
            const long freq = 1000; // 1000 ticks per second
            int ntpCalls = 0;

            TrustedClock clock = new TrustedClock(
                () => fakeSystemUtc,
                () => fakeTicks,
                freq,
                () =>
                {
                    ntpCalls++;
                    return realNtpUtc;
                },
                null);

            TrustedTimeSnapshot t1 = clock.GetCurrentTime(10);
            AssertTrue(t1.IsNtpVerified, "Initial sync must be NTP verified.");
            AssertEqual(1, ntpCalls, "Initial NTP sync should call NTP once.");

            // User manually jumps Windows clock forward +5 hours to 15:00 BJT after 20 real seconds!
            fakeTicks += 20 * freq;
            realNtpUtc = realNtpUtc.AddSeconds(20);
            fakeSystemUtc = fakeSystemUtc.AddHours(5);

            TrustedTimeSnapshot t2 = clock.GetCurrentTime(10);
            AssertTrue(t2.ClockJumpDetected, "Clock jump must be detected.");
            AssertEqual(2, ntpCalls, "Clock jump must trigger NTP re-verification.");
            AssertEqual(10, LaunchGuardSchedule.ConvertUtcToBeijing(t2.UtcNow).Hour, "Trusted clock must remain at real 10:00 BJT, not spoofed 15:00.");

            LaunchGuardDecision decision = LaunchGuardSchedule.Evaluate(t2.UtcNow, GuardConfig.CreateDefault());
            AssertTrue(decision.IsBlocked, "Spoofed 15:00 system clock must NOT bypass 14:30 block.");
        }

        private static void TestTrustedClockOfflineBlocksClockJump()
        {
            DateTime fakeSystemUtc = BeijingToUtc(2026, 12, 23, 10, 0, 0);
            long fakeTicks = 5000;
            const long freq = 1000;

            TrustedClock clock = new TrustedClock(
                () => fakeSystemUtc,
                () => fakeTicks,
                freq,
                () => (DateTime?)null, // Simulate completely offline machine
                null);

            TrustedTimeSnapshot t1 = clock.GetCurrentTime(10);
            AssertFalse(t1.IsNtpVerified, "Offline start should mark IsNtpVerified=false.");

            // After 30 real seconds, user changes Windows clock forward to 16:00 BJT while offline.
            fakeTicks += 30 * freq;
            fakeSystemUtc = fakeSystemUtc.AddHours(6);

            TrustedTimeSnapshot t2 = clock.GetCurrentTime(10);
            AssertTrue(t2.ClockJumpDetected, "Offline clock jump must still be detected.");
            DateTime bjt = LaunchGuardSchedule.ConvertUtcToBeijing(t2.UtcNow);
            AssertEqual(10, bjt.Hour, "Offline monotonic clock must refuse forward jump.");
            AssertEqual(0, bjt.Minute, "Offline monotonic clock should only advance by 30s.");
            AssertEqual(30, bjt.Second, "Offline monotonic clock should advance exactly 30s.");
        }

        private static void TestGuardConfigRoundTrip()
        {
            string tempPath = Path.Combine(Path.GetTempPath(), "nt_guard_test_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                GuardConfig cfg = GuardConfig.CreateDefault();
                cfg.BlockStartBeijingTime = "05:30";
                cfg.UnlockBeijingTime = "14:30";
                cfg.CheckIntervalMs = 2500;
                GuardConfig.Save(tempPath, cfg);

                GuardConfig reloaded = GuardConfig.LoadOrCreate(tempPath, false);
                AssertTrue(reloaded.Enabled, "Reloaded Enabled should be true.");
                AssertEqual("05:30", reloaded.BlockStartBeijingTime, "BlockStartBeijingTime mismatch.");
                AssertEqual("14:30", reloaded.UnlockBeijingTime, "UnlockBeijingTime mismatch.");
                AssertEqual(2500, reloaded.CheckIntervalMs, "CheckIntervalMs mismatch.");
                AssertTrue(reloaded.TargetExecutables.Count >= 1, "TargetExecutables should not be empty.");
            }
            finally
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
        }

        private static void AssertTrue(bool condition, string message)
        {
            if (!condition)
                throw new Exception(message);
        }

        private static void AssertFalse(bool condition, string message)
        {
            if (condition)
                throw new Exception(message);
        }

        private static void AssertEqual<T>(T expected, T actual, string message)
        {
            if (!object.Equals(expected, actual))
                throw new Exception(string.Format("{0} (expected={1}, actual={2})", message, expected, actual));
        }
    }
}
