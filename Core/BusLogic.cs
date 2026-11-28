// ME Import Bus / ME Export Bus nightly behaviour .
//
// Both buses are ordinary AE2 parts whose only persistent state is AE2_BUS_CONFIG (target, filter,
// priority and the budget/round-robin fields). They are not network providers: an import bus
// pulls from its target into NetworkStorage, an export bus pushes from NetworkStorage into its target.
//
// Safety rules:
// * every source item must be owned, MayRemove, in a not-remove-locked inventory (196401) and
// not an AE2 part (TargetStorage.Items already enforces the item rules; they are checked again
// here because a live list can change between enumeration and transfer);
// * import destroys exactly the units the network accepted (GraphUtils.TryDestroyAll). A defensive
// rollback removes the same amount from the network if the destroy ever under-delivers;
// * export restores a snapshot for every extracted unit and puts every unplaced unit back into the
// network after the run. Units are never destroyed by an export, and refused units cannot be
// re-extracted by a later pass of the same activation;
// * no static GameItem/GameInventory field exists here. Per-night state is limited to ids and strings.
//
using System;
using System.Collections.Generic;
using System.Globalization;

namespace AE2DeepSpace.Core
{
    /// <summary>Counts reported by one import/export window pass.</summary>
    public sealed class BusRunResult
    {
        public int BusesVisited;
        public int BusesMoved;
        public int UnitsMoved;
        public int UnitsReturned;
        public long FluidMovedUL;
        public int Errors;
    }

    public static class BusLogic
    {
        /// <summary>Hard iteration guard per bus. The configured budget is normally far smaller.</summary>
        private const int MaxItemsPerBus = 4096;
        private const int MaxBusesPerWindow = 512;
        private const int MaxTransferPasses = 4;

        private static readonly HashSet<int> budgetLogged = new HashSet<int>();
        private static readonly HashSet<int> errorLogged = new HashSet<int>();
        private static readonly HashSet<int> fullLogged = new HashSet<int>();
        private static readonly Dictionary<int, string> lastErrors = new Dictionary<int, string>();

        /// <summary>Clears the per-night budget/error bookkeeping. Called once per night sequence.</summary>
        public static void BeginRun()
        {
            budgetLogged.Clear();
            errorLogged.Clear();
            fullLogged.Clear();
            lastErrors.Clear();
        }

        /// <summary>Localization key (or short diagnostic) of the last run-time failure for one bus.</summary>
        public static string LastError(int uniqueId)
        {
            return lastErrors.TryGetValue(uniqueId, out string error) ? error : null;
        }

        // import

        /// <summary>
        /// Window 1: every import bus pulls matching items from its target into <paramref name="network"/>.
        /// The network must already be rebuilt from <paramref name="candidates"/>.
        /// </summary>
        public static BusRunResult RunImportBuses(NetworkStorage network,
            IReadOnlyList<GameItem> candidates, ModLog log)
        {
            BusRunResult result = new BusRunResult();
            if (network == null || candidates == null)
            {
                return result;
            }

            foreach (GameItem bus in FindBuses(candidates, Ae2.AE2_IMPORT_BUS_TAG))
            {
                result.BusesVisited++;
                try
                {
                    BusConfig config = BusConfigCodec.Read(bus);
                    TargetStorage target = TargetResolver.Resolve(config.target, bus, candidates);
                    if (target == null || !target.IsValid)
                    {
                        RecordError(bus, target != null && !string.IsNullOrEmpty(target.ErrorKey)
                            ? target.ErrorKey
                            : Ae2.UI_BUS_ERROR_NO_TARGET_KEY, log);
                        result.Errors++;
                        continue;
                    }

                    int moved = RunOneImport(network, bus, config, target, log);
                    if (moved > 0)
                    {
                        result.BusesMoved++;
                        result.UnitsMoved += moved;
                    }
                }
                catch (Exception ex)
                {
                    RecordError(bus, "threw " + ex.GetType().Name, log);
                    result.Errors++;
                }
            }

            return result;
        }

        private static int RunOneImport(NetworkStorage network, GameItem bus, BusConfig config,
            TargetStorage target, ModLog log)
        {
            int budget = Math.Min(NormalizedBudget(config), Ae2Config.ImportBudget);
            int remaining = budget;
            int moved = 0;

            // Diagnostic: name the exact lock state of the resolved target. Items in a remove-locked
            // inventory are skipped below by IsSafeImportSource; this line distinguishes "the lock
            // blocked the sweep" from "the fixture/network already held units".
            int lockedInventories = 0;
            int targetInventories = 0;
            try
            {
                foreach (GameInventory inventory in target.Inventories)
                {
                    targetInventories++;
                    if (inventory != null && inventory.IsRemoveLocked())
                    {
                        lockedInventories++;
                    }
                }
            }
            catch (Exception)
            {
                // Enumeration is diagnostic only; the per-item check below remains authoritative.
            }

            if (lockedInventories > 0)
            {
                log?.Log("Import bus #" + SafeUniqueId(bus).ToString(CultureInfo.InvariantCulture) +
                    " sweep: " + lockedInventories.ToString(CultureInfo.InvariantCulture) +
                    "/" + targetInventories.ToString(CultureInfo.InvariantCulture) +
                    " target inventories are remove-locked; their items stay");
            }

            if (targetInventories > 0 && lockedInventories == targetInventories)
            {
                // Every resolved inventory is remove-locked, so nothing in this target can legally
                // move. Return before enumerating items or touching the network.
                return 0;
            }

            List<GameItem> items;
            try
            {
                items = new List<GameItem>(target.Items);
            }
            catch (Exception)
            {
                return 0;
            }

            // Marked mode (up to 9 items with per-item quantity + traverse/cycle mode).
            if (config.marked != null && config.marked.Count > 0)
            {
                return RunMarkedItemImport(network, bus, config, items, budget, log);
            }

            int limit = Math.Min(items.Count, MaxItemsPerBus);
            for (int i = 0; i < limit && remaining > 0; i++)
            {
                GameItem source = items[i];
                if (!IsSafeImportSource(source))
                {
                    continue;
                }

                string identifier;
                try
                {
                    identifier = source.identifier;
                }
                catch (Exception)
                {
                    continue;
                }

                if (!config.Allows(identifier))
                {
                    continue;
                }

                int maxRemove;
                try
                {
                    maxRemove = Math.Min(source.unitCount, source.MaxNumRemove());
                }
                catch (Exception)
                {
                    continue;
                }

                if (maxRemove <= 0)
                {
                    continue;
                }

                int take = Math.Min(maxRemove, remaining);
                int inserted = RouteItemToNetwork(source, network, take, log);
                if (inserted > 0)
                {
                    moved += inserted;
                    remaining -= inserted;
                }
            }

            if (remaining <= 0 && HasMoreImportable(items, config, limit))
            {
                LogBudgetOnce(bus, budget, "import", log);
            }

            return moved;
        }

        private static int RunMarkedItemImport(NetworkStorage network, GameItem bus, BusConfig config,
            List<GameItem> items, int budget, ModLog log)
        {
            int count = config.marked.Count;
            bool isCycle = string.Equals(config.transferMode, Ae2.BUS_TRANSFER_CYCLE, StringComparison.Ordinal);
            int start = isCycle ? NormalizeCursor(config.roundRobin, count) : 0;

            for (int k = 0; k < count; k++)
            {
                int idx = isCycle ? (start + k) % count : k;
                BusMarkedEntry entry = config.marked[idx];
                if (entry == null || string.IsNullOrEmpty(entry.id) || entry.amount <= 0)
                {
                    continue;
                }

                int allowance = Math.Min(Math.Min(entry.amount, Ae2.MaxItemBusAmount), budget);
                int moved = ImportIdentifierFromItems(network, items, entry.id, allowance, log);
                if (moved > 0)
                {
                    if (isCycle)
                    {
                        config.roundRobin = (idx + 1) % count;
                        BusConfigCodec.Write(bus, config);
                    }

                    return moved;
                }
            }

            if (isCycle && count > 1)
            {
                config.roundRobin = (start + 1) % count;
                BusConfigCodec.Write(bus, config);
            }

            return 0;
        }

        private static int ImportIdentifierFromItems(NetworkStorage network, List<GameItem> items,
            string targetId, int maxUnits, ModLog log)
        {
            int remaining = maxUnits;
            int moved = 0;
            int limit = Math.Min(items.Count, MaxItemsPerBus);
            for (int i = 0; i < limit && remaining > 0; i++)
            {
                GameItem source = items[i];
                if (!IsSafeImportSource(source))
                {
                    continue;
                }

                string identifier;
                try
                {
                    identifier = source.identifier;
                }
                catch (Exception)
                {
                    continue;
                }

                if (!string.Equals(identifier, targetId, StringComparison.Ordinal))
                {
                    continue;
                }

                int maxRemove;
                try
                {
                    maxRemove = Math.Min(source.unitCount, source.MaxNumRemove());
                }
                catch (Exception)
                {
                    continue;
                }

                if (maxRemove <= 0)
                {
                    continue;
                }

                int take = Math.Min(maxRemove, remaining);
                int inserted = RouteItemToNetwork(source, network, take, log);
                if (inserted > 0)
                {
                    moved += inserted;
                    remaining -= inserted;
                }
            }

            return moved;
        }

        private static bool HasMoreImportable(List<GameItem> items, BusConfig config, int start)
        {
            if (items == null)
            {
                return false;
            }

            for (int i = start; i < items.Count && i < MaxItemsPerBus; i++)
            {
                GameItem item = items[i];
                if (!IsSafeImportSource(item))
                {
                    continue;
                }

                try
                {
                    if (config.Allows(item.identifier) &&
                        Math.Min(item.unitCount, item.MaxNumRemove()) > 0)
                    {
                        return true;
                    }
                }
                catch (Exception)
                {
                    // Skip a destroyed item.
                }
            }

            return false;
        }

        private static void RollbackImport(NetworkStorage network, ItemSnapshot snapshot, int amount,
            ModLog log)
        {
            if (network == null || snapshot == null || amount <= 0)
            {
                return;
            }

            try
            {
                if (!network.TryExtractItem(snapshot.identifier, CellStore.VariantKey(snapshot), amount,
                        out List<(ItemSnapshot, int)> removed))
                {
                    log?.Warning("Import bus rollback could not recover " +
                        amount.ToString(CultureInfo.InvariantCulture) + " x " + snapshot.identifier);
                    return;
                }

                int recovered = 0;
                foreach ((ItemSnapshot part, int count) in removed)
                {
                    recovered += count;
                    GameItem copy = SnapshotCodec.Restore(part);
                    SafeDestroy(copy);
                }

                if (recovered < amount)
                {
                    log?.Warning("Import bus rollback recovered " +
                        recovered.ToString(CultureInfo.InvariantCulture) + "/" +
                        amount.ToString(CultureInfo.InvariantCulture) + " x " + snapshot.identifier);
                }
            }
            catch (Exception ex)
            {
                log?.Warning("Import bus rollback failed (" + ex.GetType().Name + ")");
            }
        }

        private static bool IsSafeImportSource(GameItem item)
        {
            if (item == null)
            {
                return false;
            }

            try
            {
                if (!GeneralHelper.IsItemOwned(item) ||
                    item.IsTag(Ae2.AE2_PART_TAG) ||
                    ItemPinHelper.IsPinned(item) ||
                    DebrisHelper.IsDebris(item))
                {
                    return false;
                }

                // GameInventory.IsRemoveLocked (196401) is the inventory-level lock (overrideLockRemove,
                // 196177). GameItem.MayRemove only sees the item/slot state, so without this check a
                // remove-locked container could still be swept by the nightly pass or the sink path.
                GameInventory inventory = item.parentInventory;
                if (inventory != null && inventory.IsRemoveLocked())
                {
                    return false;
                }

                return item.MayRemove();
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// One bus, one sweep. Used by the item activation handler (menu "activate").
        /// The network must already be rebuilt from <paramref name="candidates"/>.
        /// </summary>
        public static int RunImportBus(NetworkStorage network, GameItem bus,
            IReadOnlyList<GameItem> candidates, ModLog log)
        {
            if (network == null || bus == null || candidates == null)
            {
                return 0;
            }

            try
            {
                BusConfig config = BusConfigCodec.Read(bus);
                TargetStorage target = TargetResolver.Resolve(config.target, bus, candidates);
                if (target == null || !target.IsValid)
                {
                    RecordError(bus, target != null && !string.IsNullOrEmpty(target.ErrorKey)
                        ? target.ErrorKey
                        : Ae2.UI_BUS_ERROR_NO_TARGET_KEY, log);
                    return 0;
                }

                return RunOneImport(network, bus, config, target, log);
            }
            catch (Exception ex)
            {
                RecordError(bus, "threw " + ex.GetType().Name, log);
                return 0;
            }
        }

        /// <summary>
        /// One bus, one export activation (menu "activate"). Empty filters export nothing.
        /// </summary>
        public static int RunExportBus(NetworkStorage network, GameItem bus,
            IReadOnlyList<GameItem> candidates, ModLog log, out int returned)
        {
            returned = 0;
            if (network == null || bus == null || candidates == null)
            {
                return 0;
            }

            try
            {
                BusConfig config = BusConfigCodec.Read(bus);
                bool hasMarked = config.marked != null && config.marked.Count > 0;
                bool hasFilters = config.filters != null && config.filters.Count > 0;
                if (!hasMarked && !hasFilters)
                {
                    return 0;
                }

                TargetStorage target = TargetResolver.Resolve(config.target, bus, candidates);
                if (target == null || !target.IsValid)
                {
                    RecordError(bus, target != null && !string.IsNullOrEmpty(target.ErrorKey)
                        ? target.ErrorKey
                        : Ae2.UI_BUS_ERROR_NO_TARGET_KEY, log);
                    return 0;
                }

                return RunOneExport(network, bus, config, target, log, out returned);
            }
            catch (Exception ex)
            {
                RecordError(bus, "threw " + ex.GetType().Name, log);
                return 0;
            }
        }

        /// <summary>
        /// Import-bus sink path : moves one already-inserted container stack into
        /// the network and removes exactly the accepted amount. Returns the amount moved (0 when AE is
        /// full, in which case the item stays untouched in the container).
        /// </summary>
        public static int RouteItemToNetwork(GameItem source, NetworkStorage network, int maxUnits,
            ModLog log)
        {
            if (source == null)
            {
                return 0;
            }

            // Diagnostic + hard stop before any snapshot/insert: the sink must not touch AE when the
            // item's own inventory is remove-locked. IsSafeImportSource repeats the check as defense.
            try
            {
                GameInventory sourceInventory = source.parentInventory;
                if (sourceInventory != null && sourceInventory.IsRemoveLocked())
                {
                    log?.Log("Import bus sink: source inventory is remove-locked; " +
                        (source.identifier ?? "item") + " stays in the container");
                    return 0;
                }
            }
            catch (Exception)
            {
                return 0;
            }

            if (!IsSafeImportSource(source) || network == null || maxUnits <= 0)
            {
                return 0;
            }

            int amount = maxUnits;
            try
            {
                amount = Math.Min(Math.Min(source.unitCount, source.MaxNumRemove()), maxUnits);
            }
            catch (Exception)
            {
                return 0;
            }

            if (amount <= 0)
            {
                return 0;
            }

            ItemSnapshot snapshot = SnapshotCodec.Capture(source);
            if (snapshot == null || string.IsNullOrEmpty(snapshot.identifier))
            {
                return 0;
            }

            int inserted;
            try
            {
                if (!network.TryInsertItem(snapshot, amount, out inserted) || inserted <= 0)
                {
                    return 0;
                }
            }
            catch (Exception ex)
            {
                log?.Warning("Import bus sink insert failed (" + ex.GetType().Name + ")");
                return 0;
            }

            int leftover;
            try
            {
                leftover = GraphUtils.TryDestroyAll(new List<GameItem> { source }, inserted);
            }
            catch (Exception)
            {
                leftover = inserted;
            }

            if (leftover > 0)
            {
                RollbackImport(network, snapshot, leftover, log);
                inserted -= leftover;
            }

            return Math.Max(0, inserted);
        }

        /// <summary>Logs "AE full, item stayed in the container" once per bus per night.</summary>
        public static void LogIncomingFull(int busUniqueId, string identifier, ModLog log)
        {
            if (busUniqueId == 0 || !fullLogged.Add(busUniqueId))
            {
                return;
            }

            log?.Warning("Import bus #" + busUniqueId.ToString(CultureInfo.InvariantCulture) +
                " could not store " + (identifier ?? "?") +
                ": AE network is full; the item stays in the container");
        }

        // export

        /// <summary>
        /// Window 3: every export bus pushes its configured filters from the network into its target.
        /// An empty filter list exports nothing (AE2 semantics).
        /// </summary>
        public static BusRunResult RunExportBuses(NetworkStorage network,
            IReadOnlyList<GameItem> candidates, ModLog log)
        {
            BusRunResult result = new BusRunResult();
            if (network == null || candidates == null)
            {
                return result;
            }

            foreach (GameItem bus in FindBuses(candidates, Ae2.AE2_EXPORT_BUS_TAG))
            {
                result.BusesVisited++;
                try
                {
                    BusConfig config = BusConfigCodec.Read(bus);
                    bool hasMarked = config.marked != null && config.marked.Count > 0;
                    bool hasFilters = config.filters != null && config.filters.Count > 0;
                    if (!hasMarked && !hasFilters)
                    {
                        // AE2: an empty export filter/mark list is a deliberate "export nothing".
                        continue;
                    }

                    TargetStorage target = TargetResolver.Resolve(config.target, bus, candidates);
                    if (target == null || !target.IsValid)
                    {
                        RecordError(bus, target != null && !string.IsNullOrEmpty(target.ErrorKey)
                            ? target.ErrorKey
                            : Ae2.UI_BUS_ERROR_NO_TARGET_KEY, log);
                        result.Errors++;
                        continue;
                    }

                    int moved = RunOneExport(network, bus, config, target, log, out int returned);
                    result.UnitsReturned += returned;
                    if (moved > 0)
                    {
                        result.BusesMoved++;
                        result.UnitsMoved += moved;
                    }
                }
                catch (Exception ex)
                {
                    RecordError(bus, "threw " + ex.GetType().Name, log);
                    result.Errors++;
                }
            }

            return result;
        }

        private static int RunOneExport(NetworkStorage network, GameItem bus, BusConfig config,
            TargetStorage target, ModLog log, out int returnedUnits)
        {
            returnedUnits = 0;

            // Marked mode (up to 9 items with per-entry quantity + traverse/cycle mode).
            if (config.marked != null && config.marked.Count > 0)
            {
                return RunMarkedItemExport(network, bus, config, target, log, out returnedUnits);
            }

            List<string> filters = new List<string>(config.filters);
            if (filters.Count == 0)
            {
                return 0;
            }

            int budget = Math.Min(NormalizedBudget(config), Ae2Config.ExportBudget);
            int remaining = budget;
            int moved = 0;
            int returned = 0;
            int start = filters.Count > 0 ? config.roundRobin % filters.Count : 0;
            if (start < 0)
            {
                start += filters.Count;
            }

            // Units the target refused are held here until the run finishes. Returning them to the
            // network immediately would make them eligible for extraction again in the next pass,
            // so a locked/full target could churn the same stack repeatedly and report more returned
            // units than were ever extracted. Deferring the return keeps the run-level contract exact:
            // units extracted = units placed + units returned, with no loss and no double count.
            List<(ItemSnapshot Snapshot, int Amount)> pendingReturns =
                new List<(ItemSnapshot Snapshot, int Amount)>();

            // Fair share per filter so one identifier cannot consume the whole nightly budget. The
            // persisted cursor rotates the starting filter each night.
            int quota = Math.Max(1, budget / filters.Count);

            for (int pass = 0; pass < MaxTransferPasses && remaining > 0; pass++)
            {
                bool progress = false;
                for (int k = 0; k < filters.Count && remaining > 0; k++)
                {
                    string identifier = filters[(start + k) % filters.Count];
                    int allowance = Math.Min(quota, remaining);
                    int extracted = ExportFilter(bus, network, target, identifier, allowance,
                        pendingReturns, out int placed, log);
                    moved += placed;
                    remaining -= extracted;
                    if (extracted > 0)
                    {
                        progress = true;
                    }
                }

                if (!progress)
                {
                    break;
                }
            }

            // Hand every refused unit back exactly once, after extraction is finished.
            foreach ((ItemSnapshot snapshot, int amount) in pendingReturns)
            {
                ReturnToNetwork(network, snapshot, amount, log);
                returned += amount;
            }

            // Persist the round-robin cursor. A write failure only costs rotation; it never blocks
            // the movement that already happened.
            config.roundRobin = (start + 1) % filters.Count;
            BusConfigCodec.Write(bus, config);

            returnedUnits = returned;

            if (remaining <= 0)
            {
                LogBudgetOnce(bus, budget, "export", log);
            }

            return moved;
        }

        private static int RunMarkedItemExport(NetworkStorage network, GameItem bus, BusConfig config,
            TargetStorage target, ModLog log, out int returnedUnits)
        {
            returnedUnits = 0;
            int count = config.marked.Count;
            int budget = Math.Min(NormalizedBudget(config), Ae2Config.ExportBudget);
            bool isCycle = string.Equals(config.transferMode, Ae2.BUS_TRANSFER_CYCLE, StringComparison.Ordinal);
            int start = isCycle ? NormalizeCursor(config.roundRobin, count) : 0;

            List<(ItemSnapshot Snapshot, int Amount)> pendingReturns =
                new List<(ItemSnapshot Snapshot, int Amount)>();

            int moved = 0;
            int advancedTo = -1;
            for (int k = 0; k < count; k++)
            {
                int idx = isCycle ? (start + k) % count : k;
                BusMarkedEntry entry = config.marked[idx];
                if (entry == null || string.IsNullOrEmpty(entry.id) || entry.amount <= 0)
                {
                    continue;
                }

                int allowance = Math.Min(Math.Min(entry.amount, Ae2.MaxItemBusAmount), budget);
                ExportFilter(bus, network, target, entry.id, allowance, pendingReturns, out int placed, log);
                if (placed > 0)
                {
                    moved = placed;
                    advancedTo = (idx + 1) % count;
                    break;
                }
            }

            int returned = 0;
            foreach ((ItemSnapshot snapshot, int amount) in pendingReturns)
            {
                ReturnToNetwork(network, snapshot, amount, log);
                returned += amount;
            }

            returnedUnits = returned;

            if (isCycle)
            {
                config.roundRobin = advancedTo >= 0 ? advancedTo : (start + 1) % count;
                BusConfigCodec.Write(bus, config);
            }

            return moved;
        }

        // fluid import/export

        /// <summary>Runs all owned ME Fluid Import Buses once.</summary>
        public static BusRunResult RunFluidImportBuses(NetworkStorage network,
            IReadOnlyList<GameItem> candidates, ModLog log)
        {
            BusRunResult result = new BusRunResult();
            if (network == null || candidates == null)
            {
                return result;
            }

            foreach (GameItem bus in FindBuses(candidates, Ae2.AE2_FLUID_IMPORT_BUS_TAG))
            {
                result.BusesVisited++;
                try
                {
                    long movedUL = RunFluidImportBus(network, bus, candidates, log);
                    if (movedUL > 0L)
                    {
                        result.BusesMoved++;
                        result.FluidMovedUL += movedUL;
                    }
                }
                catch (Exception ex)
                {
                    RecordError(bus, "threw " + ex.GetType().Name, log);
                    result.Errors++;
                }
            }

            return result;
        }

        /// <summary>Runs all owned ME Fluid Export Buses once.</summary>
        public static BusRunResult RunFluidExportBuses(NetworkStorage network,
            IReadOnlyList<GameItem> candidates, ModLog log)
        {
            BusRunResult result = new BusRunResult();
            if (network == null || candidates == null)
            {
                return result;
            }

            foreach (GameItem bus in FindBuses(candidates, Ae2.AE2_FLUID_EXPORT_BUS_TAG))
            {
                result.BusesVisited++;
                try
                {
                    long movedUL = RunFluidExportBus(network, bus, candidates, log);
                    if (movedUL > 0L)
                    {
                        result.BusesMoved++;
                        result.FluidMovedUL += movedUL;
                    }
                }
                catch (Exception ex)
                {
                    RecordError(bus, "threw " + ex.GetType().Name, log);
                    result.Errors++;
                }
            }

            return result;
        }

        /// <summary>One fluid import bus tick. Returns µL stored into the network.</summary>
        public static long RunFluidImportBus(NetworkStorage network, GameItem bus,
            IReadOnlyList<GameItem> candidates, ModLog log)
        {
            if (network == null || bus == null || candidates == null)
            {
                return 0L;
            }

            BusConfig config = BusConfigCodec.Read(bus);
            TargetStorage target = TargetResolver.Resolve(config.target, bus, candidates);
            if (target == null || !target.IsValid)
            {
                RecordError(bus, target != null && !string.IsNullOrEmpty(target.ErrorKey)
                    ? target.ErrorKey
                    : Ae2.UI_BUS_ERROR_NO_TARGET_KEY, log);
                return 0L;
            }

            List<GameItem> containers = CollectFluidContainers(target);
            if (containers.Count == 0)
            {
                return 0L;
            }

            if (config.marked != null && config.marked.Count > 0)
            {
                int count = config.marked.Count;
                bool isCycle = string.Equals(config.transferMode, Ae2.BUS_TRANSFER_CYCLE, StringComparison.Ordinal);
                int start = isCycle ? NormalizeCursor(config.roundRobin, count) : 0;

                for (int k = 0; k < count; k++)
                {
                    int idx = isCycle ? (start + k) % count : k;
                    BusMarkedEntry entry = config.marked[idx];
                    if (entry == null || string.IsNullOrEmpty(entry.id) || entry.amount <= 0)
                    {
                        continue;
                    }

                    long maxUL = (long)Math.Min(entry.amount, Ae2.MaxFluidBusAmountMl) * 1000L;
                    long movedUL = PullFluidFromContainers(containers, network, entry.id, maxUL);
                    if (movedUL > 0L)
                    {
                        if (isCycle)
                        {
                            config.roundRobin = (idx + 1) % count;
                            BusConfigCodec.Write(bus, config);
                        }

                        return movedUL;
                    }
                }

                if (isCycle && count > 1)
                {
                    config.roundRobin = (start + 1) % count;
                    BusConfigCodec.Write(bus, config);
                }

                return 0L;
            }

            // No explicit marks: pull any fluid up to default mL per tick when filterMode allows.
            if (config.filterMode == Ae2.BUS_FILTER_ALLOW && (config.filters == null || config.filters.Count == 0))
            {
                return 0L;
            }

            long defaultUL = (long)Ae2.DefaultFluidBusAmountMl * 1000L;
            return PullFluidFromContainers(containers, network, null, defaultUL);
        }

        /// <summary>One fluid export bus tick. Returns µL exported into target fluid containers.</summary>
        public static long RunFluidExportBus(NetworkStorage network, GameItem bus,
            IReadOnlyList<GameItem> candidates, ModLog log)
        {
            if (network == null || bus == null || candidates == null)
            {
                return 0L;
            }

            BusConfig config = BusConfigCodec.Read(bus);
            if (config.marked == null || config.marked.Count == 0)
            {
                return 0L;
            }

            TargetStorage target = TargetResolver.Resolve(config.target, bus, candidates);
            if (target == null || !target.IsValid)
            {
                RecordError(bus, target != null && !string.IsNullOrEmpty(target.ErrorKey)
                    ? target.ErrorKey
                    : Ae2.UI_BUS_ERROR_NO_TARGET_KEY, log);
                return 0L;
            }

            List<GameItem> containers = CollectFluidContainers(target);
            if (containers.Count == 0)
            {
                return 0L;
            }

            int count = config.marked.Count;
            bool isCycle = string.Equals(config.transferMode, Ae2.BUS_TRANSFER_CYCLE, StringComparison.Ordinal);
            int start = isCycle ? NormalizeCursor(config.roundRobin, count) : 0;

            for (int k = 0; k < count; k++)
            {
                int idx = isCycle ? (start + k) % count : k;
                BusMarkedEntry entry = config.marked[idx];
                if (entry == null || string.IsNullOrEmpty(entry.id) || entry.amount <= 0)
                {
                    continue;
                }

                long maxUL = (long)Math.Min(entry.amount, Ae2.MaxFluidBusAmountMl) * 1000L;
                long movedUL = PushFluidToContainers(containers, network, entry.id, maxUL);
                if (movedUL > 0L)
                {
                    if (isCycle)
                    {
                        config.roundRobin = (idx + 1) % count;
                        BusConfigCodec.Write(bus, config);
                    }

                    return movedUL;
                }
            }

            if (isCycle && count > 1)
            {
                config.roundRobin = (start + 1) % count;
                BusConfigCodec.Write(bus, config);
            }

            return 0L;
        }

        /// <summary>Runs one 1-second continuous tick across all 4 I/O bus types. Returns true if anything moved.</summary>
        public static bool RunAllContinuousTick(NetworkStorage network,
            IReadOnlyList<GameItem> candidates, ModLog log)
        {
            if (network == null || candidates == null)
            {
                return false;
            }

            BusRunResult itemIn = RunImportBuses(network, candidates, log);
            BusRunResult itemOut = RunExportBuses(network, candidates, log);
            BusRunResult fluidIn = RunFluidImportBuses(network, candidates, log);
            BusRunResult fluidOut = RunFluidExportBuses(network, candidates, log);

            return itemIn.UnitsMoved > 0 || itemOut.UnitsMoved > 0 ||
                fluidIn.FluidMovedUL > 0L || fluidOut.FluidMovedUL > 0L;
        }

        /// <summary>Fast check used by BusTicker to skip NetworkStorage rebuild when no I/O buses exist.</summary>
        public static bool HasAnyIoBus(IReadOnlyList<GameItem> candidates)
        {
            if (candidates == null)
            {
                return false;
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                GameItem item = candidates[i];
                if (item == null)
                {
                    continue;
                }

                try
                {
                    if ((item.IsTag(Ae2.AE2_IMPORT_BUS_TAG) ||
                         item.IsTag(Ae2.AE2_EXPORT_BUS_TAG) ||
                         item.IsTag(Ae2.AE2_FLUID_IMPORT_BUS_TAG) ||
                         item.IsTag(Ae2.AE2_FLUID_EXPORT_BUS_TAG)) &&
                        GeneralHelper.IsItemOwned(item))
                    {
                        return true;
                    }
                }
                catch (Exception)
                {
                    // Skip destroyed item.
                }
            }

            return false;
        }

        private static List<GameItem> CollectFluidContainers(TargetStorage target)
        {
            List<GameItem> list = new List<GameItem>();
            if (target == null)
            {
                return list;
            }

            try
            {
                foreach (GameItem container in target.LiquidContainers)
                {
                    if (container != null)
                    {
                        list.Add(container);
                    }
                }
            }
            catch (Exception)
            {
                // Best-effort enumeration.
            }

            return list;
        }

        private static long PullFluidFromContainers(List<GameItem> containers, NetworkStorage network,
            string liquidIdOrNull, long maxUL)
        {
            long moved = 0L;
            long remaining = maxUL;
            for (int i = 0; i < containers.Count && remaining > 0L; i++)
            {
                GameItem container = containers[i];
                if (container == null)
                {
                    continue;
                }

                if (FluidTransfer.StoreFluidFromContainer(container, network, liquidIdOrNull, remaining, out long storedUL) &&
                    storedUL > 0L)
                {
                    moved += storedUL;
                    remaining -= storedUL;
                }
            }

            return moved;
        }

        private static long PushFluidToContainers(List<GameItem> containers, NetworkStorage network,
            string liquidId, long maxUL)
        {
            long moved = 0L;
            long remaining = maxUL;
            for (int i = 0; i < containers.Count && remaining > 0L; i++)
            {
                GameItem container = containers[i];
                if (container == null)
                {
                    continue;
                }

                if (FluidTransfer.ExtractToContainer(container, liquidId, remaining, network, out long transferred, out _) &&
                    transferred > 0L)
                {
                    moved += transferred;
                    remaining -= transferred;
                }
            }

            return moved;
        }

        private static int NormalizeCursor(int cursor, int count)
        {
            if (count <= 0)
            {
                return 0;
            }

            int mod = cursor % count;
            return mod < 0 ? mod + count : mod;
        }

        /// <summary>
        /// Extracts up to <paramref name="allowance"/> units of one identifier and tries to place them
        /// in the target. Units the target refuses are appended to <paramref name="pendingReturns"/>;
        /// the caller returns them to the network after the whole run, so they cannot be re-extracted
        /// in a later pass of the same activation. Returns the extracted amount.
        /// </summary>
        private static int ExportFilter(GameItem bus, NetworkStorage network, TargetStorage target,
            string identifier, int allowance, List<(ItemSnapshot Snapshot, int Amount)> pendingReturns,
            out int placed, ModLog log)
        {
            placed = 0;
            if (string.IsNullOrEmpty(identifier) || allowance <= 0)
            {
                return 0;
            }

            List<(ItemSnapshot, int)> removed;
            try
            {
                if (!network.TryExtractItem(identifier, string.Empty, allowance, out removed) ||
                    removed == null || removed.Count == 0)
                {
                    return 0;
                }
            }
            catch (Exception ex)
            {
                RecordError(bus, "extract threw " + ex.GetType().Name, log);
                return 0;
            }

            int extracted = 0;
            foreach ((ItemSnapshot snapshot, int amount) in removed)
            {
                if (snapshot == null || amount <= 0)
                {
                    continue;
                }

                extracted += amount;
                GameItem live = null;
                try
                {
                    live = SnapshotCodec.Restore(snapshot);
                    if (live == null)
                    {
                        // Cannot restore the variant: the units must go back to the network after
                        // the run, like any other refused remainder.
                        pendingReturns.Add((snapshot, amount));
                        continue;
                    }

                    try
                    {
                        live.SetAmount(amount);
                    }
                    catch (Exception)
                    {
                        // Restore already produced the stored unitCount.
                    }

                    int unplaced;
                    try
                    {
                        // Our own bus output must never be re-captured by an import sink bound to the
                        // same container (that would loop export -> intercept -> export).
                        ImportBusInterceptor.Suspend();
                        try
                        {
                            unplaced = target.TryInsert(live, amount);
                        }
                        finally
                        {
                            ImportBusInterceptor.Resume();
                        }
                    }
                    catch (Exception)
                    {
                        unplaced = amount;
                    }

                    if (unplaced < 0)
                    {
                        unplaced = 0;
                    }

                    if (unplaced > amount)
                    {
                        unplaced = amount;
                    }

                    placed += amount - unplaced;
                    if (unplaced > 0)
                    {
                        pendingReturns.Add((snapshot, unplaced));
                    }
                }
                finally
                {
                    // `live` is a virtual copy carrier, never the network's stored data. Physical
                    // copies placed in the target are independent items; destroying the carrier does
                    // not destroy them.
                    if (live != null && live.parentInventory == null)
                    {
                        SafeDestroy(live);
                    }
                }
            }

            return extracted;
        }

        private static void ReturnToNetwork(NetworkStorage network, ItemSnapshot snapshot, int amount,
            ModLog log)
        {
            if (network == null || snapshot == null || amount <= 0)
            {
                return;
            }

            int reinserted;
            try
            {
                network.TryInsertItem(snapshot, amount, out reinserted);
            }
            catch (Exception ex)
            {
                reinserted = 0;
                log?.Warning("Export bus reinsert threw (" + ex.GetType().Name + ")");
            }

            int lost = amount - reinserted;
            if (lost <= 0)
            {
                return;
            }

            // The network could not take its own units back (should be impossible: they were just
            // removed from it). Never destroy them: park the remainder in the store inventory so the
            // player keeps every unit.
            log?.Warning("Export bus could not return " +
                lost.ToString(CultureInfo.InvariantCulture) + " x " + snapshot.identifier +
                " to the network; moving it to the store inventory");
            GameItem carrier = null;
            try
            {
                carrier = SnapshotCodec.Restore(snapshot);
                if (carrier == null)
                {
                    return;
                }

                carrier.SetAmount(lost);
                GraphUtils.EmporiumTryAdd(carrier);
            }
            catch (Exception ex)
            {
                log?.Warning("Export bus remainder fallback failed (" + ex.GetType().Name + ")");
                SafeDestroy(carrier);
            }
        }

        // discovery/shared

        private static List<GameItem> FindBuses(IReadOnlyList<GameItem> candidates, string tag)
        {
            List<GameItem> buses = new List<GameItem>();
            if (candidates == null)
            {
                return buses;
            }

            int scanned = 0;
            foreach (GameItem item in candidates)
            {
                if (buses.Count >= MaxBusesPerWindow)
                {
                    break;
                }

                if (++scanned < 0)
                {
                    break; // int overflow guard for a hostile candidate list.
                }

                if (item == null)
                {
                    continue;
                }

                try
                {
                    if (item.IsTag(tag) && GeneralHelper.IsItemOwned(item))
                    {
                        buses.Add(item);
                    }
                }
                catch (Exception)
                {
                    // A destroyed item in the scan list.
                }
            }

            buses.Sort((left, right) => SafeUniqueId(left).CompareTo(SafeUniqueId(right)));
            return buses;
        }

        private static int NormalizedBudget(BusConfig config)
        {
            int budget = config != null ? config.budget : Ae2.DefaultBusBudget;
            if (budget <= 0)
            {
                budget = Ae2.DefaultBusBudget;
            }

            return Math.Min(budget, Ae2.MaxBusBudget);
        }

        private static void LogBudgetOnce(GameItem bus, int budget, string kind, ModLog log)
        {
            int uniqueId = SafeUniqueId(bus);
            if (!budgetLogged.Add(uniqueId))
            {
                return;
            }

            log?.Log("ME " + kind + " bus #" + uniqueId.ToString(CultureInfo.InvariantCulture) +
                " reached its nightly budget of " + budget.ToString(CultureInfo.InvariantCulture) +
                " units; the rest waits for the next night");
        }

        private static void RecordError(GameItem bus, string error, ModLog log)
        {
            int uniqueId = SafeUniqueId(bus);
            if (uniqueId != 0)
            {
                lastErrors[uniqueId] = error;
            }

            if (uniqueId == 0 || errorLogged.Add(uniqueId))
            {
                log?.Warning("ME bus #" + uniqueId.ToString(CultureInfo.InvariantCulture) +
                    " skipped: " + (error ?? "unknown"));
            }
        }

        private static int SafeUniqueId(GameItem item)
        {
            try
            {
                return item != null ? item.uniqueId : 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private static void SafeDestroy(GameItem item)
        {
            if (item == null)
            {
                return;
            }

            try
            {
                item.Destroy();
            }
            catch (Exception)
            {
                // Cleanup only.
            }
        }
    }
}
