// nightly import/export tick .
//
// The game ends a night in PlayerStore.EndNight :
// OnGoingSleepEarly -> onCycleEndEarlySlotItemFunc -> nightly services/power -> HopperHelper.RunWindow(1)
// > onCycleEndSlotItemFunc -> RunWindow(2) -> onCycleEndLateSlotItemFunc -> RunWindow(3)
// > OnGoingSleepLate
//
// Window 1 is the import window and also pushes pattern providers, window 2 pulls pattern provider
// outputs, and window 3 is the export window. A Harmony postfix on HopperHelper.RunWindow
// (Patches/HopperTickPatch.cs) runs our pass after the base-game hoppers, so hopper output is visible
// to the import bus and export bus output is visible to anything that reads the shop afterwards.
//
// Gating: NightTickActive is set in OnGoingSleepEarly and cleared in OnGoingSleepLate (also defensively
// in OnWakingUpEarly/OnGameLoadedLate). The tick never runs while SaveManager.IsDecoding or before a
// save is loaded. If the game never called RunWindow during the night (for example a future version
// changes EndNight), OnGoingSleepLate executes the 1->2->3 sequence once as a fallback.
//
using System;
using System.Collections.Generic;

namespace AE2DeepSpace.Core
{
    public static class NightlyTick
    {
        /// <summary>True between OnGoingSleepEarly and OnGoingSleepLate (232941/232943).</summary>
        public static bool NightTickActive { get; private set; }

        private static bool sawWindow1;
        private static bool sawWindow2;
        private static bool sawWindow3;
        private static bool fallbackRan;

        private static ModLog Log => CellStore.Log;

        /// <summary>Subscribes the sleep/wake hooks. Safe to call twice; ModEntry calls it from OnEnable.</summary>
        public static void Attach()
        {
            ModHook.OnGoingSleepEarly -= OnGoingSleepEarly;
            ModHook.OnGoingSleepLate -= OnGoingSleepLate;
            ModHook.OnWakingUpEarly -= OnWakingUpEarly;
            ModHook.OnGameLoadedLate -= OnGameLoadedLate;

            ModHook.OnGoingSleepEarly += OnGoingSleepEarly;
            ModHook.OnGoingSleepLate += OnGoingSleepLate;
            ModHook.OnWakingUpEarly += OnWakingUpEarly;
            ModHook.OnGameLoadedLate += OnGameLoadedLate;
        }

        public static void Detach()
        {
            ModHook.OnGoingSleepEarly -= OnGoingSleepEarly;
            ModHook.OnGoingSleepLate -= OnGoingSleepLate;
            ModHook.OnWakingUpEarly -= OnWakingUpEarly;
            ModHook.OnGameLoadedLate -= OnGameLoadedLate;
            NightTickActive = false;
            ImportBusInterceptor.Reset();
        }

        /// <summary>
        /// Rebuilds the import-sink bindings after a save loads (or from the F9 command). Safe to call
        /// repeatedly; it never moves items.
        /// </summary>
        public static void EnsureImportBindings()
        {
            if (!CanRunNow())
            {
                return;
            }

            try
            {
                List<GameItem> candidates = PlayerStore.Instance.FindAllItem();
                if (candidates != null)
                {
                    ImportBusInterceptor.RebuildBindings(candidates);
                }
            }
            catch (Exception ex)
            {
                Log?.Warning("Import bus bindings could not be rebuilt (" + ex.GetType().Name + ")");
            }
        }

        /// <summary>
        /// Pure gate used by tests and by HandleRunWindow. A manual run bypasses <paramref name="active"/>
        /// but never the save/decoding safety checks.
        /// </summary>
        public static bool GateAllows(bool isDecoding, bool storeLoaded, bool active)
        {
            return !isDecoding && storeLoaded && active;
        }

        /// <summary>True when the current game state permits item movement.</summary>
        public static bool CanRunNow()
        {
            return GateAllows(SaveManager.IsDecoding, PlayerStore.Instance != null, true);
        }

        // ModHook handlers

        private static void OnGoingSleepEarly()
        {
            NightTickActive = CanRunNow();
            sawWindow1 = false;
            sawWindow2 = false;
            sawWindow3 = false;
            fallbackRan = false;
            BusLogic.BeginRun();

            if (!NightTickActive)
            {
                Log?.Warning("Night tick inactive: no loaded save or save decoding is active");
            }
        }

        private static void OnGoingSleepLate()
        {
            if (!NightTickActive)
            {
                return;
            }

            try
            {
                // Fallback: the game's EndNight always calls RunWindow(1/2/3), but if a future build
                // skips it (or a patch order change hides it) run the sequence once here.
                if (!sawWindow1 && !sawWindow2 && !sawWindow3 && !fallbackRan)
                {
                    fallbackRan = true;
                    Log?.Warning("Night tick: RunWindow never fired this night; running the fallback sequence");
                    ExecuteWindow(1);
                    ExecuteWindow(2);
                    ExecuteWindow(3);
                }
            }
            catch (Exception ex)
            {
                Log?.Warning("Night tick fallback failed (" + ex.GetType().Name + ")");
            }
            finally
            {
                NightTickActive = false;
                BusLogic.BeginRun();
            }
        }

        private static void OnWakingUpEarly()
        {
            // Defensive: a sleep sequence interrupted by a wake must not leave the gate open.
            NightTickActive = false;
        }

        private static void OnGameLoadedLate()
        {
            NightTickActive = false;
            sawWindow1 = false;
            sawWindow2 = false;
            sawWindow3 = false;
            fallbackRan = false;
        }

        // Harmony patch entry

        /// <summary>
        /// Called from the HopperHelper.RunWindow postfix. Never throws into the game's EndNight.
        /// </summary>
        public static void HandleRunWindow(int window)
        {
            if (window == 1)
            {
                sawWindow1 = true;
            }
            else if (window == 2)
            {
                sawWindow2 = true;
            }
            else if (window == 3)
            {
                sawWindow3 = true;
            }

            if (!GateAllows(SaveManager.IsDecoding, PlayerStore.Instance != null, NightTickActive))
            {
                return;
            }

            try
            {
                ExecuteWindow(window);
            }
            catch (Exception ex)
            {
                Log?.Warning("Night tick window " + window + " failed (" + ex.GetType().Name + ")");
            }
        }

        /// <summary>
        /// F9 "Run Night Tick Now": bypasses the sleep gate (never the save/decoding guard) and runs
        /// window 1 -> 2 -> 3 exactly once. Returns false when the game is not ready.
        /// </summary>
        public static bool RunNow()
        {
            if (!CanRunNow())
            {
                Log?.Warning("Night tick skipped: no loaded save or save decoding is active");
                return false;
            }

            BusLogic.BeginRun();
            ExecuteWindow(1);
            ExecuteWindow(2);
            ExecuteWindow(3);
            return true;
        }

        // execution

        private static void ExecuteWindow(int window)
        {
            if (window != 1 && window != 2 && window != 3)
            {
                return;
            }

            if (!CanRunNow())
            {
                return;
            }

            List<GameItem> candidates;
            try
            {
                candidates = PlayerStore.Instance.FindAllItem();
            }
            catch (Exception ex)
            {
                Log?.Warning("Night tick could not scan the shop (" + ex.GetType().Name + ")");
                return;
            }

            if (candidates == null)
            {
                return;
            }

            if (window == 1)
            {
                // verify network power pool and settle nightly upkeep once per night.
                // Offline networks skip automation cleanly without losing or mutating items.
                int upkeep = NetworkPower.ComputeNightlyUpkeep(candidates);
                if (!NetworkPower.TryConsume(candidates, upkeep, Log))
                {
                    Log?.Warning("Night tick window 1 skipped: ME network is offline (insufficient power)");
                    return;
                }

                // The import bus is a sink for automatic insertions as well as a nightly sweep; rebuild
                // its container→bus bindings from the current config before sweeping.
                ImportBusInterceptor.RebuildBindings(candidates);
            }
            else if (!NetworkPower.IsOnline(candidates))
            {
                Log?.Warning("Night tick window " + window + " skipped: ME network is offline");
                return;
            }

            NetworkStorage network = new NetworkStorage();
            network.RebuildFrom(candidates);
            int day = ProviderLogic.CurrentDay();

            if (window == 1)
            {
                // dispatch crafting-job processing steps before provider push so machines
                // receive newly queued inputs on the same night.
                CraftingJobs.RunTick(candidates, network, Log, day, notifyProviders: false);

                // feed machines before the import sweep, so freshly pushed inputs are visible.
                ProviderRunResult providers = ProviderLogic.RunPush(network, candidates, Log);
                Log?.Log("Night tick window 1: providers=" + providers.Providers +
                    " pushed=" + providers.Pushed + " errors=" + providers.Errors);
                // if any slot is now waiting, keep collecting outputs between nights.
                ProviderTicker.Wake();
            }
            else if (window == 2)
            {
                // collect machine outputs, then advance crafting jobs (crafting steps +
                // processing credit + recursive progression). Export delivery stays in window 3.
                ProviderRunResult providers = ProviderLogic.RunPull(network, candidates, Log);
                CraftingJobs.RunTick(candidates, network, Log, day, notifyProviders: false);
                Log?.Log("Night tick window 2: providers=" + providers.Providers +
                    " pulled=" + providers.Pulled + " errors=" + providers.Errors);
                ProviderTicker.Wake();
                return;
            }
            else if (window == 3)
            {
                // deliver any finished job outputs before export buses push to targets.
                CraftingJobs.RunTick(candidates, network, Log, day, notifyProviders: false);
            }

            BusRunResult result = window == 1
                ? BusLogic.RunImportBuses(network, candidates, Log)
                : BusLogic.RunExportBuses(network, candidates, Log);
            BusRunResult fluidResult = window == 1
                ? BusLogic.RunFluidImportBuses(network, candidates, Log)
                : BusLogic.RunFluidExportBuses(network, candidates, Log);

            Log?.Log("Night tick window " + window + ": buses=" + (result.BusesVisited + fluidResult.BusesVisited) +
                " movedBuses=" + (result.BusesMoved + fluidResult.BusesMoved) +
                " units=" + result.UnitsMoved +
                " fluidUL=" + fluidResult.FluidMovedUL +
                " returned=" + result.UnitsReturned +
                " errors=" + (result.Errors + fluidResult.Errors));
        }
    }
}
