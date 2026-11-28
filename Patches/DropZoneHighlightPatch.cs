// suppress the game's green/red drag highlight for the terminal's invisible drop grid.
//
// ItemMouseDragHandler.UpdateDropTarget calls
// inventory.HighlightWholeInventory(color) at 217147 and, for an item target,
// inventory.HighlightSlot(...) at 217157. GameGridInventory overrides both at 194811
// (HighlightSlot) and 194841 (HighlightWholeInventory). Both callers null-check the returned list:
// 217147: List<TreeNodeRender> list = inventory.HighlightWholeInventory(...);
// if (list != null) { hoverInventoryNodes.AddRange(list); }
// 217157: List<TreeNodeRender> list2 = incompleteSlotInInventory?.inventory?.HighlightSlot(...);
// if (list2 != null) { hoverHighlightNodes.AddRange(list2); }
// Other callers (214717, 217041, 217279, 217908, 218157, 218161) either null-check or ignore the
// return value, so a null result is safe.
//
// The prefix is identity-based: only TerminalDropZone.IsDropGrid(__instance) short-circuits; drive
// grids and shop containers are untouched. The mod loader applies [HarmonyPatch] classes
// automatically .
//
using System.Collections.Generic;
using AE2DeepSpace.UI;
using HarmonyLib;

namespace AE2DeepSpace.Patches
{
    [HarmonyPatch(typeof(GameGridInventory), nameof(GameGridInventory.HighlightWholeInventory))]
    public static class DropZoneHighlightWholeInventoryPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(GameGridInventory __instance,
            ref List<TreeNodeRender> __result)
        {
            if (!TerminalDropZone.IsDropGrid(__instance))
            {
                return true;
            }

            __result = null;
            return false;
        }
    }

    [HarmonyPatch(typeof(GameGridInventory), nameof(GameGridInventory.HighlightSlot))]
    public static class DropZoneHighlightSlotPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(GameGridInventory __instance,
            ref List<TreeNodeRender> __result)
        {
            if (!TerminalDropZone.IsDropGrid(__instance))
            {
                return true;
            }

            __result = null;
            return false;
        }
    }
}
