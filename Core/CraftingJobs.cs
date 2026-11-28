// running-job marker and reason strings. The engine lives in Core/CraftingJob.cs;
// both halves are one partial class so call sites (CraftingCpu membership hooks,
// CraftingUnit component changes, CraftingDisassembly) keep their exact public surface.
//
// A "running job" for the mutation guards is any CPU whose members still carry an enabled, non-empty
// AE2_CPU_JOBS tag. writes the real payload there; cancellation refunds it before the
// member is removed.
using System;
using System.Collections.Generic;

namespace AE2DeepSpace.Core
{
    public static partial class CraftingJobs
    {
        // Reason strings are diagnostics only; they are never shown to the player and never
        // localized. They are written to the mod log when jobs are cancelled.
        public const string REASON_MEMBER_ADDED = "cpu member added";
        public const string REASON_MEMBER_REMOVED = "cpu member removed";
        public const string REASON_COMPONENT_CHANGED = "storage component changed";
        public const string REASON_DISASSEMBLE = "cpu disassembled";

        /// <summary>
        /// True when an item carries the running-job marker. Reads the authoritative `state` tag set
        /// (the same set SaveManager encodes), never a cached field.
        /// </summary>
        public static bool HasJobMarker(GameItem item)
        {
            try
            {
                if (item == null || item.state == null || item.state.dict == null)
                {
                    return false;
                }

                if (!item.state.dict.TryGetValue(Ae2.AE2_CPU_JOBS, out TagState tag) || tag == null)
                {
                    return false;
                }

                return tag.IsEnabled() && !string.IsNullOrEmpty(tag.GetString());
            }
            catch (Exception)
            {
                // A destroyed item can throw on member access; treat it as not running.
                return false;
            }
        }

        /// <summary>
        /// True when the item's CPU has a job that must not be interrupted (queued/running), or a
        /// marker that cannot be decoded (conservatively treated as running). Terminal jobs do not
        /// block: disassembly/material removal cancels and refunds them through CancelForCpu.
        /// </summary>
        public static bool IsRunningForItem(GameItem item)
        {
            int cpuId = CraftingCpu.FindCpuIdForItem(item);
            if (cpuId == 0)
            {
                return HasJobMarker(item);
            }

            return IsRunningForCpu(cpuId);
        }

        /// <summary>
        /// Recomputes the shop's CPUs and reports whether any member of <paramref name="cpuId"/>
        /// carries an active job (or an undecodable marker). 0 means "no CPU" and returns false.
        /// </summary>
        public static bool IsRunningForCpu(int cpuId)
        {
            if (cpuId == 0)
            {
                return false;
            }

            List<CraftingCpuInfo> cpus = CraftingCpu.FindCpus();
            for (int i = 0; i < cpus.Count; i++)
            {
                CraftingCpuInfo cpu = cpus[i];
                if (cpu == null || cpu.Id != cpuId)
                {
                    continue;
                }

                bool marker = false;
                for (int member = 0; member < cpu.Members.Count; member++)
                {
                    if (HasJobMarker(cpu.Members[member]))
                    {
                        marker = true;
                        break;
                    }
                }

                if (!marker)
                {
                    return false;
                }

                List<CraftingJob> jobs = ReadJobs(cpu);
                if (jobs.Count == 0)
                {
                    return true; // corrupt/stale payload: never allow a destructive action
                }

                for (int job = 0; job < jobs.Count; job++)
                {
                    if (jobs[job] != null && IsActiveState(jobs[job].state))
                    {
                        return true;
                    }
                }

                return false;
            }

            return false;
        }
    }
}
