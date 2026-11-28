using System;
using System.Collections.Generic;
using System.Globalization;
using AE2DeepSpace.Core;
using AE2DeepSpace.Items;
using AE2DeepSpace.UI;
using UnityEngine;
using UnityEngine.EventSystems;

namespace AE2DeepSpace
{
    /// <summary>
    /// Mod entry point for AE2 Deep Space: registers all 27 ME network items, tooltips,
    /// configuration, power & acquisition hooks, nightly automation, and F9 diagnostic/self-test commands.
    /// </summary>
    public class ModEntry : IMod
    {
        private ModLog log;

        public void Init(ModManifest manifest)
        {
            log = new ModLog(manifest);
            // CellStore/CellStorage are static services; give them the manifest-scoped log so payload
            // corruption and refusal reasons are reported through ModLog, never Debug.Log.
            CellStore.Log = log;
            // disassembly reports its localized success/failure lines through the same log.
            CellDisassembly.Log = log;
            // crafting-unit disassembly and recursive crafting jobs share this log.
            CraftingDisassembly.Log = log;
            CraftingJobs.Log = log;
            // one-time diagnostics for TMP elements still on a non-CJK font.
            UI.UiText.Log = log;
            // & persisted terminal preferences & gameplay config (ModConfig).
            UI.TerminalSettings.Initialize(manifest.ID);
            Ae2Config.Initialize(manifest.ID);
            log.Log("AE2 Deep Space initializing (v" + manifest.ModVersion + ")");
        }

        public void OnEnable()
        {
            ModHook.OnModItemDirectoryInit += OnItemDirectoryInit;
            ModHook.OnCreateTooltipLate += OnCreateTooltipLate;
            ModHook.OnGameLoadedEarly += OnGameLoadedEarly;
            ModHook.OnGameLoadedLate += OnGameLoadedLate;

            // Localization is not loaded during OnEnable . OnModAssetsLoaded is
            // the first hook where ModHelper.GetLocalized is guaranteed to resolve, so the F9 buttons
            // are registered there instead of with unresolvable key labels here.
            ModHook.OnModAssetsLoaded += OnModAssetsLoaded;

            // /10: nightly automation tick & normal-gameplay acquisition (loot + Dr. Jackson + Kaguya).
            NightlyTick.Attach();
            ItemAcquisition.Attach();
            KaguyaMerchant.Attach();

            log.Log("AE2 Deep Space enabled");
        }

        public void OnDisable()
        {
            ModHook.OnModItemDirectoryInit -= OnItemDirectoryInit;
            ModHook.OnCreateTooltipLate -= OnCreateTooltipLate;
            ModHook.OnGameLoadedEarly -= OnGameLoadedEarly;
            ModHook.OnGameLoadedLate -= OnGameLoadedLate;
            ModHook.OnModAssetsLoaded -= OnModAssetsLoaded;
            CraftingCpu.SuppressMembershipHooks = false;

            // stop listening to sleep/wake/inventor hooks and drop import sink bindings.
            NightlyTick.Detach();
            ItemAcquisition.Detach();
            KaguyaMerchant.Detach();

            // removes every button registered with this source (mod id).
            ModHelper.RemoveDebugFunctions(Ae2.MOD_ID);

            // Release every live GameItem reference held by the network view.
            NetworkStorage.Current.Invalidate();

            // Drop any deferred target-change refresh queued for the unloading scene; its callback
            // becomes a no-op through the generation check.
            NetworkStorage.ResetRefreshScheduling();

            // The terminal holds UI handles only, but they belong to the unloading scene.
            UI.TerminalWindow.Reset();
            UI.BusWindow.Reset();
            UI.PatternEditorWindow.Reset();

            // stop listening for Unity log lines (font diagnostics).
            UI.UiText.DetachDiagnostics();

            // stop the shared controller light ticker (its coroutine also exits through the
            // generation check and is stopped by the mod loader).
            Controller.StopTicker();

            // stop the continuous provider ticker and forget pending provider ids.
            ProviderTicker.Stop();
            BusTicker.Stop();

            // drop the job engine's probe/snapshot caches and test seams.
            CraftingJobs.ResetSession();

            log?.Log("AE2 Deep Space disabled");
        }

        // registration is safe during main-menu item-directory init.
        private void OnItemDirectoryInit(ModItemDirectory directory)
        {
            int registered = ItemFactory.RegisterAll(directory, log);
            log.Log("Registered " + registered + " AE2 items");
        }

        // and J / 213843.
        private void OnCreateTooltipLate(RichTextBuilder builder, GameItem item)
        {
            if (SaveManager.IsDecoding)
            {
                return;
            }
            if (builder == null || item == null || item.modifiedState == null)
            {
                return;
            }
            if (!item.IsTag(Ae2.AE2_PART_TAG))
            {
                return;
            }

            // storage cells get real capacity/type lines. AppendTooltip renders counts only;
            // AE2_CELL_DATA is never printed. Return here so the generic tag block (which would still
            // name AE2_CELL_DATA with a <data> placeholder) is skipped for cells.
            if (item.IsTag(Ae2.AE2_CELL_TAG))
            {
                Cells.AppendTooltip(builder, item);

                // TooltipUseHelper.HandleUseTooltip only knows the base
                // game's targets, so the drag hint is added here. Held item detection:
                // ItemMouseDragHandler.current (215736), IsDraggingItem (215803), GetCurrentItem
                // (216415); GameItem.IsID (201400).
                if (IsScrewdriverHeld())
                {
                    builder.AddLine(ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.UI_CELL_TOOLTIP_DISASSEMBLE_KEY));
                }

                return;
            }

            // patterns show the compact summary normally and every exact line while Shift is
            // held. Corrupt payloads show 样板损坏 and never the raw JSON.
            if (item.IsTag(Ae2.AE2_PATTERN_TAG))
            {
                PatternItem.AppendTooltip(builder, item);
                return;
            }

            // drives summarize their installed cells (counts only, never AE2_CELL_DATA).
            if (item.IsTag(Ae2.AE2_DRIVE_TAG))
            {
                Drive.AppendTooltip(builder, item);
                return;
            }

            // the controller shows powered/unpowered plus the battery charge.
            if (item.IsTag(Ae2.AE2_CONTROLLER_TAG))
            {
                Controller.AppendTooltip(builder, item);
                return;
            }

            // the pattern provider shows status, slot counts, machine and blocking only.
            if (item.IsTag(Ae2.AE2_PROVIDER_TAG))
            {
                Items.PatternProvider.AppendTooltip(builder, item);
                return;
            }

            // crafting units show their installed component/capacity; accelerators show
            // the +1 parallel rule. The drag hint follows the same refusal rule as the screwdriver.
            if (item.IsTag(Ae2.AE2_CRAFTING_UNIT_TAG) || item.IsTag(Ae2.AE2_ACCELERATOR_TAG))
            {
                Items.CraftingUnit.AppendTooltip(builder, item);
                if (item.IsTag(Ae2.AE2_CRAFTING_UNIT_TAG) &&
                    IsScrewdriverHeld() &&
                    CraftingDisassembly.IsDisassemblable(item, out _))
                {
                    builder.AddLine(ModHelper.GetLocalized(
                        Ae2.MOD_ID, Ae2.UI_CRAFTING_UNIT_TOOLTIP_DISASSEMBLE_KEY));
                }

                return;
            }

            if (item.IsTag(Ae2.AE2_IMPORT_BUS_TAG) || item.IsTag(Ae2.AE2_EXPORT_BUS_TAG) ||
                item.IsTag(Ae2.AE2_FLUID_IMPORT_BUS_TAG) || item.IsTag(Ae2.AE2_FLUID_EXPORT_BUS_TAG))
            {
                builder.AddLine(ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.UI_BUS_TOOLTIP_HINT_KEY));
                if (item.IsTag(Ae2.AE2_IMPORT_BUS_TAG))
                {
                    builder.AddLine(ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.UI_BUS_TOOLTIP_IMPORT_KEY));
                }
                else if (item.IsTag(Ae2.AE2_FLUID_IMPORT_BUS_TAG))
                {
                    builder.AddLine(ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.UI_BUS_TOOLTIP_FLUID_IMPORT_KEY));
                }
                else if (item.IsTag(Ae2.AE2_FLUID_EXPORT_BUS_TAG))
                {
                    builder.AddLine(ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.UI_BUS_TOOLTIP_FLUID_EXPORT_KEY));
                }

                return;
            }

            // Same capped, payload-safe block as the placeholder window. Payload tags render as
            // "key = <data>" so + JSON never reaches the tooltip .
            string summary = TagFormat.Summary(item);
            if (string.IsNullOrEmpty(summary))
            {
                return;
            }
            foreach (string line in summary.Split('\n'))
            {
                builder.AddLine(line);
            }
        }

        /// <summary>
        /// True while the player is dragging the base-game screwdriver. ItemMouseDragHandler.current is
        /// the drag singleton ; IsDraggingItem 215803 and
        /// GetCurrentItem 216415 expose the held item without touching private fields.
        /// </summary>
        private static bool IsScrewdriverHeld()
        {
            ItemMouseDragHandler handler = ItemMouseDragHandler.current;
            if (handler == null || !handler.IsDraggingItem)
            {
                return false;
            }

            GameItem held = handler.GetCurrentItem();
            return held != null && held.IsID(Ae2.GAME_SCREWDRIVER); // IsID 201400
        }

        // Fires before DecodeSaveItem places saved items into EmporiumEntry
        // inventories (after SaveManager.IsDecoding has already reset to false). Suppress CPU
        // membership cancellation until OnGameLoadedLate completes so saved jobs survive load.
        private void OnGameLoadedEarly()
        {
            CraftingCpu.SuppressMembershipHooks = true;
        }

        // Placeholder for the + network cache invalidation.
        private void OnGameLoadedLate()
        {
            try
            {
                OnGameLoadedLateCore();
            }
            finally
            {
                CraftingCpu.SuppressMembershipHooks = false;
            }
        }

        private void OnGameLoadedLateCore()
        {
            // TMP prefab fonts (OfficeCodePro) carry no CJK glyphs. Append the game's
            // Chinese/Japanese/Korean fonts as fallbacks now that FontLoader is alive; this fixes
            // text assigned by code paths outside our UI helpers (e.g. the CustomUI tooltip).
            UI.UiText.InstallScriptFallbacks();

            if (SaveManager.IsDecoding)
            {
                return;
            }

            // drop every cached network view so the next UI open rescans a fresh save. The
            // view holds live GameItem references; invalidating here prevents them crossing scenes.
            NetworkStorage.Current.Invalidate();
            NetworkStorage.ResetRefreshScheduling();
            UI.TerminalWindow.Reset();
            UI.BusWindow.Reset();
            UI.PatternEditorWindow.Reset();

            // chain the built-in EmporiumEntry slot callbacks now that the save (and therefore
            // the entry) exists. Idempotent; target/item: buses are hooked when a rebuild resolves them.
            NetworkStorage.HookEmporiumTargets();

            // Existing saves may contain a terminal created before the 2x2 art/shape change, drives
            // or pattern providers before 2x2, and import/export buses created before the 1x2 bus pass.
            EnsureTwoByTwoShapes();
            EnsureOneByTwoBusShapes();

            // pre-Phase-5 drives restored their cells into the hidden legacy 5x2 grid; move
            // them into the ten independent slots now that the save is fully decoded.
            Drive.MigrateLegacyCellsOnLoad(log);

            // a loaded unit must show the art of its installed component, not the factory's
            // empty sprite. One scan; CPU grouping itself is always recomputed on demand.
            CraftingUnit.RefreshAll(log);
            CraftingCpu.Invalidate();

            // clear provider ids from the previous save before job recovery re-requests
            // providers. Otherwise OnGameLoaded's Stop would erase requests made by ValidateOnLoad.
            ProviderTicker.OnGameLoaded();

            // a save may carry jobs whose CPU lost members; re-check capacity and mark
            // over-capacity jobs failed (never deleted) before the ticker resumes them. Processing
            // jobs also re-bind to their provider slot and re-request machine dispatch here.
            CraftingJobs.ResetSession();
            CraftingJobs.ValidateOnLoad(log);

            // one shared ticker drives every controller's 12-frame light animation.
            Controller.StartTicker();

            // repair the native Configure action on buses from older saves
            // (factory-created items already have it). Idempotent and item-reference free.
            BusConfigure.EnsureAll(log);

            // chain the import sink hooks onto every container an import bus targets. Safe
            // and item-free; it only reads configs and installs inventory callbacks.
            NightlyTick.EnsureImportBindings();

            // Start the 1-second continuous I/O bus ticker and sync Kaguya portrait + sleep service.
            BusTicker.OnGameLoaded();
            KaguyaMerchant.EnsurePortraitRegistered();
            KaguyaMerchant.SyncStoreService();

            log.Log("Game loaded; AE2 network view invalidated");
        }

        // OnModAssetsLoaded (added with this phase) / 232973 and 233296.
        private void OnModAssetsLoaded(LoadedMod mod)
        {
            if (mod == null || mod.Manifest.ID != Ae2.MOD_ID)
            {
                return;
            }

            // localized assets are now present, so the script font assets can be resolved.
            // Idempotent with the OnGameLoadedLate pass.
            UI.UiText.InstallScriptFallbacks();
            KaguyaMerchant.EnsurePortraitRegistered(mod);
            RegisterDebugButtons();
        }

        private void RegisterDebugButtons()
        {
            // Idempotent in case assets are reloaded within one session.
            ModHelper.RemoveDebugFunctions(Ae2.MOD_ID);

            // No per-item spawn buttons: the game's own Item Spawner ("Open Debug Spawner") already
            // lists every registered item, including modded ones, so duplicating 27 of them here only
            // clutters the Spawn tab. The test kit stays because it is a single click for all parts.
            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_SPAWN,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_SPAWN_KIT_KEY),
                SpawnTestKit, tall: true);

            // in-game proof that ItemSnapshot survives capture -> JSON -> restore.
            // DEBUG_CATEGORY_COMMAND (231293) is the verified command-category constant.
            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_SNAPSHOT_TEST_KEY),
                RunSnapshotSelfTest);

            // cell storage round-trip, caps, capacity, liquids and persistence. A separate
            // command button next to the snapshot test; the snapshot button is never renamed/removed.
            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_CELL_STORAGE_TEST_KEY),
                RunCellStorageSelfTest);

            // hand the player a populated 1k cell so AE2_CELL_DATA can be proven to
            // survive a real save -> reload -> reopen before exposes any storage UI.
            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_GIVE_FILLED_CELL_KEY),
                GiveFilledCell);

            // network tooling : dump the drives, force a rescan, and prove
            // priority ordering end to end without touching the shop.
            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_DUMP_NETWORK_KEY),
                DumpNetwork);

            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_FORCE_REBUILD_KEY),
                ForceNetworkRebuild);

            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_NETWORK_TEST_KEY),
                RunNetworkStorageSelfTest);

            // factory shapes/art, controller power + animation, and the ten independent drive
            // slots (accept/reject/discovery) in one proof.
            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_MACHINE_PRESENTATION_TEST_KEY),
                RunMachinePresentationSelfTest);

            // dump the aggregated item-variant view
            // the terminal actually renders. State keys are logged by length only (payload-safe).
            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_DUMP_VARIANTS_KEY),
                DumpVariants);

            // diagnostics for the in-game drop-target investigation.
            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_DROP_PROBE_KEY),
                DebugDropProbe);

            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_TERMINAL_SHAPE_KEY),
                LogTerminalShape);

            // screwdriver disassembly proof (empty/occupied item + fluid cells).
            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_CELL_DISASSEMBLY_TEST_KEY),
                RunCellDisassemblySelfTest);

            // fluid terminal transfer proof (network <-> liquid container, 5-liquid cap).
            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_FLUID_TERMINAL_TEST_KEY),
                RunFluidTerminalSelfTest);

            // gesture diagnostics: proves the cell click relay fired and names why a fluid
            // gesture did nothing (held item / backpack containers / network fluid capacity).
            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_PROBE_FLUID_GESTURE_KEY),
                ProbeFluidGesture);

            // storage-bus exposure, transfer, mode/filter, dedupe and invalid-target proof.
            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_STORAGE_BUS_TEST_KEY),
                RunStorageBusSelfTest);

            // import sink + export activation proof.
            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_IMPORT_EXPORT_TEST_KEY),
                RunImportExportSelfTest);

            // run the nightly window 1->2->3 sequence on demand (debug; bypasses sleep only).
            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_RUN_NIGHT_TICK_KEY),
                RunNightTickNow);

            // per-bus configuration/validity/error dump.
            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_DUMP_BUS_STATE_KEY),
                DumpBusState);

            // pattern JSON round-trip, fluid µL math, validation rejections and the
            // 81-input / 27-output limits. Creates and destroys its own fixtures.
            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_PATTERN_TEST_KEY),
                RunPatternSelfTest);

            // dump the 样板 page hierarchy (sizes/children/active) so a single log
            // line explains a page that renders without its grid or editor rows.
            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_DUMP_PATTERN_PAGE_KEY),
                DumpPatternPage);

            // pattern-provider push/pull proof (7 scenarios) and a per-provider state dump.
            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_TEST_PATTERN_PROVIDER_KEY),
                RunPatternProviderSelfTest);
            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_DUMP_PROVIDERS_KEY),
                DumpProviders);

            // CPU grouping, component slot/art, capacity/parallel math, disassembly and the
            // removed pre-8A identifiers. Fixtures only; everything is destroyed in the test's finally.
            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_CRAFTING_CPU_TEST_KEY),
                RunCraftingCpuTest);

            // submit/execute/deliver/cancel/capacity/corrupt-payload scenarios for the job
            // engine. Fixtures only; every grid/item/network fixture is destroyed in the test's finally.
            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_CRAFTING_JOB_TEST_KEY),
                RunCraftingJobTest);

            // recursive 3-level chain, cycle detection, missing stock, byproduct reuse,
            // mid-job cancel/refund and exact-state matching.
            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_RECURSIVE_CRAFTING_TEST_KEY),
                RunRecursiveCraftingTest);

            // power pool, config overrides, Dr. Jackson acquisition, corrupt JSON & stress.
            ModHelper.AddDebugFunction(Ae2.MOD_ID, ModHelper.DEBUG_CATEGORY_COMMAND,
                ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.DEBUG_PHASE10_TEST_KEY),
                RunPhase10Test);
        }

        private void DumpPatternPage()
        {
            PatternEditorWindow.DumpPage();
        }

        // patterns

        // Same guard as every other command button: a loaded save is required and item movement must
        // never run while the save is being decoded .
        private void RunPatternSelfTest()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                log?.Warning("Pattern test skipped: no loaded save or save decoding is active");
                return;
            }

            PatternTestResult result = SelfTest.RunPatternTest(log);
            log?.Log("Pattern test result: " + (result.Passed ? "PASS" : "FAIL") +
                " (checks=" + result.Checks.ToString(CultureInfo.InvariantCulture) +
                ", mismatches=" + result.MismatchCount.ToString(CultureInfo.InvariantCulture) + ")");
        }

        // pattern provider

        // Eight scenarios against throwaway provider/machine/drive fixtures (the machine is a synthetic
        // permissive 6x6 grid pair for scenarios 1-7 and a real furnace for the rejection scenario);
        // the test owns and destroys everything it creates, so it is safe to run repeatedly.
        private void RunPatternProviderSelfTest()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                log?.Warning("Pattern provider test skipped: no loaded save or save decoding is active");
                return;
            }

            PatternProviderTestResult result = SelfTest.RunPatternProviderTest(log);
            log?.Log("Pattern provider test result: " + (result.Passed ? "PASS" : "FAIL") +
                " (checks=" + result.Checks.ToString(CultureInfo.InvariantCulture) +
                ", mismatches=" + result.MismatchCount.ToString(CultureInfo.InvariantCulture) + ")");
        }

        // crafting CPU

        // Same guard as every other command button. The test creates its own grids/units/components/
        // accelerators, never scans the shop except for the registration checks, and destroys every
        // fixture in a finally block.
        private void RunCraftingCpuTest()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                log?.Warning("Crafting CPU test skipped: no loaded save or save decoding is active");
                return;
            }

            CraftingCpuTestResult result = SelfTest.RunCraftingCpuTest(log);
            log?.Log("Crafting CPU test result: " + (result.Passed ? "PASS" : "FAIL") +
                " (checks=" + result.Checks.ToString(CultureInfo.InvariantCulture) +
                ", mismatches=" + result.MismatchCount.ToString(CultureInfo.InvariantCulture) + ")");
        }

        // crafting jobs

        // Same guard as every other command button. Every fixture grid/item/network is created by the
        // test and destroyed in its finally; no production item is mutated.
        private void RunCraftingJobTest()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                log?.Warning("Crafting job test skipped: no loaded save or save decoding is active");
                return;
            }

            CraftingJobTestResult result = SelfTest.RunCraftingJobTest(log);
            log?.Log("Crafting job test result: " + (result.Passed ? "PASS" : "FAIL") +
                " (checks=" + result.Checks.ToString(CultureInfo.InvariantCulture) +
                ", mismatches=" + result.MismatchCount.ToString(CultureInfo.InvariantCulture) + ")");
        }

        // & 10 tests

        private void RunRecursiveCraftingTest()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                log?.Warning("Recursive crafting test skipped: no loaded save or save decoding is active");
                return;
            }

            PhaseSelfTestResult result = Phase9And10SelfTest.RunRecursiveCraftingTest(log);
            log?.Log("Recursive crafting test result: " + (result.Passed ? "PASS" : "FAIL") +
                " (checks=" + result.Checks.ToString(CultureInfo.InvariantCulture) +
                ", mismatches=" + result.MismatchCount.ToString(CultureInfo.InvariantCulture) + ")");
        }

        private void RunPhase10Test()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                log?.Warning("Power/config self-test skipped: no loaded save or save decoding is active");
                return;
            }

            PhaseSelfTestResult result = Phase9And10SelfTest.RunPhase10Test(log);
            log?.Log("Power/config self-test result: " + (result.Passed ? "PASS" : "FAIL") +
                " (checks=" + result.Checks.ToString(CultureInfo.InvariantCulture) +
                ", mismatches=" + result.MismatchCount.ToString(CultureInfo.InvariantCulture) + ")");
        }

        // F9 "Dump Providers": machine identifier, nine slot states, blocking and last error per provider.
        private void DumpProviders()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                log?.Warning("Dump providers skipped: no loaded save or save decoding is active");
                return;
            }

            List<GameItem> all;
            try
            {
                all = PlayerStore.Instance.FindAllItem();
            }
            catch (Exception)
            {
                all = null;
            }

            if (all == null)
            {
                log?.Warning("Dump providers: no item scan");
                return;
            }

            log?.Log(ProviderLogic.DumpProviders(all));
        }

        // guards mirror the spawn buttons: the round-trip needs a loaded save
        // and must never touch items while SaveManager is decoding a save (227356 / 227479).
        private void RunSnapshotSelfTest()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                log?.Warning("Snapshot self-test skipped: no loaded save or save decoding is active");
                return;
            }

            SnapshotTestResult result = SelfTest.RunSnapshotRoundtrip(log);
            log?.Log("Snapshot self-test result: " + (result.Passed ? "PASS" : "FAIL") +
                " (items=" + result.ItemsChecked.ToString(CultureInfo.InvariantCulture) +
                ", mismatches=" + result.MismatchCount.ToString(CultureInfo.InvariantCulture) + ")");
        }

        // same guard as the snapshot test: a loaded save is required and no item may be
        // touched while the save is being decoded .
        private void RunCellStorageSelfTest()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                log?.Warning("Cell storage self-test skipped: no loaded save or save decoding is active");
                return;
            }

            CellStorageTestResult result = SelfTest.RunCellStorageTest(log);
            log?.Log("Cell storage self-test result: " + (result.Passed ? "PASS" : "FAIL") +
                " (checks=" + result.Checks.ToString(CultureInfo.InvariantCulture) +
                ", mismatches=" + result.MismatchCount.ToString(CultureInfo.InvariantCulture) + ")");
        }

        // disassembly test

        // Same guard as every other command button: a loaded save is required and item movement must
        // never run while the save is being decoded .
        private void RunCellDisassemblySelfTest()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                log?.Warning("Cell disassembly self-test skipped: no loaded save or save decoding is active");
                return;
            }

            CellDisassemblyTestResult result = SelfTest.RunCellDisassemblyTest(log);
            log?.Log("Cell disassembly self-test result: " + (result.Passed ? "PASS" : "FAIL") +
                " (checks=" + result.Checks.ToString(CultureInfo.InvariantCulture) +
                ", mismatches=" + result.MismatchCount.ToString(CultureInfo.InvariantCulture) + ")");
        }

        // fluid terminal test

        // Same guard as every other command button: a loaded save is required and item movement must
        // never run while the save is being decoded .
        private void RunFluidTerminalSelfTest()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                log?.Warning("Fluid terminal test skipped: no loaded save or save decoding is active");
                return;
            }

            FluidTerminalTestResult result = SelfTest.RunFluidTerminalTest(log);
            log?.Log("Fluid terminal test result: " + (result.Passed ? "PASS" : "FAIL") +
                " (checks=" + result.Checks.ToString(CultureInfo.InvariantCulture) +
                ", mismatches=" + result.MismatchCount.ToString(CultureInfo.InvariantCulture) + ")");
        }

        // F9 "Probe Fluid Gesture" . Terminal cells are CustomUI objects, so the game's
        // ItemMouseDragHandler never reports a held item for them; this probe reports what the click
        // relay counted, what the game says is held, and what the backpack/network can do right now.
        // It is read-only.
        private void ProbeFluidGesture()
        {
            log?.Log("Fluid gesture probe: " + UI.TerminalWindow.DebugFluidGesture());
        }

        // storage bus test

        // Same guard as every other command button: a loaded save is required and item movement must
        // never run while the save is being decoded .
        private void RunStorageBusSelfTest()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                log?.Warning("Storage bus test skipped: no loaded save or save decoding is active");
                return;
            }

            StorageBusTestResult result = SelfTest.RunStorageBusTest(log);
            log?.Log("Storage bus test result: " + (result.Passed ? "PASS" : "FAIL") +
                " (checks=" + result.Checks.ToString(CultureInfo.InvariantCulture) +
                ", mismatches=" + result.MismatchCount.ToString(CultureInfo.InvariantCulture) + ")");
        }

        // import/export

        // Same guard as every other command button.
        private void RunImportExportSelfTest()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                log?.Warning("Import/export test skipped: no loaded save or save decoding is active");
                return;
            }

            ImportExportTestResult result = SelfTest.RunImportExportTest(log);
            log?.Log("Import/export test result: " + (result.Passed ? "PASS" : "FAIL") +
                " (checks=" + result.Checks.ToString(CultureInfo.InvariantCulture) +
                ", mismatches=" + result.MismatchCount.ToString(CultureInfo.InvariantCulture) + ")");
        }

        // F9 "Run Night Tick Now": manual window 1->2->3. The save/decoding guard still applies.
        private void RunNightTickNow()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                log?.Warning("Night tick skipped: no loaded save or save decoding is active");
                return;
            }

            bool ran = NightlyTick.RunNow();
            log?.Log("Night tick manual run: " + (ran ? "done" : "skipped"));
        }

        // F9 "Dump Bus State": kind, target, validity, filter count, budget and last run error.
        private void DumpBusState()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                log?.Warning("Dump bus state skipped: no loaded save or save decoding is active");
                return;
            }

            List<GameItem> all;
            try
            {
                all = PlayerStore.Instance.FindAllItem();
            }
            catch (Exception)
            {
                all = null;
            }

            if (all == null)
            {
                log?.Warning("Dump bus state: no item scan");
                return;
            }

            int count = 0;
            foreach (GameItem item in all)
            {
                if (item == null)
                {
                    continue;
                }

                string kind = BusKindOf(item);
                if (kind == null)
                {
                    continue;
                }

                count++;
                BusConfig config = BusConfigCodec.Read(item);
                TargetStorage target = TargetResolver.Resolve(config.target, item, all);
                bool valid = target != null && target.IsValid;
                string error = target != null && !string.IsNullOrEmpty(target.ErrorKey)
                    ? ModHelper.GetLocalized(Ae2.MOD_ID, target.ErrorKey)
                    : string.Empty;
                string last = BusLogic.LastError(ImportBus.SafeUniqueId(item));

                log?.Log("Bus #" + ImportBus.SafeUniqueId(item).ToString(CultureInfo.InvariantCulture) +
                    " kind=" + kind +
                    " target=" + (config.target ?? "?") +
                    " valid=" + (valid ? "yes" : "no") +
                    " filters=" + (config.filters != null ? config.filters.Count : 0) +
                    " filterMode=" + (config.filterMode ?? "?") +
                    " budget=" + config.budget.ToString(CultureInfo.InvariantCulture) +
                    " roundRobin=" + config.roundRobin.ToString(CultureInfo.InvariantCulture) +
                    (!string.IsNullOrEmpty(error) ? " targetError=" + error : string.Empty) +
                    (!string.IsNullOrEmpty(last) ? " lastError=" + last : string.Empty));
            }

            log?.Log("Bus state dump: buses=" + count.ToString(CultureInfo.InvariantCulture));
        }

        private static string BusKindOf(GameItem item)
        {
            try
            {
                if (item.IsTag(Ae2.AE2_STORAGE_BUS_TAG))
                {
                    return Ae2.BUS_KIND_STORAGE;
                }

                if (item.IsTag(Ae2.AE2_IMPORT_BUS_TAG))
                {
                    return Ae2.BUS_KIND_IMPORT;
                }

                if (item.IsTag(Ae2.AE2_EXPORT_BUS_TAG))
                {
                    return Ae2.BUS_KIND_EXPORT;
                }

                if (item.IsTag(Ae2.AE2_FLUID_IMPORT_BUS_TAG))
                {
                    return Ae2.BUS_KIND_FLUID_IMPORT;
                }

                if (item.IsTag(Ae2.AE2_FLUID_EXPORT_BUS_TAG))
                {
                    return Ae2.BUS_KIND_FLUID_EXPORT;
                }
            }
            catch (Exception)
            {
                // Destroyed item.
            }

            return null;
        }

        // network commands
        // Same guard as the other command buttons: a loaded save is required and item movement must
        // never run while the save is being decoded .
        private void RunNetworkStorageSelfTest()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                log?.Warning("Network storage self-test skipped: no loaded save or save decoding is active");
                return;
            }

            NetworkStorageTestResult result = SelfTest.RunNetworkStorageTest(log);
            log?.Log("Network storage self-test result: " + (result.Passed ? "PASS" : "FAIL") +
                " (checks=" + result.Checks.ToString(CultureInfo.InvariantCulture) +
                ", mismatches=" + result.MismatchCount.ToString(CultureInfo.InvariantCulture) + ")");
        }

        // F9 "Test Machine Presentation" . Fixtures only, never the shop.
        private void RunMachinePresentationSelfTest()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                log?.Warning("Machine presentation test skipped: no loaded save or save decoding is active");
                return;
            }

            MachinePresentationTestResult result = SelfTest.RunMachinePresentationTest(log);
            log?.Log("Machine presentation test result: " + (result.Passed ? "PASS" : "FAIL") +
                " (checks=" + result.Checks.ToString(CultureInfo.InvariantCulture) +
                ", mismatches=" + result.MismatchCount.ToString(CultureInfo.InvariantCulture) + ")");
        }

        // F9 "Dump Network" . Logs per drive: priority, cell count, item
        // used/capacity, item type count, fluid µL totals and fluid type count, plus network totals.
        private void DumpNetwork()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                log?.Warning("Dump Network skipped: no loaded save or save decoding is active");
                return;
            }

            NetworkStorage network = NetworkStorage.Current;

            // Force a fresh scan so the dump reflects the current shop, not a stale view.
            network.Rebuild();

            IReadOnlyList<DriveView> drives = network.Drives;
            log?.Log("Network dump: drives=" + drives.Count.ToString(CultureInfo.InvariantCulture) +
                " items=" + network.UsedUnits.ToString(CultureInfo.InvariantCulture) + "/" +
                network.CapacityUnits.ToString(CultureInfo.InvariantCulture) +
                " types=" + network.TypeCount.ToString(CultureInfo.InvariantCulture) +
                " fluidUL=" + network.FluidUsedUL.ToString(CultureInfo.InvariantCulture) + "/" +
                network.FluidCapacityUL.ToString(CultureInfo.InvariantCulture) +
                " fluidTypes=" + network.FluidTypeCount.ToString(CultureInfo.InvariantCulture));

            foreach (DriveView drive in drives)
            {
                log?.Log("  drive #" + drive.UniqueId.ToString(CultureInfo.InvariantCulture) +
                    " priority=" + drive.Priority.ToString(CultureInfo.InvariantCulture) +
                    " valid=" + (drive.Valid ? "yes" : "no") +
                    " cells=" + drive.CellCount.ToString(CultureInfo.InvariantCulture) +
                    " items=" + drive.UsedUnits.ToString(CultureInfo.InvariantCulture) + "/" +
                    drive.CapacityUnits.ToString(CultureInfo.InvariantCulture) +
                    " types=" + drive.TypeCount.ToString(CultureInfo.InvariantCulture) +
                    " fluidUL=" + drive.FluidUsedUL.ToString(CultureInfo.InvariantCulture) + "/" +
                    drive.FluidCapacityUL.ToString(CultureInfo.InvariantCulture) +
                    " fluidTypes=" + drive.FluidTypeCount.ToString(CultureInfo.InvariantCulture));
            }
        }

        // F9 "Dump Variants" : logs exactly what the terminal storage page aggregates.
        // A variant is identified by (id, CellStore.VariantKey); stateKey is logged by length only so
        // a multi-KB canonical JSON never floods the console.
        private void DumpVariants()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                log?.Warning("Dump Variants skipped: no loaded save or save decoding is active");
                return;
            }

            NetworkStorage network = NetworkStorage.Current;
            network.Invalidate();
            network.Rebuild();

            IReadOnlyList<ItemVariantView> variants = network.ItemVariants();
            log?.Log("Variant dump: items=" + variants.Count.ToString(CultureInfo.InvariantCulture));

            foreach (ItemVariantView variant in variants)
            {
                string name = variant.Sample != null && !string.IsNullOrEmpty(variant.Sample.name)
                    ? variant.Sample.name
                    : variant.Id;
                log?.Log("  variant id='" + variant.Id + "' count=" +
                    variant.Count.ToString(CultureInfo.InvariantCulture) + " stateKeyLength=" +
                    (variant.StateKey != null ? variant.StateKey.Length : 0)
                        .ToString(CultureInfo.InvariantCulture) + " name='" + name + "'");
            }

            IReadOnlyList<FluidVariantView> fluids = network.FluidVariants();
            log?.Log("Variant dump: fluids=" + fluids.Count.ToString(CultureInfo.InvariantCulture));

            foreach (FluidVariantView fluid in fluids)
            {
                log?.Log("  fluid id='" + fluid.LiquidId + "' amountUL=" +
                    fluid.AmountUL.ToString(CultureInfo.InvariantCulture) + " name='" +
                    fluid.DisplayName + "'");
            }
        }

        // F9 "Debug Drop Probe" (diagnostics). Logs the game's own raycast results at the
        // current mouse position so we can prove whether the terminal's native drop grid is hit.
        // RenderHandler.RaycastElement (213368) / RaycastFindParentElement (213349) use EventSystem +
        // TreeNodeRender.FindParentElement, so the raw EventSystem list is logged too.
        private void DebugDropProbe()
        {
            if (SaveManager.IsDecoding)
            {
                log?.Warning("Debug Drop Probe skipped: save decoding is active");
                return;
            }

            if (!UI.TerminalWindow.IsOpen)
            {
                log?.Log("TERMINAL NOT OPEN");
                return;
            }

            Vector2 mouse = Input.mousePosition;
            log?.Log("Drop probe zone: " + UI.TerminalWindow.DebugDropZoneState());
            log?.Log("Drop probe scroll: " + UI.TerminalWindow.DebugScrollState());
            log?.Log("Drop probe scroll visuals: " + UI.TerminalWindow.DebugScrollVisuals());

            LogProbeAt("mouse", mouse);

            // The F9 button itself moves the cursor; also probe the terminal drop zone's center so the
            // probe proves whether the zone is raycastable even from the menu.
            if (UI.TerminalWindow.TryGetDropZoneScreenPoint(out Vector2 dropZone))
            {
                LogProbeAt("drop-zone center", dropZone);
            }
            else
            {
                log?.Warning("Drop probe: the terminal drop zone has no screen position (window closed?)");
            }

            // Leak check: 100px outside the window must not hit our enlarged logical drop grid.
            if (UI.TerminalWindow.TryGetOutsideWindowPoint(out Vector2 outside))
            {
                GameInventory outsideInventory =
                    RenderHandler.RaycastFindParentElement<GameInventory>(outside);
                log?.Log("Drop probe [window +100px] at " +
                    outside.x.ToString("0", CultureInfo.InvariantCulture) + "," +
                    outside.y.ToString("0", CultureInfo.InvariantCulture) +
                    ": GameInventory=" + DescribeInventory(outsideInventory));
                if (UI.TerminalWindow.IsDropGrid(outsideInventory))
                {
                    log?.Error("DROP GRID RAYCAST OUTSIDE WINDOW: point=" +
                        outside.x.ToString("0", CultureInfo.InvariantCulture) + "," +
                        outside.y.ToString("0", CultureInfo.InvariantCulture));
                }
            }
        }

        private void LogProbeAt(string label, Vector2 point)
        {
            GameItem item = RenderHandler.RaycastElement<GameItem>(point);
            GameInventory inventory = RenderHandler.RaycastFindParentElement<GameInventory>(point);

            log?.Log("Drop probe [" + label + "] at " +
                point.x.ToString("0", CultureInfo.InvariantCulture) + "," +
                point.y.ToString("0", CultureInfo.InvariantCulture) +
                ": GameItem=" + DescribeItem(item) +
                " GameInventory=" + DescribeInventory(inventory));

            if (EventSystem.current == null)
            {
                log?.Warning("Drop probe: EventSystem.current is null");
                return;
            }

            PointerEventData data = new PointerEventData(EventSystem.current) { position = point };
            List<RaycastResult> results = new List<RaycastResult>();
            EventSystem.current.RaycastAll(data, results);
            log?.Log("Drop probe [" + label + "]: EventSystem hits=" +
                results.Count.ToString(CultureInfo.InvariantCulture));

            int count = Math.Min(results.Count, 15);
            for (int i = 0; i < count; i++)
            {
                GameObject go = results[i].gameObject;
                TreeNodeRender node = go != null ? go.GetComponent<TreeNodeRender>() : null;
                PixelElement element = node != null ? node.FindParentElement() : null;
                log?.Log("  [" + label + "] hit[" + i.ToString(CultureInfo.InvariantCulture) + "] " +
                    (go != null ? go.name : "?") +
                    " TreeNodeRender=" + (node != null ? "yes" : "no") +
                    " element=" + (element != null ? element.GetType().Name : "none"));
            }
        }

        // F9 "Log Terminal Shape": proves the terminal item really carries a 2x2 shape/modifiedShape.
        private void LogTerminalShape()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                log?.Warning("Terminal shape probe skipped: no loaded save or save decoding is active");
                return;
            }

            GameItem probe = null;
            try
            {
                Func<GameItem> factory = DirectoryMaster.GetFactory<GameItem>(Ae2.TERMINAL);
                probe = factory != null ? factory() : null;
                if (probe == null)
                {
                    log?.Error("Terminal shape probe: the terminal factory returned null");
                    return;
                }

                log?.Log("Terminal shape: shape=" + DescribeShape(probe.shape) +
                    "; modifiedShape=" + DescribeShape(probe.modifiedShape) +
                    "; sprite=" + probe.spriteAtlasPath + ":" + probe.spritePath);

                // Also report live terminals: a pre-3B-1 save can still hold a 1x1 item even though the
                // factory now creates 2x2 (EnsureTwoByTwoShapes migrates those on load).
                int live = 0;
                if (PlayerStore.Instance != null)
                {
                    foreach (GameItem item in PlayerStore.Instance.FindAllItem())
                    {
                        if (item == null || item.identifier != Ae2.TERMINAL)
                        {
                            continue;
                        }

                        live++;
                        log?.Log("Live terminal #" + item.uniqueId.ToString(CultureInfo.InvariantCulture) +
                            " shape=" + DescribeShape(item.shape) +
                            " modifiedShape=" + DescribeShape(item.modifiedShape));
                    }
                }

                if (live == 0)
                {
                    log?.Log("Live terminals: none found");
                }
            }
            catch (Exception ex)
            {
                log?.Error("Terminal shape probe failed: " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                if (probe != null)
                {
                    try
                    {
                        probe.Destroy(); // 199487 / 202358; standalone factory product.
                    }
                    catch (Exception)
                    {
                        // Nothing to clean up if the probe was already invalid.
                    }
                }
            }
        }

        private static string DescribeShape(GridShape shape)
        {
            if (shape == null)
            {
                return "null";
            }

            int cells = 0;
            for (int y = 0; y < shape.height; y++)
            {
                for (int x = 0; x < shape.width; x++)
                {
                    if (shape.GetLocal(x, y) != 0)
                    {
                        cells++;
                    }
                }
            }

            return shape.width.ToString(CultureInfo.InvariantCulture) + "x" +
                shape.height.ToString(CultureInfo.InvariantCulture) +
                " cells=" + cells.ToString(CultureInfo.InvariantCulture);
        }

        private static string DescribeItem(GameItem item)
        {
            if (item == null)
            {
                return "null";
            }

            try
            {
                return item.identifier + " #" + item.uniqueId.ToString(CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                return "?";
            }
        }

        private static string DescribeInventory(GameInventory inventory)
        {
            if (inventory == null)
            {
                return "null";
            }

            try
            {
                return inventory.GetType().Name + " children=" +
                    inventory.childItems.Count.ToString(CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                return inventory.GetType().Name + " (unreadable)";
            }
        }

        // Existing saved terminals may predate the 2x2 art/shape change; moves the drive and
        // pattern provider to 2x2 too, and the new controller is 2x2 by construction. 's
        // crafting units/accelerators are also 2x2. The game persists Item.shape, so a factory-side
        // change cannot repair an already-saved item. This one-time load scan swaps any non-2x2
        // footprint among these six items. It is one FindAllItem pass on load, not a per-frame scan;
        // sprites are deliberately left untouched so a saved item's art cannot be clobbered (the
        // terminal migration follows the same rule; CraftingUnit.RefreshAll repairs unit tier art).
        private void EnsureTwoByTwoShapes()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                return;
            }

            int migrated = 0;
            try
            {
                foreach (GameItem item in PlayerStore.Instance.FindAllItem())
                {
                    if (item == null || !IsTwoByTwoPart(item.identifier) ||
                        !NeedsTwoByTwoShape(item.shape))
                    {
                        continue;
                    }

                    item.SetShape(new GridShapeBuilder().SetDataFill(2, 2, 1));
                    migrated++;
                }
            }
            catch (Exception ex)
            {
                log?.Warning("2x2 shape migration failed (" + ex.GetType().Name + ")");
            }

            if (migrated > 0)
            {
                log?.Log("Migrated " + migrated.ToString(CultureInfo.InvariantCulture) +
                    " AE2 item(s) to a 2x2 shape");
            }
        }

        private void EnsureOneByTwoBusShapes()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                return;
            }

            int migrated = 0;
            try
            {
                foreach (GameItem item in PlayerStore.Instance.FindAllItem())
                {
                    if (item == null)
                    {
                        continue;
                    }

                    string expectedSprite = BusSpriteForId(item.identifier);
                    if (expectedSprite == null)
                    {
                        continue;
                    }

                    bool wrongShape = item.shape == null || item.shape.width != 1 || item.shape.height != 2 ||
                        item.shape.GetLocal(0, 0) == 0 || item.shape.GetLocal(0, 1) == 0;
                    bool wrongSprite = !string.Equals(item.spritePath, expectedSprite, StringComparison.Ordinal);
                    if (!wrongShape && !wrongSprite)
                    {
                        continue;
                    }

                    item.SetSpriteAndShapeFromMod(Ae2.MOD_ID, expectedSprite);
                    item.SetShape(new GridShapeBuilder().SetDataFill(1, 2, 1));
                    migrated++;
                }
            }
            catch (Exception ex)
            {
                log?.Warning("1x2 bus shape migration failed (" + ex.GetType().Name + ")");
            }

            if (migrated > 0)
            {
                log?.Log("Migrated " + migrated.ToString(CultureInfo.InvariantCulture) +
                    " AE2 bus item(s) to 1x2 shape and custom art");
            }
        }

        private static string BusSpriteForId(string identifier)
        {
            if (identifier == Ae2.IMPORT_BUS) return "ae2_import_bus";
            if (identifier == Ae2.EXPORT_BUS) return "ae2_export_bus";
            if (identifier == Ae2.FLUID_IMPORT_BUS) return "ae2_fluid_import_bus";
            if (identifier == Ae2.FLUID_EXPORT_BUS) return "ae2_fluid_export_bus";
            return null;
        }

        private static bool IsTwoByTwoPart(string identifier)
        {
            return identifier == Ae2.TERMINAL ||
                identifier == Ae2.DRIVE ||
                identifier == Ae2.CONTROLLER ||
                identifier == Ae2.PATTERN_PROVIDER ||
                identifier == Ae2.CRAFTING_UNIT ||
                identifier == Ae2.ACCELERATOR;
        }

        private static bool NeedsTwoByTwoShape(GridShape shape)
        {
            if (shape == null || shape.width != 2 || shape.height != 2)
            {
                return true;
            }

            for (int y = 0; y < shape.height; y++)
            {
                for (int x = 0; x < shape.width; x++)
                {
                    if (shape.GetLocal(x, y) == 0)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        // F9 "Force Rebuild": drops the cached view and scans PlayerStore once.
        private void ForceNetworkRebuild()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                log?.Warning("Force Rebuild skipped: no loaded save or save decoding is active");
                return;
            }

            NetworkStorage.Current.Invalidate();
            NetworkStorage.ForceRebuild();
            log?.Log("Network storage rebuilt: drives=" +
                NetworkStorage.Current.DriveCount.ToString(CultureInfo.InvariantCulture));
        }

        // build a real, persistent 1k item cell for the player. Unlike the
        // self-test, this cell is moved into the player's inventory, so the user can save, reload and
        // reopen it to prove AE2_CELL_DATA survives the save path .
        //
        // SpawnItem, C.1 / 8472 DirectoryMaster.Item, C.4 / 199311 SetAmount,
        // M / 99050 FindAllItem, 231351 MoveItemToInventory.
        private void GiveFilledCell()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                log?.Warning("Give Filled 1k Cell skipped: no loaded save or save decoding is active");
                return;
            }

            GameItem cell = null;
            GameItem first = null;
            GameItem second = null;
            bool moved = false;
            try
            {
                cell = ModHelper.SpawnItem(Ae2.CELL_ITEM_1K);
                if (cell == null)
                {
                    log?.Error("Give Filled 1k Cell failed: SpawnItem returned null");
                    return;
                }

                // Idempotent repair; ItemFactory already wrote these at creation.
                Cells.EnsureCellTags(cell);

                // Row 1: 100 units of scrap_metal.
                first = DirectoryMaster.Item("scrap_metal");
                if (first == null)
                {
                    FailFilledCell(cell, "DirectoryMaster.Item(\"scrap_metal\") returned null");
                    return;
                }

                first.SetAmount(100);
                ItemSnapshot snapshot = SnapshotCodec.Capture(first);
                if (snapshot == null ||
                    !CellStore.TryAddItem(cell, CellTier.K1, snapshot, 100, out int added) ||
                    added != 100)
                {
                    FailFilledCell(cell, "could not store the 100-unit scrap_metal variant");
                    return;
                }

                // Row 2: one unit of the same identifier with a distinct debug tag, so the window
                // shows two variants instead of merging them.
                second = DirectoryMaster.Item("scrap_metal");
                if (second == null)
                {
                    FailFilledCell(cell, "DirectoryMaster.Item(\"scrap_metal\") returned null (variant 2)");
                    return;
                }

                second.SetAmount(1);
                second.ModifyTag(Ae2.TAG_FILLED_CELL_VARIANT, tag => tag.Enable().SetInt(1));
                ItemSnapshot variantSnapshot = SnapshotCodec.Capture(second);
                if (variantSnapshot == null ||
                    !CellStore.TryAddItem(cell, CellTier.K1, variantSnapshot, 1, out int addedVariant) ||
                    addedVariant != 1)
                {
                    FailFilledCell(cell, "could not store the tagged scrap_metal variant");
                    return;
                }

                CellData data = CellStore.Read(cell);
                int used = CellStore.UsedUnits(data);
                int capacity = CellTiers.CapacityUnits(CellTier.K1);
                int variants = CellStore.TypeCount(data);

                ModHelper.MoveItemToInventory(cell);
                moved = true;

                if (cell.parentInventory == null)
                {
                    log?.Warning("Give Filled 1k Cell: the player inventory was full; the cell was not placed");
                }

                log?.Log("Give Filled 1k Cell: stored " + added.ToString() + " + " +
                    addedVariant.ToString() + " units (" + variants.ToString() + " variants); used " +
                    used.ToString() + " / " + capacity.ToString() + " units");
            }
            catch (Exception ex)
            {
                log?.Error("Give Filled 1k Cell failed: " + ex.GetType().Name + ": " + ex.Message);
                if (!moved)
                {
                    DestroyDebugItem(cell);
                }
            }
            finally
            {
                // The two source items were templates only; they were never added to an inventory.
                DestroyDebugItem(first);
                DestroyDebugItem(second);
            }
        }

        private void FailFilledCell(GameItem cell, string reason)
        {
            log?.Error("Give Filled 1k Cell failed: " + reason);
            DestroyDebugItem(cell);
        }

        private void DestroyDebugItem(GameItem item)
        {
            if (item == null)
            {
                return;
            }

            try
            {
                item.Destroy(); // ; implementation 202358.
            }
            catch (Exception ex)
            {
                log?.Warning("Give Filled 1k Cell cleanup failed (" + ex.GetType().Name + ")");
            }
        }

        // SpawnItem and 231351 MoveItemToInventory.
        // Both go through DirectoryMaster.Item -> PlayerStore.Instance.GetUniqueID (8489-8492) and
        // MoveItemToInventory dereferences EmporiumEntry.Instance (231351-231353) without null checks,
        // so the test-kit button must be inert outside a loaded save (main menu).
        private static void SpawnTestKit()
        {
            if (!CanSpawnIntoShop())
            {
                return;
            }

            foreach (string identifier in ItemFactory.Identifiers)
            {
                GameItem item = ModHelper.SpawnItem(identifier);
                if (item != null)
                {
                    ModHelper.MoveItemToInventory(item);
                }
            }
        }

        private static bool CanSpawnIntoShop()
        {
            return !SaveManager.IsDecoding && PlayerStore.Instance != null;
        }
    }
}
