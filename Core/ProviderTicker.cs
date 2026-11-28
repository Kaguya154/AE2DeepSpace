// continuous pattern-provider tick with exponential backoff.
//
// The nightly windows (Core/NightlyTick.cs: window 1 push, window 2 pull) stay the fallback. While a
// provider still has pending work between nights, ONE shared coroutine ticks every second:
// * pending work = a slot in the `waiting` state (input pushed, output not collected yet), a
// terminal request for that provider, or a provider that made progress on the previous tick
// ("carryover": after a successful pull it may immediately be fed again);
// * each tick drains the return buffer, pushes every eligible idle pattern and pulls waiting slots
// through ProviderLogic.RunProviderTick (same code path as the nightly pass, same rollback rules);
// * a failed push backs off 1 s -> 2 s -> 4 s -> ... -> 60 s. Day change, a successful pull (any real
// progress) or a new terminal request resets the interval to 1 s;
// * the loop stops as soon as no pending work remains.
//
// Safety: this is a coroutine on ModHelper.StartCoroutine (232325), never a thread. It never runs while
// SaveManager.IsDecoding (it skips that interval) or while PlayerStore.Instance is null (main menu —
// the loop stops and a later Wake starts it again). No static GameItem/GameInventory field exists:
// pending providers are tracked by uniqueId only.
//
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace AE2DeepSpace.Core
{
    public static class ProviderTicker
    {
        /// <summary>First interval and the value every reset returns to.</summary>
        public const float BaseIntervalSeconds = 1f;

        /// <summary>Backoff cap (1, 2, 4, 8, 16, 32, 60).</summary>
        public const float MaxIntervalSeconds = 60f;

        private static bool active;
        private static bool running;
        private static int generation;
        private static float intervalSeconds = BaseIntervalSeconds;
        private static int lastDay = int.MinValue;

        // Pending providers by uniqueId (never a GameItem reference). Requested ids come from the
        // terminal CPU; carryover ids made progress on the previous tick.
        private static readonly HashSet<int> requested = new HashSet<int>();
        private static readonly HashSet<int> carryover = new HashSet<int>();

        internal static bool IsRunning => running;

        internal static float CurrentIntervalSeconds => intervalSeconds;

        internal static bool HasRequest(int providerUniqueId)
        {
            return requested.Contains(providerUniqueId);
        }

        /// <summary>
        /// Starts the shared ticker (idempotent). Called after the nightly provider windows and by
        /// NotifyTerminalRequest. Does nothing before a save is loaded; Wake again after loading.
        /// </summary>
        public static void Wake()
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
                // 232325: the mod loader owns the coroutine and stops it on mod disable.
                ModHelper.StartCoroutine(Ae2.MOD_ID, TickLoop(current));
            }
            catch (Exception)
            {
                active = false;
                running = false;
            }
        }

        /// <summary>Stops the ticker and forgets every pending id (mod disable / scene teardown).</summary>
        public static void Stop()
        {
            active = false;
            running = false;
            generation++;
            intervalSeconds = BaseIntervalSeconds;
            lastDay = int.MinValue;
            requested.Clear();
            carryover.Clear();
        }

        /// <summary>
        /// hook: the terminal crafting CPU queued a push request for this provider. Resets the
        /// backoff immediately and starts/keeps the ticker alive until the request succeeds.
        /// </summary>
        public static void NotifyTerminalRequest(GameItem provider)
        {
            if (provider == null)
            {
                return;
            }

            int id;
            try
            {
                id = provider.uniqueId;
            }
            catch (Exception)
            {
                return; // a destroyed item cannot be requested
            }

            if (id == 0)
            {
                return;
            }

            requested.Add(id);
            intervalSeconds = BaseIntervalSeconds;
            Wake();
        }

        /// <summary>Forgets one provider's terminal request (successful push or cancelled request).</summary>
        public static void ClearTerminalRequest(GameItem provider)
        {
            if (provider == null)
            {
                return;
            }

            try
            {
                requested.Remove(provider.uniqueId);
            }
            catch (Exception)
            {
                // Destroyed item: its id no longer matters.
            }
        }

        /// <summary>
        /// a processing job ended (done/failed/cancelled). Drops both the terminal request
        /// and the carryover flag by uniqueId, so a destroyed provider can still be forgotten.
        /// </summary>
        public static void ForgetProviderRequest(int providerUniqueId)
        {
            if (providerUniqueId == 0)
            {
                return;
            }

            requested.Remove(providerUniqueId);
            carryover.Remove(providerUniqueId);
        }

        /// <summary>
        /// Game-loaded hook: drops ids from the previous save and restarts the ticker. When nothing is
        /// waiting the first tick finds no work and the coroutine exits immediately.
        /// </summary>
        public static void OnGameLoaded()
        {
            Stop();
            Wake();
        }

        private static IEnumerator TickLoop(int generationAtStart)
        {
            while (active && generationAtStart == generation)
            {
                float wait = intervalSeconds;
                yield return new WaitForSecondsRealtime(wait); // real time; shop time scale is irrelevant

                if (!active || generationAtStart != generation)
                {
                    break;
                }

                if (SaveManager.IsDecoding)
                {
                    continue; // never touch items mid-decode; retry on the next interval
                }

                if (PlayerStore.Instance == null)
                {
                    break; // main menu: stop; a later Wake (game load / night tick) restarts
                }

                bool pending;
                try
                {
                    pending = TickOnce(generationAtStart);
                }
                catch (Exception)
                {
                    pending = false; // a failed tick must not wedge the coroutine
                }

                if (!pending)
                {
                    break; // no waiting slots, requests or carryover: stop until the next Wake
                }
            }

            if (generationAtStart == generation)
            {
                running = false;
            }
        }

        /// <summary>
        /// One shared tick. Returns true when work remains (the coroutine keeps looping). Does exactly
        /// one PlayerStore scan for the provider list plus one NetworkStorage rebuild for transfers.
        /// </summary>
        private static bool TickOnce(int generationAtStart)
        {
            IReadOnlyList<GameItem> candidates;
            try
            {
                candidates = PlayerStore.Instance.FindAllItem();
            }
            catch (Exception)
            {
                return false;
            }

            if (candidates == null)
            {
                return false;
            }

            // pause automation cleanly when the ME network has no usable power.
            // Keep the ticker alive on backoff so automation resumes automatically once power returns.
            if (!NetworkPower.IsOnline(candidates))
            {
                intervalSeconds = Math.Min(intervalSeconds * 2f, MaxIntervalSeconds);
                return requested.Count > 0 || carryover.Count > 0;
            }

            List<GameItem> providers = ProviderLogic.FindProviders(candidates);
            int day = ProviderLogic.CurrentDay();
            if (day != lastDay)
            {
                lastDay = day;
                intervalSeconds = BaseIntervalSeconds; // day change resets the backoff
            }

            if (providers.Count == 0)
            {
                // No providers does not mean no work: a crafting CPU can still be running a job.
                requested.Clear();
                carryover.Clear();
            }

            NetworkStorage network = null;
            try
            {
                network = new NetworkStorage();
                network.RebuildFrom(candidates);
            }
            catch (Exception)
            {
                network = null;
            }

            bool anyProgress = false;
            bool anyFailure = false;
            Dictionary<int, HashSet<int>> activeJobSlots = CraftingJobs.CollectActiveProviderSlots(candidates);
            HashSet<int> noPushSlots = new HashSet<int>();

            foreach (GameItem provider in providers)
            {
                if (!active || generationAtStart != generation)
                {
                    return false;
                }

                int id;
                try
                {
                    id = provider.uniqueId;
                }
                catch (Exception)
                {
                    continue;
                }

                bool waitingBefore = ProviderLogic.HasWaitingSlot(provider);
                HashSet<int> jobSlots = null;
                bool hasJobSlots = id != 0 &&
                    activeJobSlots.TryGetValue(id, out jobSlots) &&
                    jobSlots != null && jobSlots.Count > 0;
                bool isPending = waitingBefore || hasJobSlots || (id != 0 && requested.Contains(id)) ||
                    (id != 0 && carryover.Contains(id));
                if (!isPending || network == null)
                {
                    continue;
                }

                // Only push slots actively claimed by a running/queued crafting job during ticker ticks.
                // Cancelled or unrequested idle slots must never be auto-re-pushed between nights.
                HashSet<int> allowedPushSlots = hasJobSlots ? jobSlots : noPushSlots;
                ProviderTickResult result = ProviderLogic.RunProviderTick(network, provider, CellStore.Log,
                    day, allowedPushSlots);
                bool progressed = result.Pushed + result.Pulled > 0;
                bool waitingAfter = ProviderLogic.HasWaitingSlot(provider);

                if (progressed)
                {
                    anyProgress = true;
                    if (id != 0)
                    {
                        if (waitingAfter || hasJobSlots)
                        {
                            carryover.Add(id); // keep feeding/collecting while a job or wait is active
                        }
                        else
                        {
                            carryover.Remove(id);
                        }

                        if (result.Pushed > 0)
                        {
                            requested.Remove(id); // the terminal request was satisfied
                        }
                    }
                }
                else
                {
                    if (id != 0)
                    {
                        carryover.Remove(id);
                    }

                    // Waiting with no output yet is normal machine latency, not a failed push.
                    if (result.Errors > 0)
                    {
                        anyFailure = true;
                        // A request this provider cannot satisfy must not keep the shared ticker
                        // spinning forever (e.g. a processing job whose pattern has no machine yet).
                        requested.Remove(id);
                    }
                    else if (!waitingAfter && id != 0 && requested.Contains(id))
                    {
                        anyFailure = true;
                        requested.Remove(id);
                    }
                }
            }

            // Single-step crafting jobs execute here, and processing jobs advance by crediting the
            // primary output their provider collected. Their progress keeps the coroutine alive.
            bool jobsPending = false;
            try
            {
                jobsPending = CraftingJobs.RunTick(candidates, network, CellStore.Log, day);
            }
            catch (Exception)
            {
                jobsPending = false; // a failed job tick must not wedge the coroutine
            }

            // Event seam: a job can change state every tick (submit/step/completion/failure/cancel).
            // CraftingJobs.Revision changes only when WriteJobs actually rewrote the tag, so this is
            // cheap when nothing moved and the page rebuilds itself when something did.
            try
            {
                AE2DeepSpace.UI.TerminalWindow.RefreshJobsIfChanged();
            }
            catch (Exception)
            {
                // The terminal may be closing; the next open rebuilds from the authoritative tags.
            }

            if (jobsPending)
            {
                intervalSeconds = BaseIntervalSeconds;
            }

            if (anyProgress)
            {
                intervalSeconds = BaseIntervalSeconds;
                try
                {
                    // Provider pulls insert products into cell tags; the terminal grid cannot see the
                    // CellStore mutation through its inventory hooks, so repaint after real progress.
                    AE2DeepSpace.UI.TerminalWindow.RefreshAfterJobTick();
                }
                catch (Exception)
                {
                    // The terminal may be closing; the next open rebuilds from the authoritative tags.
                }
            }
            else if (anyFailure)
            {
                intervalSeconds = Math.Min(intervalSeconds * 2f, MaxIntervalSeconds);
            }

            // Stop when nothing is waiting, requested, carried over or executing. A provider that timed
            // out or whose request cannot be satisfied has its request dropped above.
            if (jobsPending)
            {
                return true;
            }

            if (requested.Count > 0 || carryover.Count > 0)
            {
                return true;
            }

            foreach (GameItem provider in providers)
            {
                if (ProviderLogic.HasWaitingSlot(provider))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
