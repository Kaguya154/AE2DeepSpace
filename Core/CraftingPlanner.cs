// recursive crafting .
//
// Builds a bottom-up execution a target item + quantity using all valid patterns across the
// shop's pattern providers and a snapshot of currently available network stock:
// * root request (depth 0) always crafts the full requested count;
// * dependency inputs (depth > 0) consume available network stock and any surplus/byproduct outputs
// produced by earlier steps before recursing into a sub-pattern;
// * cycle detection via the active recursion path (HashSet<string>); a cycle fails cleanly with
// the cycle chain and never mutates any network item;
// * hard guards: depth <= Ae2.MaxPlanDepth (16), expanded entries <= Ae2.MaxPlanExpandedEntries
// (100,000), and total peak units <= CPU capacity (and Ae2Config.MaxJobItems);
// * byproducts & surplus outputs are tracked in the simulated available pool so sibling/parent
// steps reuse them instead of over-crafting;
// * optional exact-state matching when StackSpec.exact == true && !string.IsNullOrEmpty(stateKey).
//
// No GameItem / GameInventory reference is ever retained in the returned CraftingPlan.
using System;
using System.Collections.Generic;
using System.Text;
using AE2DeepSpace.Items;

namespace AE2DeepSpace.Core
{
    /// <summary>One concrete pattern execution in topological (bottom-up) order.</summary>
    public sealed class CraftingPlanStep
    {
        public int StepIndex;
        public int Depth;
        public string OutputId;
        public int PrimaryOutputPerCraft;
        public int TotalOutputPerCraft;
        public int Crafts;
        public bool IsCrafting;
        public string PatternJson;
        public int ProviderUid;
        public int ProviderSlot;
        public readonly List<CraftingPlanLine> Inputs = new List<CraftingPlanLine>();
        public readonly List<CraftingPlanLine> Outputs = new List<CraftingPlanLine>();
    }

    /// <summary>One display row for the recursive in the craft confirmation window.</summary>
    public sealed class CraftingPlanTreeNode
    {
        public int Depth;
        public string Id;
        public int Required;
        public int FromStock;
        public int ToCraft;
        public int Missing;
        public bool IsProcessing;
        public bool Exact;
    }

    /// <summary>Indexed pattern candidate discovered from a provider slot (scan-scoped only).</summary>
    internal sealed class IndexedPattern
    {
        public PatternData Data;
        public string CanonicalJson;
        public string PrimaryOutputId;
        public int PrimaryOutputCount;
        public int TotalOutputUnits;
        public bool IsCrafting;
        public bool HasFluid;
        public int ProviderUid;
        public int ProviderSlot;
        public bool HasMachine;
    }

    public static class CraftingPlanner
    {
        private sealed class PlanContext
        {
            public Dictionary<string, IndexedPattern> PatternsByOutput;
            public Dictionary<string, int> AvailableById;
            public Dictionary<string, int> AvailableByExact;
            public readonly HashSet<string> ActivePath = new HashSet<string>(StringComparer.Ordinal);
            public readonly List<string> PathStack = new List<string>();
            public readonly List<CraftingPlanStep> Steps = new List<CraftingPlanStep>();
            public readonly List<CraftingPlanTreeNode> TreeNodes = new List<CraftingPlanTreeNode>();
            public readonly Dictionary<string, int> LeafConsumed =
                new Dictionary<string, int>(StringComparer.Ordinal);
            public readonly Dictionary<string, int> LeafMissing =
                new Dictionary<string, int>(StringComparer.Ordinal);
            public readonly Dictionary<string, int> InitialAvailable;
            public readonly Dictionary<string, int> TotalProduced =
                new Dictionary<string, int>(StringComparer.Ordinal);
            public readonly Dictionary<string, int> TotalUsedBySteps =
                new Dictionary<string, int>(StringComparer.Ordinal);
            public int ExpandedEntries;
            public string FatalErrorKey;
            public string CycleDetail;

            public PlanContext(Dictionary<string, int> initialAvailable)
            {
                InitialAvailable = initialAvailable;
            }
        }

        /// <summary>
        /// Scans every owned pattern provider in <paramref name="candidates"/> and builds a
        /// deterministic primary-output -> best pattern index. Crafting patterns win ties over
        /// processing patterns (matching ); processing patterns with an attached machine win
        /// over machineless ones; ties break by provider uniqueId ASC then slot index ASC.
        /// </summary>
        internal static Dictionary<string, IndexedPattern> IndexPatterns(
            IReadOnlyList<GameItem> candidates)
        {
            Dictionary<string, IndexedPattern> index =
                new Dictionary<string, IndexedPattern>(StringComparer.Ordinal);
            if (candidates == null)
            {
                return index;
            }

            List<GameItem> providers = ProviderLogic.FindProviders(candidates);
            providers.Sort((a, b) => SafeUid(a).CompareTo(SafeUid(b)));

            for (int p = 0; p < providers.Count; p++)
            {
                GameItem provider = providers[p];
                if (provider == null)
                {
                    continue;
                }

                if (!PatternProvider.TryGetSlots(provider, out List<ProviderSlotInventory> slots) ||
                    slots == null)
                {
                    continue;
                }

                int providerUid = SafeUid(provider);
                bool hasMachine = PatternProvider.GetMachine(provider) != null;

                for (int s = 0; s < slots.Count; s++)
                {
                    ProviderSlotInventory slot = slots[s];
                    if (slot == null || slot.Kind != ProviderSlotKind.Pattern)
                    {
                        continue;
                    }

                    GameItem patternItem = SafeChild(slot);
                    if (patternItem == null)
                    {
                        continue;
                    }

                    PatternReadResult read = PatternDataCodec.Read(patternItem);
                    if (read == null || read.IsCorrupt || !read.HasData || read.Data == null)
                    {
                        continue;
                    }

                    PatternData data = read.Data;
                    if (!PatternDataCodec.Validate(data, out _))
                    {
                        continue;
                    }

                    bool isCrafting = string.Equals(data.kind, Ae2.PATTERN_KIND_CRAFTING,
                        StringComparison.Ordinal);
                    if (!isCrafting && !string.Equals(data.kind, Ae2.PATTERN_KIND_PROCESSING,
                        StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (!TryGetPrimaryOutput(data, out string primaryId, out int primaryCount,
                            out int totalOut, out bool hasFluid))
                    {
                        continue;
                    }

                    IndexedPattern candidate = new IndexedPattern
                    {
                        Data = data,
                        CanonicalJson = PatternDataCodec.Serialize(data),
                        PrimaryOutputId = primaryId,
                        PrimaryOutputCount = primaryCount,
                        TotalOutputUnits = totalOut,
                        IsCrafting = isCrafting,
                        HasFluid = hasFluid,
                        ProviderUid = providerUid,
                        ProviderSlot = slot.Index,
                        HasMachine = hasMachine,
                    };

                    if (!index.TryGetValue(primaryId, out IndexedPattern existing) ||
                        IsBetterCandidate(candidate, existing))
                    {
                        index[primaryId] = candidate;
                    }
                }
            }

            return index;
        }

        private static bool IsBetterCandidate(IndexedPattern candidate, IndexedPattern existing)
        {
            // Crafting patterns beat processing patterns for the same output (matches ).
            if (candidate.IsCrafting != existing.IsCrafting)
            {
                return candidate.IsCrafting;
            }

            // Among processing patterns, prefer one whose provider currently has a machine attached.
            if (!candidate.IsCrafting && candidate.HasMachine != existing.HasMachine)
            {
                return candidate.HasMachine;
            }

            // Otherwise keep the earlier deterministic (providerUid, slot) entry.
            return false;
        }

        /// <summary>
        /// Builds a complete recursive <paramref name="requestedId"/> x <paramref name="count"/>.
        /// Does not mutate the network or any item.
        /// </summary>
        internal static CraftingPlan BuildPlan(
            string requestedId,
            int count,
            IReadOnlyList<GameItem> candidates,
            NetworkStorage network,
            bool evaluateCpus = true)
        {
            CraftingPlan plan = new CraftingPlan
            {
                RequestedId = requestedId ?? string.Empty,
                RequestedCount = count,
            };

            if (string.IsNullOrEmpty(requestedId) || count <= 0 || count > CraftingJobs.MaxRequestedCount)
            {
                plan.ErrorKey = Ae2.UI_JOB_ERROR_QTY_KEY;
                return plan;
            }

            Dictionary<string, IndexedPattern> index = IndexPatterns(candidates);
            if (!index.TryGetValue(requestedId, out IndexedPattern rootPattern))
            {
                plan.ErrorKey = Ae2.UI_JOB_ERROR_NO_PATTERN_KEY;
                return plan;
            }

            if (rootPattern.HasFluid)
            {
                plan.ErrorKey = Ae2.UI_JOB_ERROR_FLUID_KEY;
                return plan;
            }

            Dictionary<string, int> initialAvail = network != null
                ? network.CopyItemCountsById()
                : new Dictionary<string, int>(StringComparer.Ordinal);
            Dictionary<string, int> availExact = network != null
                ? network.CopyItemCountsByExactKey()
                : new Dictionary<string, int>(StringComparer.Ordinal);

            PlanContext ctx = new PlanContext(
                new Dictionary<string, int>(initialAvail, StringComparer.Ordinal))
            {
                PatternsByOutput = index,
                AvailableById = initialAvail,
                AvailableByExact = availExact,
            };

            ExpandNode(ctx, requestedId, count, depth: 0, exact: false, stateKey: null, isRoot: true);

            if (!string.IsNullOrEmpty(ctx.FatalErrorKey))
            {
                plan.ErrorKey = ctx.FatalErrorKey;
                plan.HasCycle = string.Equals(ctx.FatalErrorKey, Ae2.UI_JOB_ERROR_CYCLE_KEY,
                    StringComparison.Ordinal);
                plan.CycleDetail = ctx.CycleDetail;
                return plan;
            }

            // Merge consecutive/duplicate pattern steps in topological order so each distinct pattern
            // appears cleanly in the preserving strict dependency order (deps before parents).
            List<CraftingPlanStep> mergedSteps = MergeSteps(ctx.Steps);
            for (int i = 0; i < mergedSteps.Count; i++)
            {
                mergedSteps[i].StepIndex = i;
            }

            plan.PlanSteps.AddRange(mergedSteps);
            plan.TreeNodes.AddRange(ctx.TreeNodes);
            plan.IsRecursive = mergedSteps.Count > 1;
            plan.IsProcessing = !rootPattern.IsCrafting;
            plan.Steps = mergedSteps.Count > 0 ? mergedSteps[mergedSteps.Count - 1].Crafts : 0;

            // Populate summary Inputs (leaf materials drawn from stock + any missing materials).
            HashSet<string> seenInputs = new HashSet<string>(StringComparer.Ordinal);
            List<string> inputIds = new List<string>();
            foreach (KeyValuePair<string, int> kv in ctx.LeafConsumed)
            {
                if (seenInputs.Add(kv.Key))
                {
                    inputIds.Add(kv.Key);
                }
            }

            foreach (KeyValuePair<string, int> kv in ctx.LeafMissing)
            {
                if (seenInputs.Add(kv.Key))
                {
                    inputIds.Add(kv.Key);
                }
            }

            // For single-step where all inputs are missing or partially available, keep exact
            // parity with show every direct input line of the root pattern.
            if (!plan.IsRecursive && mergedSteps.Count == 1)
            {
                CraftingPlanStep only = mergedSteps[0];
                for (int i = 0; i < only.Inputs.Count; i++)
                {
                    CraftingPlanLine line = only.Inputs[i];
                    ctx.InitialAvailable.TryGetValue(line.Id, out int have);
                    int required = ClampInt((long)line.Required);
                    plan.Inputs.Add(new CraftingPlanLine
                    {
                        Id = line.Id,
                        Required = required,
                        Available = have,
                    });
                }
            }
            else
            {
                for (int i = 0; i < inputIds.Count; i++)
                {
                    string id = inputIds[i];
                    ctx.LeafConsumed.TryGetValue(id, out int consumed);
                    ctx.LeafMissing.TryGetValue(id, out int missing);
                    ctx.InitialAvailable.TryGetValue(id, out int have);
                    plan.Inputs.Add(new CraftingPlanLine
                    {
                        Id = id,
                        Required = SaturatingAdd(consumed, missing),
                        Available = have,
                    });
                }
            }

            // Missing items list
            foreach (KeyValuePair<string, int> kv in ctx.LeafMissing)
            {
                if (kv.Value > 0)
                {
                    plan.HasMissing = true;
                    plan.MissingItems.Add(new CraftingPlanLine
                    {
                        Id = kv.Key,
                        Required = kv.Value,
                        Count = kv.Value,
                    });
                }
            }

            // Outputs & byproducts
            plan.Outputs.Add(new CraftingPlanLine
            {
                Id = requestedId,
                Count = count,
            });

            foreach (KeyValuePair<string, int> kv in ctx.TotalProduced)
            {
                ctx.TotalUsedBySteps.TryGetValue(kv.Key, out int usedByParent);
                int net = kv.Value - usedByParent;
                if (string.Equals(kv.Key, requestedId, StringComparison.Ordinal))
                {
                    net -= count;
                }

                if (net > 0)
                {
                    plan.Byproducts.Add(new CraftingPlanLine
                    {
                        Id = kv.Key,
                        Count = net,
                    });
                    if (!plan.IsRecursive)
                    {
                        // single-step list secondary outputs in too.
                        if (!string.Equals(kv.Key, requestedId, StringComparison.Ordinal))
                        {
                            plan.Outputs.Add(new CraftingPlanLine
                            {
                                Id = kv.Key,
                                Count = net,
                            });
                        }
                    }
                }
            }

            // Peak capacity reservation across the entire
            long peak = ComputePlanPeakReservation(mergedSteps, count);
            plan.PeakUnits = peak;

            int maxJobItems = Ae2Config.MaxJobItems;
            if (peak > maxJobItems)
            {
                plan.ErrorKey = Ae2.UI_JOB_ERROR_TOO_LARGE_KEY;
                return plan;
            }

            plan.Ok = true;

            if (evaluateCpus)
            {
                List<CraftingCpuInfo> cpus = CraftingCpu.FindCpus(candidates);
                // Validate single-step processing provider parity if non-recursive.
                if (!plan.IsRecursive && !rootPattern.IsCrafting)
                {
                    string providerError = CraftingJobs.ValidateProcessingPatternAvailability(
                        rootPattern.ProviderUid, rootPattern.ProviderSlot, rootPattern.CanonicalJson,
                        candidates, cpus);
                    if (providerError != null)
                    {
                        plan.Ok = false;
                        plan.ErrorKey = providerError;
                        return plan;
                    }
                }

                for (int i = 0; i < cpus.Count; i++)
                {
                    CraftingCpuInfo cpu = cpus[i];
                    if (cpu == null)
                    {
                        continue;
                    }

                    bool eligible = CraftingJobs.EvaluateCpuForPeak(cpu, peak, out int used,
                        out string reasonKey);
                    plan.Cpus.Add(new CraftingPlanCpu
                    {
                        CpuId = cpu.Id,
                        Used = used,
                        Capacity = Math.Max(0, cpu.CapacityUnits),
                        Parallelism = cpu.Parallelism,
                        Eligible = eligible && !plan.HasMissing,
                        ReasonKey = plan.HasMissing ? Ae2.UI_JOB_PLAN_MISSING_KEY : reasonKey,
                    });
                }
            }

            return plan;
        }

        internal static long ComputePlanPeakReservation(List<CraftingPlanStep> steps, int requestedCount)
        {
            long totalStepOutputs = 0L;
            if (steps != null)
            {
                for (int i = 0; i < steps.Count; i++)
                {
                    CraftingPlanStep step = steps[i];
                    if (step == null || step.Crafts <= 0)
                    {
                        continue;
                    }

                    long perCraft = Math.Max(1, step.TotalOutputPerCraft);
                    totalStepOutputs += perCraft * step.Crafts;
                }
            }

            return totalStepOutputs + Math.Max(0, requestedCount);
        }

        private static void ExpandNode(
            PlanContext ctx,
            string id,
            int needed,
            int depth,
            bool exact,
            string stateKey,
            bool isRoot)
        {
            if (!string.IsNullOrEmpty(ctx.FatalErrorKey) || needed <= 0)
            {
                return;
            }

            ctx.ExpandedEntries++;
            if (ctx.ExpandedEntries > Ae2.MaxPlanExpandedEntries)
            {
                ctx.FatalErrorKey = Ae2.UI_JOB_ERROR_TOO_LARGE_KEY;
                return;
            }

            if (depth > Ae2.MaxPlanDepth)
            {
                ctx.FatalErrorKey = Ae2.UI_JOB_ERROR_TOO_DEEP_KEY;
                return;
            }

            int takenFromStock = 0;
            int missing = needed;

            if (!isRoot)
            {
                takenFromStock = ConsumeSimulatedStock(ctx, id, needed, exact, stateKey);
                missing = needed - takenFromStock;
                if (takenFromStock > 0)
                {
                    AddDict(ctx.LeafConsumed, id, takenFromStock);
                }

                if (missing <= 0)
                {
                    ctx.TreeNodes.Add(new CraftingPlanTreeNode
                    {
                        Depth = depth,
                        Id = id,
                        Required = needed,
                        FromStock = takenFromStock,
                        ToCraft = 0,
                        Missing = 0,
                        Exact = exact,
                    });
                    return;
                }
            }

            // Need to craft `missing` units of `id`.
            if (ctx.ActivePath.Contains(id))
            {
                ctx.FatalErrorKey = Ae2.UI_JOB_ERROR_CYCLE_KEY;
                ctx.CycleDetail = FormatCycle(ctx.PathStack, id);
                return;
            }

            // Exact-state requirement cannot be synthesized by a generic pattern unless it's root.
            if (!isRoot && exact && !string.IsNullOrEmpty(stateKey))
            {
                AddDict(ctx.LeafMissing, id, missing);
                ctx.TreeNodes.Add(new CraftingPlanTreeNode
                {
                    Depth = depth,
                    Id = id,
                    Required = needed,
                    FromStock = takenFromStock,
                    ToCraft = 0,
                    Missing = missing,
                    Exact = true,
                });
                return;
            }

            if (!ctx.PatternsByOutput.TryGetValue(id, out IndexedPattern pattern) || pattern == null)
            {
                AddDict(ctx.LeafMissing, id, missing);
                ctx.TreeNodes.Add(new CraftingPlanTreeNode
                {
                    Depth = depth,
                    Id = id,
                    Required = needed,
                    FromStock = takenFromStock,
                    ToCraft = 0,
                    Missing = missing,
                    Exact = exact,
                });
                return;
            }

            if (pattern.HasFluid)
            {
                ctx.FatalErrorKey = Ae2.UI_JOB_ERROR_FLUID_KEY;
                return;
            }

            int crafts = CeilDiv(missing, pattern.PrimaryOutputCount);
            if (crafts <= 0 || crafts > CraftingJobs.MaxRequestedCount)
            {
                ctx.FatalErrorKey = Ae2.UI_JOB_ERROR_TOO_LARGE_KEY;
                return;
            }

            int treeNodeIndex = ctx.TreeNodes.Count;
            ctx.TreeNodes.Add(new CraftingPlanTreeNode
            {
                Depth = depth,
                Id = id,
                Required = needed,
                FromStock = takenFromStock,
                ToCraft = ClampInt((long)crafts * pattern.PrimaryOutputCount),
                Missing = 0,
                IsProcessing = !pattern.IsCrafting,
                Exact = exact,
            });

            ctx.ActivePath.Add(id);
            ctx.PathStack.Add(id);

            // Aggregate inputs of this pattern (preserving exact flag if any line requires it).
            List<AggregatedSpec> patternInputs = AggregateSpecs(pattern.Data.inputs);
            List<AggregatedSpec> patternOutputs = AggregateSpecs(pattern.Data.outputs);

            for (int i = 0; i < patternInputs.Count; i++)
            {
                AggregatedSpec input = patternInputs[i];
                long totalIn = (long)input.Count * crafts;
                if (totalIn > CraftingJobs.MaxRequestedCount)
                {
                    ctx.FatalErrorKey = Ae2.UI_JOB_ERROR_TOO_LARGE_KEY;
                    break;
                }

                int inCount = (int)totalIn;
                AddDict(ctx.TotalUsedBySteps, input.Id, inCount);
                ExpandNode(ctx, input.Id, inCount, depth + 1, input.Exact, input.StateKey, isRoot: false);
                if (!string.IsNullOrEmpty(ctx.FatalErrorKey))
                {
                    break;
                }
            }

            ctx.PathStack.RemoveAt(ctx.PathStack.Count - 1);
            ctx.ActivePath.Remove(id);

            if (!string.IsNullOrEmpty(ctx.FatalErrorKey))
            {
                return;
            }

            // Record this step in post-order (dependencies were already emitted above).
            CraftingPlanStep step = new CraftingPlanStep
            {
                Depth = depth,
                OutputId = id,
                PrimaryOutputPerCraft = pattern.PrimaryOutputCount,
                TotalOutputPerCraft = pattern.TotalOutputUnits,
                Crafts = crafts,
                IsCrafting = pattern.IsCrafting,
                PatternJson = pattern.CanonicalJson,
                ProviderUid = pattern.ProviderUid,
                ProviderSlot = pattern.ProviderSlot,
            };

            for (int i = 0; i < patternInputs.Count; i++)
            {
                AggregatedSpec inp = patternInputs[i];
                step.Inputs.Add(new CraftingPlanLine
                {
                    Id = inp.Id,
                    Required = ClampInt((long)inp.Count * crafts),
                    Count = inp.Count,
                });
            }

            for (int i = 0; i < patternOutputs.Count; i++)
            {
                AggregatedSpec outp = patternOutputs[i];
                int produced = ClampInt((long)outp.Count * crafts);
                step.Outputs.Add(new CraftingPlanLine
                {
                    Id = outp.Id,
                    Count = produced,
                });
                AddDict(ctx.TotalProduced, outp.Id, produced);

                // Credit surplus primary output and all secondary byproducts into simulated stock
                // so sibling/parent steps can reuse them without over-crafting.
                int surplus = string.Equals(outp.Id, id, StringComparison.Ordinal)
                    ? produced - missing
                    : produced;
                if (surplus > 0)
                {
                    AddDict(ctx.AvailableById, outp.Id, surplus);
                }
            }

            ctx.Steps.Add(step);
            _ = treeNodeIndex;
        }

        private static int ConsumeSimulatedStock(
            PlanContext ctx,
            string id,
            int needed,
            bool exact,
            string stateKey)
        {
            if (exact && !string.IsNullOrEmpty(stateKey))
            {
                string key = id + "\u0000" + stateKey;
                ctx.AvailableByExact.TryGetValue(key, out int availExact);
                int takeExact = Math.Min(availExact, needed);
                if (takeExact > 0)
                {
                    ctx.AvailableByExact[key] = availExact - takeExact;
                    if (ctx.AvailableById.TryGetValue(id, out int totalId))
                    {
                        ctx.AvailableById[id] = Math.Max(0, totalId - takeExact);
                    }
                }

                return takeExact;
            }

            ctx.AvailableById.TryGetValue(id, out int avail);
            int take = Math.Min(avail, needed);
            if (take > 0)
            {
                ctx.AvailableById[id] = avail - take;
            }

            return take;
        }

        /// <summary>
        /// Merges steps sharing the exact same canonical pattern JSON while preserving topological
        /// order (the merged step stays at the earliest position where it is first needed).
        /// </summary>
        private static List<CraftingPlanStep> MergeSteps(List<CraftingPlanStep> raw)
        {
            List<CraftingPlanStep> merged = new List<CraftingPlanStep>();
            if (raw == null)
            {
                return merged;
            }

            Dictionary<string, CraftingPlanStep> byPattern =
                new Dictionary<string, CraftingPlanStep>(StringComparer.Ordinal);
            for (int i = 0; i < raw.Count; i++)
            {
                CraftingPlanStep step = raw[i];
                if (step == null || step.Crafts <= 0)
                {
                    continue;
                }

                if (byPattern.TryGetValue(step.PatternJson, out CraftingPlanStep existing))
                {
                    existing.Crafts = SaturatingAdd(existing.Crafts, step.Crafts);
                    for (int k = 0; k < existing.Inputs.Count && k < step.Inputs.Count; k++)
                    {
                        existing.Inputs[k].Required = SaturatingAdd(
                            existing.Inputs[k].Required, step.Inputs[k].Required);
                    }

                    for (int k = 0; k < existing.Outputs.Count && k < step.Outputs.Count; k++)
                    {
                        existing.Outputs[k].Count = SaturatingAdd(
                            existing.Outputs[k].Count, step.Outputs[k].Count);
                    }
                }
                else
                {
                    byPattern[step.PatternJson] = step;
                    merged.Add(step);
                }
            }

            return merged;
        }

        private sealed class AggregatedSpec
        {
            public string Id;
            public int Count;
            public bool Exact;
            public string StateKey;
        }

        private static List<AggregatedSpec> AggregateSpecs(List<StackSpec> specs)
        {
            List<AggregatedSpec> list = new List<AggregatedSpec>();
            if (specs == null)
            {
                return list;
            }

            for (int i = 0; i < specs.Count; i++)
            {
                StackSpec spec = specs[i];
                if (spec == null || string.IsNullOrEmpty(spec.id) ||
                    !string.IsNullOrEmpty(spec.fluid) || spec.n <= 0)
                {
                    continue;
                }

                bool merged = false;
                for (int j = 0; j < list.Count; j++)
                {
                    AggregatedSpec existing = list[j];
                    if (string.Equals(existing.Id, spec.id, StringComparison.Ordinal) &&
                        existing.Exact == spec.exact &&
                        string.Equals(existing.StateKey ?? string.Empty, spec.stateKey ?? string.Empty,
                            StringComparison.Ordinal))
                    {
                        existing.Count = SaturatingAdd(existing.Count, spec.n);
                        merged = true;
                        break;
                    }
                }

                if (!merged)
                {
                    list.Add(new AggregatedSpec
                    {
                        Id = spec.id,
                        Count = spec.n,
                        Exact = spec.exact,
                        StateKey = spec.stateKey,
                    });
                }
            }

            return list;
        }

        private static bool TryGetPrimaryOutput(
            PatternData data,
            out string primaryId,
            out int primaryCount,
            out int totalOutputUnits,
            out bool hasFluid)
        {
            primaryId = null;
            primaryCount = 0;
            totalOutputUnits = 0;
            hasFluid = false;

            if (data == null || data.outputs == null || data.outputs.Count == 0)
            {
                return false;
            }

            if (data.inputs != null)
            {
                for (int i = 0; i < data.inputs.Count; i++)
                {
                    if (data.inputs[i] != null && !string.IsNullOrEmpty(data.inputs[i].fluid))
                    {
                        hasFluid = true;
                    }
                }
            }

            int primary = PatternDataCodec.PrimaryIndex(data);
            StackSpec best = null;
            for (int i = 0; i < data.outputs.Count; i++)
            {
                StackSpec spec = data.outputs[i];
                if (spec == null)
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(spec.fluid))
                {
                    hasFluid = true;
                    continue;
                }

                if (string.IsNullOrEmpty(spec.id) || spec.n <= 0)
                {
                    continue;
                }

                totalOutputUnits = SaturatingAdd(totalOutputUnits, spec.n);
                if (i == primary)
                {
                    best = spec;
                }
                else if (best == null)
                {
                    best = spec;
                }
            }

            if (best == null)
            {
                return false;
            }

            primaryId = best.id;
            primaryCount = best.n;
            return true;
        }

        private static string FormatCycle(List<string> pathStack, string repeatedId)
        {
            StringBuilder sb = new StringBuilder();
            int start = 0;
            for (int i = 0; i < pathStack.Count; i++)
            {
                if (string.Equals(pathStack[i], repeatedId, StringComparison.Ordinal))
                {
                    start = i;
                    break;
                }
            }

            for (int i = start; i < pathStack.Count; i++)
            {
                if (sb.Length > 0)
                {
                    sb.Append(" -> ");
                }

                sb.Append(PatternDataCodec.ItemDisplayName(pathStack[i]));
            }

            if (sb.Length > 0)
            {
                sb.Append(" -> ");
            }

            sb.Append(PatternDataCodec.ItemDisplayName(repeatedId));
            return sb.ToString();
        }

        private static int CeilDiv(int amount, int perCraft)
        {
            if (perCraft <= 0 || amount <= 0)
            {
                return 0;
            }

            long value = ((long)amount + perCraft - 1L) / perCraft;
            return value > int.MaxValue ? int.MaxValue : (int)value;
        }

        private static void AddDict(Dictionary<string, int> dict, string key, int delta)
        {
            if (delta <= 0 || string.IsNullOrEmpty(key))
            {
                return;
            }

            dict.TryGetValue(key, out int existing);
            dict[key] = SaturatingAdd(existing, delta);
        }

        private static int SaturatingAdd(int a, int b)
        {
            long sum = (long)a + b;
            return sum > int.MaxValue ? int.MaxValue : (int)sum;
        }

        private static int ClampInt(long value)
        {
            if (value <= 0L)
            {
                return 0;
            }

            return value > int.MaxValue ? int.MaxValue : (int)value;
        }

        private static int SafeUid(GameItem item)
        {
            try
            {
                return item != null ? item.uniqueId : 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private static GameItem SafeChild(ProviderSlotInventory slot)
        {
            try
            {
                return slot != null ? slot.childItem : null;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
