// a real, full-list inventory drop target inside the ME Terminal window.
//
// Why this exists (in-game feedback): CustomUI buttons are plain Unity UI and are invisible to the
// game's drag/drop resolver. ItemMouseDragHandler.Drag (216250) resolves a drop with
// RenderHandler.RaycastFindParentElement<GameInventory> (213349); ItemMultiSelectHandler.UpdateDropTarget
// (217100-217180) does the same. Both use EventSystem.RaycastAll, require a TreeNodeRender, and
// FindParentElement follows the logical TreeNodeRender.parent chain (214330-214370), not the Unity
// transform parent. A native GameGridInventory hosted through the game's own GridPixelElement therefore
// receives single and group drops.
//
// The inventory is sized to the visible 9-column list (9 x visibleRows) and kept behind the CustomUI
// cells. Its background is made transparent with SetTransparency(1f) but keeps raycastTarget=true, so
// the whole list area is a drop target without drawing a separate box. Items are consumed immediately
// by onSlotAddItemEndFunc -> TerminalWindow.TryStoreItem (NetworkStorage.TryInsertItem then
// GraphUtils.TryDestroyAll(inserted), 192753-192780); stacking uses the amount-change callback
// (StackItemUnchecked, 203030). Re-entrancy is guarded.
//
// Raycast detail: RenderHandler.RaycastFindParentElement returns on the FIRST TreeNodeRender hit.
// GridPixelElement wrapper nodes are not inventories, so SuppressNonInventoryRaycasts disables every
// wrapper image whose logical ancestry does not contain our grid; the inventory background and item
// nodes stay raycastable.
//
// The GameGridInventory is an instance field of this component (never a static GameInventory field).
// TerminalWindow keeps one static component reference and nulls it on mod disable / game load.
//
using System;
using System.Collections.Generic;
using System.Globalization;
using AE2DeepSpace.Core;
using UnityEngine;
using UnityEngine.UI;

namespace AE2DeepSpace.UI
{
    internal sealed class TerminalDropZone : MonoBehaviour
    {
        // Extra logical cells above/left/right/below the visible list. GetGridPosition subtracts half
        // the item shape from the cursor cell, so the top-left visible cell would go negative without
        // this margin. 3 cells supports up to 6x6 items at any visible position.
        private const int Margin = 3;

        // Whole stacks must be accepted in ONE native pass: with no maxSlotAmountItemFunc the base
        // game's MaxNumAdd (200081-200097) falls back to a one-unit capacity and splits stacks via
        // GetSplitItem, which drops item tags such as AE2_PATTERN_DATA.
        private const int GridStackLimit = int.MaxValue;

        private bool processing;
        private bool loggedNoSpace;
        private bool loggedValidateFailure;
        private bool loggedAttachFailure;
        private bool loggedMaxStack;

        // Identity used by the Harmony highlight-suppression patch. This is a component reference,
        // never a GameItem/GameInventory; it is nulled on disable/destroy so it cannot go stale.
        private static TerminalDropZone current;

        private int columns = 9;
        private int rows;
        private int handlerColumns;
        private int handlerRows;
        private int gridColumns;
        private int gridRows;
        private Vector2 handlerOffset;

        public GameGridInventory Grid { get; private set; }

        // Game's own PixelElement host. GridPixelElement.Attach parents the inventory's
        // TreeNodeRender under this host's child render node (205551-205568), so the drop target has a
        // real PixelElement/TreeNodeRender ancestry instead of being hand-parented to a CustomUI rect.
        public GridPixelElement PixelHost { get; private set; }

        public int Rows => rows;
        public int Columns => columns;
        public int GridColumns => gridColumns;
        public int GridRows => gridRows;
        public int HandlerColumns => handlerColumns;
        public int HandlerRows => handlerRows;

        /// <summary>
        /// True only for the live terminal drop inventory. Used by the Harmony highlight patch so
        /// drive grids and shop containers keep their normal green/red highlighting.
        /// </summary>
        public static bool IsDropGrid(GameGridInventory inventory)
        {
            TerminalDropZone zone = current;
            return inventory != null && zone != null && zone.Grid != null &&
                ReferenceEquals(inventory, zone.Grid);
        }

        // The inventory background (the only raycast target), sized to the visible sub-rect inside the
        // enlarged handler. The probe uses its center for [drop-zone center].
        public RectTransform VisibleBackdrop { get; private set; }

        public RectTransform Rect => transform as RectTransform;

        /// <summary>
        /// Creates a transparent, full-list GameGridInventory and attaches it to a GridPixelElement host.
        /// The host component must already exist under an active scene (RenderHandler.current != null).
        /// </summary>
        public bool Initialize(int visibleColumns, int visibleRows)
        {
            if (Grid != null)
            {
                Resize(visibleRows);
                return true;
            }

            if (RenderHandler.current == null)
            {
                return false;
            }

            current = this;

            columns = Mathf.Max(1, visibleColumns);
            rows = Mathf.Max(1, visibleRows);
            // The handler is the visible cells plus a margin on every side. The visible top-left then
            // maps to cell (Margin,Margin) locally, so subtracting half a large item shape cannot go
            // negative. The logical inventoryShape covers the whole handler (and the existing 16x16
            // minimum), keeping GetGridPosition's top-left origin unchanged.
            handlerColumns = columns + Margin * 2;
            handlerRows = rows + Margin * 2;
            gridColumns = Mathf.Max(handlerColumns, 16);
            gridRows = Mathf.Max(handlerRows, 16);

            try
            {
                Grid = new GameGridInventory(gridColumns, gridRows);
                // Without a slot cap the drag system splits a big stack into single-unit insertions
                // (one store callback per unit), which took seconds for ~128 units. Accepting the
                // whole stack in one native insertion keeps it to a single onSlotAddItemEndFunc.
                Grid.maxSlotAmountItemFunc = (_, __, ___) => GridStackLimit;
                Grid.mayInventoryAddItemFunc = (item, inventory) => CanAcceptDrop(item);
                Grid.onSlotAddItemEndFunc = OnSlotAdded;
                // If a remainder is already in the grid and the player drops the same variant again,
                // TryAcceptOnce stacks it via StackItemUnchecked (203030) and only fires the amount-change
                // callback, not add-end. Route that through the same insertion path.
                Grid.onSlotChangeAmountItemFunc = OnSlotAmountChanged;
                // EVERY item that leaves this grid is re-parented by Expel -> RemoveRenderingParent ->
                // TreeNodeRender.ResetParent (SlotMarker.TryAcceptOnce 203091, GameGridInventory.Expel 195026-195064, 211782-211790, 214319), which uses
                // SetParent(tempRoot, worldPositionStays: true). Because this grid is scaled to the
                // terminal cell pitch (68/16 = 4.25, AttachToHost), that call bakes the factor into
                // the item's handler.localScale; without normalization the item is huge in the
                // backpack forever. This callback is the single choke point for all exit routes
                // (return to backpack, flush, manual drag-out); it normalizes right after the bake.
                Grid.onSlotRemoveItemEndFunc = OnSlotRemoved;

                PixelHost = new GridPixelElement(1, 1);
                if (!PixelHost.Attach(Grid, 0, 0))
                {
                    CellStore.Log?.Warning("Terminal drop zone could not attach its PixelElement host");
                    CleanupHandlers();
                    return false;
                }

                SafeValidateGrid();
                SafeValidatePixelHost();
                SafeSetTransparency(); // invisible background, but the Image stays raycastable
                EnsureAlphaHitTest();
                EnsureVisibleBackdrop();
                ApplySizes();
                SuppressNonInventoryRaycasts();
                SafeValidateGrid();
                SafeSetTransparency();
                EnsureAlphaHitTest();
                EnsureVisibleBackdrop();
                return true;
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Terminal drop zone could not be created (" +
                    ex.GetType().Name + ")");
                CleanupHandlers();
                return false;
            }
        }

        /// <summary>
        /// Parents the drop host under the supplied viewport/content rect, top-left anchored, and
        /// stretches the inventory's 16px cells to the host's explicit canvas-unit size. The caller
        /// (TerminalWindow) supplies the width/height derived from the terminal's cell pitch and
        /// visible rows, then positions the host in world space.
        /// </summary>
        public void AttachToHost(RectTransform parent, float cellPitch,
            float widthUnits, float heightUnits)
        {
            if (Grid == null || PixelHost == null || parent == null)
            {
                return;
            }

            RectTransform host = Rect;
            if (host == null)
            {
                return;
            }

            // The whole attach (parenting, sizing, SetTransparency, Validate) runs inside one guard:
            // a deferred attach can race a window teardown, and GameGridInventory.Validate ->
            // GameItemElement.ToggleBackground then throws on already-destroyed render nodes.
            try
            {
                AttachToHostCore(parent, cellPitch, widthUnits, heightUnits);
            }
            catch (Exception ex)
            {
                if (!loggedAttachFailure)
                {
                    loggedAttachFailure = true;
                    CellStore.Log?.Warning("Terminal drop zone attach failed (" +
                        ex.GetType().Name + "); the drop target stays detached");
                }
            }
        }

        private void AttachToHostCore(RectTransform parent, float cellPitch,
            float widthUnits, float heightUnits)
        {
            RectTransform host = Rect;
            if (host == null)
            {
                return;
            }

            host.SetParent(parent, false);
            host.SetAsFirstSibling(); // behind the scroll content / CustomUI cells
            LayoutElement layout = host.GetComponent<LayoutElement>();
            if (layout == null)
            {
                layout = host.gameObject.AddComponent<LayoutElement>();
            }

            layout.ignoreLayout = true; // parent layout groups must not move/resize the drop target
            if (host.GetComponent<RectMask2D>() == null)
            {
                // Visual safety: the logical grid is larger than the visible rect; clip any highlight
                // squares/inside-border that extend past it. Raycast safety comes from clamping the
                // only raycastable background to the visible handler below, not from this mask.
                host.gameObject.AddComponent<RectMask2D>();
            }

            host.anchorMin = new Vector2(0f, 1f);
            host.anchorMax = new Vector2(0f, 1f);
            host.pivot = new Vector2(0f, 1f);
            host.anchoredPosition = Vector2.zero;
            host.localScale = Vector3.one;
            host.sizeDelta = new Vector2(Mathf.Max(1f, widthUnits), Mathf.Max(1f, heightUnits));

            int gridSize = UISettings.current != null ? UISettings.current.gridSize : 16;
            if (gridSize <= 0)
            {
                gridSize = 16;
            }

            // The handler's top-left sits Margin cells up/left of the host's visible top-left. In
            // canvas units: x left (-), y up (+). The visible backdrop is shifted back to the host
            // top-left inside EnsureVisibleBackdrop.
            handlerOffset = new Vector2(-Margin * cellPitch, Margin * cellPitch);

            ApplySizes();
            SafeValidatePixelHost();

            // Stretch the inventory to exactly fill the host: its local 16px cells become
            // cellPitch-sized canvas units. Applied on the PixelElement handler so the host itself
            // stays a normal canvas-unit rect (no scale surprises during positioning).
            RectTransform pixelRect = PixelHost.handler != null
                ? PixelHost.handler.rectTransform
                : null;
            if (pixelRect != null)
            {
                float localWidth = Mathf.Max(1f, columns * gridSize);
                float localHeight = Mathf.Max(1f, rows * gridSize);
                float scale = cellPitch > 0f
                    ? cellPitch / gridSize
                    : Mathf.Min(widthUnits / localWidth, heightUnits / localHeight);
                scale = Mathf.Max(0.0001f, scale);
                pixelRect.localScale = new Vector3(scale, scale, 1f);
            }

            SafeValidateGrid();
            SafeSetTransparency();
            EnsureAlphaHitTest();
            EnsureVisibleBackdrop();
            ForceElementLayout();
            SuppressNonInventoryRaycasts();
            LogGridStackLimitOnce();
            loggedAttachFailure = false; // a successful attach re-arms the one-shot failure log
        }

        /// <summary>
        /// One diagnostic per attached drop grid: without maxSlotAmountItemFunc the base game's
        /// MaxNumAdd (200081) falls back to a capacity of ONE, so dragging a stack would insert it
        /// unit by unit and (worse) split it through GetSplitItem, losing item tags.
        /// </summary>
        private void LogGridStackLimitOnce()
        {
            if (loggedMaxStack)
            {
                return;
            }

            loggedMaxStack = true;
            bool capped = Grid != null && Grid.maxSlotAmountItemFunc != null;
            CellStore.Log?.Log("Terminal drop grid maxSlotAmountItemFunc=" +
                (capped ? "set" : "unset") + ", limit=" +
                GridStackLimit.ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>Grows/shrinks the drop shape to the visible row count (never shrinks over a remainder).</summary>
        public void Resize(int visibleRows)
        {
            if (Grid == null)
            {
                return;
            }

            visibleRows = Mathf.Max(1, visibleRows);
            if (visibleRows == rows && gridColumns > 0 && gridRows > 0)
            {
                return;
            }

            int items;
            try
            {
                items = Grid.childItems.Count;
            }
            catch (Exception)
            {
                return;
            }

            int targetHandlerColumns = columns + Margin * 2;
            int targetHandlerRows = visibleRows + Margin * 2;
            int targetColumns = Mathf.Max(targetHandlerColumns, 16);
            int targetRows = Mathf.Max(targetHandlerRows, 16);
            if (items > 0)
            {
                // A remainder is still in the grid (network full). Never shrink the handler/logical
                // shape under it; the visible host can still shrink.
                targetHandlerColumns = Mathf.Max(targetHandlerColumns, handlerColumns);
                targetHandlerRows = Mathf.Max(targetHandlerRows, handlerRows);
                targetColumns = Mathf.Max(targetColumns, gridColumns);
                targetRows = Mathf.Max(targetRows, gridRows);
            }

            rows = visibleRows;
            if (targetColumns == gridColumns && targetRows == gridRows &&
                targetHandlerColumns == handlerColumns && targetHandlerRows == handlerRows)
            {
                // Only the visible row count changed; AttachToHost updates the host/handler sizes.
                return;
            }

            handlerColumns = targetHandlerColumns;
            handlerRows = targetHandlerRows;
            gridColumns = targetColumns;
            gridRows = targetRows;
            Grid.SetShape(gridColumns, gridRows);
            SafeValidateGrid();
            SafeValidatePixelHost();
            ApplySizes();
            SafeSetTransparency();
            EnsureAlphaHitTest();
            EnsureVisibleBackdrop();
            SuppressNonInventoryRaycasts();
        }

        /// <summary>
        /// Validates the logical grid only when it is safe: the inventory handler must be parented
        /// under a live canvas and no child item may be destroyed. A Validate during/after a window
        /// teardown reaches a GameItemElement whose Unity background is already destroyed
        /// (ToggleBackground NRE), and one stale element would otherwise throw on every later
        /// SetTransparency/Validate.
        /// </summary>
        private void SafeValidateGrid()
        {
            if (!IsGridReadyForValidate())
            {
                return;
            }

            try
            {
                Grid.Validate();
            }
            catch (Exception ex)
            {
                if (!loggedValidateFailure)
                {
                    loggedValidateFailure = true;
                    CellStore.Log?.Warning("Terminal drop zone grid validate failed (" +
                        ex.GetType().Name + ")");
                }
            }
        }

        private void SafeValidatePixelHost()
        {
            if (PixelHost == null || PixelHost.handler == null)
            {
                return;
            }

            try
            {
                PixelHost.Validate();
            }
            catch (Exception ex)
            {
                if (!loggedValidateFailure)
                {
                    loggedValidateFailure = true;
                    CellStore.Log?.Warning("Terminal drop zone host validate failed (" +
                        ex.GetType().Name + ")");
                }
            }
        }

        /// <summary>Transparency calls Validate internally; guard it against a stale teardown too.</summary>
        private void SafeSetTransparency()
        {
            if (!IsGridReadyForValidate())
            {
                return;
            }

            try
            {
                Grid.SetTransparency(1f); // invisible background, but the Image stays raycastable
            }
            catch (Exception ex)
            {
                if (!loggedValidateFailure)
                {
                    loggedValidateFailure = true;
                    CellStore.Log?.Warning("Terminal drop zone transparency failed (" +
                        ex.GetType().Name + ")");
                }
            }
        }

        /// <summary>
        /// True only when the grid handler exists, hangs under an active canvas through our host, and
        /// holds no destroyed child element (whose background ToggleBackground would NRE).
        /// </summary>
        private bool IsGridReadyForValidate()
        {
            if (Grid == null || Grid.handler == null || Grid.handler.rectTransform == null)
            {
                return false;
            }

            if (Rect == null)
            {
                return false;
            }

            try
            {
                // The grid handler is parented under PixelHost -> host (or RenderHandler.tempRoot
                // before AttachToHost). A live Canvas in its ancestry proves the render tree exists;
                // after a teardown the handler is destroyed and this is null.
                if (Grid.handler.gameObject == null || !Grid.handler.gameObject.activeInHierarchy)
                {
                    return false;
                }

                if (Grid.handler.rectTransform.GetComponentInParent<Canvas>() == null)
                {
                    return false;
                }

                foreach (GameItem child in Grid.childItems)
                {
                    GameItemElement element = child as GameItemElement;
                    if (element != null && element.IsDestroyed())
                    {
                        return false;
                    }
                }

                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void ApplySizes()
        {
            if (Grid == null || PixelHost == null)
            {
                return;
            }

            int gridSize = UISettings.current != null ? UISettings.current.gridSize : 16;
            if (gridSize <= 0)
            {
                gridSize = 16;
            }

            // The handler rect includes the up-left/down-right margin. The visible backdrop inside it
            // covers only the first 9xrows cells (offset by Margin) and is the sole raycast target.
            Vector2 handlerPixels = new Vector2(
                Mathf.Max(1, handlerColumns * gridSize),
                Mathf.Max(1, handlerRows * gridSize));

            if (PixelHost.handler != null)
            {
                // The PixelElement handler is created under RenderHandler.tempRoot. It MUST be moved
                // under our host explicitly; otherwise it keeps the temp-root/full-screen rect and the
                // inventory never appears under the window.
                RectTransform pixelRect = PixelHost.handler.rectTransform;
                RectTransform host = Rect;
                if (host != null && pixelRect.parent != host)
                {
                    pixelRect.SetParent(host, false);
                }

                pixelRect.anchorMin = new Vector2(0f, 1f);
                pixelRect.anchorMax = new Vector2(0f, 1f);
                pixelRect.pivot = new Vector2(0f, 1f);
                // Up/left by Margin cells in canvas units (y is up).
                pixelRect.anchoredPosition = handlerOffset;
                pixelRect.sizeDelta = handlerPixels;
            }

            if (PixelHost.inner != null)
            {
                if (PixelHost.inner.mask != null)
                {
                    PixelHost.inner.mask.enabled = false;
                }

                // GameGridInventory.GetGridPosition expects the inventory rect's local origin at the
                // top-left of the grid; keep the whole host chain top-left aligned.
                RectTransform innerRect = PixelHost.inner.rectTransform;
                innerRect.anchorMin = new Vector2(0f, 1f);
                innerRect.anchorMax = new Vector2(0f, 1f);
                innerRect.pivot = new Vector2(0f, 1f);
                innerRect.anchoredPosition = Vector2.zero;
                innerRect.sizeDelta = handlerPixels;
            }

            if (Grid.handler != null)
            {
                // Parent the inventory handler directly under the PixelElement handler (not its
                // childInner layout slot) so its rect is exactly the drop rect. This is a raw transform
                // reparent; the logical TreeNodeRender.parent chain (childInner -> inner -> PixelHost)
                // is preserved for FindParentElement.
                RectTransform gridRect = Grid.handler.rectTransform;
                if (PixelHost.handler != null && gridRect.parent != PixelHost.handler.rectTransform)
                {
                    gridRect.SetParent(PixelHost.handler.rectTransform, false);
                }

                gridRect.anchorMin = new Vector2(0f, 1f);
                gridRect.anchorMax = new Vector2(0f, 1f);
                gridRect.pivot = new Vector2(0f, 1f);
                gridRect.anchoredPosition = Vector2.zero;
                gridRect.sizeDelta = handlerPixels;
            }
        }

        /// <summary>
        /// The handler includes a Margin-cell border, but the only raycast target must be the visible
        /// 9xrows list. A separate transparent TreeNodeRender whose element is the GameGridInventory is
        /// placed at the visible sub-rect (Margin cells in from the handler top-left). The inventory's
        /// own background/highlights stay at the logical origin, so their cell positions remain aligned;
        /// their raycasts are disabled in SuppressNonInventoryRaycasts.
        /// </summary>
        private void EnsureVisibleBackdrop()
        {
            if (Grid == null || Grid.handler == null)
            {
                return;
            }

            int gridSize = UISettings.current != null ? UISettings.current.gridSize : 16;
            if (gridSize <= 0)
            {
                gridSize = 16;
            }

            Vector2 visible = new Vector2(Mathf.Max(1, columns * gridSize),
                Mathf.Max(1, rows * gridSize));
            Vector2 visibleOffset = new Vector2(Margin * gridSize, -Margin * gridSize);
            RectTransform handler = Grid.handler.rectTransform;

            if (VisibleBackdrop == null || VisibleBackdrop.parent != handler)
            {
                // Instantiate(PixelElement, name) sets TreeNodeRender.element, so
                // RaycastFindParentElement<GameInventory> returns our GameGridInventory from this node.
                TreeNodeRender node = TreeNodeRender.Instantiate(Grid, "AE2 Terminal Drop Backdrop");
                if (node == null || node.rectTransform == null)
                {
                    return;
                }

                node.rectTransform.SetParent(handler, false);
                Image backdropImage = node.image;
                if (backdropImage == null)
                {
                    backdropImage = node.gameObject.AddComponent<Image>();
                }

                if (backdropImage != null)
                {
                    backdropImage.sprite = null;
                    backdropImage.color = new Color(1f, 1f, 1f, 0f);
                    backdropImage.raycastTarget = true;
                    backdropImage.enabled = true;
                    backdropImage.alphaHitTestMinimumThreshold = 0f;
                }

                VisibleBackdrop = node.rectTransform;
            }

            VisibleBackdrop.anchorMin = new Vector2(0f, 1f);
            VisibleBackdrop.anchorMax = new Vector2(0f, 1f);
            VisibleBackdrop.pivot = new Vector2(0f, 1f);
            VisibleBackdrop.anchoredPosition = visibleOffset;
            VisibleBackdrop.sizeDelta = visible;
            VisibleBackdrop.localScale = Vector3.one;
        }

        /// <summary>Forces the host/PixelElement/inventory rects to resolve before the probe reads them.</summary>
        private void ForceElementLayout()
        {
            Canvas.ForceUpdateCanvases();

            RectTransform host = Rect;
            if (host != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(host);
            }

            if (PixelHost != null && PixelHost.handler != null &&
                PixelHost.handler.rectTransform != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(PixelHost.handler.rectTransform);
            }

            if (Grid != null && Grid.handler != null && Grid.handler.rectTransform != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(Grid.handler.rectTransform);
            }
        }

        /// <summary>
        /// RenderHandler.RaycastFindParentElement (213349) returns on the *first* TreeNodeRender hit.
        /// Only the visible inventory backdrop may be raycastable: the handler margin, GridPixelElement
        /// wrappers, inventory borders and any item nodes are disabled. This guarantees a raycast
        /// outside the visible list cannot reach our GameGridInventory.
        /// </summary>
        public void SuppressNonInventoryRaycasts()
        {
            if (PixelHost == null || PixelHost.handler == null || Grid == null)
            {
                return;
            }

            TreeNodeRender[] nodes =
                PixelHost.handler.rectTransform.GetComponentsInChildren<TreeNodeRender>(true);
            for (int i = 0; i < nodes.Length; i++)
            {
                TreeNodeRender node = nodes[i];
                if (node == null || node.image == null)
                {
                    continue;
                }

                if (VisibleBackdrop != null && node.rectTransform == VisibleBackdrop)
                {
                    continue; // the only legitimate drop raycast target
                }

                node.image.raycastTarget = false;
            }
        }

        /// <summary>
        /// Makes sure the transparent inventory background still participates in GraphicRaycaster
        /// hit tests. An alpha-0 Image is raycastable while raycastTarget is true and the alpha hit
        /// threshold is 0 (Unity UI's default, but set explicitly for safety).
        /// </summary>
        private void EnsureAlphaHitTest()
        {
            if (Grid == null || Grid.handler == null)
            {
                return;
            }

            Image[] images = Grid.handler.rectTransform.GetComponentsInChildren<Image>(true);
            for (int i = 0; i < images.Length; i++)
            {
                if (images[i] != null)
                {
                    images[i].alphaHitTestMinimumThreshold = 0f;
                }
            }
        }

        private void CleanupHandlers()
        {
            try
            {
                if (Grid != null && Grid.handler != null)
                {
                    UnityEngine.Object.Destroy(Grid.handler.gameObject);
                }

                if (PixelHost != null && PixelHost.handler != null)
                {
                    UnityEngine.Object.Destroy(PixelHost.handler.gameObject);
                }
            }
            catch (Exception)
            {
                // Partial construction cleanup is best-effort.
            }

            Grid = null;
            PixelHost = null;
        }

        private void OnSlotAdded(GameItem item, GameInventory parentInventory, SlotMarker slot)
        {
            TryInsert(item);
        }

        /// <summary>
        /// Drag-accept predicate. It must return false when the network cannot take anything, so the
        /// game's own drag system rejects the drop (red highlight, stack stays on the cursor) instead
        /// of silently parking the item in this invisible grid.
        ///
        /// It deliberately does NOT store here: the game evaluates this predicate while simulating a
        /// hover target (TryFindOneValidInventorySlot / SlotMarker.numTransfer), not only at commit, so
        /// inserting inside it would store items on hover. The commit path is already a single native
        /// insertion because Grid.maxSlotAmountItemFunc accepts the whole stack, and
        /// onSlotAddItemEndFunc -> TryStoreItem runs exactly once per insertion.
        ///
        /// 3B-2: a liquid container is accepted when the network has free ITEM units (stored as the
        /// bottle, D-07) OR free FLUID capacity (Shift+drop stores the liquid). Non-container items are
        /// still gated by free item units only, so free fluid capacity alone never accepts a sword.
        /// </summary>
        private bool CanAcceptDrop(GameItem item)
        {
            if (item == null || !SnapshotCodec.IsStorable(item, out _))
            {
                return false;
            }

            NetworkStorage network = NetworkStorage.Current;
            int freeUnits = network.CapacityUnits - network.UsedUnits;
            bool container = FluidTransfer.IsLiquidContainer(item);
            long freeFluid = container ? network.FluidCapacityUL - network.FluidUsedUL : 0L;
            if (freeUnits <= 0 && freeFluid <= 0L)
            {
                if (!loggedNoSpace)
                {
                    loggedNoSpace = true;
                    CellStore.Log?.Warning(L(Ae2.UI_DROP_NO_SPACE_KEY));
                }

                return false;
            }

            loggedNoSpace = false;
            return true;
        }

        /// <summary>
        /// Holds an item that could neither be stored nor returned to the backpack. The drop grid is
        /// invisible but non-destructive; Flush retries on close/reset.
        /// </summary>
        public bool HoldOverflow(GameItem item)
        {
            if (item == null || Grid == null)
            {
                return false;
            }

            try
            {
                if (item.parentInventory != null)
                {
                    return item.parentInventory == Grid;
                }

                return Grid.UncheckedAccept(item);
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Terminal drop zone overflow hold failed (" +
                    ex.GetType().Name + ")");
                return false;
            }
        }

        /// <summary>Probe text: margin/grid math and the visible-top-left 3x3 anchor check.</summary>
        internal string DebugTopLeftMapping()
        {
            int gridSize = UISettings.current != null ? UISettings.current.gridSize : 16;
            if (gridSize <= 0)
            {
                gridSize = 16;
            }

            // Cursor at the visible top-left has local (Margin*gridSize, -Margin*gridSize); after the
            // Y flip GetGridPosition subtracts half the 3x3 shape (3*gridSize/2) and rounds.
            float local = Margin * gridSize;
            int cell = Mathf.RoundToInt((local - (3f * gridSize / 2f)) / gridSize);
            return "margin=" + Margin.ToString(CultureInfo.InvariantCulture) +
                " handlerGrid=" + handlerColumns.ToString(CultureInfo.InvariantCulture) + "x" +
                handlerRows.ToString(CultureInfo.InvariantCulture) +
                " handlerOffset=" + handlerOffset.x.ToString("0", CultureInfo.InvariantCulture) + "," +
                handlerOffset.y.ToString("0", CultureInfo.InvariantCulture) +
                " topLeft3x3Cell=" + cell.ToString(CultureInfo.InvariantCulture) + "," +
                cell.ToString(CultureInfo.InvariantCulture) +
                " topLeftNonNegative=" + (cell >= 0);
        }

        private static string L(string key, params object[] args)
        {
            try
            {
                return ModHelper.GetLocalized(Ae2.MOD_ID, key, args);
            }
            catch (Exception)
            {
                return key;
            }
        }

        private void OnSlotAmountChanged(GameItem item, GameInventory parentInventory, SlotMarker slot)
        {
            TryInsert(item);
        }

        /// <summary>
        /// Fired by GameInventory.Expel right AFTER the item was detached from the grid and the
        /// game re-parented its render node with worldPositionStays: true (214319). That call baked
        /// this grid's 4.25x pixel scale into the item's handler.localScale; reset the whole render
        /// chain here so no exit route (backpack return, flush, manual drag-out) can leak it.
        /// </summary>
        private void OnSlotRemoved(GameItem item, GameInventory parentInventory, SlotMarker slot)
        {
            if (item == null || Grid == null || !ReferenceEquals(parentInventory, Grid))
            {
                return;
            }

            TerminalWindow.RecordItemTransformReset(item, "drop-grid-exit");
        }

        private void TryInsert(GameItem item)
        {
            // UncheckedAccept fires add-end after the item is in the grid; stacking fires only the
            // amount-change callback. Guard against any nested callback while TryDestroyAll consumes
            // the inserted amount (SetAmount triggers the change callback again).
            if (processing || item == null || item.parentInventory != Grid)
            {
                return;
            }

            processing = true;
            try
            {
                // Shift state is read here, at drop time, not at drag start. A successful store only
                // accumulates into TerminalWindow's store burst; the ONE debounced rebuild + repaint
                // happens after the drag settles, not once per item.
                if (!TerminalWindow.TryStoreItem(item, TerminalWindow.IsShiftHeld()))
                {
                    // No burst is scheduled for a failed store, so repaint once to drop any stale row.
                    TerminalWindow.RefreshAfterDrop();
                }
            }
            finally
            {
                processing = false;
            }
        }

        /// <summary>
        /// Attempts to empty the grid. Anything the network cannot take is offered to the player's
        /// backpack with GraphUtils.TryAcceptAll (never Destroy), and only then logged if it is still
        /// stuck. Called before the component is destroyed (mod disable / game load).
        /// </summary>
        public void Flush()
        {
            if (Grid == null)
            {
                return;
            }

            List<GameItem> items;
            try
            {
                items = new List<GameItem>(Grid.childItems);
            }
            catch (Exception)
            {
                return;
            }

            bool previousProcessing = processing;
            processing = true;
            try
            {
                foreach (GameItem item in items)
                {
                    if (item == null)
                    {
                        continue;
                    }

                    try
                    {
                        TerminalWindow.TryStoreItem(item);
                        if (item.parentInventory != Grid)
                        {
                            // TryStoreItem already returned/consumed it; the return path records the
                            // transform reset itself. Normalize again only if it left through another
                            // route (idempotent).
                            if (item.parentInventory != null)
                            {
                                TerminalWindow.RecordItemTransformReset(item, "flush-store");
                            }

                            continue;
                        }

                        EmporiumEntry entry = EmporiumEntry.Instance;
                        if (entry != null && entry.invElement != null)
                        {
                            // Returns the amount that could not be placed; a remainder stays in the grid.
                            GraphUtils.TryAcceptAll(entry.invElement, item, item.unitCount);
                            if (item.parentInventory != Grid)
                            {
                                // Expel from this 4.25x-scaled grid bakes the scale into the item's
                                // handler (TreeNodeRender.ResetParent, 214319); undo it now that it
                                // is back in the backpack.
                                TerminalWindow.RecordItemTransformReset(item, "flush-return");
                            }
                        }

                        if (item.parentInventory == Grid)
                        {
                            CellStore.Log?.Error("Terminal drop zone could not return '" + item.identifier +
                                "'; it remains in the drop grid");
                        }
                    }
                    catch (Exception ex)
                    {
                        CellStore.Log?.Warning("Terminal drop zone flush failed (" + ex.GetType().Name + ")");
                    }
                }
            }
            finally
            {
                processing = previousProcessing;
            }

            try
            {
                TerminalWindow.RefreshAfterDrop();
            }
            catch (Exception)
            {
                // Window teardown can destroy the grid between the flush and this refresh.
            }
        }

        private void OnEnable()
        {
            current = this;
        }

        private void OnDisable()
        {
            if (ReferenceEquals(current, this))
            {
                current = null;
            }
        }

        private void OnDestroy()
        {
            if (ReferenceEquals(current, this))
            {
                current = null;
            }

            // Normal window close detaches the host instead of destroying it, so this is a fallback for
            // mod disable / scene unload. Flush is idempotent because it only sees remaining items.
            Flush();
        }
    }
}
