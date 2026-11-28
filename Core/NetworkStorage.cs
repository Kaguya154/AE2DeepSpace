// the shop-wide ME network view .
//
// Rebuild performs exactly one PlayerStore.Instance.FindAllItem pass , keeps
// only owned items carrying AE2_DRIVE_TAG, then reads each drive's cell grid and every AE2_CELL_TAG
// cell in stable grid order .
//
// Priority order :
// * list order: priority DESCENDING, then uniqueId ASCENDING (stable);
// * insertion walks that list forward (high priority fills first);
// * extraction walks it backward (low priority drains first).
//
// No static field ever stores a GameItem or GameInventory. The view is instance data reachable through
// the static Current accessor, invalidated on game load (ModEntry.OnGameLoadedLate) and rebuilt lazily
// on the next UI open / operation, so stale references do not cross scenes .
//
using System;
using System.Collections.Generic;
using AE2DeepSpace.Items;

namespace AE2DeepSpace.Core
{
    /// <summary>One cell item inside a drive. Holds a live reference; never stored statically.</summary>
    public sealed class CellView
    {
        public GameItem Item;
        public CellTier Tier;
        public bool IsFluid;
    }

    /// <summary>Per-drive aggregate. Holds the live drive reference; never stored statically.</summary>
    public sealed class DriveView
    {
        public GameItem Item;
        public int Priority;
        public int UniqueId;
        public bool Valid;
        public int CellCount;

        // Item storage (used units / capacity units / distinct item variants).
        public int UsedUnits;
        public int CapacityUnits;
        public int TypeCount;

        // Fluid storage, always long because 4k+ exceeds int32 µL .
        public long FluidUsedUL;
        public long FluidCapacityUL;
        public int FluidTypeCount;

        internal readonly List<CellView> Cells = new List<CellView>();
    }

    /// <summary>
    /// One item variant aggregated across every drive and cell. Holds only strings and a snapshot
    /// (never a live GameItem), so it is safe to cache between UI rebuilds. `Count` is the sum over
    /// every cell; all entries sharing (Id, StateKey) are merged with CellStore.VariantKey.
    /// </summary>
    public sealed class ItemVariantView
    {
        public string Id;
        public string StateKey;
        public ItemSnapshot Sample;
        public int Count;
    }

    /// <summary>
    /// One bulk liquid aggregated across every fluid cell. The 3B-2 terminal will use this for the
    /// fluid cells and icon menu; 3B-1 only exposes the data .
    /// </summary>
    public sealed class FluidVariantView
    {
        public string LiquidId;
        public long AmountUL;
        public string DisplayName;
    }

    /// <summary>
    /// One storage bus discovered by the scan. Holds live references for this rebuild only (never a
    /// static field); Invalidated views are cleared. Invalid targets stay listed so the config window
    /// and self-test can report them, but they contribute nothing to storage totals or transfers.
    /// </summary>
    public sealed class StorageBusView
    {
        public GameItem Item;
        public int UniqueId;
        public BusConfig Config;
        public TargetStorage Target;
        public bool Shadowed;

        public bool Valid => Target != null && Target.IsValid;

        public string ErrorKey => Target != null ? Target.ErrorKey : null;

        public int Priority => Config != null ? Config.priority : 0;

        public int TargetItemCount => Valid ? Target.CountItems() : 0;

        // Per-bus totals (summed into the network totals by Recount).
        public int UsedUnits;
        public int CapacityUnits;
        public int TypeCount;
        public long FluidUsedUL;
        public long FluidCapacityUL;
        public int FluidTypeCount;
    }

    /// <summary>One entry in the priority-ordered transfer walk: a drive or a deduped storage bus.</summary>
    internal sealed class ProviderView
    {
        public DriveView Drive;
        public StorageBusView Bus;
        public int OrderIndex;

        public bool IsBus => Bus != null;

        public int Priority => IsBus ? Bus.Priority : Drive.Priority;

        public int UniqueId => IsBus ? Bus.UniqueId : Drive.UniqueId;
    }

    public sealed class NetworkStorage
    {
        // The only static reference: an instance whose fields are cleared by Invalidate. No static
        // GameItem/GameInventory field exists anywhere in this class.
        private static NetworkStorage current;

        public static NetworkStorage Current
        {
            get
            {
                if (current == null)
                {
                    current = new NetworkStorage();
                }

                return current;
            }
        }

        private static ModLog Log => CellStore.Log;

        // Explicit item source used by tests and (+) callers that already have a candidate list.
        // Null means "scan PlayerStore.Instance.FindAllItem" and is the state of Current forever.
        private IReadOnlyList<GameItem> source;

        private readonly List<DriveView> drives = new List<DriveView>();
        private readonly List<StorageBusView> storageBuses = new List<StorageBusView>();
        private readonly List<ProviderView> insertProviders = new List<ProviderView>();
        private readonly List<ProviderView> extractProviders = new List<ProviderView>();
        private bool dirty = true;

        // External-target change hooks . While a transfer is running, an onSlotAddItemEndFunc
        // fired by the target container must NOT invalidate this view: TryInsertItem/TryExtractItem are
        // enumerating insertProviders/extractProviders. The handler sets targetChangePending instead, and
        // the outermost transfer schedules exactly one deferred refresh when it finishes.
        private int transferDepth;
        private bool targetChangePending;

        // Diagnostics for the self-test: how many times an attached target-container callback fired.
        // A plain counter, not a reference; it proves the hook is installed without needing the UI.
        private static int targetChangeNotifications;

        internal static int TargetChangeNotifications => targetChangeNotifications;

        // Deferred, coalesced target-change refresh (perf). A slot callback fires while the game is
        // mid-insert; rebuilding the network and repopulating the terminal inline stalls that insert
        // (~500 ms observed when dropping an item into a bus target). Instead the hook only sets a
        // static dirty flag and a timestamp and schedules ONE deferred callback; every event inside
        // the 50 ms window collapses into that single rebuild. ApplyPendingRefresh clears the flag
        // first, so a callback fired by the rebuild itself can schedule the next refresh.
        private const float RefreshDelaySeconds = 0.05f;

        private static bool refreshPending;
        private static bool refreshScheduled;
        private static float refreshPendingTime;
        private static int refreshGeneration;

        internal static bool RefreshPending => refreshPending;

        internal static float RefreshPendingAge =>
            refreshPending ? UnityEngine.Time.unscaledTime - refreshPendingTime : 0f;

        // Aggregated variant views . They contain no live GameItem/GameInventory
        // references, so keeping them between frames is safe; they are rebuilt lazily and dropped by
        // Invalidate exactly like the drive views.
        private readonly List<ItemVariantView> itemVariants = new List<ItemVariantView>();
        private readonly List<FluidVariantView> fluidVariants = new List<FluidVariantView>();
        private readonly Dictionary<string, int> itemCountsById =
            new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> itemCountsByExactKey =
            new Dictionary<string, int>(StringComparer.Ordinal);
        private bool variantsDirty = true;

        private int usedUnits;
        private int capacityUnits;
        private int typeCount;
        private long fluidUsedUL;
        private long fluidCapacityUL;
        private int fluidTypeCount;

        // aggregate access

        public IReadOnlyList<DriveView> Drives
        {
            get
            {
                EnsureRebuilt();
                return drives;
            }
        }

        public int DriveCount
        {
            get
            {
                EnsureRebuilt();
                return drives.Count;
            }
        }

        /// <summary>Every discovered bus, including invalid targets and shadowed duplicates.</summary>
        public IReadOnlyList<StorageBusView> StorageBuses
        {
            get
            {
                EnsureRebuilt();
                return storageBuses;
            }
        }

        public int StorageBusCount
        {
            get
            {
                EnsureRebuilt();
                return storageBuses.Count;
            }
        }

        /// <summary>Valid, deduped buses that actually contribute to the network.</summary>
        public int ActiveStorageBusCount
        {
            get
            {
                EnsureRebuilt();
                int count = 0;
                foreach (StorageBusView bus in storageBuses)
                {
                    if (bus.Valid && !bus.Shadowed)
                    {
                        count++;
                    }
                }

                return count;
            }
        }

        /// <summary>Priority-ordered provider count (drives + active buses); used by self-test/status.</summary>
        public int ProviderCount
        {
            get
            {
                EnsureRebuilt();
                return insertProviders.Count;
            }
        }

        /// <summary>Finds a live bus view by item uniqueId; null when absent or not scanned yet.</summary>
        public StorageBusView FindStorageBus(int uniqueId)
        {
            EnsureRebuilt();
            foreach (StorageBusView bus in storageBuses)
            {
                if (bus.UniqueId == uniqueId)
                {
                    return bus;
                }
            }

            return null;
        }

        public int UsedUnits
        {
            get
            {
                EnsureRebuilt();
                return usedUnits;
            }
        }

        public int CapacityUnits
        {
            get
            {
                EnsureRebuilt();
                return capacityUnits;
            }
        }

        /// <summary>Distinct item variants across all item cells.</summary>
        public int TypeCount
        {
            get
            {
                EnsureRebuilt();
                return typeCount;
            }
        }

        public long FluidUsedUL
        {
            get
            {
                EnsureRebuilt();
                return fluidUsedUL;
            }
        }

        public long FluidCapacityUL
        {
            get
            {
                EnsureRebuilt();
                return fluidCapacityUL;
            }
        }

        public int FluidTypeCount
        {
            get
            {
                EnsureRebuilt();
                return fluidTypeCount;
            }
        }

        /// <summary>
        /// All item variants in the network, merged by (identifier, CellStore.VariantKey) across every
        /// drive and cell. Ordered by display name (case-insensitive) then identifier, so callers get a
        /// deterministic list without sorting again. Rebuilt lazily after Invalidate/mutations.
        /// </summary>
        public IReadOnlyList<ItemVariantView> ItemVariants()
        {
            EnsureRebuilt();
            EnsureVariants();
            return itemVariants;
        }

        /// <summary>
        /// All bulk liquids in the network, merged by liquidId. DisplayName comes from the game's
        /// Liquid.displayName (140478). 3B-2 consumes this; 3B-1 only exposes it.
        /// </summary>
        public IReadOnlyList<FluidVariantView> FluidVariants()
        {
            EnsureRebuilt();
            EnsureVariants();
            return fluidVariants;
        }

        /// <summary>
        /// O(1) total unit count for one item identifier across all drives and active storage buses.
        /// </summary>
        public int GetItemCount(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return 0;
            }

            EnsureRebuilt();
            EnsureVariants();
            return itemCountsById.TryGetValue(id, out int count) ? count : 0;
        }

        /// <summary>
        /// O(1) unit count for an exact (identifier, stateKey) variant, or total for the identifier
        /// when <paramref name="stateKey"/> is null or empty.
        /// </summary>
        public int GetItemCount(string id, string stateKey)
        {
            if (string.IsNullOrEmpty(id))
            {
                return 0;
            }

            if (string.IsNullOrEmpty(stateKey))
            {
                return GetItemCount(id);
            }

            EnsureRebuilt();
            EnsureVariants();
            return itemCountsByExactKey.TryGetValue(id + "\u0000" + stateKey, out int count) ? count : 0;
        }

        /// <summary>Returns a fresh copy of identifier -> total count for crafting </summary>
        public Dictionary<string, int> CopyItemCountsById()
        {
            EnsureRebuilt();
            EnsureVariants();
            return new Dictionary<string, int>(itemCountsById, StringComparer.Ordinal);
        }

        /// <summary>Returns a fresh copy of exact (id + \0 + stateKey) -> count for exact </summary>
        public Dictionary<string, int> CopyItemCountsByExactKey()
        {
            EnsureRebuilt();
            EnsureVariants();
            return new Dictionary<string, int>(itemCountsByExactKey, StringComparer.Ordinal);
        }

        // lifecycle

        /// <summary>
        /// Marks the view stale and drops every cached GameItem reference immediately. The next access
        /// rebuilds from the same source (shop scan, or the explicit list passed to RebuildFrom).
        /// </summary>
        public void Invalidate()
        {
            dirty = true;
            variantsDirty = true;
            ClearViews();
            itemVariants.Clear();
            fluidVariants.Clear();
            itemCountsById.Clear();
            itemCountsByExactKey.Clear();
            ResetTotals();
        }

        /// <summary>Forces an immediate rebuild (F9 "Force Rebuild").</summary>
        public static void ForceRebuild()
        {
            Current.Rebuild();
        }

        /// <summary>
        /// Forgets the explicit item list passed to <see cref="RebuildFrom"/> and returns to scanning
        /// PlayerStore.Instance. Self-tests call this in finally: without it the shared Current instance
        /// would keep rebuilding from destroyed fixtures after the test ends.
        /// </summary>
        public void ResetSource()
        {
            source = null;
            Invalidate();
        }

        /// <summary>
        /// Rebuilds from the current source. With no explicit source this is one
        /// PlayerStore.Instance.FindAllItem pass . Cheap enough for UI open /
        /// tick: no per-frame work, no LINQ, no allocations beyond the scan result and view objects.
        /// </summary>
        public void Rebuild()
        {
            IReadOnlyList<GameItem> items = source;
            if (items == null)
            {
                PlayerStore store = PlayerStore.Instance;
                if (store == null || SaveManager.IsDecoding)
                {
                    // No loaded save yet: report an empty network but stay dirty so the first UI open
                    // after the save loads retries. Reading during decode is forbidden .
                    ClearViews();
                    ResetTotals();
                    dirty = true;
                    return;
                }

                try
                {
                    items = store.FindAllItem();
                }
                catch (Exception ex)
                {
                    Log?.Warning("NetworkStorage scan failed (" + ex.GetType().Name + "); keeping the empty view");
                    ClearViews();
                    ResetTotals();
                    dirty = true;
                    return;
                }
            }

            List<DriveView> found = new List<DriveView>();
            List<StorageBusView> foundBuses = new List<StorageBusView>();
            HashSet<int> seen = new HashSet<int>();
            HashSet<int> seenBuses = new HashSet<int>();
            int unreadable = 0;

            foreach (GameItem item in items)
            {
                if (item == null)
                {
                    continue;
                }

                try
                {
                    if (item.IsTag(Ae2.AE2_STORAGE_BUS_TAG))
                    {
                        int busId = item.uniqueId;
                        if (busId != 0 && !seenBuses.Add(busId))
                        {
                            continue;
                        }

                        // Reuses this single FindAllItem pass for item:<uniqueId> resolution.
                        foundBuses.Add(BuildBus(item, busId, items));
                        continue;
                    }

                    if (!item.IsTag(Ae2.AE2_DRIVE_TAG))
                    {
                        continue;
                    }

                    // FindAllItem already returns distinct items, but a duplicated view (e.g. a drive
                    // item referenced twice by a future container implementation) must not double-count.
                    int uniqueId = item.uniqueId;
                    if (uniqueId != 0 && !seen.Add(uniqueId))
                    {
                        continue;
                    }

                    DriveView view = BuildDrive(item, uniqueId);
                    if (!view.Valid)
                    {
                        Log?.Warning("NetworkStorage skipped drive '" + SafeIdentifier(item) +
                            "' (#" + uniqueId + "): its cell inventory is missing");
                        continue;
                    }

                    found.Add(view);
                }
                catch (Exception)
                {
                    // A GameItem destroyed mid-scan throws MissingReferenceException on member access.
                    // Skip it; the rest of the network stays usable.
                    unreadable++;
                }
            }

            if (unreadable > 0)
            {
                Log?.Warning("NetworkStorage skipped " + unreadable.ToString() +
                    " item(s) destroyed or unreadable during the scan");
            }

            drives.Clear();
            drives.AddRange(found);

            // Priority DESCENDING, then uniqueId ASCENDING: a total order, so List.Sort is deterministic.
            drives.Sort(CompareDrives);

            storageBuses.Clear();
            storageBuses.AddRange(foundBuses);
            DeduplicateBuses();
            storageBuses.Sort(CompareBusesByUniqueId);

            BuildProviders();
            InstallTargetHooks();
            dirty = false;
            Recount();
        }

        /// <summary>
        /// Rebuilds from an explicit item list (self-test and later bus resolvers) and remembers it as
        /// the source for subsequent Rebuild calls. Never inserts anything into the shop.
        /// </summary>
        public void RebuildFrom(IReadOnlyList<GameItem> candidates)
        {
            source = candidates;
            Rebuild();
        }

        private void EnsureRebuilt()
        {
            if (dirty)
            {
                Rebuild();
            }
        }

        /// <summary>Drops every live reference held by the rebuilt view (not the item source).</summary>
        private void ClearViews()
        {
            drives.Clear();
            storageBuses.Clear();
            insertProviders.Clear();
            extractProviders.Clear();
        }

        // target change hooks
        //
        // Event-driven terminal refresh for storage-bus targets (the same shape as the drive fix in
        // Items/Drive.cs). GameInventoryFunc.onSlotAddItemEndFunc/onSlotRemoveItemEndFunc (196438/196444)
        // fire from UncheckedAccept/Expel. Hooks are attached idempotently WITHOUT keeping any
        // GameItem/GameInventory field in a static: the multicast invocation list itself is the
        // "already hooked?" record. GameInventory is a plain TagSystem (not a UnityEngine.Object), so
        // GetInstanceID does not exist on it; delegate identity is both available and exact.

        private void InstallTargetHooks()
        {
            // Built-in EmporiumEntry inventories: hook once per live instance. Cheap and idempotent, so
            // a rebuilt save/scene picks up the new instances without any startup ordering assumption.
            HookEmporiumTargets();

            foreach (StorageBusView bus in storageBuses)
            {
                if (bus == null || !bus.Valid || bus.Target == null)
                {
                    continue;
                }

                foreach (GameInventory inventory in bus.Target.Inventories)
                {
                    WatchInventory(inventory);
                }
            }
        }

        /// <summary>
        /// Idempotently chains both slot callbacks on the twelve built-in EmporiumEntry inventories.
        /// Safe to call before a save is loaded (em: null) and on every rebuild.
        /// </summary>
        public static void HookEmporiumTargets()
        {
            EmporiumEntry entry = EmporiumEntry.Instance;
            if (entry == null)
            {
                return;
            }

            WatchInventory(entry.frontInvinvElement);
            WatchInventory(entry.backInvinvElement);
            WatchInventory(entry.backInvinvElementCounter);
            WatchInventory(entry.showcaseElement);
            WatchInventory(entry.invElement);
            WatchInventory(entry.hiddenElement);
            WatchInventory(entry.afterhourInventory);
            WatchInventory(entry.hirelingInv);
            WatchInventory(entry.vendingMachineElement);
            WatchInventory(entry.vendingFountainElement);
            WatchInventory(entry.soldElement);
            WatchInventory(entry.trashcanInvElement);
        }

        private static void WatchInventory(GameInventory inventory)
        {
            if (inventory == null)
            {
                return;
            }

            try
            {
                Action<GameItem, GameInventory, SlotMarker> hook = OnTargetInventoryChanged;
                if (!ContainsHook(inventory.onSlotAddItemEndFunc, hook))
                {
                    inventory.onSlotAddItemEndFunc += hook;
                }

                if (!ContainsHook(inventory.onSlotRemoveItemEndFunc, hook))
                {
                    inventory.onSlotRemoveItemEndFunc += hook;
                }
            }
            catch (Exception)
            {
                // A destroyed inventory cannot be hooked; the next rebuild tries the live instance.
            }
        }

        private static bool ContainsHook(Action<GameItem, GameInventory, SlotMarker> handlers,
            Action<GameItem, GameInventory, SlotMarker> hook)
        {
            if (handlers == null || hook == null)
            {
                return false;
            }

            Delegate[] list = handlers.GetInvocationList();
            for (int i = 0; i < list.Length; i++)
            {
                if (Equals(list[i], hook))
                {
                    return true;
                }
            }

            return false;
        }

        private static void OnTargetInventoryChanged(GameItem item, GameInventory inventory,
            SlotMarker slot)
        {
            targetChangeNotifications++;
            try
            {
                NetworkStorage network = Current;
                if (network.transferDepth > 0)
                {
                    // Never clear the provider lists while TryInsertItem/TryExtractItem enumerates them.
                    network.targetChangePending = true;
                    return;
                }

                // Never rebuild inline: this callback runs inside the game's UncheckedAccept/Expel.
                ScheduleTargetRefresh();
            }
            catch (Exception)
            {
                // Callbacks can fire during scene/game teardown; the next open rebuilds anyway.
            }
        }

        /// <summary>
        /// Marks the network stale and guarantees exactly one deferred refresh. Repeated events inside
        /// RefreshDelaySeconds coalesce into the already-scheduled callback.
        /// </summary>
        private static void ScheduleTargetRefresh()
        {
            refreshPending = true;
            refreshPendingTime = UnityEngine.Time.unscaledTime;
            if (refreshScheduled)
            {
                return;
            }

            refreshScheduled = true;
            int generation = refreshGeneration;

            // The 50 ms delay keeps the rebuild out of the game's insert path and batches a burst of
            // slot callbacks into one pass. No polling: an event always seeds a single callback.
            try
            {
                ModHelper.Delay(Ae2.MOD_ID, RefreshDelaySeconds,
                    () => ApplyPendingRefresh(Current, generation));
            }
            catch (Exception)
            {
                // Mod stop/scene teardown can reject new coroutines; the next UI open rebuilds anyway.
                refreshScheduled = false;
            }
        }

        /// <summary>
        /// Cancels every scheduled refresh (scene load, save reload, mod disable). A callback that was
        /// already queued becomes a no-op because its captured generation no longer matches.
        /// </summary>
        internal static void ResetRefreshScheduling()
        {
            refreshGeneration++;
            refreshPending = false;
            refreshScheduled = false;
            refreshPendingTime = 0f;
        }

        /// <summary>
        /// Applies a pending target-change refresh to the live network. Safe to call directly (the
        /// self-test does this instead of sleeping): it no-ops when nothing is pending.
        /// </summary>
        public static void ApplyPendingRefresh()
        {
            ApplyPendingRefresh(Current, refreshGeneration);
        }

        /// <summary>Self-test seam: applies the pending refresh to a test-owned network instance.</summary>
        internal static void ApplyPendingRefresh(NetworkStorage network)
        {
            ApplyPendingRefresh(network, refreshGeneration);
        }

        private static void ApplyPendingRefresh(NetworkStorage network, int generation)
        {
            // Clear the flag first: a slot callback fired by the rebuild can schedule the next refresh.
            if (generation != refreshGeneration)
            {
                return;
            }

            refreshScheduled = false;
            if (!refreshPending)
            {
                return;
            }

            refreshPending = false;
            refreshPendingTime = 0f;

            if (network == null)
            {
                return;
            }

            try
            {
                if (SaveManager.IsDecoding || PlayerStore.Instance == null)
                {
                    return;
                }

                if (network.transferDepth > 0)
                {
                    // A transfer is still running (possible across frames); retry afterwards.
                    network.targetChangePending = true;
                    ScheduleTargetRefresh();
                    return;
                }

                network.Invalidate();
                if (ReferenceEquals(network, Current))
                {
                    // Exactly one rebuild when the terminal is open; a cheap no-op when it is closed,
                    // in which case the network stays dirty and rebuilds on the next UI open.
                    UI.TerminalWindow.RefreshIfOpen();
                }
                else
                {
                    // Test seam: materialize the view so the self-test can assert on it directly.
                    network.Rebuild();
                }
            }
            catch (Exception)
            {
                // A callback can fire during scene/game teardown; the next open rebuilds anyway.
            }
        }

        private void BeginTransfer()
        {
            transferDepth++;
        }

        private void EndTransfer()
        {
            if (transferDepth > 0)
            {
                transferDepth--;
            }

            if (transferDepth == 0 && targetChangePending)
            {
                // The target changed during the transfer, so the view is stale. Schedule the usual
                // coalesced deferred rebuild instead of invalidating synchronously here.
                targetChangePending = false;
                ScheduleTargetRefresh();
            }
        }

        // storage buses

        private static StorageBusView BuildBus(GameItem bus, int uniqueId,
            IReadOnlyList<GameItem> items)
        {
            BusConfig config;
            try
            {
                config = BusConfigCodec.Read(bus);
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Storage bus #" + uniqueId.ToString() +
                    " config read failed (" + ex.GetType().Name + "); using defaults");
                config = BusConfigCodec.Default();
            }

            TargetStorage target;
            try
            {
                target = TargetResolver.Resolve(config.target, bus, items);
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Storage bus #" + uniqueId.ToString() +
                    " target resolution failed (" + ex.GetType().Name + ")");
                target = new TargetStorage
                {
                    Key = config.target ?? string.Empty,
                    IsValid = false,
                    ErrorKey = Ae2.UI_BUS_ERROR_NO_TARGET_KEY,
                };
            }

            return new StorageBusView
            {
                Item = bus,
                UniqueId = uniqueId,
                Config = config,
                Target = target,
            };
        }

        /// <summary>
        /// Two buses aimed at the same live target must expose it once. The winner is the highest
        /// priority bus (uniqueId ASC on ties); its mode/filter settings are the ones that apply, so a
        /// read-only higher-priority bus also protects the duplicate from being written through a
        /// lower-priority read/write bus.
        /// </summary>
        private void DeduplicateBuses()
        {
            if (storageBuses.Count < 2)
            {
                return;
            }

            List<StorageBusView> byPriority = new List<StorageBusView>(storageBuses);
            byPriority.Sort(CompareBusesForWinner);

            List<StorageBusView> winners = new List<StorageBusView>();
            foreach (StorageBusView candidate in byPriority)
            {
                candidate.Shadowed = false;
                if (!candidate.Valid)
                {
                    continue;
                }

                bool duplicate = false;
                foreach (StorageBusView winner in winners)
                {
                    if (winner.Target.Overlaps(candidate.Target))
                    {
                        duplicate = true;
                        break;
                    }
                }

                if (duplicate)
                {
                    candidate.Shadowed = true;
                }
                else
                {
                    winners.Add(candidate);
                }
            }
        }

        private static int CompareBusesForWinner(StorageBusView left, StorageBusView right)
        {
            int priority = right.Priority.CompareTo(left.Priority);
            if (priority != 0)
            {
                return priority;
            }

            int unique = left.UniqueId.CompareTo(right.UniqueId);
            if (unique != 0)
            {
                return unique;
            }

            return string.CompareOrdinal(SafeIdentifier(left.Item), SafeIdentifier(right.Item));
        }

        private static int CompareBusesByUniqueId(StorageBusView left, StorageBusView right)
        {
            int unique = left.UniqueId.CompareTo(right.UniqueId);
            if (unique != 0)
            {
                return unique;
            }

            return string.CompareOrdinal(SafeIdentifier(left.Item), SafeIdentifier(right.Item));
        }

        /// <summary>
        /// Builds both transfer orders from the same provider set:
        /// insert: priority DESC; drives before buses on ties; drives keep their stable order and
        /// buses tie-break by uniqueId ASC;
        /// extract: priority ASC; buses before drives on ties (lowest priority drains first);
        /// buses tie-break by uniqueId ASC and drives keep stable order.
        /// </summary>
        private void BuildProviders()
        {
            insertProviders.Clear();
            extractProviders.Clear();

            for (int i = 0; i < drives.Count; i++)
            {
                AddProvider(new ProviderView { Drive = drives[i], OrderIndex = i });
            }

            for (int i = 0; i < storageBuses.Count; i++)
            {
                StorageBusView bus = storageBuses[i];
                if (bus.Valid && !bus.Shadowed)
                {
                    AddProvider(new ProviderView { Bus = bus, OrderIndex = i });
                }
            }

            insertProviders.Sort(CompareProvidersForInsert);
            extractProviders.Sort(CompareProvidersForExtract);
        }

        private void AddProvider(ProviderView provider)
        {
            insertProviders.Add(provider);
            extractProviders.Add(provider);
        }

        private static int CompareProvidersForInsert(ProviderView left, ProviderView right)
        {
            int priority = right.Priority.CompareTo(left.Priority);
            if (priority != 0)
            {
                return priority;
            }

            if (left.IsBus != right.IsBus)
            {
                return left.IsBus ? 1 : -1; // drives first on insert ties
            }

            if (left.IsBus)
            {
                return left.UniqueId.CompareTo(right.UniqueId);
            }

            return left.OrderIndex.CompareTo(right.OrderIndex);
        }

        private static int CompareProvidersForExtract(ProviderView left, ProviderView right)
        {
            int priority = left.Priority.CompareTo(right.Priority);
            if (priority != 0)
            {
                return priority;
            }

            if (left.IsBus != right.IsBus)
            {
                return left.IsBus ? -1 : 1; // buses first on extract ties
            }

            if (left.IsBus)
            {
                return left.UniqueId.CompareTo(right.UniqueId);
            }

            return left.OrderIndex.CompareTo(right.OrderIndex);
        }

        private static bool BusAccepts(BusConfig config, string identifier)
        {
            if (config == null || config.filterMode == Ae2.BUS_FILTER_ALL)
            {
                return true;
            }

            bool listed = config.filters != null && config.filters.Contains(identifier);
            return config.filterMode == Ae2.BUS_FILTER_ALLOW ? listed : !listed;
        }

        private static int BusInsertItem(StorageBusView bus, ItemSnapshot snap, int remaining)
        {
            if (bus == null || !bus.Valid || remaining <= 0 || snap == null ||
                string.IsNullOrEmpty(snap.identifier) ||
                bus.Config.mode == Ae2.BUS_MODE_READ_ONLY ||
                !BusAccepts(bus.Config, snap.identifier))
            {
                return 0;
            }

            GameItem probe = null;
            try
            {
                probe = SnapshotCodec.Restore(snap);
                if (probe == null)
                {
                    return 0;
                }

                probe.SetAmount(remaining);
                int unplaced = bus.Target.TryInsert(probe, remaining);
                if (unplaced < 0)
                {
                    unplaced = 0;
                }

                if (unplaced > remaining)
                {
                    unplaced = remaining;
                }

                return remaining - unplaced;
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Storage bus insert failed (" + ex.GetType().Name + ")");
                return 0;
            }
            finally
            {
                if (probe != null && probe.parentInventory == null)
                {
                    try
                    {
                        probe.Destroy();
                    }
                    catch (Exception)
                    {
                        // Cleanup only.
                    }
                }
            }
        }

        /// <summary>
        /// Extracts live items from a bus target, snapshots them, and destroys the extracted live items
        /// after capture. The caller only ever receives snapshots, so no target object survives the
        /// network transfer.
        /// </summary>
        private static bool BusExtractItem(StorageBusView bus, string id, string variantKey,
            int remaining, List<(ItemSnapshot, int)> removed, ref int extracted)
        {
            if (bus == null || !bus.Valid || remaining <= 0 ||
                bus.Config.mode == Ae2.BUS_MODE_WRITE_ONLY ||
                !BusAccepts(bus.Config, id))
            {
                return false;
            }

            List<GameItem> live;
            try
            {
                if (!bus.Target.TryExtract(id, variantKey, remaining, out live) || live == null)
                {
                    return false;
                }
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Storage bus extract failed (" + ex.GetType().Name + ")");
                return false;
            }

            bool any = false;
            foreach (GameItem item in live)
            {
                if (item == null)
                {
                    continue;
                }

                ItemSnapshot snapshot = null;
                int amount = 0;
                try
                {
                    amount = item.unitCount;
                    snapshot = SnapshotCodec.Capture(item);
                }
                catch (Exception)
                {
                    snapshot = null;
                }

                try
                {
                    item.Destroy();
                }
                catch (Exception)
                {
                    // The snapshot still carries the state; cleanup is best-effort.
                }

                if (snapshot != null && amount > 0)
                {
                    removed.Add((snapshot, amount));
                    extracted += amount;
                    any = true;
                }
                else
                {
                    CellStore.Log?.Warning("Storage bus extracted an item that could not be snapshotted");
                }
            }

            return any;
        }

        // scan helpers

        private static DriveView BuildDrive(GameItem drive, int uniqueId)
        {
            DriveView view = new DriveView
            {
                Item = drive,
                Priority = ReadPriority(drive),
                UniqueId = uniqueId,
            };

            // cell discovery lives in Drive.cs and looks inside the ten independent
            // GameSlotInventory slots (plus the hidden compatibility grids before load migration). A
            // drive whose ten slots cannot be reached is reported invalid instead of silently
            // contributing zero capacity. There is no battery slot; the drive needs no power source.
            if (!Drive.IsValid(drive))
            {
                view.Valid = false;
                return view;
            }

            view.Valid = true;

            foreach (GameItem child in Drive.GetCellItems(drive))
            {
                if (child == null)
                {
                    continue;
                }

                try
                {
                    if (!child.IsTag(Ae2.AE2_CELL_TAG))
                    {
                        continue;
                    }

                    if (!CellStore.TryDescribe(child, out string kind, out CellTier tier))
                    {
                        Log?.Warning("NetworkStorage skipped a cell with no kind/tier in drive #" +
                            uniqueId.ToString());
                        continue;
                    }

                    view.Cells.Add(new CellView
                    {
                        Item = child,
                        Tier = tier,
                        IsFluid = kind == CellStore.KIND_FLUID,
                    });
                }
                catch (Exception)
                {
                    Log?.Warning("NetworkStorage skipped an unreadable cell in drive #" +
                        uniqueId.ToString());
                }
            }

            return view;
        }

        private static int ReadPriority(GameItem drive)
        {
            try
            {
                if (drive.state != null && drive.state.dict != null &&
                    drive.state.dict.TryGetValue(Ae2.AE2_DRIVE_PRIORITY, out TagState tag) &&
                    tag != null)
                {
                    return tag.GetInt();
                }
            }
            catch (Exception)
            {
                // Destroyed item; default priority is harmless because the drive is skipped anyway.
            }

            return 0;
        }

        private static int CompareDrives(DriveView left, DriveView right)
        {
            int priority = right.Priority.CompareTo(left.Priority);
            if (priority != 0)
            {
                return priority;
            }

            return left.UniqueId.CompareTo(right.UniqueId);
        }

        private static string SafeIdentifier(GameItem item)
        {
            try
            {
                return item != null ? item.identifier : "?";
            }
            catch (Exception)
            {
                return "?";
            }
        }

        // item transfer

        /// <summary>
        /// Inserts up to `count` units of one variant, filling higher priorities first. Returns true when
        /// at least one unit was stored and reports the exact amount in `inserted`. The caller keeps the
        /// remainder: nothing is destroyed or consumed here.
        /// </summary>
        public bool TryInsertItem(ItemSnapshot snap, int count, out int inserted)
        {
            BeginTransfer();
            try
            {
                return TryInsertItemCore(snap, count, out inserted);
            }
            finally
            {
                EndTransfer();
            }
        }

        private bool TryInsertItemCore(ItemSnapshot snap, int count, out int inserted)
        {
            inserted = 0;
            if (snap == null || string.IsNullOrEmpty(snap.identifier) || count <= 0)
            {
                return false;
            }

            if (SaveManager.IsDecoding)
            {
                return false;
            }

            EnsureRebuilt();
            int remaining = count;

            // Forward = priority DESCENDING; drives before buses on insert ties.
            foreach (ProviderView provider in insertProviders)
            {
                if (remaining <= 0)
                {
                    break;
                }

                if (provider.IsBus)
                {
                    int added = BusInsertItem(provider.Bus, snap, remaining);
                    if (added > 0)
                    {
                        remaining -= added;
                        inserted += added;
                    }

                    continue;
                }

                DriveView drive = provider.Drive;
                foreach (CellView cell in drive.Cells)
                {
                    if (remaining <= 0)
                    {
                        break;
                    }

                    if (cell.IsFluid)
                    {
                        continue;
                    }

                    try
                    {
                        if (CellStore.TryAddItem(cell.Item, cell.Tier, snap, remaining, out int added) &&
                            added > 0)
                        {
                            remaining -= added;
                            inserted += added;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log?.Warning("NetworkStorage insert into a cell failed (" + ex.GetType().Name + ")");
                    }
                }
            }

            if (inserted > 0)
            {
                Recount();
            }

            return inserted > 0;
        }

        /// <summary>
        /// Removes up to `count` units of one variant, draining lower priorities first. `variantKey`
        /// empty means "any state of this identifier" (CellStore.TryRemoveItem contract). Reports each
        /// removed snapshot so the caller can restore the exact items; never loses a remainder.
        /// </summary>
        public bool TryExtractItem(string id, string variantKey, int count, out List<(ItemSnapshot, int)> removed)
        {
            BeginTransfer();
            try
            {
                return TryExtractItemCore(id, variantKey, count, out removed);
            }
            finally
            {
                EndTransfer();
            }
        }

        private bool TryExtractItemCore(string id, string variantKey, int count, out List<(ItemSnapshot, int)> removed)
        {
            removed = new List<(ItemSnapshot, int)>();
            if (string.IsNullOrEmpty(id) || count <= 0)
            {
                return false;
            }

            if (SaveManager.IsDecoding)
            {
                return false;
            }

            EnsureRebuilt();
            int remaining = count;
            bool any = false;

            // Forward over the extract order = priority ASCENDING; buses before drives on ties.
            foreach (ProviderView provider in extractProviders)
            {
                if (remaining <= 0)
                {
                    break;
                }

                if (provider.IsBus)
                {
                    int taken = 0;
                    if (BusExtractItem(provider.Bus, id, variantKey, remaining, removed, ref taken) &&
                        taken > 0)
                    {
                        remaining -= taken;
                        any = true;
                    }

                    continue;
                }

                DriveView drive = provider.Drive;
                foreach (CellView cell in drive.Cells)
                {
                    if (remaining <= 0)
                    {
                        break;
                    }

                    if (cell.IsFluid)
                    {
                        continue;
                    }

                    try
                    {
                        if (CellStore.TryRemoveItem(cell.Item, cell.Tier, id, variantKey, remaining,
                                out List<(ItemSnapshot, int)> part) && part != null && part.Count > 0)
                        {
                            int taken = 0;
                            foreach ((ItemSnapshot snapshot, int amount) in part)
                            {
                                removed.Add((snapshot, amount));
                                taken += amount;
                            }

                            remaining -= taken;
                            any = true;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log?.Warning("NetworkStorage extract from a cell failed (" + ex.GetType().Name + ")");
                    }
                }
            }

            if (any)
            {
                Recount();
            }

            return any;
        }

        // fluid transfer

        /// <summary>Inserts up to `amountUL`, filling higher priorities first. Never consumes the source.</summary>
        public bool TryInsertFluid(string liquidId, long amountUL, out long inserted)
        {
            inserted = 0L;
            if (string.IsNullOrEmpty(liquidId) || amountUL <= 0L)
            {
                return false;
            }

            if (SaveManager.IsDecoding)
            {
                return false;
            }

            EnsureRebuilt();
            long remaining = amountUL;

            foreach (ProviderView provider in insertProviders)
            {
                if (remaining <= 0L)
                {
                    break;
                }

                if (provider.IsBus)
                {
                    StorageBusView bus = provider.Bus;
                    if (bus.Config.mode == Ae2.BUS_MODE_READ_ONLY ||
                        !BusAccepts(bus.Config, liquidId))
                    {
                        continue;
                    }

                    try
                    {
                        long added = bus.Target.TryInsertFluid(liquidId, remaining);
                        if (added > remaining)
                        {
                            added = remaining;
                        }

                        if (added > 0L)
                        {
                            remaining -= added;
                            inserted += added;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log?.Warning("NetworkStorage bus fluid insert failed (" + ex.GetType().Name + ")");
                    }

                    continue;
                }

                DriveView drive = provider.Drive;
                foreach (CellView cell in drive.Cells)
                {
                    if (remaining <= 0L)
                    {
                        break;
                    }

                    if (!cell.IsFluid)
                    {
                        continue;
                    }

                    try
                    {
                        if (CellStore.TryAddFluid(cell.Item, cell.Tier, liquidId, remaining, out long added) &&
                            added > 0L)
                        {
                            remaining -= added;
                            inserted += added;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log?.Warning("NetworkStorage fluid insert failed (" + ex.GetType().Name + ")");
                    }
                }
            }

            if (inserted > 0L)
            {
                Recount();
            }

            return inserted > 0L;
        }

        /// <summary>Removes up to `amountUL`, draining lower priorities first. Returns the exact amount.</summary>
        public bool TryExtractFluid(string liquidId, long amountUL, out long extracted)
        {
            extracted = 0L;
            if (string.IsNullOrEmpty(liquidId) || amountUL <= 0L)
            {
                return false;
            }

            if (SaveManager.IsDecoding)
            {
                return false;
            }

            EnsureRebuilt();
            long remaining = amountUL;

            foreach (ProviderView provider in extractProviders)
            {
                if (remaining <= 0L)
                {
                    break;
                }

                if (provider.IsBus)
                {
                    StorageBusView bus = provider.Bus;
                    if (bus.Config.mode == Ae2.BUS_MODE_WRITE_ONLY ||
                        !BusAccepts(bus.Config, liquidId))
                    {
                        continue;
                    }

                    try
                    {
                        long removed = bus.Target.TryExtractFluid(liquidId, remaining);
                        if (removed > remaining)
                        {
                            removed = remaining;
                        }

                        if (removed > 0L)
                        {
                            remaining -= removed;
                            extracted += removed;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log?.Warning("NetworkStorage bus fluid extract failed (" + ex.GetType().Name + ")");
                    }

                    continue;
                }

                DriveView drive = provider.Drive;
                foreach (CellView cell in drive.Cells)
                {
                    if (remaining <= 0L)
                    {
                        break;
                    }

                    if (!cell.IsFluid)
                    {
                        continue;
                    }

                    try
                    {
                        long removed = CellStore.TryRemoveFluid(cell.Item, liquidId, remaining);
                        if (removed > 0L)
                        {
                            remaining -= removed;
                            extracted += removed;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log?.Warning("NetworkStorage fluid extract failed (" + ex.GetType().Name + ")");
                    }
                }
            }

            if (extracted > 0L)
            {
                Recount();
            }

            return extracted > 0L;
        }

        // variant views

        private void EnsureVariants()
        {
            if (!variantsDirty)
            {
                return;
            }

            itemVariants.Clear();
            fluidVariants.Clear();
            itemCountsById.Clear();
            itemCountsByExactKey.Clear();

            Dictionary<string, ItemVariantView> byItemKey =
                new Dictionary<string, ItemVariantView>(StringComparer.Ordinal);
            Dictionary<string, FluidVariantView> byLiquid =
                new Dictionary<string, FluidVariantView>(StringComparer.Ordinal);

            foreach (DriveView drive in drives)
            {
                foreach (CellView cell in drive.Cells)
                {
                    CellData data;
                    try
                    {
                        data = CellStore.Read(cell.Item);
                    }
                    catch (Exception)
                    {
                        continue;
                    }

                    if (data == null)
                    {
                        continue;
                    }

                    if (cell.IsFluid)
                    {
                        foreach (FluidEntry entry in data.fluids)
                        {
                            if (entry == null || string.IsNullOrEmpty(entry.liquidId) || entry.amountUL <= 0L)
                            {
                                continue;
                            }

                            if (!byLiquid.TryGetValue(entry.liquidId, out FluidVariantView fluid))
                            {
                                fluid = new FluidVariantView
                                {
                                    LiquidId = entry.liquidId,
                                    DisplayName = FluidDisplayName(entry.liquidId),
                                    AmountUL = 0L,
                                };
                                byLiquid.Add(entry.liquidId, fluid);
                                fluidVariants.Add(fluid);
                            }

                            fluid.AmountUL = SaturatingAdd(fluid.AmountUL, entry.amountUL);
                        }

                        continue;
                    }

                    foreach (CellEntry entry in data.items)
                    {
                        if (entry == null || string.IsNullOrEmpty(entry.id) || entry.count <= 0)
                        {
                            continue;
                        }

                        // Exactly CellStore's merge key: identifier + canonical snapshot state. A
                        // variant split across cells therefore appears once with the summed count.
                        string stateKey = CellStore.VariantKey(entry.snap);
                        string key = entry.id + "\u0000" + stateKey;
                        if (!byItemKey.TryGetValue(key, out ItemVariantView variant))
                        {
                            variant = new ItemVariantView
                            {
                                Id = entry.id,
                                StateKey = stateKey,
                                Sample = entry.snap,
                                Count = 0,
                            };
                            byItemKey.Add(key, variant);
                            itemVariants.Add(variant);
                        }
                        else if (variant.Sample == null && entry.snap != null)
                        {
                            // The first stored snapshot supplies display fields; a corrupt first
                            // entry must not hide a later readable one.
                            variant.Sample = entry.snap;
                        }

                        long total = (long)variant.Count + entry.count;
                        variant.Count = total > int.MaxValue ? int.MaxValue : (int)total;
                    }
                }
            }

            // Storage-bus targets are read live here. Only the resulting strings/snapshots are cached in
            // the variant lists, so no GameItem survives Invalidate.
            foreach (StorageBusView bus in storageBuses)
            {
                if (!bus.Valid || bus.Shadowed)
                {
                    continue;
                }

                AddBusVariants(bus, itemVariants, fluidVariants, byItemKey, byLiquid);
            }

            // Stable order by name then id , with the state key as the final
            // tie-break so two states of one identifier still have a deterministic order.
            itemVariants.Sort(CompareItemVariants);
            fluidVariants.Sort(CompareFluidVariants);

            for (int i = 0; i < itemVariants.Count; i++)
            {
                ItemVariantView variant = itemVariants[i];
                if (variant == null || string.IsNullOrEmpty(variant.Id) || variant.Count <= 0)
                {
                    continue;
                }

                itemCountsById.TryGetValue(variant.Id, out int existingIdCount);
                long sumId = (long)existingIdCount + variant.Count;
                itemCountsById[variant.Id] = sumId > int.MaxValue ? int.MaxValue : (int)sumId;

                string exactKey = variant.Id + "\u0000" + (variant.StateKey ?? string.Empty);
                itemCountsByExactKey.TryGetValue(exactKey, out int existingExact);
                long sumExact = (long)existingExact + variant.Count;
                itemCountsByExactKey[exactKey] = sumExact > int.MaxValue ? int.MaxValue : (int)sumExact;
            }

            variantsDirty = false;
        }

        private static void AddBusVariants(StorageBusView bus,
            List<ItemVariantView> itemList,
            List<FluidVariantView> fluidList,
            Dictionary<string, ItemVariantView> byItemKey,
            Dictionary<string, FluidVariantView> byLiquid)
        {
            if (bus == null || bus.Target == null)
            {
                return;
            }

            foreach (GameItem item in bus.Target.Items)
            {
                try
                {
                    string id = item.identifier;
                    if (string.IsNullOrEmpty(id) || !BusAccepts(bus.Config, id))
                    {
                        continue;
                    }

                    int units = item.unitCount;
                    if (units <= 0)
                    {
                        continue;
                    }

                    ItemSnapshot snapshot = SnapshotCodec.Capture(item);
                    string stateKey = snapshot != null ? CellStore.VariantKey(snapshot) : string.Empty;
                    string key = id + "\u0000" + stateKey;
                    if (!byItemKey.TryGetValue(key, out ItemVariantView variant))
                    {
                        variant = new ItemVariantView
                        {
                            Id = id,
                            StateKey = stateKey,
                            Sample = snapshot,
                            Count = 0,
                        };
                        byItemKey.Add(key, variant);
                        itemList.Add(variant);
                    }
                    else if (variant.Sample == null && snapshot != null)
                    {
                        variant.Sample = snapshot;
                    }

                    long total = (long)variant.Count + units;
                    variant.Count = total > int.MaxValue ? int.MaxValue : (int)total;
                }
                catch (Exception)
                {
                    // Destroyed item mid-read; the rest of the bus contents stay visible.
                }
            }

            foreach (GameItem container in bus.Target.LiquidContainers)
            {
                int[] parts;
                try
                {
                    parts = WaterHelper.GetLiquidParts(container);
                }
                catch (Exception)
                {
                    continue;
                }

                if (parts == null)
                {
                    continue;
                }

                for (int i = 0; i < parts.Length && i < Liquid.Liquids.Count; i++)
                {
                    int amount = parts[i];
                    Liquid liquid = Liquid.Liquids[i];
                    if (amount <= 0 || liquid == null || string.IsNullOrEmpty(liquid.identifier) ||
                        !BusAccepts(bus.Config, liquid.identifier))
                    {
                        continue;
                    }

                    if (!byLiquid.TryGetValue(liquid.identifier, out FluidVariantView fluid))
                    {
                        fluid = new FluidVariantView
                        {
                            LiquidId = liquid.identifier,
                            DisplayName = FluidDisplayName(liquid.identifier),
                            AmountUL = 0L,
                        };
                        byLiquid.Add(liquid.identifier, fluid);
                        fluidList.Add(fluid);
                    }

                    fluid.AmountUL = SaturatingAdd(fluid.AmountUL, amount);
                }
            }
        }

        private static int CompareItemVariants(ItemVariantView left, ItemVariantView right)
        {
            int byName = string.Compare(ItemDisplayName(left), ItemDisplayName(right),
                StringComparison.OrdinalIgnoreCase);
            if (byName != 0)
            {
                return byName;
            }

            int byId = string.CompareOrdinal(left.Id ?? string.Empty, right.Id ?? string.Empty);
            if (byId != 0)
            {
                return byId;
            }

            return string.CompareOrdinal(left.StateKey ?? string.Empty, right.StateKey ?? string.Empty);
        }

        private static int CompareFluidVariants(FluidVariantView left, FluidVariantView right)
        {
            int byName = string.Compare(left.DisplayName ?? string.Empty, right.DisplayName ?? string.Empty,
                StringComparison.OrdinalIgnoreCase);
            if (byName != 0)
            {
                return byName;
            }

            return string.CompareOrdinal(left.LiquidId ?? string.Empty, right.LiquidId ?? string.Empty);
        }

        private static string ItemDisplayName(ItemVariantView view)
        {
            if (view != null && view.Sample != null && !string.IsNullOrEmpty(view.Sample.name))
            {
                return view.Sample.name;
            }

            return view != null ? view.Id ?? string.Empty : string.Empty;
        }

        private static string FluidDisplayName(string liquidId)
        {
            // Liquid.displayName is the localized label (140478, initialized 140604+).
            Liquid liquid = CellStore.FindLiquid(liquidId);
            return liquid != null && !string.IsNullOrEmpty(liquid.displayName) ? liquid.displayName : liquidId;
        }

        private static long SaturatingAdd(long left, long right)
        {
            if (right > 0L && left > long.MaxValue - right)
            {
                return long.MaxValue;
            }

            return left + right;
        }

        // totals

        private void ResetTotals()
        {
            usedUnits = 0;
            capacityUnits = 0;
            typeCount = 0;
            fluidUsedUL = 0L;
            fluidCapacityUL = 0L;
            fluidTypeCount = 0;
        }

        private void Recount()
        {
            ResetTotals();
            variantsDirty = true;
            itemVariants.Clear();
            fluidVariants.Clear();
            itemCountsById.Clear();
            itemCountsByExactKey.Clear();

            // Type counts are NETWORK-distinct, not the sum of per-drive counts: the same variant
            // stored in two drives is still one type from the player's point of view (and matches
            // AE2's key-based view of the network). Used/capacity, by contrast, do sum.
            HashSet<string> itemKeys = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> fluidKeys = new HashSet<string>(StringComparer.Ordinal);

            foreach (DriveView drive in drives)
            {
                RecountDrive(drive, itemKeys, fluidKeys);
                usedUnits = SaturatingAddInt(usedUnits, drive.UsedUnits);
                capacityUnits = SaturatingAddInt(capacityUnits, drive.CapacityUnits);
                fluidUsedUL = SaturatingAdd(fluidUsedUL, drive.FluidUsedUL);
                fluidCapacityUL = SaturatingAdd(fluidCapacityUL, drive.FluidCapacityUL);
            }

            // External storage: `used` is the exposed item count; `capacity` is the target's remaining
            // writable placement space . A deduped duplicate bus contributes nothing.
            foreach (StorageBusView bus in storageBuses)
            {
                RecountBus(bus, itemKeys, fluidKeys);
                if (!bus.Valid || bus.Shadowed)
                {
                    continue;
                }

                usedUnits = SaturatingAddInt(usedUnits, bus.UsedUnits);
                capacityUnits = SaturatingAddInt(capacityUnits, bus.CapacityUnits);
                fluidUsedUL = SaturatingAdd(fluidUsedUL, bus.FluidUsedUL);
                fluidCapacityUL = SaturatingAdd(fluidCapacityUL, bus.FluidCapacityUL);
            }

            typeCount = itemKeys.Count;
            fluidTypeCount = fluidKeys.Count;
        }

        private static void RecountBus(StorageBusView bus, HashSet<string> itemKeys,
            HashSet<string> fluidKeys)
        {
            bus.UsedUnits = 0;
            bus.CapacityUnits = 0;
            bus.TypeCount = 0;
            bus.FluidUsedUL = 0L;
            bus.FluidCapacityUL = 0L;
            bus.FluidTypeCount = 0;

            if (bus == null || !bus.Valid || bus.Shadowed)
            {
                return;
            }

            bus.CapacityUnits = bus.Target.CountFreeWritableUnits();

            HashSet<string> localItemKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (GameItem item in bus.Target.Items)
            {
                try
                {
                    string id = item.identifier;
                    if (string.IsNullOrEmpty(id) || !BusAccepts(bus.Config, id))
                    {
                        continue;
                    }

                    int units = item.unitCount;
                    if (units > 0)
                    {
                        bus.UsedUnits = SaturatingAddInt(bus.UsedUnits, units);
                    }

                    ItemSnapshot snapshot = SnapshotCodec.Capture(item);
                    string stateKey = snapshot != null ? CellStore.VariantKey(snapshot) : string.Empty;
                    string key = id + "\u0000" + stateKey;
                    localItemKeys.Add(key);
                    itemKeys.Add(key);
                }
                catch (Exception)
                {
                    // Destroyed item; skip it.
                }
            }

            bus.TypeCount = localItemKeys.Count;

            HashSet<string> localFluidKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (GameItem container in bus.Target.LiquidContainers)
            {
                int[] parts;
                try
                {
                    parts = WaterHelper.GetLiquidParts(container);
                    bus.FluidCapacityUL = SaturatingAdd(bus.FluidCapacityUL,
                        WaterHelper.GetFreeCapacity(container));
                }
                catch (Exception)
                {
                    continue;
                }

                if (parts == null)
                {
                    continue;
                }

                for (int i = 0; i < parts.Length && i < Liquid.Liquids.Count; i++)
                {
                    int amount = parts[i];
                    Liquid liquid = Liquid.Liquids[i];
                    if (amount <= 0 || liquid == null || string.IsNullOrEmpty(liquid.identifier) ||
                        !BusAccepts(bus.Config, liquid.identifier))
                    {
                        continue;
                    }

                    bus.FluidUsedUL = SaturatingAdd(bus.FluidUsedUL, amount);
                    localFluidKeys.Add(liquid.identifier);
                    fluidKeys.Add(liquid.identifier);
                }
            }

            bus.FluidTypeCount = localFluidKeys.Count;
        }

        private static int SaturatingAddInt(int left, int right)
        {
            if (right > 0 && left > int.MaxValue - right)
            {
                return int.MaxValue;
            }

            return left + right;
        }

        private static void RecountDrive(DriveView drive, HashSet<string> itemKeys, HashSet<string> fluidKeys)
        {
            drive.CellCount = drive.Cells.Count;
            drive.UsedUnits = 0;
            drive.CapacityUnits = 0;
            drive.TypeCount = 0;
            drive.FluidUsedUL = 0L;
            drive.FluidCapacityUL = 0L;
            drive.FluidTypeCount = 0;

            foreach (CellView cell in drive.Cells)
            {
                CellData data;
                try
                {
                    // Re-read after every mutation: CellStore writes the authoritative tag set.
                    data = CellStore.Read(cell.Item);
                }
                catch (Exception)
                {
                    continue;
                }

                if (data == null)
                {
                    continue;
                }

                if (cell.IsFluid)
                {
                    drive.FluidUsedUL += CellStore.UsedFluidUL(data);
                    drive.FluidCapacityUL += CellTiers.FluidCapacityUL(cell.Tier);
                    drive.FluidTypeCount += CellStore.FluidTypeCount(data);

                    foreach (FluidEntry entry in data.fluids)
                    {
                        if (entry != null && !string.IsNullOrEmpty(entry.liquidId))
                        {
                            fluidKeys.Add(entry.liquidId);
                        }
                    }
                }
                else
                {
                    drive.UsedUnits += CellStore.UsedUnits(data);
                    drive.CapacityUnits += CellTiers.CapacityUnits(cell.Tier);
                    drive.TypeCount += CellStore.TypeCount(data);

                    foreach (CellEntry entry in data.items)
                    {
                        if (entry == null)
                        {
                            continue;
                        }

                        // Identifier + full-state key: exactly what CellStore uses to merge variants.
                        itemKeys.Add(entry.id + "\u0000" + CellStore.VariantKey(entry.snap));
                    }
                }
            }
        }
    }
}
