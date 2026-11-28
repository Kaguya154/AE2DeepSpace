// ME Import Bus as an event-driven sink.
//
// An import bus is not only a nightly pump. Once its target container is configured, automatic
// insertions into that container are intercepted and redirected into the AE network, so the container
// never accumulates machine/hopper output. Player drags and pinned items stay where the player put
// them, and debris piles are never pulled out of the shop.
//
// The game exposes GameInventoryFunc.onSlotAddItemEndFunc , invoked by every normal
// insert path after the item is parented (e.g. GameGridInventory.UncheckedAccept 197005-197006). We
// chain one static handler per bound inventory. Bindings are keyed by the container item's uniqueId
// (ints/strings only) so no static GameItem/GameInventory reference exists.
//
// Manual-placement detection uses the game's own drag singletons:
// ItemMouseDragHandler.current.IsDraggingItem (215736/215803) and
// ItemMultiSelectHandler.current.IsGroupDragging (216496/216543).
// EndDrag keeps IsDraggingItem true while it calls TryAcceptOnce (216365-216390), so the check sees
// the drop that produced this add.
//
// Pin/debris: ItemPinHelper.IsPinned (47077, tag PINNED_TAG) and DebrisHelper.IsDebris (37372,
// DEBRIS_PILE_TAG).
//
using System;
using System.Collections.Generic;

namespace AE2DeepSpace.Core
{
    public static class ImportBusInterceptor
    {
        private sealed class Binding
        {
            public int BusId;
            public BusConfig Config;
        }

        private static readonly Dictionary<int, List<Binding>> bindings =
            new Dictionary<int, List<Binding>>();

        // Diagnostics only: inventory instance hashes already reported as remove-locked, so a hopper
        // that keeps inserting does not spam the log. Cleared by Reset.
        private static readonly HashSet<int> lockLogged = new HashSet<int>();

        private static readonly Action<GameItem, GameInventory, SlotMarker> Handler = OnSlotAddEnd;

        // Re-entrancy guards: the sink itself parenthesizes temporary carriers, and export buses write
        // into their target through the same insert path. Neither may be re-captured.
        private static bool inHandler;
        private static int suspendDepth;

        /// <summary>Test seam only: pretend a player drag is in progress (no reflection).</summary>
        public static bool TestForceManualDrag;

        private static ModLog Log => CellStore.Log;

        /// <summary>
        /// Rebuilds the container→import-bus bindings and chains the handler onto every target
        /// inventory. Called on load, window 1, config save, and manual activation.
        /// </summary>
        public static int RebuildBindings(IReadOnlyList<GameItem> candidates)
        {
            bindings.Clear();
            if (candidates == null)
            {
                return 0;
            }

            int installed = 0;
            foreach (GameItem bus in FindImportBuses(candidates))
            {
                try
                {
                    BusConfig config = BusConfigCodec.Read(bus);
                    TargetStorage target = TargetResolver.Resolve(config.target, bus, candidates);
                    if (target == null || !target.IsValid)
                    {
                        continue;
                    }

                    int busId = SafeUniqueId(bus);
                    foreach (GameInventory inventory in target.Inventories)
                    {
                        GameItem container = ParentItem(inventory);
                        if (container == null)
                        {
                            continue;
                        }

                        int containerId = SafeUniqueId(container);
                        if (containerId == 0)
                        {
                            continue;
                        }

                        if (!bindings.TryGetValue(containerId, out List<Binding> list))
                        {
                            list = new List<Binding>();
                            bindings.Add(containerId, list);
                        }

                        bool duplicate = false;
                        foreach (Binding existing in list)
                        {
                            if (existing.BusId == busId)
                            {
                                duplicate = true;
                                break;
                            }
                        }

                        if (!duplicate)
                        {
                            list.Add(new Binding { BusId = busId, Config = config.Clone() });
                        }

                        if (Install(inventory))
                        {
                            installed++;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log?.Warning("Import bus binding failed (" + ex.GetType().Name + ")");
                }
            }

            return installed;
        }

        /// <summary>Drops every binding (mod disable / scene unload). Handlers stay attached but inert.</summary>
        public static void Reset()
        {
            bindings.Clear();
            inHandler = false;
            suspendDepth = 0;
            TestForceManualDrag = false;
            lockLogged.Clear();
        }

        /// <summary>
        /// Test seam: proves the handler is armed on the container before a fixture insertion, so a
        /// passing "AE unchanged" check cannot be vacuous (no binding installed).
        /// </summary>
        public static bool HasBinding(int containerId)
        {
            return containerId != 0 && bindings.TryGetValue(containerId, out List<Binding> list) &&
                list != null && list.Count > 0;
        }

        /// <summary>Suppresses interception while our own code writes into a bus target.</summary>
        public static void Suspend()
        {
            suspendDepth++;
        }

        public static void Resume()
        {
            if (suspendDepth > 0)
            {
                suspendDepth--;
            }
        }

        /// <summary>Pure exclusion rule, exposed for the self-test.</summary>
        public static bool ShouldIntercept(bool manualDrag, bool pinned, bool debris, bool owned,
            bool ae2Part)
        {
            return !manualDrag && !pinned && !debris && owned && !ae2Part;
        }

        // handler

        private static void OnSlotAddEnd(GameItem addedItem, GameInventory parentInventory,
            SlotMarker slot)
        {
            if (inHandler || suspendDepth > 0)
            {
                return;
            }

            if (SaveManager.IsDecoding || PlayerStore.Instance == null)
            {
                return;
            }

            if (addedItem == null || parentInventory == null)
            {
                return;
            }

            // Inventory-level remove lock (GameInventory.IsRemoveLocked, 196401): a locked container
            // must never move an item, even if the item itself reports MayRemove. This mirrors the
            // sweep path's IsSafeImportSource check.
            try
            {
                if (parentInventory.IsRemoveLocked())
                {
                    if (lockLogged.Add(parentInventory.GetHashCode()))
                    {
                        Log?.Log("Import bus sink: container is remove-locked; item stays " +
                            "(inventory " + parentInventory.identifier + ")");
                    }

                    return;
                }
            }
            catch (Exception)
            {
                return;
            }

            bool owned;
            bool ae2Part;
            try
            {
                owned = GeneralHelper.IsItemOwned(addedItem);
                ae2Part = addedItem.IsTag(Ae2.AE2_PART_TAG);
            }
            catch (Exception)
            {
                return;
            }

            bool pinned = false;
            bool debris = false;
            try
            {
                pinned = ItemPinHelper.IsPinned(addedItem);
                debris = DebrisHelper.IsDebris(addedItem);
            }
            catch (Exception)
            {
                // Treat unreadable flags as protected: never pull it out.
                return;
            }

            if (!ShouldIntercept(IsManualDrag(), pinned, debris, owned, ae2Part))
            {
                return;
            }

            int containerId = SafeUniqueId(ParentItem(parentInventory));
            if (containerId == 0 ||
                !bindings.TryGetValue(containerId, out List<Binding> list) || list == null)
            {
                return;
            }

            string identifier;
            try
            {
                identifier = addedItem.identifier;
            }
            catch (Exception)
            {
                return;
            }

            inHandler = true;
            try
            {
                foreach (Binding binding in list)
                {
                    if (binding == null || binding.Config == null ||
                        !binding.Config.Allows(identifier))
                    {
                        continue;
                    }

                    int budget = binding.Config.budget > 0
                        ? Math.Min(binding.Config.budget, Ae2.MaxBusBudget)
                        : Ae2.DefaultBusBudget;

                    int moved = BusLogic.RouteItemToNetwork(addedItem,
                        NetworkStorage.Current, budget, Log);
                    if (moved > 0)
                    {
                        return; // The item is gone from the container; stop trying other buses.
                    }

                    BusLogic.LogIncomingFull(binding.BusId, identifier, Log);
                }
            }
            catch (Exception ex)
            {
                Log?.Warning("Import bus interception failed (" + ex.GetType().Name + ")");
            }
            finally
            {
                inHandler = false;
            }
        }

        private static bool IsManualDrag()
        {
            if (TestForceManualDrag)
            {
                return true;
            }

            try
            {
                ItemMouseDragHandler drag = ItemMouseDragHandler.current;
                if (drag != null && drag.IsDraggingItem)
                {
                    return true;
                }

                ItemMultiSelectHandler multi = ItemMultiSelectHandler.current;
                return multi != null && multi.IsGroupDragging;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // hook installation

        private static bool Install(GameInventory inventory)
        {
            if (inventory == null)
            {
                return false;
            }

            try
            {
                if (ContainsHandler(inventory.onSlotAddItemEndFunc))
                {
                    return false;
                }

                inventory.onSlotAddItemEndFunc += Handler;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool ContainsHandler(
            Action<GameItem, GameInventory, SlotMarker> chain)
        {
            if (chain == null)
            {
                return false;
            }

            Delegate[] entries = chain.GetInvocationList();
            for (int i = 0; i < entries.Length; i++)
            {
                if (entries[i] != null && entries[i].Equals(Handler))
                {
                    return true;
                }
            }

            return false;
        }

        // helpers

        private static List<GameItem> FindImportBuses(IReadOnlyList<GameItem> candidates)
        {
            List<GameItem> buses = new List<GameItem>();
            foreach (GameItem item in candidates)
            {
                if (item == null)
                {
                    continue;
                }

                try
                {
                    if (item.IsTag(Ae2.AE2_IMPORT_BUS_TAG) && GeneralHelper.IsItemOwned(item))
                    {
                        buses.Add(item);
                    }
                }
                catch (Exception)
                {
                    // Destroyed item in the candidate list.
                }
            }

            buses.Sort((left, right) => SafeUniqueId(left).CompareTo(SafeUniqueId(right)));
            return buses;
        }

        private static GameItem ParentItem(GameInventory inventory)
        {
            if (inventory == null)
            {
                return null;
            }

            try
            {
                return inventory.GetParentItem();
            }
            catch (Exception)
            {
                return null;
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
    }
}
