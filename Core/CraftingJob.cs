// crafting job engine .
//
// Storage model :
// * A CPU is not an item. Its jobs live in ONE deterministic member: the crafting UNIT with the
// lowest uniqueId (the "host"), inside the AE2_CPU_JOBS tag. The payload is
// {"v":1,"jobs":[CraftingJob,...]} serialized through SnapshotCodec's Json.NET path (never
// JsonUtility, never TypeNameHandling, no reflection).
// * Every other member may still carry stale tags after a merge/removal; those are never read as
// live jobs (the host is authoritative) and are cleared on the next write/cancel.
// * A missing host (no unit left, or the host item no longer carries the tag) is treated as "this
// CPU has no jobs" and logged once. Nothing is deleted silently.
//
// Capacity : CapacityUnits = the sum of the installed universal components' unit
// counts. One job reserves, for the whole run, `requestedCount` output units plus the units it will
// hold as soon as every remaining pattern execution has produced its outputs. That is the same as
// the stated `remaining + intermediates + requested output count` formula evaluated at completion,
// so it is constant during execution and a submit-time check cannot be invalidated by a later step:
// reservation = intermediates + remainingSteps * perStepOutputUnits + requestedCount
// A job in a terminal state reserves only the output units it still holds (blocked deliveries).
//
// Execution is atomic per pattern step and never uses threads. Inputs are pre-checked, extracted
// through NetworkStorage.TryExtractItem (which reports every removed snapshot), and put back with
// TryInsertItem if any later part of the step fails. Outputs are kept in the job's `intermediates`
// rows (id + stateKey + count; the full snapshot stays in a snapshot-only cache), and are delivered
// with NetworkStorage.TryInsertItem when the last step completes. A full network leaves them in the
// job with state `done` and ERROR_OUTPUT_BLOCKED; every following tick retries.
//
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using AE2DeepSpace.Items;

namespace AE2DeepSpace.Core
{
    // DTOs (JSON contract)

    /// <summary>One intermediate row. `stateKey` is CellStore.VariantKey of the produced snapshot.</summary>
    [Serializable]
    public sealed class JobStack
    {
        public string id;
        public string stateKey;
        public int count;
    }

    /// <summary>The persisted job. Public fields + lists only .</summary>
    [Serializable]
    public sealed class CraftingJob
    {
        public int v;
        public string id;
        public string requestedId;
        public int requestedCount;
        public string state;
        public string patternJson;
        public int remaining;
        public List<JobStack> intermediates = new List<JobStack>();
        public string error;
        public int createdDay;
        public int cpuIdHash;

        // Processing patterns only: the provider + pattern slot that owns the machine recipe, how
        // many primary output units are still expected, and the provider's cumulative primary count
        // already credited. All zero for crafting patterns (and for payloads from before ).
        public int providerUid;
        public int providerSlot;
        public int waitingFor;
        public int providerCollected;

        // recursive jobs: ordered bottom-up steps (null/empty on legacy single-step jobs)
        // and explicit waitingFor entries for in-flight processing sub-steps.
        public List<JobStep> steps;
        public List<JobWaiting> waitingItems;
    }

    /// <summary>AE2_CPU_JOBS payload. Kept public for Json.NET; callers use CraftingJobs.</summary>
    [Serializable]
    public sealed class CpuJobsData
    {
        public int v;
        public List<CraftingJob> jobs = new List<CraftingJob>();
    }

    /// <summary>Result of a submit attempt. ErrorKey is a localization key, never prose.</summary>
    public sealed class JobSubmitResult
    {
        public bool Ok;
        public string ErrorKey;
        public string Detail;
        public CraftingJob Job;
        public CraftingCpuInfo Cpu;
        public int Used;
        public int Capacity;
    }

    /// <summary>One an input (required/available) or an output (count). Primitive only.</summary>
    public sealed class CraftingPlanLine
    {
        public string Id;
        public int Required;
        public int Available;
        public int Count;
    }

    /// <summary>One CPU row in the pre-submit Holds no live GameItem/GameInventory reference.</summary>
    public sealed class CraftingPlanCpu
    {
        public int CpuId;
        public int Used;
        public int Capacity;
        public int Parallelism;
        public bool Eligible;
        public string ReasonKey;
    }

    /// <summary>Crafting the two-step craft window (single-step & recursive tree).</summary>
    public sealed class CraftingPlan
    {
        public bool Ok;
        public string ErrorKey;
        public string RequestedId;
        public int RequestedCount;
        public bool IsProcessing;
        public int Steps;
        public bool IsRecursive;
        public bool HasMissing;
        public bool HasCycle;
        public string CycleDetail;
        public long PeakUnits;
        public readonly List<CraftingPlanLine> Inputs = new List<CraftingPlanLine>();
        public readonly List<CraftingPlanLine> Outputs = new List<CraftingPlanLine>();
        public readonly List<CraftingPlanCpu> Cpus = new List<CraftingPlanCpu>();
        public readonly List<CraftingPlanStep> PlanSteps = new List<CraftingPlanStep>();
        public readonly List<CraftingPlanLine> MissingItems = new List<CraftingPlanLine>();
        public readonly List<CraftingPlanLine> Byproducts = new List<CraftingPlanLine>();
        public readonly List<CraftingPlanTreeNode> TreeNodes = new List<CraftingPlanTreeNode>();
    }

    public static partial class CraftingJobs
    {
        // constants

        public const string STATE_QUEUED = "queued";
        public const string STATE_RUNNING = "running";
        public const string STATE_DONE = "done";
        public const string STATE_FAILED = "failed";
        public const string STATE_CANCELLED = "cancelled";

        /// <summary>Persisted job error codes. Missing-input details follow the colon.</summary>
        public const string ERROR_MISSING_PREFIX = "missing:";
        public const string ERROR_OUTPUT_BLOCKED = "output_blocked";
        public const string ERROR_CAPACITY = "capacity";
        public const string ERROR_PATTERN = "pattern";
        public const string ERROR_FLUID = "fluid";
        public const string ERROR_RESTORE = "restore";
        public const string ERROR_NO_PROVIDER = "no_provider";
        public const string ERROR_PROVIDER_BUSY = "provider_busy";
        public const string ERROR_PROVIDER_GONE = "provider_gone";
        public const string ERROR_PROVIDER_NO_MACHINE = "provider_no_machine";
        public const string ERROR_PROVIDER_INPUT = "provider_input";
        public const string ERROR_PROVIDER_TIMEOUT = "provider_timeout";
        public const string ERROR_PROVIDER_FAILED = "provider_failed";

        /// <summary>Upper bound for a UI quantity; anything larger cannot fit any component tier anyway.</summary>
        public const int MaxRequestedCount = 1000000;

        public const string REASON_PLAYER_CANCEL = "player cancelled";

        public static ModLog Log { get; set; }

        // Snapshot-only caches (never a GameItem/GameInventory reference). stateKey -> produced snapshot.
        private static readonly Dictionary<string, ItemSnapshot> SnapshotsByState =
            new Dictionary<string, ItemSnapshot>(StringComparer.Ordinal);
        private static readonly Dictionary<string, ItemSnapshot> ProbeSnapshots =
            new Dictionary<string, ItemSnapshot>(StringComparer.Ordinal);
        private static readonly Dictionary<string, PatternInfo> PatternInfoCache =
            new Dictionary<string, PatternInfo>(StringComparer.Ordinal);
        private const int MaxPatternInfoCache = 256;
        private static readonly HashSet<int> CorruptLogged = new HashSet<int>();
        private static readonly HashSet<int> StaleHostLogged = new HashSet<int>();
        private static int nextSerial;

        // Test seams (F9 fixtures are not inside the shop, so the production PlayerStore scan cannot
        // reach them). Never set in normal play; both are cleared by ResetSession.
        internal static Func<int, List<CraftingCpuInfo>> CpuLookupForTest;
        internal static NetworkStorage RefundNetworkForTest;

        internal static int CorruptPayloadLogCount { get; private set; }

        /// <summary>
        /// Monotonic revision of the persisted job set. Every successful WriteJobs (submit, step,
        /// completion, failure, cancel, clear-finished, load validation) bumps it once, so the 任务
        /// page can refresh from an event seam instead of polling: it only rebuilds when this value
        /// (or CraftingCpu.Generation for membership changes) differs from what it last rendered.
        /// Never written to a tag and never saved.
        /// </summary>
        public static int Revision { get; private set; }

        private static void BumpRevision()
        {
            unchecked
            {
                Revision++;
            }

            if (Revision == 0)
            {
                Revision = 1; // 0 is the "never populated" sentinel in the terminal page
            }
        }

        // public state helpers

        public static bool IsKnownState(string state)
        {
            return string.Equals(state, STATE_QUEUED, StringComparison.Ordinal) ||
                string.Equals(state, STATE_RUNNING, StringComparison.Ordinal) ||
                string.Equals(state, STATE_DONE, StringComparison.Ordinal) ||
                string.Equals(state, STATE_FAILED, StringComparison.Ordinal) ||
                string.Equals(state, STATE_CANCELLED, StringComparison.Ordinal);
        }

        public static bool IsActiveState(string state)
        {
            return string.Equals(state, STATE_QUEUED, StringComparison.Ordinal) ||
                string.Equals(state, STATE_RUNNING, StringComparison.Ordinal);
        }

        public static string StateLabelKey(string state)
        {
            if (string.Equals(state, STATE_RUNNING, StringComparison.Ordinal))
            {
                return Ae2.UI_JOB_STATE_RUNNING_KEY;
            }

            if (string.Equals(state, STATE_DONE, StringComparison.Ordinal))
            {
                return Ae2.UI_JOB_STATE_DONE_KEY;
            }

            if (string.Equals(state, STATE_FAILED, StringComparison.Ordinal))
            {
                return Ae2.UI_JOB_STATE_FAILED_KEY;
            }

            if (string.Equals(state, STATE_CANCELLED, StringComparison.Ordinal))
            {
                return Ae2.UI_JOB_STATE_CANCELLED_KEY;
            }

            return Ae2.UI_JOB_STATE_QUEUED_KEY;
        }

        /// <summary>Localized human-readable error; missing-input rows are decoded into item names.</summary>
        public static string DescribeError(string error)
        {
            if (string.IsNullOrEmpty(error))
            {
                return string.Empty;
            }

            if (error.StartsWith(ERROR_MISSING_PREFIX, StringComparison.Ordinal))
            {
                string body = error.Substring(ERROR_MISSING_PREFIX.Length);
                StringBuilder text = new StringBuilder();
                string[] parts = body.Split(',');
                for (int i = 0; i < parts.Length; i++)
                {
                    string part = parts[i];
                    int split = part.IndexOf('=');
                    string id = split > 0 ? part.Substring(0, split) : part;
                    string count = split > 0 ? part.Substring(split + 1) : "?";
                    if (text.Length > 0)
                    {
                        text.Append(", ");
                    }

                    text.Append(PatternDataCodec.ItemDisplayName(id)).Append(" x").Append(count);
                }

                return L(Ae2.UI_JOB_ERROR_MISSING_KEY, text.ToString());
            }

            switch (error)
            {
                case ERROR_OUTPUT_BLOCKED:
                    return L(Ae2.UI_JOB_ERROR_OUTPUT_BLOCKED_KEY);
                case ERROR_CAPACITY:
                    return L(Ae2.UI_JOB_ERROR_CAPACITY_RUN_KEY);
                case ERROR_PATTERN:
                    return L(Ae2.UI_JOB_ERROR_PATTERN_KEY);
                case ERROR_FLUID:
                    return L(Ae2.UI_JOB_ERROR_FLUID_KEY);
                case ERROR_RESTORE:
                    return L(Ae2.UI_JOB_ERROR_RESTORE_KEY);
                case ERROR_NO_PROVIDER:
                    return L(Ae2.UI_JOB_ERROR_NO_PROVIDER_KEY);
                case ERROR_PROVIDER_BUSY:
                    return L(Ae2.UI_JOB_ERROR_PROVIDER_BUSY_KEY);
                case ERROR_PROVIDER_GONE:
                    return L(Ae2.UI_JOB_ERROR_PROVIDER_GONE_KEY);
                case ERROR_PROVIDER_NO_MACHINE:
                    return L(Ae2.UI_JOB_ERROR_PROVIDER_NO_MACHINE_KEY);
                case ERROR_PROVIDER_INPUT:
                    return L(Ae2.UI_JOB_ERROR_PROVIDER_INPUT_KEY);
                case ERROR_PROVIDER_TIMEOUT:
                    return L(Ae2.UI_JOB_ERROR_PROVIDER_TIMEOUT_KEY);
                case ERROR_PROVIDER_FAILED:
                    return L(Ae2.UI_JOB_ERROR_PROVIDER_FAILED_KEY);
            }

            return L(Ae2.UI_JOB_ERROR_UNKNOWN_KEY, error);
        }

        /// <summary>Units of the requested primary output that the job has already produced.</summary>
        public static int CompletedUnits(CraftingJob job)
        {
            if (job == null)
            {
                return 0;
            }

            if (IsMultiStep(job))
            {
                return MultiStepCompletedUnits(job);
            }

            PatternInfo info = ParsePattern(job.patternJson);
            if (info.Valid && !info.IsCrafting)
            {
                // Processing progress is measured in primary output units the provider has already
                // delivered, not recipe steps (a machine may produce partial stacks).
                if (job.providerUid == 0 && IsActiveState(job.state) && job.waitingFor == 0)
                {
                    return 0; // a legacy queued processing job that was never dispatched
                }

                long processingDone = (long)job.requestedCount - Math.Max(0, job.waitingFor);
                if (processingDone < 0L)
                {
                    return 0;
                }

                return processingDone > job.requestedCount ? job.requestedCount : (int)processingDone;
            }

            int primary = info.Valid && info.PrimaryCount > 0 ? info.PrimaryCount : 1;
            long remainingUnits = (long)Math.Max(0, job.remaining) * primary;
            long done = (long)job.requestedCount - remainingUnits;
            if (done < 0L)
            {
                done = 0L;
            }

            if (done > job.requestedCount)
            {
                done = job.requestedCount;
            }

            return (int)done;
        }

        /// <summary>
        /// display: product units still pending for this job (requested minus delivered).
        /// Never reports input materials: inputs already pushed to a machine are not outstanding work.
        /// </summary>
        public static int RemainingUnits(CraftingJob job)
        {
            if (job == null)
            {
                return 0;
            }

            long remaining = (long)job.requestedCount - CompletedUnits(job);
            if (remaining <= 0L)
            {
                return 0;
            }

            return remaining > job.requestedCount ? job.requestedCount : (int)remaining;
        }

        // persistence / host

        /// <summary>The deterministic host: the crafting unit with the lowest uniqueId, or null.</summary>
        internal static GameItem FindHost(CraftingCpuInfo cpu)
        {
            if (cpu == null || cpu.Units == null || cpu.Units.Count == 0)
            {
                return null;
            }

            GameItem best = null;
            int bestId = int.MaxValue;
            for (int i = 0; i < cpu.Units.Count; i++)
            {
                GameItem unit = cpu.Units[i];
                int id = SafeUniqueId(unit);
                if (id < bestId)
                {
                    bestId = id;
                    best = unit;
                }
            }

            return best;
        }

        private static GameItem FindAnyMemberHost(CraftingCpuInfo cpu)
        {
            if (cpu == null || cpu.Members == null || cpu.Members.Count == 0)
            {
                return null;
            }

            GameItem best = null;
            int bestId = int.MaxValue;
            for (int i = 0; i < cpu.Members.Count; i++)
            {
                GameItem member = cpu.Members[i];
                int id = SafeUniqueId(member);
                if (id < bestId)
                {
                    bestId = id;
                    best = member;
                }
            }

            return best;
        }

        /// <summary>Reads the live jobs from the deterministic host. Never throws.</summary>
        public static List<CraftingJob> ReadJobs(CraftingCpuInfo cpu)
        {
            List<CraftingJob> jobs = new List<CraftingJob>();
            if (cpu == null)
            {
                return jobs;
            }

            GameItem host = FindHost(cpu);
            if (host == null)
            {
                if (AnyMemberHasJobs(cpu, null))
                {
                    LogStaleHostOnce(cpu, "no crafting unit remains to host its jobs");
                }

                return jobs;
            }

            jobs = ReadJobsFromItem(host);
            if (jobs.Count == 0 && !HasJobTag(host) && AnyMemberHasJobs(cpu, host))
            {
                // The saved host is gone (or no longer the lowest unit); the CPU is a different machine.
                LogStaleHostOnce(cpu, "its job host is gone; other members still carry a stale tag");
            }

            return jobs;
        }

        /// <summary>Reads jobs from every member of the CPU (cancellation must see a merged pair).</summary>
        private static List<CraftingJob> ReadJobsFromMembers(CraftingCpuInfo cpu)
        {
            List<CraftingJob> jobs = new List<CraftingJob>();
            if (cpu == null || cpu.Members == null)
            {
                return jobs;
            }

            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < cpu.Members.Count; i++)
            {
                List<CraftingJob> part = ReadJobsFromItem(cpu.Members[i]);
                for (int j = 0; j < part.Count; j++)
                {
                    CraftingJob job = part[j];
                    if (job != null && !string.IsNullOrEmpty(job.id) && seen.Add(job.id))
                    {
                        jobs.Add(job);
                    }
                }
            }

            return jobs;
        }

        /// <summary>Writes the job list to the host (empty disables the tag on every member).</summary>
        internal static bool WriteJobs(CraftingCpuInfo cpu, List<CraftingJob> jobs)
        {
            if (cpu == null)
            {
                return false;
            }

            if (jobs == null || jobs.Count == 0)
            {
                ClearAllMemberTags(cpu);
                BumpRevision();
                return true;
            }

            GameItem host = FindHost(cpu);
            if (host == null)
            {
                host = FindAnyMemberHost(cpu);
                if (host != null)
                {
                    Log?.Warning("Crafting CPU #" + cpu.Id.ToString(CultureInfo.InvariantCulture) +
                        " has no crafting unit; keeping jobs on the lowest member");
                }
            }

            if (host == null)
            {
                Log?.Warning("Crafting CPU #" + cpu.Id.ToString(CultureInfo.InvariantCulture) +
                    " has no member to store its jobs");
                return false;
            }

            CpuJobsData payload = new CpuJobsData { v = Ae2.JSON_VERSION, jobs = jobs };
            string json = SnapshotCodec.SerializeDto(payload);
            if (string.IsNullOrEmpty(json))
            {
                return false;
            }

            try
            {
                host.ModifyTag(Ae2.AE2_CPU_JOBS, tag => tag.Enable().SetString(json));
            }
            catch (Exception ex)
            {
                Log?.Warning("Crafting CPU #" + cpu.Id.ToString(CultureInfo.InvariantCulture) +
                    " could not write its jobs (" + ex.GetType().Name + ")");
                return false;
            }

            // Exactly one member is the host; a stale tag elsewhere is never live.
            for (int i = 0; i < cpu.Members.Count; i++)
            {
                GameItem member = cpu.Members[i];
                if (!ReferenceEquals(member, host))
                {
                    TryDisableTag(member);
                }
            }

            BumpRevision();
            return true;
        }

        private static void ClearAllMemberTags(CraftingCpuInfo cpu)
        {
            if (cpu == null || cpu.Members == null)
            {
                return;
            }

            for (int i = 0; i < cpu.Members.Count; i++)
            {
                TryDisableTag(cpu.Members[i]);
            }
        }

        private static void TryDisableTag(GameItem item)
        {
            if (item == null || !HasJobTag(item))
            {
                return;
            }

            try
            {
                item.DisableTag(Ae2.AE2_CPU_JOBS);
            }
            catch (Exception)
            {
                // A destroyed member keeps its tags; the host is authoritative anyway.
            }
        }

        private static bool HasJobTag(GameItem item)
        {
            try
            {
                if (item == null || item.state == null || item.state.dict == null)
                {
                    return false;
                }

                return item.state.dict.TryGetValue(Ae2.AE2_CPU_JOBS, out TagState tag) && tag != null &&
                    tag.IsEnabled() && !string.IsNullOrEmpty(tag.GetString());
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool AnyMemberHasJobs(CraftingCpuInfo cpu, GameItem except)
        {
            if (cpu == null || cpu.Members == null)
            {
                return false;
            }

            for (int i = 0; i < cpu.Members.Count; i++)
            {
                GameItem member = cpu.Members[i];
                if (!ReferenceEquals(member, except) && HasJobTag(member))
                {
                    return true;
                }
            }

            return false;
        }

        private static List<CraftingJob> ReadJobsFromItem(GameItem item)
        {
            List<CraftingJob> jobs = new List<CraftingJob>();
            if (item == null)
            {
                return jobs;
            }

            string raw = null;
            bool tagEnabled = false;
            try
            {
                if (item.state != null && item.state.dict != null &&
                    item.state.dict.TryGetValue(Ae2.AE2_CPU_JOBS, out TagState tag) && tag != null)
                {
                    tagEnabled = tag.IsEnabled();
                    raw = tag.GetString();
                }
            }
            catch (Exception)
            {
                return jobs; // a destroyed item has no readable jobs
            }

            if (!tagEnabled || string.IsNullOrEmpty(raw))
            {
                return jobs;
            }

            CpuJobsData data;
            try
            {
                data = SnapshotCodec.DeserializeDto<CpuJobsData>(raw);
            }
            catch (Exception)
            {
                data = null;
            }

            if (data == null || data.v != Ae2.JSON_VERSION || data.jobs == null)
            {
                LogCorruptOnce(item);
                return jobs;
            }

            for (int i = 0; i < data.jobs.Count; i++)
            {
                CraftingJob job = data.jobs[i];
                if (!IsValidJob(job))
                {
                    LogCorruptOnce(item);
                    return new List<CraftingJob>();
                }

                Normalize(job);
                jobs.Add(job);
            }

            return jobs;
        }

        private static bool IsValidJob(CraftingJob job)
        {
            return job != null && !string.IsNullOrEmpty(job.id) && !string.IsNullOrEmpty(job.requestedId) &&
                job.requestedCount > 0 && job.remaining >= 0 && IsKnownState(job.state);
        }

        private static void Normalize(CraftingJob job)
        {
            if (job == null)
            {
                return;
            }

            job.v = Ae2.JSON_VERSION;
            if (job.intermediates == null)
            {
                job.intermediates = new List<JobStack>();
            }

            for (int i = job.intermediates.Count - 1; i >= 0; i--)
            {
                JobStack stack = job.intermediates[i];
                if (stack == null || string.IsNullOrEmpty(stack.id) || stack.count <= 0)
                {
                    job.intermediates.RemoveAt(i);
                }
            }

            if (job.remaining < 0)
            {
                job.remaining = 0;
            }

            if (job.providerUid <= 0)
            {
                job.providerUid = 0;
                job.providerSlot = 0;
                job.providerCollected = 0;
                if (job.waitingFor < 0)
                {
                    job.waitingFor = 0;
                }
            }
            else
            {
                if (job.providerSlot < 0)
                {
                    job.providerSlot = 0;
                }

                if (job.providerCollected < 0)
                {
                    job.providerCollected = 0;
                }

                if (job.waitingFor < 0)
                {
                    job.waitingFor = 0;
                }

                if (job.waitingFor > job.requestedCount)
                {
                    job.waitingFor = job.requestedCount;
                }
            }
        }

        private static void LogCorruptOnce(GameItem item)
        {
            int id = SafeUniqueId(item);
            if (id != 0 && !CorruptLogged.Add(id))
            {
                return;
            }

            CorruptPayloadLogCount++;
            Log?.Warning("AE2_CPU_JOBS on item #" + id.ToString(CultureInfo.InvariantCulture) +
                " is corrupt or has an unknown version; treating the CPU as having no jobs");
        }

        private static void LogStaleHostOnce(CraftingCpuInfo cpu, string detail)
        {
            if (cpu == null || !StaleHostLogged.Add(cpu.Id))
            {
                return;
            }

            Log?.Warning("Crafting CPU #" + cpu.Id.ToString(CultureInfo.InvariantCulture) + ": " +
                detail + "; treating it as having no jobs");
        }

        // pattern index

        private sealed class PatternMatch
        {
            public PatternData Data;
            public string Json;
            public GameItem Provider;
            public int ProviderUid;
            public int ProviderSlot;
            public bool IsCrafting;
            public int PrimaryCount;
            public bool HasFluid;
        }

        /// <summary>
        /// Finds the pattern that produces <paramref name="outputId"/>. Crafting patterns win over
        /// processing patterns so a single-step recipe is executed in the CPU when both exist; among
        /// equal kinds the first provider/slot in the deterministic provider order wins.
        /// </summary>
        private static bool TryFindPattern(IReadOnlyList<GameItem> candidates, string outputId,
            out PatternMatch match)
        {
            match = null;
            if (candidates == null || string.IsNullOrEmpty(outputId))
            {
                return false;
            }

            List<GameItem> providers = ProviderLogic.FindProviders(candidates);
            PatternMatch processing = null;

            for (int p = 0; p < providers.Count; p++)
            {
                GameItem provider = providers[p];
                if (!PatternProvider.TryGetSlots(provider, out List<ProviderSlotInventory> slots))
                {
                    continue;
                }

                for (int s = 0; s < slots.Count; s++)
                {
                    ProviderSlotInventory slot = slots[s];
                    if (slot == null || slot.Kind != ProviderSlotKind.Pattern)
                    {
                        continue;
                    }

                    GameItem pattern = SafeChild(slot);
                    PatternReadResult read = PatternDataCodec.Read(pattern);
                    if (read == null || read.IsCorrupt || !read.HasData || read.Data == null)
                    {
                        continue;
                    }

                    PatternData data = read.Data;
                    if (!PatternDataCodec.Validate(data, out _))
                    {
                        continue;
                    }

                    bool crafting = string.Equals(data.kind, Ae2.PATTERN_KIND_CRAFTING,
                        StringComparison.Ordinal);
                    if (!crafting && !string.Equals(data.kind, Ae2.PATTERN_KIND_PROCESSING,
                        StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (!TryPrimaryItemOutput(data, out string primaryId, out int primaryCount))
                    {
                        continue;
                    }

                    if (!string.Equals(primaryId, outputId, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    PatternMatch candidate = new PatternMatch
                    {
                        Data = data,
                        Json = PatternDataCodec.Serialize(data),
                        Provider = provider,
                        ProviderUid = SafeUniqueId(provider),
                        ProviderSlot = slot.Index,
                        IsCrafting = crafting,
                        PrimaryCount = primaryCount,
                        HasFluid = HasFluidLine(data),
                    };

                    if (crafting)
                    {
                        match = candidate;
                        return true;
                    }

                    if (processing == null)
                    {
                        processing = candidate;
                    }
                }
            }

            match = processing;
            return match != null;
        }

        private static bool TryPrimaryItemOutput(PatternData data, out string outputId, out int count)
        {
            outputId = null;
            count = 0;
            if (data == null || data.outputs == null || data.outputs.Count == 0)
            {
                return false;
            }

            int primary = PatternDataCodec.PrimaryIndex(data);
            StackSpec best = null;
            for (int i = 0; i < data.outputs.Count; i++)
            {
                StackSpec spec = data.outputs[i];
                if (spec == null || string.IsNullOrEmpty(spec.id) ||
                    !string.IsNullOrEmpty(spec.fluid) || spec.n <= 0)
                {
                    continue;
                }

                if (i == primary)
                {
                    best = spec;
                    break;
                }

                if (best == null)
                {
                    best = spec;
                }
            }

            if (best == null)
            {
                return false;
            }

            outputId = best.id;
            count = best.n;
            return true;
        }

        private static bool HasFluidLine(PatternData data)
        {
            if (data == null)
            {
                return false;
            }

            if (data.inputs != null)
            {
                foreach (StackSpec spec in data.inputs)
                {
                    if (spec != null && !string.IsNullOrEmpty(spec.fluid))
                    {
                        return true;
                    }
                }
            }

            if (data.outputs != null)
            {
                foreach (StackSpec spec in data.outputs)
                {
                    if (spec != null && !string.IsNullOrEmpty(spec.fluid))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        // submit

        /// <summary>Submits a job against the shop's providers and CPUs (craft window, auto CPU).</summary>
        public static JobSubmitResult Submit(string requestedId, int count)
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                return Error(Ae2.UI_JOB_ERROR_NO_SAVE_KEY, null);
            }

            IReadOnlyList<GameItem> candidates;
            try
            {
                candidates = PlayerStore.Instance.FindAllItem();
            }
            catch (Exception)
            {
                return Error(Ae2.UI_JOB_ERROR_NO_SAVE_KEY, null);
            }

            if (!NetworkPower.IsOnline(candidates))
            {
                return Error(Ae2.UI_POWER_OFFLINE_ERROR_KEY, null);
            }

            return SubmitCore(requestedId, count, candidates, NetworkStorage.Current, true);
        }

        /// <summary>Test seam: submit against explicit fixtures and never wake the production ticker.</summary>
        internal static JobSubmitResult SubmitForTest(string requestedId, int count,
            IReadOnlyList<GameItem> candidates)
        {
            return SubmitCore(requestedId, count, candidates, null, false);
        }

        /// <summary>test seam: submit with explicit fixture network for recursive </summary>
        internal static JobSubmitResult SubmitForTest(string requestedId, int count,
            IReadOnlyList<GameItem> candidates, NetworkStorage network, int targetCpuId = 0)
        {
            return SubmitCore(requestedId, count, candidates, network, false, targetCpuId);
        }

        /// <summary>
        /// Submits to one specific CPU (the second confirm of the craft window). Eligibility is
        /// re-evaluated here, so a went stale (member removed, capacity changed) fails with
        /// a localized reason instead of writing a job that cannot run.
        /// </summary>
        public static JobSubmitResult SubmitToCpu(string requestedId, int count, int cpuId)
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                return Error(Ae2.UI_JOB_ERROR_NO_SAVE_KEY, null);
            }

            if (cpuId == 0)
            {
                return Error(Ae2.UI_JOB_ERROR_NO_CPU_KEY, null);
            }

            IReadOnlyList<GameItem> candidates;
            try
            {
                candidates = PlayerStore.Instance.FindAllItem();
            }
            catch (Exception)
            {
                return Error(Ae2.UI_JOB_ERROR_NO_SAVE_KEY, null);
            }

            if (!NetworkPower.IsOnline(candidates))
            {
                return Error(Ae2.UI_POWER_OFFLINE_ERROR_KEY, null);
            }

            return SubmitCore(requestedId, count, candidates, NetworkStorage.Current, true, cpuId);
        }

        /// <summary>
        /// Builds the recursive crafting by the two-step craft window .
        /// Holds only ids, counts and CPU ids (no live item references).
        /// </summary>
        public static CraftingPlan BuildPlan(string requestedId, int count)
        {
            CraftingPlan plan = new CraftingPlan
            {
                RequestedId = requestedId ?? string.Empty,
                RequestedCount = count,
            };

            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                plan.ErrorKey = Ae2.UI_JOB_ERROR_NO_SAVE_KEY;
                return plan;
            }

            IReadOnlyList<GameItem> candidates;
            try
            {
                candidates = PlayerStore.Instance.FindAllItem();
            }
            catch (Exception)
            {
                plan.ErrorKey = Ae2.UI_JOB_ERROR_NO_SAVE_KEY;
                return plan;
            }

            return CraftingPlanner.BuildPlan(requestedId, count, candidates, NetworkStorage.Current, true);
        }

        /// <summary>test seam: builds a recursive explicit fixtures.</summary>
        internal static CraftingPlan BuildPlanForTest(string requestedId, int count,
            IReadOnlyList<GameItem> candidates, NetworkStorage network)
        {
            return CraftingPlanner.BuildPlan(requestedId, count, candidates, network, true);
        }

        internal static bool EvaluateCpuForPeak(CraftingCpuInfo cpu, long peak, out int used,
            out string reasonKey)
        {
            return EvaluateCpuForJob(cpu, peak, out used, out reasonKey);
        }

        internal static string ValidateProcessingPatternAvailability(int providerUid, int providerSlot,
            string canonicalJson, IReadOnlyList<GameItem> candidates, List<CraftingCpuInfo> cpus)
        {
            GameItem provider = ProviderLogic.FindProviderByUniqueId(candidates, providerUid);
            PatternMatch probe = new PatternMatch
            {
                Json = canonicalJson,
                Provider = provider,
                ProviderUid = providerUid,
                ProviderSlot = providerSlot,
                IsCrafting = false,
            };
            return TrySelectProcessingProvider(candidates, probe, cpus, out _, out string err) ? null : err;
        }

        private static int ClampToInt(long value)
        {
            if (value <= 0)
            {
                return 0;
            }

            return value > int.MaxValue ? int.MaxValue : (int)value;
        }

        /// <summary>
        /// Whether one CPU can accept a job with the given peak reservation. Returns the reason key
        /// (already localized by the caller) when it cannot. Shared by the and target
        /// submits so the displayed list and the write path can never disagree.
        /// </summary>
        private static bool EvaluateCpuForJob(CraftingCpuInfo cpu, long peak, out int used,
            out string reasonKey)
        {
            used = 0;
            reasonKey = null;
            if (cpu == null)
            {
                reasonKey = Ae2.UI_JOB_ERROR_NO_CPU_KEY;
                return false;
            }

            if (cpu.Units == null || cpu.Units.Count == 0 || cpu.CapacityUnits <= 0)
            {
                reasonKey = Ae2.UI_JOB_ERROR_NO_CPU_KEY;
                return false;
            }

            List<CraftingJob> jobs = ReadJobs(cpu);
            bool failed = false;
            bool busy = false;
            for (int i = 0; i < jobs.Count; i++)
            {
                CraftingJob existing = jobs[i];
                used = SaturatingAdd(used, ReservedUnits(existing));
                if (string.Equals(existing.state, STATE_FAILED, StringComparison.Ordinal))
                {
                    failed = true;
                }
                else if (IsActiveState(existing.state))
                {
                    busy = true;
                }
            }

            if (failed)
            {
                reasonKey = Ae2.UI_JOB_ERROR_CPU_FAILED_KEY;
                return false;
            }

            if (busy)
            {
                reasonKey = Ae2.UI_JOB_ERROR_CPU_BUSY_KEY;
                return false;
            }

            if ((long)cpu.CapacityUnits - used < peak)
            {
                reasonKey = Ae2.UI_JOB_ERROR_CAPACITY_KEY;
                return false;
            }

            return true;
        }

        /// <summary>
        /// A processing job needs a live provider slot with the exact pattern and a machine, and no
        /// other active job may own that slot. Returns a localization key, or null when usable.
        /// </summary>
        private static string ValidateProcessingProvider(PatternMatch match, List<CraftingCpuInfo> cpus)
        {
            if (match == null || match.Provider == null || match.ProviderUid == 0 ||
                match.ProviderSlot < 0)
            {
                return Ae2.UI_JOB_ERROR_NO_PROVIDER_KEY;
            }

            if (!ProviderLogic.SlotMatchesPattern(match.Provider, match.ProviderSlot, match.Json))
            {
                return Ae2.UI_JOB_ERROR_NO_PROVIDER_KEY;
            }

            if (PatternProvider.GetMachine(match.Provider) == null)
            {
                return Ae2.UI_JOB_ERROR_PROVIDER_NO_MACHINE_KEY;
            }

            if (ProviderLogic.TryReadSlotState(match.Provider, match.ProviderSlot,
                    out ProviderSlotState slot) && slot != null &&
                string.Equals(slot.state, Ae2.PROVIDER_STATE_WAITING, StringComparison.Ordinal))
            {
                return Ae2.UI_JOB_ERROR_PROVIDER_BUSY_KEY;
            }

            if (slot != null &&
                string.Equals(slot.state, Ae2.PROVIDER_STATE_ERROR, StringComparison.Ordinal))
            {
                return ProviderErrorKey(slot.error);
            }

            if (ProviderSlotClaimed(cpus, match.ProviderUid, match.ProviderSlot))
            {
                return Ae2.UI_JOB_ERROR_PROVIDER_BUSY_KEY;
            }

            return null;
        }

        private static string ProviderErrorKey(string providerError)
        {
            if (string.Equals(providerError, Ae2.PROVIDER_ERROR_NO_MACHINE, StringComparison.Ordinal))
            {
                return Ae2.UI_JOB_ERROR_PROVIDER_NO_MACHINE_KEY;
            }

            if (string.Equals(providerError, Ae2.PROVIDER_ERROR_TIMEOUT, StringComparison.Ordinal))
            {
                return Ae2.UI_JOB_ERROR_PROVIDER_TIMEOUT_KEY;
            }

            if (string.Equals(providerError, Ae2.PROVIDER_ERROR_MISSING_INPUT, StringComparison.Ordinal) ||
                string.Equals(providerError, Ae2.PROVIDER_ERROR_MACHINE_REJECTED,
                    StringComparison.Ordinal) ||
                string.Equals(providerError, Ae2.PROVIDER_ERROR_RESTORE, StringComparison.Ordinal))
            {
                return Ae2.UI_JOB_ERROR_PROVIDER_INPUT_KEY;
            }

            return Ae2.UI_JOB_ERROR_PROVIDER_FAILED_KEY;
        }

        private static bool ProviderSlotClaimed(List<CraftingCpuInfo> cpus, int providerUid,
            int providerSlot, string excludeJobId = null)
        {
            if (cpus == null || providerUid == 0)
            {
                return false;
            }

            for (int c = 0; c < cpus.Count; c++)
            {
                List<CraftingJob> jobs = ReadJobs(cpus[c]);
                for (int i = 0; i < jobs.Count; i++)
                {
                    CraftingJob job = jobs[i];
                    if (job == null || !IsActiveState(job.state))
                    {
                        continue;
                    }

                    if (!string.IsNullOrEmpty(excludeJobId) &&
                        string.Equals(job.id, excludeJobId, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (job.providerUid == providerUid && job.providerSlot == providerSlot)
                    {
                        return true;
                    }

                    if (job.steps != null)
                    {
                        for (int s = 0; s < job.steps.Count; s++)
                        {
                            JobStep st = job.steps[s];
                            if (st != null && st.waitingFor > 0 &&
                                st.providerUid == providerUid && st.providerSlot == providerSlot)
                            {
                                return true;
                            }
                        }
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// True when any live CPU has an active crafting job claiming <paramref name="slotIndex"/> on
        /// <paramref name="provider"/>. Used by PatternProvider.ClearErrors to rescue orphaned waiting
        /// slots without disturbing running jobs. Never throws.
        /// </summary>
        internal static bool IsProviderSlotClaimedLive(GameItem provider, int slotIndex)
        {
            if (provider == null || slotIndex < 0 || PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                return false;
            }

            try
            {
                int uid = SafeUniqueId(provider);
                if (uid == 0)
                {
                    return false;
                }

                IReadOnlyList<GameItem> candidates = PlayerStore.Instance.FindAllItem();
                if (candidates == null)
                {
                    return false;
                }

                List<CraftingCpuInfo> cpus = CraftingCpu.FindCpus(candidates);
                return ProviderSlotClaimed(cpus, uid, slotIndex);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Maps each provider uniqueId to the set of pattern slot indices currently claimed by an
        /// active crafting job (single-step or multi-step). Used by ProviderTicker so idle slots
        /// without an active job are never auto-re-pushed between nights.
        /// </summary>
        internal static Dictionary<int, HashSet<int>> CollectActiveProviderSlots(
            IReadOnlyList<GameItem> candidates)
        {
            Dictionary<int, HashSet<int>> claimed = new Dictionary<int, HashSet<int>>();
            if (candidates == null)
            {
                return claimed;
            }

            List<CraftingCpuInfo> cpus = CraftingCpu.FindCpus(candidates);
            for (int c = 0; c < cpus.Count; c++)
            {
                List<CraftingJob> jobs = ReadJobs(cpus[c]);
                for (int i = 0; i < jobs.Count; i++)
                {
                    CraftingJob job = jobs[i];
                    if (job == null || !IsActiveState(job.state))
                    {
                        continue;
                    }

                    if (!IsMultiStep(job))
                    {
                        if (job.providerUid != 0 && job.providerSlot >= 0)
                        {
                            AddClaimedSlot(claimed, job.providerUid, job.providerSlot);
                        }
                    }
                    else if (job.steps != null)
                    {
                        for (int s = 0; s < job.steps.Count; s++)
                        {
                            JobStep st = job.steps[s];
                            if (st != null && !st.isCrafting && st.waitingFor > 0 &&
                                st.providerUid != 0 && st.providerSlot >= 0)
                            {
                                AddClaimedSlot(claimed, st.providerUid, st.providerSlot);
                            }
                        }
                    }
                }
            }

            return claimed;
        }

        private static void AddClaimedSlot(Dictionary<int, HashSet<int>> claimed, int providerUid,
            int slotIndex)
        {
            if (!claimed.TryGetValue(providerUid, out HashSet<int> slots))
            {
                slots = new HashSet<int>();
                claimed[providerUid] = slots;
            }

            slots.Add(slotIndex);
        }

        private static bool IsUnclaimedWaitingSlot(IReadOnlyList<GameItem> candidates, GameItem provider,
            int providerUid, int slotIndex, string excludeJobId)
        {
            if (provider == null || slotIndex < 0 || slotIndex >= Ae2.ProviderPatternSlots)
            {
                return false;
            }

            if (!ProviderLogic.TryReadSlotState(provider, slotIndex, out ProviderSlotState ps) ||
                ps == null ||
                !string.Equals(ps.state, Ae2.PROVIDER_STATE_WAITING, StringComparison.Ordinal))
            {
                return false;
            }

            if (candidates == null || providerUid == 0)
            {
                return true;
            }

            List<CraftingCpuInfo> cpus = CraftingCpu.FindCpus(candidates);
            return !ProviderSlotClaimed(cpus, providerUid, slotIndex, excludeJobId);
        }

        /// <summary>
        /// The pattern index returns the first provider with a matching pattern. If that slot has no
        /// machine, is busy, or is in error, another provider may hold the exact same canonical
        /// pattern. Only processing jobs are re-routed; crafting patterns stay CPU-executed.
        /// Returns false when no provider can serve the pattern and sets the first refusal key.
        /// </summary>
        private static bool TrySelectProcessingProvider(IReadOnlyList<GameItem> candidates,
            PatternMatch match, List<CraftingCpuInfo> cpus, out PatternMatch selected, out string errorKey)
        {
            selected = match;
            errorKey = ValidateProcessingProvider(match, cpus);
            if (errorKey == null)
            {
                return true;
            }

            if (match == null || candidates == null || string.IsNullOrEmpty(match.Json))
            {
                return false;
            }

            List<GameItem> providers = ProviderLogic.FindProviders(candidates);
            for (int p = 0; p < providers.Count; p++)
            {
                GameItem provider = providers[p];
                if (provider == null ||
                    !PatternProvider.TryGetSlots(provider, out List<ProviderSlotInventory> slots))
                {
                    continue;
                }

                for (int s = 0; s < slots.Count; s++)
                {
                    ProviderSlotInventory slot = slots[s];
                    if (slot == null || slot.Kind != ProviderSlotKind.Pattern ||
                        !ProviderLogic.SlotMatchesPattern(provider, slot.Index, match.Json))
                    {
                        continue;
                    }

                    PatternMatch alternative = new PatternMatch
                    {
                        Data = match.Data,
                        Json = match.Json,
                        Provider = provider,
                        ProviderUid = SafeUniqueId(provider),
                        ProviderSlot = slot.Index,
                        IsCrafting = false,
                        PrimaryCount = match.PrimaryCount,
                        HasFluid = match.HasFluid,
                    };
                    if (ValidateProcessingProvider(alternative, cpus) == null)
                    {
                        selected = alternative;
                        errorKey = null;
                        return true;
                    }
                }
            }

            return false;
        }

        private static JobSubmitResult SubmitCore(string requestedId, int count,
            IReadOnlyList<GameItem> candidates, NetworkStorage network, bool notifyProvider,
            int targetCpuId = 0)
        {
            if (string.IsNullOrEmpty(requestedId) || count <= 0 || count > MaxRequestedCount)
            {
                return Error(Ae2.UI_JOB_ERROR_QTY_KEY, null);
            }

            // when a network view is supplied (live gameplay or tests), build the
            // recursive Multi-step chains (or fatal cycle/depth errors) go through the
            // recursive engine; single-step jobs fall through to preserve exact semantics.
            if (network != null)
            {
                CraftingPlan plan = CraftingPlanner.BuildPlan(requestedId, count, candidates, network,
                    evaluateCpus: false);
                if (plan != null && !plan.Ok)
                {
                    return Error(plan.ErrorKey ?? Ae2.UI_JOB_ERROR_UNKNOWN_KEY, plan.CycleDetail);
                }

                if (plan != null && plan.IsRecursive)
                {
                    return SubmitMultiStepPlan(plan, candidates, notifyProvider, targetCpuId);
                }
            }

            if (!TryFindPattern(candidates, requestedId, out PatternMatch match) || match.Data == null)
            {
                return Error(Ae2.UI_JOB_ERROR_NO_PATTERN_KEY, null);
            }

            if (match.HasFluid)
            {
                return Error(Ae2.UI_JOB_ERROR_FLUID_KEY, null);
            }

            PatternInfo patternInfo = ParsePattern(match.Json);
            if (!patternInfo.Valid || patternInfo.PrimaryCount <= 0)
            {
                return Error(Ae2.UI_JOB_ERROR_PATTERN_KEY, null);
            }

            int steps = StepsFor(count, patternInfo.PrimaryCount);
            if (steps <= 0)
            {
                return Error(Ae2.UI_JOB_ERROR_QTY_KEY, null);
            }

            long peak = PeakReservation(steps, patternInfo.TotalOutputUnits, count);
            if (peak > int.MaxValue)
            {
                peak = int.MaxValue;
            }

            List<CraftingCpuInfo> cpus = CraftingCpu.FindCpus(candidates);
            int providerBaseline = 0;
            if (!match.IsCrafting)
            {
                if (!TrySelectProcessingProvider(candidates, match, cpus,
                        out PatternMatch selectedProvider, out string providerError))
                {
                    return Error(providerError ?? Ae2.UI_JOB_ERROR_NO_PROVIDER_KEY, null);
                }

                match = selectedProvider;

                // The provider keeps a cumulative primary-output counter per slot. Start from its
                // current value so output produced for an earlier job can never finish this one.
                if (ProviderLogic.TryReadSlotState(match.Provider, match.ProviderSlot,
                        out ProviderSlotState baseline) && baseline != null)
                {
                    providerBaseline = Math.Max(0, baseline.primaryCollected);
                }
            }

            CraftingCpuInfo accepted = null;
            int acceptedUsed = 0;
            bool sawCpu = false;
            bool sawUnit = false;
            bool sawFailed = false;
            bool sawBusy = false;
            bool sawCapacity = false;

            if (targetCpuId != 0)
            {
                // The craft window's second confirm names one CPU. Its reason must be reported
                // directly; the aggregate "first eligible CPU" path below would be misleading.
                CraftingCpuInfo target = FindCpuById(cpus, targetCpuId);
                if (target == null)
                {
                    return Error(Ae2.UI_JOB_ERROR_NO_CPU_KEY, null);
                }

                if (!EvaluateCpuForJob(target, peak, out acceptedUsed, out string reasonKey))
                {
                    return Error(reasonKey, null);
                }

                accepted = target;
            }
            else
            {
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
                    List<CraftingJob> jobs = ReadJobs(cpu);
                    int used = 0;
                    bool failed = false;
                    bool busy = false;
                    for (int j = 0; j < jobs.Count; j++)
                    {
                        CraftingJob existing = jobs[j];
                        used = SaturatingAdd(used, ReservedUnits(existing));
                        if (string.Equals(existing.state, STATE_FAILED, StringComparison.Ordinal))
                        {
                            failed = true;
                        }
                        else if (IsActiveState(existing.state))
                        {
                            busy = true;
                        }
                    }

                    if (failed)
                    {
                        sawFailed = true;
                        continue;
                    }

                    if (busy)
                    {
                        sawBusy = true;
                        continue;
                    }

                    long free = (long)cpu.CapacityUnits - used;
                    if (free < peak)
                    {
                        sawCapacity = true;
                        continue;
                    }

                    accepted = cpu;
                    acceptedUsed = used;
                    break;
                }
            }

            if (accepted == null)
            {
                if (!sawCpu || !sawUnit)
                {
                    return Error(Ae2.UI_JOB_ERROR_NO_CPU_KEY, null);
                }

                if (sawFailed)
                {
                    return Error(Ae2.UI_JOB_ERROR_CPU_FAILED_KEY, null);
                }

                if (sawCapacity)
                {
                    return Error(Ae2.UI_JOB_ERROR_CAPACITY_KEY, null);
                }

                if (sawBusy)
                {
                    return Error(Ae2.UI_JOB_ERROR_CPU_BUSY_KEY, null);
                }

                return Error(Ae2.UI_JOB_ERROR_NO_CPU_KEY, null);
            }

            int day = ProviderLogic.CurrentDay();
            CraftingJob job = new CraftingJob
            {
                v = Ae2.JSON_VERSION,
                id = NewJobId(accepted, day, requestedId),
                requestedId = requestedId,
                requestedCount = count,
                state = match.IsCrafting ? STATE_RUNNING : STATE_QUEUED,
                patternJson = match.Json,
                remaining = steps,
                intermediates = new List<JobStack>(),
                error = null,
                createdDay = day,
                cpuIdHash = accepted.Id,
                providerUid = match.IsCrafting ? 0 : match.ProviderUid,
                providerSlot = match.IsCrafting ? 0 : match.ProviderSlot,
                waitingFor = match.IsCrafting ? 0 : count,
                providerCollected = match.IsCrafting ? 0 : providerBaseline,
            };

            List<CraftingJob> stored = ReadJobs(accepted);
            stored.Add(job);
            if (!WriteJobs(accepted, stored))
            {
                return Error(Ae2.UI_JOB_ERROR_WRITE_KEY, null);
            }

            // Processing patterns are dispatched to the provider that owns the pattern. The job
            // stays queued until that provider's push/pull cycle collects primary output into the
            // network; RunTick credits the provider's cumulative counter and completes the job.
            // Crafting patterns execute inside the CPU, but the request still goes to the provider
            // that owns the pattern (the provider simply leaves a crafting slot idle), so the shared
            // ticker wakes for both kinds through the same path.
            if (notifyProvider)
            {
                try
                {
                    if (match.Provider != null)
                    {
                        ProviderTicker.NotifyTerminalRequest(match.Provider);
                    }
                    else
                    {
                        ProviderTicker.Wake();
                    }
                }
                catch (Exception)
                {
                    // The next night/open wakes the ticker again.
                }
            }

            Log?.Log("Crafting job " + job.id + " submitted to CPU #" +
                accepted.Id.ToString(CultureInfo.InvariantCulture) + " for " + count.ToString(
                    CultureInfo.InvariantCulture) + " x '" + requestedId + "' (" +
                (match.IsCrafting ? "crafting" : "processing") + ") " + DescribePattern(match.Json) +
                " provider=#" + match.ProviderUid.ToString(CultureInfo.InvariantCulture) +
                "/slot" + match.ProviderSlot.ToString(CultureInfo.InvariantCulture) +
                (match.IsCrafting
                    ? string.Empty
                    : " machine=" + SafeIdentifier(PatternProvider.GetMachine(match.Provider))));

            return new JobSubmitResult
            {
                Ok = true,
                Job = job,
                Cpu = accepted,
                Used = SaturatingAdd(acceptedUsed, (int)peak),
                Capacity = accepted.CapacityUnits,
            };
        }

        private static JobSubmitResult Error(string key, string detail)
        {
            return new JobSubmitResult { Ok = false, ErrorKey = key, Detail = detail, Job = null, Cpu = null };
        }

        private static string NewJobId(CraftingCpuInfo cpu, int day, string requestedId)
        {
            // Session-unique and readable; collisions with a stored done job are skipped.
            List<CraftingJob> existing = ReadJobs(cpu);
            for (int attempt = 0; attempt < 1000; attempt++)
            {
                nextSerial++;
                string id = "job-" + ((uint)cpu.Id).ToString("x8", CultureInfo.InvariantCulture) + "-" +
                    day.ToString(CultureInfo.InvariantCulture) + "-" +
                    nextSerial.ToString(CultureInfo.InvariantCulture);
                bool used = false;
                for (int i = 0; i < existing.Count; i++)
                {
                    if (string.Equals(existing[i].id, id, StringComparison.Ordinal))
                    {
                        used = true;
                        break;
                    }
                }

                if (!used)
                {
                    return id;
                }
            }

            return "job-" + ((uint)cpu.Id).ToString("x8", CultureInfo.InvariantCulture) + "-" +
                nextSerial.ToString(CultureInfo.InvariantCulture);
        }

        // capacity

        private static int StepsFor(int requestedCount, int primaryCount)
        {
            if (primaryCount <= 0)
            {
                return 0;
            }

            long steps = ((long)requestedCount + primaryCount - 1L) / primaryCount;
            return steps > int.MaxValue ? int.MaxValue : (int)steps;
        }

        private static long PeakReservation(int steps, int perStepOutputUnits, int requestedCount)
        {
            long perStep = Math.Max(0, perStepOutputUnits);
            return perStep * Math.Max(0, steps) + Math.Max(0, requestedCount);
        }

        /// <summary>
        /// Capacity a live job holds. Active jobs reserve every unit they will still produce (so the
        /// amount is constant during execution); terminal jobs reserve only the outputs still held.
        /// </summary>
        internal static int ReservedUnits(CraftingJob job)
        {
            if (job == null)
            {
                return 0;
            }

            if (IsMultiStep(job))
            {
                return MultiStepReservedUnits(job);
            }

            int intermediates = SumIntermediates(job);
            if (!IsActiveState(job.state))
            {
                return intermediates;
            }

            PatternInfo info = ParsePattern(job.patternJson);
            long remainingOutputs = (long)Math.Max(0, job.remaining) * Math.Max(1, info.TotalOutputUnits);
            long total = intermediates + remainingOutputs + Math.Max(0, job.requestedCount);
            if (total > int.MaxValue)
            {
                total = int.MaxValue;
            }

            return (int)total;
        }

        /// <summary>Used/total capacity for a CPU, for the 合成 page status line.</summary>
        public static void CapacityUsage(CraftingCpuInfo cpu, out int used, out int total)
        {
            used = 0;
            total = cpu != null ? Math.Max(0, cpu.CapacityUnits) : 0;
            if (cpu == null)
            {
                return;
            }

            List<CraftingJob> jobs = ReadJobs(cpu);
            for (int i = 0; i < jobs.Count; i++)
            {
                used = SaturatingAdd(used, ReservedUnits(jobs[i]));
            }

            if (used > total)
            {
                used = total;
            }
        }

        private static int SumIntermediates(CraftingJob job)
        {
            if (job == null || job.intermediates == null)
            {
                return 0;
            }

            int total = 0;
            for (int i = 0; i < job.intermediates.Count; i++)
            {
                JobStack stack = job.intermediates[i];
                if (stack != null && stack.count > 0)
                {
                    total = SaturatingAdd(total, stack.count);
                }
            }

            return total;
        }

        // tick / execution

        /// <summary>
        /// One job tick. Returns true while any job still needs a tick (running, or a terminal job
        /// whose outputs are still blocked). Called from ProviderTicker's 1-second coroutine.
        /// </summary>
        internal static bool RunTick(IReadOnlyList<GameItem> candidates, NetworkStorage network, ModLog log,
            int day, bool notifyProviders = true)
        {
            if (candidates == null || SaveManager.IsDecoding)
            {
                return false;
            }

            if (network == null)
            {
                // No network view: never fail jobs because "0 items" is indistinguishable from
                // "no storage"; keep the ticker alive while a job is active.
                return HasPendingWork(candidates);
            }

            List<CraftingCpuInfo> cpus = CraftingCpu.FindCpus(candidates);
            bool pending = false;
            bool inventoryChanged = false;

            for (int c = 0; c < cpus.Count; c++)
            {
                CraftingCpuInfo cpu = cpus[c];
                List<CraftingJob> jobs = ReadJobs(cpu);
                if (jobs.Count == 0)
                {
                    continue;
                }

                bool dirty = false;
                for (int i = 0; i < jobs.Count; i++)
                {
                    CraftingJob job = jobs[i];
                    if (job == null)
                    {
                        continue;
                    }

                    // recursive multi-step jobs run through AdvanceMultiStepJob.
                    if (IsMultiStep(job))
                    {
                        if (IsActiveState(job.state))
                        {
                            bool stillPending = AdvanceMultiStepJob(candidates, cpus, cpu, job, network,
                                log, notifyProviders, out bool multiChanged, out bool multiInvChanged);
                            if (multiChanged)
                            {
                                dirty = true;
                            }

                            if (multiInvChanged)
                            {
                                inventoryChanged = true;
                            }

                            if (stillPending)
                            {
                                pending = true;
                            }
                        }

                        if (string.Equals(job.state, STATE_DONE, StringComparison.Ordinal) &&
                            job.intermediates != null && job.intermediates.Count > 0)
                        {
                            DeliverIntermediates(job, network);
                            inventoryChanged = true;
                            job.error = job.intermediates.Count > 0 ? ERROR_OUTPUT_BLOCKED : null;
                            dirty = true;
                        }
                        else if (string.Equals(job.state, STATE_FAILED, StringComparison.Ordinal) &&
                            job.intermediates != null && job.intermediates.Count > 0)
                        {
                            DeliverIntermediates(job, network);
                            inventoryChanged = true;
                            dirty = true;
                        }
                        else if (string.Equals(job.state, STATE_CANCELLED, StringComparison.Ordinal))
                        {
                            if (job.intermediates != null && job.intermediates.Count > 0)
                            {
                                DeliverIntermediates(job, network);
                                dirty = true;
                            }

                            if (job.intermediates == null || job.intermediates.Count == 0)
                            {
                                jobs.RemoveAt(i);
                                i--;
                                dirty = true;
                                continue;
                            }
                        }

                        if (IsActiveState(job.state) ||
                            (job.intermediates != null && job.intermediates.Count > 0))
                        {
                            pending = true;
                        }

                        continue;
                    }

                    PatternInfo info = ParsePattern(job.patternJson);
                    if (!info.Valid)
                    {
                        if (IsActiveState(job.state))
                        {
                            FailJob(job, ERROR_PATTERN, network, log);
                            dirty = true;
                        }

                        continue;
                    }

                    if (!info.IsCrafting)
                    {
                        if (IsActiveState(job.state))
                        {
                            bool waiting = AdvanceProcessingJob(candidates, job, network, log,
                                notifyProviders, out bool changed);
                            if (changed)
                            {
                                dirty = true;
                            }

                            if (waiting)
                            {
                                pending = true;
                            }
                        }

                        // Processing jobs hold no CPU intermediates. Cancelled ones still fall through
                        // to the common cleanup that removes them once nothing is held.
                        if (!string.Equals(job.state, STATE_CANCELLED, StringComparison.Ordinal))
                        {
                            continue;
                        }
                    }
                    else if (string.Equals(job.state, STATE_QUEUED, StringComparison.Ordinal))
                    {
                        job.state = STATE_RUNNING; // resumed crafting job from a save
                        dirty = true;
                    }

                    if (string.Equals(job.state, STATE_RUNNING, StringComparison.Ordinal))
                    {
                        if (job.remaining <= 0)
                        {
                            job.state = STATE_DONE;
                            dirty = true;
                        }
                        else
                        {
                            int steps = 0;
                            while (steps < cpu.Parallelism && job.remaining > 0 &&
                                string.Equals(job.state, STATE_RUNNING, StringComparison.Ordinal))
                            {
                                if (!ExecuteStep(cpu, job, info, network, out string error))
                                {
                                    FailJob(job, error, network, log);
                                    dirty = true;
                                    break;
                                }

                                steps++;
                            }

                            if (steps > 0)
                            {
                                dirty = true;
                                inventoryChanged = true;
                                log?.Log("Crafting job " + job.id + ": " +
                                    CompletedUnits(job).ToString(CultureInfo.InvariantCulture) + "/" +
                                    job.requestedCount.ToString(CultureInfo.InvariantCulture) +
                                    " units done, remaining=" + job.remaining.ToString(
                                        CultureInfo.InvariantCulture) + " (steps this tick=" +
                                    steps.ToString(CultureInfo.InvariantCulture) + ")");
                            }

                            if (job.remaining <= 0 &&
                                string.Equals(job.state, STATE_RUNNING, StringComparison.Ordinal))
                            {
                                job.state = STATE_DONE;
                                dirty = true;
                                DeliverIntermediates(job, network);
                                inventoryChanged = true;
                                job.error = job.intermediates.Count > 0 ? ERROR_OUTPUT_BLOCKED : null;
                                if (job.intermediates.Count > 0)
                                {
                                    log?.Warning("Crafting job " + job.id + " finished but the network " +
                                        "is full; keeping its outputs for retry");
                                }
                            }
                        }
                    }

                    if (string.Equals(job.state, STATE_DONE, StringComparison.Ordinal) &&
                        job.intermediates.Count > 0)
                    {
                        DeliverIntermediates(job, network);
                        inventoryChanged = true;
                        job.error = job.intermediates.Count > 0 ? ERROR_OUTPUT_BLOCKED : null;
                        dirty = true;
                    }
                    else if (string.Equals(job.state, STATE_FAILED, StringComparison.Ordinal) &&
                        job.intermediates.Count > 0)
                    {
                        DeliverIntermediates(job, network);
                        inventoryChanged = true;
                        dirty = true;
                    }
                    else if (string.Equals(job.state, STATE_CANCELLED, StringComparison.Ordinal))
                    {
                        if (job.intermediates.Count > 0)
                        {
                            DeliverIntermediates(job, network);
                            dirty = true;
                        }

                        if (job.intermediates.Count == 0)
                        {
                            jobs.RemoveAt(i); // a cancelled job is cleared once its units are safe
                            i--;
                            dirty = true;
                            continue;
                        }
                    }

                    if (string.Equals(job.state, STATE_RUNNING, StringComparison.Ordinal) ||
                        job.intermediates.Count > 0)
                    {
                        pending = true;
                    }
                }

                if (dirty)
                {
                    WriteJobs(cpu, jobs);
                }
            }

            if (inventoryChanged)
            {
                try
                {
                    // Cell tags changed through TryInsertItem, which does not fire an inventory
                    // accept/remove hook. Repaint explicitly so delivered outputs are visible now.
                    AE2DeepSpace.UI.TerminalWindow.RefreshAfterJobTick();
                }
                catch (Exception)
                {
                    // The terminal may be closing; the next open rebuilds from the authoritative tags.
                }
            }

            return pending;
        }

        /// <summary>Deterministic direct tick used by the F9 job test (no coroutine, no PlayerStore).</summary>
        internal static bool RunTickForTest(IReadOnlyList<GameItem> candidates, NetworkStorage network,
            ModLog log)
        {
            return RunTick(candidates, network, log, ProviderLogic.CurrentDay(), false);
        }

        /// <summary>
        /// Advances one queued/running processing job against its provider slot. The provider owns the
        /// machine: it pushes the recipe inputs and collects the products into the network. The job
        /// only credits primary output units the provider reports for its own slot, so two providers
        /// producing the same item can never complete each other's jobs.
        /// Returns true while more output is expected.
        /// </summary>
        private static bool AdvanceProcessingJob(IReadOnlyList<GameItem> candidates, CraftingJob job,
            NetworkStorage network, ModLog log, bool notifyProviders, out bool changed)
        {
            changed = false;
            PatternInfo info = ParsePattern(job.patternJson);
            if (!info.Valid || info.IsCrafting)
            {
                FailProcessingJob(job, ERROR_PATTERN, candidates, network, log);
                changed = true;
                return false;
            }

            if (job.providerUid == 0)
            {
                FailProcessingJob(job, ERROR_NO_PROVIDER, candidates, network, log);
                changed = true;
                return false;
            }

            GameItem provider = ProviderLogic.FindProviderByUniqueId(candidates, job.providerUid);
            if (provider == null)
            {
                FailProcessingJob(job, ERROR_PROVIDER_GONE, candidates, network, log);
                changed = true;
                return false;
            }

            if (!ProviderLogic.SlotMatchesPattern(provider, job.providerSlot, job.patternJson))
            {
                FailProcessingJob(job, ERROR_PROVIDER_GONE, candidates, network, log);
                changed = true;
                return false;
            }

            if (!ProviderLogic.TryReadSlotState(provider, job.providerSlot, out ProviderSlotState slot) ||
                slot == null)
            {
                FailProcessingJob(job, ERROR_PROVIDER_GONE, candidates, network, log);
                changed = true;
                return false;
            }

            if (string.Equals(slot.state, Ae2.PROVIDER_STATE_ERROR, StringComparison.Ordinal))
            {
                FailProcessingJob(job, MapProviderError(slot.error), candidates, network, log);
                changed = true;
                return false;
            }

            int collected = Math.Max(0, slot.primaryCollected);
            if (collected < job.providerCollected)
            {
                // The provider reset its counter for a new recipe cycle before this tick.
                job.providerCollected = collected;
                changed = true;
            }
            else if (collected > job.providerCollected)
            {
                int delta = collected - job.providerCollected;
                int before = job.waitingFor;
                job.waitingFor = Math.Max(0, job.waitingFor - delta);
                job.providerCollected = collected;
                job.remaining = StepsFor(job.waitingFor, info.PrimaryCount);
                changed = true;

                log?.Log("Processing job " + job.id + ": provider #" +
                    job.providerUid.ToString(CultureInfo.InvariantCulture) + "/slot" +
                    job.providerSlot.ToString(CultureInfo.InvariantCulture) + " delivered x" +
                    delta.ToString(CultureInfo.InvariantCulture) + " primary; " +
                    CompletedUnits(job).ToString(CultureInfo.InvariantCulture) + "/" +
                    job.requestedCount.ToString(CultureInfo.InvariantCulture) +
                    " units done, waitingFor=" + job.waitingFor.ToString(
                        CultureInfo.InvariantCulture) + " (was " + before.ToString(
                        CultureInfo.InvariantCulture) + ")");
            }

            if (job.waitingFor <= 0)
            {
                job.state = STATE_DONE;
                job.error = null;
                job.remaining = 0;
                ProviderTicker.ForgetProviderRequest(job.providerUid);
                changed = true;

                // Single owner of the finish line: the job was credited with the provider's output,
                // so it must also clear the provider side. If the provider already pulled the product
                // the slot is idle and this is a no-op. If the shared ticker pushed one extra cycle
                // before this job tick saw the delivery, that cycle is rolled back (machine emptied,
                // inputs refunded, slot idle) so it cannot stay "waiting" or consume units for no job.
                string slotAfter = slot.state;
                int refunded = 0;
                try
                {
                    refunded = ProviderLogic.CompleteWaitingRequest(provider, job.providerSlot, network,
                        log);
                    if (ProviderLogic.TryReadSlotState(provider, job.providerSlot,
                            out ProviderSlotState after) && after != null)
                    {
                        slotAfter = after.state;
                    }
                }
                catch (Exception ex)
                {
                    log?.Warning("Processing job " + job.id +
                        " could not reset its provider slot (" + ex.GetType().Name + ")");
                }

                log?.Log("Processing job " + job.id + " done: " +
                    job.requestedCount.ToString(CultureInfo.InvariantCulture) + " x '" +
                    job.requestedId + "' were delivered into the network by provider #" +
                    job.providerUid.ToString(CultureInfo.InvariantCulture) +
                    "; slot " + job.providerSlot.ToString(CultureInfo.InvariantCulture) +
                    " state=" + slotAfter +
                    " reset=" + (string.Equals(slotAfter, Ae2.PROVIDER_STATE_IDLE,
                        StringComparison.Ordinal) ? "yes" : "no") +
                    " refunded=" + refunded.ToString(CultureInfo.InvariantCulture));
                return false;
            }

            if (notifyProviders)
            {
                try
                {
                    // Re-assert the request every tick: the provider ticker may have dropped it after
                    // a transient failure, and an active job must never fall out of the queue.
                    ProviderTicker.NotifyTerminalRequest(provider);
                }
                catch (Exception)
                {
                    // The next tick retries.
                }
            }

            return true;
        }

        private static void FailProcessingJob(CraftingJob job, string error,
            IReadOnlyList<GameItem> candidates, NetworkStorage network, ModLog log)
        {
            if (job == null)
            {
                return;
            }

            job.state = STATE_FAILED;
            job.error = error;
            CancelProcessingProviderRequest(job, candidates, network, log);
            log?.Warning("Processing job " + job.id + " failed: " + error);
        }

        private static string MapProviderError(string providerError)
        {
            if (string.Equals(providerError, Ae2.PROVIDER_ERROR_NO_MACHINE, StringComparison.Ordinal))
            {
                return ERROR_PROVIDER_NO_MACHINE;
            }

            if (string.Equals(providerError, Ae2.PROVIDER_ERROR_TIMEOUT, StringComparison.Ordinal))
            {
                return ERROR_PROVIDER_TIMEOUT;
            }

            if (string.Equals(providerError, Ae2.PROVIDER_ERROR_MISSING_INPUT, StringComparison.Ordinal) ||
                string.Equals(providerError, Ae2.PROVIDER_ERROR_MACHINE_REJECTED,
                    StringComparison.Ordinal) ||
                string.Equals(providerError, Ae2.PROVIDER_ERROR_RESTORE, StringComparison.Ordinal))
            {
                return ERROR_PROVIDER_INPUT;
            }

            return ERROR_PROVIDER_FAILED;
        }

        /// <summary>
        /// Stops the provider request for a terminal job and returns the exact inputs this waiting
        /// cycle placed into the machine (products already made are collected first).
        /// </summary>
        private static void CancelProcessingProviderRequest(CraftingJob job,
            IReadOnlyList<GameItem> candidates, NetworkStorage network, ModLog log)
        {
            if (job == null || job.providerUid == 0)
            {
                return;
            }

            int refunded = 0;
            GameItem provider = ProviderLogic.FindProviderByUniqueId(candidates, job.providerUid);
            if (provider != null &&
                (ProviderLogic.SlotMatchesPattern(provider, job.providerSlot, job.patternJson) ||
                 IsUnclaimedWaitingSlot(candidates, provider, job.providerUid, job.providerSlot, job.id)))
            {
                // Release the slot when it still holds this job's canonical pattern, OR when the
                // pattern was changed/removed while the slot is still waiting with no other active job
                // claiming it (never leave an orphaned waiting slot stuck after cancel).
                refunded = ProviderLogic.CancelWaitingRequest(provider, job.providerSlot, network, log);
            }

            ProviderTicker.ForgetProviderRequest(job.providerUid);
            if (refunded > 0)
            {
                log?.Log("Processing job " + job.id + " released " +
                    refunded.ToString(CultureInfo.InvariantCulture) +
                    " input unit(s) from provider #" +
                    job.providerUid.ToString(CultureInfo.InvariantCulture));
            }
        }

        /// <summary>
        /// Load-time recovery only: finds a usable provider slot whose pattern equals this job's
        /// canonical pattern. Jobs written by the first build have no providerUid.
        /// </summary>
        private static GameItem FindProcessingProviderForPattern(IReadOnlyList<GameItem> candidates,
            string patternJson, out int slotIndex)
        {
            slotIndex = -1;
            if (candidates == null || string.IsNullOrEmpty(patternJson))
            {
                return null;
            }

            List<GameItem> providers = ProviderLogic.FindProviders(candidates);
            for (int i = 0; i < providers.Count; i++)
            {
                GameItem provider = providers[i];
                if (provider == null || PatternProvider.GetMachine(provider) == null)
                {
                    continue;
                }

                if (!PatternProvider.TryGetSlots(provider, out List<ProviderSlotInventory> slots) ||
                    slots == null)
                {
                    continue;
                }

                for (int s = 0; s < slots.Count; s++)
                {
                    ProviderSlotInventory slot = slots[s];
                    if (slot == null || slot.Kind != ProviderSlotKind.Pattern)
                    {
                        continue;
                    }

                    if (ProviderLogic.SlotMatchesPattern(provider, slot.Index, patternJson))
                    {
                        slotIndex = slot.Index;
                        return provider;
                    }
                }
            }

            return null;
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

        private static bool HasPendingWork(IReadOnlyList<GameItem> candidates)
        {
            if (candidates == null || SaveManager.IsDecoding)
            {
                return false;
            }

            List<CraftingCpuInfo> cpus = CraftingCpu.FindCpus(candidates);
            for (int c = 0; c < cpus.Count; c++)
            {
                List<CraftingJob> jobs = ReadJobs(cpus[c]);
                for (int i = 0; i < jobs.Count; i++)
                {
                    CraftingJob job = jobs[i];
                    if (job == null)
                    {
                        continue;
                    }

                    if (IsActiveState(job.state))
                    {
                        return true;
                    }

                    if (job.intermediates != null && job.intermediates.Count > 0)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private sealed class InputLine
        {
            public string Id;
            public int Count;
            public bool Exact;
            public string StateKey;
        }

        private sealed class PatternInfo
        {
            public bool Valid;
            public bool IsCrafting;
            public bool HasFluid;
            public int PrimaryCount;
            public int TotalOutputUnits;
            public readonly List<InputLine> Inputs = new List<InputLine>();
            public readonly List<InputLine> Outputs = new List<InputLine>();
        }

        private static PatternInfo ParsePattern(string json)
        {
            if (!string.IsNullOrEmpty(json) && PatternInfoCache.TryGetValue(json, out PatternInfo cached))
            {
                return cached;
            }

            PatternInfo info = new PatternInfo();
            PatternData data;
            try
            {
                data = PatternDataCodec.Deserialize(json);
            }
            catch (Exception)
            {
                data = null;
            }

            if (data == null || !PatternDataCodec.Validate(data, out _))
            {
                return info;
            }

            info.Valid = true;
            info.IsCrafting = string.Equals(data.kind, Ae2.PATTERN_KIND_CRAFTING,
                StringComparison.Ordinal);
            info.HasFluid = HasFluidLine(data);

            if (data.inputs != null)
            {
                foreach (StackSpec spec in data.inputs)
                {
                    if (spec == null)
                    {
                        info.Valid = false;
                        return info;
                    }

                    if (!string.IsNullOrEmpty(spec.fluid))
                    {
                        info.HasFluid = true;
                        continue;
                    }

                    if (string.IsNullOrEmpty(spec.id) || spec.n <= 0)
                    {
                        info.Valid = false;
                        return info;
                    }

                    AddLine(info.Inputs, spec.id, spec.n, spec.exact, spec.stateKey);
                }
            }

            if (data.outputs != null)
            {
                foreach (StackSpec spec in data.outputs)
                {
                    if (spec == null)
                    {
                        info.Valid = false;
                        return info;
                    }

                    if (!string.IsNullOrEmpty(spec.fluid))
                    {
                        info.HasFluid = true;
                        continue;
                    }

                    if (string.IsNullOrEmpty(spec.id) || spec.n <= 0)
                    {
                        info.Valid = false;
                        return info;
                    }

                    AddLine(info.Outputs, spec.id, spec.n, false, null);
                    info.TotalOutputUnits = SaturatingAdd(info.TotalOutputUnits, spec.n);
                }
            }

            int primary = PatternDataCodec.PrimaryIndex(data);
            if (data.outputs != null && primary >= 0 && primary < data.outputs.Count)
            {
                StackSpec spec = data.outputs[primary];
                if (spec != null && string.IsNullOrEmpty(spec.fluid))
                {
                    info.PrimaryCount = spec.n;
                }
            }

            if (info.Inputs.Count == 0 || info.Outputs.Count == 0 || info.PrimaryCount <= 0)
            {
                info.Valid = false;
            }

            if (info.Valid && !string.IsNullOrEmpty(json))
            {
                if (PatternInfoCache.Count >= MaxPatternInfoCache)
                {
                    PatternInfoCache.Clear();
                }

                PatternInfoCache[json] = info;
            }

            return info;
        }

        /// <summary>
        /// One-line diagnostic of the parsed pattern (kind, exact input/output lines, JSON length).
        /// Used at submit and before every machine step so a truncated or blank payload is visible
        /// in the log instead of looking like an instantly completed job.
        /// </summary>
        internal static string DescribePattern(string json)
        {
            PatternInfo info = ParsePattern(json);
            string kind = info.Valid ? (info.IsCrafting ? "crafting" : "processing") : "invalid";
            return "pattern kind=" + kind +
                " inputs=[" + DescribeLines(info.Inputs) + "]" +
                " outputs=[" + DescribeLines(info.Outputs) + "]" +
                " inputLines=" + info.Inputs.Count.ToString(CultureInfo.InvariantCulture) +
                " outputLines=" + info.Outputs.Count.ToString(CultureInfo.InvariantCulture) +
                " primary=" + info.PrimaryCount.ToString(CultureInfo.InvariantCulture) +
                " jsonLen=" + (json != null ? json.Length : 0).ToString(CultureInfo.InvariantCulture);
        }

        internal static string DescribePatternForTest(string json)
        {
            return DescribePattern(json);
        }

        private static string DescribeLines(List<InputLine> lines)
        {
            if (lines == null || lines.Count == 0)
            {
                return "-";
            }

            StringBuilder text = new StringBuilder();
            for (int i = 0; i < lines.Count; i++)
            {
                if (text.Length > 0)
                {
                    text.Append(", ");
                }

                InputLine line = lines[i];
                text.Append(line != null ? line.Id : "?").Append(" x").Append(
                    line != null ? line.Count : 0);
            }

            return text.ToString();
        }

        private static void AddLine(List<InputLine> lines, string id, int count, bool exact, string stateKey)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                if (string.Equals(lines[i].Id, id, StringComparison.Ordinal) &&
                    lines[i].Exact == exact &&
                    string.Equals(lines[i].StateKey ?? string.Empty, stateKey ?? string.Empty,
                        StringComparison.Ordinal))
                {
                    lines[i].Count = SaturatingAdd(lines[i].Count, count);
                    return;
                }
            }

            lines.Add(new InputLine { Id = id, Count = count, Exact = exact, StateKey = stateKey });
        }

        /// <summary>
        /// One atomic pattern execution: pre-check -> extract -> produce -> decrement. On a failed
        /// step every extracted unit is put back and no intermediate is left behind.
        /// </summary>
        private static bool ExecuteStep(CraftingCpuInfo cpu, CraftingJob job, PatternInfo info,
            NetworkStorage network, out string error)
        {
            error = null;
            if (info == null)
            {
                info = ParsePattern(job.patternJson);
            }

            if (!info.Valid || info.HasFluid)
            {
                error = info.HasFluid ? ERROR_FLUID : ERROR_PATTERN;
                return false;
            }

            if (Ae2Config.EnableDebugLogs)
            {
                Log?.Log("Crafting job " + job.id + " step " + DescribePattern(job.patternJson));
            }

            // the network must hold every input. Nothing is touched on a shortfall.
            List<string> missing = new List<string>();
            for (int i = 0; i < info.Inputs.Count; i++)
            {
                InputLine line = info.Inputs[i];
                int available = line.Exact && !string.IsNullOrEmpty(line.StateKey)
                    ? NetworkCountExact(network, line.Id, line.StateKey)
                    : NetworkCount(network, line.Id);
                if (available < line.Count)
                {
                    missing.Add(line.Id + "=" + (line.Count - available).ToString(
                        CultureInfo.InvariantCulture));
                }
            }

            if (missing.Count > 0)
            {
                error = ERROR_MISSING_PREFIX + string.Join(",", missing);
                return false;
            }

            // Prepare every output snapshot before consuming anything, so an unknown item cannot
            // consume inputs and then disappear.
            List<KeyValuePair<ItemSnapshot, int>> outputs = new List<KeyValuePair<ItemSnapshot, int>>();
            for (int i = 0; i < info.Outputs.Count; i++)
            {
                InputLine line = info.Outputs[i];
                ItemSnapshot snapshot = ProbeSnapshot(line.Id);
                if (snapshot == null)
                {
                    error = ERROR_RESTORE;
                    return false;
                }

                outputs.Add(new KeyValuePair<ItemSnapshot, int>(snapshot, line.Count));
            }

            // Conservative capacity check for the state after this step. The reservation is constant
            // for the whole run (held outputs + future step outputs + requested output units); the
            // held rows count too, so preserved rollback leftovers cannot silently exceed capacity.
            long heldAfter = (long)SumIntermediates(job) + info.TotalOutputUnits;
            long reservedAfter = heldAfter +
                (long)Math.Max(0, job.remaining - 1) * Math.Max(1, info.TotalOutputUnits) +
                Math.Max(0, job.requestedCount);
            if (reservedAfter < heldAfter)
            {
                reservedAfter = heldAfter;
            }

            if (reservedAfter > cpu.CapacityUnits)
            {
                error = ERROR_CAPACITY;
                return false;
            }

            // extract. Any failure (including a concurrent shortfall) rolls back everything
            // removed in this step before returning.
            List<(ItemSnapshot, int)> removedAll = new List<(ItemSnapshot, int)>();
            for (int i = 0; i < info.Inputs.Count; i++)
            {
                InputLine line = info.Inputs[i];
                string stateFilter = line.Exact && !string.IsNullOrEmpty(line.StateKey)
                    ? line.StateKey
                    : string.Empty;
                List<(ItemSnapshot, int)> removed = null;
                bool ok;
                try
                {
                    ok = network.TryExtractItem(line.Id, stateFilter, line.Count, out removed);
                }
                catch (Exception)
                {
                    ok = false;
                    removed = null;
                }

                if (removed != null)
                {
                    removedAll.AddRange(removed);
                }

                if (!ok || SumUnits(removed) < line.Count)
                {
                    List<(ItemSnapshot, int)> leftovers = ReturnUnits(network, removedAll);
                    PreserveLeftovers(job, leftovers);
                    error = ERROR_MISSING_PREFIX + line.Id + "=" +
                        (line.Count - SumUnits(removed)).ToString(CultureInfo.InvariantCulture);
                    return false;
                }
            }

            // produce. Outputs are added only after every input was extracted.
            for (int i = 0; i < outputs.Count; i++)
            {
                AddIntermediate(job, outputs[i].Key, outputs[i].Value);
            }

            job.remaining--;
            return true;
        }

        private static void FailJob(CraftingJob job, string error, NetworkStorage network, ModLog log)
        {
            if (job == null)
            {
                return;
            }

            job.state = STATE_FAILED;
            job.error = error;
            int held = SumIntermediates(job);
            if (held > 0)
            {
                DeliverIntermediates(job, network);
                int left = SumIntermediates(job);
                if (left > 0)
                {
                    log?.Warning("Crafting job " + job.id + " failed with " +
                        left.ToString(CultureInfo.InvariantCulture) +
                        " unit(s) still held; they stay in the job until the network has room");
                }
            }

            log?.Warning("Crafting job " + job.id + " failed: " + error);
        }

        // intermediates / delivery

        private static void AddIntermediate(CraftingJob job, ItemSnapshot snapshot, int count)
        {
            if (job == null || snapshot == null || string.IsNullOrEmpty(snapshot.identifier) || count <= 0)
            {
                return;
            }

            if (job.intermediates == null)
            {
                job.intermediates = new List<JobStack>();
            }

            string key = CellStore.VariantKey(snapshot);
            string cacheKey = snapshot.identifier + "\n" + key;
            SnapshotsByState[cacheKey] = snapshot;

            for (int i = 0; i < job.intermediates.Count; i++)
            {
                JobStack stack = job.intermediates[i];
                if (stack != null && string.Equals(stack.id, snapshot.identifier, StringComparison.Ordinal) &&
                    string.Equals(stack.stateKey, key, StringComparison.Ordinal))
                {
                    stack.count = SaturatingAdd(stack.count, count);
                    return;
                }
            }

            job.intermediates.Add(new JobStack
            {
                id = snapshot.identifier,
                stateKey = key,
                count = count,
            });
        }

        private static bool DeliverIntermediates(CraftingJob job, NetworkStorage network)
        {
            if (job == null || job.intermediates == null || job.intermediates.Count == 0)
            {
                return true;
            }

            bool blocked = false;
            for (int i = job.intermediates.Count - 1; i >= 0; i--)
            {
                JobStack stack = job.intermediates[i];
                if (stack == null || stack.count <= 0)
                {
                    job.intermediates.RemoveAt(i);
                    continue;
                }

                ItemSnapshot snapshot = ResolveSnapshot(stack);
                if (snapshot == null || network == null)
                {
                    blocked = true;
                    continue;
                }

                int inserted = 0;
                int before = NetworkCount(network, stack.id);
                try
                {
                    network.TryInsertItem(snapshot, stack.count, out inserted);
                }
                catch (Exception)
                {
                    inserted = 0;
                }

                if (inserted > 0)
                {
                    stack.count -= inserted;
                    Log?.Log("Crafting job " + job.id + " delivered " + stack.id + " x" +
                        inserted.ToString(CultureInfo.InvariantCulture) + " into network (" +
                        before.ToString(CultureInfo.InvariantCulture) + " -> " +
                        NetworkCount(network, stack.id).ToString(CultureInfo.InvariantCulture) + ")");
                }

                if (stack.count <= 0)
                {
                    job.intermediates.RemoveAt(i);
                }
                else
                {
                    blocked = true;
                }
            }

            return !blocked && job.intermediates.Count == 0;
        }

        private static ItemSnapshot ResolveSnapshot(JobStack stack)
        {
            if (stack == null || string.IsNullOrEmpty(stack.id))
            {
                return null;
            }

            string cacheKey = stack.id + "\n" + (stack.stateKey ?? string.Empty);
            if (SnapshotsByState.TryGetValue(cacheKey, out ItemSnapshot cached))
            {
                return cached;
            }

            ItemSnapshot probe = ProbeSnapshot(stack.id);
            if (probe != null)
            {
                SnapshotsByState[cacheKey] = probe;
            }

            return probe;
        }

        private static ItemSnapshot ProbeSnapshot(string identifier)
        {
            if (string.IsNullOrEmpty(identifier))
            {
                return null;
            }

            if (ProbeSnapshots.TryGetValue(identifier, out ItemSnapshot cached))
            {
                return cached;
            }

            ItemSnapshot snapshot = null;
            GameItem probe = null;
            try
            {
                // Must go through DirectoryMaster.Item/Create: DirectoryMaster.GetFactory returns the
                // raw factory delegate, and only Directory<T>.Create assigns item.identifier after the
                // factory runs. A raw factory product has identifier == null, which used to make every
                // produced output silently fail AddIntermediate's identifier check.
                probe = DirectoryMaster.Item(identifier);
                snapshot = probe != null ? SnapshotCodec.Capture(probe) : null;
            }
            catch (Exception)
            {
                snapshot = null;
            }
            finally
            {
                if (probe != null)
                {
                    try
                    {
                        probe.Destroy();
                    }
                    catch (Exception)
                    {
                        // Destroying a factory probe twice is harmless.
                    }
                }
            }

            if (snapshot != null)
            {
                ProbeSnapshots[identifier] = snapshot;
            }

            return snapshot;
        }

        /// <summary>Returns units to the network; returns whatever could not be placed.</summary>
        private static List<(ItemSnapshot, int)> ReturnUnits(NetworkStorage network,
            List<(ItemSnapshot, int)> units)
        {
            List<(ItemSnapshot, int)> leftovers = new List<(ItemSnapshot, int)>();
            if (units == null)
            {
                return leftovers;
            }

            for (int i = 0; i < units.Count; i++)
            {
                ItemSnapshot snapshot = units[i].Item1;
                int amount = units[i].Item2;
                if (snapshot == null || amount <= 0)
                {
                    continue;
                }

                if (network != null)
                {
                    int inserted = 0;
                    try
                    {
                        network.TryInsertItem(snapshot, amount, out inserted);
                    }
                    catch (Exception)
                    {
                        inserted = 0;
                    }

                    amount -= Math.Max(0, inserted);
                }

                if (amount > 0)
                {
                    leftovers.Add((snapshot, amount));
                }
            }

            return leftovers;
        }

        private static void PreserveLeftovers(CraftingJob job, List<(ItemSnapshot, int)> leftovers)
        {
            if (leftovers == null || leftovers.Count == 0)
            {
                return;
            }

            for (int i = 0; i < leftovers.Count; i++)
            {
                AddIntermediate(job, leftovers[i].Item1, leftovers[i].Item2);
            }

            Log?.Warning("Crafting job " + job?.id + " could not return " + leftovers.Count +
                " stack(s); they stay in the job storage");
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

        // cancel / clear

        /// <summary>Terminal 任务 page cancel: refund the job, then clear it when nothing remains.</summary>
        public static bool CancelJob(string jobId, string reason)
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                return false;
            }

            IReadOnlyList<GameItem> candidates;
            try
            {
                candidates = PlayerStore.Instance.FindAllItem();
            }
            catch (Exception)
            {
                return false;
            }

            return CancelJobCore(candidates, ResolveRefundNetwork(candidates), jobId, reason, Log);
        }

        internal static bool CancelJobForTest(IReadOnlyList<GameItem> candidates, NetworkStorage network,
            string jobId, string reason)
        {
            return CancelJobCore(candidates, network, jobId, reason, Log);
        }

        private static bool CancelJobCore(IReadOnlyList<GameItem> candidates, NetworkStorage network,
            string jobId, string reason, ModLog log)
        {
            if (string.IsNullOrEmpty(jobId) || candidates == null)
            {
                return false;
            }

            List<CraftingCpuInfo> cpus = CraftingCpu.FindCpus(candidates);
            for (int c = 0; c < cpus.Count; c++)
            {
                CraftingCpuInfo cpu = cpus[c];
                List<CraftingJob> jobs = ReadJobs(cpu);
                if (jobs.Count == 0)
                {
                    continue;
                }

                for (int i = 0; i < jobs.Count; i++)
                {
                    CraftingJob job = jobs[i];
                    if (job == null || !string.Equals(job.id, jobId, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (IsMultiStep(job))
                    {
                        CancelMultiStepProviders(job, candidates, network, log);
                    }
                    else
                    {
                        CancelProcessingProviderRequest(job, candidates, network, log);
                    }
                    DeliverIntermediates(job, network);
                    job.state = STATE_CANCELLED;
                    if (job.intermediates.Count == 0)
                    {
                        jobs.RemoveAt(i);
                    }
                    else
                    {
                        job.error = ERROR_OUTPUT_BLOCKED;
                    }

                    WriteJobs(cpu, jobs);
                    log?.Log("Crafting job " + jobId + " cancelled (" + (reason ?? "?") + "); " +
                        (job.intermediates.Count == 0
                            ? "all held items were returned to the network"
                            : job.intermediates.Count + " stack(s) remain held"));
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// hook. Cancels every job of the CPU, refunds intermediates to the network,
        /// and clears the host tag when nothing remains. Leftovers stay on a surviving member so the
        /// CPU mutation can never destroy item units.
        /// </summary>
        public static void CancelForCpu(int cpuId, string reason)
        {
            if (cpuId == 0 || SaveManager.IsDecoding)
            {
                return;
            }

            try
            {
                List<CraftingCpuInfo> cpus = CpuLookupForTest != null
                    ? CpuLookupForTest(cpuId)
                    : CraftingCpu.FindCpus();
                CraftingCpuInfo cpu = FindCpuById(cpus, cpuId);
                if (cpu == null)
                {
                    return;
                }

                List<CraftingJob> jobs = ReadJobsFromMembers(cpu);
                if (jobs.Count == 0)
                {
                    ClearAllMemberTags(cpu);
                    return;
                }

                NetworkStorage network = ResolveRefundNetwork(null);
                IReadOnlyList<GameItem> providerCandidates = null;
                try
                {
                    if (PlayerStore.Instance != null && !SaveManager.IsDecoding)
                    {
                        providerCandidates = PlayerStore.Instance.FindAllItem();
                    }
                }
                catch (Exception)
                {
                    providerCandidates = null;
                }

                int heldBefore = 0;
                for (int i = 0; i < jobs.Count; i++)
                {
                    heldBefore += SumIntermediates(jobs[i]);
                }

                List<CraftingJob> keep = new List<CraftingJob>();
                for (int i = 0; i < jobs.Count; i++)
                {
                    CraftingJob job = jobs[i];
                    if (IsMultiStep(job))
                    {
                        CancelMultiStepProviders(job, providerCandidates, network, Log);
                    }
                    else
                    {
                        CancelProcessingProviderRequest(job, providerCandidates, network, Log);
                    }
                    DeliverIntermediates(job, network);
                    job.state = STATE_CANCELLED;
                    if (job.intermediates.Count > 0)
                    {
                        job.error = ERROR_OUTPUT_BLOCKED;
                        keep.Add(job);
                    }
                }

                if (keep.Count == 0)
                {
                    ClearAllMemberTags(cpu);
                }
                else
                {
                    // Re-home leftovers on the new deterministic host (it still exists; the mutated
                    // member is gone only after this hook returns).
                    WriteJobs(cpu, keep);
                }

                int heldAfter = 0;
                for (int i = 0; i < keep.Count; i++)
                {
                    heldAfter += SumIntermediates(keep[i]);
                }

                Log?.Log("Cancelled " + jobs.Count.ToString(CultureInfo.InvariantCulture) +
                    " crafting job(s) on CPU #" + cpuId.ToString(CultureInfo.InvariantCulture) + " (" +
                    (reason ?? "?") + "); returned " +
                    (heldBefore - heldAfter).ToString(CultureInfo.InvariantCulture) + " unit(s)" +
                    (heldAfter > 0
                        ? ", " + heldAfter.ToString(CultureInfo.InvariantCulture) + " unit(s) kept"
                        : string.Empty));
            }
            catch (Exception ex)
            {
                Log?.Warning("Crafting-job cancellation for CPU #" +
                    cpuId.ToString(CultureInfo.InvariantCulture) + " threw " + ex.GetType().Name +
                    " (" + (reason ?? "?") + ")");
            }
        }

        /// <summary>任务 page "clear finished": refunds held outputs, then drops done/failed/cancelled.</summary>
        public static int ClearFinished()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                return 0;
            }

            IReadOnlyList<GameItem> candidates;
            try
            {
                candidates = PlayerStore.Instance.FindAllItem();
            }
            catch (Exception)
            {
                return 0;
            }

            return ClearFinishedCore(candidates, ResolveRefundNetwork(candidates), Log);
        }

        internal static int ClearFinishedForTest(IReadOnlyList<GameItem> candidates,
            NetworkStorage network)
        {
            return ClearFinishedCore(candidates, network, Log);
        }

        private static int ClearFinishedCore(IReadOnlyList<GameItem> candidates, NetworkStorage network,
            ModLog log)
        {
            if (candidates == null)
            {
                return 0;
            }

            int cleared = 0;
            List<CraftingCpuInfo> cpus = CraftingCpu.FindCpus(candidates);
            for (int c = 0; c < cpus.Count; c++)
            {
                CraftingCpuInfo cpu = cpus[c];
                List<CraftingJob> jobs = ReadJobs(cpu);
                if (jobs.Count == 0)
                {
                    continue;
                }

                bool dirty = false;
                for (int i = jobs.Count - 1; i >= 0; i--)
                {
                    CraftingJob job = jobs[i];
                    if (job == null || IsActiveState(job.state))
                    {
                        continue;
                    }

                    DeliverIntermediates(job, network);
                    if (job.intermediates.Count == 0)
                    {
                        jobs.RemoveAt(i);
                        cleared++;
                        dirty = true;
                    }
                }

                if (dirty)
                {
                    WriteJobs(cpu, jobs);
                }
            }

            if (cleared > 0)
            {
                log?.Log("Cleared " + cleared.ToString(CultureInfo.InvariantCulture) +
                    " finished crafting job(s)");
            }

            return cleared;
        }

        // load

        /// <summary>
        /// Game-loaded hook: re-checks every persisted job against its CPU's current capacity.
        /// Over-capacity jobs are marked failed with a clear error, never deleted.
        /// </summary>
        public static void ValidateOnLoad(ModLog log)
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                return;
            }

            try
            {
                List<GameItem> candidates = PlayerStore.Instance.FindAllItem();
                List<CraftingCpuInfo> cpus = CraftingCpu.FindCpus(candidates);
                NetworkStorage refundNetwork = null;
                for (int c = 0; c < cpus.Count; c++)
                {
                    CraftingCpuInfo cpu = cpus[c];
                    List<CraftingJob> jobs = ReadJobs(cpu);
                    if (jobs.Count == 0)
                    {
                        continue;
                    }

                    bool dirty = false;
                    for (int i = 0; i < jobs.Count; i++)
                    {
                        CraftingJob job = jobs[i];
                        if (IsMultiStep(job))
                        {
                            ValidateMultiStepOnLoad(job, cpu, candidates, ref refundNetwork, log, ref dirty);
                            continue;
                        }

                        PatternInfo info = ParsePattern(job.patternJson);
                        if (!info.Valid)
                        {
                            if (IsActiveState(job.state))
                            {
                                job.state = STATE_FAILED;
                                job.error = ERROR_PATTERN;
                                dirty = true;
                            }

                            continue;
                        }

                        if (info.IsCrafting &&
                            string.Equals(job.state, STATE_QUEUED, StringComparison.Ordinal))
                        {
                            job.state = STATE_RUNNING;
                            dirty = true;
                        }

                        if (!info.IsCrafting && IsActiveState(job.state))
                        {
                            // Recover the provider binding. Older processing jobs have no providerUid;
                            // match them by the canonical pattern one time.
                            GameItem provider = job.providerUid != 0
                                ? ProviderLogic.FindProviderByUniqueId(candidates, job.providerUid)
                                : null;
                            if (provider == null && job.providerUid == 0)
                            {
                                provider = FindProcessingProviderForPattern(candidates, job.patternJson,
                                    out int slot);
                                if (provider != null)
                                {
                                    job.providerUid = SafeUniqueId(provider);
                                    job.providerSlot = slot;
                                    dirty = true;
                                }
                            }

                            if (provider == null ||
                                !ProviderLogic.SlotMatchesPattern(provider, job.providerSlot,
                                    job.patternJson))
                            {
                                job.state = STATE_FAILED;
                                job.error = ERROR_PROVIDER_GONE;
                                if (provider != null && job.providerSlot >= 0)
                                {
                                    if (refundNetwork == null)
                                    {
                                        refundNetwork = new NetworkStorage();
                                        refundNetwork.RebuildFrom(candidates);
                                    }

                                    CancelProcessingProviderRequest(job, candidates, refundNetwork, log);
                                }
                                else
                                {
                                    ProviderTicker.ForgetProviderRequest(job.providerUid);
                                }

                                dirty = true;
                                log?.Warning("Processing job " + job.id +
                                    " lost its pattern provider; marked failed");
                                continue;
                            }

                            if (PatternProvider.GetMachine(provider) == null)
                            {
                                job.state = STATE_FAILED;
                                job.error = ERROR_PROVIDER_NO_MACHINE;
                                if (refundNetwork == null)
                                {
                                    refundNetwork = new NetworkStorage();
                                    refundNetwork.RebuildFrom(candidates);
                                }

                                CancelProcessingProviderRequest(job, candidates, refundNetwork, log);
                                dirty = true;
                                log?.Warning("Processing job " + job.id +
                                    " provider has no machine; marked failed and released inputs");
                                continue;
                            }

                            if (ProviderLogic.TryReadSlotState(provider, job.providerSlot,
                                    out ProviderSlotState slotState) && slotState != null &&
                                string.Equals(slotState.state, Ae2.PROVIDER_STATE_ERROR,
                                    StringComparison.Ordinal))
                            {
                                job.state = STATE_FAILED;
                                job.error = MapProviderError(slotState.error);
                                if (refundNetwork == null)
                                {
                                    refundNetwork = new NetworkStorage();
                                    refundNetwork.RebuildFrom(candidates);
                                }

                                CancelProcessingProviderRequest(job, candidates, refundNetwork, log);
                                dirty = true;
                                log?.Warning("Processing job " + job.id +
                                    " provider is in error; marked failed and released inputs");
                                continue;
                            }

                            if (job.providerUid == 0)
                            {
                                // A processing job that could not be matched is handled above.
                                continue;
                            }

                            if (job.waitingFor == 0)
                            {
                                // Every requested unit was delivered before the save; finish it.
                                job.state = STATE_DONE;
                                job.error = null;
                                job.remaining = 0;
                                ProviderTicker.ForgetProviderRequest(job.providerUid);
                                dirty = true;
                                continue;
                            }

                            if (job.waitingFor < 0 || job.waitingFor > job.requestedCount)
                            {
                                job.waitingFor = job.requestedCount;
                            }

                            job.remaining = StepsFor(job.waitingFor, info.PrimaryCount);
                            ProviderTicker.NotifyTerminalRequest(provider);
                            dirty = true;
                        }

                        if (IsActiveState(job.state) && ReservedUnits(job) > cpu.CapacityUnits)
                        {
                            job.state = STATE_FAILED;
                            job.error = ERROR_CAPACITY;
                            if (!info.IsCrafting)
                            {
                                if (refundNetwork == null)
                                {
                                    refundNetwork = new NetworkStorage();
                                    refundNetwork.RebuildFrom(candidates);
                                }

                                CancelProcessingProviderRequest(job, candidates, refundNetwork, log);
                            }

                            dirty = true;
                            log?.Warning("Crafting job " + job.id + " needs " +
                                ReservedUnits(job).ToString(CultureInfo.InvariantCulture) +
                                " units but CPU #" + cpu.Id.ToString(CultureInfo.InvariantCulture) +
                                " has " + cpu.CapacityUnits.ToString(CultureInfo.InvariantCulture) +
                                "; marked failed");
                        }
                    }

                    if (dirty)
                    {
                        WriteJobs(cpu, jobs);
                    }
                }
            }
            catch (Exception ex)
            {
                log?.Warning("Crafting-job load validation failed (" + ex.GetType().Name + ")");
            }
        }

        /// <summary>Drops session/test state (game load, mod disable, F9 test cleanup).</summary>
        public static void ResetSession()
        {
            nextSerial = 0;
            CorruptPayloadLogCount = 0;
            CorruptLogged.Clear();
            StaleHostLogged.Clear();
            SnapshotsByState.Clear();
            ProbeSnapshots.Clear();
            PatternInfoCache.Clear();
            providerRoundRobin = 0;
            CpuLookupForTest = null;
            RefundNetworkForTest = null;
            BumpRevision(); // a new save must invalidate any rendered 任务 list
        }

        // helpers

        private static CraftingCpuInfo FindCpuById(List<CraftingCpuInfo> cpus, int cpuId)
        {
            if (cpus == null)
            {
                return null;
            }

            for (int i = 0; i < cpus.Count; i++)
            {
                if (cpus[i] != null && cpus[i].Id == cpuId)
                {
                    return cpus[i];
                }
            }

            return null;
        }

        private static NetworkStorage ResolveRefundNetwork(IReadOnlyList<GameItem> candidates)
        {
            if (RefundNetworkForTest != null)
            {
                return RefundNetworkForTest;
            }

            try
            {
                if (PlayerStore.Instance == null || SaveManager.IsDecoding)
                {
                    return null;
                }

                IReadOnlyList<GameItem> all = candidates ?? PlayerStore.Instance.FindAllItem();
                NetworkStorage network = new NetworkStorage();
                network.RebuildFrom(all);
                return network;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static int NetworkCount(NetworkStorage network, string id)
        {
            if (network == null || string.IsNullOrEmpty(id))
            {
                return 0;
            }

            try
            {
                return network.GetItemCount(id);
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private static int NetworkCountExact(NetworkStorage network, string id, string stateKey)
        {
            if (network == null || string.IsNullOrEmpty(id))
            {
                return 0;
            }

            try
            {
                return network.GetItemCount(id, stateKey);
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

        private static int SaturatingAdd(int left, int right)
        {
            long sum = (long)left + right;
            return sum > int.MaxValue ? int.MaxValue : (sum < int.MinValue ? int.MinValue : (int)sum);
        }

        private static string L(string key, params object[] args)
        {
            // localization is loaded before any gameplay hook runs.
            return ModHelper.GetLocalized(Ae2.MOD_ID, key, args);
        }
    }
}
