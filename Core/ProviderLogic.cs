// pattern provider push/pull .
//
// A provider owns one machine slot and nine pattern slots. Processing patterns only:
// crafting patterns belong to the crafting CPU and are left alone here.
//
// Nightly windows (Core/NightlyTick.cs):
// window 1: ProviderLogic.RunPush — after the import-bus bindings are rebuilt, before import buses
// window 2: ProviderLogic.RunPull
// window 3: export buses (unchanged)
// A global pass drains every provider's hidden return buffer first, then pushes/pulls per provider.
//
// PUSH (two-phase, never loses items)
// 1. Read the pattern. Blank → idle; corrupt/unknown kind/invalid lines → error; crafting → idle.
// 2. Skip a `waiting` slot, and (when blocking is on) any slot whose machine already contains one of
// the pattern's input identifiers.
// 3. Simulate: sum every input line per identifier, require the network to hold that many units,
// and require that at least ONE machine inventory (found with FindAllChildrenType, excluding
// provider slots and AE2-part inventories) accepts a restored probe of each identifier.
// 4. Commit: extract each identifier from the network, restore a live carrier, and distribute it
// across the machine inventories with GraphUtils.TryAcceptAll , moving on to
// the next inventory when one refuses or fills. The result is the UNPLACED amount. When every
// line is fully placed the slot becomes `waiting` with the current shop day.
// 5. Failure rollback: the pre-push per-identifier counts are known, so every unit above them is
// removed from the machine, captured and returned together with the unplaced carrier remainders.
// Nothing is destroyed unplaced: units the network refuses go to the provider's hidden buffer and
// are retried next tick.
//
// PULL
// 1. Only `waiting` slots are touched. A vanished pattern → no_pattern; a vanished machine →
// no_machine; `provider_timeout_days` (30) elapsed → timeout with the machine untouched.
// 2. Scan the machine's inventories for output identifiers. For each output line, up to its `n`
// units are captured, inserted into the network, and removed from the machine by exactly the
// inserted amount. Fluid output lines cannot be observed and are skipped.
// 3. When the primary output produced at least one unit the slot returns to idle; otherwise it
// stays waiting. Output that does not fit in the network stays in the machine (no loss).
//
// Robustness: every read is guarded; a destroyed item throws MissingReferenceException on member
// access and is reported as a state, never propagated. No static GameItem/GameInventory field.
//
using System;
using System.Collections.Generic;
using AE2DeepSpace.Items;

namespace AE2DeepSpace.Core
{
    /// <summary>Per-pass counters for the nightly log line and the F9 commands.</summary>
    public sealed class ProviderRunResult
    {
        public int Providers;
        public int Pushed;
        public int Pulled;
        public int Errors;
        public int UnitsReturned;
    }

    /// <summary>Counters for one continuous-tick pass over a single provider (ticker).</summary>
    public sealed class ProviderTickResult
    {
        public int Pushed;
        public int Pulled;
        public int Errors;
    }

    public static class ProviderLogic
    {
        private sealed class InputLine
        {
            public string Id;
            public int Amount;
        }

        private sealed class OutputLine
        {
            public string Id;
            public int Amount;
            public int Remaining;
            public bool Primary;
            public bool PrimaryFallback;
        }

        // entry points

        /// <summary>Nightly window 1: drains return buffers, then pushes every provider once.</summary>
        public static ProviderRunResult RunPush(NetworkStorage network, IReadOnlyList<GameItem> candidates,
            ModLog log)
        {
            return RunPass(network, candidates, log, CurrentDay(), push: true);
        }

        /// <summary>Nightly window 2: drains return buffers, then pulls every provider once.</summary>
        public static ProviderRunResult RunPull(NetworkStorage network, IReadOnlyList<GameItem> candidates,
            ModLog log)
        {
            return RunPass(network, candidates, log, CurrentDay(), push: false);
        }

        /// <summary>Self-test seam: pull with an explicit day so the timeout path is deterministic.</summary>
        internal static ProviderRunResult RunPullAtDay(NetworkStorage network,
            IReadOnlyList<GameItem> candidates, ModLog log, int day)
        {
            return RunPass(network, candidates, log, day, push: false);
        }

        private static ProviderRunResult RunPass(NetworkStorage network, IReadOnlyList<GameItem> candidates,
            ModLog log, int day, bool push)
        {
            ProviderRunResult result = new ProviderRunResult();
            if (network == null || candidates == null)
            {
                return result;
            }

            List<GameItem> providers = FindProviders(candidates);
            result.Providers = providers.Count;

            foreach (GameItem provider in providers)
            {
                try
                {
                    DrainBuffer(provider, network, log);

                    int errors;
                    int changed = push
                        ? PushProvider(network, provider, log, day, out errors)
                        : PullProvider(network, provider, log, day, out errors);

                    if (push)
                    {
                        result.Pushed += changed;
                    }
                    else
                    {
                        result.Pulled += changed;
                    }

                    result.Errors += errors;
                }
                catch (Exception ex)
                {
                    result.Errors++;
                    log?.Warning("Pattern provider pass failed (" + ex.GetType().Name + ")");
                }
            }

            return result;
        }

        /// <summary>Owned provider items in scan order; duplicates (same uniqueId) are collapsed.</summary>
        public static List<GameItem> FindProviders(IReadOnlyList<GameItem> candidates)
        {
            List<GameItem> providers = new List<GameItem>();
            if (candidates == null)
            {
                return providers;
            }

            HashSet<int> seen = new HashSet<int>();
            foreach (GameItem item in candidates)
            {
                if (item == null)
                {
                    continue;
                }

                try
                {
                    if (!item.IsTag(Ae2.AE2_PROVIDER_TAG) || !GeneralHelper.IsItemOwned(item))
                    {
                        continue;
                    }

                    int id = item.uniqueId;
                    if (id != 0 && !seen.Add(id))
                    {
                        continue;
                    }

                    providers.Add(item);
                }
                catch (Exception)
                {
                    // A destroyed item mid-scan is skipped; the rest of the shop stays usable.
                }
            }

            return providers;
        }

        /// <summary>
        /// True when at least one pattern slot is in the waiting state (pushed input, output not yet
        /// collected). This is the provider's "has an active job" signal for the continuous ticker.
        /// Never throws; a provider without a readable window/state reports false.
        /// </summary>
        public static bool HasWaitingSlot(GameItem provider)
        {
            if (provider == null)
            {
                return false;
            }

            try
            {
                if (!PatternProvider.TryGetSlots(provider, out List<ProviderSlotInventory> slots))
                {
                    return false;
                }

                ProviderState state = PatternProvider.ReadState(provider);
                if (state == null)
                {
                    return false;
                }

                foreach (ProviderSlotInventory slot in slots)
                {
                    if (slot == null || slot.Kind != ProviderSlotKind.Pattern)
                    {
                        continue;
                    }

                    ProviderSlotState ps = state.Slot(slot.Index);
                    if (ps != null && string.Equals(ps.state, Ae2.PROVIDER_STATE_WAITING,
                        StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
            catch (Exception)
            {
                return false;
            }

            return false;
        }

        /// <summary>
        /// One continuous-tick pass for a single provider (ticker): drain the hidden return
        /// buffer, push eligible idle patterns (restricted to <paramref name="allowedPushSlots"/> when
        /// non-null so cancelled/unrequested slots are never auto-re-pushed), then pull waiting slots.
        /// The nightly windows stay the fallback; this method only repeats the same safe operations
        /// between nights.
        /// </summary>
        public static ProviderTickResult RunProviderTick(NetworkStorage network, GameItem provider, ModLog log,
            int day, HashSet<int> allowedPushSlots = null)
        {
            ProviderTickResult result = new ProviderTickResult();
            if (network == null || provider == null)
            {
                return result;
            }

            try
            {
                DrainBuffer(provider, network, log);
            }
            catch (Exception)
            {
                result.Errors++;
            }

            if (allowedPushSlots == null || allowedPushSlots.Count > 0)
            {
                int errors;
                result.Pushed = PushOne(network, provider, log, day, out errors, allowedPushSlots);
                result.Errors += errors;
            }

            try
            {
                if (HasWaitingSlot(provider))
                {
                    int pullErrors;
                    result.Pulled = PullOne(network, provider, log, day, out pullErrors);
                    result.Errors += pullErrors;
                }
            }
            catch (Exception)
            {
                result.Errors++;
            }

            return result;
        }

        internal static int PushOne(NetworkStorage network, GameItem provider, ModLog log, int day,
            out int errors, HashSet<int> allowedPushSlots = null)
        {
            return PushProvider(network, provider, log, day, out errors, allowedPushSlots);
        }

        internal static int PullOne(NetworkStorage network, GameItem provider, ModLog log, int day,
            out int errors)
        {
            return PullProvider(network, provider, log, day, out errors);
        }

        // push

        private static int PushProvider(NetworkStorage network, GameItem provider, ModLog log, int day,
            out int errors, HashSet<int> allowedPushSlots = null)
        {
            errors = 0;
            if (!PatternProvider.TryGetSlots(provider, out List<ProviderSlotInventory> slots))
            {
                errors++;
                log?.Warning("Pattern provider skipped: its window slots are missing");
                return 0;
            }

            ProviderState state = PatternProvider.ReadState(provider);
            bool dirty = false;
            int succeeded = 0;

            PatternProvider.TryGetBufferSlot(provider, out ProviderBufferInventory buffer);

            foreach (ProviderSlotInventory slot in slots)
            {
                if (slot.Kind != ProviderSlotKind.Pattern)
                {
                    continue;
                }

                if (allowedPushSlots != null && !allowedPushSlots.Contains(slot.Index))
                {
                    continue;
                }

                GameItem pattern = SafeChild(slot);
                PatternReadResult read = PatternDataCodec.Read(pattern);
                ProviderSlotState ps = state.slots[slot.Index];

                if (read.IsCorrupt || (read.HasData && !IsUsableProcessingPattern(read.Data)))
                {
                    if (SetSlot(ps, Ae2.PROVIDER_STATE_ERROR, 0, Ae2.PROVIDER_ERROR_CORRUPT))
                    {
                        dirty = true;
                        errors++;
                    }

                    continue;
                }

                if (!read.HasData)
                {
                    // A blank pattern has nothing to push; clearing a stale waiting state is safe.
                    if (SetSlot(ps, Ae2.PROVIDER_STATE_IDLE, 0, null))
                    {
                        dirty = true;
                    }

                    continue;
                }

                if (!string.Equals(read.Data.kind, Ae2.PATTERN_KIND_PROCESSING, StringComparison.Ordinal))
                {
                    // Crafting patterns are the CPU's job.
                    if (SetSlot(ps, Ae2.PROVIDER_STATE_IDLE, 0, null))
                    {
                        dirty = true;
                    }

                    continue;
                }

                if (string.Equals(ps.state, Ae2.PROVIDER_STATE_WAITING, StringComparison.Ordinal))
                {
                    continue; // Already pushed and awaiting output.
                }

                GameItem machine = PatternProvider.GetMachine(provider);
                if (machine == null)
                {
                    if (SetSlot(ps, Ae2.PROVIDER_STATE_ERROR, 0, Ae2.PROVIDER_ERROR_NO_MACHINE))
                    {
                        dirty = true;
                        errors++;
                    }

                    continue;
                }

                List<InputLine> inputs;
                if (!TryBuildInputs(read.Data, out inputs))
                {
                    if (SetSlot(ps, Ae2.PROVIDER_STATE_ERROR, 0, Ae2.PROVIDER_ERROR_FLUID))
                    {
                        dirty = true;
                        errors++;
                    }

                    continue;
                }

                if (state.blocking && MachineContainsAny(machine, inputs))
                {
                    // blocking: the machine still holds input for this recipe; skip this night.
                    if (SetSlot(ps, Ae2.PROVIDER_STATE_IDLE, 0, null))
                    {
                        dirty = true;
                    }

                    continue;
                }

                string error = PushInputs(network, machine, buffer, inputs, log, out Dictionary<string, int> placed);
                if (error == null)
                {
                    RecordPushed(ps, inputs, placed);
                    // primaryCollected is a cumulative per-slot counter across recipe cycles: a
                    // terminal processing job compares it with the baseline taken at submit, so it
                    // must NOT reset here (the provider may push the next cycle before the job tick).
                    SetSlot(ps, Ae2.PROVIDER_STATE_WAITING, day, null);
                    dirty = true; // pushed changed

                    succeeded++;
                }
                else
                {
                    if (SetSlot(ps, Ae2.PROVIDER_STATE_ERROR, 0, error))
                    {
                        dirty = true;
                        errors++;
                    }
                }
            }

            if (dirty)
            {
                PatternProvider.WriteState(provider, state);
            }

            return succeeded;
        }

        private static bool IsUsableProcessingPattern(PatternData data)
        {
            return data != null && PatternDataCodec.Validate(data, out _);
        }

        /// <summary>Sums duplicate item lines per identifier. False when a fluid input line exists.</summary>
        private static bool TryBuildInputs(PatternData data, out List<InputLine> inputs)
        {
            inputs = new List<InputLine>();
            if (data?.inputs == null)
            {
                return false;
            }

            Dictionary<string, InputLine> byId = new Dictionary<string, InputLine>(StringComparer.Ordinal);
            foreach (StackSpec spec in data.inputs)
            {
                if (spec == null)
                {
                    return false;
                }

                if (!string.IsNullOrEmpty(spec.fluid))
                {
                    return false; // The provider cannot move fluids yet: report instead of guessing.
                }

                if (string.IsNullOrEmpty(spec.id) || spec.n <= 0)
                {
                    return false;
                }

                if (!byId.TryGetValue(spec.id, out InputLine line))
                {
                    line = new InputLine { Id = spec.id, Amount = 0 };
                    byId.Add(spec.id, line);
                    inputs.Add(line);
                }

                line.Amount = SaturatingAdd(line.Amount, spec.n);
            }

            return inputs.Count > 0;
        }

        /// <summary>
        /// Two-phase insert. Returns null on success, otherwise a localization error key. On failure
        /// every unit extracted from the network is put back (machine surplus first, then the unplaced
        /// remainders), and the machine keeps exactly the items it had before the call.
        /// </summary>
        private static string PushInputs(NetworkStorage network, GameItem machine,
            ProviderBufferInventory buffer, List<InputLine> inputs, ModLog log,
            out Dictionary<string, int> placed)
        {
            placed = new Dictionary<string, int>(StringComparer.Ordinal);

            // the network must hold every input, and at least one machine inventory must
            // accept a probe of each line. A machine has modules/fuel/input/output inventories and
            // their order differs per machine, so acceptance is checked against ALL of them.
            List<GameInventory> inventories = MachineInventories(machine);
            foreach (InputLine line in inputs)
            {
                int available = NetworkCount(network, line.Id);
                if (available < line.Amount)
                {
                    return Ae2.PROVIDER_ERROR_MISSING_INPUT;
                }

                GameItem probe = RestoreProbe(network, line.Id, line.Amount);
                if (probe == null)
                {
                    return Ae2.PROVIDER_ERROR_RESTORE;
                }

                bool canAccept;
                try
                {
                    canAccept = CanAnyInventoryAccept(inventories, probe);
                    if (!canAccept && inventories.Count == 0)
                    {
                        // No GameInventory node was discoverable; fall back to the machine's own
                        // graph predicate rather than rejecting a machine we cannot enumerate.
                        canAccept = GraphUtils.CanAccept(machine, probe);
                    }
                }
                catch (Exception)
                {
                    canAccept = false;
                }
                finally
                {
                    SafeDestroy(probe);
                }

                if (!canAccept)
                {
                    return Ae2.PROVIDER_ERROR_MACHINE_REJECTED;
                }
            }

            // commit. Bookkeeping is per identifier, so a rollback preserves unit counts even
            // when the game stacks into an existing item.
            Dictionary<string, int> preCounts = CountMachineByIdentifier(machine);
            Dictionary<string, int> extracted = new Dictionary<string, int>(StringComparer.Ordinal);
            List<(ItemSnapshot, int)> returns = new List<(ItemSnapshot, int)>();
            string failure = null;

            foreach (InputLine line in inputs)
            {
                List<(ItemSnapshot, int)> removed;
                try
                {
                    if (!network.TryExtractItem(line.Id, string.Empty, line.Amount, out removed) ||
                        removed == null)
                    {
                        failure = Ae2.PROVIDER_ERROR_MISSING_INPUT;
                        break;
                    }
                }
                catch (Exception ex)
                {
                    log?.Warning("Provider extract failed (" + ex.GetType().Name + ")");
                    failure = Ae2.PROVIDER_ERROR_MISSING_INPUT;
                    break;
                }

                int got = 0;
                foreach ((ItemSnapshot snapshot, int amount) in removed)
                {
                    if (snapshot == null || amount <= 0)
                    {
                        continue;
                    }

                    got += amount;
                    GameItem live = null;
                    try
                    {
                        live = SnapshotCodec.Restore(snapshot);
                    }
                    catch (Exception)
                    {
                        live = null;
                    }

                    if (live == null)
                    {
                        returns.Add((snapshot, amount));
                        failure = failure ?? Ae2.PROVIDER_ERROR_RESTORE;
                        continue;
                    }

                    try
                    {
                        live.SetAmount(amount);
                    }
                    catch (Exception)
                    {
                        // Restore already produced the stored unitCount.
                    }

                    int unplaced;
                    try
                    {
                        // The provider's own input must not be re-swept by an import sink bound to the
                        // machine container during the same tick (export -> intercept -> export loop).
                        ImportBusInterceptor.Suspend();
                        try
                        {
                            // Distribute across every machine inventory: a refused/full first
                            // inventory (e.g. modules) does not fail the line when input/fuel can
                            // still take it. `unplaced` is the exact rollback budget.
                            unplaced = InsertIntoInventories(inventories, live, amount);
                        }
                        finally
                        {
                            ImportBusInterceptor.Resume();
                        }
                    }
                    catch (Exception)
                    {
                        unplaced = amount;
                    }

                    unplaced = Clamp(unplaced, 0, amount);
                    placed[line.Id] = SaturatingAdd(placed.TryGetValue(line.Id, out int p) ? p : 0,
                        amount - unplaced);

                    if (unplaced > 0)
                    {
                        // The carrier still holds the unplaced remainder (a split moved the accepted
                        // part). Capture the live remainder so its state is preserved.
                        int remain = SafeUnitCount(live);
                        if (remain <= 0)
                        {
                            remain = unplaced;
                        }

                        remain = Clamp(remain, 0, unplaced);
                        ItemSnapshot remainder = remain > 0 ? SafeCapture(live) : null;
                        returns.Add((remainder ?? snapshot, remain > 0 ? remain : unplaced));
                        failure = failure ?? Ae2.PROVIDER_ERROR_MACHINE_REJECTED;
                    }

                    if (live.parentInventory == null)
                    {
                        SafeDestroy(live);
                    }
                }

                extracted[line.Id] = SaturatingAdd(
                    extracted.TryGetValue(line.Id, out int e) ? e : 0, got);
                if (got < line.Amount)
                {
                    failure = failure ?? Ae2.PROVIDER_ERROR_MISSING_INPUT;
                }

                if (failure != null)
                {
                    break;
                }
            }

            if (failure == null)
            {
                RefreshMachineInventories(machine, log, "inputs inserted");
                return null;
            }

            // Roll back: remove from the machine every unit above the pre-push count, then return the
            // unplaced remainders and the removed surplus to the network (buffer when it is full).
            List<(ItemSnapshot, int)> surplus = RemoveMachineSurplus(machine, preCounts, placed, log);
            int lost = ReturnUnits(network, buffer, surplus, log);
            lost += ReturnUnits(network, buffer, returns, log);
            if (lost > 0)
            {
                log?.Warning("Pattern provider rollback could not return " + lost + " unit(s)");
            }

            RefreshMachineInventories(machine, log, "input rollback");
            return failure;
        }

        // pull

        private static int PullProvider(NetworkStorage network, GameItem provider, ModLog log, int day,
            out int errors)
        {
            errors = 0;
            if (!PatternProvider.TryGetSlots(provider, out List<ProviderSlotInventory> slots))
            {
                errors++;
                log?.Warning("Pattern provider skipped: its window slots are missing");
                return 0;
            }

            ProviderState state = PatternProvider.ReadState(provider);
            bool dirty = false;
            int succeeded = 0;

            foreach (ProviderSlotInventory slot in slots)
            {
                if (slot.Kind != ProviderSlotKind.Pattern)
                {
                    continue;
                }

                ProviderSlotState ps = state.slots[slot.Index];
                if (!string.Equals(ps.state, Ae2.PROVIDER_STATE_WAITING, StringComparison.Ordinal))
                {
                    continue;
                }

                GameItem pattern = SafeChild(slot);
                PatternReadResult read = PatternDataCodec.Read(pattern);
                if (read.IsCorrupt || (read.HasData && !IsUsableProcessingPattern(read.Data)))
                {
                    if (SetSlot(ps, Ae2.PROVIDER_STATE_ERROR, 0, Ae2.PROVIDER_ERROR_CORRUPT))
                    {
                        dirty = true;
                        errors++;
                    }

                    continue;
                }

                if (!read.HasData)
                {
                    if (SetSlot(ps, Ae2.PROVIDER_STATE_ERROR, 0, Ae2.PROVIDER_ERROR_NO_PATTERN))
                    {
                        dirty = true;
                        errors++;
                    }

                    continue;
                }

                if (!string.Equals(read.Data.kind, Ae2.PATTERN_KIND_PROCESSING, StringComparison.Ordinal))
                {
                    if (SetSlot(ps, Ae2.PROVIDER_STATE_IDLE, 0, null))
                    {
                        dirty = true;
                    }

                    continue;
                }

                GameItem machine = PatternProvider.GetMachine(provider);
                if (machine == null)
                {
                    if (SetSlot(ps, Ae2.PROVIDER_STATE_ERROR, 0, Ae2.PROVIDER_ERROR_NO_MACHINE))
                    {
                        dirty = true;
                        errors++;
                    }

                    continue;
                }

                if (ps.day > 0 && day > 0 && day - ps.day >= Ae2Config.ProviderTimeoutDays)
                {
                    // Timed out: leave the machine completely untouched and stop watching this slot.
                    if (SetSlot(ps, Ae2.PROVIDER_STATE_ERROR, 0, Ae2.PROVIDER_ERROR_TIMEOUT))
                    {
                        dirty = true;
                        errors++;
                    }

                    continue;
                }

                List<OutputLine> outputs;
                if (!TryBuildOutputs(read.Data, out outputs))
                {
                    // Only fluid output lines: the provider cannot observe machine liquids yet.
                    if (SetSlot(ps, Ae2.PROVIDER_STATE_ERROR, 0, Ae2.PROVIDER_ERROR_FLUID))
                    {
                        dirty = true;
                        errors++;
                    }

                    continue;
                }

                string primaryId = PrimaryOutputId(outputs);
                int primaryBefore = NetworkCount(network, primaryId);
                Dictionary<string, int> machineBefore = CountMachineByIdentifier(machine);
                int primaryInMachine = machineBefore.TryGetValue(primaryId, out int machinePrimary)
                    ? machinePrimary
                    : 0;
                int collectedBefore = ps.primaryCollected;
                string stateBefore = ps.state;
                bool primaryProduced;
                int primaryUnits;
                int collected = CollectOutputs(network, machine, outputs, out primaryProduced,
                    out primaryUnits, log);
                if (collected <= 0)
                {
                    // Per-attempt diagnostic: prove the provider only stays waiting because its
                    // primary product is not in the machine yet.
                    log?.Log("Provider pull #" + SafeUniqueId(provider) + "/slot" + slot.Index +
                        ": machine=" + DescribeOutputCounts(machineBefore, outputs) +
                        " primary=" + primaryId + " primaryInMachine=" + primaryInMachine +
                        " primaryMatched=False collected=0 primaryCollected=" + collectedBefore +
                        " state=" + stateBefore + "->" + ps.state +
                        " requestsJob=" + ProviderTicker.HasRequest(SafeUniqueId(provider)));
                    continue; // Output not there yet (or the network is full): stay waiting.
                }

                if (primaryProduced)
                {
                    ps.primaryCollected = SaturatingAdd(ps.primaryCollected, primaryUnits);
                    ps.pushed = new List<ProviderPushedStack>(); // the recipe consumed them
                    SetSlot(ps, Ae2.PROVIDER_STATE_IDLE, 0, null);
                    dirty = true;
                    succeeded++;
                    log?.Log("Processing output delivered " + primaryId + " x" +
                        primaryUnits.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                        " into network (" + primaryBefore.ToString(
                            System.Globalization.CultureInfo.InvariantCulture) + " -> " +
                        NetworkCount(network, primaryId).ToString(
                            System.Globalization.CultureInfo.InvariantCulture) + ")");
                }
                else
                {
                    dirty = true; // secondary-only progress still changes slot bookkeeping
                }

                log?.Log("Provider pull #" + SafeUniqueId(provider) + "/slot" + slot.Index +
                    ": machine=" + DescribeOutputCounts(machineBefore, outputs) +
                    " primary=" + primaryId + " primaryInMachine=" + primaryInMachine +
                    " primaryMatched=" + primaryProduced +
                    " collected=" + collected + " primaryUnits=" + primaryUnits +
                    " primaryCollected=" + collectedBefore + "->" + ps.primaryCollected +
                    " state=" + stateBefore + "->" + ps.state +
                    " requestsJob=" + ProviderTicker.HasRequest(SafeUniqueId(provider)));
            }

            if (dirty)
            {
                PatternProvider.WriteState(provider, state);
            }

            return succeeded;
        }

        /// <summary>Aggregates item output lines. Fluid-only outputs produce an empty list (no error).</summary>
        private static bool TryBuildOutputs(PatternData data, out List<OutputLine> outputs)
        {
            outputs = new List<OutputLine>();
            if (data?.outputs == null || data.outputs.Count == 0)
            {
                return false;
            }

            int primary = PatternDataCodec.PrimaryIndex(data);
            Dictionary<string, OutputLine> byId = new Dictionary<string, OutputLine>(StringComparer.Ordinal);
            for (int i = 0; i < data.outputs.Count; i++)
            {
                StackSpec spec = data.outputs[i];
                if (spec == null || !string.IsNullOrEmpty(spec.fluid) || string.IsNullOrEmpty(spec.id) ||
                    spec.n <= 0)
                {
                    continue;
                }

                if (!byId.TryGetValue(spec.id, out OutputLine line))
                {
                    line = new OutputLine { Id = spec.id, Amount = 0, Remaining = 0 };
                    byId.Add(spec.id, line);
                    outputs.Add(line);
                }

                line.Amount = SaturatingAdd(line.Amount, spec.n);
                line.Remaining = line.Amount;
                if (i == primary)
                {
                    line.Primary = true;
                }
            }

            // A fluid primary has no observable item line; the caller then accepts any collected item.
            bool hasItemPrimary = false;
            foreach (OutputLine line in outputs)
            {
                if (line.Primary)
                {
                    hasItemPrimary = true;
                    break;
                }
            }

            if (!hasItemPrimary && outputs.Count > 0)
            {
                outputs[0].PrimaryFallback = true;
            }

            return outputs.Count > 0;
        }

        /// <summary>Identifier of the primary item output (fallback line when the primary is fluid).</summary>
        private static string PrimaryOutputId(List<OutputLine> outputs)
        {
            if (outputs == null)
            {
                return string.Empty;
            }

            foreach (OutputLine line in outputs)
            {
                if (line != null && (line.Primary || line.PrimaryFallback))
                {
                    return line.Id;
                }
            }

            return outputs.Count > 0 && outputs[0] != null ? outputs[0].Id : string.Empty;
        }

        /// <summary>
        /// Diagnostic rendering of the machine counts for exactly this pattern's item outputs,
        /// e.g. "[metal_ingot=1]". Never includes a state key or payload.
        /// </summary>
        private static string DescribeOutputCounts(Dictionary<string, int> machineCounts,
            List<OutputLine> outputs)
        {
            if (outputs == null || outputs.Count == 0)
            {
                return "[]";
            }

            System.Text.StringBuilder builder = new System.Text.StringBuilder("[");
            for (int i = 0; i < outputs.Count; i++)
            {
                OutputLine line = outputs[i];
                if (line == null || string.IsNullOrEmpty(line.Id))
                {
                    continue;
                }

                int count = machineCounts != null && machineCounts.TryGetValue(line.Id, out int value)
                    ? value
                    : 0;
                if (builder.Length > 1)
                {
                    builder.Append(',');
                }

                builder.Append(line.Id).Append('=').Append(count);
            }

            builder.Append(']');
            return builder.ToString();
        }

        /// <summary>Records exactly what this waiting cycle placed into the machine.</summary>
        private static void RecordPushed(ProviderSlotState slot, List<InputLine> inputs,
            Dictionary<string, int> placed)
        {
            if (slot == null)
            {
                return;
            }

            slot.pushed = new List<ProviderPushedStack>();
            if (inputs == null)
            {
                return;
            }

            foreach (InputLine line in inputs)
            {
                if (line == null || string.IsNullOrEmpty(line.Id))
                {
                    continue;
                }

                int count = 0;
                if (placed != null)
                {
                    placed.TryGetValue(line.Id, out count);
                }

                if (count <= 0)
                {
                    count = Math.Max(0, line.Amount);
                }

                if (count > 0)
                {
                    slot.pushed.Add(new ProviderPushedStack { id = line.Id, count = count });
                }
            }
        }

        private static int CollectOutputs(NetworkStorage network, GameItem machine, List<OutputLine> outputs,
            out bool primaryProduced, out int primaryUnits, ModLog log)
        {
            primaryProduced = false;
            primaryUnits = 0;
            int collected = 0;
            bool networkFull = false;

            List<GameInventory> inventories = MachineInventories(machine);
            foreach (GameInventory inventory in inventories)
            {
                if (networkFull)
                {
                    break;
                }

                foreach (GameItem item in SafeChildItems(inventory))
                {
                    if (networkFull || item == null)
                    {
                        continue;
                    }

                    string id = SafeIdentifier(item);
                    OutputLine line = FindOutput(outputs, id);
                    if (line == null || line.Remaining <= 0)
                    {
                        continue;
                    }

                    int units = SafeUnitCount(item);
                    if (units <= 0)
                    {
                        continue;
                    }

                    int take = Math.Min(units, line.Remaining);
                    ItemSnapshot snapshot = SafeCapture(item);
                    if (snapshot == null)
                    {
                        continue;
                    }

                    int inserted = 0;
                    try
                    {
                        network.TryInsertItem(snapshot, take, out inserted);
                    }
                    catch (Exception ex)
                    {
                        log?.Warning("Provider output insert failed (" + ex.GetType().Name + ")");
                        inserted = 0;
                    }

                    inserted = Clamp(inserted, 0, take);
                    if (inserted <= 0)
                    {
                        // Leave the output exactly where it is; retry next window.
                        networkFull = true;
                        break;
                    }

                    // Remove exactly what the network accepted.
                    try
                    {
                        if (inserted >= units)
                        {
                            item.Destroy();
                        }
                        else
                        {
                            item.SetAmount(units - inserted);
                        }
                    }
                    catch (Exception)
                    {
                        // The snapshot is already stored; a stale physical copy is best-effort cleanup.
                    }

                    line.Remaining -= inserted;
                    collected += inserted;
                    if (line.Primary || line.PrimaryFallback)
                    {
                        primaryProduced = true;
                        primaryUnits = SaturatingAdd(primaryUnits, inserted);
                    }

                    if (inserted < take)
                    {
                        networkFull = true;
                    }
                }
            }

            if (collected > 0)
            {
                RefreshMachineInventories(machine, log, "outputs collected");
            }

            return collected;
        }

        private static OutputLine FindOutput(List<OutputLine> outputs, string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return null;
            }

            foreach (OutputLine line in outputs)
            {
                if (string.Equals(line.Id, id, StringComparison.Ordinal))
                {
                    return line;
                }
            }

            return null;
        }

        // return buffer

        /// <summary>
        /// Retries every unit in the hidden buffer into the network. Items stay buffered when the
        /// network is full; nothing is ever destroyed.
        /// </summary>
        internal static int DrainBuffer(GameItem provider, NetworkStorage network, ModLog log)
        {
            if (!PatternProvider.TryGetBufferSlot(provider, out ProviderBufferInventory buffer) ||
                buffer == null || network == null)
            {
                return 0;
            }

            int moved = 0;
            foreach (GameItem item in SafeChildItems(buffer))
            {
                if (item == null)
                {
                    continue;
                }

                int units = SafeUnitCount(item);
                if (units <= 0)
                {
                    continue;
                }

                ItemSnapshot snapshot = SafeCapture(item);
                if (snapshot == null)
                {
                    continue;
                }

                int inserted;
                try
                {
                    network.TryInsertItem(snapshot, units, out inserted);
                }
                catch (Exception ex)
                {
                    log?.Warning("Provider buffer drain failed (" + ex.GetType().Name + ")");
                    inserted = 0;
                }

                inserted = Clamp(inserted, 0, units);
                if (inserted <= 0)
                {
                    continue;
                }

                try
                {
                    if (inserted >= units)
                    {
                        item.Destroy();
                    }
                    else
                    {
                        item.SetAmount(units - inserted);
                    }
                }
                catch (Exception)
                {
                    // Stored already; the physical leftover is retried next tick.
                }

                moved += inserted;
            }

            return moved;
        }

        /// <summary>Network first, then the provider buffer. Returns the number of units that fit nowhere.</summary>
        private static int ReturnUnits(NetworkStorage network, ProviderBufferInventory buffer,
            List<(ItemSnapshot, int)> units, ModLog log)
        {
            int lost = 0;
            if (units == null)
            {
                return lost;
            }

            foreach ((ItemSnapshot snapshot, int amount) in units)
            {
                if (snapshot == null || amount <= 0)
                {
                    continue;
                }

                int remaining = amount;
                int inserted = 0;
                if (network != null)
                {
                    try
                    {
                        network.TryInsertItem(snapshot, remaining, out inserted);
                    }
                    catch (Exception ex)
                    {
                        log?.Warning("Provider return insert failed (" + ex.GetType().Name + ")");
                        inserted = 0;
                    }
                }

                remaining -= Clamp(inserted, 0, remaining);
                if (remaining > 0)
                {
                    remaining -= BufferInsert(buffer, snapshot, remaining);
                }

                if (remaining > 0)
                {
                    // Both the network and the buffer are full. Keep the units in the buffer's graph
                    // node attempt already failed, so report instead of destroying.
                    lost += remaining;
                }
            }

            return lost;
        }

        private static int BufferInsert(ProviderBufferInventory buffer, ItemSnapshot snapshot, int amount)
        {
            if (buffer == null || snapshot == null || amount <= 0)
            {
                return 0;
            }

            GameItem carrier = null;
            try
            {
                carrier = SnapshotCodec.Restore(snapshot);
                if (carrier == null)
                {
                    return 0;
                }

                try
                {
                    carrier.SetAmount(amount);
                }
                catch (Exception)
                {
                    // Restore already produced the stored unitCount.
                }

                int unplaced = GraphUtils.TryAcceptAll(buffer, carrier, amount);
                unplaced = Clamp(unplaced, 0, amount);
                return amount - unplaced;
            }
            catch (Exception)
            {
                return 0;
            }
            finally
            {
                if (carrier != null && carrier.parentInventory == null)
                {
                    SafeDestroy(carrier);
                }
            }
        }

        // rollback helpers

        /// <summary>
        /// Counts machine units per identifier before a push. Used as the rollback baseline so items
        /// that were already in the machine can never be swept back into the network.
        /// </summary>
        private static Dictionary<string, int> CountMachineByIdentifier(GameItem machine)
        {
            Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (GameInventory inventory in MachineInventories(machine))
            {
                foreach (GameItem item in SafeChildItems(inventory))
                {
                    string id = SafeIdentifier(item);
                    int units = SafeUnitCount(item);
                    if (string.IsNullOrEmpty(id) || units <= 0)
                    {
                        continue;
                    }

                    counts[id] = SaturatingAdd(counts.TryGetValue(id, out int count) ? count : 0, units);
                }
            }

            return counts;
        }

        /// <summary>
        /// Removes up to `placed[id]` units per identifier from the machine, capturing each removed
        /// amount before the physical change. Partial stacks are reduced with SetAmount; full stacks
        /// are destroyed (GameItem.Destroy expels from the parent inventory, 202358).
        /// </summary>
        private static List<(ItemSnapshot, int)> RemoveMachineSurplus(GameItem machine,
            Dictionary<string, int> preCounts, Dictionary<string, int> placed, ModLog log)
        {
            List<(ItemSnapshot, int)> removed = new List<(ItemSnapshot, int)>();
            if (machine == null || placed == null || placed.Count == 0)
            {
                return removed;
            }

            Dictionary<string, int> budget = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, int> pair in placed)
            {
                if (pair.Value > 0)
                {
                    budget[pair.Key] = pair.Value;
                }
            }

            // Two passes: exact variant first, then any state of the identifier. Pre-counts per
            // identifier protect items that were in the machine before the push.
            Dictionary<string, int> machineNow = CountMachineByIdentifier(machine);
            List<string> budgetIds = new List<string>(budget.Keys);
            foreach (string id in budgetIds)
            {
                int surplus = budget[id];
                if (machineNow.TryGetValue(id, out int now))
                {
                    int pre = preCounts != null && preCounts.TryGetValue(id, out int before) ? before : 0;
                    int room = now - pre;
                    if (room < 0)
                    {
                        room = 0;
                    }

                    if (surplus > room)
                    {
                        surplus = room;
                    }
                }

                budget[id] = surplus;
            }

            foreach (GameInventory inventory in MachineInventories(machine))
            {
                foreach (GameItem item in SafeChildItems(inventory))
                {
                    string id = SafeIdentifier(item);
                    if (string.IsNullOrEmpty(id) || !budget.TryGetValue(id, out int left) || left <= 0)
                    {
                        continue;
                    }

                    int units = SafeUnitCount(item);
                    if (units <= 0)
                    {
                        continue;
                    }

                    int take = Math.Min(units, left);
                    ItemSnapshot snapshot = SafeCapture(item);
                    if (snapshot == null)
                    {
                        log?.Warning("Provider rollback could not snapshot a machine item");
                        continue;
                    }

                    try
                    {
                        if (take >= units)
                        {
                            item.Destroy();
                        }
                        else
                        {
                            item.SetAmount(units - take);
                        }
                    }
                    catch (Exception ex)
                    {
                        log?.Warning("Provider rollback could not remove a machine item (" +
                            ex.GetType().Name + ")");
                        continue;
                    }

                    removed.Add((snapshot, take));
                    budget[id] = left - take;
                }
            }

            return removed;
        }

        /// <summary>
        /// Removes up to <paramref name="maxUnits"/> units of one identifier from the machine and
        /// returns their snapshots. Used only for terminal-job cancellation, where the exact pushed
        /// amount was recorded before the inputs entered the machine.
        /// </summary>
        private static List<(ItemSnapshot, int)> RemoveMachineUnits(GameItem machine, string identifier,
            int maxUnits, ModLog log)
        {
            List<(ItemSnapshot, int)> removed = new List<(ItemSnapshot, int)>();
            if (machine == null || string.IsNullOrEmpty(identifier) || maxUnits <= 0)
            {
                return removed;
            }

            int left = maxUnits;
            foreach (GameInventory inventory in MachineInventories(machine))
            {
                if (left <= 0)
                {
                    break;
                }

                foreach (GameItem item in SafeChildItems(inventory))
                {
                    if (left <= 0)
                    {
                        break;
                    }

                    if (!string.Equals(SafeIdentifier(item), identifier, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    int units = SafeUnitCount(item);
                    if (units <= 0)
                    {
                        continue;
                    }

                    int take = Math.Min(units, left);
                    ItemSnapshot snapshot = SafeCapture(item);
                    if (snapshot == null)
                    {
                        log?.Warning("Provider cancel could not snapshot a machine item");
                        continue;
                    }

                    try
                    {
                        if (take >= units)
                        {
                            item.Destroy();
                        }
                        else
                        {
                            item.SetAmount(units - take);
                        }
                    }
                    catch (Exception ex)
                    {
                        log?.Warning("Provider cancel could not remove a machine item (" +
                            ex.GetType().Name + ")");
                        continue;
                    }

                    removed.Add((snapshot, take));
                    left -= take;
                }
            }

            return removed;
        }

        // machine / network helpers

        /// <summary>
        /// Every recipe-facing inventory of this machine (input/output/container grids), in graph order.
        /// Provider-owned slots, AE2-part inventories, and the machine's protected utility slots
        /// (battery/power slot, module bay, manual/note slot) are excluded so recipe push/pull/rollback
        /// can never insert into, consume, or destroy a machine's battery, modules, or manual.
        /// </summary>
        private static List<GameInventory> MachineInventories(GameItem machine)
        {
            List<GameInventory> result = new List<GameInventory>();
            if (machine == null)
            {
                return result;
            }

            try
            {
                List<GameInventory> inventories = GraphUtils.FindAllChildrenType<GameInventory>(machine);
                if (inventories == null)
                {
                    return result;
                }

                HashSet<GameInventory> protectedInvs = CollectProtectedMachineInventories(machine);
                foreach (GameInventory inventory in inventories)
                {
                    if (inventory == null || inventory is ProviderSlotInventory ||
                        inventory is ProviderBufferInventory)
                    {
                        continue;
                    }

                    if (IsAe2PartInventory(inventory) || protectedInvs.Contains(inventory))
                    {
                        continue;
                    }

                    result.Add(inventory);
                }
            }
            catch (Exception)
            {
                return result;
            }

            return result;
        }

        /// <summary>
        /// Identifies a machine's non-recipe inventories (power/battery slot, module bay, note/manual
        /// slot) so provider push, pull, rollback, and cancel paths never touch them.
        /// </summary>
        internal static HashSet<GameInventory> CollectProtectedMachineInventories(GameItem machine)
        {
            HashSet<GameInventory> protectedInvs = new HashSet<GameInventory>();
            if (machine == null)
            {
                return protectedInvs;
            }

            try
            {
                if (machine.IsTag(MachineHelper.MACHINE_RECHARGABLE_TAG))
                {
                    GameSlotInventory batterySlot = MachineHelper.GetBatterySlot(machine);
                    if (batterySlot != null)
                    {
                        protectedInvs.Add(batterySlot);
                    }
                }

                if (machine.IsTag(MachineHelper.STANDARD_MACHINE_TAG))
                {
                    GameGridInventory moduleInv = MachineHelper.GetModuleInv(machine);
                    if (moduleInv != null)
                    {
                        protectedInvs.Add(moduleInv);
                    }
                }

                if (machine.contentWindow?.childElement is MachineryPanelRow panelRow &&
                    panelRow.Panels != null)
                {
                    for (int i = 0; i < panelRow.Panels.Count; i++)
                    {
                        MachineryPanel panel = panelRow.Panels[i];
                        if (panel == null || string.IsNullOrEmpty(panel.role))
                        {
                            continue;
                        }

                        if (string.Equals(panel.role, "power", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(panel.role, "module", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(panel.role, "note", StringComparison.OrdinalIgnoreCase))
                        {
                            List<GraphNodeStorage> nodes = new List<GraphNodeStorage>();
                            panel.CollectStorage(nodes);
                            for (int n = 0; n < nodes.Count; n++)
                            {
                                if (nodes[n] is GameInventory inv)
                                {
                                    protectedInvs.Add(inv);
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Best effort: unusual custom machines still remain usable.
            }

            return protectedInvs;
        }

        /// <summary>
        /// Re-validates every machine inventory after the provider changed its contents and asks the
        /// game to refresh an open machine window. The network/tag data is already correct by this
        /// point; the grid GameObject and stack-count labels are the stale copy. GameGridInventory.
        /// Validate walks its GameItems, and OverlayHandler.UpdateInventoryStateUI
        /// (223101) arms the next-frame window repaint used by the game's own Expel paths.
        /// </summary>
        private static void RefreshMachineInventories(GameItem machine, ModLog log, string reason)
        {
            if (machine == null)
            {
                return;
            }

            List<GameInventory> inventories = MachineInventories(machine);
            string before = string.Empty;
            string after = string.Empty;
            int refreshed = 0;
            for (int i = 0; i < inventories.Count; i++)
            {
                GameInventory inventory = inventories[i];
                int childCount = SafeChildCount(inventory);
                before += (before.Length > 0 ? "," : string.Empty) + childCount.ToString(
                    System.Globalization.CultureInfo.InvariantCulture);
                try
                {
                    inventory.Validate(); // public abstract on GameInventory; grid override refreshes items
                    refreshed++;
                }
                catch (Exception ex)
                {
                    log?.Warning("Provider machine refresh could not validate an inventory (" +
                        ex.GetType().Name + ")");
                }

                after += (after.Length > 0 ? "," : string.Empty) + SafeChildCount(inventory)
                    .ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            try
            {
                if (OverlayHandler.current != null)
                {
                    OverlayHandler.current.UpdateInventoryStateUI();
                }
            }
            catch (Exception)
            {
                // The overlay may be tearing down with the scene; the refreshed data is still correct.
            }

            log?.Log("Provider machine refresh (" + reason + "): inventories=" +
                inventories.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                " validated=" + refreshed.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                " children=[" + before + "] -> [" + after + "]");
        }

        private static int SafeChildCount(GameInventory inventory)
        {
            if (inventory == null)
            {
                return 0;
            }

            try
            {
                return inventory.childItems != null ? inventory.childItems.Count : 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        /// <summary>True when the inventory belongs to an AE2 part (bus/provider/cell item).</summary>
        private static bool IsAe2PartInventory(GameInventory inventory)
        {
            try
            {
                GameItem owner = GraphUtils.FindParentType<GameItem>(inventory);
                return owner != null && owner.IsTag(Ae2.AE2_PART_TAG);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>True when at least one candidate inventory accepts a probe of this identifier.</summary>
        private static bool CanAnyInventoryAccept(List<GameInventory> inventories, GameItem probe)
        {
            if (probe == null)
            {
                return false;
            }

            if (inventories == null || inventories.Count == 0)
            {
                return false;
            }

            foreach (GameInventory inventory in inventories)
            {
                try
                {
                    if (GraphUtils.CanAccept(inventory, probe))
                    {
                        return true;
                    }
                }
                catch (Exception)
                {
                    // A destroyed inventory is skipped; another one may still accept.
                }
            }

            return false;
        }

        /// <summary>
        /// Inserts up to `amount` units into the machine's inventories in graph order, moving to the
        /// next inventory when one refuses or fills up. A rejected first inventory is never treated as
        /// a failure: only a rejected/partial situation across ALL inventories leaves a remainder.
        /// Returns the unplaced amount. Callers use that exact number for rollback accounting.
        /// </summary>
        private static int InsertIntoInventories(List<GameInventory> inventories, GameItem item, int amount)
        {
            if (item == null || inventories == null || amount <= 0)
            {
                return Math.Max(0, amount);
            }

            int remaining = Math.Max(0, Math.Min(amount, SafeUnitCount(item)));
            foreach (GameInventory inventory in inventories)
            {
                if (remaining <= 0)
                {
                    break;
                }

                // TryAcceptAll already loops internally; the outer guard also advances across
                // inventories and stops on "no progress" so a misbehaving slot cannot spin.
                for (int pass = 0; pass < 40 && remaining > 0; pass++)
                {
                    int before = remaining;
                    int unplaced;
                    try
                    {
                        unplaced = GraphUtils.TryAcceptAll(inventory, item, remaining);
                    }
                    catch (Exception)
                    {
                        unplaced = remaining;
                    }

                    unplaced = Math.Max(0, Math.Min(remaining, unplaced));
                    remaining = unplaced;
                    if (remaining >= before)
                    {
                        break; // this inventory accepted nothing more; try the next one
                    }
                }
            }

            return remaining;
        }

        private static bool MachineContainsAny(GameItem machine, List<InputLine> inputs)
        {
            if (machine == null || inputs == null || inputs.Count == 0)
            {
                return false;
            }

            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (InputLine line in inputs)
            {
                if (!string.IsNullOrEmpty(line.Id))
                {
                    ids.Add(line.Id);
                }
            }

            foreach (GameInventory inventory in MachineInventories(machine))
            {
                foreach (GameItem item in SafeChildItems(inventory))
                {
                    if (ids.Contains(SafeIdentifier(item)))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static int NetworkCount(NetworkStorage network, string id)
        {
            if (network == null || string.IsNullOrEmpty(id))
            {
                return 0;
            }

            try
            {
                int total = 0;
                IReadOnlyList<ItemVariantView> variants = network.ItemVariants();
                if (variants == null)
                {
                    return 0;
                }

                foreach (ItemVariantView variant in variants)
                {
                    if (variant != null && string.Equals(variant.Id, id, StringComparison.Ordinal))
                    {
                        total = SaturatingAdd(total, variant.Count);
                    }
                }

                return total;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        /// <summary>Restores the first stored variant of an identifier as a temporary probe.</summary>
        private static GameItem RestoreProbe(NetworkStorage network, string id, int amount)
        {
            if (network == null || string.IsNullOrEmpty(id))
            {
                return null;
            }

            try
            {
                IReadOnlyList<ItemVariantView> variants = network.ItemVariants();
                if (variants == null)
                {
                    return null;
                }

                foreach (ItemVariantView variant in variants)
                {
                    if (variant == null || !string.Equals(variant.Id, id, StringComparison.Ordinal) ||
                        variant.Sample == null)
                    {
                        continue;
                    }

                    GameItem probe = SnapshotCodec.Restore(variant.Sample);
                    if (probe == null)
                    {
                        continue;
                    }

                    try
                    {
                        probe.SetAmount(amount);
                    }
                    catch (Exception)
                    {
                        // Keep the sample's own unit count.
                    }

                    return probe;
                }
            }
            catch (Exception)
            {
                // Fall through: the caller reports a restore failure.
            }

            return null;
        }

        // terminal-job dispatch

        /// <summary>Finds one owned provider by its stable uniqueId (0 when it no longer exists).</summary>
        public static GameItem FindProviderByUniqueId(IReadOnlyList<GameItem> candidates, int uniqueId)
        {
            if (candidates == null || uniqueId == 0)
            {
                return null;
            }

            List<GameItem> providers = FindProviders(candidates);
            for (int i = 0; i < providers.Count; i++)
            {
                if (SafeUniqueId(providers[i]) == uniqueId)
                {
                    return providers[i];
                }
            }

            return null;
        }

        /// <summary>Reads one pattern slot's persisted state without keeping a live item reference.</summary>
        public static bool TryReadSlotState(GameItem provider, int slotIndex,
            out ProviderSlotState slotState)
        {
            slotState = null;
            if (provider == null || slotIndex < 0 || slotIndex >= Ae2.ProviderPatternSlots)
            {
                return false;
            }

            ProviderState state = PatternProvider.ReadState(provider);
            if (state == null)
            {
                return false;
            }

            slotState = state.Slot(slotIndex);
            return slotState != null;
        }

        /// <summary>
        /// True when the pattern currently in that slot is canonically identical (kind + inputs +
        /// outputs) to the pattern a job was submitted for.
        /// </summary>
        public static bool SlotMatchesPattern(GameItem provider, int slotIndex, string canonicalJson)
        {
            if (provider == null || string.IsNullOrEmpty(canonicalJson) || slotIndex < 0 ||
                slotIndex >= Ae2.ProviderPatternSlots ||
                !PatternProvider.TryGetSlots(provider, out List<ProviderSlotInventory> slots))
            {
                return false;
            }

            ProviderSlotInventory slot = FindPatternSlot(slots, slotIndex);
            if (slot == null)
            {
                return false;
            }

            PatternReadResult read = PatternDataCodec.Read(SafeChild(slot));
            if (read == null || read.IsCorrupt || !read.HasData || read.Data == null ||
                !PatternDataCodec.Validate(read.Data, out _))
            {
                return false;
            }

            return PatternDataCodec.AreEquivalent(PatternDataCodec.Serialize(read.Data), canonicalJson);
        }

        /// <summary>
        /// Cancels a terminal request on one slot: any product already in the machine is collected
        /// into the network, then exactly the inputs recorded for the current waiting cycle are
        /// removed from the machine and returned to the network (or the provider buffer). The slot
        /// returns to idle. Returns the number of input units moved back.
        /// </summary>
        public static int CancelWaitingRequest(GameItem provider, int slotIndex, NetworkStorage network,
            ModLog log)
        {
            if (provider == null || slotIndex < 0 || slotIndex >= Ae2.ProviderPatternSlots)
            {
                return 0;
            }

            ProviderSlotInventory slot = null;
            if (PatternProvider.TryGetSlots(provider, out List<ProviderSlotInventory> slots))
            {
                slot = FindPatternSlot(slots, slotIndex);
            }

            ProviderState state = PatternProvider.ReadState(provider);
            ProviderSlotState ps = state.Slot(slotIndex);
            bool dirty = false;
            int refunded = 0;
            bool machineChanged = false;

            GameItem machine = PatternProvider.GetMachine(provider);
            if (machine != null)
            {
                PatternReadResult read = slot != null ? PatternDataCodec.Read(SafeChild(slot)) : null;
                if (read != null && read.HasData && read.Data != null &&
                    string.Equals(read.Data.kind, Ae2.PATTERN_KIND_PROCESSING, StringComparison.Ordinal) &&
                    TryBuildOutputs(read.Data, out List<OutputLine> outputs))
                {
                    // Preserve any product the machine already made before the cancel.
                    int before = NetworkCount(network, PrimaryOutputId(outputs));
                    int collected = CollectOutputs(network, machine, outputs, out _, out int primaryUnits,
                        log);
                    if (collected > 0)
                    {
                        machineChanged = true;
                        log?.Log("Cancelled job: collected " + collected.ToString(
                            System.Globalization.CultureInfo.InvariantCulture) +
                            " machine output unit(s) into the network (" + before.ToString(
                                System.Globalization.CultureInfo.InvariantCulture) + " -> " +
                            NetworkCount(network, PrimaryOutputId(outputs)).ToString(
                                System.Globalization.CultureInfo.InvariantCulture) + ", primary x" +
                            primaryUnits.ToString(
                                System.Globalization.CultureInfo.InvariantCulture) + ")");
                    }
                }

                if (ps != null && ps.pushed != null && ps.pushed.Count > 0)
                {
                    PatternProvider.TryGetBufferSlot(provider, out ProviderBufferInventory buffer);
                    for (int i = 0; i < ps.pushed.Count; i++)
                    {
                        ProviderPushedStack stack = ps.pushed[i];
                        if (stack == null || string.IsNullOrEmpty(stack.id) || stack.count <= 0)
                        {
                            continue;
                        }

                        List<(ItemSnapshot, int)> removed = RemoveMachineUnits(machine, stack.id,
                            stack.count, log);
                        int moved = SumUnits(removed);
                        if (moved <= 0)
                        {
                            continue;
                        }

                        machineChanged = true;
                        int lost = ReturnUnits(network, buffer, removed, log);
                        refunded += moved - Math.Max(0, lost);
                    }
                }
            }

            if (ps != null)
            {
                if (ps.pushed == null || ps.pushed.Count > 0)
                {
                    ps.pushed = new List<ProviderPushedStack>();
                    dirty = true;
                }

                if (ps.primaryCollected != 0)
                {
                    ps.primaryCollected = 0;
                    dirty = true;
                }

                if (SetSlot(ps, Ae2.PROVIDER_STATE_IDLE, 0, null))
                {
                    dirty = true;
                }
            }

            if (dirty)
            {
                PatternProvider.WriteState(provider, state);
            }

            if (machineChanged)
            {
                // Refund/collection edits the machine grid after CollectOutputs already refreshed the
                // collected part; validate once more so the refunded inputs disappear from an open
                // machine window immediately instead of only after closing/reopening it.
                RefreshMachineInventories(machine, log, "job cancel refund");
            }

            return refunded;
        }

        /// <summary>
        /// completion handshake: the terminal job that owned this slot has been credited
        /// with its last primary unit. The provider normally already pulled the product and the slot
        /// is idle, in which case this is a no-op.
        ///
        /// Race this closes: the shared ticker pushes before it advances the crafting jobs, so a
        /// provider that went idle after its last pull can push ONE more recipe cycle before the job
        /// tick observes completion. Left alone that cycle keeps the provider "waiting" forever and
        /// converts network inputs into an unrequested product. Here the extra cycle is rolled back:
        /// any product it already made is collected into the network, exactly the inputs recorded in
        /// <c>pushed</c> are removed from the machine and returned, and the slot is set idle.
        ///
        /// Only a WAITING slot is touched. <c>primaryCollected</c> is intentionally NOT reset: it is
        /// the cumulative per-slot counter other terminal jobs use as their baseline.
        /// Returns the number of input units moved back to the network/buffer.
        /// </summary>
        public static int CompleteWaitingRequest(GameItem provider, int slotIndex, NetworkStorage network,
            ModLog log)
        {
            if (provider == null || slotIndex < 0 || slotIndex >= Ae2.ProviderPatternSlots ||
                !PatternProvider.TryGetSlots(provider, out List<ProviderSlotInventory> slots))
            {
                return 0;
            }

            ProviderSlotInventory slot = FindPatternSlot(slots, slotIndex);
            ProviderState state = PatternProvider.ReadState(provider);
            if (slot == null || state == null)
            {
                return 0;
            }

            ProviderSlotState ps = state.Slot(slotIndex);
            if (ps == null || !string.Equals(ps.state, Ae2.PROVIDER_STATE_WAITING,
                    StringComparison.Ordinal))
            {
                return 0; // the provider already pulled the product and went idle
            }

            int refunded = 0;
            bool machineChanged = false;
            GameItem machine = PatternProvider.GetMachine(provider);

            if (machine != null)
            {
                PatternReadResult read = PatternDataCodec.Read(SafeChild(slot));
                if (read != null && read.HasData && read.Data != null &&
                    string.Equals(read.Data.kind, Ae2.PATTERN_KIND_PROCESSING, StringComparison.Ordinal) &&
                    TryBuildOutputs(read.Data, out List<OutputLine> outputs))
                {
                    // A cycle that finished between the push and this tick still yields real units;
                    // put them into the network instead of stranding them in an idle slot.
                    string primaryId = PrimaryOutputId(outputs);
                    int before = NetworkCount(network, primaryId);
                    int collected = CollectOutputs(network, machine, outputs, out _, out int primaryUnits,
                        log);
                    if (collected > 0)
                    {
                        machineChanged = true;
                        log?.Log("Completed job cleanup: collected " + collected.ToString(
                            System.Globalization.CultureInfo.InvariantCulture) +
                            " leftover machine output unit(s) into the network (" + before.ToString(
                                System.Globalization.CultureInfo.InvariantCulture) + " -> " +
                            NetworkCount(network, primaryId).ToString(
                                System.Globalization.CultureInfo.InvariantCulture) + ", primary x" +
                            primaryUnits.ToString(
                                System.Globalization.CultureInfo.InvariantCulture) + ")");
                    }
                }

                if (ps.pushed != null && ps.pushed.Count > 0)
                {
                    PatternProvider.TryGetBufferSlot(provider, out ProviderBufferInventory buffer);
                    for (int i = 0; i < ps.pushed.Count; i++)
                    {
                        ProviderPushedStack stack = ps.pushed[i];
                        if (stack == null || string.IsNullOrEmpty(stack.id) || stack.count <= 0)
                        {
                            continue;
                        }

                        List<(ItemSnapshot, int)> removed = RemoveMachineUnits(machine, stack.id,
                            stack.count, log);
                        int moved = SumUnits(removed);
                        if (moved <= 0)
                        {
                            continue;
                        }

                        machineChanged = true;
                        int lost = ReturnUnits(network, buffer, removed, log);
                        refunded += moved - Math.Max(0, lost);
                    }
                }
            }

            bool dirty = false;
            if (ps.pushed == null || ps.pushed.Count > 0)
            {
                ps.pushed = new List<ProviderPushedStack>();
                dirty = true;
            }

            if (SetSlot(ps, Ae2.PROVIDER_STATE_IDLE, 0, null))
            {
                dirty = true;
            }

            if (dirty)
            {
                PatternProvider.WriteState(provider, state);
            }

            if (machineChanged)
            {
                RefreshMachineInventories(machine, log, "job complete cleanup");
            }

            // The completed job must not leave a provider-wide terminal request or carryover flag
            // behind: a stale request would keep the ticker waking this idle slot and could make the
            // next submit look busy. Any other active job on the same provider re-asserts its own
            // request on its next tick (AdvanceProcessingJob does that every tick).
            ProviderTicker.ForgetProviderRequest(SafeUniqueId(provider));

            log?.Log("Provider slot reset #" + SafeUniqueId(provider) + "/slot" +
                slotIndex.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                ": state=waiting->idle refunded=" +
                refunded.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                " requestsJob=" + ProviderTicker.HasRequest(SafeUniqueId(provider)));
            return refunded;
        }

        private static ProviderSlotInventory FindPatternSlot(List<ProviderSlotInventory> slots,
            int slotIndex)
        {
            if (slots == null)
            {
                return null;
            }

            foreach (ProviderSlotInventory slot in slots)
            {
                if (slot != null && slot.Kind == ProviderSlotKind.Pattern && slot.Index == slotIndex)
                {
                    return slot;
                }
            }

            return null;
        }

        private static int SumUnits(List<(ItemSnapshot, int)> units)
        {
            int total = 0;
            if (units == null)
            {
                return total;
            }

            for (int i = 0; i < units.Count; i++)
            {
                total = SaturatingAdd(total, units[i].Item2);
            }

            return total;
        }

        // state / day

        /// <summary>Current shop day from StoreStation.Instance.dayCounter; 0 when unavailable.</summary>
        public static int CurrentDay()
        {
            try
            {
                StoreStation station = StoreStation.Instance;
                return station != null ? station.dayCounter : 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private static bool SetSlot(ProviderSlotState slot, string state, int day, string error)
        {
            if (slot == null)
            {
                return false;
            }

            bool same = string.Equals(slot.state, state, StringComparison.Ordinal) &&
                slot.day == day &&
                string.Equals(slot.error, error, StringComparison.Ordinal);
            if (same)
            {
                return false;
            }

            slot.state = state;
            slot.day = day;
            slot.error = error;
            return true;
        }

        // F9 dump

        /// <summary>
        /// Multi-line provider dump for F9: machine identifier, nine slot states, blocking and the
        /// last error key. Counts and keys only; no payload JSON.
        /// </summary>
        public static string DumpProviders(IReadOnlyList<GameItem> candidates)
        {
            List<GameItem> providers = FindProviders(candidates);
            if (providers.Count == 0)
            {
                return "Pattern providers: none";
            }

            System.Text.StringBuilder builder = new System.Text.StringBuilder();
            builder.Append("Pattern providers: ").Append(providers.Count);
            for (int i = 0; i < providers.Count; i++)
            {
                GameItem provider = providers[i];
                builder.Append('\n').Append('#').Append(i + 1);
                try
                {
                    builder.Append(" id=").Append(SafeIdentifier(provider))
                        .Append(" uid=").Append(provider.uniqueId);
                }
                catch (Exception)
                {
                    builder.Append(" id=?");
                }

                GameItem machine = PatternProvider.GetMachine(provider);
                builder.Append(" machine=").Append(machine != null ? SafeIdentifier(machine) : "none");

                ProviderState state = PatternProvider.ReadState(provider);
                builder.Append(" blocking=").Append(state.blocking ? "on" : "off");

                for (int s = 0; s < state.slots.Count; s++)
                {
                    ProviderSlotState slot = state.slots[s];
                    builder.Append("\n  slot ").Append(s + 1).Append(": ")
                        .Append(slot != null ? slot.state : "idle");
                    if (slot == null)
                    {
                        continue;
                    }

                    if (slot.day > 0)
                    {
                        builder.Append(" day=").Append(slot.day);
                    }

                    if (!string.IsNullOrEmpty(slot.error))
                    {
                        builder.Append(" error=").Append(slot.error);
                    }
                }
            }

            return builder.ToString();
        }

        // safe reads

        private static GameItem SafeChild(ProviderSlotInventory slot)
        {
            if (slot == null)
            {
                return null;
            }

            try
            {
                return slot.childItem;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static List<GameItem> SafeChildItems(GameInventory inventory)
        {
            if (inventory == null)
            {
                return new List<GameItem>();
            }

            try
            {
                List<GameItem> children = inventory.childItems;
                // Copy: callers insert/remove/destroy items while iterating. GameItem.Destroy expels the
                // item from its parent inventory (202358), which would mutate the live list mid-loop.
                return children != null ? new List<GameItem>(children) : new List<GameItem>();
            }
            catch (Exception)
            {
                return new List<GameItem>();
            }
        }

        private static int SafeUniqueId(GameItem item)
        {
            if (item == null)
            {
                return 0;
            }

            try
            {
                if (item.uniqueId != 0)
                {
                    return item.uniqueId;
                }

                return item.GetUniqueID();
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private static string SafeIdentifier(GameItem item)
        {
            try
            {
                return item != null ? item.identifier : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static int SafeUnitCount(GameItem item)
        {
            try
            {
                return item != null ? item.unitCount : 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private static ItemSnapshot SafeCapture(GameItem item)
        {
            try
            {
                return item != null ? SnapshotCodec.Capture(item) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void SafeDestroy(GameItem item)
        {
            if (item == null)
            {
                return;
            }

            try
            {
                item.Destroy();
            }
            catch (Exception)
            {
                // Cleanup only.
            }
        }

        private static int Clamp(int value, int min, int max)
        {
            return value < min ? min : value > max ? max : value;
        }

        private static int SaturatingAdd(int left, int right)
        {
            if (right > 0 && left > int.MaxValue - right)
            {
                return int.MaxValue;
            }

            return left + right;
        }
    }
}
