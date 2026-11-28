// liquid-container <-> ME network transfer helpers.
//
// Verified game APIs (full decompile at
// * WaterHelper.LIQUID_CONTAINER_TAG 68572; GetLiquidParts 68817 (int[] indexed by Liquid.Liquids);
// GetFreeCapacity 68957; GetCurrentCapacityUL 69029; GetTotalCapacity 68972.
// * WaterHelper.AddLiquid 69453: validates the id, clamps to LIQUID_CONTAINER_CAPACITY, calls
// ChemicalHelper.HandleReceiveLiquidTemp, WaterFeatureHelper.UpdateWaterFeature and
// SpriteHelper.UpdateWaterContainerSprite — i.e. the normal fill path.
// * WaterHelper.Remove 70043 removes proportionally across all components, so it is NOT used when
// storing a specific component; we edit that component's CURRENT_PART_* tag directly and then
// call WaterFeatureHelper.OnLiquidContainerPourOutOf (68039), exactly the normal remove path.
// * Liquid.Liquids 140594, Liquid.identifier/displayName/color/currentPart 140476+, and
// CellStore.FindLiquid scans Liquid.Liquids without the game's Debug.LogError-on-miss helper.
//
// All µL math is long. A container's LIQUID_CONTAINER_CAPACITY is an int µL value (≤ 2,147,483 mL),
// so a single transfer is bounded by int.MaxValue; callers may repeat for larger network totals.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using AE2DeepSpace.Core;
using UnityEngine;
using UnityEngine.UI;

namespace AE2DeepSpace.Core
{
    public static class FluidTransfer
    {
        /// <summary>
        /// Compact BEFORE / AFTER report of the last container store (shape, sprite, capacity, unit
        /// count). Stored as a string only: no GameItem reference is retained between gestures.
        /// Surfaced by the F9 "Probe Fluid Gesture" command.
        /// </summary>
        public static string LastContainerDiagnostics { get; private set; }

        /// <summary>
        /// Stores every liquid component currently in <paramref name="container"/> into the network,
        /// removing exactly the inserted amount from the matching CURRENT_PART_* tag. Partial inserts
        /// leave the remainder in the container. Never modifies a non-container item.
        /// </summary>
        public static bool StoreFromContainer(GameItem container, out long stored, out string reasonKey)
        {
            return StoreFromContainer(container, NetworkStorage.Current, out stored, out reasonKey);
        }

        public static bool StoreFromContainer(GameItem container, NetworkStorage network,
            out long stored, out string reasonKey)
        {
            stored = 0L;
            reasonKey = null;

            if (container == null || !container.IsTag(WaterHelper.LIQUID_CONTAINER_TAG))
            {
                reasonKey = Ae2.UI_FLUID_NOT_CONTAINER_KEY;
                return false;
            }

            if (network == null)
            {
                network = NetworkStorage.Current;
            }

            int[] parts;
            try
            {
                parts = WaterHelper.GetLiquidParts(container);
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Fluid transfer: could not read container parts (" +
                    ex.GetType().Name + ")");
                reasonKey = Ae2.UI_FLUID_TRANSFER_FAILED_KEY;
                return false;
            }

            string before = DescribeContainerState(container);
            bool any = false;
            for (int i = 0; i < Liquid.Liquids.Count && i < parts.Length; i++)
            {
                Liquid liquid = Liquid.Liquids[i];
                if (liquid == null || string.IsNullOrEmpty(liquid.identifier) || parts[i] <= 0)
                {
                    continue;
                }

                long amount = parts[i];
                if (!network.TryInsertFluid(liquid.identifier, amount, out long inserted) || inserted <= 0L)
                {
                    continue;
                }

                int remove = inserted > int.MaxValue ? int.MaxValue : (int)inserted;
                try
                {
                    // Read through modifiedState; every removal below revalidates, so this stays fresh.
                    int current = container.GetTagReadonly(liquid.currentPart).GetInt();
                    if (remove > current)
                    {
                        remove = current;
                    }

                    if (remove > 0)
                    {
                        // Exact per-component removal (WaterHelper.Remove is proportional). Use the
                        // NORMAL validated path: skipping validation leaves modifiedState and
                        // modifiedShape stale, so OnLiquidContainerPourOutOf would still see the old
                        // capacity and keep the full-container sprite/shape (in-game "huge jug").
                        container.ModifyTag(liquid.currentPart,
                            state => state.Enable().SetInt(current - remove));
                        stored += remove;
                        any = true;

                        if (inserted > remove)
                        {
                            // Defensive: the container held less than the network accepted; take the
                            // excess back out so the network total matches the removed amount.
                            network.TryExtractFluid(liquid.identifier, inserted - remove, out _);
                        }
                    }
                }
                catch (Exception ex)
                {
                    // Undo the network insertion; the container was not changed.
                    network.TryExtractFluid(liquid.identifier, inserted, out _);
                    CellStore.Log?.Warning("Fluid transfer: container removal failed (" +
                        ex.GetType().Name + ")");
                }
            }

            string afterRemoval = DescribeContainerState(container);
            string afterGamePour = afterRemoval;
            string presentationReport = "none";

            if (any)
            {
                try
                {
                    // 68039: normal remove path (purity, value, sprite, empty handling).
                    WaterFeatureHelper.OnLiquidContainerPourOutOf(container);
                }
                catch (Exception ex)
                {
                    CellStore.Log?.Warning("Fluid transfer: feature update failed (" +
                        ex.GetType().Name + ")");
                }

                afterGamePour = DescribeContainerState(container);

                // 201805: the same innate-sprite refresh the game performs after an ordinary pour.
                // Then clamp EVERY sprite layer of the item to the revalidated shape, so a stale
                // full-level overlay can never draw bigger than the item (the in-game "huge jug").
                presentationReport = RefreshContainerPresentation(container);
            }

            string afterClamp = DescribeContainerState(container);
            LastContainerDiagnostics = "before[" + before + "] afterRemoval[" + afterRemoval +
                "] afterGamePour[" + afterGamePour + "] afterClamp[" + afterClamp + "] layers[" +
                presentationReport + "] storedUL=" +
                stored.ToString(CultureInfo.InvariantCulture);
            CellStore.Log?.Log("Fluid transfer container: " + LastContainerDiagnostics);

            if (!any)
            {
                reasonKey = Ae2.UI_FLUID_TRANSFER_FAILED_KEY;
            }

            return any;
        }

        /// <summary>
        /// Filtered, volume-capped fluid import used by ME Fluid Import Buses. When
        /// <paramref name="liquidIdOrNull"/> is null/empty, pulls any liquid(s) in the container up to
        /// <paramref name="maxUL"/> total µL; otherwise pulls only the named liquid.
        /// </summary>
        public static bool StoreFluidFromContainer(GameItem container, NetworkStorage network,
            string liquidIdOrNull, long maxUL, out long storedUL)
        {
            storedUL = 0L;
            if (container == null || !container.IsTag(WaterHelper.LIQUID_CONTAINER_TAG) || maxUL <= 0L)
            {
                return false;
            }

            if (network == null)
            {
                network = NetworkStorage.Current;
            }

            int[] parts;
            try
            {
                parts = WaterHelper.GetLiquidParts(container);
            }
            catch (Exception)
            {
                return false;
            }

            long remaining = maxUL;
            bool any = false;
            for (int i = 0; i < Liquid.Liquids.Count && i < parts.Length && remaining > 0L; i++)
            {
                Liquid liquid = Liquid.Liquids[i];
                if (liquid == null || string.IsNullOrEmpty(liquid.identifier) || parts[i] <= 0)
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(liquidIdOrNull) &&
                    !string.Equals(liquid.identifier, liquidIdOrNull, StringComparison.Ordinal))
                {
                    continue;
                }

                long request = Math.Min((long)parts[i], remaining);
                if (request <= 0L)
                {
                    continue;
                }

                if (!network.TryInsertFluid(liquid.identifier, request, out long inserted) || inserted <= 0L)
                {
                    continue;
                }

                int remove = inserted > int.MaxValue ? int.MaxValue : (int)inserted;
                try
                {
                    int current = container.GetTagReadonly(liquid.currentPart).GetInt();
                    if (remove > current)
                    {
                        remove = current;
                    }

                    if (remove > 0)
                    {
                        container.ModifyTag(liquid.currentPart,
                            state => state.Enable().SetInt(current - remove));
                        storedUL += remove;
                        remaining -= remove;
                        any = true;

                        if (inserted > remove)
                        {
                            network.TryExtractFluid(liquid.identifier, inserted - remove, out _);
                        }
                    }
                    else
                    {
                        network.TryExtractFluid(liquid.identifier, inserted, out _);
                    }
                }
                catch (Exception ex)
                {
                    network.TryExtractFluid(liquid.identifier, inserted, out _);
                    CellStore.Log?.Warning("Fluid bus import removal failed (" + ex.GetType().Name + ")");
                }
            }

            if (any)
            {
                try
                {
                    WaterFeatureHelper.OnLiquidContainerPourOutOf(container);
                }
                catch (Exception)
                {
                    // Best-effort presentation update.
                }

                RefreshContainerPresentation(container);
            }

            return any;
        }

        /// <summary>
        /// Moves up to <paramref name="amountUL"/> of one liquid from the network into
        /// <paramref name="container"/>, limited by WaterHelper.GetFreeCapacity. Partial transfers are
        /// allowed; the network keeps the remainder. Uses WaterHelper.AddLiquid (69453), the normal fill
        /// path, only after the total free capacity is known.
        /// </summary>
        public static bool ExtractToContainer(GameItem container, string liquidId, long amountUL,
            out long transferred, out string reasonKey)
        {
            return ExtractToContainer(container, liquidId, amountUL, NetworkStorage.Current,
                out transferred, out reasonKey);
        }

        public static bool ExtractToContainer(GameItem container, string liquidId, long amountUL,
            NetworkStorage network, out long transferred, out string reasonKey)
        {
            transferred = 0L;
            reasonKey = null;

            if (container == null || !container.IsTag(WaterHelper.LIQUID_CONTAINER_TAG))
            {
                reasonKey = Ae2.UI_FLUID_NOT_CONTAINER_KEY;
                return false;
            }

            Liquid liquid = CellStore.FindLiquid(liquidId);
            if (liquid == null)
            {
                reasonKey = Ae2.UI_FLUID_TRANSFER_FAILED_KEY;
                return false;
            }

            if (amountUL <= 0L)
            {
                reasonKey = Ae2.UI_FLUID_TRANSFER_FAILED_KEY;
                return false;
            }

            int free;
            try
            {
                free = WaterHelper.GetFreeCapacity(container); // 68957, µL
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Fluid transfer: could not read free capacity (" +
                    ex.GetType().Name + ")");
                reasonKey = Ae2.UI_FLUID_TRANSFER_FAILED_KEY;
                return false;
            }

            if (free <= 0)
            {
                reasonKey = Ae2.UI_FLUID_CONTAINER_FULL_KEY;
                return false;
            }

            long request = Math.Min(amountUL, (long)free);
            if (network == null)
            {
                network = NetworkStorage.Current;
            }

            if (!network.TryExtractFluid(liquidId, request, out long extracted) || extracted <= 0L)
            {
                reasonKey = Ae2.UI_FLUID_NETWORK_EMPTY_KEY;
                return false;
            }

            int add = extracted > int.MaxValue ? int.MaxValue : (int)extracted;
            int before;
            int after;
            try
            {
                before = container.GetTagReadonly(liquid.currentPart).GetInt();
                WaterHelper.AddLiquid(container, liquidId, add); // 69453: normal fill path
                after = container.GetTagReadonly(liquid.currentPart).GetInt();
            }
            catch (Exception ex)
            {
                network.TryInsertFluid(liquidId, extracted, out _);
                CellStore.Log?.Warning("Fluid transfer: AddLiquid failed (" + ex.GetType().Name + ")");
                reasonKey = Ae2.UI_FLUID_TRANSFER_FAILED_KEY;
                return false;
            }

            long added = after > before ? (long)after - before : 0L;
            if (added > extracted)
            {
                added = extracted;
            }

            if (added < extracted)
            {
                // Capacity changed between the free-capacity read and AddLiquid: return the rest.
                long unadded = extracted - added;
                if (!network.TryInsertFluid(liquidId, unadded, out long reinserted) ||
                    reinserted < unadded)
                {
                    CellStore.Log?.Warning("Fluid transfer: could not return " + unadded.ToString() +
                        " µL to the network");
                }
            }

            CellStore.Log?.Log("Fluid extract accounting: extracted=" + extracted.ToString() +
                " µL, placed=" + added.ToString() + " µL, returned=" +
                (extracted - added).ToString() + " µL, liquid='" + liquidId + "'");

            transferred = added;
            if (added <= 0L)
            {
                reasonKey = Ae2.UI_FLUID_CONTAINER_FULL_KEY;
                return false;
            }

            return true;
        }

        // container selection
        //
        // The 3B-2 feedback showed that the terminal's cells are CustomUI objects, so the game's
        // ItemMouseDragHandler.GetCurrentItem is null for them (currentItem is only set when the
        // mouse press raycasts a GameItemElement, decompile 215734/216415). There is no persistent
        // "selected item" state, so the click routes use the player's backpack as the container pool.
        // These helpers are pure list scans so Core/SelfTest can exercise them without touching the
        // live backpack.

        /// <summary>
        /// One-line snapshot of the container fields that explain a "huge jug": unit count, base and
        /// modified grid shapes, sprite path, current liquid, and the game's total-volume read.
        /// </summary>
        private static string DescribeContainerState(GameItem item)
        {
            if (item == null)
            {
                return "null";
            }

            int unitCount = 0;
            int shapeWidth = 0;
            int shapeHeight = 0;
            int modifiedWidth = 0;
            int modifiedHeight = 0;
            string sprite = "?";
            string pixels = "?";
            long capacity = -1L;
            long totalVolume = -1L;

            try
            {
                unitCount = item.unitCount;
                if (item.shape != null)
                {
                    shapeWidth = item.shape.width;
                    shapeHeight = item.shape.height;
                }

                if (item.modifiedShape != null)
                {
                    modifiedWidth = item.modifiedShape.width;
                    modifiedHeight = item.modifiedShape.height;
                }

                sprite = (item.spriteAtlasPath ?? string.Empty) + "/" +
                    (item.spritePath ?? string.Empty);
                GameItemElement element = item as GameItemElement;
                if (element != null)
                {
                    pixels = element.widthPixels.ToString(CultureInfo.InvariantCulture) + "x" +
                        element.heightPixels.ToString(CultureInfo.InvariantCulture);
                }

                capacity = WaterHelper.GetCurrentCapacityUL(item); // 69029, µL
                totalVolume = WaterHelper.GetTotalVolume(item);    // 33866, µL
            }
            catch (Exception)
            {
                // A diagnostic read must never break the transfer.
            }

            return "unitCount=" + unitCount.ToString(CultureInfo.InvariantCulture) +
                " shape=" + shapeWidth.ToString(CultureInfo.InvariantCulture) + "x" +
                shapeHeight.ToString(CultureInfo.InvariantCulture) +
                " modifiedShape=" + modifiedWidth.ToString(CultureInfo.InvariantCulture) + "x" +
                modifiedHeight.ToString(CultureInfo.InvariantCulture) +
                " pixels=" + pixels +
                " sprite=" + sprite +
                " capacityUL=" + capacity.ToString(CultureInfo.InvariantCulture) +
                " totalVolume=" + totalVolume.ToString(CultureInfo.InvariantCulture) +
                " " + DescribeOverlays(item);
        }

        /// <summary>
        /// Overlay inventory for the "visually huge" diagnosis. The item's own sprite is drawn by the
        /// base renderer; water level art is an overlay whose RectTransform is SetNativeSize'd to the
        /// sprite's pixel size (GameItemElement.UpdateInnateModSprite, 201805-201900). A stale full
        /// level sprite therefore draws bigger than the (revalidated) grid shape. Only public API is
        /// used: GetActiveInnateSpriteMods (201780) and the rotator's TreeNodeRender children.
        /// </summary>
        private static string DescribeOverlays(GameItem item)
        {
            GameItemElement element = item as GameItemElement;
            if (element == null)
            {
                return "overlays=unavailable";
            }

            StringBuilder text = new StringBuilder();
            int innateCount = 0;
            HashSet<TreeNodeRender> innateNodes = new HashSet<TreeNodeRender>();
            try
            {
                text.Append("innate=[");
                foreach (TreeNodeRender node in element.GetActiveInnateSpriteMods())
                {
                    if (node == null)
                    {
                        continue;
                    }

                    innateNodes.Add(node);
                    if (innateCount > 0)
                    {
                        text.Append(',');
                    }

                    AppendOverlay(text, node);
                    innateCount++;
                }

                text.Append(']');
            }
            catch (Exception)
            {
                text.Append("innate=?");
            }

            int spriteModCount = 0;
            try
            {
                text.Append(" spriteMods=[");
                Transform rotator = element.rotator != null ? element.rotator.transform : null;
                if (rotator != null)
                {
                    for (int i = 0; i < rotator.childCount; i++)
                    {
                        TreeNodeRender node = rotator.GetChild(i).GetComponent<TreeNodeRender>();
                        if (node == null || !node.gameObject.activeSelf || innateNodes.Contains(node))
                        {
                            continue;
                        }

                        if (spriteModCount > 0)
                        {
                            text.Append(',');
                        }

                        AppendOverlay(text, node);
                        spriteModCount++;
                    }
                }

                text.Append(']');
            }
            catch (Exception)
            {
                text.Append(" spriteMods=?");
            }

            return "overlays(innate=" + innateCount.ToString(CultureInfo.InvariantCulture) +
                ",spriteMods=" + spriteModCount.ToString(CultureInfo.InvariantCulture) + ") " +
                text;
        }

        private static void AppendOverlay(StringBuilder text, TreeNodeRender node)
        {
            string spriteName = node.image != null && node.image.sprite != null
                ? node.image.sprite.name
                : "null";
            Vector2 size = node.rectTransform != null ? node.rectTransform.sizeDelta : Vector2.zero;
            Vector3 scale = node.rectTransform != null ? node.rectTransform.localScale : Vector3.one;
            text.Append(spriteName).Append(':')
                .Append(size.x.ToString("0.#", CultureInfo.InvariantCulture)).Append('x')
                .Append(size.y.ToString("0.#", CultureInfo.InvariantCulture)).Append('@')
                .Append(scale.x.ToString("0.##", CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Forces the same presentation refresh a normal game pour produces, then clamps EVERY sprite
        /// layer of the item to the revalidated shape pixels: the base background/inner nodes, every
        /// innate sprite mod (real + drag-ghost side), every generic sprite mod, and the shape
        /// containers themselves (middle/rotator). Returns a BEFORE/AFTER report for the F9 probe.
        ///
        /// Why every layer: GameItemElement keeps FIVE separate overlay lists (decompile 201540-201650,
        /// 201780-201960) - background/fakeBackground, inner/fakeInner, innateSpriteMods,
        /// innateFakeSpriteMods, spriteMods and fakeSpriteMods. Clamping only the innate list (the
        /// previous attempt) leaves a stale 128x128 (8x8 cell) layer untouched. Only applied to our
        /// store path; the game's global sprite handling is untouched.
        /// </summary>
        private static string RefreshContainerPresentation(GameItem container)
        {
            GameItemElement element = container as GameItemElement;
            if (element == null)
            {
                return "unavailable";
            }

            try
            {
                element.HandleInnateModSprite();
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Fluid transfer: overlay refresh failed (" +
                    ex.GetType().Name + ")");
            }

            int maxWidth;
            int maxHeight;
            try
            {
                maxWidth = element.widthPixels;  // 201491: gridSize * modifiedShape.width
                maxHeight = element.heightPixels;
            }
            catch (Exception)
            {
                return "noShapeMetrics";
            }

            if (maxWidth <= 0 || maxHeight <= 0)
            {
                return "noShapeMetrics";
            }

            StringBuilder layers = new StringBuilder();
            HashSet<TreeNodeRender> visited = new HashSet<TreeNodeRender>();
            int measured = 0;
            int clamped = 0;
            try
            {
                // The two RectTransforms that define the drawn item area (ValidateSelectLocked sets
                // their sizeDelta to modifiedShape * gridSize, 201712-201740).
                ClampShapeRect(element.middle, "middle", maxWidth, maxHeight, visited, layers,
                    ref measured, ref clamped);
                ClampShapeRect(element.rotator, "rotator", maxWidth, maxHeight, visited, layers,
                    ref measured, ref clamped);
                ClampShapeRect(element.fakeMiddle, "fakeMiddle", maxWidth, maxHeight, visited, layers,
                    ref measured, ref clamped);
                ClampShapeRect(element.fakeRotator, "fakeRotator", maxWidth, maxHeight, visited, layers,
                    ref measured, ref clamped);
                // The item's outermost node: only its scale is normalized (its sizeDelta is a layout
                // carrier, not the art size).
                ClampScaleOnly(element.handler, "handler", layers, ref measured, ref clamped);

                // Base art plus every sprite-mod layer. inner/background live under rotator; the mods
                // are instantiated as children of rotator/fakeRotator (201849-201960), so walking the
                // two rotator trees covers innate and generic mods on both real and fake sides.
                ClampSpriteNode(element.background, "background", maxWidth, maxHeight, visited, layers,
                    ref measured, ref clamped);
                ClampSpriteNode(element.fakeBackground, "fakeBackground", maxWidth, maxHeight, visited,
                    layers, ref measured, ref clamped);
                ClampSpriteNode(element.inner, "inner", maxWidth, maxHeight, visited, layers,
                    ref measured, ref clamped);
                ClampSpriteNode(element.fakeInner, "fakeInner", maxWidth, maxHeight, visited, layers,
                    ref measured, ref clamped);
                ClampSpriteChildren(element.rotator, "rot", maxWidth, maxHeight, visited, layers,
                    ref measured, ref clamped);
                ClampSpriteChildren(element.fakeRotator, "fakeRot", maxWidth, maxHeight, visited, layers,
                    ref measured, ref clamped);
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Fluid transfer: layer clamp failed (" +
                    ex.GetType().Name + ")");
            }

            if (measured == 0)
            {
                return "noLayers";
            }

            return "clamped=" + clamped.ToString(CultureInfo.InvariantCulture) + "/" +
                measured.ToString(CultureInfo.InvariantCulture) + " " + layers;
        }

        /// <summary>
        /// Clamps a shape container rect (size only, never enlarged) and normalizes its scale
        /// magnitude to 1 while preserving the X sign (the game mirrors with -1, ApplyRectTransform
        /// 201602). A doubled parent scale is the other way an overlay can render 2x.
        /// </summary>
        private static void ClampShapeRect(TreeNodeRender node, string label, int maxWidth, int maxHeight,
            HashSet<TreeNodeRender> visited, StringBuilder layers, ref int measured, ref int clamped)
        {
            if (node == null || node.rectTransform == null || !visited.Add(node))
            {
                return;
            }

            RectTransform rect = node.rectTransform;
            Vector2 size = rect.sizeDelta;
            Vector3 scale = rect.localScale;
            float width = Math.Min(size.x, maxWidth);
            float height = Math.Min(size.y, maxHeight);
            float signX = Mathf.Approximately(scale.x, 0f) ? 1f : Mathf.Sign(scale.x);
            bool sizeChanged = width != size.x || height != size.y;
            bool scaleChanged = Mathf.Abs(scale.x) != 1f || scale.y != 1f || scale.z != 1f;
            if (sizeChanged)
            {
                rect.sizeDelta = new Vector2(width, height);
            }

            if (scaleChanged)
            {
                rect.localScale = new Vector3(signX, 1f, 1f);
            }

            if (sizeChanged || scaleChanged)
            {
                clamped++;
            }

            measured++;
            layers.Append(label).Append(':').Append(node.gameObject.name)
                .Append(' ').Append(size.x.ToString("0.#", CultureInfo.InvariantCulture))
                .Append('x').Append(size.y.ToString("0.#", CultureInfo.InvariantCulture))
                .Append("->").Append(width.ToString("0.#", CultureInfo.InvariantCulture)).Append('x')
                .Append(height.ToString("0.#", CultureInfo.InvariantCulture))
                .Append(" scale=").Append(scale.x.ToString("0.##", CultureInfo.InvariantCulture))
                .Append('>').Append(signX.ToString("0.##", CultureInfo.InvariantCulture)).Append(';');
        }

        /// <summary>Normalizes a node's scale magnitude only (used for the item's root node).</summary>
        private static void ClampScaleOnly(TreeNodeRender node, string label, StringBuilder layers,
            ref int measured, ref int clamped)
        {
            if (node == null || node.rectTransform == null)
            {
                return;
            }

            Vector3 scale = node.rectTransform.localScale;
            float signX = Mathf.Approximately(scale.x, 0f) ? 1f : Mathf.Sign(scale.x);
            bool changed = Mathf.Abs(scale.x) != 1f || scale.y != 1f || scale.z != 1f;
            if (changed)
            {
                node.rectTransform.localScale = new Vector3(signX, 1f, 1f);
                clamped++;
            }

            measured++;
            layers.Append(label).Append(" scale=")
                .Append(node.gameObject.name).Append(' ')
                .Append(scale.x.ToString("0.##", CultureInfo.InvariantCulture)).Append('>')
                .Append(signX.ToString("0.##", CultureInfo.InvariantCulture)).Append(';');
        }

        /// <summary>
        /// Clamps one sprite layer: sizeDelta is only ever reduced (never enlarged, so a legitimately
        /// smaller bottle sprite keeps its art), while the localScale magnitude is normalized to 1
        /// (sign preserved) so a scaled layer cannot double the visual either.
        /// </summary>
        private static void ClampSpriteNode(TreeNodeRender node, string label, int maxWidth, int maxHeight,
            HashSet<TreeNodeRender> visited, StringBuilder layers, ref int measured, ref int clamped)
        {
            if (node == null || node.rectTransform == null || !visited.Add(node))
            {
                return;
            }

            Image image = node.image;
            if (image == null || image.sprite == null)
            {
                return; // text/count nodes and empty helper nodes are not sprite layers
            }

            RectTransform rect = node.rectTransform;
            Vector2 size = rect.sizeDelta;
            Vector3 scale = rect.localScale;
            Rect nativeRect = image.sprite.rect;

            // The game always sizes these layers with Image.SetNativeSize (201722, 201835, 201862), so
            // a correct sizeDelta never exceeds the sprite's own pixel rect. Capping at both the shape
            // pixels AND the native sprite rect means even a wrong modifiedShape cannot keep a stale
            // 128x128 overlay (2x an xl sprite) on screen.
            float capWidth = nativeRect.width > 0f ? Math.Min(maxWidth, nativeRect.width) : maxWidth;
            float capHeight = nativeRect.height > 0f ? Math.Min(maxHeight, nativeRect.height) : maxHeight;
            float width = Math.Min(size.x, capWidth);
            float height = Math.Min(size.y, capHeight);
            float signX = Mathf.Approximately(scale.x, 0f) ? 1f : Mathf.Sign(scale.x);

            bool sizeChanged = width != size.x || height != size.y;
            bool scaleChanged = Mathf.Abs(scale.x) != 1f || scale.y != 1f || scale.z != 1f;
            if (sizeChanged)
            {
                rect.sizeDelta = new Vector2(width, height);
            }

            if (scaleChanged)
            {
                rect.localScale = new Vector3(signX, 1f, 1f);
            }

            if (sizeChanged || scaleChanged)
            {
                clamped++;
            }

            measured++;
            layers.Append(label).Append(':').Append(node.gameObject.name).Append('/')
                .Append(image.sprite.name)
                .Append(" native=").Append(nativeRect.width.ToString("0.#", CultureInfo.InvariantCulture))
                .Append('x').Append(nativeRect.height.ToString("0.#", CultureInfo.InvariantCulture))
                .Append(" size=").Append(size.x.ToString("0.#", CultureInfo.InvariantCulture)).Append('x')
                .Append(size.y.ToString("0.#", CultureInfo.InvariantCulture)).Append("->")
                .Append(width.ToString("0.#", CultureInfo.InvariantCulture)).Append('x')
                .Append(height.ToString("0.#", CultureInfo.InvariantCulture))
                .Append(" scale=").Append(scale.x.ToString("0.##", CultureInfo.InvariantCulture))
                .Append('>').Append(signX.ToString("0.##", CultureInfo.InvariantCulture)).Append(';');
        }

        /// <summary>Walks a rotator subtree and clamps every sprite layer it owns (innate + mods).</summary>
        private static void ClampSpriteChildren(TreeNodeRender parent, string label, int maxWidth,
            int maxHeight, HashSet<TreeNodeRender> visited, StringBuilder layers, ref int measured,
            ref int clamped)
        {
            if (parent == null || parent.transform == null)
            {
                return;
            }

            TreeNodeRender[] children = parent.transform.GetComponentsInChildren<TreeNodeRender>(true);
            for (int i = 0; i < children.Length; i++)
            {
                ClampSpriteNode(children[i], label + i.ToString(CultureInfo.InvariantCulture), maxWidth,
                    maxHeight, visited, layers, ref measured, ref clamped);
            }
        }

        /// <summary>
        /// Factory-fresh `water_jug` baseline for the probe: shapes, sprite path and overlay sizes
        /// before the terminal ever touches the item. The item is destroyed immediately.
        /// </summary>
        public static string DescribeFreshJug()
        {
            GameItem jug = null;
            try
            {
                // the factory product never gets a uniqueId or ownership state
                // (unlike DirectoryMaster.Item, 8472), so a diagnostic cannot pollute the save.
                Func<GameItem> factory = DirectoryMaster.GetFactory<GameItem>(Ae2.GAME_WATER_JUG);
                jug = factory != null ? factory() : null;
                if (jug == null)
                {
                    return "freshJug=unavailable";
                }

                return "freshJug[" + DescribeContainerState(jug) + "]";
            }
            catch (Exception ex)
            {
                return "freshJug=error(" + ex.GetType().Name + ")";
            }
            finally
            {
                try
                {
                    jug?.Destroy();
                }
                catch (Exception)
                {
                    // Diagnostics cleanup only.
                }
            }
        }


        /// <summary>True when <paramref name="item"/> carries the game's liquid-container tag.</summary>
        public static bool IsLiquidContainer(GameItem item)
        {
            if (item == null)
            {
                return false;
            }

            try
            {
                return item.IsTag(WaterHelper.LIQUID_CONTAINER_TAG);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// First liquid container in <paramref name="candidates"/> with free capacity. Order is the
        /// caller's order (the backpack's own child order), so behavior is deterministic.
        /// </summary>
        public static bool TryFindContainerWithFreeCapacity(IReadOnlyList<GameItem> candidates,
            out GameItem container)
        {
            container = null;
            if (candidates == null)
            {
                return false;
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                GameItem item = candidates[i];
                if (!IsLiquidContainer(item))
                {
                    continue;
                }

                int free;
                try
                {
                    free = WaterHelper.GetFreeCapacity(item); // 68957, µL
                }
                catch (Exception)
                {
                    continue;
                }

                if (free > 0)
                {
                    container = item;
                    return true;
                }
            }

            return false;
        }

        /// <summary>First liquid container in <paramref name="candidates"/> that holds any liquid.</summary>
        public static bool TryFindContainerWithContent(IReadOnlyList<GameItem> candidates,
            out GameItem container)
        {
            container = null;
            if (candidates == null)
            {
                return false;
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                GameItem item = candidates[i];
                if (!IsLiquidContainer(item))
                {
                    continue;
                }

                long volume;
                try
                {
                    volume = WaterHelper.GetCurrentCapacityUL(item); // 69029, µL
                }
                catch (Exception)
                {
                    continue;
                }

                if (volume > 0L)
                {
                    container = item;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Snapshot of the backpack's items. GameInventory.childItems returns a fresh list (203xxx),
        /// so the caller may hold it while the transfer mutates the backpack.
        /// </summary>
        public static IReadOnlyList<GameItem> BackpackItems()
        {
            try
            {
                EmporiumEntry entry = EmporiumEntry.Instance;
                if (entry == null || entry.invElement == null)
                {
                    return new GameItem[0];
                }

                return entry.invElement.childItems;
            }
            catch (Exception)
            {
                return new GameItem[0];
            }
        }

        public static bool TryFindBackpackContainerWithFreeCapacity(out GameItem container)
        {
            container = null;
            return TryFindContainerWithFreeCapacity(BackpackItems(), out container);
        }

        public static bool TryFindBackpackContainerWithContent(out GameItem container)
        {
            container = null;
            return TryFindContainerWithContent(BackpackItems(), out container);
        }
    }
}
