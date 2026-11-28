// keep an equipped liquid container equipped while the player right-clicks inside the
// ME Terminal window.
//
// The game's equipment handler cancels itself on the secondary-click key:
// * ItemSelectHandler.OnEventPress(ISet<KeyCode> keysPressed), 218062-218070:
// if (keysPressed.Contains(secondaryKey)) { if (isEquipped) OnEventReset; }
// * ItemSelectHandler.Cancel, 218051-218060: OnEventReset when isEquipped.
// Both paths run for ANY right-click, including one on a terminal cell, so the equipped jug was
// dropped as soon as the player right-clicked to start the virtual-fluid fill mode.
//
// The prefixes are identity/time-scoped: they short-circuit ONLY when the terminal window is open
// and the pointer is inside its rect (TerminalWindow.IsPointerOverWindow). Right-clicking anywhere
// outside the terminal still un-equips exactly as before. The mod loader applies [HarmonyPatch]
// classes automatically .
//
using System.Collections.Generic;
using AE2DeepSpace.UI;
using HarmonyLib;
using UnityEngine;

namespace AE2DeepSpace.Patches
{
    [HarmonyPatch(typeof(ItemSelectHandler), "OnEventPress")]
    public static class EquipmentSecondaryClickPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(ItemSelectHandler __instance, ISet<KeyCode> keysPressed)
        {
            if (__instance == null || keysPressed == null)
            {
                return true;
            }

            // secondaryKey is ItemSelectHandler's own public mapping of "secondary_click" (217850).
            if (!keysPressed.Contains(__instance.secondaryKey))
            {
                return true;
            }

            return !TerminalWindow.IsPointerOverWindow();
        }
    }

    [HarmonyPatch(typeof(ItemSelectHandler), "Cancel")]
    public static class EquipmentCancelPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(ItemSelectHandler __instance, ref bool __result)
        {
            if (__instance == null || !__instance.IsEquipped)
            {
                return true;
            }

            if (!TerminalWindow.IsPointerOverWindow())
            {
                return true;
            }

            // Report "nothing to cancel" and leave the equipment intact. Returning false (rather than
            // true) keeps the game's Escape chain moving, so the terminal can still close normally.
            __result = false;
            return false;
        }
    }
}
