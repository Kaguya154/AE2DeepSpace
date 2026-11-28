using System;
using System.Collections.Generic;
using AE2DeepSpace.Core;

namespace AE2DeepSpace.Items
{
    /// <summary>
    /// Builds and registers all 27 items. Item creation runs in the main menu during
    /// item-directory init, so it must not touch PlayerStore or any loaded-save state.
    /// </summary>
    public static class ItemFactory
    {
        // Base-game atlases used for placeholder art until .
        private const string AtlasTools = "Items/items_tool";

        // Placeholder window size . Taller than the old 320f because the summary
        // may print up to TagSummaryMaxLines tag lines plus the overflow line.
        private const float PlaceholderWindowWidth = 460f;
        private const float PlaceholderWindowHeight = 420f;
        private const int TagSummaryMaxLines = 8;

        // One metadata entry per item. CreatePart derives identifier, localization keys, role tag,
        // art, unit value, and machine flags from this entry, so nothing is repeated per item
        // This table is the single source of registration order.
        private static readonly ItemDef[] Registry =
        {
            // storage_bay: a rack that holds storage blocks.
            // real 32x32 AE2 drive_front art (2x NEAREST) and a filled 2x2 footprint.
            new ItemDef(Ae2.DRIVE, ItemKind.Drive, CellTier.None, Ae2.AE2_DRIVE_TAG,
                isMachine: true, Ae2.MOD_ID, "ae2_drive", 5000L, fromMod: true,
                shapeWidth: 2, shapeHeight: 2),

            // the ME Controller is a native content-window machine. Its 48
            // interpolated powered frames (ae2_controller_p00..p47, one shared 0.12 s ticker) are
            // swapped by Items/Controller.cs; the item is created on ae2_controller_off.
            new ItemDef(Ae2.CONTROLLER, ItemKind.Controller, CellTier.None, Ae2.AE2_CONTROLLER_TAG,
                isMachine: true, Ae2.MOD_ID, "ae2_controller_off", 6000L, fromMod: true,
                shapeWidth: 2, shapeHeight: 2),

            // Storage cells: 16x16 AE2 art copied into Textures/Items/ (see docs/ASSET_CREDITS.md).
            // fromMod: true -> SetSpriteAndShapeFromMod, whose derived shape is already 1x1 at
            // UISettings.gridSize == 16; the explicit 1x1 fill stays as a guarantee.
            new ItemDef(Ae2.CELL_ITEM_1K, ItemKind.ItemCell, CellTier.K1, Ae2.AE2_CELL_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_cell_item_1k", 800L, fromMod: true),
            new ItemDef(Ae2.CELL_ITEM_4K, ItemKind.ItemCell, CellTier.K4, Ae2.AE2_CELL_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_cell_item_4k", 2400L, fromMod: true),
            new ItemDef(Ae2.CELL_ITEM_16K, ItemKind.ItemCell, CellTier.K16, Ae2.AE2_CELL_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_cell_item_16k", 7000L, fromMod: true),
            new ItemDef(Ae2.CELL_ITEM_64K, ItemKind.ItemCell, CellTier.K64, Ae2.AE2_CELL_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_cell_item_64k", 24000L, fromMod: true),
            new ItemDef(Ae2.CELL_ITEM_256K, ItemKind.ItemCell, CellTier.K256, Ae2.AE2_CELL_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_cell_item_256k", 90000L, fromMod: true),

            new ItemDef(Ae2.CELL_FLUID_1K, ItemKind.FluidCell, CellTier.K1, Ae2.AE2_CELL_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_cell_fluid_1k", 1200L, fromMod: true),
            new ItemDef(Ae2.CELL_FLUID_4K, ItemKind.FluidCell, CellTier.K4, Ae2.AE2_CELL_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_cell_fluid_4k", 3600L, fromMod: true),
            new ItemDef(Ae2.CELL_FLUID_16K, ItemKind.FluidCell, CellTier.K16, Ae2.AE2_CELL_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_cell_fluid_16k", 10500L, fromMod: true),
            new ItemDef(Ae2.CELL_FLUID_64K, ItemKind.FluidCell, CellTier.K64, Ae2.AE2_CELL_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_cell_fluid_64k", 36000L, fromMod: true),
            new ItemDef(Ae2.CELL_FLUID_256K, ItemKind.FluidCell, CellTier.K256, Ae2.AE2_CELL_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_cell_fluid_256k", 135000L, fromMod: true),

            // disassembly parts. Ordinary items: no MACHINE type and no CONTAINER_TAG, so the
            // base-game machine/container branches ignore them. The housing carries AE2_CELL_KIND; the
            // five components are UNIVERSAL (shared by item/fluid/future crafting cells) and carry only
            // AE2_CELL_TIER, written by CreatePart so a future assembly step can read them.
            new ItemDef(Ae2.CELL_ITEM_HOUSING, ItemKind.Housing, CellTier.None, Ae2.AE2_HOUSING_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_cell_housing_item", 300L, fromMod: true,
                cellKind: CellStore.KIND_ITEM),
            new ItemDef(Ae2.CELL_FLUID_HOUSING, ItemKind.Housing, CellTier.None, Ae2.AE2_HOUSING_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_cell_housing_fluid", 300L, fromMod: true,
                cellKind: CellStore.KIND_FLUID),

            new ItemDef(Ae2.COMPONENT_1K, ItemKind.Component, CellTier.K1, Ae2.AE2_COMPONENT_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_component_1k", 250L, fromMod: true),
            new ItemDef(Ae2.COMPONENT_4K, ItemKind.Component, CellTier.K4, Ae2.AE2_COMPONENT_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_component_4k", 900L, fromMod: true),
            new ItemDef(Ae2.COMPONENT_16K, ItemKind.Component, CellTier.K16, Ae2.AE2_COMPONENT_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_component_16k", 3000L, fromMod: true),
            new ItemDef(Ae2.COMPONENT_64K, ItemKind.Component, CellTier.K64, Ae2.AE2_COMPONENT_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_component_64k", 11000L, fromMod: true),
            new ItemDef(Ae2.COMPONENT_256K, ItemKind.Component, CellTier.K256, Ae2.AE2_COMPONENT_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_component_256k", 42000L, fromMod: true),

            // eng_module: engineering module.
            new ItemDef(Ae2.STORAGE_BUS, ItemKind.StorageBus, CellTier.None, Ae2.AE2_STORAGE_BUS_TAG,
                isMachine: false, AtlasTools, "eng_module", 1800L),
            // Bus overhaul: all 4 I/O buses use custom flat 16x32 pixel art and a 1x2 grid footprint.
            new ItemDef(Ae2.IMPORT_BUS, ItemKind.ImportBus, CellTier.None, Ae2.AE2_IMPORT_BUS_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_import_bus", 1600L, fromMod: true,
                shapeWidth: 1, shapeHeight: 2),
            new ItemDef(Ae2.EXPORT_BUS, ItemKind.ExportBus, CellTier.None, Ae2.AE2_EXPORT_BUS_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_export_bus", 1600L, fromMod: true,
                shapeWidth: 1, shapeHeight: 2),
            new ItemDef(Ae2.FLUID_IMPORT_BUS, ItemKind.FluidImportBus, CellTier.None, Ae2.AE2_FLUID_IMPORT_BUS_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_fluid_import_bus", 2000L, fromMod: true,
                shapeWidth: 1, shapeHeight: 2),
            new ItemDef(Ae2.FLUID_EXPORT_BUS, ItemKind.FluidExportBus, CellTier.None, Ae2.AE2_FLUID_EXPORT_BUS_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_fluid_export_bus", 2000L, fromMod: true,
                shapeWidth: 1, shapeHeight: 2),

            // toolbox_old: a box that holds patterns.
            // real 32x32 AE2 pattern_provider art (2x NEAREST) and a filled 2x2
            // footprint. The provider has no content window; later phases add pattern inventory.
            new ItemDef(Ae2.PATTERN_PROVIDER, ItemKind.PatternProvider, CellTier.None, Ae2.AE2_PROVIDER_TAG,
                isMachine: true, Ae2.MOD_ID, "ae2_provider", 4500L, fromMod: true,
                shapeWidth: 2, shapeHeight: 2),
            // postit: a blank note. real 16x16 AE2 blank-pattern art (patterns are 1x1, so
            // no 2x upscale); fromMod:true uses SetSpriteAndShapeFromMod. Activation opens the editor.
            new ItemDef(Ae2.BLANK_PATTERN, ItemKind.BlankPattern, CellTier.None, Ae2.AE2_PATTERN_TAG,
                isMachine: false, Ae2.MOD_ID, Ae2.PATTERN_SPRITE_BLANK, 60L, fromMod: true),
            // spectral_analyser: a screen-like device. Terminal stays non-machine: it opens a CustomUI
            // and has no content window, so MACHINE + CONTAINER_TAG would make the base-game
            // container/machine branches treat it as a machine .
            // real 32x32 AE2 terminal art (2x NEAREST from part/terminal_medium.png) and a
            // filled 2x2 footprint (16px game grid -> 2x2 item).
            new ItemDef(Ae2.TERMINAL, ItemKind.Terminal, CellTier.None, Ae2.AE2_TERMINAL_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_terminal", 9000L, fromMod: true,
                shapeWidth: 2, shapeHeight: 2),

            // the crafting CPU is a multiblock of ordinary items. A crafting
            // unit (2x2) holds one universal storage component in a real single slot; an accelerator
            // (2x2) contributes +1 parallel operation. Neither is MACHINE/CONTAINER_TAG, so the base
            // game's machine/container branches ignore them and they can live in any grid inventory.
            // Art: real AE2 crafting-block textures (see docs/ASSET_CREDITS.md), NEAREST 2x.
            new ItemDef(Ae2.CRAFTING_UNIT, ItemKind.CraftingUnit, CellTier.None, Ae2.AE2_CRAFTING_UNIT_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_crafting_unit", 12000L, fromMod: true,
                shapeWidth: 2, shapeHeight: 2),

            new ItemDef(Ae2.ACCELERATOR, ItemKind.Accelerator, CellTier.None, Ae2.AE2_ACCELERATOR_TAG,
                isMachine: false, Ae2.MOD_ID, "ae2_accelerator", 7000L, fromMod: true,
                shapeWidth: 2, shapeHeight: 2),
        };

        /// <summary>All 27 registered identifiers, in registration order.</summary>
        public static IReadOnlyList<string> Identifiers { get; }

        static ItemFactory()
        {
            string[] identifiers = new string[Registry.Length];
            for (int i = 0; i < Registry.Length; i++)
            {
                identifiers[i] = Registry[i].Identifier;
            }
            Identifiers = identifiers;
        }

        /// <summary>
        /// Registers every item and returns the number whose Directory&lt;T&gt;.Add succeeded
        /// Failed identifiers are named in a warning so a duplicate or
        /// invalid entry cannot disappear silently .
        /// </summary>
        public static int RegisterAll(ModItemDirectory directory, ModLog log)
        {
            int registered = 0;
            foreach (ItemDef def in Registry)
            {
                if (directory.Add(def.Identifier, def.Factory))
                {
                    registered++;
                }
                else
                {
                    log?.Warning("Failed to register AE2 item '" + def.Identifier + "'");
                }
            }
            return registered;
        }

        // shared construction

        // Every item uses a filled footprint; the default is 1x1 and the terminal override is 2x2
        // (ItemDef.ShapeWidth/ShapeHeight). This is intentional: it keeps the inventory footprint
        // predictable while the placeholder art is not 1x1. custom art may change the shapes.
        // and 199171.
        private static GameItem CreatePart(ItemDef def)
        {
            GameItem item = ItemDirectory.CreateEmptyItem(def.Identifier);
            item.name = ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.ItemNameKey(def.Identifier));
            item.shortDescription = ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.ItemDescriptionKey(def.Identifier));
            item.flavorText = ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.ItemFlavorKey(def.Identifier));
            item.unitValue = def.UnitValue;

            // Placeholder art from the base-game atlas; force a filled 1x1 footprint afterwards because
            // the chosen art is not 1x1. and 199171.
            //
            // The shape data is a byte mask: InventorySortHelper.CellCount (46698) and the inventory
            // grid only count cells where GetLocal != 0. `new GridShapeBuilder(1, 1)` allocates a
            // zeroed array, which is a 1x1 bounding box with NO occupied cell - the item then has no
            // footprint and auto-sort cannot place it. SetDataFill(1, 1, 1) writes the single filled
            // cell (GridShapeBuilder 193595).
            // Cells use real 16x16 art from mod assets (Textures/Items/): UISettings.gridSize is 16
            // (219432+7), so one texture pixel block = exactly one inventory cell and the derived shape
            // is 1x1. Every other part still uses a base-game placeholder until art.
            // SetSpriteAndShapeFromMod resolves the sprite at item-creation time (199225).
            if (def.FromMod)
            {
                item.SetSpriteAndShapeFromMod(Ae2.MOD_ID, def.Sprite);
            }
            else
            {
                item.SetSpriteAndShape(def.Atlas, def.Sprite);
            }
            item.SetShape(new GridShapeBuilder().SetDataFill(
                def.ShapeWidth > 0 ? def.ShapeWidth : 1,
                def.ShapeHeight > 0 ? def.ShapeHeight : 1,
                1));

            // EnableTag and 199534 ModifyTag (writes the authoritative state).
            item.EnableTag(Ae2.AE2_PART_TAG);
            item.EnableTag(def.RoleTag);
            item.ModifyTag(Ae2.AE2_VERSION, tag => tag.SetEnabled(true).SetString(Ae2.JSON_VERSION.ToString()));

            // the housing carries the redundant cell kind; the universal component carries
            // only the tier label. A future assembly step can pair them without parsing identifiers.
            if (!string.IsNullOrEmpty(def.CellKind))
            {
                item.ModifyTag(Ae2.AE2_CELL_KIND, tag => tag.Enable().SetString(def.CellKind));
            }

            if (def.Kind == ItemKind.Component && def.Tier != CellTier.None)
            {
                item.ModifyTag(Ae2.AE2_CELL_TIER,
                    tag => tag.Enable().SetString(CellTiers.Label(def.Tier)));
            }

            // All AE2 parts are protected from being sold or stolen .
            item.EnableTag(GeneralHelper.IMPORTANT_TAG);

            if (def.IsMachine)
            {
                // SetGameItemType; H / 35449 CONTAINER_TAG.
                item.SetGameItemType(TypeHelper.MACHINE);
                item.EnableTag(ContainerHelper.CONTAINER_TAG);
            }

            // the drive's real content window (10 cell slots + battery). It must exist before
            // activation is decided; the native content-window path opens it. D-02 forbids preset cells.
            if (def.Kind == ItemKind.Drive)
            {
                Drive.AttachContentWindow(item);
            }

            // the controller's content window (status label + battery slot). It must exist
            // before activation is decided; the native content-window path opens it.
            if (def.Kind == ItemKind.Controller)
            {
                Controller.AttachContentWindow(item);
            }

            // the pattern provider's content window (machine slot, nine pattern slots, status
            // labels, blocking toggle, hidden return buffer + AE2_PROVIDER_STATE). It must exist before
            // activation is decided; the native content-window path opens it.
            if (def.Kind == ItemKind.PatternProvider)
            {
                PatternProvider.AttachContentWindow(item);
            }

            // the crafting unit's content window (one component slot, status label). It must
            // exist before activation is decided; the native content-window path opens it.
            if (def.Kind == ItemKind.CraftingUnit)
            {
                CraftingUnit.AttachContentWindow(item);
            }

            // membership hooks keep CPU grouping/job cancellation event-driven. Both parts
            // call CraftingCpu.OnMemberJoined/OnMemberLeft when they enter/leave an inventory.
            if (def.Kind == ItemKind.CraftingUnit || def.Kind == ItemKind.Accelerator)
            {
                CraftingCpu.AttachMembershipHooks(item);
            }

            // every factory bus starts with the documented default config (target=parent,
            // read/write, all filter) so a newly created bus is always usable and never has a null
            // config. BusConfigCodec.Ensure is idempotent.
            if (def.Kind == ItemKind.StorageBus || def.Kind == ItemKind.ImportBus ||
                def.Kind == ItemKind.ExportBus || def.Kind == ItemKind.FluidImportBus ||
                def.Kind == ItemKind.FluidExportBus)
            {
                BusConfigCodec.Ensure(item);
            }

            if (def.Kind == ItemKind.StorageBus)
            {
                BusConfigure.Attach(item, BusKind.Storage);
            }
            else if (def.Kind == ItemKind.ImportBus)
            {
                BusConfigure.Attach(item, BusKind.Import);
            }
            else if (def.Kind == ItemKind.ExportBus)
            {
                BusConfigure.Attach(item, BusKind.Export);
            }
            else if (def.Kind == ItemKind.FluidImportBus)
            {
                BusConfigure.Attach(item, BusKind.FluidImport);
                AttachFluidBusTargeting(item, isImport: true);
            }
            else if (def.Kind == ItemKind.FluidExportBus)
            {
                BusConfigure.Attach(item, BusKind.FluidExport);
                AttachFluidBusTargeting(item, isImport: false);
            }

            // Activation . Storage cells open their real read-only
            // contents window ; every other part still explains that gameplay is pending.
            //
            // Both predicates are required: the UI gates activation on MayActivateSlotItem &&
            // CanActivateSlotItem (214958, 215450), and CanActivateSlotItem returns false when
            // neither the item's nor the inventory's can-predicate is set (199741-199762). Without
            // canActivateSlotItemFunc the window below is unreachable.
            item.mayActivateSlotItemFunc = (gameItem, inventory, slot) => GeneralHelper.IsItemOwned(gameItem);
            item.canActivateSlotItemFunc = (gameItem, inventory, slot) => GeneralHelper.IsItemOwned(gameItem);

            if (def.Kind == ItemKind.ItemCell || def.Kind == ItemKind.FluidCell)
            {
                Cells.EnsureCellTags(item);
                item.onActivateSlotItemFunc = (gameItem, inventory, slot) => Cells.OpenWindow(gameItem);
            }
            else if (def.Kind == ItemKind.Drive)
            {
                // deliberately NO onActivateSlotItemFunc. The drive is a native content-window
                // item, and the base game opens it without our help:
                // ItemMouseDoubleClickHandler.ClickAction
                // calls OpenContentAction (215683) whenever item.contentWindow is non-null. Installing
                // the placeholder here would open the wrong window instead.
            }
            else if (def.Kind == ItemKind.Controller)
            {
                // same native content-window path as the drive. No onActivateSlotItemFunc.
            }
            else if (def.Kind == ItemKind.PatternProvider)
            {
                // same native content-window path. No onActivateSlotItemFunc: the base game's
                // double-click opens the provider window because contentWindow is non-null.
            }
            else if (def.Kind == ItemKind.CraftingUnit)
            {
                // same native content-window path (one component slot). No activation
                // delegate; double-click opens the slot window because contentWindow is non-null.
            }
            else if (def.Kind == ItemKind.Terminal)
            {
                // the ME Terminal opens the CustomUI storage page .
                // Cells keep their read-only window above; only the terminal changes.
                item.onActivateSlotItemFunc = (gameItem, inventory, slot) => UI.TerminalWindow.Open();
            }
            else if (def.Kind == ItemKind.StorageBus)
            {
                // the bus replaces the placeholder for this item only.
                item.onActivateSlotItemFunc = (gameItem, inventory, slot) =>
                    UI.BusWindow.Open(gameItem, BusKind.Storage);
            }
            else if (def.Kind == ItemKind.ImportBus)
            {
                // Opening any I/O bus opens its 9-mark configuration UI (which also includes Run Now).
                item.onActivateSlotItemFunc = (gameItem, inventory, slot) =>
                    UI.BusWindow.Open(gameItem, BusKind.Import);
            }
            else if (def.Kind == ItemKind.ExportBus)
            {
                item.onActivateSlotItemFunc = (gameItem, inventory, slot) =>
                    UI.BusWindow.Open(gameItem, BusKind.Export);
            }
            else if (def.Kind == ItemKind.FluidImportBus)
            {
                item.onActivateSlotItemFunc = (gameItem, inventory, slot) =>
                    UI.BusWindow.Open(gameItem, BusKind.FluidImport);
            }
            else if (def.Kind == ItemKind.FluidExportBus)
            {
                item.onActivateSlotItemFunc = (gameItem, inventory, slot) =>
                    UI.BusWindow.Open(gameItem, BusKind.FluidExport);
            }
            else if (def.Kind == ItemKind.BlankPattern)
            {
                // blank -> editor, encoded/corrupt -> read-only preview (PatternItem.Activate).
                item.onActivateSlotItemFunc = (gameItem, inventory, slot) => PatternItem.Activate(gameItem);
                // the native 配置 entry opens the preview for encoded patterns. The
                // delegate is installed here so it survives save/load; CONFIGURE_TAG itself is only
                // enabled while the item actually carries pattern data (Template: outlet hopper
                // 40762-40773; MayConfigureSlotItem checks the tag AND a non-null delegate, 199688-199710).
                item.onConfigureSlotItemFunc = (gameItem, inventory, slot) => PatternItem.Configure(gameItem);
                // Loaded encoded patterns get the localized encoded name/description, encoded sprite
                // and Configure entry again (tags are persisted, but name/description can predate them).
                if (PatternDataCodec.Read(item).HasData)
                {
                    PatternItem.ApplyEncodedIdentity(item);
                }
            }
            else
            {
                item.onActivateSlotItemFunc = (gameItem, inventory, slot) => OpenPlaceholderWindow(gameItem);
            }

            return item;
        }

        private static void AttachFluidBusTargeting(GameItem bus, bool isImport)
        {
            if (bus == null)
            {
                return;
            }

            Func<GameItem, GameItem, bool> canTarget = (source, target) =>
                target != null &&
                !ReferenceEquals(source, target) &&
                target.IsTag(WaterHelper.LIQUID_CONTAINER_TAG) &&
                GeneralHelper.IsItemOwned(target) &&
                !target.IsTag(Ae2.AE2_PART_TAG);

            bus.mayThisTargetItemFunc += canTarget;
            bus.canThisTargetItemFunc += canTarget;
            bus.onThisTargetItemFunc += (source, target) =>
            {
                if (isImport)
                {
                    FluidImportBus.UseOnFluidContainer(source, target);
                }
                else
                {
                    FluidExportBus.UseOnFluidContainer(source, target);
                }
            };
        }

        private static void OpenPlaceholderWindow(GameItem item)
        {
            // Window, 150470 LAYER_OVERLAY, 150954 CloseWindow.
            if (CustomUIManager.Instance == null)
            {
                return;
            }

            string windowId = Ae2.MOD_ID + ".placeholder." + item.identifier;
            string title = ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.UI_NOT_IMPLEMENTED_TITLE_KEY);

            CustomUIManager.Window(windowId, title, CustomUIManager.LAYER_OVERLAY)
                .SetSize(PlaceholderWindowWidth, PlaceholderWindowHeight)
                .Center()
                .AddHeader(ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.UI_NOT_IMPLEMENTED_HEADER_KEY))
                .AddLabel(ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.UI_NOT_IMPLEMENTED_BODY_KEY, item.GetDisplayName(true)))
                .AddLabel(ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.UI_NOT_IMPLEMENTED_ID_KEY, item.identifier))
                .AddLabel(ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.UI_NOT_IMPLEMENTED_TAGS_KEY))
                .AddLabel(BuildTagSummary(item))
                .AddButton(ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.UI_NOT_IMPLEMENTED_CLOSE_KEY),
                    () => CustomUIManager.Instance.CloseWindow(windowId))
                .Show();
        }

        private static string BuildTagSummary(GameItem item)
        {
            // Shared with the tooltip so payload tags never print their JSON .
            string summary = TagFormat.Summary(item, TagSummaryMaxLines);
            return string.IsNullOrEmpty(summary)
                ? ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.UI_NOT_IMPLEMENTED_NO_TAGS_KEY)
                : summary;
        }

        /// <summary>
        /// Immutable registry metadata. The factory derives everything it needs from this entry, so an
        /// item's identifier, role tag, art, value, and flags are declared exactly once .
        /// </summary>
        private sealed class ItemDef
        {
            public readonly string Identifier;
            public readonly ItemKind Kind;
            public readonly CellTier Tier;
            public readonly string RoleTag;
            public readonly bool IsMachine;
            public readonly string Atlas;
            public readonly string Sprite;
            public readonly bool FromMod;
            public readonly long UnitValue;
            public readonly string CellKind;
            public readonly int ShapeWidth;
            public readonly int ShapeHeight;

            public ItemDef(
                string identifier,
                ItemKind kind,
                CellTier tier,
                string roleTag,
                bool isMachine,
                string atlas,
                string sprite,
                long unitValue,
                bool fromMod = false,
                string cellKind = null,
                int shapeWidth = 0,
                int shapeHeight = 0)
            {
                Identifier = identifier;
                Kind = kind;
                Tier = tier;
                RoleTag = roleTag;
                IsMachine = isMachine;
                Atlas = atlas;
                Sprite = sprite;
                FromMod = fromMod;
                UnitValue = unitValue;
                CellKind = cellKind;
                ShapeWidth = shapeWidth;
                ShapeHeight = shapeHeight;
            }

            public Func<GameItem> Factory => Create;

            public GameItem Create()
            {
                return CreatePart(this);
            }
        }
    }
}
