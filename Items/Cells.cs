// real behavior for the 10 storage cells .
//
// * Creation/refresh keeps AE2_CELL_KIND ("item"|"fluid") and AE2_CELL_TIER ("1k".."256k") in sync.
// * Activation opens a READ-ONLY CustomUI window: kind/tier, used/capacity, type count, and the
// first 20 variants. Items show name x count; fluids show liquid display name + mL.
// * The tooltip adds capacity/type lines. AE2_CELL_DATA itself is never rendered: CellStore.Summarize
// returns counts only, and TagFormat.IsPayloadTag already masks the raw tag in the generic block.
//
using System;
using System.Collections.Generic;
using System.Globalization;
using AE2DeepSpace.Core;

namespace AE2DeepSpace.Items
{
    public static class Cells
    {
        private const int MaxListedVariants = 20;
        private const float WindowWidth = 480f;
        private const float WindowHeight = 520f;
        private const float ListHeight = 360f;

        /// <summary>
        /// Ensures the redundant human-readable tags exist and match the item's identifier. Idempotent;
        /// also repairs cells created before .
        /// </summary>
        public static void EnsureCellTags(GameItem cell)
        {
            if (cell == null || !CellStore.TryDescribe(cell, out string kind, out CellTier tier))
            {
                return;
            }

            if (string.IsNullOrEmpty(kind) || tier == CellTier.None)
            {
                return;
            }

            // writes `state` and refreshes modifiedState.
            cell.ModifyTag(Ae2.AE2_CELL_KIND, tag => tag.Enable().SetString(kind));
            cell.ModifyTag(Ae2.AE2_CELL_TIER, tag => tag.Enable().SetString(CellTiers.Label(tier)));
        }

        /// <summary>
        /// Opens the read-only cell contents window. Title is the localized item name
        /// (GetDisplayName(true) prefers the custom name, ).
        /// </summary>
        public static void OpenWindow(GameItem cell)
        {
            // CustomUIManager.Instance is unavailable outside a loaded scene.
            if (cell == null || CustomUIManager.Instance == null)
            {
                return;
            }

            EnsureCellTags(cell);

            CellData data = CellStore.Read(cell);
            CellSummary summary = CellStore.Summarize(data);
            string windowId = Ae2.MOD_ID + ".cell." + cell.identifier;

            // and D.3 / 150802: Window(...) returns a builder; Show
            // returns the CustomUIWindow handle (not the builder).
            CustomUIBuilder builder = CustomUIManager.Window(windowId, cell.GetDisplayName(true),
                    CustomUIManager.LAYER_OVERLAY)
                .SetSize(WindowWidth, WindowHeight)
                .Center()
                .AddHeader(L(Ae2.UI_CELL_WINDOW_HEADER_KEY))
                .AddLabel(L(Ae2.UI_CELL_WINDOW_KIND_KEY, KindName(summary.Kind), summary.TierLabel))
                .AddLabel(UsedLine(summary))
                .AddLabel(L(Ae2.UI_CELL_WINDOW_TYPES_KEY, summary.TypeCount, summary.MaxTypes));

            if (summary.UnsupportedVersion)
            {
                builder.AddWarning(L(Ae2.UI_CELL_UNSUPPORTED_VERSION_KEY));
            }

            // every cell visibly contains a stuck storage component. The identifier comes
            // from the cell's own kind + tier (CellTiers.ComponentIdentifier is the single source of
            // truth shared with CellDisassembly), and the icon uses the mod texture key directly
            // (AddImage(string) resolves "modId:key" through GetSprite).
            AppendStuckComponent(builder, cell, summary);

            builder.AddLabel(L(Ae2.UI_CELL_WINDOW_VARIANTS_KEY));

            // BeginScroll is the only validated scroll API (there is no AddScroll).
            builder.BeginScroll(ListHeight);
            AppendContents(builder, data, summary);
            builder.End();

            builder.AddButton(L(Ae2.UI_CELL_WINDOW_CLOSE_KEY),
                () => CustomUIManager.Instance.CloseWindow(windowId)).Show();
        }

        /// <summary>Appends the capacity/type lines to a tooltip. Never renders AE2_CELL_DATA.</summary>
        public static void AppendTooltip(RichTextBuilder builder, GameItem cell)
        {
            if (builder == null || cell == null)
            {
                return;
            }

            CellSummary summary = CellStore.Summarize(CellStore.Read(cell));
            builder.AddLine(L(Ae2.UI_CELL_TOOLTIP_KIND_KEY, KindName(summary.Kind), summary.TierLabel));

            if (summary.IsFluid)
            {
                builder.AddLine(L(Ae2.UI_CELL_TOOLTIP_FLUID_CAPACITY_KEY,
                    Number(summary.FluidUsedUL / 1000L), Number(summary.FluidCapacityUL / 1000L)));
                builder.AddLine(L(Ae2.UI_CELL_TOOLTIP_FLUIDS_KEY, summary.TypeCount, summary.MaxTypes));
            }
            else
            {
                builder.AddLine(L(Ae2.UI_CELL_TOOLTIP_CAPACITY_KEY,
                    Number(summary.ItemUsed), Number(summary.ItemCapacity)));
                builder.AddLine(L(Ae2.UI_CELL_TOOLTIP_TYPES_KEY, summary.TypeCount, summary.MaxTypes));
            }

            if (summary.UnsupportedVersion)
            {
                builder.AddLine(L(Ae2.UI_CELL_UNSUPPORTED_VERSION_KEY));
            }
        }

        /// <summary>
        /// Draws the stuck storage component above the contents: icon, localized name + tier label, and
        /// the "stuck - use a screwdriver" line. The component identity is derived from the cell itself.
        /// </summary>
        private static void AppendStuckComponent(CustomUIBuilder builder, GameItem cell, CellSummary summary)
        {
            if (!CellStore.TryDescribe(cell, out _, out CellTier tier) || tier == CellTier.None)
            {
                return;
            }

            // Components are universal: the tier alone identifies the shared component (CellTiers).
            string componentId = CellTiers.ComponentIdentifier(tier);
            if (string.IsNullOrEmpty(componentId))
            {
                return;
            }

            string componentName = L(Ae2.ItemNameKey(componentId));
            string spriteKey = ComponentSpriteKey(tier);

            builder.AddSeparator();
            builder.BeginRow();
            if (!string.IsNullOrEmpty(spriteKey))
            {
                // D.1 / 146424 AddImage(Sprite,...) and 146438 AddImage(string,...); the string overload
                // resolves the "modId:key" form through CustomUIManager.GetSprite (151194).
                builder.AddImage(Ae2.MOD_ID + ":" + spriteKey, 32f, 32f);
            }

            builder.BeginColumn();
            builder.AddLabel(L(Ae2.UI_CELL_COMPONENT_NAME_KEY, componentName, summary.TierLabel));
            builder.AddLabel(L(Ae2.UI_CELL_COMPONENT_STUCK_KEY));
            builder.End();
            builder.End();
            builder.AddSeparator();
        }

        /// <summary>
        /// Mod texture key for a component icon ("ae2_component_1k".."256k"); both cell kinds share the
        /// component art (Textures/Items/ae2_component_&lt;tier&gt;.png, docs/ASSET_CREDITS.md).
        /// </summary>
        public static string ComponentSpriteKey(CellTier tier)
        {
            string label = CellTiers.Label(tier);
            return label == "none" ? null : "ae2_component_" + label;
        }

        private static void AppendContents(CustomUIBuilder builder, CellData data, CellSummary summary)
        {
            int available = 0;
            if (summary.IsFluid)
            {
                foreach (FluidEntry entry in data.fluids)
                {
                    if (entry == null || string.IsNullOrEmpty(entry.liquidId) || entry.amountUL <= 0L)
                    {
                        continue;
                    }

                    if (available < MaxListedVariants)
                    {
                        // Bulk fluid is stored in µL and displayed in mL .
                        builder.AddLabel(L(Ae2.UI_CELL_FLUID_LINE_KEY,
                            LiquidName(entry.liquidId), Number(entry.amountUL / 1000L)));
                    }

                    available++;
                }
            }
            else
            {
                foreach (CellEntry entry in data.items)
                {
                    if (entry == null || string.IsNullOrEmpty(entry.id) || entry.count <= 0)
                    {
                        continue;
                    }

                    if (available < MaxListedVariants)
                    {
                        builder.AddLabel(L(Ae2.UI_CELL_VARIANT_LINE_KEY, ItemName(entry), Number(entry.count)));
                    }

                    available++;
                }
            }

            if (available == 0)
            {
                builder.AddLabel(L(Ae2.UI_CELL_WINDOW_EMPTY_KEY));
            }
            else if (available > MaxListedVariants)
            {
                builder.AddLabel(L(Ae2.UI_CELL_WINDOW_MORE_KEY, available - MaxListedVariants));
            }
        }

        private static string UsedLine(CellSummary summary)
        {
            return summary.IsFluid
                ? L(Ae2.UI_CELL_WINDOW_USED_FLUID_KEY,
                    Number(summary.FluidUsedUL / 1000L), Number(summary.FluidCapacityUL / 1000L))
                : L(Ae2.UI_CELL_WINDOW_USED_KEY, Number(summary.ItemUsed), Number(summary.ItemCapacity));
        }

        private static string KindName(string kind)
        {
            return kind == CellStore.KIND_FLUID
                ? L(Ae2.UI_CELL_KIND_FLUID_KEY)
                : L(Ae2.UI_CELL_KIND_ITEM_KEY);
        }

        private static string ItemName(CellEntry entry)
        {
            if (entry?.snap != null && !string.IsNullOrEmpty(entry.snap.name))
            {
                return entry.snap.name;
            }

            string id = entry != null && !string.IsNullOrEmpty(entry.id) ? entry.id : "?";
            return L(Ae2.UI_CELL_ITEM_UNKNOWN_KEY, id);
        }

        private static string LiquidName(string liquidId)
        {
            Liquid liquid = CellStore.FindLiquid(liquidId);
            if (liquid != null && !string.IsNullOrEmpty(liquid.displayName))
            {
                // Liquid.displayName is the localized display name (140478, initialized 140604+).
                return liquid.displayName;
            }

            return L(Ae2.UI_CELL_LIQUID_UNKNOWN_KEY, string.IsNullOrEmpty(liquidId) ? "?" : liquidId);
        }

        private static string Number(long value)
        {
            return value.ToString("N0", CultureInfo.InvariantCulture);
        }

        private static string L(string key, params object[] args)
        {
            // localization is loaded before any hook runs.
            return ModHelper.GetLocalized(Ae2.MOD_ID, key, args);
        }
    }
}
