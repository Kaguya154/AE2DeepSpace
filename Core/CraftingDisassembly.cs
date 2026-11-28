// screwdriver disassembly of a crafting unit .
//
// A crafting unit with an installed storage component separates into: a factory-new EMPTY crafting
// unit + the SAME component item that was in the slot. The component is never cloned or consumed.
// A unit without a component is refused (there is nothing to separate), and so is a unit whose CPU
// currently has a running job (; uses CraftingJobs' marker stub so the
// refusal path is already testable).
//
// Placement mirrors CellDisassembly and the base-game screwdriver: parts are placed BEFORE the target
// is destroyed. The component starts inside the unit slot, so it is moved by GraphUtils.TryAcceptAll,
// which expels it from the slot first (SlotMarker.TryAcceptOnce, 203091). If that placement fails,
// the rollback re-installs the component into the unit and removes/destroys the temporary empty unit,
// leaving the original completely intact.
//
using System;
using System.Collections.Generic;

namespace AE2DeepSpace.Core
{
    public static class CraftingDisassembly
    {
        // Set from ModEntry.Init (manifest-scoped). Optional: every path tolerates a null log.
        public static ModLog Log { get; set; }

        /// <summary>
        /// True only for a crafting unit that may be destroyed: it carries AE2_CRAFTING_UNIT_TAG, has
        /// a recognized universal component installed, and its CPU has no running-job marker.
        /// <paramref name="reasonKey"/> is a localization key, never user-facing prose.
        /// </summary>
        public static bool IsDisassemblable(GameItem unit, out string reasonKey)
        {
            reasonKey = null;
            if (unit == null || !unit.IsTag(Ae2.AE2_CRAFTING_UNIT_TAG))
            {
                reasonKey = Ae2.DISASSEMBLY_REASON_NOT_CELL_KEY;
                return false;
            }

            // A destroyed unit keeps its tags; reject it so a repeated drop action is a no-op.
            if (unit is GameItemElement element && element.IsDestroyed())
            {
                reasonKey = Ae2.DISASSEMBLY_REASON_NOT_CELL_KEY;
                return false;
            }

            if (CraftingJobs.IsRunningForItem(unit))
            {
                reasonKey = Ae2.DISASSEMBLY_REASON_CPU_JOB_RUNNING_KEY;
                return false;
            }

            GameItem component = Items.CraftingUnit.GetInstalledComponent(unit);
            if (component == null || !CellTiers.TryComponentTier(component.identifier, out _))
            {
                reasonKey = Ae2.DISASSEMBLY_REASON_CRAFTING_NO_COMPONENT_KEY;
                return false;
            }

            return true;
        }

        /// <summary>Disassembles a unit into an empty unit + its component; both must be placed.</summary>
        public static bool TryDisassemble(GameItem tool, GameItem unit)
        {
            return TryDisassemble(tool, unit, out _, out _);
        }

        /// <summary>
        /// Same operation, reporting the placed parts. On any failure both out parameters are null and
        /// the original unit/component are unchanged.
        /// </summary>
        public static bool TryDisassemble(
            GameItem tool,
            GameItem unit,
            out GameItem emptyUnit,
            out GameItem component)
        {
            emptyUnit = null;
            component = null;

            if (!IsDisassemblable(unit, out string reasonKey))
            {
                LogFailure(SafeName(unit), reasonKey);
                return false;
            }

            GameItem installed = Items.CraftingUnit.GetInstalledComponent(unit);
            if (installed == null)
            {
                // Defensive: IsDisassemblable just checked this.
                LogFailure(SafeName(unit), Ae2.DISASSEMBLY_REASON_CRAFTING_NO_COMPONENT_KEY);
                return false;
            }

            string unitName = SafeName(unit);
            GameItem newUnit = null;
            Items.CraftingComponentSlot slot = Items.CraftingUnit.GetContentSlot(unit);
            if (slot == null)
            {
                LogFailure(unitName, Ae2.DISASSEMBLY_REASON_CRAFTING_NO_COMPONENT_KEY);
                return false;
            }

            // hook. Called BEFORE the component leaves its slot so can still
            // resolve the CPU and stop/refund its jobs. 's stub only logs.
            int cpuId = CraftingCpu.FindCpuIdForItem(unit);
            CraftingJobs.CancelForCpu(cpuId, CraftingJobs.REASON_DISASSEMBLE);

            // Cancellation refunds held outputs to the network first. If the network was full, the
            // leftovers stay in the job storage on this unit and this is the
            // deterministic host, so destroying it would destroy those units. Fail closed: leave the
            // unit intact and let the player free space or clear the job, then disassemble again.
            if (CraftingJobs.HasJobMarker(unit))
            {
                LogFailure(unitName, Ae2.UI_JOB_ERROR_OUTPUT_BLOCKED_KEY);
                return false;
            }

            try
            {
                // factory-created parts get a fresh uniqueId and are owned.
                newUnit = DirectoryMaster.Item(Ae2.CRAFTING_UNIT);
                if (newUnit == null)
                {
                    LogFailure(unitName, Ae2.DISASSEMBLY_REASON_CREATE_FAILED_KEY);
                    return false;
                }

                List<GameInventory> candidates = BuildCandidates(tool, unit);
                for (int i = 0; i < candidates.Count; i++)
                {
                    GameInventory target = candidates[i];
                    if (target == null || !GraphUtils.CanAccept(target, newUnit))
                    {
                        continue;
                    }

                    int newUnitRemaining = GraphUtils.TryAcceptAll(target, newUnit);
                    if (newUnitRemaining != 0 || newUnit.parentInventory == null)
                    {
                        continue;
                    }

                    // The component may still be inside the unit; TryAcceptAll expels it first
                    // (203091), then places it. A failed placement leaves it unparented, so the
                    // rollback below re-installs it into the unit.
                    int componentRemaining = GraphUtils.TryAcceptAll(target, installed);
                    if (componentRemaining == 0 && ReferenceEquals(installed.parentInventory, target))
                    {
                        // Both parts are safe. Destroy is the same call CellDisassembly uses, and it
                        // expels the unit from its parent itself (202358-202381).
                        unit.Destroy();
                        CraftingCpu.Invalidate();

                        emptyUnit = newUnit;
                        component = installed;
                        Log?.Log(L(Ae2.DISASSEMBLY_SUCCESS_KEY, unitName,
                            SafeName(newUnit), SafeName(installed)));
                        return true;
                    }

                    Rollback(newUnit, unit, slot, installed);
                }

                DestroyPart(newUnit);
                LogFailure(unitName, Ae2.DISASSEMBLY_REASON_NO_SPACE_KEY);
                return false;
            }
            catch (Exception ex)
            {
                Rollback(newUnit, unit, slot, installed);
                DestroyPart(newUnit);
                Log?.Warning("Crafting-unit disassembly of '" + unitName + "' threw " +
                    ex.GetType().Name + "; the unit was left intact");
                return false;
            }
        }

        // placement

        /// <summary>
        /// Target inventories in the base-game screwdriver's order, without duplicates: the tool's
        /// inventory first, then the unit's own inventory, then the player backpack
        /// (EmporiumEntry.invElement, 219663).
        /// </summary>
        private static List<GameInventory> BuildCandidates(GameItem tool, GameItem unit)
        {
            List<GameInventory> result = new List<GameInventory>();

            AddCandidate(result, tool != null ? tool.parentInventory : null);
            AddCandidate(result, unit != null ? unit.parentInventory : null);

            try
            {
                if (EmporiumEntry.Instance != null)
                {
                    AddCandidate(result, EmporiumEntry.Instance.invElement);
                }
            }
            catch (Exception)
            {
                // Main-menu/teardown: no player inventory to fall back to.
            }

            return result;
        }

        private static void AddCandidate(List<GameInventory> candidates, GameInventory inventory)
        {
            if (inventory == null)
            {
                return;
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                if (ReferenceEquals(candidates[i], inventory))
                {
                    return;
                }
            }

            candidates.Add(inventory);
        }

        /// <summary>
        /// Removes a partially placed new unit and puts the component back into the unit slot. Best
        /// effort: a rollback failure is logged by the caller's catch path, never silently destroys the
        /// component.
        /// </summary>
        private static void Rollback(
            GameItem newUnit,
            GameItem unit,
            Items.CraftingComponentSlot slot,
            GameItem component)
        {
            try
            {
                if (newUnit != null && newUnit.parentInventory != null)
                {
                    newUnit.parentInventory.Expel(newUnit);
                }
            }
            catch (Exception)
            {
                // The caller destroys/reports the temporary unit.
            }

            try
            {
                if (component == null || slot == null)
                {
                    return;
                }

                if (component.parentInventory != null && !ReferenceEquals(component.parentInventory, slot))
                {
                    component.parentInventory.Expel(component);
                }

                if (!ReferenceEquals(slot.childItem, component))
                {
                    Items.CraftingUnit.TryRestoreComponent(unit, component);
                }
            }
            catch (Exception)
            {
                // Destruction is preferable to leaking a component; the caller still reports failure.
            }
        }

        private static void DestroyPart(GameItem item)
        {
            if (item == null)
            {
                return;
            }

            try
            {
                item.Destroy(); // 202358: expels first, so a partially placed part cannot leak.
            }
            catch (Exception)
            {
                // Cleanup must not mask the disassembly result.
            }
        }

        // logging

        private static void LogFailure(string unitName, string reasonKey)
        {
            string reason = string.IsNullOrEmpty(reasonKey) ? string.Empty : L(reasonKey);
            Log?.Warning(L(Ae2.DISASSEMBLY_FAILED_KEY, unitName, reason));
        }

        private static string SafeName(GameItem item)
        {
            if (item == null)
            {
                return "?";
            }

            try
            {
                return item.GetDisplayName(true);
            }
            catch (Exception)
            {
                try
                {
                    return item.identifier ?? "?";
                }
                catch (Exception)
                {
                    return "?";
                }
            }
        }

        private static string L(string key, params object[] args)
        {
            // localization is loaded before any hook/gameplay code runs.
            return ModHelper.GetLocalized(Ae2.MOD_ID, key, args);
        }
    }
}
