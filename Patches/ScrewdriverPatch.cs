// teach the base-game screwdriver to disassemble AE2 storage cells.
// the same three delegates also accept a crafting unit that has an installed component
// A unit without a component or with a running CPU job is refused by
// CraftingDisassembly.IsDisassemblable, so the screwdriver highlight follows the real rule.
//
// ToolDirectory.CreateScrewdriver builds the screwdriver
// and installs three drag-tool delegates on it:
// * mayThisTargetItemFunc / canThisTargetItemFunc : Func<GameItem source, GameItem target, bool>
// * onThisTargetItemFunc : Action<GameItem source, GameItem target>
// All three are plain get/set properties on GameItem , so a
// Harmony Postfix can append our predicates with `+=` (which compiles to Delegate.Combine). The game's
// MayTarget/CanTarget reduce the multicast delegate with InvokeAllReduce(..., BoolReduceOR)
// so our entry only needs to answer for AE2 cells; every other target
// keeps the base-game behavior.
//
// The game applies [HarmonyPatch] classes automatically when a mod assembly loads (ModdingGuide
// "Harmony 补丁": "你不需要自己调用 Harmony.PatchAll"), so this file has no manual PatchAll call.
//
using AE2DeepSpace.Core;
using HarmonyLib;

namespace AE2DeepSpace.Patches
{
    [HarmonyPatch(typeof(ToolDirectory), "CreateScrewdriver")]
    public static class ScrewdriverPatch
    {
        [HarmonyPostfix]
        private static void Postfix(GameItem __result)
        {
            if (__result == null)
            {
                return;
            }

            // Predicate (may + can): target is one of our cells, owned by the player, and empty.
            // GeneralHelper.IsItemOwned is decompile 38625; CellDisassembly re-checks emptiness at
            // action time because a target can change between the probe and the drop.
            __result.mayThisTargetItemFunc += (source, target) =>
                target != null &&
                target.IsTag(Ae2.AE2_CELL_TAG) &&
                GeneralHelper.IsItemOwned(target) &&
                CellDisassembly.IsDisassemblable(target, out _);

            __result.canThisTargetItemFunc += (source, target) =>
                target != null &&
                target.IsTag(Ae2.AE2_CELL_TAG) &&
                GeneralHelper.IsItemOwned(target) &&
                CellDisassembly.IsDisassemblable(target, out _);

            // Action: identical to the base-game screwdriver branches (18049-18066) — create the parts,
            // place them, then destroy the target. A non-empty cell is refused inside TryDisassemble.
            __result.onThisTargetItemFunc += (source, target) =>
            {
                if (target != null && target.IsTag(Ae2.AE2_CELL_TAG))
                {
                    CellDisassembly.TryDisassemble(source, target);
                }
            };

            // crafting units. The unit must carry a recognized storage component and its CPU
            // must have no running-job marker. The action creates a fresh empty unit, places it and the
            // component, then destroys the original (CraftingDisassembly).
            __result.mayThisTargetItemFunc += (source, target) =>
                target != null &&
                target.IsTag(Ae2.AE2_CRAFTING_UNIT_TAG) &&
                GeneralHelper.IsItemOwned(target) &&
                CraftingDisassembly.IsDisassemblable(target, out _);

            __result.canThisTargetItemFunc += (source, target) =>
                target != null &&
                target.IsTag(Ae2.AE2_CRAFTING_UNIT_TAG) &&
                GeneralHelper.IsItemOwned(target) &&
                CraftingDisassembly.IsDisassemblable(target, out _);

            __result.onThisTargetItemFunc += (source, target) =>
            {
                if (target != null && target.IsTag(Ae2.AE2_CRAFTING_UNIT_TAG))
                {
                    CraftingDisassembly.TryDisassemble(source, target);
                }
            };
        }
    }
}
