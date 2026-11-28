// blank/encoded pattern item behavior.
//
// Activation:
// * blank pattern -> PatternEditorWindow.OpenEditor (the terminal "样板" tab's 新建样板 button is
// the other entry point; both end in the same editor).
// * encoded/corrupt -> read-only preview.
//
// Tooltip:
// * compact summary (kind, primary output, input/output counts) normally;
// * while Shift is held, every input/output line with exact quantities (fluids in exact µL).
// Item tooltips are rebuilt every frame while hovering: OverlayHandler.OnEventUpdate calls
// TooltipListener.GetTooltip , which calls GetTooltipBasic and fires
// ModHook.OnCreateTooltipLate. Checking Shift inside AppendTooltip therefore refreshes the text
// the moment Shift is pressed/released, so no custom tooltip refresher is needed here.
// * corrupt payloads show the localized 样板损坏 line and never render the raw JSON.
//
// Sprite switching uses SetSpriteQuick (199163-199168), which calls ValidatePartialSprite and
// refreshes the visible item immediately. useSpriteFromMod is already true because ItemFactory
// created the item with SetSpriteAndShapeFromMod (199225-199235), so the shape stays the 1x1 shape
// set by the factory. A failed quick switch falls back to SetSprite (199155), which refreshes on the
// next sprite update instead of throwing.
//
// No static GameItem/GameInventory field exists here.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using AE2DeepSpace.Core;
using AE2DeepSpace.UI;

namespace AE2DeepSpace.Items
{
    public static class PatternItem
    {
        /// <summary>Activation handler installed by ItemFactory for the blank pattern item.</summary>
        public static void Activate(GameItem item)
        {
            if (item == null)
            {
                return;
            }

            int uniqueId = SafeUniqueId(item);
            PatternReadResult read = PatternDataCodec.Read(item);
            if (read.HasData || read.IsCorrupt)
            {
                PatternEditorWindow.OpenPreview(uniqueId);
            }
            else
            {
                PatternEditorWindow.OpenEditor(uniqueId);
            }
        }

        /// <summary>
        /// Native 配置 context-menu action (CONFIGURE_TAG + onConfigureSlotItemFunc, installed by
        /// ItemFactory for this item kind). The menu label stays the game's 配置: for an encoded or
        /// corrupt pattern it opens the preview/configuration window, where reset is one click; for a
        /// blank pattern it opens the terminal's 样板 page with this blank in the pattern slot.
        /// </summary>
        public static void Configure(GameItem item)
        {
            if (item == null)
            {
                return;
            }

            int uniqueId = SafeUniqueId(item);
            PatternReadResult read = PatternDataCodec.Read(item);
            if (read.HasData || read.IsCorrupt)
            {
                PatternEditorWindow.OpenPreview(uniqueId);
            }
            else
            {
                PatternEditorWindow.OpenEditor(uniqueId);
            }
        }

        /// <summary>
        /// Encoded identity: localized “编码样板” name/description, encoded sprite, and the native
        /// Configure entry. Cosmetic/state only; never renames the identifier or changes the shape.
        /// </summary>
        public static void ApplyEncodedIdentity(GameItem item)
        {
            if (item == null)
            {
                return;
            }

            try
            {
                item.name = L(Ae2.UI_PATTERN_ENCODED_NAME_KEY);
                item.shortDescription = L(Ae2.UI_PATTERN_ENCODED_DESC_KEY);
            }
            catch (Exception)
            {
                // Cosmetic text only.
            }

            ApplyEncodedSprite(item);
            SetConfigureEntry(item, true);
            RefreshItemPresentation(item);
        }

        /// <summary>Blank identity: original blank-pattern name/description, blank sprite, no Configure.</summary>
        public static void ApplyBlankIdentity(GameItem item)
        {
            if (item == null)
            {
                return;
            }

            try
            {
                item.name = L(Ae2.UI_PATTERN_BLANK_NAME_KEY);
                item.shortDescription = L(Ae2.UI_PATTERN_BLANK_DESC_KEY);
            }
            catch (Exception)
            {
                // Cosmetic text only.
            }

            ApplyBlankSprite(item);
            SetConfigureEntry(item, false);
            RefreshItemPresentation(item);
        }

        /// <summary>
        /// In-place reset to a blank pattern: clears AE2_PATTERN_DATA, restores the blank name/
        /// description/sprite and removes the Configure entry. The item is never deleted or moved.
        /// </summary>
        public static bool ResetToBlank(GameItem item)
        {
            if (item == null)
            {
                return false;
            }

            bool cleared = PatternDataCodec.Clear(item);
            ApplyBlankIdentity(item);
            return cleared;
        }

        private static void SetConfigureEntry(GameItem item, bool encoded)
        {
            try
            {
                if (encoded)
                {
                    item.EnableTag(GeneralHelper.CONFIGURE_TAG);
                    item.onConfigureSlotItemFunc = (self, inventory, slot) => Configure(self);
                }
                else
                {
                    item.DisableTag(GeneralHelper.CONFIGURE_TAG);
                }
            }
            catch (Exception)
            {
                // The tag is a UI affordance; activation/preview still work without it.
            }
        }

        private static void RefreshItemPresentation(GameItem item)
        {
            try
            {
                item.Validate(); // refresh the visible sprite/name after an in-place change
            }
            catch (Exception)
            {
                // Presentation only.
            }
        }

        /// <summary>Appends the pattern lines to the item tooltip. Never throws.</summary>
        public static void AppendTooltip(RichTextBuilder builder, GameItem item)
        {
            if (builder == null || item == null)
            {
                return;
            }

            try
            {
                PatternReadResult read = PatternDataCodec.Read(item);
                if (read.IsCorrupt)
                {
                    builder.AddLine(L(Ae2.UI_PATTERN_CORRUPT_KEY));
                    return;
                }

                if (!read.HasData || read.Data == null)
                {
                    builder.AddLine(L(Ae2.UI_PATTERN_BLANK_HINT_KEY));
                    return;
                }

                PatternData data = read.Data;
                builder.AddLine(L(Ae2.UI_PATTERN_TOOLTIP_KIND_KEY,
                    PatternDataCodec.KindLabel(data.kind)));

                if (data.outputs != null && data.outputs.Count > 0)
                {
                    StackSpec primary = data.outputs[PatternDataCodec.PrimaryIndex(data)];
                    builder.AddLine(L(Ae2.UI_PATTERN_TOOLTIP_PRIMARY_KEY,
                        PatternDataCodec.FormatSpec(primary, false, false, true)));
                }

                int inputCount = data.inputs != null ? data.inputs.Count : 0;
                int outputCount = data.outputs != null ? data.outputs.Count : 0;
                builder.AddLine(L(Ae2.UI_PATTERN_TOOLTIP_COUNTS_KEY,
                    inputCount.ToString("N0", CultureInfo.InvariantCulture),
                    outputCount.ToString("N0", CultureInfo.InvariantCulture)));

                // Item tooltips are rebuilt every frame while hovering, so the Shift check below is
                // also the refresh mechanism (see the file header).
                if (TerminalWindow.IsShiftHeld())
                {
                    string inputs = JoinSpecs(data.inputs, false, data);
                    if (!string.IsNullOrEmpty(inputs))
                    {
                        builder.AddLine(L(Ae2.UI_PATTERN_TOOLTIP_INPUTS_KEY, inputs));
                    }

                    string outputs = JoinSpecs(data.outputs, true, data);
                    if (!string.IsNullOrEmpty(outputs))
                    {
                        builder.AddLine(L(Ae2.UI_PATTERN_TOOLTIP_OUTPUTS_KEY, outputs));
                    }
                }
            }
            catch (Exception)
            {
                // A tooltip must never break hovering.
            }
        }

        private static string JoinSpecs(List<StackSpec> specs, bool isOutput, PatternData data)
        {
            if (specs == null || specs.Count == 0)
            {
                return string.Empty;
            }

            int primary = PatternDataCodec.PrimaryIndex(data);
            StringBuilder text = new StringBuilder();
            for (int i = 0; i < specs.Count; i++)
            {
                if (specs[i] == null)
                {
                    continue;
                }

                if (text.Length > 0)
                {
                    text.Append(", ");
                }

                text.Append(PatternDataCodec.FormatSpec(specs[i], isOutput && i == primary, isOutput));
            }

            return text.ToString();
        }

        public static void ApplyBlankSprite(GameItem item)
        {
            ApplySprite(item, Ae2.PATTERN_SPRITE_BLANK);
        }

        public static void ApplyEncodedSprite(GameItem item)
        {
            ApplySprite(item, Ae2.PATTERN_SPRITE_ENCODED);
        }

        private static void ApplySprite(GameItem item, string spriteKey)
        {
            if (item == null || string.IsNullOrEmpty(spriteKey))
            {
                return;
            }

            try
            {
                item.SetSpriteQuick(Ae2.MOD_ID, spriteKey); // 199163: immediate ValidatePartialSprite
                return;
            }
            catch (Exception)
            {
                // Not a GameItemElement, or the sprite is not loaded yet.
            }

            try
            {
                item.SetSprite(Ae2.MOD_ID, spriteKey); // 199155: refresh on the next sprite update
            }
            catch (Exception)
            {
                // Cosmetic only; never break activation/saving.
            }
        }

        public static int SafeUniqueId(GameItem item)
        {
            if (item == null)
            {
                return 0;
            }

            try
            {
                return item.uniqueId != 0 ? item.uniqueId : item.GetUniqueID();
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private static string L(string key, params object[] args)
        {
            return ModHelper.GetLocalized(Ae2.MOD_ID, key, args);
        }
    }
}
