// fix — item transform normalization after leaving the terminal drop grid.
//
// Root cause of the "huge jug" (verified in the decompile, full reference at
// * The drop grid is stretched to the terminal's 64 px cell pitch by scaling its PixelElement
// handler (UI/TerminalDropZone.AttachToHost): localScale = cellPitch / 16 = 68/16 = 4.25.
// * Every inventory move first removes the item from its old inventory:
// SlotMarker.TryAcceptOnce (203062, Expel at 203091) -> item.parentInventory?.Expel(item) ->
// GameGridInventory.Expel (195026) -> PixelElement.RemoveRenderingParent (211782-211790) ->
// TreeNodeRender.ResetParent (214319)
// > SetParent(RenderHandler.tempRoot, worldPositionStays: true).
// With worldPositionStays: true Unity BAKES the parent lossyScale ratio into the item's
// handler.localScale, so an item leaving the 4.25x drop grid keeps localScale 4.25 even after
// it is re-parented into the (scale 1) backpack (SetParent(..., false), 214299).
// * The fake drag-ghost subtree has the same problem through ToggleFakeBackground (202158-202166),
// which re-parents fakeMiddle between handler and overlayRoot with worldPositionStays: true and
// never restores its localScale (UpdateRectTransform, 201590-201604, only copies rotator's
// scale to fakeRotator, not middle's scale to fakeMiddle). That is the residual "0.47".
//
// The fix is applied only when OUR code moves an item out of our own drop grid (and when we place
// an extracted item): normalize the item's render chain back to localScale 1 (sign preserved, the
// game mirrors with -1: ApplyRectTransform 201609, flip negation 202218/202225). The game's own
// inventories are never touched. No reflection: handler/middle/rotator/fakeMiddle/fakeRotator are
// public (201495-201513) and PixelElement.handler is part of the public interface (211704-211724).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace AE2DeepSpace.Core
{
    public static class ItemPresentation
    {
        /// <summary>
        /// Normalizes an item element's transform chain after it has been moved out of a scaled
        /// inventory: handler, middle, rotator, fakeMiddle and fakeRotator are set to localScale
        /// magnitude 1 with the X sign preserved, and every other TreeNodeRender below the item
        /// (base art, inner, all innate/generic sprite-mod layers, text nodes) gets the same
        /// magnitude normalization. Sizes are NOT touched. Returns a compact report for the probe.
        /// </summary>
        public static string ResetTransform(GameItem item)
        {
            if (item == null)
            {
                return "null";
            }

            GameItemElement element = item as GameItemElement;
            if (element != null)
            {
                try
                {
                    if (element.IsDestroyed())
                    {
                        return "destroyed";
                    }
                }
                catch (Exception)
                {
                    // Fall through and try the reset; a missing node is handled per node below.
                }
            }

            StringBuilder layers = new StringBuilder();
            HashSet<TreeNodeRender> visited = new HashSet<TreeNodeRender>();
            int measured = 0;
            int changed = 0;

            try
            {
                if (element != null)
                {
                    ResetNodeScale(element.handler, "handler", visited, layers, ref measured, ref changed);
                    ResetNodeScale(element.middle, "middle", visited, layers, ref measured, ref changed);
                    ResetNodeScale(element.rotator, "rotator", visited, layers, ref measured, ref changed);
                    ResetNodeScale(element.fakeMiddle, "fakeMiddle", visited, layers, ref measured, ref changed);
                    ResetNodeScale(element.fakeRotator, "fakeRotator", visited, layers, ref measured, ref changed);

                    // Base background/inner and every sprite overlay the game ever creates live
                    // below handler or under the fake subtree (201819-201960).
                    ResetDescendants(element.handler, "root", visited, layers, ref measured, ref changed);
                    ResetDescendants(element.fakeRotator, "fakeRot", visited, layers, ref measured, ref changed);
                }
                else
                {
                    // Generic fallback: PixelElement.handler is public API (211704).
                    PixelElement pixel = item as PixelElement;
                    if (pixel != null)
                    {
                        ResetNodeScale(pixel.handler, "handler", visited, layers, ref measured,
                            ref changed);
                    }
                }
            }
            catch (Exception ex)
            {
                return "error(" + ex.GetType().Name + ") reset=" +
                    changed.ToString(CultureInfo.InvariantCulture) + "/" +
                    measured.ToString(CultureInfo.InvariantCulture);
            }

            if (measured == 0)
            {
                return "noLayers";
            }

            return "reset=" + changed.ToString(CultureInfo.InvariantCulture) + "/" +
                measured.ToString(CultureInfo.InvariantCulture) + " " + layers;
        }

        /// <summary>
        /// Probe line for a returned/placed item: its world scale, its parent inventory's scale and
        /// the local scale of each node of the item's render chain. Expected after the reset:
        /// handler/middle/rotator/fake all 1 and worldScale == the inventory's normal scale.
        /// </summary>
        public static string DescribeScaleChain(GameItem item)
        {
            if (item == null)
            {
                return "null";
            }

            string parentName = "null";
            string parentType = "null";
            Vector3 parentScale = Vector3.one;
            Vector3 worldScale = Vector3.one;
            string chain = "unavailable";
            bool hasParent = false;

            try
            {
                GameInventory parent = item.parentInventory;
                if (parent != null)
                {
                    hasParent = true;
                    parentName = string.IsNullOrEmpty(parent.identifier) ? "?" : parent.identifier;
                    parentType = parent.GetType().Name;
                    PixelElement parentPixel = parent as PixelElement;
                    if (parentPixel != null && parentPixel.handler != null &&
                        parentPixel.handler.rectTransform != null)
                    {
                        parentScale = parentPixel.handler.rectTransform.lossyScale;
                    }
                }
            }
            catch (Exception)
            {
                parentName = "?";
                parentType = "?";
            }

            try
            {
                GameItemElement element = item as GameItemElement;
                if (element != null)
                {
                    if (element.handler != null && element.handler.rectTransform != null)
                    {
                        worldScale = element.handler.rectTransform.lossyScale;
                    }

                    chain = "handler=" + ScaleText(element.handler) +
                        " middle=" + ScaleText(element.middle) +
                        " rotator=" + ScaleText(element.rotator) +
                        " fakeMiddle=" + ScaleText(element.fakeMiddle) +
                        " fakeRotator=" + ScaleText(element.fakeRotator);
                }
                else
                {
                    PixelElement pixel = item as PixelElement;
                    if (pixel != null && pixel.handler != null && pixel.handler.rectTransform != null)
                    {
                        worldScale = pixel.handler.rectTransform.lossyScale;
                        chain = "handler=" + ScaleText(pixel.handler);
                    }
                }
            }
            catch (Exception)
            {
                chain = "?";
            }

            return "worldScale=" + FormatScale(worldScale) +
                " parentScale=" + FormatScale(parentScale) +
                (hasParent ? " parent=" + parentType + ":" + parentName : " parent=none") +
                " chain[" + chain + "]";
        }

        private static void ResetNodeScale(TreeNodeRender node, string label,
            HashSet<TreeNodeRender> visited, StringBuilder layers, ref int measured, ref int changed)
        {
            if (node == null || node.rectTransform == null || !visited.Add(node))
            {
                return;
            }

            RectTransform rect = node.rectTransform;
            Vector3 scale = rect.localScale;
            float signX = Mathf.Approximately(scale.x, 0f) ? 1f : Mathf.Sign(scale.x);
            bool needsReset = Mathf.Abs(scale.x) != 1f || scale.y != 1f || scale.z != 1f;
            if (needsReset)
            {
                rect.localScale = new Vector3(signX, 1f, 1f);
                changed++;
            }

            measured++;
            layers.Append(label).Append(':').Append(node.gameObject.name)
                .Append(" scale=").Append(FormatScale(scale))
                .Append('>').Append(FormatScale(new Vector3(signX, 1f, 1f))).Append(';');
        }

        private static void ResetDescendants(TreeNodeRender parent, string label,
            HashSet<TreeNodeRender> visited, StringBuilder layers, ref int measured, ref int changed)
        {
            if (parent == null || parent.transform == null)
            {
                return;
            }

            TreeNodeRender[] children = parent.transform.GetComponentsInChildren<TreeNodeRender>(true);
            for (int i = 0; i < children.Length; i++)
            {
                ResetNodeScale(children[i], label + i.ToString(CultureInfo.InvariantCulture),
                    visited, layers, ref measured, ref changed);
            }
        }

        private static string ScaleText(TreeNodeRender node)
        {
            if (node == null || node.rectTransform == null)
            {
                return "null";
            }

            return FormatScale(node.rectTransform.localScale);
        }

        private static string FormatScale(Vector3 scale)
        {
            return scale.x.ToString("0.###", CultureInfo.InvariantCulture) + "," +
                scale.y.ToString("0.###", CultureInfo.InvariantCulture) + "," +
                scale.z.ToString("0.###", CultureInfo.InvariantCulture);
        }
    }
}
