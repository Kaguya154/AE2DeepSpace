// multi-step recursive crafting execution engine .
//
// Partial extension of CraftingJobs (Core/CraftingJob.cs). Single-step jobs keep their
// exact existing path when `job.steps == null || job.steps.Count == 0`; recursive (2+ steps)
// populate `job.steps` in bottom-up topological order (C -> B -> A) and execute here with:
// * internal intermediate storage (job.intermediates) isolated from ordinary network inventory;
// * atomic per-step extraction (intermediates first, then network) with full rollback on shortfall;
// * mixed crafting + processing chains with dynamic provider selection & round-robin sharing;
// * explicit `waitingItems` tracking so only expected outputs advance waiting processing steps;
// * exact-state matching when StackSpec.exact == true && !string.IsNullOrEmpty(stateKey);
// * full persistence inside AE2_CPU_JOBS, safe cancel/refund, and save/load recovery.
using System;
using System.Collections.Generic;
using System.Globalization;
using AE2DeepSpace.Items;

namespace AE2DeepSpace.Core
{
    /// <summary>One persisted execution step in a multi-step recursive crafting job.</summary>
    [Serializable]
    public sealed class JobStep
    {
        public int stepIndex;
        public int depth;
        public string outputId;
        public int outputCount;
        public bool isCrafting;
        public string patternJson;
        public int totalCrafts;
        public int remainingCrafts;
        public int providerUid;
        public int providerSlot;
        public int waitingFor;
        public int providerCollected;
    }

    /// <summary>Explicit expected output entry for a waiting processing step .</summary>
    [Serializable]
    public sealed class JobWaiting
    {
        public int stepIndex;
        public string id;
        public int expected;
        public int received;
    }

    public static partial class CraftingJobs
    {
        // Round-robin counter for fair provider selection when multiple jobs share providers.
        private static int providerRoundRobin;

        public static bool IsMultiStep(CraftingJob job)
        {
            return job != null && job.steps != null && job.steps.Count > 0;
        }

        // submit multi-step

        private static JobSubmitResult SubmitMultiStepPlan(
            CraftingPlan plan,
            IReadOnlyList<GameItem> candidates,
            bool notifyProvider,
            int targetCpuId)
        {
            if (plan == null || !plan.Ok)
            {
                return Error(plan?.ErrorKey ?? Ae2.UI_JOB_ERROR_UNKNOWN_KEY, plan?.CycleDetail);
            }

            if (plan.HasMissing)
            {
                return Error(Ae2.UI_JOB_ERROR_MISSING_KEY, FormatMissingSummary(plan.MissingItems));
            }

            long peak = plan.PeakUnits;
            if (peak > int.MaxValue)
            {
                peak = int.MaxValue;
            }

            List<CraftingCpuInfo> cpus = CraftingCpu.FindCpus(candidates);
            if (!TryPickCpu(cpus, peak, targetCpuId, out CraftingCpuInfo accepted, out int acceptedUsed,
                    out string cpuErrorKey))
            {
                return Error(cpuErrorKey ?? Ae2.UI_JOB_ERROR_NO_CPU_KEY, null);
            }

            int day = ProviderLogic.CurrentDay();
            CraftingPlanStep rootStep = plan.PlanSteps[plan.PlanSteps.Count - 1];
            List<JobStep> jobSteps = new List<JobStep>(plan.PlanSteps.Count);
            int totalRemainingCrafts = 0;

            for (int i = 0; i < plan.PlanSteps.Count; i++)
            {
                CraftingPlanStep ps = plan.PlanSteps[i];
                totalRemainingCrafts = SaturatingAdd(totalRemainingCrafts, ps.Crafts);
                jobSteps.Add(new JobStep
                {
                    stepIndex = i,
                    depth = ps.Depth,
                    outputId = ps.OutputId,
                    outputCount = ps.PrimaryOutputPerCraft,
                    isCrafting = ps.IsCrafting,
                    patternJson = ps.PatternJson,
                    totalCrafts = ps.Crafts,
                    remainingCrafts = ps.Crafts,
                    providerUid = 0,
                    providerSlot = -1,
                    waitingFor = 0,
                    providerCollected = 0,
                });
            }

            CraftingJob job = new CraftingJob
            {
                v = Ae2.JSON_VERSION,
                id = NewJobId(accepted, day, plan.RequestedId),
                requestedId = plan.RequestedId,
                requestedCount = plan.RequestedCount,
                state = STATE_RUNNING,
                patternJson = rootStep.PatternJson,
                remaining = totalRemainingCrafts,
                intermediates = new List<JobStack>(),
                steps = jobSteps,
                waitingItems = new List<JobWaiting>(),
                error = null,
                createdDay = day,
                cpuIdHash = accepted.Id,
            };

            List<CraftingJob> stored = ReadJobs(accepted);
            stored.Add(job);
            if (!WriteJobs(accepted, stored))
            {
                return Error(Ae2.UI_JOB_ERROR_WRITE_KEY, null);
            }

            if (notifyProvider)
            {
                try
                {
                    ProviderTicker.Wake();
                }
                catch (Exception)
                {
                    // Next night/open wakes the ticker again.
                }
            }

            Log?.Log("Recursive crafting job " + job.id + " submitted to CPU #" +
                accepted.Id.ToString(CultureInfo.InvariantCulture) + " for " +
                plan.RequestedCount.ToString(CultureInfo.InvariantCulture) + " x '" +
                plan.RequestedId + "' (" + jobSteps.Count.ToString(CultureInfo.InvariantCulture) +
                " steps, peak=" + peak.ToString(CultureInfo.InvariantCulture) + ")");

            return new JobSubmitResult
            {
                Ok = true,
                Job = job,
                Cpu = accepted,
                Used = SaturatingAdd(acceptedUsed, (int)peak),
                Capacity = accepted.CapacityUnits,
            };
        }

        private static bool TryPickCpu(
            List<CraftingCpuInfo> cpus,
            long peak,
            int targetCpuId,
            out CraftingCpuInfo accepted,
            out int acceptedUsed,
            out string errorKey)
        {
            accepted = null;
            acceptedUsed = 0;
            errorKey = null;

            if (targetCpuId != 0)
            {
                CraftingCpuInfo target = FindCpuById(cpus, targetCpuId);
                if (target == null)
                {
                    errorKey = Ae2.UI_JOB_ERROR_NO_CPU_KEY;
                    return false;
                }

                if (!EvaluateCpuForJob(target, peak, out acceptedUsed, out errorKey))
                {
                    return false;
                }

                accepted = target;
                return true;
            }

            bool sawCpu = false;
            bool sawUnit = false;
            bool sawFailed = false;
            bool sawBusy = false;
            bool sawCapacity = false;

            for (int i = 0; i < cpus.Count; i++)
            {
                CraftingCpuInfo cpu = cpus[i];
                if (cpu == null)
                {
                    continue;
                }

                sawCpu = true;
                if (cpu.Units == null || cpu.Units.Count == 0 || cpu.CapacityUnits <= 0)
                {
                    continue;
                }

                sawUnit = true;
                if (EvaluateCpuForJob(cpu, peak, out int used, out string reason))
                {
                    accepted = cpu;
                    acceptedUsed = used;
                    return true;
                }

                if (string.Equals(reason, Ae2.UI_JOB_ERROR_CPU_FAILED_KEY, StringComparison.Ordinal))
                {
                    sawFailed = true;
                }
                else if (string.Equals(reason, Ae2.UI_JOB_ERROR_CAPACITY_KEY, StringComparison.Ordinal))
                {
                    sawCapacity = true;
                }
                else if (string.Equals(reason, Ae2.UI_JOB_ERROR_CPU_BUSY_KEY, StringComparison.Ordinal))
                {
                    sawBusy = true;
                }
            }

            if (!sawCpu || !sawUnit)
            {
                errorKey = Ae2.UI_JOB_ERROR_NO_CPU_KEY;
            }
            else if (sawFailed)
            {
                errorKey = Ae2.UI_JOB_ERROR_CPU_FAILED_KEY;
            }
            else if (sawCapacity)
            {
                errorKey = Ae2.UI_JOB_ERROR_CAPACITY_KEY;
            }
            else if (sawBusy)
            {
                errorKey = Ae2.UI_JOB_ERROR_CPU_BUSY_KEY;
            }
            else
            {
                errorKey = Ae2.UI_JOB_ERROR_NO_CPU_KEY;
            }

            return false;
        }

        // metrics for multi-step

        private static int MultiStepCompletedUnits(CraftingJob job)
        {
            if (job == null || job.steps == null || job.steps.Count == 0)
            {
                return 0;
            }

            if (string.Equals(job.state, STATE_DONE, StringComparison.Ordinal))
            {
                return job.requestedCount;
            }

            JobStep root = job.steps[job.steps.Count - 1];
            if (root == null)
            {
                return 0;
            }

            int completedCrafts = Math.Max(0, root.totalCrafts - root.remainingCrafts);
            long produced = (long)completedCrafts * Math.Max(1, root.outputCount) - Math.Max(0, root.waitingFor);
            if (produced < 0L)
            {
                produced = 0L;
            }

            return produced > job.requestedCount ? job.requestedCount : (int)produced;
        }

        private static int MultiStepReservedUnits(CraftingJob job)
        {
            int held = SumIntermediates(job);
            if (!IsActiveState(job.state))
            {
                return held;
            }

            long remainingOut = 0L;
            for (int i = 0; i < job.steps.Count; i++)
            {
                JobStep step = job.steps[i];
                if (step == null)
                {
                    continue;
                }

                PatternInfo info = ParsePattern(step.patternJson);
                int perCraft = info.Valid && info.TotalOutputUnits > 0
                    ? info.TotalOutputUnits
                    : Math.Max(1, step.outputCount);
                remainingOut += (long)Math.Max(0, step.remainingCrafts) * perCraft;
                remainingOut += Math.Max(0, step.waitingFor);
            }

            long total = held + remainingOut + Math.Max(0, job.requestedCount);
            return total > int.MaxValue ? int.MaxValue : (int)total;
        }

        // multi-step execution

        private static bool AdvanceMultiStepJob(
            IReadOnlyList<GameItem> candidates,
            List<CraftingCpuInfo> allCpus,
            CraftingCpuInfo cpu,
            CraftingJob job,
            NetworkStorage network,
            ModLog log,
            bool notifyProviders,
            out bool changed,
            out bool inventoryChanged)
        {
            changed = false;
            inventoryChanged = false;

            if (job == null || job.steps == null || job.steps.Count == 0)
            {
                return false;
            }

            if (string.Equals(job.state, STATE_QUEUED, StringComparison.Ordinal))
            {
                job.state = STATE_RUNNING;
                changed = true;
            }

            if (!string.Equals(job.state, STATE_RUNNING, StringComparison.Ordinal))
            {
                return false;
            }

            int tokens = Math.Max(1, cpu.Parallelism);
            bool anyRemaining = false;

            for (int s = 0; s < job.steps.Count && string.Equals(job.state, STATE_RUNNING, StringComparison.Ordinal); s++)
            {
                JobStep step = job.steps[s];
                if (step == null || (step.remainingCrafts <= 0 && step.waitingFor <= 0))
                {
                    continue;
                }

                PatternInfo info = ParsePattern(step.patternJson);
                if (!info.Valid || info.HasFluid)
                {
                    FailMultiStepJob(job, info.HasFluid ? ERROR_FLUID : ERROR_PATTERN,
                        candidates, network, log);
                    changed = true;
                    return false;
                }

                if (step.isCrafting)
                {
                    while (tokens > 0 && step.remainingCrafts > 0 &&
                        string.Equals(job.state, STATE_RUNNING, StringComparison.Ordinal))
                    {
                        StepReadiness readiness = CheckStepInputsReady(job, s, info, network, out string missingErr);
                        if (readiness == StepReadiness.WaitingForDependency)
                        {
                            break;
                        }

                        if (readiness == StepReadiness.Missing)
                        {
                            FailMultiStepJob(job, missingErr, candidates, network, log);
                            changed = true;
                            return false;
                        }

                        if (!ExecuteMultiStepCraft(job, info, network, out string stepErr))
                        {
                            FailMultiStepJob(job, stepErr, candidates, network, log);
                            changed = true;
                            return false;
                        }

                        step.remainingCrafts--;
                        tokens--;
                        changed = true;
                        inventoryChanged = true;
                    }
                }
                else
                {
                    // Processing step: first collect any in-flight waiting outputs, then dispatch next batch.
                    if (step.waitingFor > 0)
                    {
                        bool ok = AdvanceMultiStepProcessingCollect(candidates, job, s, step, network,
                            log, notifyProviders, out bool stepChanged, out bool invChanged);
                        if (stepChanged)
                        {
                            changed = true;
                        }

                        if (invChanged)
                        {
                            inventoryChanged = true;
                        }

                        if (!ok)
                        {
                            return false; // job failed inside collect
                        }
                    }

                    if (step.waitingFor == 0 && step.remainingCrafts > 0 &&
                        string.Equals(job.state, STATE_RUNNING, StringComparison.Ordinal))
                    {
                        StepReadiness readiness = CheckStepInputsReady(job, s, info, network, out string missingErr);
                        if (readiness == StepReadiness.Missing)
                        {
                            FailMultiStepJob(job, missingErr, candidates, network, log);
                            changed = true;
                            return false;
                        }

                        if (readiness == StepReadiness.Ready)
                        {
                            bool dispatched = TryDispatchMultiStepProcessing(candidates, allCpus, job, s,
                                step, info, network, log, notifyProviders, out bool fatalFail,
                                out string dispatchErr);
                            if (fatalFail)
                            {
                                FailMultiStepJob(job, dispatchErr, candidates, network, log);
                                changed = true;
                                return false;
                            }

                            if (dispatched)
                            {
                                changed = true;
                                inventoryChanged = true;
                            }
                        }
                    }
                }

                if (step.remainingCrafts > 0 || step.waitingFor > 0)
                {
                    anyRemaining = true;
                }
            }

            // Recompute aggregate remaining counter
            int totalRem = 0;
            for (int i = 0; i < job.steps.Count; i++)
            {
                JobStep st = job.steps[i];
                if (st != null)
                {
                    totalRem = SaturatingAdd(totalRem, st.remainingCrafts + (st.waitingFor > 0 ? 1 : 0));
                }
            }

            if (job.remaining != totalRem)
            {
                job.remaining = totalRem;
                changed = true;
            }

            if (!anyRemaining && string.Equals(job.state, STATE_RUNNING, StringComparison.Ordinal))
            {
                job.state = STATE_DONE;
                job.remaining = 0;
                if (job.waitingItems != null)
                {
                    job.waitingItems.Clear();
                }

                changed = true;
                DeliverIntermediates(job, network);
                inventoryChanged = true;
                job.error = job.intermediates.Count > 0 ? ERROR_OUTPUT_BLOCKED : null;

                log?.Log("Recursive crafting job " + job.id + " done for " +
                    job.requestedCount.ToString(CultureInfo.InvariantCulture) + " x '" +
                    job.requestedId + "'" +
                    (job.intermediates.Count > 0 ? " (outputs blocked, retrying)" : string.Empty));
                return job.intermediates.Count > 0;
            }

            return anyRemaining || job.intermediates.Count > 0;
        }

        private enum StepReadiness
        {
            Ready,
            WaitingForDependency,
            Missing,
        }

        private static StepReadiness CheckStepInputsReady(
            CraftingJob job,
            int stepIndex,
            PatternInfo info,
            NetworkStorage network,
            out string missingError)
        {
            missingError = null;
            List<string> missing = null;

            for (int i = 0; i < info.Inputs.Count; i++)
            {
                InputLine line = info.Inputs[i];
                int fromIntermediates = CountIntermediates(job, line.Id, line.Exact ? line.StateKey : null);
                int fromNetwork = line.Exact && !string.IsNullOrEmpty(line.StateKey)
                    ? NetworkCountExact(network, line.Id, line.StateKey)
                    : NetworkCount(network, line.Id);
                int avail = SaturatingAdd(fromIntermediates, fromNetwork);

                if (avail < line.Count)
                {
                    if (HasIncompleteProducer(job, stepIndex, line.Id))
                    {
                        return StepReadiness.WaitingForDependency;
                    }

                    if (missing == null)
                    {
                        missing = new List<string>();
                    }

                    missing.Add(line.Id + "=" + (line.Count - avail).ToString(CultureInfo.InvariantCulture));
                }
            }

            if (missing != null && missing.Count > 0)
            {
                missingError = ERROR_MISSING_PREFIX + string.Join(",", missing);
                return StepReadiness.Missing;
            }

            return StepReadiness.Ready;
        }

        private static bool HasIncompleteProducer(CraftingJob job, int consumerStepIndex, string itemId)
        {
            if (job == null || job.steps == null || string.IsNullOrEmpty(itemId))
            {
                return false;
            }

            for (int i = 0; i < job.steps.Count; i++)
            {
                if (i == consumerStepIndex)
                {
                    continue;
                }

                JobStep st = job.steps[i];
                if (st == null || (st.remainingCrafts <= 0 && st.waitingFor <= 0))
                {
                    continue;
                }

                if (string.Equals(st.outputId, itemId, StringComparison.Ordinal))
                {
                    return true;
                }

                PatternInfo pInfo = ParsePattern(st.patternJson);
                if (pInfo.Valid)
                {
                    for (int o = 0; o < pInfo.Outputs.Count; o++)
                    {
                        if (string.Equals(pInfo.Outputs[o].Id, itemId, StringComparison.Ordinal))
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private static bool HasLaterConsumer(CraftingJob job, int producerStepIndex, string itemId)
        {
            if (job == null || job.steps == null || string.IsNullOrEmpty(itemId))
            {
                return false;
            }

            for (int i = producerStepIndex + 1; i < job.steps.Count; i++)
            {
                JobStep st = job.steps[i];
                if (st == null || st.remainingCrafts <= 0)
                {
                    continue;
                }

                PatternInfo pInfo = ParsePattern(st.patternJson);
                if (!pInfo.Valid)
                {
                    continue;
                }

                for (int k = 0; k < pInfo.Inputs.Count; k++)
                {
                    if (string.Equals(pInfo.Inputs[k].Id, itemId, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool ExecuteMultiStepCraft(
            CraftingJob job,
            PatternInfo info,
            NetworkStorage network,
            out string error)
        {
            error = null;

            // Prepare every output snapshot before consuming anything.
            List<KeyValuePair<ItemSnapshot, int>> outputs = new List<KeyValuePair<ItemSnapshot, int>>();
            for (int i = 0; i < info.Outputs.Count; i++)
            {
                InputLine line = info.Outputs[i];
                ItemSnapshot snap = ProbeSnapshot(line.Id);
                if (snap == null)
                {
                    error = ERROR_RESTORE;
                    return false;
                }

                outputs.Add(new KeyValuePair<ItemSnapshot, int>(snap, line.Count));
            }

            // Extract atomically: intermediates first, then network. Keep rollback lists for both.
            List<(ItemSnapshot, int)> takenFromIntermediates = new List<(ItemSnapshot, int)>();
            List<(ItemSnapshot, int)> takenFromNetwork = new List<(ItemSnapshot, int)>();

            for (int i = 0; i < info.Inputs.Count; i++)
            {
                InputLine line = info.Inputs[i];
                string stateFilter = line.Exact && !string.IsNullOrEmpty(line.StateKey)
                    ? line.StateKey
                    : string.Empty;

                int remainingNeed = line.Count;
                if (remainingNeed > 0)
                {
                    int pulledInter = TakeFromIntermediates(job, line.Id, stateFilter, remainingNeed,
                        takenFromIntermediates);
                    remainingNeed -= pulledInter;
                }

                if (remainingNeed > 0)
                {
                    List<(ItemSnapshot, int)> removed = null;
                    bool ok;
                    try
                    {
                        ok = network != null && network.TryExtractItem(line.Id, stateFilter,
                            remainingNeed, out removed);
                    }
                    catch (Exception)
                    {
                        ok = false;
                        removed = null;
                    }

                    if (removed != null)
                    {
                        takenFromNetwork.AddRange(removed);
                    }

                    int gotNet = SumUnits(removed);
                    if (!ok || gotNet < remainingNeed)
                    {
                        // Full rollback of both intermediates and network removals!
                        for (int r = 0; r < takenFromIntermediates.Count; r++)
                        {
                            AddIntermediate(job, takenFromIntermediates[r].Item1, takenFromIntermediates[r].Item2);
                        }

                        List<(ItemSnapshot, int)> leftovers = ReturnUnits(network, takenFromNetwork);
                        PreserveLeftovers(job, leftovers);
                        error = ERROR_MISSING_PREFIX + line.Id + "=" +
                            (remainingNeed - gotNet).ToString(CultureInfo.InvariantCulture);
                        return false;
                    }
                }
            }

            // Produce all outputs into intermediates.
            for (int i = 0; i < outputs.Count; i++)
            {
                AddIntermediate(job, outputs[i].Key, outputs[i].Value);
            }

            return true;
        }

        private static bool AdvanceMultiStepProcessingCollect(
            IReadOnlyList<GameItem> candidates,
            CraftingJob job,
            int stepIndex,
            JobStep step,
            NetworkStorage network,
            ModLog log,
            bool notifyProviders,
            out bool changed,
            out bool inventoryChanged)
        {
            changed = false;
            inventoryChanged = false;

            GameItem provider = ProviderLogic.FindProviderByUniqueId(candidates, step.providerUid);
            if (provider == null || !ProviderLogic.SlotMatchesPattern(provider, step.providerSlot, step.patternJson))
            {
                FailMultiStepJob(job, ERROR_PROVIDER_GONE, candidates, network, log);
                changed = true;
                return false;
            }

            if (!ProviderLogic.TryReadSlotState(provider, step.providerSlot, out ProviderSlotState slot) ||
                slot == null)
            {
                FailMultiStepJob(job, ERROR_PROVIDER_GONE, candidates, network, log);
                changed = true;
                return false;
            }

            if (string.Equals(slot.state, Ae2.PROVIDER_STATE_ERROR, StringComparison.Ordinal))
            {
                FailMultiStepJob(job, MapProviderError(slot.error), candidates, network, log);
                changed = true;
                return false;
            }

            int collected = Math.Max(0, slot.primaryCollected);
            if (collected < step.providerCollected)
            {
                step.providerCollected = collected;
                changed = true;
            }
            else if (collected > step.providerCollected)
            {
                int delta = collected - step.providerCollected;
                int credited = Math.Min(delta, step.waitingFor);
                step.waitingFor = Math.Max(0, step.waitingFor - credited);
                step.providerCollected = collected;
                CreditWaitingItem(job, stepIndex, step.outputId, credited);
                changed = true;
                inventoryChanged = true;

                // If a parent step in this job consumes this output, pull the credited intermediate
                // units from the network into the job's isolated intermediate buffer so export buses
                // or other consumers cannot steal them before the parent step runs.
                if (credited > 0 && HasLaterConsumer(job, stepIndex, step.outputId) && network != null)
                {
                    if (network.TryExtractItem(step.outputId, string.Empty, credited,
                            out List<(ItemSnapshot, int)> captured) && captured != null)
                    {
                        for (int k = 0; k < captured.Count; k++)
                        {
                            AddIntermediate(job, captured[k].Item1, captured[k].Item2);
                        }
                    }
                }
            }

            if (step.waitingFor <= 0)
            {
                // Release the provider slot cleanly so another job can share it immediately.
                try
                {
                    ProviderLogic.CompleteWaitingRequest(provider, step.providerSlot, network, log);
                }
                catch (Exception)
                {
                    // Safe fallback; provider cleans up on its own next tick.
                }

                ProviderTicker.ForgetProviderRequest(step.providerUid);
                step.providerUid = 0;
                step.providerSlot = -1;
                RemoveWaitingItem(job, stepIndex);
                changed = true;
                return true;
            }

            if (notifyProviders)
            {
                try
                {
                    ProviderTicker.NotifyTerminalRequest(provider);
                }
                catch (Exception)
                {
                    // Retry next tick.
                }
            }

            return true;
        }

        private static bool TryDispatchMultiStepProcessing(
            IReadOnlyList<GameItem> candidates,
            List<CraftingCpuInfo> allCpus,
            CraftingJob job,
            int stepIndex,
            JobStep step,
            PatternInfo info,
            NetworkStorage network,
            ModLog log,
            bool notifyProviders,
            out bool fatalFail,
            out string error)
        {
            fatalFail = false;
            error = null;

            GameItem provider = FindAvailableProviderForStep(candidates, allCpus, step.patternJson,
                out int slotIndex, out bool anyProviderExists, out string firstError);
            if (provider == null)
            {
                if (!anyProviderExists)
                {
                    fatalFail = true;
                    error = firstError ?? ERROR_NO_PROVIDER;
                }

                // Otherwise all matching providers are temporarily busy with another job -> wait fairly.
                return false;
            }

            // If any required input for this craft is currently in job.intermediates, move it into
            // the network so ProviderLogic can push it into the machine.
            for (int i = 0; i < info.Inputs.Count; i++)
            {
                InputLine line = info.Inputs[i];
                string stateFilter = line.Exact && !string.IsNullOrEmpty(line.StateKey)
                    ? line.StateKey
                    : string.Empty;
                int netHave = string.IsNullOrEmpty(stateFilter)
                    ? NetworkCount(network, line.Id)
                    : NetworkCountExact(network, line.Id, stateFilter);
                int shortfall = line.Count - netHave;
                if (shortfall > 0)
                {
                    List<(ItemSnapshot, int)> moved = new List<(ItemSnapshot, int)>();
                    TakeFromIntermediates(job, line.Id, stateFilter, shortfall, moved);
                    List<(ItemSnapshot, int)> leftovers = ReturnUnits(network, moved);
                    if (leftovers.Count > 0)
                    {
                        // Network is full right now; put back in intermediates and retry next tick.
                        for (int k = 0; k < leftovers.Count; k++)
                        {
                            AddIntermediate(job, leftovers[k].Item1, leftovers[k].Item2);
                        }

                        return false;
                    }
                }
            }

            int baseline = 0;
            if (ProviderLogic.TryReadSlotState(provider, slotIndex, out ProviderSlotState slotState) &&
                slotState != null)
            {
                baseline = Math.Max(0, slotState.primaryCollected);
            }

            int uid = SafeUniqueId(provider);
            step.providerUid = uid;
            step.providerSlot = slotIndex;
            step.providerCollected = baseline;
            step.waitingFor = Math.Max(1, step.outputCount);
            step.remainingCrafts--;
            SetWaitingItem(job, stepIndex, step.outputId, step.waitingFor);

            if (notifyProviders)
            {
                try
                {
                    ProviderTicker.NotifyTerminalRequest(provider);
                }
                catch (Exception)
                {
                    // Retry next tick.
                }
            }

            return true;
        }

        /// <summary>
        /// Selects a free provider holding <paramref name="canonicalJson"/> using round-robin
        /// fairness across matching providers. Returns null with <paramref name="anyProviderExists"/>
        /// = true when all matching providers are busy so callers wait instead of failing.
        /// </summary>
        private static GameItem FindAvailableProviderForStep(
            IReadOnlyList<GameItem> candidates,
            List<CraftingCpuInfo> allCpus,
            string canonicalJson,
            out int slotIndex,
            out bool anyProviderExists,
            out string firstError)
        {
            slotIndex = -1;
            anyProviderExists = false;
            firstError = null;

            List<GameItem> providers = ProviderLogic.FindProviders(candidates);
            providers.Sort((a, b) => SafeUniqueId(a).CompareTo(SafeUniqueId(b)));

            List<(GameItem Provider, int Slot)> matchingFree = new List<(GameItem, int)>();
            for (int p = 0; p < providers.Count; p++)
            {
                GameItem provider = providers[p];
                if (provider == null ||
                    !PatternProvider.TryGetSlots(provider, out List<ProviderSlotInventory> slots))
                {
                    continue;
                }

                int uid = SafeUniqueId(provider);
                for (int s = 0; s < slots.Count; s++)
                {
                    ProviderSlotInventory slot = slots[s];
                    if (slot == null || slot.Kind != ProviderSlotKind.Pattern ||
                        !ProviderLogic.SlotMatchesPattern(provider, slot.Index, canonicalJson))
                    {
                        continue;
                    }

                    anyProviderExists = true;
                    if (PatternProvider.GetMachine(provider) == null)
                    {
                        if (firstError == null)
                        {
                            firstError = ERROR_PROVIDER_NO_MACHINE;
                        }

                        continue;
                    }

                    if (ProviderLogic.TryReadSlotState(provider, slot.Index, out ProviderSlotState st) &&
                        st != null)
                    {
                        if (string.Equals(st.state, Ae2.PROVIDER_STATE_WAITING, StringComparison.Ordinal))
                        {
                            continue; // busy
                        }

                        if (string.Equals(st.state, Ae2.PROVIDER_STATE_ERROR, StringComparison.Ordinal))
                        {
                            if (firstError == null)
                            {
                                firstError = MapProviderError(st.error);
                            }

                            continue;
                        }
                    }

                    if (ProviderSlotClaimed(allCpus, uid, slot.Index))
                    {
                        continue; // claimed by another job/step
                    }

                    matchingFree.Add((provider, slot.Index));
                }
            }

            if (matchingFree.Count == 0)
            {
                return null;
            }

            int pick = Math.Abs(providerRoundRobin++) % matchingFree.Count;
            slotIndex = matchingFree[pick].Slot;
            return matchingFree[pick].Provider;
        }

        private static void FailMultiStepJob(
            CraftingJob job,
            string error,
            IReadOnlyList<GameItem> candidates,
            NetworkStorage network,
            ModLog log)
        {
            if (job == null)
            {
                return;
            }

            CancelMultiStepProviders(job, candidates, network, log);
            FailJob(job, error, network, log);
        }

        private static void CancelMultiStepProviders(
            CraftingJob job,
            IReadOnlyList<GameItem> candidates,
            NetworkStorage network,
            ModLog log)
        {
            if (job == null || job.steps == null)
            {
                return;
            }

            for (int i = 0; i < job.steps.Count; i++)
            {
                JobStep step = job.steps[i];
                if (step == null || step.providerUid == 0)
                {
                    continue;
                }

                GameItem provider = ProviderLogic.FindProviderByUniqueId(candidates, step.providerUid);
                if (provider != null &&
                    (ProviderLogic.SlotMatchesPattern(provider, step.providerSlot, step.patternJson) ||
                     IsUnclaimedWaitingSlot(candidates, provider, step.providerUid, step.providerSlot,
                         job.id)))
                {
                    ProviderLogic.CancelWaitingRequest(provider, step.providerSlot, network, log);
                }

                ProviderTicker.ForgetProviderRequest(step.providerUid);
                step.providerUid = 0;
                step.providerSlot = -1;
                step.waitingFor = 0;
            }

            if (job.waitingItems != null)
            {
                job.waitingItems.Clear();
            }
        }

        private static void ValidateMultiStepOnLoad(
            CraftingJob job,
            CraftingCpuInfo cpu,
            IReadOnlyList<GameItem> candidates,
            ref NetworkStorage refundNetwork,
            ModLog log,
            ref bool dirty)
        {
            if (job == null || !IsActiveState(job.state))
            {
                return;
            }

            if (MultiStepReservedUnits(job) > cpu.CapacityUnits)
            {
                job.state = STATE_FAILED;
                job.error = ERROR_CAPACITY;
                if (refundNetwork == null)
                {
                    refundNetwork = new NetworkStorage();
                    refundNetwork.RebuildFrom(candidates);
                }

                CancelMultiStepProviders(job, candidates, refundNetwork, log);
                dirty = true;
                return;
            }

            for (int i = 0; i < job.steps.Count; i++)
            {
                JobStep step = job.steps[i];
                if (step == null || step.isCrafting || step.waitingFor <= 0 || step.providerUid == 0)
                {
                    continue;
                }

                GameItem provider = ProviderLogic.FindProviderByUniqueId(candidates, step.providerUid);
                if (provider == null ||
                    !ProviderLogic.SlotMatchesPattern(provider, step.providerSlot, step.patternJson))
                {
                    job.state = STATE_FAILED;
                    job.error = ERROR_PROVIDER_GONE;
                    if (refundNetwork == null)
                    {
                        refundNetwork = new NetworkStorage();
                        refundNetwork.RebuildFrom(candidates);
                    }

                    CancelMultiStepProviders(job, candidates, refundNetwork, log);
                    dirty = true;
                    return;
                }

                ProviderTicker.NotifyTerminalRequest(provider);
            }
        }

        // intermediate/waiting helpers

        private static int CountIntermediates(CraftingJob job, string id, string stateKey)
        {
            if (job == null || job.intermediates == null || string.IsNullOrEmpty(id))
            {
                return 0;
            }

            int total = 0;
            bool exact = !string.IsNullOrEmpty(stateKey);
            for (int i = 0; i < job.intermediates.Count; i++)
            {
                JobStack stack = job.intermediates[i];
                if (stack == null || stack.count <= 0 ||
                    !string.Equals(stack.id, id, StringComparison.Ordinal))
                {
                    continue;
                }

                if (exact && !string.Equals(stack.stateKey ?? string.Empty, stateKey, StringComparison.Ordinal))
                {
                    continue;
                }

                total = SaturatingAdd(total, stack.count);
            }

            return total;
        }

        private static int TakeFromIntermediates(
            CraftingJob job,
            string id,
            string stateKey,
            int amount,
            List<(ItemSnapshot, int)> taken)
        {
            if (job == null || job.intermediates == null || amount <= 0)
            {
                return 0;
            }

            int removedTotal = 0;
            bool exact = !string.IsNullOrEmpty(stateKey);

            for (int i = job.intermediates.Count - 1; i >= 0 && removedTotal < amount; i--)
            {
                JobStack stack = job.intermediates[i];
                if (stack == null || stack.count <= 0 ||
                    !string.Equals(stack.id, id, StringComparison.Ordinal))
                {
                    continue;
                }

                if (exact && !string.Equals(stack.stateKey ?? string.Empty, stateKey, StringComparison.Ordinal))
                {
                    continue;
                }

                int take = Math.Min(stack.count, amount - removedTotal);
                ItemSnapshot snap = ResolveSnapshot(stack);
                if (snap == null)
                {
                    continue;
                }

                stack.count -= take;
                removedTotal += take;
                taken?.Add((snap, take));

                if (stack.count <= 0)
                {
                    job.intermediates.RemoveAt(i);
                }
            }

            return removedTotal;
        }

        private static void SetWaitingItem(CraftingJob job, int stepIndex, string id, int expected)
        {
            if (job == null)
            {
                return;
            }

            if (job.waitingItems == null)
            {
                job.waitingItems = new List<JobWaiting>();
            }

            for (int i = 0; i < job.waitingItems.Count; i++)
            {
                if (job.waitingItems[i] != null && job.waitingItems[i].stepIndex == stepIndex)
                {
                    job.waitingItems[i].id = id;
                    job.waitingItems[i].expected = expected;
                    job.waitingItems[i].received = 0;
                    return;
                }
            }

            job.waitingItems.Add(new JobWaiting
            {
                stepIndex = stepIndex,
                id = id,
                expected = expected,
                received = 0,
            });
        }

        private static void CreditWaitingItem(CraftingJob job, int stepIndex, string id, int delta)
        {
            if (job == null || job.waitingItems == null || delta <= 0)
            {
                return;
            }

            for (int i = 0; i < job.waitingItems.Count; i++)
            {
                JobWaiting w = job.waitingItems[i];
                if (w != null && w.stepIndex == stepIndex &&
                    string.Equals(w.id, id, StringComparison.Ordinal))
                {
                    w.received = SaturatingAdd(w.received, delta);
                    return;
                }
            }
        }

        private static void RemoveWaitingItem(CraftingJob job, int stepIndex)
        {
            if (job == null || job.waitingItems == null)
            {
                return;
            }

            for (int i = job.waitingItems.Count - 1; i >= 0; i--)
            {
                if (job.waitingItems[i] != null && job.waitingItems[i].stepIndex == stepIndex)
                {
                    job.waitingItems.RemoveAt(i);
                }
            }
        }

        private static string FormatMissingSummary(List<CraftingPlanLine> missing)
        {
            if (missing == null || missing.Count == 0)
            {
                return string.Empty;
            }

            List<string> parts = new List<string>(missing.Count);
            for (int i = 0; i < missing.Count; i++)
            {
                CraftingPlanLine line = missing[i];
                if (line != null && line.Required > 0)
                {
                    parts.Add(PatternDataCodec.ItemDisplayName(line.Id) + " x" +
                        line.Required.ToString(CultureInfo.InvariantCulture));
                }
            }

            return string.Join(", ", parts.ToArray());
        }
    }
}
