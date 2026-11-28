// b — the standalone 样板 encoder window (paper layer).
//
// The terminal's 样板 tab is an ACTION: it opens this window. There is NO storage grid and NO item
// browsing here: items are dragged in from the main terminal grid or from real containers.
//
// Layout (one compact window, top to bottom):
// * INPUT / OUTPUT lists (~160 px tall, independently scrolling). Each row is a real 36 px row:
// [32x32 item slot][flexible read-only name][60 px quantity input][24 px x delete] with 6 px
// spacing. The item slot is a drop target: dropping on it replaces that row's item.
// * PATTERN SLOTS: an INPUT and an OUTPUT slot cell, each a real GameSlotInventory (32x32 view)
// centered under its own centered label. Cells are equal width, sized at runtime from the
// measured content width ((content - 2*24 - 140 - 2*24) / 2), inset 24 px from the content
// edges, with Encode (140 px) exactly centered between them. The native slot node is aligned
// top-left inside its 32x32 host (the game renders the slot frame from the node's top-left),
// so the visible frame shares the label's x-center. A native pattern item can be dropped in /
// dragged out with the game's own item drag. Dropping an encoded pattern loads its payload into
// the editor (add callback); dropping a blank prepares it for encoding. Encode writes the draft
// into the input pattern and moves it to the output slot.
// * Kind dropdown + Clear draft on one row, and ONE status line at the bottom.
//
// Layer: LAYER_PAPER, the same layer as the terminal, so the game's item drag ghost and the terminal
// ghost (overlay canvas) render ABOVE this window. Paper windows carry StoreUI; while the cursor is
// over one of the two real pattern slots the watcher clears StoreUIManager.hoveringStoreUI (public
// field) every frame, so a native drag that starts over a slot can begin. Drops into the slots are
// native GameInventory drops and are unaffected.
//
// Units: StackSpec.n is item units, or exact micro-litres (µL) for fluid lines. The list shows whole
// millilitres; the input tooltip keeps the exact µL. Validation, corruption handling, the preview and
// the in-place reset paths are unchanged.
//
// No reflection, no GetSplitItem, no JsonUtility, no static GameItem/GameInventory fields: the slot
// instances live on a window-bound MonoBehaviour (PatternSlotHost); item data is read through the
// slots and through PlayerStore by uniqueId.
using System;
using System.Collections.Generic;
using System.Globalization;
using AE2DeepSpace.Core;
using AE2DeepSpace.Items;
using UnityEngine;
using UnityEngine.UI;

namespace AE2DeepSpace.UI
{
    public static class PatternEditorWindow
    {
        // layout constants

        private const float ListsMinHeight = 160f;
        private const float SpecColumnMinWidth = 180f;
        private const float SpecRowHeight = 36f;
        private const float SpecRowSpacing = 6f;
        private const float SpecSlotSize = 32f;
        private const float SpecNameMinWidth = 40f;
        private const float QuantityWidth = 52f;
        private const float SpecDeleteWidth = 20f;
        private const float ListsPadding = 16f;
        private const float ListsGap = 12f;
        private const float ListScrollbarReserve = 12f;
        private const float ListContentRightPad = 6f;
        private const float ClearButtonWidth = 88f;
        private const float ClearButtonHeight = 32f;
        private const float KindDropdownWidth = 200f;

        // Slot row geometry: two equal cells, 24 px from the content edges and 24 px from the
        // centered Encode button. The cell width is computed from the measured content width at
        // runtime (see ApplySlotRowMetrics), so both cells always stay inside the window.
        private const float SlotCellMinWidth = 164f; // 140 inner column + 12 px each side
        private const float SlotInnerWidth = 140f;
        private const float SlotRowHeight = 64f;
        private const float SlotCaptionHeight = 18f;
        private const float SlotInnerSpacing = 4f;
        private const float SlotRowOuterMargin = 24f;
        private const float SlotRowGap = 24f;
        private const float PatternSlotViewSize = 32f;
        private const float EncodeButtonWidth = 140f;

        private const float StandaloneWidth = 720f;
        private const float StandaloneTargetHeight = 400f;
        private const float StandaloneMinHeight = 380f;
        private const float StandaloneMaxHeight = 420f;

        private const float PreviewWidth = 640f;
        private const float PreviewHeight = 620f;

        private const int FluidPickAmountUL = 1000000; // 1000 mL

        private static readonly Color SpecSlotColor = new Color(0.23f, 0.43f, 0.71f, 1f);

        private const string StandaloneWindowId = "ae2ds_pattern_editor_window";

        // UI handles

        private static CustomUIWindow terminalWindow;
        private static CustomUIWindow previewWindow;

        private static RectTransform listsRowHost;
        private static RectTransform inputHost;
        private static RectTransform outputHost;
        private static RectTransform slotRowHost;
        private static RectTransform kindRowHost;
        private static RectTransform clearRowHost;
        private static float clearRightPadding = ListsPadding;
        private static float clearButtonAppliedWidth;

        // List geometry measured after Show: two equal columns, each exactly
        // (contentWidth - 2*16 - 12) / 2, with rows sized to the viewport minus the 6 px padding.
        private static RectTransform inputListColumn;
        private static RectTransform outputListColumn;
        private static ScrollRect inputScroll;
        private static ScrollRect outputScroll;
        private static float listContentWidth;
        private static float listColumnWidth;
        private static float listRowWidth;

        // Slot row cells and the widths actually applied after measuring the content rect.
        private static RectTransform inputSlotCell;
        private static RectTransform outputSlotCell;
        private static float slotCellWidth;
        private static float slotRowContentWidth;
        private static float slotRowOuterApplied;
        private static float slotRowGapApplied;

        // Drop hit-test rectangles: the scroll viewport (not the content), so an empty list still
        // accepts a drop anywhere in its visible box.
        private static RectTransform inputDropRect;
        private static RectTransform outputDropRect;

        // The two real native slots live on this component (an instance holder, never a static
        // GameItem/GameInventory field). It is destroyed with the window root.
        private static PatternSlotHost slotHost;

        private static readonly List<RowSlotTarget> inputRowSlots = new List<RowSlotTarget>();
        private static readonly List<RowSlotTarget> outputRowSlots = new List<RowSlotTarget>();

        private static string buildStep = "idle";
        private static int previewUniqueId;
        private static PatternData draft;
        private static string errorKey;
        private static string infoKey;
        private static bool slotEventsSuppressed;

        // Real game-item drag observation (uniqueId/identifier only; the GameItem is re-resolved).
        private static int cachedDragUniqueId;
        private static string cachedDragIdentifier;
        private static int cachedDragFrame = -10;

        private struct RowSlotTarget
        {
            public RectTransform Rect;
            public int Index; // -1 = placeholder row (a drop adds a new line)
        }

        // standalone window

        /// <summary>
        /// Opens the standalone encoder window on the paper layer. Failures are logged with the
        /// build-step marker and the empty window is closed (never a blank panel).
        /// </summary>
        public static void OpenStandalone()
        {
            buildStep = "standalone start";
            try
            {
                BuildStandalone();
            }
            catch (Exception ex)
            {
                CellStore.Log?.Error("Pattern window build failed at step '" + buildStep + "': " +
                    ex.GetType().Name + ": " + ex.Message);
                CloseStandalone();
            }
        }

        private static void BuildStandalone()
        {
            if (CustomUIManager.Instance == null)
            {
                return;
            }

            buildStep = "window";
            CustomUIBuilder builder = CustomUIManager.Window(StandaloneWindowId,
                L(Ae2.UI_PATTERN_EDITOR_TITLE_KEY), CustomUIManager.LAYER_PAPER);
            if (builder == null)
            {
                return;
            }

            CustomUIWindow opened = builder.Handle;
            terminalWindow = opened;
            float height = StandaloneWindowHeight();
            builder.SetSize(StandaloneWidth, height).SetDraggable(true).Center();
            builder.OnClose(() => ClearEditorIfCurrent(opened));
            AlignEditorContentTop(opened);
            EnsureSlotHost();
            BuildLog("window created: " + StandaloneWidth.ToString("0") + "x" +
                height.ToString("0"));

            // INPUT / OUTPUT lists. The row is padded 16 px and spaced 12 px; each column is sized
            // to (contentWidth - 2*16 - 12) / 2 by ApplyListMetrics after the content width is known.
            buildStep = "input/output lists";
            builder.BeginRow(ListsGap);
            listsRowHost = builder.CurrentContainer;
            LayoutElement listsLayout = EnsureLayoutElement(listsRowHost);
            listsLayout.flexibleWidth = 1f;
            listsLayout.flexibleHeight = 1f;
            listsLayout.minHeight = ListsMinHeight;
            HorizontalLayoutGroup listsGroup = listsRowHost.GetComponent<HorizontalLayoutGroup>();
            if (listsGroup != null)
            {
                listsGroup.padding = new RectOffset(
                    Mathf.RoundToInt(ListsPadding), Mathf.RoundToInt(ListsPadding), 0, 0);
            }
            BuildSpecColumn(builder, false);
            BuildSpecColumn(builder, true);
            builder.End();
            BuildLog("lists created: input " + RectInfo(inputHost) + ", output " +
                RectInfo(outputHost));

            // INPUT / OUTPUT real pattern slots + Encode. The row is padded by 24 px on both
            // sides and spaced by 24 px, so the two cells are symmetric and Encode is exactly
            // centered; ApplySlotRowMetrics then sizes both cells from the measured content width.
            buildStep = "pattern slots";
            builder.BeginRow(SlotRowGap, TextAnchor.MiddleCenter);
            slotRowHost = builder.CurrentContainer;
            LayoutElement slotRow = EnsureLayoutElement(slotRowHost);
            slotRow.flexibleWidth = 1f;
            slotRow.flexibleHeight = 0f;
            slotRow.minHeight = SlotRowHeight;
            slotRow.preferredHeight = SlotRowHeight;
            HorizontalLayoutGroup slotRowGroup = slotRowHost.GetComponent<HorizontalLayoutGroup>();
            if (slotRowGroup != null)
            {
                slotRowGroup.padding = new RectOffset(
                    Mathf.RoundToInt(SlotRowOuterMargin), Mathf.RoundToInt(SlotRowOuterMargin), 0, 0);
            }
            BuildSlotCell(builder, false);
            builder.AddButton(L(Ae2.UI_PATTERN_ENCODE_KEY), Encode, "pattern_encode");
            builder.Last?.SetFixedWidth(EncodeButtonWidth);
            BuildSlotCell(builder, true);
            builder.End();
            BuildLog("pattern slots created: input " + RectInfo(SlotRect(InputSlot())) +
                ", output " + RectInfo(SlotRect(OutputSlot())));

            // Kind dropdown: fixed width 200 px directly after the 类型 label (6 px row spacing),
            // left-aligned. The rest of the row is intentionally empty; Clear has its own row below,
            // so the dropdown cannot stretch under it.
            buildStep = "kind row";
            builder.BeginRow(6f);
            kindRowHost = builder.CurrentContainer;
            LayoutElement kindLayout = EnsureLayoutElement(kindRowHost);
            kindLayout.flexibleWidth = 1f;
            kindLayout.flexibleHeight = 0f;
            HorizontalLayoutGroup kindGroup = kindRowHost.GetComponent<HorizontalLayoutGroup>();
            if (kindGroup != null)
            {
                kindGroup.padding = new RectOffset(
                    Mathf.RoundToInt(ListsPadding), Mathf.RoundToInt(ListsPadding), 0, 0);
            }
            builder.AddLabel(L(Ae2.UI_PATTERN_KIND_LABEL_KEY));
            builder.AddDropdown(new List<string>
            {
                L(Ae2.UI_PATTERN_KIND_CRAFTING_KEY),
                L(Ae2.UI_PATTERN_KIND_PROCESSING_KEY),
            }, 0, OnKindChanged, "pattern_kind");
            CustomUIElement kindDropdown = builder.Last;
            if (kindDropdown != null && kindDropdown.Rect != null)
            {
                ApplyFixedWidth(kindDropdown.Rect, KindDropdownWidth);
            }
            builder.End();

            // Clear draft on its own full-width row. The button is anchored manually after layout
            // (right edge = contentRight - measured frame padding); see ApplyClearButtonMetrics.
            buildStep = "clear row";
            builder.BeginRow(0f);
            clearRowHost = builder.CurrentContainer;
            LayoutElement clearRowLayout = EnsureLayoutElement(clearRowHost);
            clearRowLayout.flexibleWidth = 1f;
            clearRowLayout.flexibleHeight = 0f;
            clearRowLayout.minHeight = ClearButtonHeight;
            clearRowLayout.preferredHeight = ClearButtonHeight;
            builder.AddButton(L(Ae2.UI_PATTERN_CLEAR_KEY), ClearDraft, "pattern_clear");
            builder.End();

            buildStep = "status";
            builder.AddLabel(string.Empty, "pattern_status");

            buildStep = "show";
            builder.Show();
            AlignEditorContentTop(opened);
            CustomUIBuilder.RebuildLayout(opened.Rect);
            ApplyListMetrics();
            ApplySlotRowMetrics();
            ApplyClearButtonMetrics();
            PopulatePatternPage();
            buildStep = "done";
            BuildLog("standalone ready: window " + RectInfo(opened.Rect));
            LogPageLayout("standalone open");
        }

        private static void BuildSpecColumn(CustomUIBuilder builder, bool output)
        {
            builder.BeginColumn(4f);
            RectTransform column = builder.CurrentContainer;
            LayoutElement columnLayout = EnsureLayoutElement(column);
            columnLayout.flexibleWidth = 0f;
            columnLayout.minWidth = SpecColumnMinWidth;
            columnLayout.preferredWidth = SpecColumnMinWidth;
            columnLayout.flexibleHeight = 1f;
            columnLayout.minHeight = ListsMinHeight;
            if (output)
            {
                outputListColumn = column;
            }
            else
            {
                inputListColumn = column;
            }

            builder.AddLabel(L(output
                ? Ae2.UI_PATTERN_OUTPUTS_LABEL_KEY
                : Ae2.UI_PATTERN_INPUTS_LABEL_KEY));
            builder.Last?.SetTooltip(L(Ae2.UI_PATTERN_DROP_HINT_KEY));

            builder.BeginScrollFlexible(ListsMinHeight);
            ScrollRect scroll = ConfigureEditorScroll(builder, ListsMinHeight);
            if (output)
            {
                outputScroll = scroll;
                outputDropRect = EditorDropRect(builder.CurrentContainer);
                outputHost = builder.CurrentContainer;
            }
            else
            {
                inputScroll = scroll;
                inputDropRect = EditorDropRect(builder.CurrentContainer);
                inputHost = builder.CurrentContainer;
            }

            builder.End(); // scroll
            builder.End(); // column
        }

        /// <summary>
        /// Builds one cell: a fixed-height group with a centered 140 px inner column holding the
        /// caption and the 32x32 host. The width is applied later by ApplySlotRowMetrics so both
        /// cells can be sized from the measured content width.
        /// </summary>
        private static RectTransform BuildSlotCell(CustomUIBuilder builder, bool output)
        {
            builder.BeginColumn(0f, TextAnchor.MiddleCenter);
            RectTransform cell = builder.CurrentContainer;
            LayoutElement cellLayout = EnsureLayoutElement(cell);
            cellLayout.minWidth = SlotCellMinWidth;
            cellLayout.preferredWidth = SlotCellMinWidth;
            cellLayout.minHeight = SlotRowHeight;
            cellLayout.preferredHeight = SlotRowHeight;
            cellLayout.flexibleWidth = 0f;
            cellLayout.flexibleHeight = 0f;
            if (output)
            {
                outputSlotCell = cell;
            }
            else
            {
                inputSlotCell = cell;
            }

            builder.BeginColumn(SlotInnerSpacing, TextAnchor.MiddleCenter);
            RectTransform inner = builder.CurrentContainer;
            LayoutElement innerLayout = EnsureLayoutElement(inner);
            innerLayout.minWidth = SlotInnerWidth;
            innerLayout.preferredWidth = SlotInnerWidth;
            innerLayout.flexibleWidth = 0f;
            innerLayout.flexibleHeight = 0f;

            builder.AddLabel(L(output
                    ? Ae2.UI_PATTERN_OUTPUT_SLOT_KEY
                    : Ae2.UI_PATTERN_TOP_SLOT_KEY),
                output ? "pattern_output_label" : "pattern_input_label");
            CustomUIElement caption = builder.Last;
            if (caption != null && caption.text != null)
            {
                caption.text.alignment = TMPro.TextAlignmentOptions.Center;
            }
            if (caption != null && caption.Rect != null)
            {
                // Tight caption box: text stays centered, the slot sits a few pixels below it.
                LayoutElement captionLayout = EnsureLayoutElement(caption.Rect);
                captionLayout.minHeight = SlotCaptionHeight;
                captionLayout.preferredHeight = SlotCaptionHeight;
                captionLayout.flexibleHeight = 0f;
            }

            builder.AddImage((Sprite)null, PatternSlotViewSize, PatternSlotViewSize,
                output ? "pattern_output_slot_host" : "pattern_input_slot_host");
            if (builder.Last != null && builder.Last.image != null)
            {
                builder.Last.image.raycastTarget = false; // the native slot node is the target
                builder.Last.image.color = new Color(0f, 0f, 0f, 0f); // invisible layout anchor
            }

            RectTransform hostRect = builder.Last != null && builder.Last.root != null
                ? builder.Last.root.transform as RectTransform
                : null;
            builder.End(); // inner column
            builder.End(); // fixed-height cell

            CreatePatternSlot(hostRect, output);
            return cell;
        }

        /// <summary>
        /// Sizes the two slot cells from the measured content width:
        /// cell = (contentWidth - 2*outerMargin - encodeWidth - 2*gap) / 2.
        /// With outer=max(12) and gap=24 both cells are symmetric, Encode is exactly centered and
        /// neither cell can reach a content edge.
        /// </summary>
        private static void ApplySlotRowMetrics()
        {
            if (terminalWindow == null || !terminalWindow.IsAlive)
            {
                return;
            }

            RectTransform content = terminalWindow.ContentRoot;
            float contentWidth = content != null ? content.rect.width : 0f;
            if (contentWidth <= 1f)
            {
                contentWidth = StandaloneWidth - 32f;
            }

            float outer = SlotRowOuterMargin;
            float gap = SlotRowGap;
            float cell = (contentWidth - 2f * outer - EncodeButtonWidth - 2f * gap) / 2f;
            if (cell < SlotCellMinWidth)
            {
                // Narrow fallback: trim decorative margins first, never the 140 px inner column,
                // so the 32 px slot can never be clipped by a cell edge.
                float spare = Mathf.Max(0f, contentWidth - EncodeButtonWidth - 2f * SlotCellMinWidth);
                outer = Mathf.Min(SlotRowOuterMargin, spare * 0.25f);
                gap = Mathf.Min(SlotRowGap, spare * 0.25f);
                cell = (contentWidth - 2f * outer - EncodeButtonWidth - 2f * gap) / 2f;
            }
            cell = Mathf.Max(SlotCellMinWidth, cell);

            slotRowContentWidth = contentWidth;
            slotRowOuterApplied = outer;
            slotRowGapApplied = gap;
            slotCellWidth = cell;

            HorizontalLayoutGroup group = slotRowHost != null
                ? slotRowHost.GetComponent<HorizontalLayoutGroup>()
                : null;
            if (group != null)
            {
                int pad = Mathf.RoundToInt(outer);
                group.padding = new RectOffset(pad, pad, 0, 0);
                group.spacing = gap;
            }

            ApplySlotCellWidth(inputSlotCell, cell);
            ApplySlotCellWidth(outputSlotCell, cell);
            CustomUIBuilder.RebuildLayout(terminalWindow.Rect);
            BuildLog("slot row metrics: content " +
                contentWidth.ToString("0.0", CultureInfo.InvariantCulture) + ", outer " +
                outer.ToString("0.0", CultureInfo.InvariantCulture) + ", gap " +
                gap.ToString("0.0", CultureInfo.InvariantCulture) + ", applied cell " +
                cell.ToString("0.0", CultureInfo.InvariantCulture));
        }

        private static void ApplySlotCellWidth(RectTransform cell, float width)
        {
            if (cell == null)
            {
                return;
            }

            LayoutElement layout = EnsureLayoutElement(cell);
            layout.minWidth = width;
            layout.preferredWidth = width;
            layout.flexibleWidth = 0f;
        }

        /// <summary>Re-applies the cell widths if the content rect changed after the window opened.</summary>
        private static void EnsureSlotRowMetrics()
        {
            if (terminalWindow == null || !terminalWindow.IsAlive)
            {
                return;
            }

            RectTransform content = terminalWindow.ContentRoot;
            float width = content != null ? content.rect.width : 0f;
            if (width > 1f && Mathf.Abs(width - slotRowContentWidth) > 0.5f)
            {
                ApplySlotRowMetrics();
            }
        }

        // list geometry

        /// <summary>
        /// Sizes the two list columns and their scroll views from the measured content width:
        /// column = (W - 2*16 - 12) / 2, viewport = column - 12 px scrollbar strip,
        /// row = viewport - 6 px content right padding.
        /// </summary>
        private static void ApplyListMetrics()
        {
            if (terminalWindow == null || !terminalWindow.IsAlive)
            {
                return;
            }

            RectTransform content = terminalWindow.ContentRoot;
            float contentWidth = content != null ? content.rect.width : 0f;
            if (contentWidth <= 1f)
            {
                contentWidth = StandaloneWidth - 32f;
            }

            float column = (contentWidth - 2f * ListsPadding - ListsGap) / 2f;
            if (column < SpecColumnMinWidth)
            {
                column = SpecColumnMinWidth;
            }

            listContentWidth = contentWidth;
            listColumnWidth = column;

            HorizontalLayoutGroup group = listsRowHost != null
                ? listsRowHost.GetComponent<HorizontalLayoutGroup>()
                : null;
            if (group != null)
            {
                int pad = Mathf.RoundToInt(ListsPadding);
                group.padding = new RectOffset(pad, pad, 0, 0);
                group.spacing = ListsGap;
            }

            ApplyFixedWidth(inputListColumn, column);
            ApplyFixedWidth(outputListColumn, column);
            ConfigureListScroll(inputScroll, column);
            ConfigureListScroll(outputScroll, column);
            CustomUIBuilder.RebuildLayout(terminalWindow.Rect);

            float viewportWidth = Mathf.Min(ListViewportWidth(inputScroll),
                ListViewportWidth(outputScroll));
            if (viewportWidth <= 1f)
            {
                viewportWidth = column - ListScrollbarReserve;
            }

            // slot 32 + 6 + name >= 40 + 6 + quantity 52 + 6 + delete 20 = 162 px minimum.
            float minRowWidth = SpecSlotSize + SpecRowSpacing + SpecNameMinWidth +
                SpecRowSpacing + QuantityWidth + SpecRowSpacing + SpecDeleteWidth;
            listRowWidth = Mathf.Max(minRowWidth, viewportWidth - ListContentRightPad);

            ApplyRowWidths(inputHost);
            ApplyRowWidths(outputHost);
            CustomUIBuilder.RebuildLayout(terminalWindow.Rect);
            BuildLog("list metrics: content " +
                contentWidth.ToString("0.0", CultureInfo.InvariantCulture) + ", column " +
                column.ToString("0.0", CultureInfo.InvariantCulture) + ", viewport " +
                viewportWidth.ToString("0.0", CultureInfo.InvariantCulture) + ", row " +
                listRowWidth.ToString("0.0", CultureInfo.InvariantCulture));
        }

        private static void EnsureListMetrics()
        {
            if (terminalWindow == null || !terminalWindow.IsAlive)
            {
                return;
            }

            RectTransform content = terminalWindow.ContentRoot;
            float width = content != null ? content.rect.width : 0f;
            if (listRowWidth <= 1f || (width > 1f && Mathf.Abs(width - listContentWidth) > 0.5f))
            {
                ApplyListMetrics();
            }
        }

        private static void ConfigureListScroll(ScrollRect scroll, float columnWidth)
        {
            if (scroll == null)
            {
                return;
            }

            RectTransform root = scroll.transform as RectTransform;
            ApplyFixedWidth(root, columnWidth);
            scroll.horizontal = false;
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            if (scroll.horizontalScrollbar != null)
            {
                scroll.horizontalScrollbar.gameObject.SetActive(false);
            }

            RectTransform viewport = scroll.viewport;
            bool outside = IsScrollbarOutsideViewport(scroll);
            if (viewport != null)
            {
                // Outside bars get a 12 px strip inside the column; bars that live inside the
                // viewport keep the full viewport width and sit in the 6 px content padding.
                viewport.anchorMin = Vector2.zero;
                viewport.anchorMax = Vector2.one;
                viewport.offsetMin = Vector2.zero;
                viewport.offsetMax = new Vector2(outside ? -ListScrollbarReserve : 0f, 0f);
            }

            PlaceScrollbarInside(scroll, outside);
        }

        private static bool IsScrollbarOutsideViewport(ScrollRect scroll)
        {
            if (scroll == null || scroll.verticalScrollbar == null)
            {
                return false;
            }

            RectTransform scrollRoot = scroll.transform as RectTransform;
            if (scrollRoot == null)
            {
                return false;
            }

            Transform cursor = scroll.verticalScrollbar.transform;
            while (cursor.parent != null && cursor.parent != scrollRoot &&
                cursor.parent != scrollRoot.parent)
            {
                cursor = cursor.parent;
            }

            RectTransform strip = cursor as RectTransform;
            return strip != null && strip.parent == scrollRoot && strip != scroll.viewport;
        }

        /// <summary>
        /// Moves the prefab's scrollbar into the reserved right strip when it is a direct child of
        /// the ScrollRect root. If the prefab keeps the scrollbar inside the viewport, clamps it to
        /// the viewport's right edge instead; either way it cannot stick out past the column.
        /// </summary>
        private static void PlaceScrollbarInside(ScrollRect scroll, bool outside)
        {
            RectTransform scrollRoot = scroll != null ? scroll.transform as RectTransform : null;
            Scrollbar scrollbar = scroll != null ? scroll.verticalScrollbar : null;
            if (scrollRoot == null || scrollbar == null)
            {
                return;
            }

            Transform cursor = scrollbar.transform;
            while (cursor.parent != null && cursor.parent != scrollRoot &&
                cursor.parent != scrollRoot.parent)
            {
                cursor = cursor.parent;
            }

            RectTransform strip = cursor as RectTransform;
            RectTransform viewport = scroll.viewport;
            if (strip == null)
            {
                return;
            }

            if (outside && strip.parent == scrollRoot && strip != viewport)
            {
                strip.anchorMin = new Vector2(1f, 0f);
                strip.anchorMax = new Vector2(1f, 1f);
                strip.pivot = new Vector2(1f, 0.5f);
                strip.anchoredPosition = Vector2.zero;
                strip.sizeDelta = new Vector2(ListScrollbarReserve, 0f);
                strip.SetAsLastSibling();
            }
            else if (viewport != null)
            {
                RectTransform barRect = scrollbar.transform as RectTransform;
                if (barRect != null && barRect.parent == viewport)
                {
                    barRect.anchorMin = new Vector2(1f, 0f);
                    barRect.anchorMax = new Vector2(1f, 1f);
                    barRect.pivot = new Vector2(1f, 0.5f);
                    barRect.anchoredPosition = Vector2.zero;
                    barRect.sizeDelta = new Vector2(ListContentRightPad, 0f);
                }
            }
        }

        private static float ListViewportWidth(ScrollRect scroll)
        {
            if (scroll == null)
            {
                return 0f;
            }

            RectTransform viewport = scroll.viewport != null
                ? scroll.viewport
                : scroll.transform as RectTransform;
            return viewport != null ? viewport.rect.width : 0f;
        }

        private static void ApplyRowWidths(RectTransform host)
        {
            if (host == null || listRowWidth <= 1f)
            {
                return;
            }

            for (int i = 0; i < host.childCount; i++)
            {
                RectTransform row = host.GetChild(i) as RectTransform;
                ApplyFixedWidth(row, listRowWidth);
            }
        }

        private static void ApplyFixedWidth(RectTransform rect, float width)
        {
            if (rect == null)
            {
                return;
            }

            LayoutElement layout = EnsureLayoutElement(rect);
            layout.minWidth = width;
            layout.preferredWidth = width;
            layout.flexibleWidth = 0f;
        }

        /// <summary>
        /// Places the Clear draft button deterministically instead of relying on its row's layout
        /// group: the row is pinned to the content width, its horizontal group is disabled, and the
        /// button is right-anchored with the measured frame padding (never less than 16 px). Its
        /// right edge is therefore exactly contentRight - rightPadding.
        /// </summary>
        private static void ApplyClearButtonMetrics()
        {
            if (terminalWindow == null || !terminalWindow.IsAlive)
            {
                return;
            }

            RectTransform windowRect = terminalWindow.Rect;
            RectTransform content = terminalWindow.ContentRoot;
            if (windowRect == null || content == null)
            {
                return;
            }

            float contentLeft;
            float contentRight;
            bool haveContent = TryGetXBounds(content, windowRect, out contentLeft, out contentRight);
            float frameRight = ListsPadding;
            if (haveContent)
            {
                // Use the frame's real internal padding when it is larger than the nominal 16 px.
                float measured = windowRect.rect.xMax - contentRight;
                if (measured > frameRight)
                {
                    frameRight = measured;
                }
            }

            clearRightPadding = Mathf.Max(ListsPadding, frameRight);
            float rowWidth = listContentWidth > 1f ? listContentWidth : content.rect.width;

            if (clearRowHost != null)
            {
                LayoutElement rowLayout = EnsureLayoutElement(clearRowHost);
                rowLayout.minWidth = rowWidth;
                rowLayout.preferredWidth = rowWidth;
                rowLayout.flexibleWidth = 0f;
                rowLayout.minHeight = ClearButtonHeight;
                rowLayout.preferredHeight = ClearButtonHeight;
                rowLayout.flexibleHeight = 0f;

                HorizontalLayoutGroup group = clearRowHost.GetComponent<HorizontalLayoutGroup>();
                if (group != null)
                {
                    // Off: the manual anchors below must survive every later layout rebuild.
                    group.enabled = false;
                }
            }

            RectTransform button = LabelRect("pattern_clear");
            if (button == null)
            {
                return;
            }

            float width = ClearButtonWidth;
            float preferred = LayoutUtility.GetPreferredWidth(button);
            if (preferred > width)
            {
                width = preferred;
            }

            TMPro.TMP_Text label = button.GetComponentInChildren<TMPro.TMP_Text>(true);
            if (label != null && label.preferredWidth > 0.01f)
            {
                float labelWidth = label.preferredWidth + 16f;
                if (labelWidth > width)
                {
                    width = labelWidth;
                }
            }

            clearButtonAppliedWidth = width;
            LayoutElement layout = EnsureLayoutElement(button);
            layout.minWidth = width;
            layout.preferredWidth = width;
            layout.flexibleWidth = 0f;
            layout.minHeight = ClearButtonHeight;
            layout.preferredHeight = ClearButtonHeight;
            layout.flexibleHeight = 0f;

            button.anchorMin = new Vector2(1f, 0.5f);
            button.anchorMax = new Vector2(1f, 0.5f);
            button.pivot = new Vector2(1f, 0.5f);
            button.anchoredPosition = new Vector2(-clearRightPadding, 0f);
            button.sizeDelta = new Vector2(width, ClearButtonHeight);

            CustomUIBuilder.RebuildLayout(terminalWindow.Rect);
            BuildLog("clear button: rightEdge=" +
                (contentRight - clearRightPadding).ToString("0.0", CultureInfo.InvariantCulture) +
                ", rightPadding=" + clearRightPadding.ToString("0.0", CultureInfo.InvariantCulture) +
                ", width=" + width.ToString("0.0", CultureInfo.InvariantCulture));
        }

        private static void PopulatePatternPage()
        {
            if (terminalWindow == null || !terminalWindow.IsAlive)
            {
                return;
            }

            try
            {
                EnsureWatchers();
                EnsureSlotRowMetrics();
                EnsureListMetrics();
                EnsureDraft();
                RefreshInputs();
                RefreshOutputs();
                RefreshStatus();
                CellStore.Log?.Log("Pattern window populate: input " + RectInfo(inputHost) +
                    " rows " + (inputHost != null ? inputHost.childCount.ToString() : "0") +
                    ", output " + RectInfo(outputHost) + " rows " +
                    (outputHost != null ? outputHost.childCount.ToString() : "0") +
                    ", slot row " + RectInfo(slotRowHost));
            }
            catch (Exception ex)
            {
                CellStore.Log?.Error("Pattern window populate failed: " + ex.GetType().Name +
                    ": " + ex.Message);
            }
        }

        private static float StandaloneWindowHeight()
        {
            float available = 1040f;
            try
            {
                RectTransform rect = terminalWindow != null ? terminalWindow.Rect : null;
                Canvas canvas = rect != null ? rect.GetComponentInParent<Canvas>() : null;
                if (canvas != null && canvas.scaleFactor > 0.01f)
                {
                    available = Screen.height / canvas.scaleFactor;
                }
            }
            catch (Exception)
            {
                // Fall back to the 1080p reference height.
            }

            float maxHeight = Mathf.Min(StandaloneMaxHeight,
                Mathf.Max(StandaloneMinHeight, available - 48f));
            return Mathf.Clamp(StandaloneTargetHeight, StandaloneMinHeight, maxHeight);
        }

        private static void AlignEditorContentTop(CustomUIWindow window)
        {
            RectTransform contentRoot = window != null ? window.ContentRoot : null;
            if (contentRoot == null)
            {
                return;
            }

            VerticalLayoutGroup group = contentRoot.GetComponent<VerticalLayoutGroup>();
            if (group != null)
            {
                group.childAlignment = TextAnchor.UpperLeft;
            }
        }

        private static void ClearEditorIfCurrent(CustomUIWindow opened)
        {
            if (!ReferenceEquals(terminalWindow, opened))
            {
                return;
            }

            terminalWindow = null;
            ClearHandles();
        }

        /// <summary>TerminalWindow close/reset: the encoder belongs to the terminal session.</summary>
        public static void OnTerminalClosed()
        {
            CloseStandalone();
        }

        private static void CloseStandalone()
        {
            CustomUIWindow old = terminalWindow;
            terminalWindow = null;
            ClearHandles();
            if (old != null && old.IsAlive)
            {
                try
                {
                    old.Close();
                }
                catch (Exception)
                {
                    // The manager may already be tearing down with the scene.
                }
            }
        }

        private static void BuildLog(string message)
        {
            CellStore.Log?.Log("Pattern window build: " + buildStep + " — " + message);
        }

        private static string RectInfo(RectTransform rect)
        {
            if (rect == null)
            {
                return "<null>";
            }

            Rect r = rect.rect;
            return (rect.name ?? "?") + " " + r.width.ToString("0") + "x" +
                r.height.ToString("0") + (rect.gameObject.activeInHierarchy ? "" : " (inactive)");
        }

        private static LayoutElement EnsureLayoutElement(RectTransform rect)
        {
            LayoutElement layout = rect.GetComponent<LayoutElement>();
            return layout != null ? layout : rect.gameObject.AddComponent<LayoutElement>();
        }

        /// <summary>
        /// Editor list scroll: the scroll box keeps a minimum height and can stretch inside its column,
        /// while the content carries its own vertical layout + size fitter.
        /// </summary>
        private static ScrollRect ConfigureEditorScroll(CustomUIBuilder builder, float minHeight)
        {
            RectTransform content = builder != null ? builder.CurrentContainer : null;
            ScrollRect scroll = content != null ? content.GetComponentInParent<ScrollRect>() : null;
            if (scroll == null)
            {
                return null;
            }

            // AutoHide (not AutoHideAndExpandViewport): the viewport keeps a fixed right strip for
            // the scrollbar, so row widths never change when the bar appears and nothing can slide
            // horizontally outside the column.
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            SetScrollBox(scroll, minHeight, true);

            RectTransform scrollContent = scroll.content;
            if (scrollContent == null)
            {
                return scroll;
            }

            HorizontalOrVerticalLayoutGroup group =
                scrollContent.GetComponent<HorizontalOrVerticalLayoutGroup>();
            if (group == null)
            {
                VerticalLayoutGroup created = scrollContent.gameObject.AddComponent<VerticalLayoutGroup>();
                created.spacing = SpecRowSpacing;
                created.childAlignment = TextAnchor.UpperLeft;
                group = created;
            }

            group.childControlWidth = true;
            group.childControlHeight = true;
            group.childForceExpandWidth = false;
            group.childForceExpandHeight = false;
            group.childAlignment = TextAnchor.UpperLeft;
            group.spacing = SpecRowSpacing;
            group.padding = new RectOffset(0, Mathf.RoundToInt(ListContentRightPad), 0, 0);

            if (scrollContent.GetComponent<ContentSizeFitter>() == null)
            {
                ContentSizeFitter fitter = scrollContent.gameObject.AddComponent<ContentSizeFitter>();
                fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
                fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            }

            // Top-stretch content: width follows the viewport (sizeDelta.x = 0), never the widest
            // row, so long item names cannot widen the scroll content past the column.
            scrollContent.anchorMin = new Vector2(0f, 1f);
            scrollContent.anchorMax = new Vector2(1f, 1f);
            scrollContent.pivot = new Vector2(0f, 1f);
            scrollContent.anchoredPosition = new Vector2(0f, scrollContent.anchoredPosition.y);
            scrollContent.sizeDelta = new Vector2(0f, scrollContent.sizeDelta.y);
            return scroll;
        }

        private static void SetScrollBox(ScrollRect scroll, float height, bool flexible)
        {
            if (scroll == null)
            {
                return;
            }

            RectTransform root = scroll.transform as RectTransform;
            if (root == null)
            {
                return;
            }

            LayoutElement layout = EnsureLayoutElement(root);
            layout.flexibleWidth = 1f;
            layout.minHeight = height;
            layout.preferredHeight = height;
            layout.flexibleHeight = flexible ? 1f : 0f;
        }

        /// <summary>
        /// Visible box of an editor list for drop hit-testing. The ScrollRect viewport is used because
        /// the content can be shorter than the list box.
        /// </summary>
        private static RectTransform EditorDropRect(RectTransform content)
        {
            ScrollRect scroll = content != null ? content.GetComponentInParent<ScrollRect>() : null;
            if (scroll == null)
            {
                return content;
            }

            return scroll.viewport != null ? scroll.viewport : scroll.transform as RectTransform;
        }

        private static void MakeFlexibleWidth(CustomUIElement element)
        {
            if (element == null || element.root == null)
            {
                return;
            }

            LayoutElement layout = element.root.GetComponent<LayoutElement>();
            if (layout == null)
            {
                layout = element.root.AddComponent<LayoutElement>();
            }

            layout.flexibleWidth = 1f;
            layout.minWidth = SpecNameMinWidth;
        }

        // diagnostics

        public static void LogPageLayout(string marker)
        {
            ModLog log = CellStore.Log;
            if (log == null)
            {
                return;
            }

            log.Log("Pattern window layout (" + (marker ?? "?") + "): lists " +
                RectInfo(listsRowHost) + ", input " + RectInfo(inputHost) + ", output " +
                RectInfo(outputHost) + ", slot row " + RectInfo(slotRowHost) + ", input slot " +
                RectInfo(SlotRect(InputSlot())) + ", output slot " + RectInfo(SlotRect(OutputSlot())));
        }

        /// <summary>
        /// F9 "Dump Pattern Page": dumps the encoder window hierarchy — one ModLog line per node.
        /// </summary>
        public static void DumpPage()
        {
            ModLog log = CellStore.Log;
            if (log == null)
            {
                return;
            }

            bool open = terminalWindow != null && terminalWindow.IsAlive;
            log.Log("Dump pattern window: window=" + (open ? "open" : "closed") +
                ", buildStep=" + (buildStep ?? "?") + ", rows in=" +
                inputRowSlots.Count.ToString() + " out=" + outputRowSlots.Count.ToString() +
                ", input slot=" + SlotStateText(InputSlot(), false) + ", output slot=" +
                SlotStateText(OutputSlot(), true));
            LogNode(log, "window", open ? terminalWindow.Rect : null);
            LogNode(log, "lists row", listsRowHost);
            LogNode(log, "input host", inputHost);
            LogNode(log, "output host", outputHost);
            LogNode(log, "slot row", slotRowHost);
            LogNode(log, "input slot host", HostRect(InputSlot()));
            LogNode(log, "input native slot", SlotRect(InputSlot()));
            LogNode(log, "output slot host", HostRect(OutputSlot()));
            LogNode(log, "output native slot", SlotRect(OutputSlot()));
            if (open)
            {
                RectTransform reference = terminalWindow.Rect;
                LogSlotAlignment(log, "input", reference, "pattern_input_label", InputSlot());
                LogSlotAlignment(log, "output", reference, "pattern_output_label", OutputSlot());
                LogSlotRowMetrics(log, reference);
                ApplyClearButtonMetrics();
                LogListMetrics(log, reference);
            }
        }

        /// <summary>
        /// Logs the computed slot-row rectangles and proves both cells stay inside the content
        /// rect. All values are window-local; "inside" compares each cell edge with the content
        /// bounds (cell left >= content left, cell right <= content right).
        /// </summary>
        private static void LogSlotRowMetrics(ModLog log, RectTransform reference)
        {
            RectTransform content = terminalWindow != null ? terminalWindow.ContentRoot : null;
            float contentWidth = content != null ? content.rect.width : 0f;
            float expected = (contentWidth - 2f * SlotRowOuterMargin - EncodeButtonWidth -
                2f * SlotRowGap) / 2f;
            log.Log("  slot row metrics: content width=" +
                contentWidth.ToString("0.0", CultureInfo.InvariantCulture) + " [" +
                BoundsInfo(content, reference) + "], outer=" +
                slotRowOuterApplied.ToString("0.0", CultureInfo.InvariantCulture) + ", gap=" +
                slotRowGapApplied.ToString("0.0", CultureInfo.InvariantCulture) + ", encode=" +
                EncodeButtonWidth.ToString("0.0", CultureInfo.InvariantCulture) +
                ", formula cell=" + expected.ToString("0.0", CultureInfo.InvariantCulture) +
                ", applied cell=" + slotCellWidth.ToString("0.0", CultureInfo.InvariantCulture));

            float contentLeft;
            float contentRight;
            bool haveContent = TryGetXBounds(content, reference, out contentLeft, out contentRight);
            log.Log("  input cell: " + BoundsInfo(inputSlotCell, reference) +
                ", inside=" + (haveContent && CellInside(inputSlotCell, reference, contentLeft, contentRight)));
            log.Log("  output cell: " + BoundsInfo(outputSlotCell, reference) +
                ", inside=" + (haveContent && CellInside(outputSlotCell, reference, contentLeft, contentRight)));
            log.Log("  labels: input " + BoundsInfo(LabelRect("pattern_input_label"), reference) +
                ", output " + BoundsInfo(LabelRect("pattern_output_label"), reference));
        }

        private static bool CellInside(RectTransform cell, RectTransform reference, float contentLeft,
            float contentRight)
        {
            float left;
            float right;
            if (!TryGetXBounds(cell, reference, out left, out right))
            {
                return false;
            }

            return left >= contentLeft - 0.5f && right <= contentRight + 0.5f;
        }

        private static bool TryGetXBounds(RectTransform rect, RectTransform reference, out float left,
            out float right)
        {
            left = 0f;
            right = 0f;
            if (rect == null || reference == null)
            {
                return false;
            }

            Vector3 a = rect.TransformPoint(new Vector3(rect.rect.xMin, rect.rect.center.y, 0f));
            Vector3 b = rect.TransformPoint(new Vector3(rect.rect.xMax, rect.rect.center.y, 0f));
            left = reference.InverseTransformPoint(a).x;
            right = reference.InverseTransformPoint(b).x;
            return true;
        }

        private static string BoundsInfo(RectTransform rect, RectTransform reference)
        {
            if (rect == null)
            {
                return "<null>";
            }

            float left;
            float right;
            if (!TryGetXBounds(rect, reference, out left, out right))
            {
                return "<no rect>";
            }

            return "left=" + left.ToString("0.0", CultureInfo.InvariantCulture) + " right=" +
                right.ToString("0.0", CultureInfo.InvariantCulture) + " center=" +
                ((left + right) * 0.5f).ToString("0.0", CultureInfo.InvariantCulture) + " w=" +
                (right - left).ToString("0.0", CultureInfo.InvariantCulture) +
                (rect.gameObject.activeInHierarchy ? "" : " (inactive)");
        }

        /// <summary>
        /// Logs the list column geometry and checks every right edge against the content right
        /// edge. Any exceeder emits a hard "PATTERN EDITOR OVERFLOW" line.
        /// </summary>
        private static void LogListMetrics(ModLog log, RectTransform reference)
        {
            RectTransform content = terminalWindow != null ? terminalWindow.ContentRoot : null;
            float contentWidth = content != null ? content.rect.width : 0f;
            float expected = (contentWidth - 2f * ListsPadding - ListsGap) / 2f;
            log.Log("  list metrics: content width=" + F(contentWidth) + " [" +
                BoundsInfo(content, reference) + "], padding=" + F(ListsPadding) + ", gap=" +
                F(ListsGap) + ", formula column=" + F(expected) + ", applied column=" +
                F(listColumnWidth) + ", row=" + F(listRowWidth));

            float contentLeft;
            float contentRight;
            bool haveRight = TryGetXBounds(content, reference, out contentLeft, out contentRight);
            string frameRightText = "?";
            if (haveRight && reference != null)
            {
                frameRightText = F(Mathf.Max(0f, reference.rect.xMax - contentRight));
            }

            log.Log("  list frame: right padding=" + frameRightText + ", clear rightPadding=" +
                F(clearRightPadding) + ", clear width=" + F(clearButtonAppliedWidth));
            LogListElement(log, "input column", inputListColumn, reference, contentRight, haveRight);
            LogListElement(log, "output column", outputListColumn, reference, contentRight, haveRight);
            LogListRows(log, "input", inputHost, reference, contentRight, haveRight);
            LogListRows(log, "output", outputHost, reference, contentRight, haveRight);
            LogListElement(log, "kind row", kindRowHost, reference, contentRight, haveRight);
            LogListElement(log, "kind dropdown", LabelRect("pattern_kind"), reference, contentRight,
                haveRight);
            LogListElement(log, "clear row", clearRowHost, reference, contentRight, haveRight);
            RectTransform clearRect = LabelRect("pattern_clear");
            LogListElement(log, "clear button", clearRect, reference, contentRight, haveRight);
            TMPro.TMP_Text clearLabel = clearRect != null
                ? clearRect.GetComponentInChildren<TMPro.TMP_Text>(true)
                : null;
            if (clearLabel != null)
            {
                LogListElement(log, "clear label", clearLabel.rectTransform, reference, contentRight,
                    haveRight);
            }
            LogListElement(log, "input scrollbar", ScrollbarStripRect(inputScroll), reference,
                contentRight, haveRight);
            LogListElement(log, "output scrollbar", ScrollbarStripRect(outputScroll), reference,
                contentRight, haveRight);
            log.Log("  list viewports: input=" + F(ListViewportWidth(inputScroll)) + ", output=" +
                F(ListViewportWidth(outputScroll)));
        }

        private static void LogListRows(ModLog log, string side, RectTransform host,
            RectTransform reference, float contentRight, bool haveRight)
        {
            if (host == null)
            {
                log.Log("  " + side + " rows: <null>");
                return;
            }

            int count = host.childCount;
            int overflow = 0;
            float maxRight = float.NegativeInfinity;
            for (int i = 0; i < count; i++)
            {
                RectTransform row = host.GetChild(i) as RectTransform;
                float left;
                float right;
                if (!TryGetXBounds(row, reference, out left, out right))
                {
                    continue;
                }

                if (right > maxRight)
                {
                    maxRight = right;
                }

                bool inside = !haveRight || right <= contentRight + 0.5f;
                if (i < 24)
                {
                    log.Log("  " + side + " row " + i.ToString() + ": " +
                        BoundsInfo(row, reference) + ", inside=" + inside);
                }

                if (!inside)
                {
                    overflow++;
                    log.Log("PATTERN EDITOR OVERFLOW: " + side + " row " + i.ToString() +
                        " right=" + F(right) + " contentRight=" + F(contentRight));
                }
            }

            string maxText = count > 0 && !float.IsNegativeInfinity(maxRight) ? F(maxRight) : "?";
            log.Log("  " + side + " rows: count=" + count.ToString() + ", maxRight=" + maxText +
                ", overflow=" + overflow.ToString());
        }

        private static void LogListElement(ModLog log, string what, RectTransform rect,
            RectTransform reference, float contentRight, bool haveRight)
        {
            if (rect == null)
            {
                log.Log("  " + what + ": <null>");
                return;
            }

            float left;
            float right;
            if (!TryGetXBounds(rect, reference, out left, out right))
            {
                log.Log("  " + what + ": <no rect>");
                return;
            }

            bool inside = !haveRight || right <= contentRight + 0.5f;
            log.Log("  " + what + ": " + BoundsInfo(rect, reference) + ", inside=" + inside);
            if (!inside)
            {
                log.Log("PATTERN EDITOR OVERFLOW: " + what + " right=" + F(right) +
                    " contentRight=" + F(contentRight));
            }
        }

        private static RectTransform ScrollbarStripRect(ScrollRect scroll)
        {
            if (scroll == null || scroll.verticalScrollbar == null)
            {
                return null;
            }

            RectTransform scrollRoot = scroll.transform as RectTransform;
            if (scrollRoot == null)
            {
                return null;
            }

            Transform cursor = scroll.verticalScrollbar.transform;
            while (cursor.parent != null && cursor.parent != scrollRoot &&
                cursor.parent != scrollRoot.parent)
            {
                cursor = cursor.parent;
            }

            RectTransform strip = cursor as RectTransform;
            if (strip != null && strip.parent == scrollRoot && strip != scroll.viewport)
            {
                return strip;
            }

            return scroll.verticalScrollbar.transform as RectTransform;
        }

        private static string F(float value)
        {
            return value.ToString("0.0", CultureInfo.InvariantCulture);
        }

        /// <summary>Proves label/slot centering: both centers are reported in window-local x.</summary>
        private static void LogSlotAlignment(ModLog log, string label, RectTransform reference,
            string labelId, GameSlotInventory slot)
        {
            RectTransform caption = LabelRect(labelId);
            RectTransform host = HostRect(slot);
            RectTransform native = SlotRect(slot);
            RectTransform frame = NativeFrameRect(slot);
            log.Log("  " + label + " slot alignment: label centerX=" +
                CenterX(caption, reference).ToString("0.0", CultureInfo.InvariantCulture) +
                ", host centerX=" +
                CenterX(host, reference).ToString("0.0", CultureInfo.InvariantCulture) +
                ", native centerX=" +
                CenterX(native, reference).ToString("0.0", CultureInfo.InvariantCulture) +
                ", frame centerX=" +
                CenterX(frame, reference).ToString("0.0", CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// First child of the native slot node: GameSlotInventory's background frame (the visible
        /// square). Used only to log the frame center against the label center.
        /// </summary>
        private static RectTransform NativeFrameRect(GameSlotInventory slot)
        {
            RectTransform rect = SlotRect(slot);
            if (rect == null || rect.childCount == 0)
            {
                return null;
            }

            return rect.GetChild(0) as RectTransform;
        }

        private static RectTransform LabelRect(string id)
        {
            if (terminalWindow == null || !terminalWindow.IsAlive || string.IsNullOrEmpty(id))
            {
                return null;
            }

            CustomUIElement element = terminalWindow.Get(id);
            return element != null && element.root != null
                ? element.root.transform as RectTransform
                : null;
        }

        private static float CenterX(RectTransform rect, RectTransform reference)
        {
            if (rect == null || reference == null)
            {
                return 0f;
            }

            Vector3 world = rect.TransformPoint(rect.rect.center);
            return reference.InverseTransformPoint(world).x;
        }

        private static void LogNode(ModLog log, string label, RectTransform rect)
        {
            if (rect == null)
            {
                log.Log("  " + label + ": <null>");
                return;
            }

            Rect r = rect.rect;
            Vector2 size = rect.sizeDelta;
            log.Log("  " + label + ": '" + (rect.name ?? "?") + "' rect " +
                r.width.ToString("0") + "x" + r.height.ToString("0") + " sizeDelta " +
                size.x.ToString("0") + "x" + size.y.ToString("0") + " children " +
                rect.childCount.ToString() + (rect.gameObject.activeInHierarchy ? "" : " INACTIVE"));
        }

        /// <summary>
        /// Structural self-check used by the F9 pattern test. Skipped (checks=0) when the window has
        /// not been opened this session; otherwise both lists must render and both native slots must
        /// exist with a live handler.
        /// </summary>
        internal static void SelfCheckPage(out string failure, out int checks)
        {
            failure = null;
            checks = 0;
            if (terminalWindow == null || !terminalWindow.IsAlive || inputHost == null ||
                outputHost == null)
            {
                return;
            }

            checks++;
            if (inputHost.childCount <= 0)
            {
                failure = "input list has no seeded row";
            }

            checks++;
            if (outputHost.childCount <= 0)
            {
                failure = failure ?? "output list has no seeded row";
            }

            checks++;
            GameSlotInventory input = InputSlot();
            RectTransform inputRect = SlotRect(input);
            if (inputRect == null || !inputRect.gameObject.activeInHierarchy)
            {
                failure = failure ?? "input pattern slot is missing";
            }

            checks++;
            GameSlotInventory output = OutputSlot();
            RectTransform outputRect = SlotRect(output);
            if (outputRect == null || !outputRect.gameObject.activeInHierarchy)
            {
                failure = failure ?? "output pattern slot is missing";
            }
        }

        // lifecycle

        /// <summary>Closes windows and drops UI handles on game load / mod disable. Items are drained.</summary>
        public static void Reset()
        {
            ClosePreview();
            CloseStandalone();
        }

        /// <summary>TerminalWindow.ClearIfCurrent / Reset: the encoder is closed with the terminal.</summary>
        public static void ClearTerminalTab(CustomUIWindow terminal)
        {
            CloseStandalone();
        }

        /// <summary>Drops every UI handle without closing a window (used by OnClose and Reset).</summary>
        private static void ClearHandles()
        {
            DrainPatternSlots();

            listsRowHost = null;
            inputHost = null;
            outputHost = null;
            slotRowHost = null;
            kindRowHost = null;
            clearRowHost = null;
            clearRightPadding = ListsPadding;
            clearButtonAppliedWidth = 0f;
            inputListColumn = null;
            outputListColumn = null;
            inputScroll = null;
            outputScroll = null;
            listRowWidth = 0f;
            listContentWidth = 0f;
            listColumnWidth = 0f;
            inputDropRect = null;
            outputDropRect = null;
            slotHost = null;
            inputRowSlots.Clear();
            outputRowSlots.Clear();
            draft = null;
            slotEventsSuppressed = false;
            cachedDragUniqueId = 0;
            cachedDragIdentifier = null;
            cachedDragFrame = -10;
        }

        private static void EnsureWatchers()
        {
            if (terminalWindow == null || terminalWindow.root == null)
            {
                return;
            }

            if (terminalWindow.root.GetComponent<PatternDragWatcher>() == null)
            {
                terminalWindow.root.AddComponent<PatternDragWatcher>();
            }
        }

        private static void SetPatternStatus(string text)
        {
            if (terminalWindow == null || !terminalWindow.IsAlive)
            {
                return;
            }

            terminalWindow.Get("pattern_status")?.SetText(text ?? string.Empty);
        }

        // real pattern slots

        private static PatternSlotHost EnsureSlotHost()
        {
            if (slotHost != null)
            {
                return slotHost;
            }

            if (terminalWindow == null || terminalWindow.root == null)
            {
                return null;
            }

            slotHost = terminalWindow.root.GetComponent<PatternSlotHost>();
            if (slotHost == null)
            {
                slotHost = terminalWindow.root.AddComponent<PatternSlotHost>();
            }

            return slotHost;
        }

        private static GameSlotInventory InputSlot()
        {
            PatternSlotHost holder = slotHost;
            return holder != null ? holder.InputSlot : null;
        }

        private static GameSlotInventory OutputSlot()
        {
            PatternSlotHost holder = slotHost;
            return holder != null ? holder.OutputSlot : null;
        }

        private static GameItem SlotItem(GameSlotInventory slot)
        {
            try
            {
                return slot != null ? slot.childItem : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static RectTransform SlotRect(GameSlotInventory slot)
        {
            try
            {
                return slot != null && slot.handler != null ? slot.handler.rectTransform : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static RectTransform HostRect(GameSlotInventory slot)
        {
            RectTransform rect = SlotRect(slot);
            return rect != null ? rect.parent as RectTransform : null;
        }

        private static bool IsPatternItem(GameItem item)
        {
            if (item == null)
            {
                return false;
            }

            try
            {
                return item.IsTag(Ae2.AE2_PATTERN_TAG) ||
                    string.Equals(item.identifier, Ae2.BLANK_PATTERN, StringComparison.Ordinal);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool IsPatternIdentifier(string identifier)
        {
            return !string.IsNullOrEmpty(identifier) &&
                string.Equals(identifier, Ae2.BLANK_PATTERN, StringComparison.Ordinal);
        }

        /// <summary>
        /// Creates one real GameSlotInventory and embeds its native render node in the 32x32 host.
        /// The slot only accepts pattern items; items are accepted/removed through the game's normal
        /// GraphUtils/SlotMarker paths, so drag-in and drag-out are native.
        /// </summary>
        private static void CreatePatternSlot(RectTransform host, bool output)
        {
            if (host == null)
            {
                return;
            }

            PatternSlotHost holder = EnsureSlotHost();
            if (holder == null)
            {
                return;
            }

            GameSlotInventory slot = new GameSlotInventory();
            slot.mayInventoryAddItemFunc = (item, inv) => IsPatternItem(item);
            slot.mayInventoryRemoveItemFunc = (item, inv) => true;
            if (output)
            {
                holder.OutputSlot = slot;
            }
            else
            {
                holder.InputSlot = slot;
            }

            RectTransform rect = slot.handler.rectTransform;
            rect.SetParent(host, false);
            // GameSlotInventory renders its background/border as children anchored at the node's
            // top-left. Align the node top-left with the host top-left (not its center), otherwise
            // the 32 px slot is drawn half a cell to the right and below the caption.
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = Vector2.zero;

            float grid = 16f;
            try
            {
                grid = Mathf.Max(1f, UISettings.current.gridSize);
            }
            catch (Exception)
            {
                grid = 16f;
            }

            // One grid cell, scaled to exactly PatternSlotViewSize square, so the node rect matches
            // the visible slot (and its hit area) instead of the prefab's default size.
            rect.sizeDelta = new Vector2(grid, grid);
            float scale = PatternSlotViewSize / grid;
            rect.localScale = new Vector3(scale, scale, 1f);

            slot.onSlotAddItemEndFunc = (item, inv, marker) => OnPatternSlotChanged(output);
            slot.onSlotRemoveItemEndFunc = (item, inv, marker) => OnPatternSlotChanged(output);
            slot.Validate();
            rect.gameObject.SetActive(true);
        }

        private static void OnPatternSlotChanged(bool output)
        {
            if (slotEventsSuppressed || terminalWindow == null || !terminalWindow.IsAlive)
            {
                return;
            }

            if (!output)
            {
                GameItem item = SlotItem(InputSlot());
                if (item != null)
                {
                    PatternReadResult read = PatternDataCodec.Read(item);
                    if (read.IsCorrupt)
                    {
                        infoKey = Ae2.UI_PATTERN_CORRUPT_KEY;
                        errorKey = null;
                    }
                    else if (read.HasData && read.Data != null)
                    {
                        draft = read.Data.Clone();
                        infoKey = Ae2.UI_PATTERN_LOAD_DONE_KEY;
                        errorKey = null;
                    }
                    else
                    {
                        // A blank in the input slot starts a fresh draft, keeping the chosen kind.
                        string kind = draft != null ? draft.kind : Ae2.PATTERN_KIND_CRAFTING;
                        draft = NewDraft();
                        draft.kind = kind;
                        infoKey = Ae2.UI_PATTERN_SLOT_BLANK_KEY;
                        errorKey = null;
                    }
                }
                else
                {
                    infoKey = null;
                    errorKey = null;
                }

                RefreshInputs();
                RefreshOutputs();
            }

            RefreshStatus();
        }

        private static string SlotStateText(GameSlotInventory slot, bool output)
        {
            GameItem item = SlotItem(slot);
            if (item == null)
            {
                return L(output
                    ? Ae2.UI_PATTERN_OUTPUT_EMPTY_KEY
                    : Ae2.UI_PATTERN_SLOT_EMPTY_KEY);
            }

            string name = DisplayNameOf(item);
            PatternReadResult read = PatternDataCodec.Read(item);
            if (read.IsCorrupt)
            {
                return L(Ae2.UI_PATTERN_SLOT_CORRUPT_KEY, name);
            }

            if (read.HasData && read.Data != null)
            {
                return L(Ae2.UI_PATTERN_SLOT_ENCODED_KEY, name);
            }

            return output ? name : L(Ae2.UI_PATTERN_SLOT_BLANK_KEY, name);
        }

        private static string DisplayNameOf(GameItem item)
        {
            if (item == null)
            {
                return string.Empty;
            }

            try
            {
                string name = item.GetDisplayName(false);
                return string.IsNullOrEmpty(name) ? item.identifier : name;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        /// <summary>
        /// Moves a blank pattern that was activated in the world into the input slot. The add callback
        /// then prepares the draft (blank) exactly like a manual drop.
        /// </summary>
        private static void MoveItemToInputSlot(int uniqueId)
        {
            GameItem item = FindItemByUniqueId(uniqueId);
            if (item == null)
            {
                infoKey = Ae2.UI_PATTERN_MISSING_ITEM_KEY;
                errorKey = null;
                RefreshStatus();
                return;
            }

            GameSlotInventory slot = InputSlot();
            if (slot == null)
            {
                infoKey = Ae2.UI_PATTERN_MISSING_ITEM_KEY;
                errorKey = null;
                RefreshStatus();
                return;
            }

            if (SlotItem(slot) != null)
            {
                errorKey = Ae2.UI_PATTERN_SLOT_OCCUPIED_KEY;
                infoKey = null;
                RefreshStatus();
                return;
            }

            if (TryAcceptAll(slot, item) != 0)
            {
                infoKey = Ae2.UI_PATTERN_MISSING_ITEM_KEY;
                errorKey = null;
                RefreshStatus();
                return;
            }

            RefreshStatus();
        }

        // draft model

        private static void EnsureDraft()
        {
            if (draft != null)
            {
                return;
            }

            draft = NewDraft();
        }

        private static PatternData NewDraft()
        {
            return new PatternData
            {
                v = Ae2.JSON_VERSION,
                kind = Ae2.PATTERN_KIND_CRAFTING,
                inputs = new List<StackSpec>(),
                outputs = new List<StackSpec>(),
                primary = 0,
            };
        }

        private static void OnKindChanged(int index)
        {
            EnsureDraft();
            draft.kind = index == 1 ? Ae2.PATTERN_KIND_PROCESSING : Ae2.PATTERN_KIND_CRAFTING;
            RefreshStatus();
        }

        private static void SyncKindDropdown()
        {
            if (terminalWindow == null || !terminalWindow.IsAlive || draft == null)
            {
                return;
            }

            CustomUIElement element = terminalWindow.Get("pattern_kind");
            if (element == null || element.dropdown == null)
            {
                return;
            }

            int index = draft.kind == Ae2.PATTERN_KIND_PROCESSING ? 1 : 0;
            if (element.dropdown.value != index)
            {
                element.dropdown.value = index; // invokes OnKindChanged with the same kind
                element.dropdown.RefreshShownValue();
            }
        }

        private static void ClearDraft()
        {
            string kind = draft != null ? draft.kind : Ae2.PATTERN_KIND_CRAFTING;
            draft = NewDraft();
            draft.kind = kind;
            infoKey = Ae2.UI_PATTERN_CLEAR_DONE_KEY;
            errorKey = null;
            RefreshInputs();
            RefreshOutputs();
            RefreshStatus();
        }

        private static void AddItemLine(string identifier, int count, bool output)
        {
            if (string.IsNullOrEmpty(identifier))
            {
                return;
            }

            AddSpec(new StackSpec { id = identifier, n = Mathf.Max(1, count), exact = false }, output);
        }

        private static void AddFluidLine(string liquidId, int microLitres, bool output)
        {
            if (string.IsNullOrEmpty(liquidId))
            {
                return;
            }

            AddSpec(new StackSpec
            {
                fluid = liquidId,
                n = Mathf.Max(1, microLitres),
                exact = false,
            }, output);
        }

        private static void AddSpec(StackSpec spec, bool output)
        {
            EnsureDraft();
            int limit = output ? Ae2.MaxPatternOutputs : Ae2.MaxPatternInputs;
            List<StackSpec> target = output ? draft.outputs : draft.inputs;
            if (target == null)
            {
                target = new List<StackSpec>();
                if (output)
                {
                    draft.outputs = target;
                }
                else
                {
                    draft.inputs = target;
                }
            }

            if (target.Count >= limit)
            {
                errorKey = output
                    ? Ae2.UI_PATTERN_REJECT_TOO_MANY_OUTPUTS_KEY
                    : Ae2.UI_PATTERN_REJECT_TOO_MANY_INPUTS_KEY;
                infoKey = null;
                RefreshStatus();
                return;
            }

            if (!PatternDataCodec.ValidateLine(spec, out string reasonKey))
            {
                errorKey = string.IsNullOrEmpty(reasonKey)
                    ? Ae2.UI_PATTERN_PICK_REJECTED_KEY
                    : reasonKey;
                infoKey = null;
                RefreshStatus();
                return;
            }

            target.Add(spec);
            if (output && target.Count == 1)
            {
                draft.primary = 0;
            }

            infoKey = Ae2.UI_PATTERN_PICK_ADDED_KEY;
            errorKey = null;
            if (output)
            {
                RefreshOutputs();
            }
            else
            {
                RefreshInputs();
            }

            RefreshStatus();
        }

        private static void OnQuantityChanged(bool output, int index, string text)
        {
            EnsureDraft();
            List<StackSpec> specs = output ? draft.outputs : draft.inputs;
            if (specs == null || index < 0 || index >= specs.Count || specs[index] == null)
            {
                return;
            }

            StackSpec spec = specs[index];
            if (!int.TryParse((text ?? string.Empty).Trim(), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out int value) || value <= 0)
            {
                errorKey = Ae2.UI_PATTERN_QTY_INVALID_KEY;
                infoKey = null;
                RefreshStatus();
                RefreshSpecList(output); // put the previous value back into the input box
                return;
            }

            if (!string.IsNullOrEmpty(spec.fluid))
            {
                long microLitres = (long)value * 1000L;
                if (microLitres > int.MaxValue)
                {
                    microLitres = int.MaxValue;
                }

                spec.n = (int)microLitres;
            }
            else
            {
                spec.n = value;
            }

            errorKey = null;
            infoKey = null;
            RefreshStatus();
        }

        private static string QuantityText(StackSpec spec)
        {
            if (spec == null)
            {
                return "1";
            }

            return !string.IsNullOrEmpty(spec.fluid)
                ? (spec.n / 1000).ToString(CultureInfo.InvariantCulture)
                : spec.n.ToString(CultureInfo.InvariantCulture);
        }

        private static void RemoveSpec(bool output, int index)
        {
            EnsureDraft();
            List<StackSpec> specs = output ? draft.outputs : draft.inputs;
            if (specs == null || index < 0 || index >= specs.Count)
            {
                return;
            }

            specs.RemoveAt(index);
            if (output)
            {
                if (specs.Count == 0)
                {
                    draft.primary = 0;
                }
                else if (draft.primary == index)
                {
                    draft.primary = Math.Min(index, specs.Count - 1);
                }
                else if (draft.primary > index)
                {
                    draft.primary--;
                }
            }

            RefreshSpecList(output);
            RefreshStatus();
        }

        private static void RefreshInputs()
        {
            SyncKindDropdown();
            RefreshSpecList(false);
        }

        private static void RefreshOutputs()
        {
            RefreshSpecList(true);
        }

        private static void RefreshSpecList(bool output)
        {
            RectTransform host = output ? outputHost : inputHost;
            if (terminalWindow == null || !terminalWindow.IsAlive || host == null ||
                CustomUIManager.Instance == null)
            {
                return;
            }

            EnsureDraft();
            if (output)
            {
                outputRowSlots.Clear();
            }
            else
            {
                inputRowSlots.Clear();
            }

            CustomUIBuilder.ClearContainer(host);
            // Rows go directly into the scroll content (which already has the vertical layout):
            // no extra column layer can grow past the measured viewport width.
            CustomUIBuilder builder =
                new CustomUIBuilder(CustomUIManager.Instance, terminalWindow, host);

            List<StackSpec> specs = output ? draft.outputs : draft.inputs;
            if (specs == null || specs.Count == 0)
            {
                AddPlaceholderRow(builder, output);
            }
            else
            {
                for (int i = 0; i < specs.Count; i++)
                {
                    AddSpecRow(builder, specs[i], i, output);
                }
            }

            ApplyRowWidths(host);
            CustomUIBuilder.RebuildLayout(host);
        }

        private static void AddSpecRow(CustomUIBuilder builder, StackSpec spec, int index, bool output)
        {
            if (spec == null)
            {
                return;
            }

            bool fluid = !string.IsNullOrEmpty(spec.fluid);
            builder.BeginRow(SpecRowSpacing);
            ApplySpecRowLayout(builder.CurrentContainer);

            Sprite icon = fluid ? UiKit.FluidIcon() : ItemIcon(spec.id);
            builder.AddImage(icon, SpecSlotSize, SpecSlotSize);
            if (fluid)
            {
                Liquid liquid = CellStore.FindLiquid(spec.fluid);
                builder.Last?.SetImageColor(UiKit.ColorFromHex(liquid?.color, Color.white));
            }
            else if (icon == null)
            {
                builder.Last?.SetImageColor(SpecSlotColor);
            }

            builder.Last?.SetTooltip(L(Ae2.UI_PATTERN_CLICK_ADD_KEY));
            RegisterRowSlot(builder.Last, output, index);

            builder.AddLabel(PatternDataCodec.DisplayName(spec));
            MakeFlexibleWidth(builder.Last);

            int capturedIndex = index;
            builder.AddInput(string.Empty, QuantityText(spec),
                text => OnQuantityChanged(output, capturedIndex, text), null, null);
            builder.Last?.SetFixedWidth(QuantityWidth);
            builder.Last?.SetTooltip(fluid
                ? UiKit.FormatExactFluid(spec.n)
                : "×" + UiKit.FormatExactCount(spec.n));

            builder.AddButton("×", () => RemoveSpec(output, capturedIndex), id: null);
            builder.Last?.SetFixedWidth(SpecDeleteWidth);
            builder.Last?.SetTooltip(L(Ae2.UI_PATTERN_REMOVE_KEY));
            builder.End();
        }

        /// <summary>
        /// Seed row shown when a list has no lines. UI-only; the draft keeps no invalid line, so
        /// encode/validation never sees an empty spec. Dropping on its slot adds the first line.
        /// </summary>
        private static void AddPlaceholderRow(CustomUIBuilder builder, bool output)
        {
            builder.BeginRow(SpecRowSpacing);
            ApplySpecRowLayout(builder.CurrentContainer);

            RectTransform emptySlot = CreateEmptySlotFrame(builder.CurrentContainer);
            RegisterRowSlot(emptySlot, output, -1);
            CustomUIElement emptyTarget = CustomUIElement.Bind(emptySlot.gameObject, null);
            emptyTarget?.SetTooltip(L(Ae2.UI_PATTERN_CLICK_ADD_KEY));

            builder.AddLabel(L(output
                ? Ae2.UI_PATTERN_EMPTY_OUTPUTS_KEY
                : Ae2.UI_PATTERN_EMPTY_INPUTS_KEY));
            MakeFlexibleWidth(builder.Last);

            builder.AddLabel("1");
            builder.Last?.SetFixedWidth(QuantityWidth);

            builder.AddButton("×", NoOp, id: null);
            builder.Last?.SetFixedWidth(SpecDeleteWidth);
            builder.End();
        }

        private static void ApplySpecRowLayout(RectTransform row)
        {
            if (row == null)
            {
                return;
            }

            LayoutElement rowLayout = EnsureLayoutElement(row);
            rowLayout.minHeight = SpecRowHeight;
            rowLayout.preferredHeight = SpecRowHeight;
            rowLayout.flexibleHeight = 0f;
            if (listRowWidth > 1f)
            {
                rowLayout.minWidth = listRowWidth;
                rowLayout.preferredWidth = listRowWidth;
                rowLayout.flexibleWidth = 0f;
            }
            else
            {
                rowLayout.flexibleWidth = 1f;
            }
        }

        /// <summary>
        /// Placeholder row target: a fake empty inventory slot, 32x32. Base-game sprites are used when
        /// available (tanBorder frame + blackSquare fill); otherwise two nested null-sprite Images
        /// draw a light border and a dark fill. It is not an icon and is replaced by the real item
        /// icon as soon as a spec exists.
        /// </summary>
        private static RectTransform CreateEmptySlotFrame(Transform parent)
        {
            Sprite borderSprite = null;
            Sprite fillSprite = null;
            try
            {
                RenderHandler render = RenderHandler.current;
                if (render != null)
                {
                    borderSprite = render.tanBorder;
                    fillSprite = render.blackSquare;
                }
            }
            catch (Exception)
            {
                borderSprite = null;
                fillSprite = null;
            }

            GameObject root = new GameObject("pattern_empty_slot",
                typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            RectTransform rect = root.GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            LayoutElement layout = root.GetComponent<LayoutElement>();
            layout.minWidth = SpecSlotSize;
            layout.preferredWidth = SpecSlotSize;
            layout.minHeight = SpecSlotSize;
            layout.preferredHeight = SpecSlotSize;
            layout.flexibleWidth = 0f;
            layout.flexibleHeight = 0f;

            Image outer = root.GetComponent<Image>();
            outer.sprite = borderSprite;
            outer.color = borderSprite != null ? Color.white : new Color(0.75f, 0.75f, 0.78f, 1f);
            outer.raycastTarget = false;

            GameObject fillObject = new GameObject("fill",
                typeof(RectTransform), typeof(Image));
            RectTransform fill = fillObject.GetComponent<RectTransform>();
            fill.SetParent(rect, false);
            fill.anchorMin = new Vector2(0.5f, 0.5f);
            fill.anchorMax = new Vector2(0.5f, 0.5f);
            fill.pivot = new Vector2(0.5f, 0.5f);
            fill.anchoredPosition = Vector2.zero;
            fill.sizeDelta = new Vector2(SpecSlotSize - 4f, SpecSlotSize - 4f);

            Image inner = fillObject.GetComponent<Image>();
            inner.sprite = fillSprite;
            inner.color = fillSprite != null ? Color.white : new Color(0.12f, 0.12f, 0.14f, 1f);
            inner.raycastTarget = false;
            return rect;
        }

        private static void RegisterRowSlot(RectTransform rect, bool output, int index)
        {
            if (rect == null)
            {
                return;
            }

            RowSlotTarget target = new RowSlotTarget { Rect = rect, Index = index };
            if (output)
            {
                outputRowSlots.Add(target);
            }
            else
            {
                inputRowSlots.Add(target);
            }
        }

        private static void RegisterRowSlot(CustomUIElement element, bool output, int index)
        {
            RectTransform rect = element != null && element.root != null
                ? element.root.transform as RectTransform
                : null;
            RegisterRowSlot(rect, output, index);
        }

        private static Sprite ItemIcon(string identifier)
        {
            string[] visual = PatternDataCodec.ItemVisual(identifier);
            if (visual == null || visual.Length < 2)
            {
                return null;
            }

            return UiKit.IconFor(identifier, visual[0], visual[1]);
        }

        // encode

        private static void Encode()
        {
            EnsureDraft();
            if (!PatternDataCodec.Validate(draft, out string reasonKey))
            {
                errorKey = string.IsNullOrEmpty(reasonKey)
                    ? Ae2.UI_PATTERN_ENCODE_FAILED_KEY
                    : reasonKey;
                infoKey = null;
                RefreshStatus();
                return;
            }

            GameSlotInventory input = InputSlot();
            GameSlotInventory output = OutputSlot();
            if (input == null || output == null)
            {
                errorKey = Ae2.UI_PATTERN_ENCODE_FAILED_KEY;
                infoKey = null;
                RefreshStatus();
                return;
            }

            if (SlotItem(output) != null)
            {
                errorKey = Ae2.UI_PATTERN_SLOT_OCCUPIED_KEY;
                infoKey = null;
                RefreshStatus();
                return;
            }

            GameItem source = SlotItem(input);
            if (source != null)
            {
                PatternReadResult read = PatternDataCodec.Read(source);
                if (read.IsCorrupt)
                {
                    errorKey = Ae2.UI_PATTERN_CORRUPT_KEY;
                    infoKey = null;
                    RefreshStatus();
                    return;
                }
            }
            else
            {
                source = TakeBlankForEncoding();
                if (source == null)
                {
                    errorKey = Ae2.UI_PATTERN_NO_BLANK_ANYWHERE_KEY;
                    infoKey = null;
                    RefreshStatus();
                    return;
                }
            }

            int units;
            try
            {
                units = source.unitCount;
            }
            catch (Exception)
            {
                units = 1;
            }

            if (units > 1)
            {
                GameItem encoded = CreateBlankItem();
                if (encoded == null)
                {
                    errorKey = Ae2.UI_PATTERN_CREATE_FAILED_KEY;
                    infoKey = null;
                    RefreshStatus();
                    return;
                }

                if (!WriteDraft(encoded))
                {
                    PreserveItem(encoded);
                    return;
                }

                int moved = MoveToSlot(output, encoded);
                if (moved == 0 || moved == 1)
                {
                    try
                    {
                        source.SetAmount(source.unitCount - 1);
                    }
                    catch (Exception)
                    {
                        // The source vanished meanwhile; the encoded item still exists.
                    }
                }

                if (moved != 0)
                {
                    FinishEncodeElsewhere(moved);
                    return;
                }
            }
            else
            {
                if (!WriteDraft(source))
                {
                    PreserveOrphan(source);
                    return;
                }

                int moved = MoveToSlot(output, source);
                if (moved != 0)
                {
                    FinishEncodeElsewhere(moved);
                    return;
                }
            }

            draft = NewDraft();
            errorKey = null;
            infoKey = Ae2.UI_PATTERN_ENCODE_DONE_KEY;
            RefreshInputs();
            RefreshOutputs();
            RefreshStatus();
        }

        private static void FinishEncodeElsewhere(int moved)
        {
            draft = NewDraft();
            if (moved == 1)
            {
                // The encoded item could not enter the output slot and was preserved elsewhere
                // (backpack / AE network): the data is safe, the slot is simply empty.
                infoKey = Ae2.UI_PATTERN_OUTPUT_TAKEN_KEY;
                errorKey = null;
            }
            else
            {
                infoKey = null;
                errorKey = Ae2.UI_PATTERN_ENCODE_FAILED_KEY;
            }

            RefreshInputs();
            RefreshOutputs();
            RefreshStatus();
        }

        private static bool WriteDraft(GameItem item)
        {
            if (item == null)
            {
                errorKey = Ae2.UI_PATTERN_MISSING_ITEM_KEY;
                infoKey = null;
                RefreshStatus();
                return false;
            }

            if (!PatternDataCodec.TryWrite(item, draft, out string writeReason))
            {
                errorKey = string.IsNullOrEmpty(writeReason)
                    ? Ae2.UI_PATTERN_ENCODE_FAILED_KEY
                    : writeReason;
                infoKey = null;
                RefreshStatus();
                return false;
            }

            PatternItem.ApplyEncodedIdentity(item);
            return true;
        }

        /// <summary>0 = accepted by the slot, 1 = preserved elsewhere, 2 = could not be preserved.</summary>
        private static int MoveToSlot(GameSlotInventory slot, GameItem item)
        {
            if (slot != null && item != null && TryAcceptAll(slot, item) == 0)
            {
                return 0;
            }

            return PreserveItem(item) ? 1 : 2;
        }

        private static GameItem TakeBlankForEncoding()
        {
            // AE network first (patterns are stored there), backpack second.
            GameItem fromNetwork = TakeBlankFromNetwork();
            if (fromNetwork != null)
            {
                return fromNetwork;
            }

            return FindBlankInBackpack();
        }

        private static GameItem TakeBlankFromNetwork()
        {
            try
            {
                NetworkStorage network = NetworkStorage.Current;
                network.Invalidate();
                network.Rebuild();
                foreach (ItemVariantView variant in network.ItemVariants())
                {
                    if (variant == null || !string.Equals(variant.Id, Ae2.BLANK_PATTERN,
                            StringComparison.Ordinal) || variant.Count <= 0 || variant.Sample == null)
                    {
                        continue;
                    }

                    // Encoded and corrupt patterns share the blank identifier; only take a genuinely
                    // blank variant so an encoded pattern is never overwritten by the encoder.
                    PatternReadResult sample = PatternDataCodec.ReadSnapshot(variant.Sample);
                    if (sample.HasData || sample.IsCorrupt)
                    {
                        continue;
                    }

                    if (!network.TryExtractItem(variant.Id, variant.StateKey, 1,
                            out List<(ItemSnapshot, int)> removed) || removed.Count == 0)
                    {
                        return null;
                    }

                    ItemSnapshot snapshot = removed[0].Item1;
                    GameItem item = null;
                    try
                    {
                        item = SnapshotCodec.Restore(snapshot);
                    }
                    catch (Exception)
                    {
                        item = null;
                    }

                    if (item == null)
                    {
                        network.TryInsertItem(snapshot, 1, out _); // never lose the entry
                        return null;
                    }

                    // Defensive: if the extracted unit somehow carries data, preserve it untouched.
                    PatternReadResult check = PatternDataCodec.Read(item);
                    if (check.HasData || check.IsCorrupt)
                    {
                        PreserveItem(item);
                        return null;
                    }

                    item.SetAmount(1);
                    return item;
                }
            }
            catch (Exception)
            {
                // Fall through to the backpack.
            }

            return null;
        }

        private static GameItem FindBlankInBackpack()
        {
            GameInventory backpack = BackpackInventory();
            if (backpack == null)
            {
                return null;
            }

            List<GameItem> items;
            try
            {
                items = backpack.childItems;
            }
            catch (Exception)
            {
                return null;
            }

            if (items == null)
            {
                return null;
            }

            foreach (GameItem item in items)
            {
                if (item == null || item.unitCount <= 0)
                {
                    continue;
                }

                try
                {
                    if (!string.Equals(item.identifier, Ae2.BLANK_PATTERN, StringComparison.Ordinal) ||
                        !item.IsTag(Ae2.AE2_PATTERN_TAG))
                    {
                        continue;
                    }

                    PatternReadResult read = PatternDataCodec.Read(item);
                    if (!read.HasData && !read.IsCorrupt)
                    {
                        return item;
                    }
                }
                catch (Exception)
                {
                    // Next candidate.
                }
            }

            return null;
        }

        // slot drain / item safety

        /// <summary>
        /// Moves slot items to the backpack (or the AE network) on close/reset. Never destroys an item
        /// before its data is stored somewhere reachable; event callbacks stay suppressed.
        /// </summary>
        private static void DrainPatternSlots()
        {
            if (slotHost == null)
            {
                return;
            }

            slotEventsSuppressed = true;
            try
            {
                GameItem input = SlotItem(InputSlot());
                if (input != null)
                {
                    PreserveItem(input);
                }

                GameItem output = SlotItem(OutputSlot());
                if (output != null)
                {
                    PreserveItem(output);
                }
            }
            catch (Exception)
            {
                // Best effort: the window is going away regardless.
            }
            finally
            {
                slotEventsSuppressed = false;
            }
        }

        private static void PreserveOrphan(GameItem item)
        {
            if (item == null)
            {
                return;
            }

            try
            {
                if (item.parentInventory != null)
                {
                    return;
                }
            }
            catch (Exception)
            {
                return;
            }

            PreserveItem(item);
        }

        /// <summary>
        /// Puts the item into the backpack; if that fails, stores an ItemSnapshot in the AE network and
        /// only then removes the live object. Returns true when the item's data is reachable.
        /// </summary>
        private static bool PreserveItem(GameItem item)
        {
            if (item == null)
            {
                return true;
            }

            GameInventory backpack = BackpackInventory();
            if (backpack != null)
            {
                try
                {
                    if (GraphUtils.TryAcceptAll(backpack, item) == 0)
                    {
                        return true;
                    }
                }
                catch (Exception)
                {
                    // Fall through to the network.
                }
            }

            try
            {
                int amount = item.unitCount;
                ItemSnapshot snapshot = SnapshotCodec.Capture(item);
                if (snapshot == null || amount <= 0)
                {
                    return false;
                }

                NetworkStorage network = NetworkStorage.Current;
                if (!network.TryInsertItem(snapshot, amount, out int inserted))
                {
                    return false;
                }

                if (inserted < amount)
                {
                    // Partial insert: roll exactly those units back out so the live item keeps every
                    // unit it had (the network returns to its previous state).
                    if (inserted > 0)
                    {
                        try
                        {
                            network.TryExtractItem(snapshot.identifier,
                                CellStore.VariantKey(snapshot), inserted, out _);
                        }
                        catch (Exception)
                        {
                            // The rollback is best effort; never destroy the live item either way.
                        }
                    }

                    return false;
                }
            }
            catch (Exception)
            {
                return false;
            }

            try
            {
                GameInventory parent = item.parentInventory;
                if (parent != null)
                {
                    parent.Expel(item);
                }
            }
            catch (Exception)
            {
                // The snapshot is in the network; the stale live object is destroyed below.
            }

            DestroyItem(item);
            return true;
        }

        // terminal-grid drag-in

        /// <summary>
        /// Called by TerminalWindow.ResolveFluidPending while the player carries a right-clicked
        /// liquid: a release over an encoder row/empty list box appends (or replaces that row with) a
        /// fluid line at the default 1000 mL. Returns true when the encoder consumed the click, so the
        /// terminal does not treat it as a container fill or a cancel. Releases over the two native
        /// pattern slots return false and keep the terminal's normal handling.
        /// </summary>
        internal static bool TryAcceptFluidPending(string liquidId, Vector2 screenPosition)
        {
            if (string.IsNullOrEmpty(liquidId) || terminalWindow == null || !terminalWindow.IsAlive ||
                CustomUIManager.Instance == null)
            {
                return false;
            }

            if (IsOver(SlotRect(InputSlot()), screenPosition) ||
                IsOver(SlotRect(OutputSlot()), screenPosition))
            {
                return false;
            }

            bool overRow = IsOverRow(inputRowSlots, screenPosition) ||
                IsOverRow(outputRowSlots, screenPosition);
            if (!overRow && !IsOver(inputDropRect, screenPosition) &&
                !IsOver(outputDropRect, screenPosition))
            {
                return false;
            }

            DropLine(screenPosition, liquidId, true, FluidPickAmountUL);
            return true;
        }

        /// <summary>
        /// Called by TerminalItemDrag before its default extraction. Returns true when the release was
        /// over an encoder list/row and was consumed. Over the two native pattern slots it returns false
        /// so the default extraction path can insert the restored item through GraphUtils (a real,
        /// native drop into the GameSlotInventory).
        /// </summary>
        internal static bool TryAcceptTerminalDrag(ItemVariantView variant, Vector2 screenPosition)
        {
            if (variant == null || terminalWindow == null || !terminalWindow.IsAlive ||
                CustomUIManager.Instance == null)
            {
                return false;
            }

            if (IsOver(SlotRect(InputSlot()), screenPosition) ||
                IsOver(SlotRect(OutputSlot()), screenPosition))
            {
                return false;
            }

            bool overRow = IsOverRow(inputRowSlots, screenPosition) ||
                IsOverRow(outputRowSlots, screenPosition);
            bool overInput = IsOver(inputDropRect, screenPosition);
            bool overOutput = IsOver(outputDropRect, screenPosition);
            if (!overRow && !overInput && !overOutput)
            {
                return false;
            }

            if (IsPatternIdentifier(variant.Id))
            {
                infoKey = Ae2.UI_PATTERN_DROP_HINT_KEY;
                errorKey = null;
                RefreshStatus();
                return true;
            }

            bool fluid = false;
            string liquidId = null;
            GameItem probe = null;
            try
            {
                probe = SnapshotCodec.Restore(variant.Sample);
                if (probe != null)
                {
                    fluid = TryReadFluid(probe, out liquidId);
                }
            }
            catch (Exception)
            {
                fluid = false;
                liquidId = null;
            }
            finally
            {
                if (probe != null)
                {
                    DestroyItem(probe); // transient probe clone; the network entry is untouched
                }
            }

            if (fluid && !string.IsNullOrEmpty(liquidId))
            {
                DropLine(screenPosition, liquidId, true, FluidPickAmountUL);
            }
            else
            {
                DropLine(screenPosition, variant.Id, false, 0);
            }

            return true;
        }

        private static bool IsOverRow(List<RowSlotTarget> targets, Vector2 position)
        {
            for (int i = 0; i < targets.Count; i++)
            {
                if (IsOver(targets[i].Rect, position))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Routes a drop to the row under the cursor (replace that row) or, failing that, appends a
        /// line to the list under the cursor.
        /// </summary>
        private static void DropLine(Vector2 position, string identifier, bool fluid, int microLitres)
        {
            if (string.IsNullOrEmpty(identifier))
            {
                infoKey = Ae2.UI_PATTERN_DROP_HINT_KEY;
                errorKey = null;
                RefreshStatus();
                return;
            }

            if (TryReplaceRow(inputRowSlots, false, position, identifier, fluid, microLitres) ||
                TryReplaceRow(outputRowSlots, true, position, identifier, fluid, microLitres))
            {
                return;
            }

            if (IsOver(inputDropRect, position))
            {
                if (fluid)
                {
                    AddFluidLine(identifier, microLitres, false);
                }
                else
                {
                    AddItemLine(identifier, 1, false);
                }

                return;
            }

            if (IsOver(outputDropRect, position))
            {
                if (fluid)
                {
                    AddFluidLine(identifier, microLitres, true);
                }
                else
                {
                    AddItemLine(identifier, 1, true);
                }

                return;
            }

            infoKey = Ae2.UI_PATTERN_DROP_HINT_KEY;
            errorKey = null;
            RefreshStatus();
        }

        private static bool TryReplaceRow(List<RowSlotTarget> targets, bool output, Vector2 position,
            string identifier, bool fluid, int microLitres)
        {
            for (int i = 0; i < targets.Count; i++)
            {
                if (!IsOver(targets[i].Rect, position))
                {
                    continue;
                }

                EnsureDraft();
                List<StackSpec> specs = output ? draft.outputs : draft.inputs;
                int index = targets[i].Index;
                if (index < 0 || specs == null || index >= specs.Count)
                {
                    if (fluid)
                    {
                        AddFluidLine(identifier, microLitres, output);
                    }
                    else
                    {
                        AddItemLine(identifier, 1, output);
                    }

                    return true;
                }

                StackSpec spec = fluid
                    ? new StackSpec { fluid = identifier, n = Mathf.Max(1, microLitres), exact = false }
                    : new StackSpec { id = identifier, n = 1, exact = false };
                if (!PatternDataCodec.ValidateLine(spec, out string reasonKey))
                {
                    errorKey = string.IsNullOrEmpty(reasonKey)
                        ? Ae2.UI_PATTERN_PICK_REJECTED_KEY
                        : reasonKey;
                    infoKey = null;
                    RefreshStatus();
                    return true;
                }

                specs[index] = spec;
                infoKey = Ae2.UI_PATTERN_PICK_ADDED_KEY;
                errorKey = null;
                RefreshSpecList(output);
                RefreshStatus();
                return true;
            }

            return false;
        }

        // real game-item drag

        /// <summary>
        /// Called by PatternDragWatcher.Update. Observes the game's own item drag without moving
        /// anything: it caches the dragged item's uniqueId/identifier while ItemMouseDragHandler
        /// reports a drag, then on mouse-up routes a release over a row slot / list. Releases over the
        /// two native pattern slots are ignored (the native drop already handled them).
        /// </summary>
        internal static void TickDragWatcher()
        {
            if (terminalWindow == null || !terminalWindow.IsAlive)
            {
                cachedDragUniqueId = 0;
                cachedDragIdentifier = null;
                return;
            }

            SuppressStoreHover();

            ItemMouseDragHandler handler = ItemMouseDragHandler.current;
            bool dragging = false;
            GameItem held = null;
            try
            {
                dragging = handler != null && handler.IsDraggingItem;
                held = dragging ? handler.GetCurrentItem() : null;
            }
            catch (Exception)
            {
                dragging = false;
                held = null;
            }

            if (dragging && held != null)
            {
                cachedDragUniqueId = PatternItem.SafeUniqueId(held);
                cachedDragIdentifier = held.identifier;
                cachedDragFrame = Time.frameCount;
            }

            bool released = false;
            try
            {
                released = Input.GetMouseButtonUp(0) || Input.GetMouseButtonUp(1);
            }
            catch (Exception)
            {
                released = false;
            }

            if (!released)
            {
                return;
            }

            bool recent = cachedDragUniqueId != 0 && Time.frameCount - cachedDragFrame <= 2;
            if (!recent)
            {
                cachedDragUniqueId = 0;
                cachedDragIdentifier = null;
                return;
            }

            Vector2 position = Input.mousePosition;

            if (IsOver(SlotRect(InputSlot()), position) ||
                IsOver(SlotRect(OutputSlot()), position))
            {
                // A real native drop: UncheckedAccept already fired the add callback.
                cachedDragUniqueId = 0;
                cachedDragIdentifier = null;
                return;
            }

            GameItem item = FindItemByUniqueId(cachedDragUniqueId);
            if (item != null)
            {
                if (IsPatternItem(item))
                {
                    cachedDragUniqueId = 0;
                    cachedDragIdentifier = null;
                    return;
                }

                if (TryReadFluid(item, out string liquidId))
                {
                    DropLine(position, liquidId, true, FluidPickAmountUL);
                }
                else
                {
                    DropLine(position, SafeIdentifier(item), false, 0);
                }
            }
            else if (!string.IsNullOrEmpty(cachedDragIdentifier) &&
                !IsPatternIdentifier(cachedDragIdentifier))
            {
                DropLine(position, cachedDragIdentifier, false, 0);
            }

            cachedDragUniqueId = 0;
            cachedDragIdentifier = null;
        }

        /// <summary>
        /// The encoder is a paper window and therefore carries StoreUI, so StoreUIManager marks the
        /// cursor as hovering store UI and ItemMouseDragHandler would refuse to start a native drag out
        /// of a slot. While the cursor is over one of the real pattern slots (and no drag is active)
        /// that flag is cleared every frame (public field, no reflection). Drops into the slots are
        /// native GameInventory drops and do not depend on this flag.
        /// </summary>
        internal static void SuppressStoreHover()
        {
            if (terminalWindow == null || !terminalWindow.IsAlive)
            {
                return;
            }

            try
            {
                StoreUIManager manager = StoreUIManager.Instance;
                if (manager == null || !manager.hoveringStoreUI)
                {
                    return;
                }

                ItemMouseDragHandler drag = ItemMouseDragHandler.current;
                if (drag != null && drag.IsDraggingItem)
                {
                    return;
                }

                Vector2 position = Input.mousePosition;
                if (IsOver(SlotRect(InputSlot()), position) ||
                    IsOver(SlotRect(OutputSlot()), position))
                {
                    manager.hoveringStoreUI = false;
                }
            }
            catch (Exception)
            {
                // Hover suppression is best effort; the drag itself still works if it starts.
            }
        }

        private static bool TryReadFluid(GameItem item, out string liquidId)
        {
            liquidId = null;
            if (item == null)
            {
                return false;
            }

            try
            {
                if (!item.IsTag(WaterHelper.LIQUID_CONTAINER_TAG))
                {
                    return false;
                }

                int[] parts = WaterHelper.GetLiquidParts(item);
                if (parts == null || Liquid.Liquids == null)
                {
                    return false;
                }

                for (int i = 0; i < parts.Length; i++)
                {
                    if (parts[i] <= 0 || i >= Liquid.Liquids.Count)
                    {
                        continue;
                    }

                    Liquid liquid = Liquid.Liquids[i];
                    if (liquid != null && !string.IsNullOrEmpty(liquid.identifier))
                    {
                        liquidId = liquid.identifier;
                        return true;
                    }
                }
            }
            catch (Exception)
            {
                liquidId = null;
            }

            return false;
        }

        private static string SafeIdentifier(GameItem item)
        {
            try
            {
                return item != null ? item.identifier : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool IsOver(RectTransform rect, Vector2 screenPosition)
        {
            if (rect == null || !rect.gameObject.activeInHierarchy)
            {
                return false;
            }

            try
            {
                Canvas canvas = rect.GetComponentInParent<Canvas>();
                Camera camera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay
                    ? canvas.worldCamera
                    : null;
                return RectTransformUtility.RectangleContainsScreenPoint(rect, screenPosition, camera);
            }
            catch (Exception)
            {
                return false;
            }
        }

        // status

        private static void RefreshStatus()
        {
            if (terminalWindow == null || !terminalWindow.IsAlive)
            {
                return;
            }

            string text;
            if (!string.IsNullOrEmpty(errorKey))
            {
                text = L(errorKey);
            }
            else if (!string.IsNullOrEmpty(infoKey))
            {
                text = L(infoKey);
            }
            else
            {
                EnsureDraft();
                text = PatternDataCodec.Summary(draft);
                if (string.IsNullOrEmpty(text))
                {
                    text = L(Ae2.UI_PATTERN_DROP_HINT_KEY);
                }
            }

            SetPatternStatus(text);
        }

        // reset / preview

        /// <summary>In-place reset used by the preview (keeps the item, clears its data).</summary>
        private static void ResetPattern(int uniqueId)
        {
            GameItem item = FindItemByUniqueId(uniqueId);
            if (item == null)
            {
                infoKey = Ae2.UI_PATTERN_MISSING_ITEM_KEY;
                errorKey = null;
                RefreshStatus();
                return;
            }

            bool cleared = PatternItem.ResetToBlank(item);
            if (!cleared)
            {
                infoKey = null;
                errorKey = Ae2.UI_PATTERN_RESET_FAILED_KEY;
                RefreshStatus();
                return;
            }

            errorKey = null;
            infoKey = Ae2.UI_PATTERN_RESET_DONE_KEY;
            RefreshStatus();

            if (previewUniqueId == uniqueId && previewWindow != null && previewWindow.IsAlive)
            {
                BuildPreview(item); // rebuild the open preview as a blank pattern
            }
        }

        public static void OpenEditor(int uniqueId)
        {
            if (uniqueId == 0)
            {
                infoKey = Ae2.UI_PATTERN_MISSING_ITEM_KEY;
                errorKey = null;
                SetPatternStatus(L(Ae2.UI_PATTERN_MISSING_ITEM_KEY));
                return;
            }

            if (!TerminalWindow.IsOpen)
            {
                TerminalWindow.Open();
            }

            if (!TerminalWindow.IsOpen)
            {
                SetPatternStatus(L(Ae2.UI_PATTERN_MISSING_ITEM_KEY));
                return;
            }

            TerminalWindow.SelectPatternsTab();
            if (terminalWindow == null || !terminalWindow.IsAlive)
            {
                SetPatternStatus(L(Ae2.UI_PATTERN_MISSING_ITEM_KEY));
                return;
            }

            draft = NewDraft(); // activating a blank opens a fresh draft
            PopulatePatternPage();
            MoveItemToInputSlot(uniqueId);
        }

        /// <summary>Read-only preview / 配置 window for an encoded (or corrupt) pattern.</summary>
        public static void OpenPreview(int uniqueId)
        {
            if (uniqueId == 0 || CustomUIManager.Instance == null)
            {
                SetPatternStatus(L(Ae2.UI_PATTERN_MISSING_ITEM_KEY));
                return;
            }

            GameItem item = FindItemByUniqueId(uniqueId);
            if (item == null)
            {
                SetPatternStatus(L(Ae2.UI_PATTERN_MISSING_ITEM_KEY));
                return;
            }

            previewUniqueId = uniqueId;
            BuildPreview(item);
        }

        private static void BuildPreview(GameItem item)
        {
            PatternReadResult read = PatternDataCodec.Read(item);
            CustomUIBuilder builder = CustomUIManager.Window(Ae2.PATTERN_PREVIEW_WINDOW_ID,
                L(Ae2.UI_PATTERN_PREVIEW_TITLE_KEY), CustomUIManager.LAYER_PAPER);
            if (builder == null)
            {
                return;
            }

            CustomUIWindow opened = builder.Handle;
            previewWindow = opened;
            builder.SetSize(PreviewWidth, PreviewHeight)
                .SetDraggable(true)
                .Center();
            builder.OnClose(() => ClearPreviewIfCurrent(opened));

            string name = item.GetDisplayName(false);
            if (!string.IsNullOrEmpty(name))
            {
                builder.AddHeader(name);
            }

            if (read.IsCorrupt)
            {
                builder.AddWarning(L(Ae2.UI_PATTERN_CORRUPT_KEY));
            }
            else if (!read.HasData || read.Data == null)
            {
                builder.AddLabel(L(Ae2.UI_PATTERN_BLANK_HINT_KEY));
            }
            else
            {
                PatternData data = read.Data;
                builder.AddLabel(L(Ae2.UI_PATTERN_TOOLTIP_KIND_KEY,
                    PatternDataCodec.KindLabel(data.kind)));

                if (data.outputs != null && data.outputs.Count > 0)
                {
                    StackSpec primary = data.outputs[PatternDataCodec.PrimaryIndex(data)];
                    builder.AddLabel(L(Ae2.UI_PATTERN_TOOLTIP_PRIMARY_KEY,
                        PatternDataCodec.FormatSpec(primary, true, true, true)));
                }

                int inputCount = data.inputs != null ? data.inputs.Count : 0;
                int outputCount = data.outputs != null ? data.outputs.Count : 0;
                builder.AddLabel(L(Ae2.UI_PATTERN_TOOLTIP_COUNTS_KEY,
                    inputCount.ToString("N0", CultureInfo.InvariantCulture),
                    outputCount.ToString("N0", CultureInfo.InvariantCulture)));

                builder.AddSeparator();
                builder.AddLabel(L(Ae2.UI_PATTERN_INPUTS_LABEL_KEY));
                if (data.inputs != null)
                {
                    foreach (StackSpec spec in data.inputs)
                    {
                        builder.AddLabel(PatternDataCodec.FormatSpec(spec, false, false, true));
                    }
                }

                builder.AddSeparator();
                builder.AddLabel(L(Ae2.UI_PATTERN_OUTPUTS_LABEL_KEY));
                if (data.outputs != null)
                {
                    int primaryIndex = PatternDataCodec.PrimaryIndex(data);
                    for (int i = 0; i < data.outputs.Count; i++)
                    {
                        builder.AddLabel(PatternDataCodec.FormatSpec(
                            data.outputs[i], i == primaryIndex, true, true));
                    }
                }
            }

            builder.AddSeparator();
            if (read.HasData || read.IsCorrupt)
            {
                builder.AddButton(L(Ae2.UI_PATTERN_RESET_KEY),
                    () => ResetPattern(previewUniqueId), "pattern_preview_reset");
            }

            builder.AddButton(L(Ae2.UI_PATTERN_CLOSE_KEY), ClosePreview, "pattern_preview_close");

            builder.Show();
            CustomUIBuilder.RebuildLayout(opened.Rect);
        }

        private static void ClosePreview()
        {
            CustomUIWindow old = previewWindow;
            previewWindow = null;
            previewUniqueId = 0;
            if (old != null && old.IsAlive)
            {
                try
                {
                    old.Close();
                }
                catch (Exception)
                {
                    // The manager may already be tearing down with the scene.
                }
            }
        }

        private static void ClearPreviewIfCurrent(CustomUIWindow opened)
        {
            if (!ReferenceEquals(previewWindow, opened))
            {
                return;
            }

            previewWindow = null;
            previewUniqueId = 0;
        }

        // helpers

        private static GameInventory BackpackInventory()
        {
            try
            {
                EmporiumEntry entry = EmporiumEntry.Instance;
                return entry != null ? entry.invElement : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static int TryAcceptAll(GameInventory inventory, GameItem item)
        {
            try
            {
                return GraphUtils.TryAcceptAll(inventory, item); // 192677: leftover units
            }
            catch (Exception)
            {
                return 1;
            }
        }

        private static GameItem CreateBlankItem()
        {
            try
            {
                return DirectoryMaster.Item(Ae2.BLANK_PATTERN); // fresh uniqueId + ownership
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void DestroyItem(GameItem item)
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
                // Never mask the status message.
            }
        }

        private static GameItem FindItemByUniqueId(int uniqueId)
        {
            if (uniqueId == 0 || PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                return null;
            }

            List<GameItem> all;
            try
            {
                all = PlayerStore.Instance.FindAllItem();
            }
            catch (Exception)
            {
                return null;
            }

            if (all == null)
            {
                return null;
            }

            foreach (GameItem item in all)
            {
                if (item == null)
                {
                    continue;
                }

                try
                {
                    if (item.uniqueId == uniqueId)
                    {
                        return item;
                    }
                }
                catch (Exception)
                {
                    // Destroyed item in the scan list.
                }
            }

            return null;
        }

        private static void NoOp()
        {
        }

        private static string L(string key, params object[] args)
        {
            return ModHelper.GetLocalized(Ae2.MOD_ID, key, args);
        }
    }

    /// <summary>
    /// Instance holder for the two real native slots. It lives on the window root and is destroyed with
    /// it; keeping GameInventory references off static fields is deliberate.
    /// </summary>
    internal sealed class PatternSlotHost : MonoBehaviour
    {
        [NonSerialized] public GameSlotInventory InputSlot;
        [NonSerialized] public GameSlotInventory OutputSlot;
    }

    /// <summary>
    /// Observes the game's own item drag so a real container item can be dropped onto a row slot or the
    /// input/output list, and clears StoreUIManager's hover flag over the real pattern slots so a
    /// native drag-out can start. It never starts, moves or destroys a game drag by itself.
    /// </summary>
    internal sealed class PatternDragWatcher : MonoBehaviour
    {
        private void Update()
        {
            PatternEditorWindow.TickDragWatcher();
        }

        private void LateUpdate()
        {
            PatternEditorWindow.SuppressStoreHover();
        }
    }
}
