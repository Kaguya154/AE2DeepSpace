// Continuous 1-second ticker for ME Import/Export Buses (Item & Fluid).
//
// Follows the exact safety contract of ProviderTicker:
// * Uses ModHelper.StartCoroutine (never a thread).
// * Skips ticks while SaveManager.IsDecoding or when ME NetworkPower is offline.
// * Stops cleanly when PlayerStore.Instance == null or on mod disable.
// * Holds zero static GameItem/GameInventory references.
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace AE2DeepSpace.Core
{
    public static class BusTicker
    {
        public const float TickIntervalSeconds = 1.0f;

        private static bool active;
        private static bool running;
        private static int generation;

        internal static bool IsRunning => running;

        /// <summary>Starts the shared 1-second bus ticker (idempotent).</summary>
        public static void Start()
        {
            if (running)
            {
                return;
            }

            if (SaveManager.IsDecoding || PlayerStore.Instance == null)
            {
                return;
            }

            active = true;
            running = true;
            int current = ++generation;

            try
            {
                ModHelper.StartCoroutine(Ae2.MOD_ID, TickLoop(current));
            }
            catch (Exception)
            {
                active = false;
                running = false;
            }
        }

        /// <summary>Stops the ticker cleanly (mod disable / scene teardown).</summary>
        public static void Stop()
        {
            active = false;
            running = false;
            generation++;
        }

        /// <summary>Resets and starts after a save loads.</summary>
        public static void OnGameLoaded()
        {
            Stop();
            Start();
        }

        private static IEnumerator TickLoop(int generationAtStart)
        {
            while (active && generationAtStart == generation)
            {
                yield return new WaitForSecondsRealtime(TickIntervalSeconds);

                if (!active || generationAtStart != generation)
                {
                    break;
                }

                if (SaveManager.IsDecoding)
                {
                    continue;
                }

                if (PlayerStore.Instance == null)
                {
                    break;
                }

                try
                {
                    TickOnce();
                }
                catch (Exception ex)
                {
                    CellStore.Log?.Warning("BusTicker tick failed (" + ex.GetType().Name + ")");
                }
            }

            if (generationAtStart == generation)
            {
                running = false;
            }
        }

        private static void TickOnce()
        {
            IReadOnlyList<GameItem> candidates;
            try
            {
                candidates = PlayerStore.Instance.FindAllItem();
            }
            catch (Exception)
            {
                return;
            }

            if (candidates == null || !BusLogic.HasAnyIoBus(candidates))
            {
                return;
            }

            if (!NetworkPower.IsOnline(candidates))
            {
                return;
            }

            NetworkStorage network = new NetworkStorage();
            try
            {
                network.RebuildFrom(candidates);
            }
            catch (Exception)
            {
                return;
            }

            bool moved = BusLogic.RunAllContinuousTick(network, candidates, CellStore.Log);
            if (moved)
            {
                NetworkStorage.Current.Invalidate();
                try
                {
                    UI.TerminalWindow.RefreshAfterJobTick();
                }
                catch (Exception)
                {
                    // Terminal may be closed or closing.
                }
            }
        }
    }
}
