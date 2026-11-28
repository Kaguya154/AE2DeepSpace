// & self-tests (F9 command buttons).
//
// Runs strictly against throwaway fixture items and grids destroyed in `finally`, so no live shop
// item or player save is ever mutated. Uses only verified base-game identifiers
// ("scrap_metal", "metal_ingot", "bottled_water", "energy_credit").
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using AE2DeepSpace.Items;

namespace AE2DeepSpace.Core
{
    public sealed class PhaseSelfTestResult
    {
        public bool Passed => MismatchCount == 0 && Checks > 0;
        public int Checks;
        public int MismatchCount;
        public readonly List<string> Failures = new List<string>();
    }

    public static class Phase9And10SelfTest
    {
        // recursive crafting

        public static PhaseSelfTestResult RunRecursiveCraftingTest(ModLog log)
        {
            PhaseSelfTestResult result = new PhaseSelfTestResult();
            List<GameItem> cleanup = new List<GameItem>();

            try
            {
                // Scenario 1: 3-level chain A <- B <- C
                // C (bottled_water): 2 scrap_metal -> 1 bottled_water
                // B (metal_ingot): 2 bottled_water -> 1 metal_ingot
                // A (energy_credit): 2 metal_ingot -> 1 energy_credit
                // Request 2 energy_credit => need 4 metal_ingot => need 8 bottled_water => need 16 scrap_metal.
                RunThreeLevelChainScenario(result, cleanup, log);

                // Scenario 2: Cycle detection (metal_ingot -> bottled_water -> metal_ingot)
                RunCycleScenario(result, cleanup, log);

                // Scenario 3: Missing materials without consuming existing stock
                RunMissingMaterialsScenario(result, cleanup, log);

                // Scenario 4: Byproduct reuse (C produces primary B + byproduct D; A consumes B + D)
                RunByproductReuseScenario(result, cleanup, log);

                // Scenario 5: Mid-job cancellation refunds intermediates cleanly
                RunMidJobCancelScenario(result, cleanup, log);

                // Scenario 6: Exact-state matching (extracts only the matching stateKey variant)
                RunExactStateScenario(result, cleanup, log);

                // Scenario 7: Legacy pattern equivalence, processing job cancel resets provider slot
                // cleanly, no auto-re-push after cancel, and pattern removal resets waiting slot.
                RunProcessingCancelAndCanonicalScenario(result, cleanup, log);

                // Scenario 8: Machine + battery inside PatternProvider survives SaveManager round-trip
                // and battery/module slots are excluded from provider recipe inventories.
                RunProviderMachinePersistenceScenario(result, cleanup, log);
            }
            catch (Exception ex)
            {
                RecordCheck(result, false, "Recursive crafting test threw " + ex.GetType().Name + ": " + ex.Message, log);
            }
            finally
            {
                CraftingJobs.ResetSession();
                DestroyAll(cleanup);
            }

            return result;
        }

        private static void RunThreeLevelChainScenario(PhaseSelfTestResult result, List<GameItem> cleanup,
            ModLog log)
        {
            GameGridInventory cpuGrid = new GameGridInventory(8, 8);
            GameItem cpuUnit = CreateCpuUnit(CellTier.K16, cleanup);
            GameItem accel = CreateItem(Ae2.ACCELERATOR, cleanup);
            PlaceGrid(cpuGrid, cpuUnit, 0, 0);
            PlaceGrid(cpuGrid, accel, 2, 0);

            GameItem drive = CreateDriveWithCell(CellTier.K16, cleanup, out GameItem cell);
            InsertItemCount(cell, CellTier.K16, "scrap_metal", 20, cleanup);

            GameItem provider = CreateItem(Ae2.PATTERN_PROVIDER, cleanup);
            InstallPattern(provider, 0, MakeCraftingPattern("scrap_metal", 2, "bottled_water", 1), cleanup);
            InstallPattern(provider, 1, MakeCraftingPattern("bottled_water", 2, "metal_ingot", 1), cleanup);
            InstallPattern(provider, 2, MakeCraftingPattern("metal_ingot", 2, "energy_credit", 1), cleanup);

            List<GameItem> candidates = new List<GameItem> { cpuUnit, accel, drive, provider };
            NetworkStorage network = new NetworkStorage();
            network.RebuildFrom(candidates);

            CraftingPlan plan = CraftingJobs.BuildPlanForTest("energy_credit", 2, candidates, network);
            RecordCheck(result, plan != null && plan.Ok && plan.IsRecursive && !plan.HasMissing,
                "3-level chain: plan failed (" + (plan?.ErrorKey ?? "null") + ")", log);
            RecordCheck(result, plan != null && plan.PlanSteps.Count == 3,
                "3-level chain: expected 3 steps, got " + (plan?.PlanSteps.Count ?? -1), log);

            JobSubmitResult submit = CraftingJobs.SubmitForTest("energy_credit", 2, candidates, network);
            RecordCheck(result, submit != null && submit.Ok && submit.Job != null &&
                CraftingJobs.IsMultiStep(submit.Job),
                "3-level chain: submit failed (" + (submit?.ErrorKey ?? "null") + ")", log);

            for (int tick = 0; tick < 20; tick++)
            {
                if (!CraftingJobs.RunTickForTest(candidates, network, log))
                {
                    break;
                }
            }

            RecordCheck(result, network.GetItemCount("energy_credit") == 2,
                "3-level chain: expected 2 energy_credit, got " + network.GetItemCount("energy_credit"), log);
            RecordCheck(result, network.GetItemCount("scrap_metal") == 4,
                "3-level chain: expected 4 leftover scrap_metal, got " + network.GetItemCount("scrap_metal"), log);
            RecordCheck(result, network.GetItemCount("metal_ingot") == 0 &&
                network.GetItemCount("bottled_water") == 0,
                "3-level chain: unexpected leftover intermediates in network", log);
        }

        private static void RunCycleScenario(PhaseSelfTestResult result, List<GameItem> cleanup, ModLog log)
        {
            GameItem drive = CreateDriveWithCell(CellTier.K1, cleanup, out GameItem cell);
            InsertItemCount(cell, CellTier.K1, "scrap_metal", 10, cleanup);

            GameItem provider = CreateItem(Ae2.PATTERN_PROVIDER, cleanup);
            InstallPattern(provider, 0, MakeCraftingPattern("bottled_water", 1, "metal_ingot", 1), cleanup);
            InstallPattern(provider, 1, MakeCraftingPattern("metal_ingot", 1, "bottled_water", 1), cleanup);

            List<GameItem> candidates = new List<GameItem> { drive, provider };
            NetworkStorage network = new NetworkStorage();
            network.RebuildFrom(candidates);

            CraftingPlan plan = CraftingJobs.BuildPlanForTest("metal_ingot", 1, candidates, network);
            RecordCheck(result, plan != null && !plan.Ok && plan.HasCycle &&
                plan.ErrorKey == Ae2.UI_JOB_ERROR_CYCLE_KEY,
                "cycle: expected cycle rejection, got ok=" + plan?.Ok + " err=" + plan?.ErrorKey, log);
            RecordCheck(result, network.GetItemCount("scrap_metal") == 10,
                "cycle: stock was modified during failed plan", log);
        }

        private static void RunMissingMaterialsScenario(PhaseSelfTestResult result, List<GameItem> cleanup,
            ModLog log)
        {
            GameGridInventory cpuGrid = new GameGridInventory(6, 6);
            GameItem cpuUnit = CreateCpuUnit(CellTier.K4, cleanup);
            PlaceGrid(cpuGrid, cpuUnit, 0, 0);

            GameItem drive = CreateDriveWithCell(CellTier.K4, cleanup, out GameItem cell);
            InsertItemCount(cell, CellTier.K4, "scrap_metal", 3, cleanup); // need 4 for 1 metal_ingot via 2 bottled_water

            GameItem provider = CreateItem(Ae2.PATTERN_PROVIDER, cleanup);
            InstallPattern(provider, 0, MakeCraftingPattern("scrap_metal", 2, "bottled_water", 1), cleanup);
            InstallPattern(provider, 1, MakeCraftingPattern("bottled_water", 2, "metal_ingot", 1), cleanup);

            List<GameItem> candidates = new List<GameItem> { cpuUnit, drive, provider };
            NetworkStorage network = new NetworkStorage();
            network.RebuildFrom(candidates);

            CraftingPlan plan = CraftingJobs.BuildPlanForTest("metal_ingot", 1, candidates, network);
            RecordCheck(result, plan != null && plan.Ok && plan.HasMissing && plan.MissingItems.Count == 1 &&
                plan.MissingItems[0].Id == "scrap_metal" && plan.MissingItems[0].Required == 1,
                "missing: expected 1 missing scrap_metal", log);

            JobSubmitResult submit = CraftingJobs.SubmitForTest("metal_ingot", 1, candidates, network);
            RecordCheck(result, submit != null && !submit.Ok,
                "missing: submit should be refused when leaf materials are missing", log);
            RecordCheck(result, network.GetItemCount("scrap_metal") == 3,
                "missing: stock must not be consumed on refused submit", log);
        }

        private static void RunByproductReuseScenario(PhaseSelfTestResult result, List<GameItem> cleanup,
            ModLog log)
        {
            GameGridInventory cpuGrid = new GameGridInventory(6, 6);
            GameItem cpuUnit = CreateCpuUnit(CellTier.K4, cleanup);
            PlaceGrid(cpuGrid, cpuUnit, 0, 0);

            GameItem drive = CreateDriveWithCell(CellTier.K4, cleanup, out GameItem cell);
            InsertItemCount(cell, CellTier.K4, "scrap_metal", 4, cleanup);

            // Step 0: 2 scrap_metal -> 1 bottled_water (primary) + 1 metal_ingot (byproduct)
            PatternData p0 = new PatternData
            {
                v = Ae2.JSON_VERSION,
                kind = Ae2.PATTERN_KIND_CRAFTING,
                primary = 0,
            };
            p0.inputs.Add(new StackSpec { id = "scrap_metal", n = 2 });
            p0.outputs.Add(new StackSpec { id = "bottled_water", n = 1 });
            p0.outputs.Add(new StackSpec { id = "metal_ingot", n = 1 });

            // Step 1: 1 bottled_water + 1 metal_ingot -> 1 energy_credit
            PatternData p1 = new PatternData
            {
                v = Ae2.JSON_VERSION,
                kind = Ae2.PATTERN_KIND_CRAFTING,
                primary = 0,
            };
            p1.inputs.Add(new StackSpec { id = "bottled_water", n = 1 });
            p1.inputs.Add(new StackSpec { id = "metal_ingot", n = 1 });
            p1.outputs.Add(new StackSpec { id = "energy_credit", n = 1 });

            GameItem provider = CreateItem(Ae2.PATTERN_PROVIDER, cleanup);
            InstallPattern(provider, 0, p0, cleanup);
            InstallPattern(provider, 1, p1, cleanup);

            List<GameItem> candidates = new List<GameItem> { cpuUnit, drive, provider };
            NetworkStorage network = new NetworkStorage();
            network.RebuildFrom(candidates);

            CraftingPlan plan = CraftingJobs.BuildPlanForTest("energy_credit", 2, candidates, network);
            RecordCheck(result, plan != null && plan.Ok && !plan.HasMissing,
                "byproduct: planner should reuse metal_ingot byproduct without missing items", log);

            JobSubmitResult submit = CraftingJobs.SubmitForTest("energy_credit", 2, candidates, network);
            RecordCheck(result, submit != null && submit.Ok,
                "byproduct: submit failed (" + (submit?.ErrorKey ?? "null") + ")", log);

            for (int tick = 0; tick < 10; tick++)
            {
                if (!CraftingJobs.RunTickForTest(candidates, network, log))
                {
                    break;
                }
            }

            RecordCheck(result, network.GetItemCount("energy_credit") == 2 &&
                network.GetItemCount("scrap_metal") == 0,
                "byproduct: expected 2 energy_credit and 0 scrap_metal", log);
        }

        private static void RunMidJobCancelScenario(PhaseSelfTestResult result, List<GameItem> cleanup,
            ModLog log)
        {
            GameGridInventory cpuGrid = new GameGridInventory(6, 6);
            GameItem cpuUnit = CreateCpuUnit(CellTier.K4, cleanup);
            PlaceGrid(cpuGrid, cpuUnit, 0, 0); // parallelism = 1 (1 craft per tick)

            GameItem drive = CreateDriveWithCell(CellTier.K4, cleanup, out GameItem cell);
            InsertItemCount(cell, CellTier.K4, "scrap_metal", 4, cleanup);

            GameItem provider = CreateItem(Ae2.PATTERN_PROVIDER, cleanup);
            InstallPattern(provider, 0, MakeCraftingPattern("scrap_metal", 2, "bottled_water", 1), cleanup);
            InstallPattern(provider, 1, MakeCraftingPattern("bottled_water", 2, "metal_ingot", 1), cleanup);

            List<GameItem> candidates = new List<GameItem> { cpuUnit, drive, provider };
            NetworkStorage network = new NetworkStorage();
            network.RebuildFrom(candidates);

            JobSubmitResult submit = CraftingJobs.SubmitForTest("metal_ingot", 1, candidates, network);
            RecordCheck(result, submit != null && submit.Ok, "cancel: submit failed", log);

            // Tick 1: crafts 1 bottled_water (parallelism=1), still waiting for 2nd bottled_water + metal_ingot.
            CraftingJobs.RunTickForTest(candidates, network, log);
            bool cancelled = CraftingJobs.CancelJobForTest(candidates, network, submit.Job.id, "test cancel");
            RecordCheck(result, cancelled, "cancel: CancelJobForTest returned false", log);
            RecordCheck(result, network.GetItemCount("scrap_metal") == 2 &&
                network.GetItemCount("bottled_water") == 1,
                "cancel: expected 2 untouched scrap_metal + 1 refunded bottled_water, got scrap=" +
                network.GetItemCount("scrap_metal") + " water=" + network.GetItemCount("bottled_water"), log);
        }

        private static void RunExactStateScenario(PhaseSelfTestResult result, List<GameItem> cleanup,
            ModLog log)
        {
            GameGridInventory cpuGrid = new GameGridInventory(6, 6);
            GameItem cpuUnit = CreateCpuUnit(CellTier.K4, cleanup);
            PlaceGrid(cpuGrid, cpuUnit, 0, 0);

            GameItem drive = CreateDriveWithCell(CellTier.K4, cleanup, out GameItem cell);

            // Variant A: normal scrap_metal
            GameItem plain = CreateItem("scrap_metal", cleanup);
            ItemSnapshot plainSnap = SnapshotCodec.Capture(plain);
            CellStore.TryAddItem(cell, CellTier.K4, plainSnap, 3, out _);

            // Variant B: tagged scrap_metal (distinct stateKey)
            GameItem special = CreateItem("scrap_metal", cleanup);
            special.ModifyTag("AE2_TEST_GRADE", t => t.Enable().SetInt(99));
            ItemSnapshot specialSnap = SnapshotCodec.Capture(special);
            string specialKey = CellStore.VariantKey(specialSnap);
            CellStore.TryAddItem(cell, CellTier.K4, specialSnap, 2, out _);

            PatternData exactPattern = new PatternData
            {
                v = Ae2.JSON_VERSION,
                kind = Ae2.PATTERN_KIND_CRAFTING,
                primary = 0,
            };
            exactPattern.inputs.Add(new StackSpec
            {
                id = "scrap_metal",
                n = 2,
                exact = true,
                stateKey = specialKey,
            });
            exactPattern.outputs.Add(new StackSpec { id = "metal_ingot", n = 1 });

            GameItem provider = CreateItem(Ae2.PATTERN_PROVIDER, cleanup);
            InstallPattern(provider, 0, exactPattern, cleanup);

            List<GameItem> candidates = new List<GameItem> { cpuUnit, drive, provider };
            NetworkStorage network = new NetworkStorage();
            network.RebuildFrom(candidates);

            JobSubmitResult submit = CraftingJobs.SubmitForTest("metal_ingot", 1, candidates, network);
            RecordCheck(result, submit != null && submit.Ok, "exact: submit failed", log);

            for (int tick = 0; tick < 5; tick++)
            {
                if (!CraftingJobs.RunTickForTest(candidates, network, log))
                {
                    break;
                }
            }

            RecordCheck(result, network.GetItemCount("metal_ingot") == 1,
                "exact: expected 1 metal_ingot", log);
            RecordCheck(result, network.GetItemCount("scrap_metal", specialKey) == 0 &&
                network.GetItemCount("scrap_metal") == 3,
                "exact: expected only special variant consumed (3 plain remaining)", log);
        }

        private static void RunProcessingCancelAndCanonicalScenario(PhaseSelfTestResult result,
            List<GameItem> cleanup, ModLog log)
        {
            string legacyJson =
                "{\"v\":1,\"kind\":\"processing\",\"inputs\":[{\"id\":\"scrap_metal\",\"n\":2,\"exact\":false,\"fluid\":null}],\"outputs\":[{\"id\":\"metal_ingot\",\"n\":1,\"exact\":false,\"fluid\":null}],\"primary\":0}";
            string phase9Json =
                "{\"v\":1,\"kind\":\"processing\",\"inputs\":[{\"id\":\"scrap_metal\",\"n\":2,\"exact\":false,\"stateKey\":null,\"fluid\":null}],\"outputs\":[{\"id\":\"metal_ingot\",\"n\":1,\"exact\":false,\"stateKey\":null,\"fluid\":null}],\"primary\":0}";
            RecordCheck(result, PatternDataCodec.AreEquivalent(legacyJson, phase9Json),
                "canonical: legacy 170-char pattern JSON must match Phase-9 stateKey:null JSON", log);

            GameGridInventory cpuGrid = new GameGridInventory(6, 6);
            GameItem cpuUnit = CreateCpuUnit(CellTier.K4, cleanup);
            PlaceGrid(cpuGrid, cpuUnit, 0, 0);

            GameItem drive = CreateDriveWithCell(CellTier.K4, cleanup, out GameItem cell);
            InsertItemCount(cell, CellTier.K4, "scrap_metal", 4, cleanup);

            GameItem provider = CreateItem(Ae2.PATTERN_PROVIDER, cleanup);
            GameItem furnace = CreateItem("furnace", cleanup);
            GameItem battery = CreateItem("energy_credit", cleanup);
            if (battery != null)
            {
                battery.ModifyTag(PowerHelper.POWER_SOURCE_ITEM_ENERGY, t => t.Enable().SetInt(77));
            }

            GameSlotInventory batterySlot = MachineHelper.GetBatterySlot(furnace);
            RecordCheck(result, batterySlot != null && GraphUtils.TryAcceptAll(batterySlot, battery) == 0,
                "proc-cancel: failed to insert battery into furnace", log);

            bool hasMachineSlot = PatternProvider.TryGetMachineSlot(provider, out ProviderSlotInventory machineSlot);
            RecordCheck(result, hasMachineSlot && GraphUtils.TryAcceptAll(machineSlot, furnace) == 0,
                "proc-cancel: failed to insert furnace into provider", log);

            PatternData procPattern = new PatternData
            {
                v = Ae2.JSON_VERSION,
                kind = Ae2.PATTERN_KIND_PROCESSING,
                primary = 0,
            };
            procPattern.inputs.Add(new StackSpec { id = "scrap_metal", n = 2 });
            procPattern.outputs.Add(new StackSpec { id = "metal_ingot", n = 1 });
            InstallPattern(provider, 0, procPattern, cleanup);

            RecordCheck(result, ProviderLogic.SlotMatchesPattern(provider, 0, legacyJson) &&
                ProviderLogic.SlotMatchesPattern(provider, 0, phase9Json),
                "proc-cancel: SlotMatchesPattern must accept both legacy and Phase-9 JSON", log);

            List<GameItem> candidates = new List<GameItem> { cpuUnit, drive, provider };
            NetworkStorage network = new NetworkStorage();
            network.RebuildFrom(candidates);

            JobSubmitResult submit = CraftingJobs.SubmitForTest("metal_ingot", 1, candidates, network);
            RecordCheck(result, submit != null && submit.Ok && submit.Job != null,
                "proc-cancel: submit failed (" + (submit?.ErrorKey ?? "null") + ")", log);

            // Simulate ticker pushing ONLY the claimed slot 0.
            ProviderLogic.RunProviderTick(network, provider, log, 1, new HashSet<int> { 0 });
            ProviderLogic.TryReadSlotState(provider, 0, out ProviderSlotState pushedState);
            RecordCheck(result, pushedState != null &&
                string.Equals(pushedState.state, Ae2.PROVIDER_STATE_WAITING, StringComparison.Ordinal),
                "proc-cancel: expected slot 0 to be waiting after push", log);
            RecordCheck(result, network.GetItemCount("scrap_metal") == 2,
                "proc-cancel: expected 2 scrap_metal left in network after push", log);

            // Cancel the processing job: slot must return to idle, inputs refunded, battery untouched.
            bool cancelled = CraftingJobs.CancelJobForTest(candidates, network, submit.Job.id, "test cancel");
            RecordCheck(result, cancelled, "proc-cancel: CancelJobForTest returned false", log);

            ProviderLogic.TryReadSlotState(provider, 0, out ProviderSlotState afterCancel);
            RecordCheck(result, afterCancel != null &&
                string.Equals(afterCancel.state, Ae2.PROVIDER_STATE_IDLE, StringComparison.Ordinal),
                "proc-cancel: slot 0 stayed " + (afterCancel?.state ?? "null") + " after cancel", log);
            RecordCheck(result, network.GetItemCount("scrap_metal") == 4,
                "proc-cancel: expected 4 scrap_metal after cancel refund, got " +
                network.GetItemCount("scrap_metal"), log);
            RecordCheck(result, batterySlot != null && batterySlot.childItem != null &&
                batterySlot.childItem.GetTagReadonly(PowerHelper.POWER_SOURCE_ITEM_ENERGY).GetInt() == 77,
                "proc-cancel: furnace battery was altered or lost during push/cancel", log);

            // A subsequent ticker pass with no claimed push slots must NOT re-push slot 0.
            ProviderLogic.RunProviderTick(network, provider, log, 1, new HashSet<int>());
            ProviderLogic.TryReadSlotState(provider, 0, out ProviderSlotState afterIdleTick);
            RecordCheck(result, afterIdleTick != null &&
                string.Equals(afterIdleTick.state, Ae2.PROVIDER_STATE_IDLE, StringComparison.Ordinal),
                "proc-cancel: idle slot 0 was unexpectedly auto-re-pushed after cancel", log);

            // Immediate re-submission must succeed (no stale provider_busy).
            JobSubmitResult resubmit = CraftingJobs.SubmitForTest("metal_ingot", 1, candidates, network);
            RecordCheck(result, resubmit != null && resubmit.Ok && resubmit.Job != null,
                "proc-cancel: re-submit failed (" + (resubmit?.ErrorKey ?? "null") + ")", log);

            // Removing the pattern while waiting must reset the slot to idle.
            ProviderLogic.RunProviderTick(network, provider, log, 1, new HashSet<int> { 0 });
            if (PatternProvider.TryGetSlots(provider, out List<ProviderSlotInventory> slots))
            {
                foreach (ProviderSlotInventory s in slots)
                {
                    if (s != null && s.Kind == ProviderSlotKind.Pattern && s.Index == 0 && s.childItem != null)
                    {
                        s.Expel(s.childItem);
                        break;
                    }
                }
            }

            ProviderLogic.TryReadSlotState(provider, 0, out ProviderSlotState afterRemove);
            RecordCheck(result, afterRemove != null &&
                string.Equals(afterRemove.state, Ae2.PROVIDER_STATE_IDLE, StringComparison.Ordinal),
                "proc-cancel: removing pattern from waiting slot did not reset it to idle", log);
        }

        private static void RunProviderMachinePersistenceScenario(PhaseSelfTestResult result,
            List<GameItem> cleanup, ModLog log)
        {
            GameItem provider = CreateItem(Ae2.PATTERN_PROVIDER, cleanup);
            GameItem furnace = CreateItem("furnace", cleanup);
            GameItem battery = CreateItem("energy_credit", cleanup);
            if (provider == null || furnace == null || battery == null)
            {
                RecordCheck(result, false, "persist: failed to create provider/furnace/battery", log);
                return;
            }

            furnace.ModifyTag("AE2_TEST_MACHINE_TAG", t => t.Enable().SetInt(42));
            battery.ModifyTag(PowerHelper.POWER_SOURCE_ITEM_ENERGY, t => t.Enable().SetInt(73));

            GameSlotInventory batterySlot = MachineHelper.GetBatterySlot(furnace);
            GameGridInventory moduleInv = MachineHelper.GetModuleInv(furnace);
            RecordCheck(result, batterySlot != null && GraphUtils.TryAcceptAll(batterySlot, battery) == 0,
                "persist: failed to insert battery into furnace", log);

            HashSet<GameInventory> protectedInvs = ProviderLogic.CollectProtectedMachineInventories(furnace);
            RecordCheck(result, protectedInvs.Contains(batterySlot) &&
                (moduleInv == null || protectedInvs.Contains(moduleInv)),
                "persist: furnace battery/module inventories must be excluded from provider recipe slots", log);

            bool hasMachineSlot = PatternProvider.TryGetMachineSlot(provider, out ProviderSlotInventory machineSlot);
            RecordCheck(result, hasMachineSlot && GraphUtils.TryAcceptAll(machineSlot, furnace) == 0,
                "persist: failed to insert furnace into provider", log);

            // Verify unbroken .parent and .parents chain from provider layout to contentWindow.
            ProviderLayout layoutNode = provider.contentWindow?.child as ProviderLayout;
            RecordCheck(result, layoutNode != null &&
                ReferenceEquals(layoutNode.parent, provider.contentWindow) &&
                layoutNode.parents.Contains(provider.contentWindow),
                "persist: ProviderLayout.parent must point to provider.contentWindow", log);

            // Round-trip through the game's real SaveManager.EncodeNodes / DecodeNodes.
            List<SaveItemNode> encoded = SaveManager.EncodeNodes(provider);
            GameItem decodedProvider = SaveManager.DecodeNodes(encoded);
            if (decodedProvider != null)
            {
                cleanup.Add(decodedProvider);
            }

            GameItem decodedFurnace = PatternProvider.GetMachine(decodedProvider);
            GameSlotInventory decodedBatterySlot = decodedFurnace != null
                ? MachineHelper.GetBatterySlot(decodedFurnace)
                : null;
            GameItem decodedBattery = decodedBatterySlot != null ? decodedBatterySlot.childItem : null;
            int decodedTag = decodedFurnace != null
                ? decodedFurnace.GetTagReadonly("AE2_TEST_MACHINE_TAG").GetInt()
                : 0;
            int decodedEnergy = decodedBattery != null
                ? decodedBattery.GetTagReadonly(PowerHelper.POWER_SOURCE_ITEM_ENERGY).GetInt()
                : -1;

            RecordCheck(result, decodedFurnace != null &&
                string.Equals(decodedFurnace.identifier, "furnace", StringComparison.Ordinal),
                "persist: decoded provider lost its furnace", log);
            RecordCheck(result, decodedTag == 42,
                "persist: decoded furnace lost custom state tag (got " + decodedTag + ")", log);
            RecordCheck(result, decodedBattery != null &&
                string.Equals(decodedBattery.identifier, "energy_credit", StringComparison.Ordinal) &&
                decodedEnergy == 73,
                "persist: decoded furnace lost its battery or energy (energy=" + decodedEnergy + ")", log);
        }

        // power/config/stress

        public static PhaseSelfTestResult RunPhase10Test(ModLog log)
        {
            PhaseSelfTestResult result = new PhaseSelfTestResult();
            List<GameItem> cleanup = new List<GameItem>();

            try
            {
                // Scenario 1: Power pool gating, drain, depletion, recovery & config toggle
                Ae2Config.PowerEnabledOverride = true;
                Ae2Config.UsageMultiplierOverride = 1.0f;

                GameItem drive = CreateDriveWithCell(CellTier.K256, cleanup, out GameItem cell256);
                List<GameItem> noController = new List<GameItem> { drive };
                RecordCheck(result, !NetworkPower.IsOnline(noController),
                    "power: should be offline with power_enabled=true and no controller", log);

                Ae2Config.PowerEnabledOverride = false;
                RecordCheck(result, NetworkPower.IsOnline(noController),
                    "power: should be online when power_enabled=false", log);

                Ae2Config.PowerEnabledOverride = true;
                GameItem controller = CreateItem(Ae2.CONTROLLER, cleanup);
                List<GameItem> withController = new List<GameItem> { drive, controller };
                RecordCheck(result, !NetworkPower.IsOnline(withController),
                    "power: unpowered controller should stay offline", log);

                bool hasSlot = Controller.TryGetBatterySlot(controller, out GameSlotInventory batSlot);
                GameItem battery = CreateItem("energy_credit", cleanup);
                RecordCheck(result, hasSlot && batSlot != null && GraphUtils.TryAcceptAll(batSlot, battery) == 0,
                    "power: failed to insert battery into controller", log);

                RecordCheck(result, NetworkPower.IsOnline(withController),
                    "power: charged battery must bring network online", log);

                bool consumed = NetworkPower.TryConsume(withController, 15, log);
                Controller.TryGetBatteryCharge(controller, out int energyAfter, out _);
                RecordCheck(result, consumed && energyAfter == 85,
                    "power: expected 85 energy after consuming 15, got " + energyAfter, log);

                // Deplete to 0 -> offline, refill -> online
                bool drained = NetworkPower.TryConsume(withController, 85, log);
                RecordCheck(result, drained && !NetworkPower.IsOnline(withController),
                    "power: 0 energy must take network offline", log);
                battery.ModifyTag("power_source_item_energy", t => t.SetInt(50));
                RecordCheck(result, NetworkPower.IsOnline(withController),
                    "power: recharged battery must bring network back online", log);

                // Scenario 2: Acquisition selection rules
                int lowRoll = 0;
                List<string> starterOffer = ItemAcquisition.SelectInventorStock(
                    new List<GameItem>(), jacksonTier: 0, () => lowRoll);
                RecordCheck(result, starterOffer.Contains(Ae2.DRIVE) &&
                    starterOffer.Contains(Ae2.TERMINAL) &&
                    starterOffer.Contains(Ae2.CONTROLLER) &&
                    starterOffer.Contains(Ae2.CELL_ITEM_1K),
                    "acquisition: starter offer missing core AE2 kit", log);

                List<GameItem> ownedCore = new List<GameItem>
                {
                    drive,
                    controller,
                    CreateItem(Ae2.TERMINAL, cleanup),
                };
                List<string> lateOffer = ItemAcquisition.SelectInventorStock(
                    ownedCore, jacksonTier: 2, () => 0);
                RecordCheck(result, lateOffer.Count >= 2 && !lateOffer.Contains(Ae2.DRIVE),
                    "acquisition: late-game offer should provide expansion/fluid items without duplicating drive", log);

                // Scenario 3: Corrupt payload resilience
                GameItem badPattern = CreateItem(Ae2.BLANK_PATTERN, cleanup);
                badPattern.ModifyTag(Ae2.AE2_PATTERN_DATA, t => t.Enable().SetString("{bad json"));
                PatternReadResult badRead = PatternDataCodec.Read(badPattern);
                RecordCheck(result, badRead.IsCorrupt && badRead.Raw == "{bad json",
                    "robustness: corrupt pattern must report IsCorrupt and preserve raw string", log);

                // Scenario 4: Performance stress benchmark (256k cell + 100 variants + O(1) lookups)
                Stopwatch sw = Stopwatch.StartNew();
                GameItem baseItem = CreateItem("scrap_metal", cleanup);
                for (int i = 0; i < 100; i++)
                {
                    baseItem.ModifyTag("AE2_STRESS_TAG", t => t.Enable().SetInt(i));
                    ItemSnapshot snap = SnapshotCodec.Capture(baseItem);
                    CellStore.TryAddItem(cell256, CellTier.K256, snap, 100, out _);
                }

                NetworkStorage stressNet = new NetworkStorage();
                stressNet.RebuildFrom(new List<GameItem> { drive });
                int totalScrap = 0;
                for (int i = 0; i < 1000; i++)
                {
                    totalScrap = stressNet.GetItemCount("scrap_metal");
                }

                sw.Stop();
                RecordCheck(result, totalScrap == 10000,
                    "stress: expected 10,000 units across 100 variants, got " + totalScrap, log);
                log?.Log("Phase 10 stress benchmark: 100 variants + rebuild + 1000 O(1) lookups in " +
                    sw.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture) + " ms");

                // Scenario 5: Houraisan Kaguya merchant, 1x2 buses, Fluid Import/Export, Traverse vs Cycle
                RunKaguyaAndBusOverhaulChecks(result, cleanup, log);
            }
            catch (Exception ex)
            {
                RecordCheck(result, false, "Power/config self-test threw " + ex.GetType().Name + ": " + ex.Message, log);
            }
            finally
            {
                Ae2Config.ClearOverrides();
                DestroyAll(cleanup);
            }

            return result;
        }

        // Kaguya & Bus overhaul checks

        private static void RunKaguyaAndBusOverhaulChecks(PhaseSelfTestResult result,
            List<GameItem> cleanup, ModLog log)
        {
            // 1. Kaguya merchant blueprint, service (cost 1000), and stock selection.
            StoreService svc = KaguyaMerchant.CreateStoreService(unlocked: true);
            RecordCheck(result, svc != null && svc.id == Ae2.SERVICE_KAGUYA &&
                svc.cost == Ae2.KaguyaServiceCost && svc.unlocked,
                "kaguya: StoreService must have id AE2_KAGUYA_SERVICE and cost 1000", log);

            List<string> kaguyaStock = KaguyaMerchant.SelectStock(new List<GameItem>(), count => 0);
            RecordCheck(result, kaguyaStock.Count >= 6 &&
                kaguyaStock.Contains(Ae2.CONTROLLER) &&
                kaguyaStock.Contains(Ae2.DRIVE) &&
                kaguyaStock.Contains(Ae2.BLANK_PATTERN),
                "kaguya: SelectStock must offer balanced AE2 machines, buses, components & patterns", log);

            StoreClient kaguyaClient = KaguyaMerchant.CreateClient();
            RecordCheck(result, kaguyaClient != null &&
                kaguyaClient.identifier == Ae2.CLIENT_KAGUYA &&
                kaguyaClient.spriteName == Ae2.SPRITE_KAGUYA &&
                kaguyaClient.clientIntent == StoreClient.ClientIntent.SELL,
                "kaguya: StoreClient blueprint mismatch", log);

            // 2. All 4 I/O buses are 1x2.
            string[] busIds = { Ae2.IMPORT_BUS, Ae2.EXPORT_BUS, Ae2.FLUID_IMPORT_BUS, Ae2.FLUID_EXPORT_BUS };
            for (int i = 0; i < busIds.Length; i++)
            {
                GameItem b = CreateItem(busIds[i], cleanup);
                bool okShape = b != null && b.shape != null && b.shape.width == 1 && b.shape.height == 2;
                RecordCheck(result, okShape, "bus-1x2: " + busIds[i] + " must have 1x2 shape", log);
            }

            // 3. Fluid Import/Export Bus directly targeting a standalone fluid container (water_jug).
            GameItem fluidDrive = CreateItem(Ae2.DRIVE, cleanup);
            GameItem fluidCell = CreateItem(Ae2.CELL_FLUID_16K, cleanup);
            Drive.TryGetCellSlots(fluidDrive, out List<CellSlotInventory> fluidSlots);
            if (fluidSlots != null && fluidSlots.Count > 0)
            {
                GraphUtils.TryAcceptAll(fluidSlots[0], fluidCell);
            }

            GameItem jug = CreateItem(Ae2.GAME_WATER_JUG, cleanup);
            GameItem fluidImport = CreateItem(Ae2.FLUID_IMPORT_BUS, cleanup);
            GameItem fluidExport = CreateItem(Ae2.FLUID_EXPORT_BUS, cleanup);

            if (jug != null && fluidImport != null && fluidExport != null && jug.IsTag(WaterHelper.LIQUID_CONTAINER_TAG))
            {
                WaterHelper.AddLiquid(jug, "water", 1000000); // 1000 mL
                List<GameItem> fluidWorld = new List<GameItem> { fluidDrive, jug, fluidImport, fluidExport };
                NetworkStorage fluidNet = new NetworkStorage();
                fluidNet.RebuildFrom(fluidWorld);

                TargetStorage directJug = TargetResolver.Resolve(TargetResolver.ItemTarget(jug.uniqueId), fluidImport, fluidWorld);
                RecordCheck(result, directJug.IsValid && directJug.IsDirectLiquidContainer,
                    "fluid-bus: standalone water_jug must resolve as direct liquid container target", log);

                BusConfig impCfg = new BusConfig
                {
                    target = TargetResolver.ItemTarget(jug.uniqueId),
                    transferMode = Ae2.BUS_TRANSFER_TRAVERSE,
                    marked = new List<BusMarkedEntry> { new BusMarkedEntry { id = "water", amount = 500 } },
                };
                BusConfigCodec.Write(fluidImport, impCfg);
                long pulledUL = BusLogic.RunFluidImportBus(fluidNet, fluidImport, fluidWorld, log);
                RecordCheck(result, pulledUL == 500000L,
                    "fluid-bus: FluidImportBus expected 500000 uL pulled, got " + pulledUL, log);

                BusConfig expCfg = new BusConfig
                {
                    target = TargetResolver.ItemTarget(jug.uniqueId),
                    transferMode = Ae2.BUS_TRANSFER_TRAVERSE,
                    marked = new List<BusMarkedEntry> { new BusMarkedEntry { id = "water", amount = 250 } },
                };
                BusConfigCodec.Write(fluidExport, expCfg);
                long pushedUL = BusLogic.RunFluidExportBus(fluidNet, fluidExport, fluidWorld, log);
                RecordCheck(result, pushedUL == 250000L,
                    "fluid-bus: FluidExportBus expected 250000 uL pushed, got " + pushedUL, log);
            }

            // 4. Item Export Bus Traverse vs Cycle mode semantics.
            GameItem itemDrive = CreateDriveWithCell(CellTier.K16, cleanup, out GameItem itemCell);
            GameItem scrap = CreateItem("scrap_metal", cleanup);
            GameItem ingot = CreateItem("metal_ingot", cleanup);
            GameItem targetBox = CreateOwnedTestContainer(cleanup);
            GameItem exportBus = CreateItem(Ae2.EXPORT_BUS, cleanup);

            if (itemDrive != null && itemCell != null && scrap != null && ingot != null &&
                targetBox != null && exportBus != null)
            {
                CellStore.TryAddItem(itemCell, CellTier.K16, SnapshotCodec.Capture(scrap), 12, out _);
                CellStore.TryAddItem(itemCell, CellTier.K16, SnapshotCodec.Capture(ingot), 12, out _);

                List<GameItem> world = new List<GameItem> { itemDrive, targetBox, exportBus };
                NetworkStorage net = new NetworkStorage();
                net.RebuildFrom(world);

                // Traverse: must exhaust scrap_metal (5, 5, 2) before touching metal_ingot.
                BusConfig traverseCfg = new BusConfig
                {
                    target = TargetResolver.ItemTarget(targetBox.uniqueId),
                    transferMode = Ae2.BUS_TRANSFER_TRAVERSE,
                    marked = new List<BusMarkedEntry>
                    {
                        new BusMarkedEntry { id = "scrap_metal", amount = 5 },
                        new BusMarkedEntry { id = "metal_ingot", amount = 5 },
                    },
                };
                BusConfigCodec.Write(exportBus, traverseCfg);

                int t1 = BusLogic.RunExportBus(net, exportBus, world, log, out _);
                int t2 = BusLogic.RunExportBus(net, exportBus, world, log, out _);
                int t3 = BusLogic.RunExportBus(net, exportBus, world, log, out _);
                int ingotBefore4 = net.GetItemCount("metal_ingot");
                int t4 = BusLogic.RunExportBus(net, exportBus, world, log, out _);
                int ingotAfter4 = net.GetItemCount("metal_ingot");

                RecordCheck(result, t1 == 5 && t2 == 5 && t3 == 2 && ingotBefore4 == 12 && t4 == 5 && ingotAfter4 == 7,
                    "bus-traverse: expected (5,5,2 scrap then 5 ingot), got t=(" + t1 + "," + t2 + "," + t3 + "," + t4 +
                    ") ingot=(" + ingotBefore4 + "->" + ingotAfter4 + ")", log);

                // Cycle: refill scrap_metal to 10; tick 1 moves scrap, tick 2 moves ingot.
                CellStore.TryAddItem(itemCell, CellTier.K16, SnapshotCodec.Capture(scrap), 10, out _);
                net.RebuildFrom(world);
                BusConfig cycleCfg = new BusConfig
                {
                    target = TargetResolver.ItemTarget(targetBox.uniqueId),
                    transferMode = Ae2.BUS_TRANSFER_CYCLE,
                    roundRobin = 0,
                    marked = new List<BusMarkedEntry>
                    {
                        new BusMarkedEntry { id = "scrap_metal", amount = 3 },
                        new BusMarkedEntry { id = "metal_ingot", amount = 3 },
                    },
                };
                BusConfigCodec.Write(exportBus, cycleCfg);

                int scrapBeforeC1 = net.GetItemCount("scrap_metal");
                int ingotBeforeC1 = net.GetItemCount("metal_ingot");
                BusLogic.RunExportBus(net, exportBus, world, log, out _);
                int scrapAfterC1 = net.GetItemCount("scrap_metal");
                int ingotAfterC1 = net.GetItemCount("metal_ingot");
                BusLogic.RunExportBus(net, exportBus, world, log, out _);
                int scrapAfterC2 = net.GetItemCount("scrap_metal");
                int ingotAfterC2 = net.GetItemCount("metal_ingot");

                RecordCheck(result,
                    (scrapBeforeC1 - scrapAfterC1) == 3 && (ingotBeforeC1 - ingotAfterC1) == 0 &&
                    (scrapAfterC1 - scrapAfterC2) == 0 && (ingotAfterC1 - ingotAfterC2) == 3,
                    "bus-cycle: expected tick1=scrap(3), tick2=ingot(3)", log);
            }
        }

        private static GameItem CreateOwnedTestContainer(List<GameItem> cleanup)
        {
            GameItem container = ItemDirectory.CreateEmptyItem("ae2_test_bus_box");
            if (container == null)
            {
                return null;
            }

            container.EnableTag(ContainerHelper.CONTAINER_TAG);
            PixelWindow win = new PixelWindow(false, null, WindowStyle.Machinery);
            GameGridInventory grid = new GameGridInventory(8, 8);
            grid.maxSlotAmountItemFunc = (GameItem _, GameInventory _, SlotMarker _) => 1000;
            win.Attach(grid);
            container.SetContentWindow(win);
            GeneralHelper.SetItemOwned(container, true);
            if (container.uniqueId == 0 && PlayerStore.Instance != null)
            {
                container.uniqueId = PlayerStore.Instance.GetUniqueID();
            }

            cleanup.Add(container);
            return container;
        }

        // fixture helpers

        private static void RecordCheck(PhaseSelfTestResult result, bool condition, string message, ModLog log)
        {
            result.Checks++;
            if (!condition)
            {
                result.MismatchCount++;
                result.Failures.Add(message);
                log?.Warning("FAIL: " + message);
            }
        }

        private static GameItem CreateItem(string id, List<GameItem> cleanup)
        {
            GameItem item = DirectoryMaster.Item(id, isOwned: true);
            if (item != null)
            {
                cleanup.Add(item);
            }

            return item;
        }

        private static GameItem CreateCpuUnit(CellTier tier, List<GameItem> cleanup)
        {
            GameItem unit = CreateItem(Ae2.CRAFTING_UNIT, cleanup);
            GameItem comp = CreateItem(CellTiers.ComponentIdentifier(tier), cleanup);
            CraftingComponentSlot slot = CraftingUnit.GetContentSlot(unit);
            if (unit != null && comp != null && slot != null)
            {
                GraphUtils.TryAcceptAll(slot, comp);
            }

            return unit;
        }

        private static GameItem CreateDriveWithCell(CellTier tier, List<GameItem> cleanup, out GameItem cell)
        {
            GameItem drive = CreateItem(Ae2.DRIVE, cleanup);
            string cellId = tier == CellTier.K256 ? Ae2.CELL_ITEM_256K
                : (tier == CellTier.K16 ? Ae2.CELL_ITEM_16K
                    : (tier == CellTier.K4 ? Ae2.CELL_ITEM_4K : Ae2.CELL_ITEM_1K));
            cell = CreateItem(cellId, cleanup);
            if (drive != null && cell != null &&
                Drive.TryGetCellSlots(drive, out List<CellSlotInventory> slots) &&
                slots != null && slots.Count > 0)
            {
                GraphUtils.TryAcceptAll(slots[0], cell);
            }

            return drive;
        }

        private static void InsertItemCount(GameItem cell, CellTier tier, string itemId, int count,
            List<GameItem> cleanup)
        {
            GameItem probe = CreateItem(itemId, cleanup);
            if (probe == null || cell == null)
            {
                return;
            }

            ItemSnapshot snap = SnapshotCodec.Capture(probe);
            CellStore.TryAddItem(cell, tier, snap, count, out _);
        }

        private static PatternData MakeCraftingPattern(string inId, int inCount, string outId, int outCount)
        {
            PatternData p = new PatternData
            {
                v = Ae2.JSON_VERSION,
                kind = Ae2.PATTERN_KIND_CRAFTING,
                primary = 0,
            };
            p.inputs.Add(new StackSpec { id = inId, n = inCount });
            p.outputs.Add(new StackSpec { id = outId, n = outCount });
            return p;
        }

        private static void InstallPattern(GameItem provider, int slotIndex, PatternData data,
            List<GameItem> cleanup)
        {
            GameItem pattern = CreateItem(Ae2.BLANK_PATTERN, cleanup);
            if (pattern == null || provider == null)
            {
                return;
            }

            PatternDataCodec.TryWrite(pattern, data, out _);
            if (PatternProvider.TryGetSlots(provider, out List<ProviderSlotInventory> slots) && slots != null)
            {
                for (int i = 0; i < slots.Count; i++)
                {
                    if (slots[i] != null && slots[i].Kind == ProviderSlotKind.Pattern &&
                        slots[i].Index == slotIndex)
                    {
                        GraphUtils.TryAcceptAll(slots[i], pattern);
                        break;
                    }
                }
            }
        }

        private static void PlaceGrid(GameGridInventory grid, GameItem item, int x, int y)
        {
            if (grid == null || item == null)
            {
                return;
            }

            item.modifiedShape = new GridShapeBuilder(item.shape).SetPosition(x, y).Build();
            grid.UncheckedAccept(item);
        }

        private static void DestroyAll(List<GameItem> items)
        {
            for (int i = items.Count - 1; i >= 0; i--)
            {
                try
                {
                    items[i]?.Destroy();
                }
                catch (Exception)
                {
                    // Already destroyed.
                }
            }
        }
    }
}
