// the crafting unit .
//
// The unit is an ORDINARY 2x2 item, not a MACHINE and not a CONTAINER_TAG item. Its only inventory is
// one real GameSlotInventory inside a native PixelWindow. That slot accepts exactly the universal
// storage components (component_1k .. component_256k). The item art follows the installed tier:
// empty -> ae2_crafting_unit (unit frame + unit_base inner cube)
// component 1k..256k -> ae2_crafting_unit_<tier> (tier storage + tier storage_light composite)
// The component is never consumed: it stays in the slot and can be pulled back out by the player.
//
// Why a custom slot subclass: graph discovery must distinguish the component slot from any future
// inventory in the same window without relying on element coordinates. Saves never encode the
// inventory class name, so this is safe (same technique as Drive.CellSlotInventory).
//
// Art compositing note (docs/ASSET_CREDITS.md): every AE2 crafting-block base texture is fully
// opaque. `unit.png` and `unit_base.png` therefore cannot be alpha-stacked for the empty unit; the
// 10x10 inner cube from unit_base is pasted into the opaque unit frame instead. The tier storage
// textures and accelerator.png are composited normally with their _light overlays, whose alpha
// channel makes the lit pixels visible.
//
using System;
using System.Globalization;
using AE2DeepSpace.Core;

namespace AE2DeepSpace.Items
{
    /// <summary>The single storage-component slot inside a crafting unit.</summary>
    public sealed class CraftingComponentSlot : GameSlotInventory
    {
    }

    public static class CraftingUnit
    {
        private const string SpriteStem = "ae2_crafting_unit";

        // Base-game cell silhouette for the empty slot ghost. RenderHandler.LoadFromAtlas only reads
        // Resources.LoadAll, so this must remain a base-game atlas (Drive uses the same sprite).
        private const string GhostAtlas = "Items/itematlas";
        private const string GhostSprite = "exotic_matter_cell";

        /// <summary>
        /// Builds the unit's content window: one component slot and a live status line. Called during
        /// main-menu item-directory init, so it must not touch PlayerStore or any loaded-save state.
        /// Idempotent for a unit that already has a window.
        /// </summary>
        public static void AttachContentWindow(GameItem unit)
        {
            if (unit == null)
            {
                return;
            }

            if (unit.contentWindow != null)
            {
                ApplyArt(unit);
                return;
            }

            // Native content-window primitives, same path as the drive/controller/provider windows:
            // PixelWindow -> GridPixelElement -> labelled inventory. TagElement is not a
            // GraphNodeStorage, so the save graph order is PixelWindow 0, GridPixelElement 1,
            // CraftingComponentSlot 2 (SaveManager.EncodeNode, 227389-227452).
            PixelWindow window = new PixelWindow(true);
            GridPixelElement layout = new GridPixelElement(2, 2, isCentered: true);

            CraftingComponentSlot slot = new CraftingComponentSlot();

            // The only gate that runs when the player drags an item into the slot. Components are the
            // only accepted items; the component itself is never consumed.
            slot.mayInventoryAddItemFunc = (item, _) =>
                item != null && GeneralHelper.IsItemOwned(item) && item.IsTag(Ae2.AE2_COMPONENT_TAG);
            slot.SetBackgroundFadeSprite(GhostAtlas, GhostSprite);

            TagElement header = new TagElement().SetText(L(Ae2.UI_CRAFTING_UNIT_WINDOW_HEADER_KEY));
            TagElement slotLabel = new TagElement().SetText(L(Ae2.UI_CRAFTING_UNIT_SLOT_LABEL_KEY));
            TagElement status = new TagElement().SetText(StatusLine(unit));

            layout.Attach(header, 0, 0, minimumWidth: 20, minimumHeight: 20);
            layout.Attach(slotLabel, 1, 0, minimumWidth: 20, minimumHeight: 20);
            layout.Attach(slot, 0, 1, minimumWidth: 20, minimumHeight: 20);
            layout.Attach(status, 1, 1, minimumWidth: 20, minimumHeight: 20);
            window.Attach(layout);

            // binds the window to the item and calls window.AddParent(item).
            unit.SetContentWindow(window);

            // The closure is owned by the item's own graph (never a static), so it cannot keep a
            // GameItem alive across scenes. The END callbacks run after the slot's child changed, so
            // GetInstalledComponent/TryGetInstalledTier already see the final state.
            slot.onSlotAddItemEndFunc += (item, inventory, marker) => OnComponentChanged(unit, status);
            slot.onSlotRemoveItemEndFunc += (item, inventory, marker) => OnComponentChanged(unit, status);

            // A factory-fresh unit is empty; loaded units are repaired by RefreshAll on load.
            ApplyArt(unit);
        }

        /// <summary>
        /// Finds the component slot in a unit's content window. Returns null when the unit has no
        /// window (e.g. a malformed item) or the graph traversal fails.
        /// </summary>
        public static CraftingComponentSlot GetContentSlot(GameItem unit)
        {
            if (unit == null || unit.contentWindow == null)
            {
                return null;
            }

            try
            {
                System.Collections.Generic.List<GameInventory> found =
                    GraphUtils.FindAllChildrenType<GameInventory>(
                        unit, inventory => inventory is CraftingComponentSlot);
                if (found == null)
                {
                    return null;
                }

                for (int i = 0; i < found.Count; i++)
                {
                    if (found[i] is CraftingComponentSlot slot)
                    {
                        return slot;
                    }
                }
            }
            catch (Exception)
            {
                // A destroyed node aborts the traversal; the slot is simply unavailable.
            }

            return null;
        }

        /// <summary>The installed component, or null when the slot is empty or holds a non-component.</summary>
        public static GameItem GetInstalledComponent(GameItem unit)
        {
            CraftingComponentSlot slot = GetContentSlot(unit);
            if (slot == null)
            {
                return null;
            }

            try
            {
                GameItem child = slot.childItem;
                return child != null && child.IsTag(Ae2.AE2_COMPONENT_TAG) ? child : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>True when a universal component with a recognized tier is installed.</summary>
        public static bool TryGetInstalledTier(GameItem unit, out CellTier tier)
        {
            tier = CellTier.None;
            GameItem component = GetInstalledComponent(unit);
            if (component == null)
            {
                return false;
            }

            try
            {
                return CellTiers.TryComponentTier(component.identifier, out tier);
            }
            catch (Exception)
            {
                tier = CellTier.None;
                return false;
            }
        }

        /// <summary>
        /// Installs an unparented component through the normal slot path (predicate + callbacks).
        /// Used by tests; the player installs components by drag-and-drop.
        /// </summary>
        public static bool TryInstallComponent(GameItem unit, GameItem component)
        {
            if (unit == null || component == null)
            {
                return false;
            }

            CraftingComponentSlot slot = GetContentSlot(unit);
            if (slot == null)
            {
                return false;
            }

            return GraphUtils.TryAcceptAll(slot, component) == 0 &&
                ReferenceEquals(slot.childItem, component);
        }

        /// <summary>Re-installs an already-unparented component (disassembly rollback path).</summary>
        public static bool TryRestoreComponent(GameItem unit, GameItem component)
        {
            return TryInstallComponent(unit, component);
        }

        /// <summary>Sprite key for a tier, including the empty-unit key for CellTier.None.</summary>
        public static string SpriteKey(CellTier tier)
        {
            return tier == CellTier.None
                ? SpriteStem
                : SpriteStem + "_" + CellTiers.Label(tier);
        }

        /// <summary>
        /// Reapplies the tier art after a load. The game persists the sprite path, but a unit that was
        /// saved by an older build (or decoded before its component) is repaired here. One scan per
        /// load, never a poll.
        /// </summary>
        public static int RefreshAll(ModLog log)
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                return 0;
            }

            int refreshed = 0;
            try
            {
                foreach (GameItem item in PlayerStore.Instance.FindAllItem())
                {
                    if (item == null || !item.IsTag(Ae2.AE2_CRAFTING_UNIT_TAG))
                    {
                        continue;
                    }

                    if (ApplyArt(item))
                    {
                        refreshed++;
                    }
                }
            }
            catch (Exception ex)
            {
                log?.Warning("Crafting-unit art refresh failed (" + ex.GetType().Name + ")");
            }

            return refreshed;
        }

        /// <summary>
        /// Applies the sprite that matches the installed component. Returns true when the sprite
        /// changed. Uses SetSpriteQuick (199163) so the inventory background updates immediately.
        /// </summary>
        public static bool ApplyArt(GameItem unit)
        {
            if (unit == null)
            {
                return false;
            }

            CellTier tier;
            TryGetInstalledTier(unit, out tier);
            string key = SpriteKey(tier);

            try
            {
                if (unit.useSpriteFromMod &&
                    string.Equals(unit.spriteAtlasPath, Ae2.MOD_ID, StringComparison.Ordinal) &&
                    string.Equals(unit.spritePath, key, StringComparison.Ordinal))
                {
                    return false;
                }

                unit.useSpriteFromMod = true;
                unit.SetSpriteQuick(Ae2.MOD_ID, key);
                return true;
            }
            catch (Exception)
            {
                // A destroyed item cannot be restyled; the next load/scan repairs it.
                return false;
            }
        }

        /// <summary>
        /// Tooltip lines. Counts/names only; no payload tag is ever rendered. The crafting-unit hint is
        /// appended by ModEntry because only that caller knows whether the screwdriver is held.
        /// </summary>
        public static void AppendTooltip(RichTextBuilder builder, GameItem item)
        {
            if (builder == null || item == null)
            {
                return;
            }

            if (item.IsTag(Ae2.AE2_ACCELERATOR_TAG))
            {
                builder.AddLine(L(Ae2.UI_ACCELERATOR_TOOLTIP_KEY));
                return;
            }

            if (!item.IsTag(Ae2.AE2_CRAFTING_UNIT_TAG))
            {
                return;
            }

            CellTier tier;
            if (TryGetInstalledTier(item, out tier))
            {
                builder.AddLine(L(Ae2.UI_CRAFTING_UNIT_TOOLTIP_COMPONENT_KEY,
                    SafeName(GetInstalledComponent(item))));
                builder.AddLine(L(Ae2.UI_CRAFTING_UNIT_TOOLTIP_CAPACITY_KEY,
                    CellTiers.CapacityUnits(tier).ToString("N0", CultureInfo.InvariantCulture)));
            }
            else
            {
                builder.AddLine(L(Ae2.UI_CRAFTING_UNIT_TOOLTIP_EMPTY_KEY));
            }
        }

        // callbacks / labels

        private static void OnComponentChanged(GameItem unit, TagElement status)
        {
            if (unit == null)
            {
                return;
            }

            // any component change may invalidate a running job. The CPU id is
            // unchanged by a component swap (membership did not change), so cancellation still targets
            // the right machine. 's stub only reports; cancels/refunds there.
            int cpuId = CraftingCpu.FindCpuIdForItem(unit);
            CraftingJobs.CancelForCpu(cpuId, CraftingJobs.REASON_COMPONENT_CHANGED);
            CraftingCpu.Invalidate();

            ApplyArt(unit);
            if (status != null)
            {
                status.SetText(StatusLine(unit));
            }
        }

        private static string StatusLine(GameItem unit)
        {
            CellTier tier;
            if (TryGetInstalledTier(unit, out tier))
            {
                return L(Ae2.UI_CRAFTING_UNIT_STATUS_FORMAT_KEY,
                    SafeName(GetInstalledComponent(unit)),
                    CellTiers.CapacityUnits(tier).ToString("N0", CultureInfo.InvariantCulture));
            }

            return L(Ae2.UI_CRAFTING_UNIT_STATUS_EMPTY_KEY);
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
                try
                {
                    return item.identifier ?? "?";
                }
                catch (Exception)
                {
                    return "?";
                }
            }
        }

        private static string L(string key, params object[] args)
        {
            // localization is loaded before the item-directory hook runs.
            return ModHelper.GetLocalized(Ae2.MOD_ID, key, args);
        }
    }
}
