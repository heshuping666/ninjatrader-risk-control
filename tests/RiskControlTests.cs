using System;
using System.IO;
using NinjaTraderRiskControl.Core;
using NinjaTraderRiskControl.Rules;

namespace NinjaTraderRiskControl.Tests
{
    internal static class Program
    {
        private static int passed = 0;
        private static int failed = 0;

        private static void Main()
        {
            TestDefaultConfigIs30Minutes();
            TestConfigSaveLoadAndLegacyMigration();
            TestCooldownAppliesToNonSimulationAccountsFor30Minutes();
            TestSimulationAccountsAreExemptFromCooldownAndReversal();
            TestCooldownAllowsClosingExistingPosition();
            TestCooldownBlocksDirectReversal();
            TestCooldownPersistsAcrossReload();
            TestPreTradeGateCooldownPermissions();
            TestOrderConfirmationClassification();
            TestOrderConfirmationTrendAndRangeValidation();
            TestTradingSessionDstAndStandardTimeBoundaries();
            TestTradingSessionUsEuDstOffsetWeek();
            TestTradingSessionRuleAllowsClosingAndExemptsSim();
            TestPreTradeGateBlocksBeforeEuropeanOpen();
            TestMaxPositionSizeRuleEnforcesOneContract();
            TestPreTradeGateEnforcesMaxOneContract();
            TestStopLossFirstAdjustmentAllowedAndSecondIntercepted();
            TestStopLossAdjustmentRulesAndFloatingRValidation();
            TestStopLossAdjustmentTrackerDeduplicationAndBaseline();
            TestSimulatorAccountEnforcesAllRulesExceptCooldown();
            TestDailyLossLimitConfigAndEvaluation();
            TestDailyLossLimitRulePreTradePersistenceAndRollover();

            Console.WriteLine();
            Console.WriteLine("Summary: {0} passed, {1} failed", passed, failed);
            if (failed > 0)
                Environment.Exit(1);
        }

        private static void Assert(bool condition, string name)
        {
            if (condition)
            {
                passed++;
                Console.WriteLine("[PASS] " + name);
            }
            else
            {
                failed++;
                Console.WriteLine("[FAIL] " + name);
            }
        }

        private static void TestDefaultConfigIs30Minutes()
        {
            RiskConfig cfg = RiskConfig.CreateDefault();
            Assert(cfg.CooldownSeconds == 1800, "Default cooldown is 1800 seconds (30 minutes)");
            Assert(cfg.EnforceTradingSession, "Default EnforceTradingSession is true");
            Assert(cfg.SessionStartLondonTime == "07:00", "Default SessionStartLondonTime is 07:00");
            Assert(cfg.SessionEndEasternTime == "17:00", "Default SessionEndEasternTime is 17:00");
            Assert(cfg.MaxContracts == 1, "Default MaxContracts is 1");
            Assert(Math.Abs(cfg.MaxDailyLossUsd - 200.0) < 1e-6, "Default MaxDailyLossUsd is 200 USD");
        }

        private static void TestConfigSaveLoadAndLegacyMigration()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), "nt_risk_test_" + Guid.NewGuid().ToString("N") + ".json");
            string legacyFile = Path.Combine(Path.GetTempPath(), "nt_risk_legacy_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                RiskConfig original = RiskConfig.CreateDefault();
                original.CooldownSeconds = 1800;
                original.Save(tempFile);

                RiskConfig loaded = RiskConfig.LoadOrCreate(tempFile);
                Assert(loaded.CooldownSeconds == 1800, "Config save/load round-trip preserves CooldownSeconds");
                Assert(loaded.EnforceTradingSession && loaded.SessionStartLondonTime == "07:00" && loaded.SessionEndEasternTime == "17:00",
                    "Config save/load round-trip preserves trading session settings");

                File.WriteAllText(legacyFile, "{\"Enabled\": false, \"MaxContractsByInstrument\": {\"MNQ\": 1}}");
                RiskConfig migrated = RiskConfig.LoadOrCreate(legacyFile);
                Assert(migrated.CooldownSeconds == 1800, "Legacy config (even with Enabled=false) still enforces 1800s (30 minutes)");
                Assert(migrated.EnforceTradingSession && migrated.SessionStartLondonTime == "07:00" && migrated.SessionEndEasternTime == "17:00",
                    "Legacy config without session fields defaults to London 07:00 - Eastern 17:00");
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
                if (File.Exists(legacyFile)) File.Delete(legacyFile);
            }
        }

        private static void TestCooldownAppliesToNonSimulationAccountsFor30Minutes()
        {
            RiskConfig cfg = RiskConfig.CreateDefault();
            DateTime currentUtc = new DateTime(2026, 12, 4, 15, 0, 0, DateTimeKind.Utc);
            DailyActivityStore store = new DailyActivityStore(null);
            TradeCooldownRule rule = new TradeCooldownRule(store, delegate { return currentUtc; });

            string[] accounts = { "Live001", "Apex-01", "Topstep-01" };
            for (int i = 0; i < accounts.Length; i++)
            {
                string acc = accounts[i];
                DateTime exitTime = currentUtc;
                OrderSnapshot order = new OrderSnapshot("O_" + acc, "MNQ", "MNQ 12-26", 1, 1, true, false);

                // Before any exit: allowed
                Assert(rule.EvaluateOrder(new OrderEvaluationInput(acc, order, 0, false), cfg).Action == RiskRuleAction.Allow,
                    acc + ": allowed before any trade exit");

                // Record trade exit -> 30-minute cooldown starts
                store.RecordExitToFlat(acc, "MNQ", exitTime, cfg.CooldownSeconds);

                // 1 second later: blocked
                currentUtc = exitTime.AddSeconds(1);
                Assert(rule.EvaluateOrder(new OrderEvaluationInput(acc, order, 0, false), cfg).Action == RiskRuleAction.CancelOrder,
                    acc + ": blocked 1s after exit");

                // 29 min 59 sec later: still blocked
                currentUtc = exitTime.AddSeconds(1799);
                Assert(rule.EvaluateOrder(new OrderEvaluationInput(acc, order, 0, false), cfg).Action == RiskRuleAction.CancelOrder,
                    acc + ": blocked 29m59s after exit");

                // 30 min 00 sec later: cooldown expired -> allowed
                currentUtc = exitTime.AddSeconds(1800);
                Assert(rule.EvaluateOrder(new OrderEvaluationInput(acc, order, 0, false), cfg).Action == RiskRuleAction.Allow,
                    acc + ": allowed at 30m00s after exit");
            }
        }

        private static void TestSimulationAccountsAreExemptFromCooldownAndReversal()
        {
            RiskConfig cfg = RiskConfig.CreateDefault();
            DateTime exitUtc = new DateTime(2026, 12, 4, 15, 0, 0, DateTimeKind.Utc);
            DateTime duringCooldownUtc = exitUtc.AddMinutes(5);
            DailyActivityStore store = new DailyActivityStore(null);
            TradeCooldownRule rule = new TradeCooldownRule(store, delegate { return duringCooldownUtc; });

            string[] simAccounts = { "Sim101", "Playback101" };
            for (int i = 0; i < simAccounts.Length; i++)
            {
                string acc = simAccounts[i];
                store.RecordExitToFlat(acc, "MNQ", exitUtc, cfg.CooldownSeconds);

                OrderSnapshot newEntry = new OrderSnapshot("S1_" + acc, "MNQ", "MNQ 12-26", 1, 1, true, false);
                OrderSnapshot reverseOrder = new OrderSnapshot("S2_" + acc, "MNQ", "MNQ 12-26", -1, 2, true, false);

                Assert(rule.EvaluateOrder(new OrderEvaluationInput(acc, newEntry, 0, true), cfg).Action == RiskRuleAction.Allow,
                    acc + ": simulation account allowed to open new trade during cooldown");
                Assert(rule.EvaluateOrder(new OrderEvaluationInput(acc, reverseOrder, 1, true), cfg).Action == RiskRuleAction.Allow,
                    acc + ": simulation account allowed to submit direct reversal");

                string blockReason;
                bool blocked = PreTradeGateEvaluator.IsAccountBlockedForOpening(acc, cfg, store, duringCooldownUtc, true, out blockReason);
                Assert(!blocked && string.IsNullOrEmpty(blockReason),
                    acc + ": simulation account is never blocked for opening");

                PreTradePermissions perms = PreTradeGateEvaluator.Evaluate(acc, 1, 2, cfg, store, duringCooldownUtc, true);
                Assert(!perms.IsAccountBlockedForOpening && perms.CanBuy && perms.CanSell && perms.CanReverse,
                    acc + ": simulation account has unrestricted pre-trade Buy/Sell/Reverse permissions");
            }
        }

        private static void TestCooldownAllowsClosingExistingPosition()
        {
            RiskConfig cfg = RiskConfig.CreateDefault();
            DateTime currentUtc = new DateTime(2026, 12, 4, 15, 0, 0, DateTimeKind.Utc);
            DailyActivityStore store = new DailyActivityStore(null);
            store.RecordExitToFlat("Sim101", "MNQ", currentUtc, cfg.CooldownSeconds);

            currentUtc = currentUtc.AddMinutes(5);
            TradeCooldownRule rule = new TradeCooldownRule(store, delegate { return currentUtc; });

            OrderSnapshot closeLong = new OrderSnapshot("C1", "MGC", "MGC 12-26", -1, 1, true, false);
            OrderSnapshot addLong = new OrderSnapshot("C2", "MGC", "MGC 12-26", 1, 1, true, false);
            OrderSnapshot newEntry = new OrderSnapshot("C3", "MES", "MES 12-26", 1, 1, true, false);

            Assert(rule.EvaluateOrder(new OrderEvaluationInput("Sim101", closeLong, 1), cfg).Action == RiskRuleAction.Allow,
                "During 30m cooldown: closing existing long position is allowed");
            Assert(rule.EvaluateOrder(new OrderEvaluationInput("Sim101", addLong, 1), cfg).Action == RiskRuleAction.CancelOrder,
                "During 30m cooldown: adding to existing position is blocked");
            Assert(rule.EvaluateOrder(new OrderEvaluationInput("Sim101", newEntry, 0), cfg).Action == RiskRuleAction.CancelOrder,
                "During 30m cooldown: opening new position on another instrument is blocked");
        }

        private static void TestCooldownBlocksDirectReversal()
        {
            RiskConfig cfg = RiskConfig.CreateDefault();
            DateTime currentUtc = new DateTime(2026, 12, 4, 15, 0, 0, DateTimeKind.Utc);
            TradeCooldownRule rule = new TradeCooldownRule(new DailyActivityStore(null), delegate { return currentUtc; });

            OrderSnapshot reverseOrder = new OrderSnapshot("R1", "NQ", "NQ 12-26", -1, 2, true, false);
            OrderSnapshot closeOnlyOrder = new OrderSnapshot("R2", "NQ", "NQ 12-26", -1, 1, true, false);

            Assert(rule.EvaluateOrder(new OrderEvaluationInput("Sim101", reverseOrder, 1), cfg).Action == RiskRuleAction.CancelOrder,
                "Direct cross-zero reversal Sell 2 when Long 1 is blocked");
            Assert(rule.EvaluateOrder(new OrderEvaluationInput("Sim101", closeOnlyOrder, 1), cfg).Action == RiskRuleAction.Allow,
                "Normal close Sell 1 when Long 1 is allowed");
        }

        private static void TestCooldownPersistsAcrossReload()
        {
            string tempActivity = Path.Combine(Path.GetTempPath(), "nt_activity_test_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                DateTime exitUtc = new DateTime(2026, 12, 4, 15, 0, 0, DateTimeKind.Utc);
                DailyActivityStore store = new DailyActivityStore(tempActivity);
                store.RecordExitToFlat("LiveAccountA", "MNQ", exitUtc, 1800);

                DailyActivityStore reloaded = new DailyActivityStore(tempActivity);
                int remaining = reloaded.GetRemainingCooldownSeconds("LiveAccountA", exitUtc.AddMinutes(10));
                Assert(remaining == 1200, "Reloaded store retains 1200s (20m) remaining cooldown");
            }
            finally
            {
                if (File.Exists(tempActivity)) File.Delete(tempActivity);
            }
        }

        private static void TestPreTradeGateCooldownPermissions()
        {
            RiskConfig cfg = RiskConfig.CreateDefault();
            DateTime nowUtc = new DateTime(2026, 12, 4, 15, 0, 0, DateTimeKind.Utc);
            DailyActivityStore store = new DailyActivityStore(null);

            // 1. Before exit: Buy/Sell allowed, Reverse disabled
            PreTradePermissions p1 = PreTradeGateEvaluator.Evaluate("AnyAccount", 0, cfg, store, nowUtc);
            Assert(!p1.IsAccountBlockedForOpening && p1.CanBuy && p1.CanSell && !p1.CanReverse,
                "PreTrade before exit: Buy/Sell enabled, Reverse disabled");

            // 2. Active 30m cooldown when flat: Account blocked, Buy/Sell/Reverse disabled
            store.RecordExitToFlat("AnyAccount", "MNQ", nowUtc, cfg.CooldownSeconds);
            PreTradePermissions p2 = PreTradeGateEvaluator.Evaluate("AnyAccount", 0, cfg, store, nowUtc.AddMinutes(15));
            Assert(p2.IsAccountBlockedForOpening && !p2.CanBuy && !p2.CanSell && !p2.CanReverse,
                "PreTrade 15m into cooldown (flat): AccountBlockedForOpening=true, Buy/Sell/Reverse disabled");

            // 3. Active 30m cooldown when Long 1: Buy disabled, closing Sell enabled
            PreTradePermissions p3 = PreTradeGateEvaluator.Evaluate("AnyAccount", 1, cfg, store, nowUtc.AddMinutes(15));
            Assert(p3.IsAccountBlockedForOpening && !p3.CanBuy && p3.CanSell && !p3.CanReverse,
                "PreTrade 15m into cooldown (Long 1): Buy disabled, closing Sell enabled");

            // 4. After 30m: Account unblocked, Buy/Sell enabled again
            PreTradePermissions p4 = PreTradeGateEvaluator.Evaluate("AnyAccount", 0, cfg, store, nowUtc.AddMinutes(30));
            Assert(!p4.IsAccountBlockedForOpening && p4.CanBuy && p4.CanSell && !p4.CanReverse,
                "PreTrade after 30m: Account unblocked, Buy/Sell enabled");

            // 5. Short 1 during cooldown: Buy 1 allowed, Buy 2 blocked (prevents cross-zero reversal)
            PreTradePermissions p5 = PreTradeGateEvaluator.Evaluate("AnyAccount", -1, 1, cfg, store, nowUtc.AddMinutes(15));
            Assert(p5.CanBuy && !p5.CanSell && !p5.CanReverse,
                "PreTrade Short 1 with qty=1 during cooldown: Buy allowed, Sell/Reverse disabled");

            PreTradePermissions p6 = PreTradeGateEvaluator.Evaluate("AnyAccount", -1, 2, cfg, store, nowUtc.AddMinutes(15));
            Assert(!p6.CanBuy && !p6.CanSell && !p6.CanReverse,
                "PreTrade Short 1 with qty=2 during cooldown: Buy blocked to prevent cross-zero reversal");

            // 6. Long 1 even outside cooldown: Sell 2 blocked (reversal) and Buy 2 blocked (max 1 contract)
            PreTradePermissions p7 = PreTradeGateEvaluator.Evaluate("AnyAccount", 1, 2, cfg, store, nowUtc.AddMinutes(35));
            Assert(!p7.CanBuy && !p7.CanSell && !p7.CanReverse,
                "PreTrade Long 1 with qty=2 outside cooldown: Buy blocked by max 1 contract and Sell blocked by reversal");

            // 7. Long 2 during cooldown: Sell 2 allowed (exact close)
            PreTradePermissions p8 = PreTradeGateEvaluator.Evaluate("AnyAccount", 2, 2, cfg, store, nowUtc.AddMinutes(15));
            Assert(!p8.CanBuy && p8.CanSell && !p8.CanReverse,
                "PreTrade Long 2 with qty=2 during cooldown: Sell allowed for closing");
        }

        private static void TestOrderConfirmationClassification()
        {
            // Flat -> Buy or Sell is Entry
            Assert(OrderConfirmationPolicy.ClassifyDirectionalOrder(0, 1, 1) == OrderConfirmationKind.Entry,
                "OrderConfirmation: Flat + Buy => Entry");
            Assert(OrderConfirmationPolicy.ClassifyDirectionalOrder(0, -1, 1) == OrderConfirmationKind.Entry,
                "OrderConfirmation: Flat + Sell => Entry");

            // Long 2 -> Buy is Entry (adding), Sell 1 or 2 is Exit, Sell 3 is Entry (reversal)
            Assert(OrderConfirmationPolicy.ClassifyDirectionalOrder(2, 1, 1) == OrderConfirmationKind.Entry,
                "OrderConfirmation: Long 2 + Buy 1 => Entry (add)");
            Assert(OrderConfirmationPolicy.ClassifyDirectionalOrder(2, -1, 1) == OrderConfirmationKind.Exit,
                "OrderConfirmation: Long 2 + Sell 1 => Exit (partial close)");
            Assert(OrderConfirmationPolicy.ClassifyDirectionalOrder(2, -1, 2) == OrderConfirmationKind.Exit,
                "OrderConfirmation: Long 2 + Sell 2 => Exit (full close)");
            Assert(OrderConfirmationPolicy.ClassifyDirectionalOrder(2, -1, 3) == OrderConfirmationKind.Entry,
                "OrderConfirmation: Long 2 + Sell 3 => Entry (cross-zero reversal)");

            // Short 2 -> Sell is Entry (adding), Buy 1 or 2 is Exit, Buy 3 is Entry (reversal)
            Assert(OrderConfirmationPolicy.ClassifyDirectionalOrder(-2, -1, 1) == OrderConfirmationKind.Entry,
                "OrderConfirmation: Short 2 + Sell 1 => Entry (add)");
            Assert(OrderConfirmationPolicy.ClassifyDirectionalOrder(-2, 1, 1) == OrderConfirmationKind.Exit,
                "OrderConfirmation: Short 2 + Buy 1 => Exit (partial close)");
            Assert(OrderConfirmationPolicy.ClassifyDirectionalOrder(-2, 1, 2) == OrderConfirmationKind.Exit,
                "OrderConfirmation: Short 2 + Buy 2 => Exit (full close)");
            Assert(OrderConfirmationPolicy.ClassifyDirectionalOrder(-2, 1, 3) == OrderConfirmationKind.Entry,
                "OrderConfirmation: Short 2 + Buy 3 => Entry (cross-zero reversal)");

            // Explicit Entry / Exit
            Assert(OrderConfirmationPolicy.ClassifyExplicitEntry() == OrderConfirmationKind.Entry,
                "OrderConfirmation: Explicit Entry => Entry");
            Assert(OrderConfirmationPolicy.ClassifyExplicitExit() == OrderConfirmationKind.Exit,
                "OrderConfirmation: Explicit Exit => Exit");

            // Simulation exemption vs non-simulation enforcement (Entry only; Exit does not require 1H trend confirmation)
            Assert(OrderConfirmationPolicy.ShouldRequireConfirmation(false, OrderConfirmationKind.Entry),
                "OrderConfirmation: Non-sim Entry requires confirmation");
            Assert(!OrderConfirmationPolicy.ShouldRequireConfirmation(false, OrderConfirmationKind.Exit),
                "OrderConfirmation: Non-sim Exit does not require 1H trend confirmation");
            Assert(!OrderConfirmationPolicy.ShouldRequireConfirmation(true, OrderConfirmationKind.Entry),
                "OrderConfirmation: Sim account Entry is exempt");
            Assert(!OrderConfirmationPolicy.ShouldRequireConfirmation(true, OrderConfirmationKind.Exit),
                "OrderConfirmation: Sim account Exit is exempt");
        }

        private static void TestOrderConfirmationTrendAndRangeValidation()
        {
            // Unselected 1H trend blocks both Buy and Sell (not rule-blocked yet, awaiting selection)
            OrderConfirmationDecision d1 = OrderConfirmationPolicy.EvaluateTrendConfirmation(
                OrderConfirmationDirection.Buy, HigherTimeframeTrend.Unselected, RangeFiveMinuteSignal.Unselected);
            Assert(!d1.IsAllowed && !d1.IsBlockedByRule, "1H Unselected + Buy => not allowed (awaiting selection)");

            OrderConfirmationDecision d2 = OrderConfirmationPolicy.EvaluateTrendConfirmation(
                OrderConfirmationDirection.Sell, HigherTimeframeTrend.Unselected, RangeFiveMinuteSignal.Unselected);
            Assert(!d2.IsAllowed && !d2.IsBlockedByRule, "1H Unselected + Sell => not allowed (awaiting selection)");

            // 1H Up => Buy allowed, Sell forbidden
            OrderConfirmationDecision d3 = OrderConfirmationPolicy.EvaluateTrendConfirmation(
                OrderConfirmationDirection.Buy, HigherTimeframeTrend.Up, RangeFiveMinuteSignal.Unselected);
            Assert(d3.IsAllowed && !d3.IsBlockedByRule, "1H Up + Buy => allowed");

            OrderConfirmationDecision d4 = OrderConfirmationPolicy.EvaluateTrendConfirmation(
                OrderConfirmationDirection.Sell, HigherTimeframeTrend.Up, RangeFiveMinuteSignal.Unselected);
            Assert(!d4.IsAllowed && d4.IsBlockedByRule, "1H Up + Sell => forbidden by rule");

            // 1H Down => Sell allowed, Buy forbidden
            OrderConfirmationDecision d5 = OrderConfirmationPolicy.EvaluateTrendConfirmation(
                OrderConfirmationDirection.Sell, HigherTimeframeTrend.Down, RangeFiveMinuteSignal.Unselected);
            Assert(d5.IsAllowed && !d5.IsBlockedByRule, "1H Down + Sell => allowed");

            OrderConfirmationDecision d6 = OrderConfirmationPolicy.EvaluateTrendConfirmation(
                OrderConfirmationDirection.Buy, HigherTimeframeTrend.Down, RangeFiveMinuteSignal.Unselected);
            Assert(!d6.IsAllowed && d6.IsBlockedByRule, "1H Down + Buy => forbidden by rule");

            // 1H Range + Unselected 5M => awaiting selection
            OrderConfirmationDecision d7 = OrderConfirmationPolicy.EvaluateTrendConfirmation(
                OrderConfirmationDirection.Buy, HigherTimeframeTrend.Range, RangeFiveMinuteSignal.Unselected);
            Assert(!d7.IsAllowed && !d7.IsBlockedByRule, "1H Range + 5M Unselected + Buy => awaiting 5M selection");

            OrderConfirmationDecision d8 = OrderConfirmationPolicy.EvaluateTrendConfirmation(
                OrderConfirmationDirection.Sell, HigherTimeframeTrend.Range, RangeFiveMinuteSignal.Unselected);
            Assert(!d8.IsAllowed && !d8.IsBlockedByRule, "1H Range + 5M Unselected + Sell => awaiting 5M selection");

            // 1H Range + TopBearish => Sell allowed, Buy forbidden
            OrderConfirmationDecision d9 = OrderConfirmationPolicy.EvaluateTrendConfirmation(
                OrderConfirmationDirection.Sell, HigherTimeframeTrend.Range, RangeFiveMinuteSignal.TopBearish);
            Assert(d9.IsAllowed && !d9.IsBlockedByRule, "1H Range + 5M TopBearish + Sell => allowed");

            OrderConfirmationDecision d10 = OrderConfirmationPolicy.EvaluateTrendConfirmation(
                OrderConfirmationDirection.Buy, HigherTimeframeTrend.Range, RangeFiveMinuteSignal.TopBearish);
            Assert(!d10.IsAllowed && d10.IsBlockedByRule, "1H Range + 5M TopBearish + Buy => forbidden by rule");

            // 1H Range + BottomBullish => Buy allowed, Sell forbidden
            OrderConfirmationDecision d11 = OrderConfirmationPolicy.EvaluateTrendConfirmation(
                OrderConfirmationDirection.Buy, HigherTimeframeTrend.Range, RangeFiveMinuteSignal.BottomBullish);
            Assert(d11.IsAllowed && !d11.IsBlockedByRule, "1H Range + 5M BottomBullish + Buy => allowed");

            OrderConfirmationDecision d12 = OrderConfirmationPolicy.EvaluateTrendConfirmation(
                OrderConfirmationDirection.Sell, HigherTimeframeTrend.Range, RangeFiveMinuteSignal.BottomBullish);
            Assert(!d12.IsAllowed && d12.IsBlockedByRule, "1H Range + 5M BottomBullish + Sell => forbidden by rule");

            // 1H Range + NoSignal => both Buy and Sell forbidden
            OrderConfirmationDecision d13 = OrderConfirmationPolicy.EvaluateTrendConfirmation(
                OrderConfirmationDirection.Buy, HigherTimeframeTrend.Range, RangeFiveMinuteSignal.NoSignal);
            Assert(!d13.IsAllowed && d13.IsBlockedByRule, "1H Range + 5M NoSignal + Buy => forbidden by rule");

            OrderConfirmationDecision d14 = OrderConfirmationPolicy.EvaluateTrendConfirmation(
                OrderConfirmationDirection.Sell, HigherTimeframeTrend.Range, RangeFiveMinuteSignal.NoSignal);
            Assert(!d14.IsAllowed && d14.IsBlockedByRule, "1H Range + 5M NoSignal + Sell => forbidden by rule");

            // Unknown direction => forbidden
            OrderConfirmationDecision d15 = OrderConfirmationPolicy.EvaluateTrendConfirmation(
                OrderConfirmationDirection.Unknown, HigherTimeframeTrend.Up, RangeFiveMinuteSignal.Unselected);
            Assert(!d15.IsAllowed && d15.IsBlockedByRule, "Unknown direction + 1H Up => forbidden by rule");
        }

        private static void TestTradingSessionDstAndStandardTimeBoundaries()
        {
            RiskConfig cfg = RiskConfig.CreateDefault();

            // Summer DST (2026-07-15: London BST=UTC+1, Eastern EDT=UTC-4)
            // London 07:00 BST = 06:00 UTC (Beijing 14:00); Eastern 17:00 EDT = 21:00 UTC (Beijing next day 05:00)
            TradingSessionStatus summerBefore = TradingSessionPolicy.Evaluate(new DateTime(2026, 7, 15, 5, 59, 59, DateTimeKind.Utc), cfg);
            Assert(!summerBefore.IsWithinTradingSession && summerBefore.SecondsUntilSessionOpen == 1 && summerBefore.StartBeijingLabel == "14:00" && summerBefore.IsLondonDaylightSaving,
                "Summer DST: 05:59:59 UTC (Beijing 13:59:59) is blocked with 1s remaining until 14:00 Beijing");

            TradingSessionStatus summerOpen = TradingSessionPolicy.Evaluate(new DateTime(2026, 7, 15, 6, 0, 0, DateTimeKind.Utc), cfg);
            Assert(summerOpen.IsWithinTradingSession && summerOpen.SecondsUntilSessionOpen == 0,
                "Summer DST: 06:00:00 UTC (London 07:00 BST / Beijing 14:00) is open");

            TradingSessionStatus summerBeforeClose = TradingSessionPolicy.Evaluate(new DateTime(2026, 7, 15, 20, 59, 59, DateTimeKind.Utc), cfg);
            Assert(summerBeforeClose.IsWithinTradingSession,
                "Summer DST: 20:59:59 UTC (Eastern 16:59:59 EDT) is still open");

            TradingSessionStatus summerAtClose = TradingSessionPolicy.Evaluate(new DateTime(2026, 7, 15, 21, 0, 0, DateTimeKind.Utc), cfg);
            Assert(!summerAtClose.IsWithinTradingSession && summerAtClose.SecondsUntilSessionOpen == 9 * 3600,
                "Summer DST: 21:00:00 UTC (Eastern 17:00 EDT close) blocks until next London 07:00 (9h)");

            TradingSessionStatus summerAsiaOpen = TradingSessionPolicy.Evaluate(new DateTime(2026, 7, 15, 22, 0, 0, DateTimeKind.Utc), cfg);
            Assert(!summerAsiaOpen.IsWithinTradingSession && summerAsiaOpen.SecondsUntilSessionOpen == 8 * 3600,
                "Summer DST: 22:00:00 UTC (Eastern 18:00 EDT Globex Asia open) is blocked");

            // Winter Standard Time (2026-12-16: London GMT=UTC+0, Eastern EST=UTC-5)
            // London 07:00 GMT = 07:00 UTC (Beijing 15:00); Eastern 17:00 EST = 22:00 UTC (Beijing next day 06:00)
            TradingSessionStatus winterBefore = TradingSessionPolicy.Evaluate(new DateTime(2026, 12, 16, 6, 59, 59, DateTimeKind.Utc), cfg);
            Assert(!winterBefore.IsWithinTradingSession && winterBefore.SecondsUntilSessionOpen == 1 && winterBefore.StartBeijingLabel == "15:00" && !winterBefore.IsLondonDaylightSaving,
                "Winter Standard: 06:59:59 UTC (Beijing 14:59:59) is blocked with 1s remaining until 15:00 Beijing");

            TradingSessionStatus winterOpen = TradingSessionPolicy.Evaluate(new DateTime(2026, 12, 16, 7, 0, 0, DateTimeKind.Utc), cfg);
            Assert(winterOpen.IsWithinTradingSession,
                "Winter Standard: 07:00:00 UTC (London 07:00 GMT / Beijing 15:00) is open");

            TradingSessionStatus winterBeforeClose = TradingSessionPolicy.Evaluate(new DateTime(2026, 12, 16, 21, 59, 59, DateTimeKind.Utc), cfg);
            Assert(winterBeforeClose.IsWithinTradingSession,
                "Winter Standard: 21:59:59 UTC (Eastern 16:59:59 EST) is still open");

            TradingSessionStatus winterAtClose = TradingSessionPolicy.Evaluate(new DateTime(2026, 12, 16, 22, 0, 0, DateTimeKind.Utc), cfg);
            Assert(!winterAtClose.IsWithinTradingSession && winterAtClose.SecondsUntilSessionOpen == 9 * 3600,
                "Winter Standard: 22:00:00 UTC (Eastern 17:00 EST close) blocks until next London 07:00 (9h)");
        }

        private static void TestTradingSessionUsEuDstOffsetWeek()
        {
            RiskConfig cfg = RiskConfig.CreateDefault();

            // 2026-03-18: US is already in EDT (UTC-4), UK is still in GMT (UTC+0)
            // Eastern 02:00 EDT = 06:00 UTC = London 06:00 GMT (NOT yet London 07:00!)
            TradingSessionStatus offsetBeforeLondon = TradingSessionPolicy.Evaluate(new DateTime(2026, 3, 18, 6, 0, 0, DateTimeKind.Utc), cfg);
            Assert(!offsetBeforeLondon.IsWithinTradingSession && offsetBeforeLondon.SecondsUntilSessionOpen == 3600 && offsetBeforeLondon.StartBeijingLabel == "15:00",
                "US/EU DST offset week: 06:00 UTC (02:00 EDT, 06:00 GMT) is still blocked for 1h until London 07:00");

            // London 07:00 GMT = 07:00 UTC = Eastern 03:00 EDT = Beijing 15:00
            TradingSessionStatus offsetAtLondonOpen = TradingSessionPolicy.Evaluate(new DateTime(2026, 3, 18, 7, 0, 0, DateTimeKind.Utc), cfg);
            Assert(offsetAtLondonOpen.IsWithinTradingSession,
                "US/EU DST offset week: 07:00 UTC (London 07:00 GMT / Beijing 15:00) opens cleanly");

            // Eastern 17:00 EDT = 21:00 UTC
            TradingSessionStatus offsetAtUsClose = TradingSessionPolicy.Evaluate(new DateTime(2026, 3, 18, 21, 0, 0, DateTimeKind.Utc), cfg);
            Assert(!offsetAtUsClose.IsWithinTradingSession,
                "US/EU DST offset week: 21:00 UTC (Eastern 17:00 EDT close) closes cleanly");
        }

        private static void TestTradingSessionRuleAllowsClosingAndExemptsSim()
        {
            RiskConfig cfg = RiskConfig.CreateDefault();
            // Winter Asia session: 2026-12-16 04:00 UTC (Beijing 12:00, London 04:00 GMT)
            DateTime asiaUtc = new DateTime(2026, 12, 16, 4, 0, 0, DateTimeKind.Utc);
            TradingSessionRule rule = new TradingSessionRule(delegate { return asiaUtc; });

            OrderSnapshot newEntry = new OrderSnapshot("TS1", "MNQ", "MNQ 12-26", 1, 1, true, false);
            OrderSnapshot addLong = new OrderSnapshot("TS2", "MES", "MES 12-26", 1, 1, true, false);
            OrderSnapshot closeLong = new OrderSnapshot("TS3", "MGC", "MGC 02-27", -1, 1, true, false);
            OrderSnapshot reverseLong = new OrderSnapshot("TS4", "MNQ", "MNQ 12-26", -1, 2, true, false);

            Assert(rule.EvaluateOrder(new OrderEvaluationInput("Live001", newEntry, 0, false), cfg).Action == RiskRuleAction.CancelOrder,
                "TradingSessionRule: blocks new entry before European open");
            Assert(rule.EvaluateOrder(new OrderEvaluationInput("Live001", addLong, 1, false), cfg).Action == RiskRuleAction.CancelOrder,
                "TradingSessionRule: blocks adding to existing position before European open");
            Assert(rule.EvaluateOrder(new OrderEvaluationInput("Live001", closeLong, 1, false), cfg).Action == RiskRuleAction.Allow,
                "TradingSessionRule: allows closing existing position before European open");
            Assert(rule.EvaluateOrder(new OrderEvaluationInput("Live001", reverseLong, 1, false), cfg).Action == RiskRuleAction.CancelOrder,
                "TradingSessionRule: blocks cross-zero reversal before European open");
            Assert(rule.EvaluateOrder(new OrderEvaluationInput("Sim101", newEntry, 0, true), cfg).Action == RiskRuleAction.Allow,
                "TradingSessionRule: exempts simulation accounts before European open");
        }

        private static void TestPreTradeGateBlocksBeforeEuropeanOpen()
        {
            RiskConfig cfg = RiskConfig.CreateDefault();
            DailyActivityStore store = new DailyActivityStore(null);
            DateTime asiaUtc = new DateTime(2026, 12, 16, 5, 0, 0, DateTimeKind.Utc); // Beijing 13:00 (winter)
            DateTime londonOpenUtc = new DateTime(2026, 12, 16, 7, 0, 0, DateTimeKind.Utc); // Beijing 15:00 (winter)

            string reason;
            Assert(PreTradeGateEvaluator.IsAccountBlockedForOpening("Live001", cfg, store, asiaUtc, false, out reason) && !string.IsNullOrEmpty(reason),
                "PreTradeGate: blocks non-sim account before European open");
            Assert(!PreTradeGateEvaluator.IsAccountBlockedForOpening("Sim101", cfg, store, asiaUtc, true, out reason),
                "PreTradeGate: does not block simulation account before European open");

            PreTradePermissions flatAsia = PreTradeGateEvaluator.Evaluate("Live001", 0, 1, cfg, store, asiaUtc, false);
            Assert(flatAsia.IsAccountBlockedForOpening && !flatAsia.CanBuy && !flatAsia.CanSell && !flatAsia.CanReverse,
                "PreTradeGate before European open (flat): Buy/Sell/Reverse all disabled");

            PreTradePermissions longAsia = PreTradeGateEvaluator.Evaluate("Live001", 1, 1, cfg, store, asiaUtc, false);
            Assert(longAsia.IsAccountBlockedForOpening && !longAsia.CanBuy && longAsia.CanSell && !longAsia.CanReverse,
                "PreTradeGate before European open (Long 1): closing Sell remains enabled");

            PreTradePermissions flatLondonOpen = PreTradeGateEvaluator.Evaluate("Live001", 0, 1, cfg, store, londonOpenUtc, false);
            Assert(!flatLondonOpen.IsAccountBlockedForOpening && flatLondonOpen.CanBuy && flatLondonOpen.CanSell,
                "PreTradeGate at European open: Buy/Sell unlocked automatically");
        }

        private static void TestMaxPositionSizeRuleEnforcesOneContract()
        {
            RiskConfig cfg = RiskConfig.CreateDefault();
            MaxPositionSizeRule rule = new MaxPositionSizeRule();
            string[] instruments = { "MNQ", "MGC", "MES" };

            for (int i = 0; i < instruments.Length; i++)
            {
                string sym = instruments[i];
                OrderSnapshot buy1 = new OrderSnapshot("M1_" + sym, sym, sym + " 12-26", 1, 1, true, false);
                OrderSnapshot sell1 = new OrderSnapshot("M2_" + sym, sym, sym + " 12-26", -1, 1, true, false);
                OrderSnapshot buy2 = new OrderSnapshot("M3_" + sym, sym, sym + " 12-26", 1, 2, true, false);
                OrderSnapshot buy10 = new OrderSnapshot("M4_" + sym, sym, sym + " 12-26", 1, 10, true, false);
                OrderSnapshot sell10 = new OrderSnapshot("M5_" + sym, sym, sym + " 12-26", -1, 10, true, false);

                // Flat: 1 contract allowed, 2 or 10 contracts blocked
                Assert(rule.EvaluateOrder(new OrderEvaluationInput("FN-Eval-01", buy1, 0, false), cfg).Action == RiskRuleAction.Allow,
                    sym + ": Flat + Buy 1 allowed");
                Assert(rule.EvaluateOrder(new OrderEvaluationInput("FN-Eval-01", sell1, 0, false), cfg).Action == RiskRuleAction.Allow,
                    sym + ": Flat + Sell 1 allowed");
                Assert(rule.EvaluateOrder(new OrderEvaluationInput("FN-Eval-01", buy2, 0, false), cfg).Action == RiskRuleAction.CancelOrder,
                    sym + ": Flat + Buy 2 blocked");
                Assert(rule.EvaluateOrder(new OrderEvaluationInput("FN-Eval-01", buy10, 0, false), cfg).Action == RiskRuleAction.CancelOrder,
                    sym + ": Flat + Buy 10 blocked");
                Assert(rule.EvaluateOrder(new OrderEvaluationInput("FN-Eval-01", sell10, 0, false), cfg).Action == RiskRuleAction.CancelOrder,
                    sym + ": Flat + Sell 10 blocked");

                // Long 1: adding Buy 1 blocked, closing Sell 1 allowed
                Assert(rule.EvaluateOrder(new OrderEvaluationInput("FN-Eval-01", buy1, 1, false), cfg).Action == RiskRuleAction.CancelOrder,
                    sym + ": Long 1 + Buy 1 (add to 2) blocked");
                Assert(rule.EvaluateOrder(new OrderEvaluationInput("FN-Eval-01", sell1, 1, false), cfg).Action == RiskRuleAction.Allow,
                    sym + ": Long 1 + Sell 1 (close) allowed");

                // Existing oversized Long 10 (e.g. legacy): strictly closing Sell 10 allowed
                Assert(rule.EvaluateOrder(new OrderEvaluationInput("FN-Eval-01", sell10, 10, false), cfg).Action == RiskRuleAction.Allow,
                    sym + ": Long 10 + Sell 10 (strict close) allowed");

                // Simulation account: 10 contracts exempt
                Assert(rule.EvaluateOrder(new OrderEvaluationInput("Sim101", buy10, 0, true), cfg).Action == RiskRuleAction.Allow,
                    sym + ": Sim101 Buy 10 exempt");
            }
        }

        private static void TestPreTradeGateEnforcesMaxOneContract()
        {
            RiskConfig cfg = RiskConfig.CreateDefault();
            DailyActivityStore store = new DailyActivityStore(null);
            DateTime openUtc = new DateTime(2026, 12, 16, 15, 0, 0, DateTimeKind.Utc); // Within London/US trading window

            // Flat + qty=1 -> Buy & Sell allowed
            PreTradePermissions flatQty1 = PreTradeGateEvaluator.Evaluate("FN-Eval-01", 0, 1, cfg, store, openUtc, false);
            Assert(flatQty1.CanBuy && flatQty1.CanSell, "PreTrade max 1 contract: Flat + qty=1 allows Buy/Sell");

            // Flat + qty=10 -> Buy & Sell both disabled before submission
            PreTradePermissions flatQty10 = PreTradeGateEvaluator.Evaluate("FN-Eval-01", 0, 10, cfg, store, openUtc, false);
            Assert(!flatQty10.CanBuy && !flatQty10.CanSell && !string.IsNullOrEmpty(flatQty10.BuyBlockReason),
                "PreTrade max 1 contract: Flat + qty=10 blocks both Buy and Sell");

            // Long 1 + qty=1 -> Buy disabled (would be Long 2), closing Sell enabled
            PreTradePermissions long1Qty1 = PreTradeGateEvaluator.Evaluate("FN-Eval-01", 1, 1, cfg, store, openUtc, false);
            Assert(!long1Qty1.CanBuy && long1Qty1.CanSell,
                "PreTrade max 1 contract: Long 1 + qty=1 blocks Buy add, allows Sell close");

            // Short 1 + qty=1 -> Sell disabled (would be Short 2), closing Buy enabled
            PreTradePermissions short1Qty1 = PreTradeGateEvaluator.Evaluate("FN-Eval-01", -1, 1, cfg, store, openUtc, false);
            Assert(short1Qty1.CanBuy && !short1Qty1.CanSell,
                "PreTrade max 1 contract: Short 1 + qty=1 allows Buy close, blocks Sell add");

            // Sim101 + qty=10 -> unrestricted
            PreTradePermissions simQty10 = PreTradeGateEvaluator.Evaluate("Sim101", 0, 10, cfg, store, openUtc, true);
            Assert(simQty10.CanBuy && simQty10.CanSell,
                "PreTrade max 1 contract: Sim101 + qty=10 remains unrestricted");
        }

        private static void TestStopLossFirstAdjustmentAllowedAndSecondIntercepted()
        {
            // 1st adjustment (completedAdjustmentCount == 0) is NEVER intercepted
            Assert(!StopLossAdjustmentPolicy.ShouldRequireConfirmation(false, true, 0, true),
                "StopLossPolicy: 1st ATM stop adjustment is allowed without confirmation");

            // 2nd and 3rd adjustments ARE intercepted for non-sim accounts
            Assert(StopLossAdjustmentPolicy.ShouldRequireConfirmation(false, true, 1, true),
                "StopLossPolicy: 2nd ATM stop adjustment requires confirmation");
            Assert(StopLossAdjustmentPolicy.ShouldRequireConfirmation(false, true, 2, true),
                "StopLossPolicy: 3rd ATM stop adjustment requires confirmation");

            // Profit target / non-ATM / simulation / unchanged price are NEVER intercepted
            Assert(!StopLossAdjustmentPolicy.ShouldRequireConfirmation(false, false, 1, true),
                "StopLossPolicy: non-ATM / profit target orders are not intercepted");
            Assert(!StopLossAdjustmentPolicy.ShouldRequireConfirmation(true, true, 1, true),
                "StopLossPolicy: simulation accounts are exempt");
            Assert(!StopLossAdjustmentPolicy.ShouldRequireConfirmation(false, true, 1, false),
                "StopLossPolicy: unchanged stop price does not trigger confirmation");

            // Significant price change respects tickSize (MNQ tick = 0.25)
            Assert(!StopLossAdjustmentPolicy.HasSignificantPriceChange(21000.00, 21000.00, 0.25),
                "StopLossPolicy: identical price is not a significant change");
            Assert(!StopLossAdjustmentPolicy.HasSignificantPriceChange(21000.00, 21000.05, 0.25),
                "StopLossPolicy: sub-half-tick jitter is not a significant change");
            Assert(StopLossAdjustmentPolicy.HasSignificantPriceChange(21000.00, 21000.25, 0.25),
                "StopLossPolicy: 1 tick move IS a significant change");

            // Move direction classification
            Assert(StopLossAdjustmentPolicy.ClassifyMoveDirection(1, 21000.0, 21020.0, 0.25) == StopLossMoveDirection.TightenTowardProfit,
                "StopLossPolicy: Long moving stop up is TightenTowardProfit");
            Assert(StopLossAdjustmentPolicy.ClassifyMoveDirection(1, 21000.0, 20980.0, 0.25) == StopLossMoveDirection.WidenTowardLoss,
                "StopLossPolicy: Long moving stop down is WidenTowardLoss");
            Assert(StopLossAdjustmentPolicy.ClassifyMoveDirection(-1, 21040.0, 21020.0, 0.25) == StopLossMoveDirection.TightenTowardProfit,
                "StopLossPolicy: Short moving stop down is TightenTowardProfit");
            Assert(StopLossAdjustmentPolicy.ClassifyMoveDirection(-1, 21040.0, 21060.0, 0.25) == StopLossMoveDirection.WidenTowardLoss,
                "StopLossPolicy: Short moving stop up is WidenTowardLoss");
        }

        private static void TestStopLossAdjustmentRulesAndFloatingRValidation()
        {
            // Long entry 21000, planned 1R stop 20980 (1R = 20 pts), current price 21020 (+1.00 R)
            StopLossAdjustmentRequest longReq = StopLossAdjustmentPolicy.BuildRequest(
                "FN-Eval-01", "MNQ 12-26", "图表调整止损",
                1, 21000.0, 20980.0, 20980.0, 21000.0, 21020.0, 0.25, 1);

            Assert(longReq.AdjustmentNumber == 2 && longReq.HasValidFloatingR && Math.Abs(longReq.FloatingR - 1.0) < 1e-6,
                "StopLossPolicy: Long +20pts on 20pt 1R computes +1.00 R for display");

            // Only Unselected, TrendStructureConfirmed, and NoneSatisfied exist (single allowed condition)
            Assert(Enum.GetValues(typeof(StopLossAdjustmentReason)).Length == 3,
                "StopLossPolicy: only a single allowed confirmation condition exists (plus Unselected and NoneSatisfied)");

            // Unselected -> not allowed, awaiting selection
            StopLossAdjustmentDecision dUnselected = StopLossAdjustmentPolicy.Evaluate(longReq, StopLossAdjustmentReason.Unselected);
            Assert(!dUnselected.IsAllowed && !dUnselected.IsBlockedByRule && dUnselected.Message.Contains("更高的高点"),
                "StopLossPolicy: Long Unselected awaits user choice with higher-high guidance");

            // Sole allowed rule (Long: Higher High -> move stop to new low) -> allowed
            StopLossAdjustmentDecision dLongAllowed = StopLossAdjustmentPolicy.Evaluate(longReq, StopLossAdjustmentReason.TrendStructureConfirmed);
            Assert(dLongAllowed.IsAllowed && !dLongAllowed.IsBlockedByRule &&
                   dLongAllowed.Message.Contains("更高的高点") && dLongAllowed.Message.Contains("新的低点"),
                "StopLossPolicy: Long TrendStructureConfirmed allows moving stop to new low after higher high");

            // NoneSatisfied -> blocked
            StopLossAdjustmentDecision dLongNone = StopLossAdjustmentPolicy.Evaluate(longReq, StopLossAdjustmentReason.NoneSatisfied);
            Assert(!dLongNone.IsAllowed && dLongNone.IsBlockedByRule && dLongNone.Message.Contains("更高的高点"),
                "StopLossPolicy: Long NoneSatisfied blocks stop adjustment");

            // Short floating R reference calculation and sole allowed rule (Short: Lower Low -> move stop to recent high)
            StopLossAdjustmentRequest shortReq = StopLossAdjustmentPolicy.BuildRequest(
                "FN-Eval-01", "MNQ 12-26", "图表调整止损",
                -1, 21000.0, 21020.0, 21020.0, 21000.0, 20965.0, 0.25, 1);
            StopLossAdjustmentDecision dShortUnselected = StopLossAdjustmentPolicy.Evaluate(shortReq, StopLossAdjustmentReason.Unselected);
            Assert(!dShortUnselected.IsAllowed && !dShortUnselected.IsBlockedByRule && dShortUnselected.Message.Contains("更低的低点"),
                "StopLossPolicy: Short Unselected awaits user choice with lower-low guidance");

            StopLossAdjustmentDecision dShortAllowed = StopLossAdjustmentPolicy.Evaluate(shortReq, StopLossAdjustmentReason.TrendStructureConfirmed);
            Assert(shortReq.HasValidFloatingR && Math.Abs(shortReq.FloatingR - 1.75) < 1e-6 &&
                   dShortAllowed.IsAllowed && !dShortAllowed.IsBlockedByRule &&
                   dShortAllowed.Message.Contains("更低的低点") && dShortAllowed.Message.Contains("最近的高点"),
                "StopLossPolicy: Short computes +1.75 R reference and allows moving stop to recent high after lower low");

            StopLossAdjustmentDecision dShortNone = StopLossAdjustmentPolicy.Evaluate(shortReq, StopLossAdjustmentReason.NoneSatisfied);
            Assert(!dShortNone.IsAllowed && dShortNone.IsBlockedByRule && dShortNone.Message.Contains("更低的低点"),
                "StopLossPolicy: Short NoneSatisfied blocks stop adjustment");
        }

        private static void TestStopLossAdjustmentTrackerDeduplicationAndBaseline()
        {
            StopLossAdjustmentTracker tracker = new StopLossAdjustmentTracker();
            DateTime t0 = new DateTime(2026, 12, 18, 15, 0, 0, DateTimeKind.Utc);
            string key = "FN-Eval-01|ORD-STOP-1";

            // ATM creates initial preset stop at 20950
            tracker.ObserveActiveStopOrder(key, 20950.0, 0.25, t0);
            Assert(tracker.GetCompletedAdjustments(key) == 0,
                "StopTracker: initial ATM preset stop has 0 completed adjustments");

            // 1st UI adjustment to planned 1R stop 20980
            int c1 = tracker.RecordCommittedAdjustment(key, 20950.0, 20980.0, 0.25, t0.AddSeconds(2));
            Assert(c1 == 1 && Math.Abs(tracker.GetBaselineStopPrice(key, 0.0) - 20980.0) < 1e-6,
                "StopTracker: 1st adjustment sets count=1 and records 20980 as 1R baseline");

            // Stale pre-change OrderUpdate echo still showing 20950 within 5s window -> ignored!
            tracker.ObserveActiveStopOrder(key, 20950.0, 0.25, t0.AddSeconds(3));
            Assert(tracker.GetCompletedAdjustments(key) == 1,
                "StopTracker: stale pre-change OrderUpdate echo does not double-count");

            // Broker confirms Working at 20980 -> deduplicated, count stays 1!
            tracker.ObserveActiveStopOrder(key, 20980.0, 0.25, t0.AddSeconds(4));
            Assert(tracker.GetCompletedAdjustments(key) == 1,
                "StopTracker: broker confirmation at same price does not double-count");

            // 2nd adjustment (to breakeven 21000) -> count becomes 2, 1R baseline remains 20980!
            int c2 = tracker.RecordCommittedAdjustment(key, 20980.0, 21000.0, 0.25, t0.AddMinutes(5));
            Assert(c2 == 2 && Math.Abs(tracker.GetBaselineStopPrice(key, 0.0) - 20980.0) < 1e-6,
                "StopTracker: 2nd adjustment increments to 2 while preserving 1R baseline 20980");

            // Order filled/cancelled -> removed cleanly
            tracker.RemoveOrder(key);
            Assert(tracker.GetCompletedAdjustments(key) == 0,
                "StopTracker: RemoveOrder clears state cleanly");
        }

        private static void TestSimulatorAccountEnforcesAllRulesExceptCooldown()
        {
            RiskConfig cfg = RiskConfig.CreateDefault();
            // Inside London/US trading window (winter: 15:00 UTC) and outside (winter Asia: 05:00 UTC)
            DateTime sessionOpenUtc = new DateTime(2026, 12, 16, 15, 0, 0, DateTimeKind.Utc);
            DateTime asiaUtc = new DateTime(2026, 12, 16, 5, 0, 0, DateTimeKind.Utc);

            DailyActivityStore store = new DailyActivityStore(null);
            store.RecordExitToFlat("Sim101", "MNQ", sessionOpenUtc.AddMinutes(-5), cfg.CooldownSeconds);

            // 1. Cooldown is REMOVED on Simulator (isExempt=false, isCooldownExempt=true)
            TradeCooldownRule cooldownRule = new TradeCooldownRule(store, delegate { return sessionOpenUtc; });
            OrderSnapshot buy1 = new OrderSnapshot("SIM1", "MNQ", "MNQ 12-26", 1, 1, true, false);
            OrderSnapshot sell2 = new OrderSnapshot("SIM2", "MNQ", "MNQ 12-26", -1, 2, true, false);
            OrderSnapshot buy2 = new OrderSnapshot("SIM3", "MNQ", "MNQ 12-26", 1, 2, true, false);

            Assert(cooldownRule.EvaluateOrder(new OrderEvaluationInput("Sim101", buy1, 0, false, true), cfg).Action == RiskRuleAction.Allow,
                "Sim101 (cooldown exempt): allowed to open new trade without cooldown");
            Assert(cooldownRule.EvaluateOrder(new OrderEvaluationInput("Sim101", sell2, 1, false, true), cfg).Action == RiskRuleAction.Allow,
                "Sim101 (cooldown exempt): allowed to submit direct reversal without cooldown");

            string blockReason;
            Assert(!PreTradeGateEvaluator.IsAccountBlockedForOpening("Sim101", cfg, store, sessionOpenUtc, false, true, out blockReason),
                "Sim101 (cooldown exempt): not blocked for opening during active session even if cooldown exists");

            PreTradePermissions simSessionPerms = PreTradeGateEvaluator.Evaluate("Sim101", 0, 1, cfg, store, sessionOpenUtc, false, true);
            Assert(!simSessionPerms.IsAccountBlockedForOpening && simSessionPerms.CanBuy && simSessionPerms.CanSell && simSessionPerms.CanReverse,
                "Sim101 (cooldown exempt): Buy/Sell/Reverse enabled during active session for 1 contract");

            // 2. Trading session rule is STILL ENFORCED on Simulator
            TradingSessionRule sessionRule = new TradingSessionRule(delegate { return asiaUtc; });
            Assert(sessionRule.EvaluateOrder(new OrderEvaluationInput("Sim101", buy1, 0, false, true), cfg).Action == RiskRuleAction.CancelOrder,
                "Sim101 (cooldown exempt): still blocked before European session open");

            PreTradePermissions simAsiaPerms = PreTradeGateEvaluator.Evaluate("Sim101", 0, 1, cfg, store, asiaUtc, false, true);
            Assert(simAsiaPerms.IsAccountBlockedForOpening && !simAsiaPerms.CanBuy && !simAsiaPerms.CanSell && !simAsiaPerms.CanReverse,
                "Sim101 (cooldown exempt): PreTrade still blocks opening before European open");

            // 3. Max 1 contract rule is STILL ENFORCED on Simulator (and 1-contract reverse from Long 1 -> Short 1 works)
            MaxPositionSizeRule maxPosRule = new MaxPositionSizeRule();
            Assert(maxPosRule.EvaluateOrder(new OrderEvaluationInput("Sim101", buy2, 0, false, true), cfg).Action == RiskRuleAction.CancelOrder,
                "Sim101 (cooldown exempt): Flat + Buy 2 still blocked by max 1 contract");
            Assert(maxPosRule.EvaluateOrder(new OrderEvaluationInput("Sim101", buy1, 1, false, true), cfg).Action == RiskRuleAction.CancelOrder,
                "Sim101 (cooldown exempt): Long 1 + Buy 1 (add to 2) still blocked by max 1 contract");
            Assert(maxPosRule.EvaluateOrder(new OrderEvaluationInput("Sim101", sell2, 1, false, true), cfg).Action == RiskRuleAction.Allow,
                "Sim101 (cooldown exempt): Long 1 + Sell 2 (reverse to Short 1) allowed within max 1 contract");

            PreTradePermissions simQty2Perms = PreTradeGateEvaluator.Evaluate("Sim101", 0, 2, cfg, store, sessionOpenUtc, false, true);
            Assert(!simQty2Perms.CanBuy && !simQty2Perms.CanSell,
                "Sim101 (cooldown exempt): PreTrade still blocks qty=2 when flat");

            // 4. Entry 1H confirmation & StopLoss 2nd+ confirmation are STILL ENFORCED (isExempt=false)
            Assert(OrderConfirmationPolicy.ShouldRequireConfirmation(false, OrderConfirmationKind.Entry),
                "Sim101 (not exempt): 1H entry confirmation still required");
            Assert(StopLossAdjustmentPolicy.ShouldRequireConfirmation(false, true, 1, true),
                "Sim101 (not exempt): 2nd+ ATM stop-loss adjustment confirmation still required");
        }

        private static void TestDailyLossLimitConfigAndEvaluation()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), "nt_daily_loss_cfg_" + Guid.NewGuid().ToString("N") + ".json");
            string legacyFile = Path.Combine(Path.GetTempPath(), "nt_daily_loss_legacy_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                RiskConfig cfg = RiskConfig.CreateDefault();
                cfg.MaxDailyLossUsd = 200.0;
                cfg.Save(tempFile);

                RiskConfig loaded = RiskConfig.LoadOrCreate(tempFile);
                Assert(Math.Abs(loaded.MaxDailyLossUsd - 200.0) < 1e-6,
                    "DailyLoss config round-trip preserves MaxDailyLossUsd = 200");

                File.WriteAllText(legacyFile, "{\"CooldownSeconds\": 1800, \"MaxContracts\": 1}");
                RiskConfig migrated = RiskConfig.LoadOrCreate(legacyFile);
                Assert(Math.Abs(migrated.MaxDailyLossUsd - 200.0) < 1e-6,
                    "Legacy config without MaxDailyLossUsd defaults to 200 USD");

                // Realized + Unrealized breach checks
                DateTime winterSessionUtc = new DateTime(2026, 12, 16, 15, 0, 0, DateTimeKind.Utc);
                DailyLossStatus notBreached = DailyLossPolicy.Evaluate(-120.0, -79.99, cfg, winterSessionUtc);
                Assert(notBreached.IsEnforced && notBreached.IsValidPnl && !notBreached.IsBreached,
                    "DailyLossPolicy: -$199.99 total PnL does NOT breach -$200 limit");

                DailyLossStatus exactBreach = DailyLossPolicy.Evaluate(-120.0, -80.0, cfg, winterSessionUtc);
                Assert(exactBreach.IsBreached && Math.Abs(exactBreach.TotalDailyPnlUsd - (-200.0)) < 1e-6,
                    "DailyLossPolicy: realized -$120 + unrealized -$80 = -$200 triggers breach");

                DailyLossStatus deepBreach = DailyLossPolicy.Evaluate(50.0, -260.0, cfg, winterSessionUtc);
                Assert(deepBreach.IsBreached && Math.Abs(deepBreach.TotalDailyPnlUsd - (-210.0)) < 1e-6,
                    "DailyLossPolicy: realized +$50 + unrealized -$260 = -$210 triggers breach");

                DailyLossStatus invalidPnl = DailyLossPolicy.Evaluate(double.NaN, -300.0, cfg, winterSessionUtc);
                Assert(!invalidPnl.IsValidPnl && !invalidPnl.IsBreached,
                    "DailyLossPolicy: NaN PnL is ignored safely without false breach");

                RiskConfig disabledCfg = RiskConfig.CreateDefault();
                disabledCfg.MaxDailyLossUsd = 0.0;
                DailyLossStatus disabledEval = DailyLossPolicy.Evaluate(-500.0, 0.0, disabledCfg, winterSessionUtc);
                Assert(!disabledEval.IsEnforced && !disabledEval.IsBreached,
                    "DailyLossPolicy: MaxDailyLossUsd = 0 disables daily loss limit");

                // Eastern 17:00 Globex rollover boundary checks (Winter EST = UTC-5 -> 22:00 UTC)
                string dayBeforeRollover = TradingSessionPolicy.GetTradingDayKey(new DateTime(2026, 12, 16, 21, 59, 59, DateTimeKind.Utc), cfg);
                string dayAtRollover = TradingSessionPolicy.GetTradingDayKey(new DateTime(2026, 12, 16, 22, 0, 0, DateTimeKind.Utc), cfg);
                Assert(dayBeforeRollover == "2026-12-16" && dayAtRollover == "2026-12-17",
                    "DailyLossPolicy: Winter Globex rollover flips trading day at Eastern 17:00 (22:00 UTC)");

                // Summer EDT = UTC-4 -> 21:00 UTC
                string summerBefore = TradingSessionPolicy.GetTradingDayKey(new DateTime(2026, 7, 15, 20, 59, 59, DateTimeKind.Utc), cfg);
                string summerAt = TradingSessionPolicy.GetTradingDayKey(new DateTime(2026, 7, 15, 21, 0, 0, DateTimeKind.Utc), cfg);
                Assert(summerBefore == "2026-07-15" && summerAt == "2026-07-16",
                    "DailyLossPolicy: Summer Globex rollover flips trading day at Eastern 17:00 (21:00 UTC)");
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
                if (File.Exists(legacyFile)) File.Delete(legacyFile);
            }
        }

        private static void TestDailyLossLimitRulePreTradePersistenceAndRollover()
        {
            string tempActivity = Path.Combine(Path.GetTempPath(), "nt_daily_loss_act_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                RiskConfig cfg = RiskConfig.CreateDefault();
                DateTime currentUtc = new DateTime(2026, 12, 16, 16, 0, 0, DateTimeKind.Utc); // 11:00 EST (in session)
                string dayKey = TradingSessionPolicy.GetTradingDayKey(currentUtc, cfg);

                DailyActivityStore store = new DailyActivityStore(tempActivity);
                bool newlyLockedLive = store.RecordDailyLossBreach("Live001", dayKey, currentUtc, -205.50, cfg.MaxDailyLossUsd);
                bool duplicateLockLive = store.RecordDailyLossBreach("Live001", dayKey, currentUtc.AddSeconds(5), -210.00, cfg.MaxDailyLossUsd);
                bool newlyLockedSim = store.RecordDailyLossBreach("Sim101", dayKey, currentUtc, -200.00, cfg.MaxDailyLossUsd);

                Assert(newlyLockedLive && !duplicateLockLive && newlyLockedSim,
                    "DailyActivityStore: records initial daily loss breach once per trading day for Live and Sim");

                // Reload from disk to verify persistence across NT8 restart / F5 recompile
                DailyActivityStore reloaded = new DailyActivityStore(tempActivity);
                Assert(reloaded.IsDailyLossLocked("Live001", dayKey) && reloaded.IsDailyLossLocked("Sim101", dayKey),
                    "DailyActivityStore: daily loss lock persists across reload");

                DailyLossLimitRule rule = new DailyLossLimitRule(reloaded, delegate { return currentUtc; });
                OrderSnapshot buy1 = new OrderSnapshot("DL1", "MNQ", "MNQ 12-26", 1, 1, true, false);
                OrderSnapshot sell1 = new OrderSnapshot("DL2", "MNQ", "MNQ 12-26", -1, 1, true, false);
                OrderSnapshot reverseSell2 = new OrderSnapshot("DL3", "MNQ", "MNQ 12-26", -1, 2, true, false);

                // Live account locked: blocks new entry, addition, reversal; allows strict close
                Assert(rule.EvaluateOrder(new OrderEvaluationInput("Live001", buy1, 0, false, false), cfg).Action == RiskRuleAction.CancelOrder,
                    "DailyLossLimitRule: Live001 locked blocks new entry");
                Assert(rule.EvaluateOrder(new OrderEvaluationInput("Live001", buy1, 1, false, false), cfg).Action == RiskRuleAction.CancelOrder,
                    "DailyLossLimitRule: Live001 locked blocks adding to position");
                Assert(rule.EvaluateOrder(new OrderEvaluationInput("Live001", reverseSell2, 1, false, false), cfg).Action == RiskRuleAction.CancelOrder,
                    "DailyLossLimitRule: Live001 locked blocks cross-zero reversal");
                Assert(rule.EvaluateOrder(new OrderEvaluationInput("Live001", sell1, 1, false, false), cfg).Action == RiskRuleAction.Allow,
                    "DailyLossLimitRule: Live001 locked still allows strictly closing existing position");

                // Simulator account (isExempt=false, isCooldownExempt=true): STILL enforced!
                Assert(rule.EvaluateOrder(new OrderEvaluationInput("Sim101", buy1, 0, false, true), cfg).Action == RiskRuleAction.CancelOrder,
                    "DailyLossLimitRule: Sim101 locked blocks new entry (enforced on Sim)");
                Assert(rule.EvaluateOrder(new OrderEvaluationInput("Sim101", sell1, 1, false, true), cfg).Action == RiskRuleAction.Allow,
                    "DailyLossLimitRule: Sim101 locked allows closing existing position");

                // Playback account (isExempt=true): completely exempt!
                reloaded.RecordDailyLossBreach("Playback101", dayKey, currentUtc, -300.0, cfg.MaxDailyLossUsd);
                Assert(rule.EvaluateOrder(new OrderEvaluationInput("Playback101", buy1, 0, true, true), cfg).Action == RiskRuleAction.Allow,
                    "DailyLossLimitRule: Playback101 is completely exempt");

                // PreTradeGateEvaluator checks (flat & holding) for Live and Sim
                PreTradePermissions liveFlat = PreTradeGateEvaluator.Evaluate("Live001", 0, 1, cfg, reloaded, currentUtc, false, false);
                Assert(liveFlat.IsAccountBlockedForOpening && !liveFlat.CanBuy && !liveFlat.CanSell && !liveFlat.CanReverse && liveFlat.AccountBlockReason.Contains("每日亏损上限"),
                    "PreTradeGate: Live001 daily loss lock disables Buy/Sell/Reverse when flat");

                PreTradePermissions liveLong = PreTradeGateEvaluator.Evaluate("Live001", 1, 1, cfg, reloaded, currentUtc, false, false);
                Assert(liveLong.IsAccountBlockedForOpening && !liveLong.CanBuy && liveLong.CanSell && !liveLong.CanReverse,
                    "PreTradeGate: Live001 daily loss lock allows closing Sell while Long 1");

                PreTradePermissions simFlat = PreTradeGateEvaluator.Evaluate("Sim101", 0, 1, cfg, reloaded, currentUtc, false, true);
                Assert(simFlat.IsAccountBlockedForOpening && !simFlat.CanBuy && !simFlat.CanSell && !simFlat.CanReverse,
                    "PreTradeGate: Sim101 daily loss lock disables Buy/Sell/Reverse when flat");

                // ResetAccount (sim reset) clears daily loss lock immediately
                Assert(reloaded.ResetAccount("Sim101") && !reloaded.IsDailyLossLocked("Sim101", dayKey),
                    "DailyActivityStore: ResetAccount clears daily loss lock for simulator reset");

                // Next trading day after Eastern 17:00 (2026-12-17 15:00 UTC in European/US session) unlocks Live001 automatically!
                currentUtc = new DateTime(2026, 12, 17, 15, 0, 0, DateTimeKind.Utc);
                Assert(rule.EvaluateOrder(new OrderEvaluationInput("Live001", buy1, 0, false, false), cfg).Action == RiskRuleAction.Allow,
                    "DailyLossLimitRule: Live001 automatically unlocks on next Globex trading day");

                PreTradePermissions liveNextDay = PreTradeGateEvaluator.Evaluate("Live001", 0, 1, cfg, reloaded, currentUtc, false, false);
                Assert(!liveNextDay.IsAccountBlockedForOpening && liveNextDay.CanBuy && liveNextDay.CanSell,
                    "PreTradeGate: Live001 Buy/Sell unlocked on next Globex trading day");
            }
            finally
            {
                if (File.Exists(tempActivity)) File.Delete(tempActivity);
            }
        }
    }
}
