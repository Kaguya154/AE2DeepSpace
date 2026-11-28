// the ME Drive: ten independent cell slots, its priority tag, and its tooltip.
// only cells physically inside a drive count as network storage.
// 2x2 AE2 art and ten GameSlotInventory slots (5 rows x 2 columns) instead of
// one 5x2 GameGridInventory. The drive has NO battery slot (power is a concern); the
// visible window is exactly the ten cell slots plus one label. Nothing in this file calls
// MachineHelper.SetupBatterySlot, MachineHelper.CanPower or any other battery/power helper.
//
// Activation: the drive does NOT keep the placeholder activation. It is a native content
// window item, and the base game opens those itself: ItemMouseDoubleClickHandler.ClickAction
// calls OpenContentAction (215683) for any item whose
// contentWindow is non-null. The factory therefore leaves onActivateSlotItemFunc unset for the drive
// instead of installing the placeholder (Items/ItemFactory.cs), exactly like base-game machines.
//
// Save compatibility. SaveManager.EncodeNode (227389-227452) stores a child item's inventory as a
// BFS index (`childItemInventoryNode`) over the item's non-GameItem graph nodes, and
// DecodeNodesInternal (227493-227588) rebuilds the factory graph and calls
// `((GameInventory)dictionary2[key]).UncheckedAccept(item)`. Tags are not GraphNodeStorage, so the
// indices are: PixelWindow 0, GridPixelElement 1, then the layout's inventory children row-major.
// The old window had a 5x2 cell grid at (0, 0) and a battery slot at (0, 1); the ten slots came
// after. Two hidden compatibility nodes preserve those exact indices without exposing a battery:
// (0, 0) hidden 5x2 GameGridInventory -> old cell grid, now a decode target only (index 2)
// (0, 1) hidden 1x1 GameGridInventory -> old battery slot position, decode target only (index 3)
// The ten live slots therefore keep indices 4..13, exactly where the previous interim layout put
// them. MigrateLegacyCellsOnLoad (OnGameLoadedLate) moves cells out of both compatibility nodes into
// the ten slots, evicts any non-cell item (an old battery) to the player inventory, and logs every
// item it could not map. The compatibility nodes stay hidden for later saves so indices never shift.
//
// Window primitives mirror the verified LearnerMod machine (PurpleBloodSynthesizer.CreateMachineInventoryWindow):
// PixelWindow + GridPixelElement + TagElement + GameSlotInventory. This is the same primitive path
// the base game uses for every machinery window.
//
using System;
using System.Collections.Generic;
using System.Globalization;
using AE2DeepSpace.Core;
using AE2DeepSpace.UI;

namespace AE2DeepSpace.Items
{
    /// <summary>Read-only identity of one cell found inside a drive (display/scan use only).</summary>
    public struct CellInfo
    {
        public GameItem Item;
        public CellTier Tier;
        public bool IsFluid;
        public CellData Data;
    }

    /// <summary>Capacity/type numbers for one drive; never contains payload strings.</summary>
    public struct DriveSummary
    {
        public bool Valid;
        public int Priority;
        public int CellCount;
        public int UsedUnits;
        public int CapacityUnits;
        public int TypeCount;
        public long FluidUsedUL;
        public long FluidCapacityUL;
        public int FluidTypeCount;
    }

    /// <summary>
    /// One independently-addressed drive cell slot. The subclass exists so graph discovery can tell
    /// the ten cell slots from the hidden save-compatibility grids without relying on element
    /// coordinates; the game's own checks all use `is GameSlotInventory`, and saves never encode
    /// inventory type names.
    /// </summary>
    public sealed class CellSlotInventory : GameSlotInventory
    {
        public readonly int Index;

        public CellSlotInventory(int index)
        {
            Index = index;
        }
    }

    public static class Drive
    {
        /// <summary>the drive has exactly 10 cell slots.</summary>
        public const int CellSlotCount = 10;

        // 5 rows x 2 columns of independent slots (layout).
        private const int CellGridWidth = 2;

        // Legacy save-compatibility grid: the pre-Phase-5 window stored cells in this 5x2 grid. It is
        // kept hidden at graph position (0, 0) so old childItemInventoryNode indices still resolve.
        private const int LegacyGridWidth = 5;
        private const int LegacyGridHeight = 2;

        // Old battery-slot position (0, 1), re-used as a hidden 1x1 grid so the removed battery does
        // not shift the ten live slots' save indices. It is never shown and never accepts player
        // inserts; it exists only as a decode target for saves made before the battery was removed.
        private const int CompatGridWidth = 1;
        private const int CompatGridHeight = 1;

        // Base-game storage-cell silhouette used as the empty-slot ghost. RenderHandler.LoadFromAtlas
        // (213236 -> 213208) only reads Resources.LoadAll, so a base-game atlas is required here; mod
        // atlases are not resolvable through SetBackgroundFadeSprite. `exotic_matter_cell` is the
        // base game's own cell-shaped faded slot background (19544 / 21216).
        private const string GhostAtlas = "Items/itematlas";
        private const string GhostSprite = "exotic_matter_cell";

        /// <summary>
        /// Builds and attaches the drive content window, then registers the machine and its priority tag.
        /// Called once per factory-created drive item (main-menu item-directory init), so it must not
        /// touch PlayerStore or any loaded-save state. Idempotent for a drive that already has a window.
        /// </summary>
        public static void AttachContentWindow(GameItem drive)
        {
            if (drive == null)
            {
                return;
            }

            if (drive.contentWindow != null)
            {
                // Loading a save rebuilds items through the factory, so this branch is only a guard for
                // callers that construct a drive twice; never replace a live window.
                EnsurePriorityTag(drive);
                return;
            }

            // Same primitive layout as LearnerMod PurpleBloodSynthesizer.CreateMachineInventoryWindow
            // (verified in-game): PixelWindow -> GridPixelElement -> labelled inventory elements.
            // IMPORTANT: the element order is the save order . The two
            // hidden compatibility grids must keep the old relative graph order; new slots append after.
            PixelWindow window = new PixelWindow(true);
            GridPixelElement layout = new GridPixelElement(2, 7, isCentered: true);

            // Old 5x2 cell grid (position 2 in the save graph).
            GameGridInventory legacyGrid = new GameGridInventory(LegacyGridWidth, LegacyGridHeight);

            // Old battery position (position 3 in the save graph), now a hidden 1x1 grid. Keeping a
            // graph node here means the ten slots stay at indices 4..13 in existing saves instead of
            // shifting down by one when the battery slot disappears.
            GameGridInventory compatSink = new GameGridInventory(CompatGridWidth, CompatGridHeight);

            // Neither compatibility node is usable by the player: they only receive items during save
            // decode, and MigrateLegacyCellsOnLoad empties them on the next game load.
            legacyGrid.mayInventoryAddItemFunc = (item, _) => false;
            legacyGrid.handler.gameObject.SetActive(false);
            compatSink.mayInventoryAddItemFunc = (item, _) => false;
            compatSink.handler.gameObject.SetActive(false);

            TagElement cellLabel = new TagElement().SetText(L(Ae2.UI_DRIVE_WINDOW_CELLS_LABEL_KEY));

            // Attach order matters for the save graph. GridPixelElement.children (205266) enumerates
            // its GraphNodeStorage children row-major, and TagElement is not a GraphNodeStorage, so
            // (0,0) legacy and (0,1) compat are the first two inventory nodes - exactly where the old
            // window put cellGrid and batterySlot.
            layout.Attach(legacyGrid, 0, 0, minimumWidth: 20, minimumHeight: 20);
            layout.Attach(compatSink, 0, 1, minimumWidth: 20, minimumHeight: 20);

            layout.Attach(cellLabel, 1, 0, minimumWidth: 20, minimumHeight: 20);

            // 10 independent slots, 5 rows x 2 columns. one item per slot.
            for (int i = 0; i < CellSlotCount; i++)
            {
                int column = i % CellGridWidth;
                int row = i / CellGridWidth;
                CellSlotInventory cellSlot = new CellSlotInventory(i);

                // mayInventoryAddItemFunc: the only gate that runs when a player
                // drags an item into this slot. Cells are the only accepted items .
                cellSlot.mayInventoryAddItemFunc = (item, _) =>
                    item != null && GeneralHelper.IsItemOwned(item) && item.IsTag(Ae2.AE2_CELL_TAG);

                // Faded storage-cell silhouette; it is a background image, not a GameItem, so it can
                // never be picked up or counted. RenderHandler needs a base-game atlas (see constant).
                cellSlot.SetBackgroundFadeSprite(GhostAtlas, GhostSprite);

                // Event-driven terminal refresh (no polling): adding/removing/destroying a cell in this
                // drive fires the slot's add/remove-end callbacks; moving the drive itself fires the
                // item's add/remove callbacks. Delegate.Combine via += preserves any game handlers.
                cellSlot.onSlotAddItemEndFunc += OnDriveCellSlotChanged;
                cellSlot.onSlotRemoveItemEndFunc += OnDriveCellSlotChanged;

                layout.Attach(cellSlot, column, 2 + row, minimumWidth: 20, minimumHeight: 20);
            }

            drive.onSlotAddItemFunc += OnDriveItemMoved;
            drive.onSlotRemoveItemFunc += OnDriveItemMoved;

            window.Attach(layout); // PixelWindow.Attach(PixelElement).

            // binds the window to the item and calls window.AddParent(item).
            drive.SetContentWindow(window);

            EnsurePriorityTag(drive);

            // tags the drive as machinery with 0 idle draw. No battery slot and
            // no power check exist on the drive; the power hook stays off, and every drive
            // function (insert, network scan, tooltip) works with no power source at all.
            MachineryHelper.InitMachinery(drive, 0);

            // power hook (OFF — do not enable before the power phase; no battery slot is
            // created, so this would need its own power source first):
            // drive.onCycleEndSlotItemFunc = (machine, parentInventory, slot) => { ... };
        }

        // terminal refresh hooks

        // GameInventoryFunc.onSlotAddItemEndFunc / onSlotRemoveItemEndFunc (196438/196444) fire from
        // UncheckedAccept/Expel; GameItem.onSlotAddItemFunc/onSlotRemoveItemFunc (202634/202636) fire
        // when the drive item itself enters/leaves an inventory. Both paths invalidate the network view
        // and repopulate the terminal only if it is open.
        private static void OnDriveCellSlotChanged(GameItem item, GameInventory inventory, SlotMarker slot)
        {
            InvalidateTerminal();
        }

        private static void OnDriveItemMoved(GameItem item, GameInventory inventory, SlotMarker slot)
        {
            InvalidateTerminal();

            // GameItem.onSlotRemoveItemFunc fires *before* the item leaves its inventory; re-run once
            // on the next frame so the terminal sees the final graph. One deferred callback per move,
            // never a poll.
            try
            {
                ModHelper.Delay(Ae2.MOD_ID, 0f, TerminalWindow.RefreshIfOpen);
            }
            catch (Exception)
            {
                // Mod stop/scene teardown can reject new coroutines.
            }
        }

        private static void InvalidateTerminal()
        {
            try
            {
                NetworkStorage.Current.Invalidate();
                TerminalWindow.RefreshIfOpen();
            }
            catch (Exception)
            {
                // A callback can fire during scene/game teardown; the next open rebuilds anyway.
            }
        }

        // priority tag

        /// <summary>AE2_DRIVE_PRIORITY as saved in the authoritative `state` tag set; default 0.</summary>
        public static int ReadPriority(GameItem drive)
        {
            if (drive == null)
            {
                return 0;
            }

            try
            {
                if (drive.state == null || drive.state.dict == null)
                {
                    return 0;
                }

                if (drive.state.dict.TryGetValue(Ae2.AE2_DRIVE_PRIORITY, out TagState tag) && tag != null)
                {
                    return tag.GetInt();
                }
            }
            catch (Exception)
            {
                // A destroyed GameItem can throw on member access; priority is optional metadata.
            }

            return 0;
        }

        /// <summary>
        /// Writes AE2_DRIVE_PRIORITY. ModifyTag writes `state` and refreshes
        /// modifiedState, which is also what the save encodes (227396).
        /// </summary>
        public static void WritePriority(GameItem drive, int priority)
        {
            if (drive == null)
            {
                return;
            }

            drive.ModifyTag(Ae2.AE2_DRIVE_PRIORITY, tag => tag.Enable().SetInt(priority));
        }

        /// <summary>Writes the default priority only when the tag is absent; never clobbers a value.</summary>
        public static void EnsurePriorityTag(GameItem drive)
        {
            if (drive == null || drive.state == null || drive.state.dict == null)
            {
                return;
            }

            if (drive.state.dict.ContainsKey(Ae2.AE2_DRIVE_PRIORITY))
            {
                return;
            }

            drive.ModifyTag(Ae2.AE2_DRIVE_PRIORITY, tag => tag.Enable().SetInt(0));
        }

        // graph discovery

        /// <summary>
        /// Finds the ten cell slots. GraphUtils.FindAllChildrenType (193104) walks through
        /// PixelWindow/GridPixelElement and finds every GameInventory in the window; the
        /// CellSlotInventory filter excludes the two hidden compatibility grids (and any other
        /// inventory a future revision might add). The result
        /// is sorted by the slot's creation index, so scan order is stable and independent of the
        /// HashSet order the traversal returns.
        /// </summary>
        public static bool TryGetCellSlots(GameItem drive, out List<CellSlotInventory> slots)
        {
            slots = null;
            if (drive == null || drive.contentWindow == null)
            {
                return false;
            }

            try
            {
                List<GameInventory> found = GraphUtils.FindAllChildrenType<GameInventory>(
                    drive, inventory => inventory is CellSlotInventory);
                if (found == null || found.Count == 0)
                {
                    return false;
                }

                List<CellSlotInventory> result = new List<CellSlotInventory>(found.Count);
                foreach (GameInventory inventory in found)
                {
                    if (inventory is CellSlotInventory slot)
                    {
                        result.Add(slot);
                    }
                }

                if (result.Count == 0)
                {
                    return false;
                }

                result.Sort((left, right) => left.Index.CompareTo(right.Index));
                slots = result;
                return true;
            }
            catch (Exception)
            {
                slots = null;
                return false;
            }
        }

        /// <summary>
        /// Finds the hidden 5x2 grid that the pre-Phase-5 window used for cells. Old saves restore
        /// cells there; MigrateLegacyCellsOnLoad moves them into the live slots on load.
        /// </summary>
        public static bool TryGetLegacyGrid(GameItem drive, out GameGridInventory grid)
        {
            return TryGetCompatGrid(drive, LegacyGridWidth, LegacyGridHeight, out grid);
        }

        /// <summary>
        /// Finds the hidden 1x1 grid attached where the removed battery slot used to be. It exists
        /// only so save indices do not shift; a battery restored into it is evicted on load.
        /// </summary>
        private static bool TryGetBatteryCompatSink(GameItem drive, out GameGridInventory grid)
        {
            return TryGetCompatGrid(drive, CompatGridWidth, CompatGridHeight, out grid);
        }

        /// <summary>
        /// Finds one hidden compatibility grid by its shape. GameGridInventory.inventoryShape (194343)
        /// is set by the constructor, so shape is a reliable identity even if a future revision adds
        /// another grid to the window.
        /// </summary>
        private static bool TryGetCompatGrid(GameItem drive, int width, int height, out GameGridInventory grid)
        {
            grid = null;
            if (drive == null || drive.contentWindow == null)
            {
                return false;
            }

            try
            {
                // FindChildrenType (192971) stops descending at any grid, so it sees the window's own
                // grids and never walks into a stored cell's internals; the filter then selects the
                // one whose constructor-set shape matches. FindAllChildrenType would also work today
                // but would traverse into every nested inventory for no benefit.
                List<GameGridInventory> grids = GraphUtils.FindChildrenType<GameGridInventory>(
                    drive,
                    candidate =>
                    {
                        try
                        {
                            GridShape shape = candidate.inventoryShape;
                            return shape != null && shape.width == width && shape.height == height;
                        }
                        catch (Exception)
                        {
                            // A destroyed grid can throw on member access; it does not match.
                            return false;
                        }
                    });
                if (grids == null)
                {
                    return false;
                }

                foreach (GameGridInventory candidate in grids)
                {
                    if (candidate != null)
                    {
                        grid = candidate;
                        return true;
                    }
                }
            }
            catch (Exception)
            {
                grid = null;
            }

            return grid != null;
        }

        /// <summary>
        /// A drive is valid when its content window exists and all ten cell slots can be reached. A
        /// drive with a broken window is reported invalid instead of silently contributing zero capacity.
        /// </summary>
        public static bool IsValid(GameItem drive)
        {
            return TryGetCellSlots(drive, out List<CellSlotInventory> slots) &&
                slots != null && slots.Count == CellSlotCount;
        }

        /// <summary>
        /// Cell items in stable slot order (slot index ascending), never the compatibility nodes when
        /// they are empty. Before the load migration runs, cells still sitting in either hidden grid
        /// are appended so an old save is visible even if migration has not run yet; duplicates are
        /// prevented by reference. Non-cell items (a legacy battery) are never returned.
        /// </summary>
        public static List<GameItem> GetCellItems(GameItem drive)
        {
            List<GameItem> cells = new List<GameItem>();
            if (drive == null)
            {
                return cells;
            }

            if (TryGetCellSlots(drive, out List<CellSlotInventory> slots))
            {
                foreach (CellSlotInventory slot in slots)
                {
                    AddSlotCells(slot, cells);
                }

                if (TryGetLegacyGrid(drive, out GameGridInventory legacy))
                {
                    AddSlotCells(legacy, cells);
                }

                if (TryGetBatteryCompatSink(drive, out GameGridInventory compat))
                {
                    AddSlotCells(compat, cells);
                }

                return cells;
            }

            // Broken window: fall back to a full graph scan so the cells are not silently lost.
            try
            {
                List<GameItem> all = GraphUtils.FindAllChildrenType<GameItem>(drive, IsCellItem);
                if (all != null)
                {
                    cells.AddRange(all);
                }
            }
            catch (Exception)
            {
                // A destroyed node can abort the traversal; the cells found so far are still usable.
            }

            return cells;
        }

        /// <summary>Adds the cell items of one inventory in its own stable child order.</summary>
        private static void AddSlotCells(GameInventory inventory, List<GameItem> cells)
        {
            List<GameItem> children = null;
            try
            {
                children = inventory.childItems;
            }
            catch (Exception)
            {
                return;
            }

            if (children == null)
            {
                return;
            }

            foreach (GameItem child in children)
            {
                if (IsCellItem(child) && !cells.Contains(child))
                {
                    cells.Add(child);
                }
            }
        }

        /// <summary>
        /// Places one cell into the first free cell slot. Used by the self-test and by the legacy load
        /// migration; returns true only when the whole item was accepted.
        /// </summary>
        public static bool TryInstallCell(GameItem drive, GameItem cell)
        {
            if (drive == null || cell == null)
            {
                return false;
            }

            if (!TryGetCellSlots(drive, out List<CellSlotInventory> slots))
            {
                return false;
            }

            // TryAcceptAll returns the amount it could NOT place.
            foreach (CellSlotInventory slot in slots)
            {
                int remaining = GraphUtils.TryAcceptAll(slot, cell);
                if (remaining == 0)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// One load-time pass: empties both hidden compatibility grids. Cells (from the old 5x2 grid
        /// or, defensively, from the old battery position) move into the ten live slots; any other
        /// item - normally an old battery - is evicted to the player inventory. Every item that
        /// cannot be mapped is logged. No-op for new saves because both grids are always empty then.
        /// Called from ModEntry.OnGameLoadedLate, like EnsureTwoByTwoShapes - one FindAllItem pass,
        /// not polling.
        /// </summary>
        public static int MigrateLegacyCellsOnLoad(ModLog log)
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                return 0;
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

                    try
                    {
                        if (!item.IsTag(Ae2.AE2_DRIVE_TAG))
                        {
                            continue;
                        }

                        // Index 2: old 5x2 cell grid. Index 3: old battery position, now a hidden 1x1
                        // grid, so a save written before the battery was removed still decodes: its
                        // battery lands in the 1x1 grid and is evicted below instead of failing.
                        MigrateCompatGrid(item, LegacyGridWidth, LegacyGridHeight, log, ref migrated);
                        MigrateCompatGrid(item, CompatGridWidth, CompatGridHeight, log, ref migrated);
                    }
                    catch (Exception ex)
                    {
                        log?.Warning("Drive slot migration skipped one drive (" + ex.GetType().Name + ")");
                    }
                }
            }
            catch (Exception ex)
            {
                log?.Warning("Drive slot migration scan failed (" + ex.GetType().Name + ")");
            }

            if (migrated > 0)
            {
                log?.Log("Migrated " + migrated.ToString(CultureInfo.InvariantCulture) +
                    " drive cell(s) from the legacy compatibility grids into independent slots");
            }

            return migrated;
        }

        /// <summary>
        /// Moves every cell out of one hidden grid and evicts every non-cell item. `migrated` counts
        /// successfully placed cells across the whole load pass.
        /// </summary>
        private static void MigrateCompatGrid(GameItem drive, int width, int height, ModLog log, ref int migrated)
        {
            if (!TryGetCompatGrid(drive, width, height, out GameGridInventory grid))
            {
                return;
            }

            List<GameItem> children;
            try
            {
                children = grid.childItems; // fresh list, safe to copy
            }
            catch (Exception)
            {
                return;
            }

            if (children == null || children.Count == 0)
            {
                return;
            }

            foreach (GameItem child in new List<GameItem>(children))
            {
                if (child == null)
                {
                    continue;
                }

                if (!IsCellItem(child))
                {
                    // A battery from the removed slot (or anything else an old save put here). It is
                    // not a storage cell, so it must not stay inside the drive graph.
                    EvictObsoleteItem(grid, child, width, height, log);
                    continue;
                }

                if (TryInstallCell(drive, child))
                {
                    migrated++;
                }
                else
                {
                    log?.Warning("Drive slot migration could not place cell '" +
                        (child.identifier ?? "?") + "' in drive #" +
                        drive.uniqueId.ToString(CultureInfo.InvariantCulture) +
                        "; it remains in the hidden " + width.ToString(CultureInfo.InvariantCulture) +
                        "x" + height.ToString(CultureInfo.InvariantCulture) + " compatibility grid");
                }
            }
        }

        /// <summary>
        /// Moves a non-cell item (normally the removed battery) to the shop player inventory.
        /// ModHelper.MoveItemToInventory (231351) delegates to GraphUtils.TryAcceptAll on
        /// EmporiumEntry.Instance.invElement, so it can fail when the inventory is full.
        /// </summary>
        private static void EvictObsoleteItem(
            GameGridInventory source, GameItem item, int width, int height, ModLog log)
        {
            bool moved = false;

            try
            {
                if (EmporiumEntry.Instance != null)
                {
                    ModHelper.MoveItemToInventory(item);
                    moved = !ReferenceEquals(item.parentInventory, source);
                }
            }
            catch (Exception)
            {
                moved = false;
            }

            string description = "'" + (item.identifier ?? "?") + "' (uniqueId " +
                item.uniqueId.ToString(CultureInfo.InvariantCulture) + ")";

            if (moved)
            {
                log?.Log("Drive migration moved obsolete non-cell item " + description +
                    " out of the hidden " + width.ToString(CultureInfo.InvariantCulture) + "x" +
                    height.ToString(CultureInfo.InvariantCulture) + " compatibility grid");
            }
            else
            {
                log?.Warning("Drive migration could not move obsolete non-cell item " + description +
                    " out of the hidden " + width.ToString(CultureInfo.InvariantCulture) + "x" +
                    height.ToString(CultureInfo.InvariantCulture) +
                    " compatibility grid; it remains there and is ignored by the network");
            }
        }

        private static bool IsCellItem(GameItem item)
        {
            if (item == null)
            {
                return false;
            }

            try
            {
                return item.IsTag(Ae2.AE2_CELL_TAG);
            }
            catch (Exception)
            {
                // Destroyed mid-scan: treat as absent rather than letting one item abort the scan.
                return false;
            }
        }

        /// <summary>Reads every cell in the drive. A corrupt cell is skipped with a warning.</summary>
        public static List<CellInfo> ReadCells(GameItem drive)
        {
            List<CellInfo> result = new List<CellInfo>();
            foreach (GameItem cell in GetCellItems(drive))
            {
                try
                {
                    if (!CellStore.TryDescribe(cell, out string kind, out CellTier tier))
                    {
                        CellStore.Log?.Warning("Drive cell '" + (cell.identifier ?? "?") +
                            "' has no recognizable cell kind/tier; it is skipped");
                        continue;
                    }

                    result.Add(new CellInfo
                    {
                        Item = cell,
                        Tier = tier,
                        IsFluid = kind == CellStore.KIND_FLUID,
                        Data = CellStore.Read(cell),
                    });
                }
                catch (Exception ex)
                {
                    CellStore.Log?.Warning("Drive cell became unreadable during the scan (" +
                        ex.GetType().Name + "); it is skipped");
                }
            }

            return result;
        }

        // summary / tooltip

        /// <summary>Numbers for the tooltip and the network view; never includes AE2_CELL_DATA.</summary>
        public static DriveSummary Summarize(GameItem drive)
        {
            DriveSummary summary = new DriveSummary();
            if (drive == null)
            {
                return summary;
            }

            summary.Priority = ReadPriority(drive);
            summary.Valid = IsValid(drive);

            foreach (CellInfo cell in ReadCells(drive))
            {
                summary.CellCount++;
                if (cell.IsFluid)
                {
                    summary.FluidUsedUL += CellStore.UsedFluidUL(cell.Data);
                    summary.FluidCapacityUL += CellTiers.FluidCapacityUL(cell.Tier);
                    summary.FluidTypeCount += CellStore.FluidTypeCount(cell.Data);
                }
                else
                {
                    summary.UsedUnits += CellStore.UsedUnits(cell.Data);
                    summary.CapacityUnits += CellTiers.CapacityUnits(cell.Tier);
                    summary.TypeCount += CellStore.TypeCount(cell.Data);
                }
            }

            return summary;
        }

        /// <summary>
        /// Appends the drive tooltip lines: cell count, item capacity/used, item types, fluid totals,
        /// priority and validity. Counts only - the AE2_CELL_DATA payload is never rendered.
        /// </summary>
        public static void AppendTooltip(RichTextBuilder builder, GameItem drive)
        {
            if (builder == null || drive == null)
            {
                return;
            }

            DriveSummary summary = Summarize(drive);
            builder.AddLine(L(Ae2.UI_DRIVE_TOOLTIP_CELLS_KEY, summary.CellCount, CellSlotCount));
            builder.AddLine(L(Ae2.UI_DRIVE_TOOLTIP_CAPACITY_KEY,
                Number(summary.UsedUnits), Number(summary.CapacityUnits)));
            builder.AddLine(L(Ae2.UI_DRIVE_TOOLTIP_TYPES_KEY, summary.TypeCount));

            if (summary.FluidCapacityUL > 0L)
            {
                // Bulk fluid is stored in µL and shown in mL .
                builder.AddLine(L(Ae2.UI_DRIVE_TOOLTIP_FLUID_KEY,
                    Number(summary.FluidUsedUL / 1000L), Number(summary.FluidCapacityUL / 1000L)));
            }

            builder.AddLine(L(Ae2.UI_DRIVE_TOOLTIP_PRIORITY_KEY, summary.Priority));
            builder.AddLine(L(Ae2.UI_DRIVE_TOOLTIP_STATUS_KEY,
                L(summary.Valid ? Ae2.UI_DRIVE_STATUS_VALID_KEY : Ae2.UI_DRIVE_STATUS_INVALID_KEY)));
        }

        // helpers

        private static string Number(long value)
        {
            return value.ToString("N0", CultureInfo.InvariantCulture);
        }

        private static string L(string key, params object[] args)
        {
            // localization is loaded before the item-directory hook runs.
            return ModHelper.GetLocalized(Ae2.MOD_ID, key, args);
        }
    }
}
