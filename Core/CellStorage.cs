// store/extract helpers that (drives, terminal, buses) will call.
//
// These helpers deliberately manipulate only the abstract cell payload and a single source/extracted
// GameItem. They never use GameItem.GetSplitItem (it copies neither state nor itemFeatures,
// C.4 / 200152-200188). Consumption uses GraphUtils.TryDestroyAll, which destroys a fully consumed
// stack or SetAmount's the remainder (192753-192780); GameItemElement.Destroy also expels the item
// from its parent inventory first (202358-202366), so the same path works for standalone items.
//
using System;
using System.Collections.Generic;

namespace AE2DeepSpace.Core
{
    public static class CellStorage
    {
        private static ModLog Log => CellStore.Log;

        /// <summary>
        /// Snapshots `source` and stores up to `amount` units into the first owned item cell with room.
        /// `amount <= 0` means the whole stack. The source is reduced/destroyed by exactly the accepted
        /// amount; any remainder stays on the source. Returns the accepted amount. Never throws.
        /// </summary>
        public static int StoreIntoFirstCell(GameItem source, int amount)
        {
            if (PlayerStore.Instance == null)
            {
                return 0;
            }

            // every container the shop/player can see, filtered to owned items.
            return StoreIntoFirstCell(source, amount, PlayerStore.Instance.FindAllItem());
        }

        /// <summary>
        /// Test/bus variant: scans a caller-provided candidate list instead of PlayerStore. Candidate
        /// cells are tested in list order; the first cell with free space and a free type slot wins.
        /// </summary>
        public static int StoreIntoFirstCell(GameItem source, int amount, IReadOnlyList<GameItem> candidates)
        {
            if (source == null || candidates == null || SaveManager.IsDecoding)
            {
                return 0;
            }

            // do not pull an item out of a locked/non-owned container.
            if (source.parentInventory != null && !source.MayRemove())
            {
                return 0;
            }

            if (!SnapshotCodec.IsStorable(source, out string reason))
            {
                Log?.Warning("Cannot store '" + source.identifier + "': " + Localized(reason));
                return 0;
            }

            int requested = amount > 0 ? Math.Min(amount, source.unitCount) : source.unitCount;
            if (requested <= 0)
            {
                return 0;
            }

            ItemSnapshot snapshot = SnapshotCodec.Capture(source);
            if (snapshot == null)
            {
                return 0;
            }

            int remaining = requested;
            int totalAdded = 0;
            foreach (GameItem cell in candidates)
            {
                if (remaining <= 0)
                {
                    break;
                }

                if (cell == null || cell == source || !cell.IsTag(Ae2.AE2_CELL_TAG))
                {
                    continue;
                }

                if (!CellStore.TryDescribe(cell, out string kind, out CellTier tier))
                {
                    continue;
                }

                if (kind != CellStore.KIND_ITEM || tier == CellTier.None)
                {
                    continue;
                }

                if (CellStore.TryAddItem(cell, tier, snapshot, remaining, out int added) && added > 0)
                {
                    remaining -= added;
                    totalAdded += added;
                }
            }

            if (totalAdded > 0)
            {
                // Consume exactly what was accepted. TryDestroyAll returns the amount it could NOT
                // destroy; for a single live item that must be 0.
                int residual = GraphUtils.TryDestroyAll(new List<GameItem> { source }, totalAdded);
                if (residual != 0)
                {
                    // Cannot happen for a single live item, but never claim the units were consumed.
                    Log?.Error("Cell storage consumed " + (totalAdded - residual).ToString() +
                        " of " + totalAdded.ToString() + " requested units from '" + source.identifier + "'");
                    totalAdded -= residual;
                }
            }

            return totalAdded;
        }

        /// <summary>
        /// Removes up to `amount` units of one variant from `cell`, restores the captured snapshot, sets
        /// the amount, and returns a brand-new owned GameItem (DirectoryMaster.Item assigns ownership
        /// and a fresh uniqueId, ). Returns null when nothing can be extracted.
        ///
        /// The cell is peeked first, the item is restored and validated with SnapshotCodec.IsStorable,
        /// and only then is the removal committed. This ordering means a non-storable/corrupt snapshot
        /// is refused without deleting the player's stored data.
        /// </summary>
        public static GameItem CreateItemFromCell(GameItem cell, string id, string variantKey, int amount)
        {
            if (cell == null || string.IsNullOrEmpty(id) || amount <= 0 || SaveManager.IsDecoding)
            {
                return null;
            }

            CellData data = CellStore.Read(cell);
            if (data == null || data.kind != CellStore.KIND_ITEM || data.v > Ae2.JSON_VERSION)
            {
                return null;
            }

            // Resolve the variant without modifying the cell. An empty variantKey means "first entry
            // with this id"; every entry sharing its canonical key is then summed.
            string key = variantKey ?? string.Empty;
            ItemSnapshot sourceSnapshot = null;
            int available = 0;
            foreach (CellEntry entry in data.items)
            {
                if (entry == null || entry.snap == null || string.IsNullOrEmpty(entry.id) ||
                    !string.Equals(entry.id, id, StringComparison.Ordinal))
                {
                    continue;
                }

                string entryKey = CellStore.VariantKey(entry.snap);
                if (!string.IsNullOrEmpty(key) && !string.Equals(entryKey, key, StringComparison.Ordinal))
                {
                    continue;
                }

                if (sourceSnapshot == null)
                {
                    sourceSnapshot = entry.snap;
                    key = entryKey;
                }

                if (string.Equals(entryKey, key, StringComparison.Ordinal))
                {
                    available += entry.count;
                }
            }

            if (sourceSnapshot == null || available <= 0)
            {
                return null;
            }

            int take = Math.Min(amount, available);

            GameItem item = SnapshotCodec.Restore(sourceSnapshot);
            if (item == null)
            {
                Log?.Warning("Cannot extract '" + id + "': snapshot restore failed");
                return null;
            }

            item.SetAmount(take);

            if (!SnapshotCodec.IsStorable(item, out string reason))
            {
                Log?.Warning("Cannot extract '" + id + "': " + Localized(reason));
                SafeDestroy(item);
                return null;
            }

            CellTier tier = CellStore.TierOf(cell);
            if (!CellStore.TryRemoveItem(cell, tier, id, key, take, out List<(ItemSnapshot, int)> removed))
            {
                SafeDestroy(item);
                return null;
            }

            int removedTotal = 0;
            foreach ((ItemSnapshot snapshot, int count) in removed)
            {
                // The restored item came from the first removal's snapshot; only the amount matters
                // for the defensive comparison below.
                if (snapshot == null)
                {
                    continue;
                }

                removedTotal += count;
            }
            if (removedTotal != take)
            {
                // Defensive: never create more items than were actually removed.
                Log?.Error("Cell extraction mismatch for '" + id + "': removed " +
                    removedTotal.ToString() + " of " + take.ToString());
                item.SetAmount(removedTotal);
                if (removedTotal <= 0)
                {
                    SafeDestroy(item);
                    return null;
                }
            }

            return item;
        }

        private static void SafeDestroy(GameItem item)
        {
            try
            {
                item?.Destroy();
            }
            catch (Exception ex)
            {
                Log?.Warning("Failed to destroy a temporary item (" + ex.GetType().Name + ")");
            }
        }

        private static string Localized(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return string.Empty;
            }

            try
            {
                return ModHelper.GetLocalized(Ae2.MOD_ID, key);
            }
            catch (Exception)
            {
                return key;
            }
        }
    }
}
