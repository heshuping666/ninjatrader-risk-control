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
            TestCooldownAppliesToAllAccountsFor30Minutes();
            TestCooldownAllowsClosingExistingPosition();
            TestCooldownBlocksDirectReversal();
            TestCooldownPersistsAcrossReload();
            TestPreTradeGateCooldownPermissions();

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

                File.WriteAllText(legacyFile, "{\"Enabled\": false, \"MaxContractsByInstrument\": {\"MNQ\": 1}}");
                RiskConfig migrated = RiskConfig.LoadOrCreate(legacyFile);
                Assert(migrated.CooldownSeconds == 1800, "Legacy config (even with Enabled=false) still enforces 1800s (30 minutes)");
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
                if (File.Exists(legacyFile)) File.Delete(legacyFile);
            }
        }

        private static void TestCooldownAppliesToAllAccountsFor30Minutes()
        {
            RiskConfig cfg = RiskConfig.CreateDefault();
            DateTime currentUtc = new DateTime(2026, 12, 4, 15, 0, 0, DateTimeKind.Utc);
            DailyActivityStore store = new DailyActivityStore(null);
            TradeCooldownRule rule = new TradeCooldownRule(store, delegate { return currentUtc; });

            string[] accounts = { "Sim101", "Live001", "Apex-01", "Playback101" };
            for (int i = 0; i < accounts.Length; i++)
            {
                string acc = accounts[i];
                DateTime exitTime = currentUtc;
                OrderSnapshot order = new OrderSnapshot("O_" + acc, "MNQ", "MNQ 12-26", 1, 1, true, false);

                // Before any exit: allowed
                Assert(rule.EvaluateOrder(new OrderEvaluationInput(acc, order, 0), cfg).Action == RiskRuleAction.Allow,
                    acc + ": allowed before any trade exit");

                // Record trade exit -> 30-minute cooldown starts
                store.RecordExitToFlat(acc, "MNQ", exitTime, cfg.CooldownSeconds);

                // 1 second later: blocked
                currentUtc = exitTime.AddSeconds(1);
                Assert(rule.EvaluateOrder(new OrderEvaluationInput(acc, order, 0), cfg).Action == RiskRuleAction.CancelOrder,
                    acc + ": blocked 1s after exit");

                // 29 min 59 sec later: still blocked
                currentUtc = exitTime.AddSeconds(1799);
                Assert(rule.EvaluateOrder(new OrderEvaluationInput(acc, order, 0), cfg).Action == RiskRuleAction.CancelOrder,
                    acc + ": blocked 29m59s after exit");

                // 30 min 00 sec later: cooldown expired -> allowed
                currentUtc = exitTime.AddSeconds(1800);
                Assert(rule.EvaluateOrder(new OrderEvaluationInput(acc, order, 0), cfg).Action == RiskRuleAction.Allow,
                    acc + ": allowed at 30m00s after exit");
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

            // 6. Long 1 even outside cooldown: Sell 2 blocked to prevent bypassing cooldown via reversal
            PreTradePermissions p7 = PreTradeGateEvaluator.Evaluate("AnyAccount", 1, 2, cfg, store, nowUtc.AddMinutes(35));
            Assert(p7.CanBuy && !p7.CanSell && !p7.CanReverse,
                "PreTrade Long 1 with qty=2 outside cooldown: Sell blocked to prevent cross-zero reversal");

            // 7. Long 2 during cooldown: Sell 2 allowed (exact close)
            PreTradePermissions p8 = PreTradeGateEvaluator.Evaluate("AnyAccount", 2, 2, cfg, store, nowUtc.AddMinutes(15));
            Assert(!p8.CanBuy && p8.CanSell && !p8.CanReverse,
                "PreTrade Long 2 with qty=2 during cooldown: Sell allowed for closing");
        }
    }
}
