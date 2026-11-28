// screwdriver disassembly of empty storage cells .
//
// A cell must be EMPTY before it can be taken apart: destroying a cell that still holds items or fluid
// would silently delete the player's data. The emptiness check therefore reads the authoritative cell
// payload through CellStore.Read and requires BOTH UsedUnits == 0 and UsedFluidUL == 0, regardless of
// the cell's kind, so a mixed/corrupt payload can never be destroyed.
//
// Placement mirrors the base-game screwdriver path (ToolDirectory.CreateScrewdriver, decompile
// 18037-18070 -> GunHelper.DisassembleWeapon, 39686): parts go into the tool's parent inventory first
// and only then is the target Destroyed. GraphUtils.TryAcceptAll returns the amount it could NOT
// place , so a non-zero remainder means "not placed". If neither the tool's nor
// the cell's inventory can take both parts, nothing is destroyed and a localized failure is logged.
//
using System;

namespace AE2DeepSpace.Core
{
    public static class CellDisassembly
    {
        // Set from ModEntry.Init (manifest-scoped). Optional: every path tolerates a null log.
        public static ModLog Log { get; set; }

        /// <summary>
        /// True only for a cell that is safe to destroy: it carries AE2_CELL_TAG and holds no items or
        /// fluid. <paramref name="reasonKey"/> is a localization key, never user-facing text.
        /// </summary>
        public static bool IsDisassemblable(GameItem cell, out string reasonKey)
        {
            reasonKey = null;
            if (cell == null || !cell.IsTag(Ae2.AE2_CELL_TAG))
            {
                reasonKey = Ae2.DISASSEMBLY_REASON_NOT_CELL_KEY;
                return false;
            }

            // Defensive: a destroyed cell keeps its tags, so reject it explicitly. This makes a second
            // invocation of the drag action (some drop paths call Target more than once) a safe no-op.
            if (cell is GameItemElement element && element.IsDestroyed())
            {
                reasonKey = Ae2.DISASSEMBLY_REASON_NOT_CELL_KEY;
                return false;
            }

            CellData data = CellStore.Read(cell);
            if (CellStore.UsedUnits(data) > 0 || CellStore.UsedFluidUL(data) > 0L)
            {
                reasonKey = Ae2.DISASSEMBLY_REASON_NOT_EMPTY_KEY;
                return false;
            }

            return true;
        }

        /// <summary>
        /// Disassembles an empty cell into its housing + storage component. Returns true only when both
        /// parts were placed into an inventory and the cell was destroyed.
        /// </summary>
        public static bool TryDisassemble(GameItem tool, GameItem cell)
        {
            return TryDisassemble(tool, cell, out _, out _);
        }

        /// <summary>
        /// Same operation, reporting the created parts (already placed in an inventory). The out
        /// parameters are used by the self-test for identifier/tag assertions; on failure they are null.
        /// </summary>
        public static bool TryDisassemble(
            GameItem tool,
            GameItem cell,
            out GameItem housing,
            out GameItem component)
        {
            housing = null;
            component = null;

            if (!IsDisassemblable(cell, out string reasonKey))
            {
                LogFailure(SafeName(cell), reasonKey);
                return false;
            }

            if (!CellStore.TryDescribe(cell, out string kind, out CellTier tier))
            {
                LogFailure(SafeName(cell), Ae2.DISASSEMBLY_REASON_NOT_CELL_KEY);
                return false;
            }

            ItemKind cellKind = kind == CellStore.KIND_FLUID ? ItemKind.FluidCell : ItemKind.ItemCell;
            string housingId = CellTiers.HousingIdentifier(cellKind);
            // Components are universal: item and fluid cells yield the same component item for a tier.
            string componentId = CellTiers.ComponentIdentifier(tier);
            if (string.IsNullOrEmpty(housingId) || string.IsNullOrEmpty(componentId))
            {
                LogFailure(SafeName(cell), Ae2.DISASSEMBLY_REASON_NOT_CELL_KEY);
                return false;
            }

            string cellName = SafeName(cell);
            GameItem newHousing = null;
            GameItem newComponent = null;
            try
            {
                // factory-created parts get a fresh uniqueId and are owned.
                newHousing = DirectoryMaster.Item(housingId);
                newComponent = DirectoryMaster.Item(componentId);
                if (newHousing == null || newComponent == null)
                {
                    DestroyPart(newHousing);
                    DestroyPart(newComponent);
                    LogFailure(cellName, Ae2.DISASSEMBLY_REASON_CREATE_FAILED_KEY);
                    return false;
                }

                // Tool first (base-game behavior), then the cell's own inventory as a fallback. A cell
                // sitting in a drive cannot use that drive's cell grid for the parts (it only accepts
                // AE2_CELL_TAG items), so the player's backpack is the final fallback.
                GameInventory toolInventory = tool != null ? tool.parentInventory : null;
                GameInventory cellInventory = cell.parentInventory;
                bool placed = TryPlacePair(toolInventory, newHousing, newComponent);
                if (!placed && !ReferenceEquals(cellInventory, toolInventory))
                {
                    placed = TryPlacePair(cellInventory, newHousing, newComponent);
                }

                if (!placed)
                {
                    // the player backpack is EmporiumEntry.invElement (219663 Instance).
                    GameInventory playerInventory = EmporiumEntry.Instance != null
                        ? EmporiumEntry.Instance.invElement
                        : null;
                    if (playerInventory != null &&
                        !ReferenceEquals(playerInventory, toolInventory) &&
                        !ReferenceEquals(playerInventory, cellInventory))
                    {
                        placed = TryPlacePair(playerInventory, newHousing, newComponent);
                    }
                }

                if (!placed)
                {
                    DestroyPart(newHousing);
                    DestroyPart(newComponent);
                    LogFailure(cellName, Ae2.DISASSEMBLY_REASON_NO_SPACE_KEY);
                    return false;
                }

                // Contents are proven empty above, so Destroy cannot lose stored items. Destroy expels
                // the cell from its parent itself (GameItemElement.Destroy, 202358-202381).
                cell.Destroy();

                housing = newHousing;
                component = newComponent;
                Log?.Log(L(Ae2.DISASSEMBLY_SUCCESS_KEY, cellName, SafeName(newHousing), SafeName(newComponent)));
                return true;
            }
            catch (Exception ex)
            {
                DestroyPart(newHousing);
                DestroyPart(newComponent);
                Log?.Warning("Cell disassembly of '" + cellName + "' threw " + ex.GetType().Name +
                    "; the cell was left intact");
                return false;
            }
        }

        // placement

        /// <summary>
        /// Places both parts into one inventory only when it can accept both (CanAccept is a
        /// single-slot probe, ; TryAcceptAll reports the amount NOT placed,
        /// 192677). A partial result is rolled back so the caller can try the fallback inventory.
        /// </summary>
        private static bool TryPlacePair(GameInventory inventory, GameItem first, GameItem second)
        {
            if (inventory == null || first == null || second == null)
            {
                return false;
            }

            if (!GraphUtils.CanAccept(inventory, first) || !GraphUtils.CanAccept(inventory, second))
            {
                return false;
            }

            int firstRemaining = GraphUtils.TryAcceptAll(inventory, first);
            int secondRemaining = GraphUtils.TryAcceptAll(inventory, second);

            // TryAcceptOnce returns the accepted amount, but its internal UncheckedAccept can still
            // fail after expelling the item (203062-203101), so also require a real parent inventory.
            if (firstRemaining == 0 && secondRemaining == 0 &&
                first.parentInventory != null && second.parentInventory != null)
            {
                return true;
            }

            Detach(inventory, first);
            Detach(inventory, second);
            return false;
        }

        /// <summary>Expels a part without destroying it .</summary>
        private static void Detach(GameInventory inventory, GameItem item)
        {
            try
            {
                if (inventory != null && item != null && item.parentInventory != null)
                {
                    inventory.Expel(item);
                }
            }
            catch (Exception)
            {
                // Best effort: the part is destroyed below if placement ultimately fails.
            }
        }

        private static void DestroyPart(GameItem item)
        {
            if (item == null)
            {
                return;
            }

            try
            {
                item.Destroy(); // 202358: expels first, so a partially placed part cannot leak.
            }
            catch (Exception)
            {
                // Cleanup must not mask the disassembly result.
            }
        }

        // logging

        private static void LogFailure(string cellName, string reasonKey)
        {
            string reason = string.IsNullOrEmpty(reasonKey) ? string.Empty : L(reasonKey);
            Log?.Warning(L(Ae2.DISASSEMBLY_FAILED_KEY, cellName, reason));
        }

        private static string SafeName(GameItem item)
        {
            if (item == null)
            {
                return "?";
            }

            try
            {
                return item.GetDisplayName(true);
            }
            catch (Exception)
            {
                return item.identifier ?? "?";
            }
        }

        private static string L(string key, params object[] args)
        {
            // localization is loaded before any hook/gameplay code runs.
            return ModHelper.GetLocalized(Ae2.MOD_ID, key, args);
        }
    }
}
