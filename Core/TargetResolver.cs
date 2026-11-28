// storage-bus target resolution and external-container access .
//
// Targets are resolved on every NetworkStorage.Rebuild; nothing here caches a GameItem or a
// GameInventory in a static field. A TargetStorage holds live references only for the lifetime of one
// rebuilt network view, and NetworkStorage.Invalidate drops them.
//
// Safety rules :
// * never target the bus itself or any AE2 part/drive/provider/bus;
// * only expose/extract owned items that MayRemove;
// * call GraphUtils.CanAccept before every insert;
// * never Destroy an unplaced item supplied by the caller (the staging copies created here are the
// only items destroyed, and only when they were not accepted by an inventory).
//
using System;
using System.Collections.Generic;
using System.Globalization;

namespace AE2DeepSpace.Core
{
    // bus config JSON

    /// <summary>Directional role of a configured bus. Storage buses join the network; I/O buses
    /// continuously transfer items or fluids every second and on nightly ticks.</summary>
    public enum BusKind
    {
        Storage,
        Import,
        Export,
        FluidImport,
        FluidExport,
    }

    /// <summary>One marked item or fluid entry (up to 9 per I/O bus) with a per-tick quantity.</summary>
    [Serializable]
    public sealed class BusMarkedEntry
    {
        public string id = string.Empty;
        public int amount = Ae2.DefaultItemBusAmount;

        public BusMarkedEntry Clone()
        {
            return new BusMarkedEntry
            {
                id = id ?? string.Empty,
                amount = amount,
            };
        }
    }

    /// <summary>
    /// AE2_BUS_CONFIG payload. Public fields + List&lt;string&gt; / List&lt;BusMarkedEntry&gt; only.
    /// </summary>
    [Serializable]
    public sealed class BusConfig
    {
        public int v = Ae2.JSON_VERSION;
        public string target = Ae2.TARGET_PARENT;
        public string mode = Ae2.BUS_MODE_READ_WRITE;
        public string filterMode = Ae2.BUS_FILTER_ALL;
        public List<string> filters = new List<string>();
        public int priority;

        // units moved per night by one import/export bus . Zero is repaired to
        // the default so a hand-edited config can never disable a bus by accident.
        public int budget = Ae2.DefaultBusBudget;

        // Export/cycle cursor, persisted so round-robin rotates deterministically across ticks.
        public int roundRobin;

        // Bus overhaul: up to 9 marked item/fluid entries with per-entry transfer quantity (units for
        // item buses, mL for fluid buses) and transfer mode ("traverse" or "cycle").
        public List<BusMarkedEntry> marked = new List<BusMarkedEntry>();
        public string transferMode = Ae2.BUS_TRANSFER_TRAVERSE;

        public BusConfig Clone()
        {
            List<BusMarkedEntry> clonedMarked = new List<BusMarkedEntry>();
            if (marked != null)
            {
                for (int i = 0; i < marked.Count; i++)
                {
                    if (marked[i] != null)
                    {
                        clonedMarked.Add(marked[i].Clone());
                    }
                }
            }

            return new BusConfig
            {
                v = v,
                target = target,
                mode = mode,
                filterMode = filterMode,
                filters = filters != null ? new List<string>(filters) : new List<string>(),
                priority = priority,
                budget = budget,
                roundRobin = roundRobin,
                marked = clonedMarked,
                transferMode = transferMode,
            };
        }

        /// <summary>
        /// Repairs missing/unknown values without throwing. Empty filters mean "no ids", which is the
        /// correct interpretation for both allow (accept nothing) and block (reject nothing).
        /// </summary>
        public void Normalize()
        {
            v = Ae2.JSON_VERSION;
            target = string.IsNullOrEmpty(target) ? Ae2.TARGET_PARENT : target.Trim();
            mode = IsMode(mode) ? mode : Ae2.BUS_MODE_READ_WRITE;
            filterMode = IsFilterMode(filterMode) ? filterMode : Ae2.BUS_FILTER_ALL;
            transferMode = IsTransferMode(transferMode) ? transferMode : Ae2.BUS_TRANSFER_TRAVERSE;

            List<string> cleaned = new List<string>();
            if (filters != null)
            {
                foreach (string raw in filters)
                {
                    if (string.IsNullOrEmpty(raw))
                    {
                        continue;
                    }

                    string id = raw.Trim();
                    if (id.Length == 0 || cleaned.Contains(id))
                    {
                        continue;
                    }

                    cleaned.Add(id);
                    if (cleaned.Count >= MaxFilters)
                    {
                        break;
                    }
                }
            }

            filters = cleaned;

            List<BusMarkedEntry> cleanedMarked = new List<BusMarkedEntry>();
            HashSet<string> seenMarked = new HashSet<string>(StringComparer.Ordinal);
            if (marked != null)
            {
                for (int i = 0; i < marked.Count; i++)
                {
                    BusMarkedEntry entry = marked[i];
                    if (entry == null || string.IsNullOrEmpty(entry.id))
                    {
                        continue;
                    }

                    string id = entry.id.Trim();
                    if (id.Length == 0 || !seenMarked.Add(id))
                    {
                        continue;
                    }

                    int clampedAmount = entry.amount;
                    if (clampedAmount <= 0)
                    {
                        clampedAmount = Ae2.DefaultItemBusAmount;
                    }
                    else if (clampedAmount > Ae2.MaxFluidBusAmountMl)
                    {
                        clampedAmount = Ae2.MaxFluidBusAmountMl;
                    }

                    cleanedMarked.Add(new BusMarkedEntry
                    {
                        id = id,
                        amount = clampedAmount,
                    });

                    if (cleanedMarked.Count >= Ae2.MaxBusMarkedEntries)
                    {
                        break;
                    }
                }
            }

            marked = cleanedMarked;

            if (budget <= 0)
            {
                budget = Ae2.DefaultBusBudget;
            }
            else if (budget > Ae2.MaxBusBudget)
            {
                budget = Ae2.MaxBusBudget;
            }

            if (roundRobin < 0)
            {
                roundRobin = 0;
            }
        }

        public static bool IsTransferMode(string mode)
        {
            return mode == Ae2.BUS_TRANSFER_TRAVERSE || mode == Ae2.BUS_TRANSFER_CYCLE;
        }

        public static bool IsFluidKind(BusKind kind)
        {
            return kind == BusKind.FluidImport || kind == BusKind.FluidExport;
        }

        public static bool IsIoKind(BusKind kind)
        {
            return kind == BusKind.Import || kind == BusKind.Export ||
                kind == BusKind.FluidImport || kind == BusKind.FluidExport;
        }

        /// <summary>
        /// The storage/import filter rule shared with NetworkStorage.BusAccepts: "all" accepts every
        /// identifier, "allow" accepts only listed ids, "block" accepts every unlisted id. An empty
        /// allow list therefore accepts nothing.
        /// </summary>
        public bool Allows(string identifier)
        {
            if (filterMode == Ae2.BUS_FILTER_ALL)
            {
                return true;
            }

            bool listed = !string.IsNullOrEmpty(identifier) && filters != null &&
                filters.Contains(identifier);
            return filterMode == Ae2.BUS_FILTER_ALLOW ? listed : !listed;
        }

        public const int MaxFilters = 64;

        public static bool IsMode(string mode)
        {
            return mode == Ae2.BUS_MODE_READ_WRITE || mode == Ae2.BUS_MODE_READ_ONLY ||
                mode == Ae2.BUS_MODE_WRITE_ONLY;
        }

        public static bool IsFilterMode(string filterMode)
        {
            return filterMode == Ae2.BUS_FILTER_ALL || filterMode == Ae2.BUS_FILTER_ALLOW ||
                filterMode == Ae2.BUS_FILTER_BLOCK;
        }
    }

    /// <summary>
    /// Reads/writes AE2_BUS_CONFIG through the game's bundled Json.NET. A missing/corrupt payload is
    /// replaced with the documented defaults and reported once through ModLog .
    /// </summary>
    public static class BusConfigCodec
    {
        public static BusConfig Default()
        {
            BusConfig config = new BusConfig();
            config.Normalize();
            return config;
        }

        /// <summary>Reads the config; never throws. Missing/corrupt data is repaired in place.</summary>
        public static BusConfig Read(GameItem bus)
        {
            if (bus == null)
            {
                return Default();
            }

            string raw = ReadRaw(bus);
            if (string.IsNullOrEmpty(raw))
            {
                CellStore.Log?.Warning("Storage bus '" + SafeIdentifier(bus) + "' has no " +
                    Ae2.AE2_BUS_CONFIG + "; using defaults (target=parent, read_write, all, priority=0)");
                BusConfig fallback = Default();
                Write(bus, fallback);
                return fallback;
            }

            BusConfig config = SnapshotCodec.DeserializeDto<BusConfig>(raw);
            if (config == null)
            {
                CellStore.Log?.Warning("Storage bus '" + SafeIdentifier(bus) + "' has a corrupt " +
                    Ae2.AE2_BUS_CONFIG + "; using defaults");
                BusConfig fallback = Default();
                Write(bus, fallback);
                return fallback;
            }

            config.Normalize();
            return config;
        }

        /// <summary>Writes the config; returns false when the item is unavailable/destroyed.</summary>
        public static bool Write(GameItem bus, BusConfig config)
        {
            if (bus == null)
            {
                return false;
            }

            BusConfig normalized = config != null ? config.Clone() : Default();
            normalized.Normalize();
            string json = SnapshotCodec.SerializeDto(normalized);
            if (string.IsNullOrEmpty(json))
            {
                return false;
            }

            try
            {
                bus.ModifyTag(Ae2.AE2_BUS_CONFIG, tag => tag.Enable().SetString(json));
                return true;
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Could not write " + Ae2.AE2_BUS_CONFIG + " (" +
                    ex.GetType().Name + ")");
                return false;
            }
        }

        /// <summary>
        /// Creation-time default. Unlike Read, a missing tag is not a warning: every factory bus
        /// gets its default here, so a warning at Read means legacy or corrupt data.
        /// </summary>
        public static void EnsureDefault(GameItem bus)
        {
            if (bus == null)
            {
                return;
            }

            if (!string.IsNullOrEmpty(ReadRaw(bus)))
            {
                return;
            }

            Write(bus, Default());
        }

        /// <summary>Alias used by the item factory for every bus kind .</summary>
        public static void Ensure(GameItem bus)
        {
            EnsureDefault(bus);
        }

        private static string ReadRaw(GameItem bus)
        {
            try
            {
                if (bus.state != null && bus.state.dict != null &&
                    bus.state.dict.TryGetValue(Ae2.AE2_BUS_CONFIG, out TagState tag) && tag != null)
                {
                    return tag.GetString();
                }
            }
            catch (Exception)
            {
                // Destroyed item; Read falls back to defaults.
            }

            return null;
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
    }

    // resolved target

    /// <summary>
    /// Live view of one resolved target. Holds live GameItems/GameInventories for one network rebuild
    /// only; never stored in a static field and never cached across scenes.
    /// </summary>
    public sealed class TargetStorage
    {
        /// <summary>Canonical target id: the builtin id, item:&lt;uniqueId&gt;, or "parent".</summary>
        public string Key = string.Empty;

        /// <summary>True when at least one inventory was resolved.</summary>
        public bool IsValid;

        /// <summary>Localization key explaining an invalid target; null when valid.</summary>
        public string ErrorKey;

        /// <summary>The container item for item:/builtin targets; the bus's parent item can be null.</summary>
        public GameItem TargetItem;

        /// <summary>True when TargetItem itself is a standalone liquid container (LIQUID_CONTAINER_TAG).</summary>
        public bool IsDirectLiquidContainer;

        public readonly List<GameInventory> Inventories = new List<GameInventory>();

        /// <summary>
        /// Enumerates the live, safe contents of the target. An item is exposed only when it is owned,
        /// MayRemove, and is not an AE2 part (so buses/drives/cells never appear as extractable
        /// storage and a bus cannot form a self-reference through its own container).
        /// </summary>
        public IEnumerable<GameItem> Items
        {
            get
            {
                foreach (GameInventory inventory in Inventories)
                {
                    List<GameItem> children = ReadChildren(inventory);
                    if (children == null)
                    {
                        continue;
                    }

                    foreach (GameItem item in children)
                    {
                        if (IsSafelyExposed(item))
                        {
                            yield return item;
                        }
                    }
                }
            }
        }

        /// <summary>Live liquid containers in the target (direct liquid container or owned containers inside).</summary>
        public IEnumerable<GameItem> LiquidContainers
        {
            get
            {
                if (IsDirectLiquidContainer && TargetItem != null &&
                    IsSafeIncoming(TargetItem) && IsLiquidContainer(TargetItem))
                {
                    yield return TargetItem;
                }

                foreach (GameItem item in Items)
                {
                    if (IsLiquidContainer(item) && !ReferenceEquals(item, TargetItem))
                    {
                        yield return item;
                    }
                }
            }
        }

        public int CountLiquidContainers()
        {
            int count = 0;
            foreach (GameItem container in LiquidContainers)
            {
                _ = container;
                count++;
            }

            return count;
        }

        public int CountItems()
        {
            int count = 0;
            foreach (GameItem item in Items)
            {
                _ = item;
                count++;
            }

            return count;
        }

        /// <summary>True when this and <paramref name="other"/> share a resolved inventory.</summary>
        public bool Overlaps(TargetStorage other)
        {
            if (other == null)
            {
                return false;
            }

            foreach (GameInventory left in Inventories)
            {
                foreach (GameInventory right in other.Inventories)
                {
                    if (ReferenceEquals(left, right))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public void AddInventory(GameInventory inventory)
        {
            if (inventory == null)
            {
                return;
            }

            foreach (GameInventory existing in Inventories)
            {
                if (ReferenceEquals(existing, inventory))
                {
                    return;
                }
            }

            Inventories.Add(inventory);
        }

        // item transfer

        /// <summary>GraphUtils.CanAccept over every non-insert-locked inventory.</summary>
        public bool CanInsert(GameItem item)
        {
            if (!IsValid || !IsSafeIncoming(item))
            {
                return false;
            }

            foreach (GameInventory inventory in Inventories)
            {
                try
                {
                    if (!inventory.IsInsertLocked() && GraphUtils.CanAccept(inventory, item))
                    {
                        return true;
                    }
                }
                catch (Exception)
                {
                    // A destroyed inventory is simply skipped.
                }
            }

            return false;
        }

        /// <summary>
        /// Inserts up to <paramref name="amount"/> units. Returns the amount NOT placed; the caller's
        /// item is never destroyed or consumed. Placement is staged from a snapshot so partial slot
        /// fills do not go through GameItem.GetSplitItem (which would lose custom tag state).
        /// </summary>
        public int TryInsert(GameItem item, int amount)
        {
            if (!IsValid || item == null || amount <= 0)
            {
                return amount > 0 ? amount : 0;
            }

            int requested = amount;
            try
            {
                if (item.unitCount > 0 && item.unitCount < requested)
                {
                    requested = item.unitCount;
                }
            }
            catch (Exception)
            {
                return amount;
            }

            ItemSnapshot snapshot = SnapshotCodec.Capture(item);
            if (snapshot == null || string.IsNullOrEmpty(snapshot.identifier))
            {
                return requested;
            }

            int remaining = requested;
            foreach (GameInventory inventory in Inventories)
            {
                if (remaining <= 0)
                {
                    break;
                }

                try
                {
                    if (inventory.IsInsertLocked())
                    {
                        continue;
                    }
                }
                catch (Exception)
                {
                    continue;
                }

                int guard = 0;
                while (remaining > 0 && guard++ < MaxInsertSteps)
                {
                    int chunk;
                    try
                    {
                        chunk = FindChunk(inventory, snapshot, remaining);
                    }
                    catch (Exception)
                    {
                        break;
                    }

                    if (chunk <= 0)
                    {
                        break;
                    }

                    int placed = TryInsertChunk(inventory, snapshot, chunk);
                    if (placed <= 0)
                    {
                        break;
                    }

                    remaining -= placed;
                    if (placed < chunk)
                    {
                        break;
                    }
                }
            }

            return remaining;
        }

        private const int MaxInsertSteps = 4096;

        /// <summary>
        /// Finds the largest amount the next slot accepts and, crucially, the same amount is then
        /// inserted as one whole staging item, so the game never calls GetSplitItem on it.
        /// </summary>
        private static int FindChunk(GameInventory inventory, ItemSnapshot snapshot, int remaining)
        {
            GameItem probe = null;
            try
            {
                probe = SnapshotCodec.Restore(snapshot);
                if (probe == null)
                {
                    return 0;
                }

                probe.SetAmount(remaining);
                if (!GraphUtils.CanAccept(inventory, probe))
                {
                    return 0;
                }

                SlotMarker marker = inventory.TryFindOneValidInventorySlot(probe);
                if (marker == null || marker.numTransfer <= 0)
                {
                    return 0;
                }

                return Math.Min(remaining, marker.numTransfer);
            }
            finally
            {
                SafeDestroy(probe);
            }
        }

        private static int TryInsertChunk(GameInventory inventory, ItemSnapshot snapshot, int chunk)
        {
            GameItem staged = null;
            try
            {
                staged = SnapshotCodec.Restore(snapshot);
                if (staged == null)
                {
                    return 0;
                }

                staged.SetAmount(chunk);
                if (!GraphUtils.CanAccept(inventory, staged))
                {
                    return 0;
                }

                // Use the same marker the chunk size came from. Because the staging item's unitCount is
                // exactly the chunk, SlotMarker takes the whole-item branch (no GetSplitItem) even when
                // the chunk is smaller than the original stack.
                SlotMarker marker = inventory.TryFindOneValidInventorySlot(staged);
                if (marker == null || marker.numTransfer <= 0)
                {
                    return 0;
                }

                int transferable = Math.Min(chunk, marker.numTransfer);
                if (transferable <= 0)
                {
                    return 0;
                }

                if (transferable < staged.unitCount)
                {
                    staged.SetAmount(transferable);
                }

                return marker.TryAcceptOnce(transferable);
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Storage bus insert failed (" + ex.GetType().Name + ")");
                return 0;
            }
            finally
            {
                // If the inventory accepted it, parentInventory is set and this is a no-op guard for a
                // destroyed item. An unaccepted staging copy is safe to dispose: it is our virtual copy,
                // never the caller's remainder.
                if (staged != null && staged.parentInventory == null)
                {
                    SafeDestroy(staged);
                }
            }
        }

        /// <summary>
        /// Removes up to <paramref name="amount"/> units. Whole items are expelled from the target;
        /// partial removals restore a snapshot of the removed units (never GetSplitItem). The returned
        /// live items are owned by the caller; NetworkStorage snapshots and disposes them.
        /// </summary>
        public bool TryExtract(string identifier, int amount, out List<GameItem> removed)
        {
            return TryExtract(identifier, null, amount, out removed);
        }

        /// <summary>
        /// State-aware extraction used by NetworkStorage. An empty/null <paramref name="stateKey"/>
        /// accepts any variant of the identifier; otherwise only the exact CellStore.VariantKey matches.
        /// </summary>
        public bool TryExtract(string identifier, string stateKey, int amount, out List<GameItem> removed)
        {
            removed = new List<GameItem>();
            if (!IsValid || string.IsNullOrEmpty(identifier) || amount <= 0)
            {
                return false;
            }

            int remaining = amount;
            foreach (GameInventory inventory in Inventories)
            {
                if (remaining <= 0)
                {
                    break;
                }

                bool removeLocked;
                try
                {
                    removeLocked = inventory.IsRemoveLocked();
                }
                catch (Exception)
                {
                    continue;
                }

                if (removeLocked)
                {
                    continue;
                }

                List<GameItem> children = ReadChildren(inventory);
                if (children == null)
                {
                    continue;
                }

                foreach (GameItem item in children)
                {
                    if (remaining <= 0)
                    {
                        break;
                    }

                    try
                    {
                        if (!IsSafelyExposed(item) ||
                            !string.Equals(item.identifier, identifier, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        if (!string.IsNullOrEmpty(stateKey))
                        {
                            ItemSnapshot candidate = SnapshotCodec.Capture(item);
                            if (candidate == null ||
                                !string.Equals(CellStore.VariantKey(candidate), stateKey,
                                    StringComparison.Ordinal))
                            {
                                continue;
                            }
                        }

                        int maxRemove = Math.Min(item.unitCount, item.MaxNumRemove());
                        if (maxRemove <= 0)
                        {
                            continue;
                        }

                        int take = Math.Min(remaining, maxRemove);
                        if (take >= item.unitCount)
                        {
                            if (inventory.Expel(item) && item.parentInventory == null)
                            {
                                removed.Add(item);
                                remaining -= take;
                            }

                            continue;
                        }

                        ItemSnapshot snapshot = SnapshotCodec.Capture(item);
                        if (snapshot == null)
                        {
                            continue;
                        }

                        item.SetAmount(item.unitCount - take);
                        GameItem partial = SnapshotCodec.Restore(snapshot);
                        if (partial == null)
                        {
                            item.SetAmount(item.unitCount + take);
                            continue;
                        }

                        partial.SetAmount(take);
                        removed.Add(partial);
                        remaining -= take;
                    }
                    catch (Exception)
                    {
                        // A destroyed/mid-move item is skipped; other slots remain usable.
                    }
                }
            }

            return removed.Count > 0;
        }

        // fluid transfer

        public long CountUsedFluidUL()
        {
            long total = 0L;
            foreach (GameItem container in LiquidContainers)
            {
                try
                {
                    total = SaturatingAdd(total, WaterHelper.GetCurrentCapacityUL(container));
                }
                catch (Exception)
                {
                    // Not a readable container.
                }
            }

            return total;
        }

        public long CountFreeFluidUL()
        {
            long total = 0L;
            foreach (GameItem container in LiquidContainers)
            {
                try
                {
                    total = SaturatingAdd(total, WaterHelper.GetFreeCapacity(container));
                }
                catch (Exception)
                {
                    // Not a readable container.
                }
            }

            return total;
        }

        /// <summary>Adds up to <paramref name="amountUL"/> into exposed liquid containers.</summary>
        public long TryInsertFluid(string liquidId, long amountUL)
        {
            if (!IsValid || string.IsNullOrEmpty(liquidId) || amountUL <= 0L)
            {
                return 0L;
            }

            Liquid liquid = CellStore.FindLiquid(liquidId);
            if (liquid == null)
            {
                return 0L;
            }

            long inserted = 0L;
            long remaining = amountUL;
            foreach (GameItem container in LiquidContainers)
            {
                if (remaining <= 0L)
                {
                    break;
                }

                try
                {
                    int free = WaterHelper.GetFreeCapacity(container);
                    if (free <= 0)
                    {
                        continue;
                    }

                    int chunk = (int)Math.Min(remaining, (long)free);
                    if (chunk <= 0)
                    {
                        continue;
                    }

                    int before = container.GetTagReadonly(liquid.currentPart).GetInt();
                    WaterHelper.AddLiquid(container, liquidId, chunk); // 69453: normal fill path
                    int after = container.GetTagReadonly(liquid.currentPart).GetInt();
                    long added = after > before ? (long)after - before : 0L;
                    if (added > 0L)
                    {
                        inserted = SaturatingAdd(inserted, added);
                        remaining -= added;
                    }
                }
                catch (Exception)
                {
                    // A container that rejects this liquid is skipped.
                }
            }

            return inserted;
        }

        /// <summary>Removes up to <paramref name="amountUL"/> from exposed containers.</summary>
        public long TryExtractFluid(string liquidId, long amountUL)
        {
            if (!IsValid || string.IsNullOrEmpty(liquidId) || amountUL <= 0L)
            {
                return 0L;
            }

            Liquid liquid = CellStore.FindLiquid(liquidId);
            if (liquid == null)
            {
                return 0L;
            }

            long extracted = 0L;
            long remaining = amountUL;
            foreach (GameItem container in LiquidContainers)
            {
                if (remaining <= 0L)
                {
                    break;
                }

                try
                {
                    if (!container.MayRemove())
                    {
                        continue;
                    }

                    int current = container.GetTagReadonly(liquid.currentPart).GetInt();
                    if (current <= 0)
                    {
                        continue;
                    }

                    int take = (int)Math.Min(remaining, (long)current);
                    if (take <= 0)
                    {
                        continue;
                    }

                    container.ModifyTag(liquid.currentPart,
                        state => state.Enable().SetInt(current - take));
                    extracted = SaturatingAdd(extracted, take);
                    remaining -= take;
                }
                catch (Exception)
                {
                    // Keep other containers usable if one rejects the write.
                }
            }

            if (extracted > 0L)
            {
                foreach (GameItem container in LiquidContainers)
                {
                    try
                    {
                        WaterFeatureHelper.OnLiquidContainerPourOutOf(container);
                    }
                    catch (Exception)
                    {
                        // Presentation refresh is best-effort.
                    }
                }
            }

            return extracted;
        }

        // capacity

        /// <summary>
        /// Remaining writable placement space: empty grid cells plus positive stack headroom of the
        /// items already there, and one empty slot for a slot inventory. Used/capacity are deliberately
        /// reported in the same "placement units" language the terminal shows for drives.
        /// </summary>
        public int CountFreeWritableUnits()
        {
            long free = 0L;
            foreach (GameInventory inventory in Inventories)
            {
                try
                {
                    if (inventory.IsInsertLocked())
                    {
                        continue;
                    }

                    GameGridInventory grid = inventory as GameGridInventory;
                    if (grid != null)
                    {
                        GridShape shape = grid.inventoryShape; // 1943xx: GameGridInventory has no public width/height
                        long cells = shape != null ? (long)shape.width * shape.height : 0L;
                        List<GameItem> children = ReadChildren(grid);
                        if (children != null)
                        {
                            foreach (GameItem child in children)
                            {
                                cells -= OccupiedCells(child);
                            }
                        }

                        free += Math.Max(0L, cells);
                        continue;
                    }

                    GameSlotInventory slot = inventory as GameSlotInventory;
                    if (slot != null)
                    {
                        if (slot.childItem == null)
                        {
                            free += 1L;
                        }
                        else
                        {
                            int add = slot.childItem.MaxNumAdd();
                            if (add > 0 && add < int.MaxValue)
                            {
                                free += add;
                            }
                        }

                        continue;
                    }

                    // Unknown inventory type: it still has room for the first accepted item.
                    free += 1L;
                }
                catch (Exception)
                {
                    // A destroyed inventory contributes nothing.
                }
            }

            return free > int.MaxValue ? int.MaxValue : (int)free;
        }

        private static int OccupiedCells(GameItem item)
        {
            if (item == null)
            {
                return 0;
            }

            try
            {
                GridShape shape = item.modifiedShape ?? item.shape;
                if (shape == null)
                {
                    return 1;
                }

                int count = 0;
                for (int y = 0; y < shape.height; y++)
                {
                    for (int x = 0; x < shape.width; x++)
                    {
                        if (shape.GetLocal(x, y) != 0)
                        {
                            count++;
                        }
                    }
                }

                return count > 0 ? count : 1;
            }
            catch (Exception)
            {
                return 1;
            }
        }

        // helpers

        internal static List<GameItem> ReadChildren(GameInventory inventory)
        {
            if (inventory == null)
            {
                return null;
            }

            try
            {
                return inventory.childItems;
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal static bool IsLiquidContainer(GameItem item)
        {
            if (item == null)
            {
                return false;
            }

            try
            {
                return item.IsTag(WaterHelper.LIQUID_CONTAINER_TAG);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool IsSafeIncoming(GameItem item)
        {
            if (item == null)
            {
                return false;
            }

            try
            {
                if (!GeneralHelper.IsItemOwned(item))
                {
                    return false;
                }

                return !item.IsTag(Ae2.AE2_PART_TAG);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool IsSafelyExposed(GameItem item)
        {
            if (!IsSafeIncoming(item))
            {
                return false;
            }

            try
            {
                // MayRemove checks parentInventory, remove-locks, non-owned containers and callbacks.
                return item.MayRemove();
            }
            catch (Exception)
            {
                return false;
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
                item.Destroy(); // 202358: expels if parented; idempotent.
            }
            catch (Exception)
            {
                // Cleanup only.
            }
        }

        private static long SaturatingAdd(long left, long right)
        {
            if (right > 0L && left > long.MaxValue - right)
            {
                return long.MaxValue;
            }

            return left + right;
        }
    }

    // resolver

    /// <summary>Resolves a BusConfig.target into a live TargetStorage. Never throws.</summary>
    public static class TargetResolver
    {
        public static TargetStorage Resolve(string target, GameItem bus)
        {
            return Resolve(target, bus, null);
        }

        /// <summary>
        /// Resolves against an explicit candidate list (NetworkStorage passes the FindAllItem scan it
        /// already has, so item:&lt;id&gt; needs no second pass). A null list performs one scan.
        /// </summary>
        public static TargetStorage Resolve(string target, GameItem bus,
            IReadOnlyList<GameItem> candidates)
        {
            TargetStorage storage = new TargetStorage();
            storage.Key = target ?? string.Empty;

            try
            {
                if (string.IsNullOrEmpty(target) || target == Ae2.TARGET_PARENT)
                {
                    return ResolveParent(storage, bus);
                }

                if (target.StartsWith(Ae2.TARGET_ITEM_PREFIX, StringComparison.Ordinal))
                {
                    return ResolveItemTarget(storage, bus, target, candidates);
                }

                return ResolveBuiltin(storage, target);
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Storage bus target '" + (target ?? "?") +
                    "' failed to resolve (" + ex.GetType().Name + ")");
                storage.IsValid = false;
                storage.ErrorKey = Ae2.UI_BUS_ERROR_NO_TARGET_KEY;
                return storage;
            }
        }

        public static string ItemTarget(int uniqueId)
        {
            return Ae2.TARGET_ITEM_PREFIX + uniqueId.ToString(CultureInfo.InvariantCulture);
        }

        public static bool IsItemTarget(string target)
        {
            return !string.IsNullOrEmpty(target) &&
                target.StartsWith(Ae2.TARGET_ITEM_PREFIX, StringComparison.Ordinal);
        }

        private static TargetStorage ResolveParent(TargetStorage storage, GameItem bus)
        {
            GameInventory parent = null;
            try
            {
                parent = bus != null ? bus.parentInventory : null;
            }
            catch (Exception)
            {
                parent = null;
            }

            if (parent == null)
            {
                storage.IsValid = false;
                storage.ErrorKey = Ae2.UI_BUS_ERROR_NO_PARENT_KEY;
                return storage;
            }

            GameItem parentItem = ParentItem(parent);
            if (parentItem != null && IsAe2Part(parentItem))
            {
                storage.IsValid = false;
                storage.ErrorKey = Ae2.UI_BUS_ERROR_AE2_PART_KEY;
                return storage;
            }

            storage.TargetItem = parentItem;
            storage.AddInventory(parent);
            storage.IsValid = true;
            return storage;
        }

        private static TargetStorage ResolveBuiltin(TargetStorage storage, string target)
        {
            EmporiumEntry entry = EmporiumEntry.Instance;
            if (entry == null)
            {
                storage.IsValid = false;
                storage.ErrorKey = Ae2.UI_BUS_ERROR_NO_TARGET_KEY;
                return storage;
            }

            GameInventory inventory;
            switch (target)
            {
                case Ae2.TARGET_FRONT_COUNTER:
                    inventory = entry.frontInvinvElement;
                    break;
                case Ae2.TARGET_BACK_COUNTER:
                    inventory = entry.backInvinvElement;
                    break;
                case Ae2.TARGET_BACK_COUNTER_EXTRA:
                    inventory = entry.backInvinvElementCounter;
                    break;
                case Ae2.TARGET_DISPLAY_CASE:
                    inventory = entry.showcaseElement;
                    break;
                case Ae2.TARGET_PLAYER_INVENTORY:
                    inventory = entry.invElement;
                    break;
                case Ae2.TARGET_HIDDEN:
                    inventory = entry.hiddenElement;
                    break;
                case Ae2.TARGET_AFTERHOUR:
                    inventory = entry.afterhourInventory;
                    break;
                case Ae2.TARGET_HIRELING:
                    inventory = entry.hirelingInv;
                    break;
                case Ae2.TARGET_VENDING_MACHINE:
                    inventory = entry.vendingMachineElement;
                    break;
                case Ae2.TARGET_VENDING_FOUNTAIN:
                    inventory = entry.vendingFountainElement;
                    break;
                case Ae2.TARGET_SOLD:
                    inventory = entry.soldElement;
                    break;
                case Ae2.TARGET_TRASH:
                    inventory = entry.trashcanInvElement; // 219737 (GameGridInventory)
                    break;
                default:
                    storage.IsValid = false;
                    storage.ErrorKey = Ae2.UI_BUS_ERROR_NO_TARGET_KEY;
                    return storage;
            }

            if (inventory == null)
            {
                storage.IsValid = false;
                storage.ErrorKey = Ae2.UI_BUS_ERROR_NO_TARGET_KEY;
                return storage;
            }

            GameItem owner = ParentItem(inventory);
            if (owner != null && IsAe2Part(owner))
            {
                storage.IsValid = false;
                storage.ErrorKey = Ae2.UI_BUS_ERROR_AE2_PART_KEY;
                return storage;
            }

            storage.TargetItem = owner;
            storage.AddInventory(inventory);
            storage.IsValid = true;
            return storage;
        }

        private static TargetStorage ResolveItemTarget(TargetStorage storage, GameItem bus,
            string target, IReadOnlyList<GameItem> candidates)
        {
            int uniqueId;
            string suffix = target.Substring(Ae2.TARGET_ITEM_PREFIX.Length);
            if (!int.TryParse(suffix, NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out uniqueId) || uniqueId == 0)
            {
                storage.IsValid = false;
                storage.ErrorKey = Ae2.UI_BUS_ERROR_NO_TARGET_KEY;
                return storage;
            }

            int busId = 0;
            try
            {
                busId = bus != null ? bus.uniqueId : 0;
            }
            catch (Exception)
            {
                busId = 0;
            }

            if (busId != 0 && busId == uniqueId)
            {
                storage.IsValid = false;
                storage.ErrorKey = Ae2.UI_BUS_ERROR_SELF_KEY;
                return storage;
            }

            List<GameItem> scanned = candidates != null
                ? null
                : ScanAllItems();
            IReadOnlyList<GameItem> source = candidates ?? scanned;
            if (source == null)
            {
                storage.IsValid = false;
                storage.ErrorKey = Ae2.UI_BUS_ERROR_NO_TARGET_KEY;
                return storage;
            }

            GameItem targetItem = null;
            for (int i = 0; i < source.Count; i++)
            {
                GameItem item = source[i];
                if (item == null)
                {
                    continue;
                }

                try
                {
                    if (item.uniqueId == uniqueId)
                    {
                        targetItem = item;
                        break;
                    }
                }
                catch (Exception)
                {
                    // Destroyed item in the scan list.
                }
            }

            if (targetItem == null)
            {
                storage.IsValid = false;
                storage.ErrorKey = Ae2.UI_BUS_ERROR_NO_TARGET_KEY;
                return storage;
            }

            if (IsAe2Part(targetItem))
            {
                storage.IsValid = false;
                storage.ErrorKey = Ae2.UI_BUS_ERROR_AE2_PART_KEY;
                return storage;
            }

            try
            {
                if (!GeneralHelper.IsItemOwned(targetItem))
                {
                    storage.IsValid = false;
                    storage.ErrorKey = Ae2.UI_BUS_ERROR_NO_TARGET_KEY;
                    return storage;
                }
            }
            catch (Exception)
            {
                storage.IsValid = false;
                storage.ErrorKey = Ae2.UI_BUS_ERROR_NO_TARGET_KEY;
                return storage;
            }

            List<GameInventory> inventories =
                GraphUtils.FindChildrenType<GameInventory>(targetItem);
            if (inventories != null)
            {
                foreach (GameInventory inventory in inventories)
                {
                    storage.AddInventory(inventory);
                }
            }

            if (storage.Inventories.Count == 0)
            {
                if (TargetStorage.IsLiquidContainer(targetItem))
                {
                    storage.TargetItem = targetItem;
                    storage.IsDirectLiquidContainer = true;
                    storage.IsValid = true;
                    return storage;
                }

                storage.IsValid = false;
                storage.ErrorKey = Ae2.UI_BUS_ERROR_NO_INVENTORY_KEY;
                return storage;
            }

            storage.TargetItem = targetItem;
            storage.IsDirectLiquidContainer = TargetStorage.IsLiquidContainer(targetItem);
            storage.IsValid = true;
            return storage;
        }

        private static List<GameItem> ScanAllItems()
        {
            PlayerStore store = PlayerStore.Instance;
            if (store == null || SaveManager.IsDecoding)
            {
                return null;
            }

            try
            {
                // the single shop-wide item scan.
                return store.FindAllItem();
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static GameItem ParentItem(GameInventory inventory)
        {
            try
            {
                return GraphUtils.FindParentType<GameItem>(inventory);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool IsAe2Part(GameItem item)
        {
            if (item == null)
            {
                return false;
            }

            try
            {
                return item.IsTag(Ae2.AE2_PART_TAG);
            }
            catch (Exception)
            {
                return true;
            }
        }
    }
}
