// nightly import/export hook.
//
// HopperHelper.RunWindow(int window) is public static . The game's
// PlayerStore.EndNight calls it three times (99023, 99029, 99034) and the hoppers run before our
// postfix returns, so an import at window 1 sees hopper output and an export at window 3 feeds
// anything that reads the shop after EndNight.
//
// The mod loader applies [HarmonyPatch] classes automatically , matching
// the existing ScrewdriverPatch. Only game types are patched. NightlyTick.HandleRunWindow performs the
// sleep-window/decoding gating and swallows every exception so the base-game night can never break.
//
using AE2DeepSpace.Core;
using HarmonyLib;

namespace AE2DeepSpace.Patches
{
    [HarmonyPatch(typeof(HopperHelper), "RunWindow")]
    public static class HopperTickPatch
    {
        [HarmonyPostfix]
        private static void Postfix(int window)
        {
            NightlyTick.HandleRunWindow(window);
        }
    }
}
