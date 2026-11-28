// crafting-CPU multiblock grouping .
//
// A CPU is not an item. It is a connected component of crafting units and accelerators that are
// orthogonally adjacent (up/down/left/right, no diagonals) AND live in the same GameInventory
// instance. Cross-inventory neighbours never group, even if two windows visually touch.
//
// WHERE THE GRID COORDINATES COME FROM (verified in the decompile, full reference at
// * GameGridInventory.UncheckedAccept (194989-195019) adds the item and calls
// item.ValidateShapeState; GameGridInventory.GetGridPosition (194493-194503) encodes the drop
// position into the item's modifiedShape via GridShapeBuilder.SetPosition.
// * Every grid placement path writes item.modifiedShape = ...SetPosition(x, y) (30285, 30336,
// 37575, 42488, 43331, 165954). GridShape exposes minX/minY (193163-193165) and GetLocal
// (193185 / 193665-193672), so an item's occupied cells are exactly
// (minX + localX, minY + localY) for each local cell whose mask byte is non-zero.
// * SaveManager encodes item.modifiedShape (227397) and restores it verbatim (227503-227504), so
// adjacency survives save/load without any cached state.
// * GameSlotInventory has no grid: it forces its single child to position (0,0)
// (GameSlotInventory.Validate, 196709-196724). Slot items are therefore never adjacent; each
// slot-resident unit/accelerator is its own one-member CPU. This is documented, not guessed.
//
// Grouping is recomputed on demand. There is no static GameItem/GameInventory cache; the only static
// state is a generation counter used to observe invalidations (and by UI caches later).
using System;
using System.Collections.Generic;
using AE2DeepSpace.Items;

namespace AE2DeepSpace.Core
{
    /// <summary>One recomputed crafting CPU. Holds live item references only for the scan that built it.</summary>
    public sealed class CraftingCpuInfo
    {
        public int Id;
        public GameInventory Inventory;
        public readonly List<GameItem> Members = new List<GameItem>();
        public readonly List<GameItem> Units = new List<GameItem>();
        public readonly List<GameItem> Accelerators = new List<GameItem>();
        public readonly List<int> MemberUniqueIds = new List<int>();

        /// <summary>Sum of every installed component's CellTiers.CapacityUnits .</summary>
        public int CapacityUnits;

        /// <summary>1 + accelerator count, capped at <see cref="CraftingCpu.MaxParallelism"/>.</summary>
        public int Parallelism;

        public bool Contains(GameItem item)
        {
            if (item == null)
            {
                return false;
            }

            for (int i = 0; i < Members.Count; i++)
            {
                if (ReferenceEquals(Members[i], item))
                {
                    return true;
                }
            }

            return false;
        }
    }

    public static class CraftingCpu
    {
        /// <summary>parallel operations are capped at 16 (base 1 + accelerators).</summary>
        public const int MaxParallelism = 16;

        /// <summary>True when a crafting unit/accelerator was added or removed since the last read.</summary>
        public static int Generation { get; private set; }

        /// <summary>
        /// True while the game is loading a save (between OnGameLoadedEarly and the end of
        /// OnGameLoadedLate). SaveManager clears SaveManager.IsDecoding before inserting decoded
        /// items into EmporiumEntry inventories, so without this guard OnMemberJoined would cancel
        /// every saved crafting job on load.
        /// </summary>
        public static bool SuppressMembershipHooks { get; set; }

        /// <summary>Grouping is never cached, but event hooks call this so can drop UI caches.</summary>
        public static void Invalidate()
        {
            Generation++;
            try
            {
                // Membership changes also cancel jobs; tell an open 任务 page to rescan even when no
                // provider tick is running to carry the revision.
                AE2DeepSpace.UI.TerminalWindow.RefreshJobsIfChanged();
            }
            catch (Exception)
            {
                // The terminal may be closing; the next open rebuilds from the authoritative tags.
            }
        }

        public static bool IsCraftingUnit(GameItem item)
        {
            return item != null && item.IsTag(Ae2.AE2_CRAFTING_UNIT_TAG);
        }

        public static bool IsAccelerator(GameItem item)
        {
            return item != null && item.IsTag(Ae2.AE2_ACCELERATOR_TAG);
        }

        public static bool IsCraftingPart(GameItem item)
        {
            return IsCraftingUnit(item) || IsAccelerator(item);
        }

        /// <summary>
        /// Full shop scan (PlayerStore.FindAllItem, 99050). Returns an empty list when no save is
        /// loaded or the scan throws during a scene transition. Rebuilt on every call.
        /// </summary>
        public static List<CraftingCpuInfo> FindCpus()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                return new List<CraftingCpuInfo>();
            }

            List<GameItem> all;
            try
            {
                all = PlayerStore.Instance.FindAllItem();
            }
            catch (Exception)
            {
                return new List<CraftingCpuInfo>();
            }

            return FindCpus(all);
        }

        /// <summary>
        /// Groups the crafting parts in <paramref name="items"/> by parent inventory, then by
        /// orthogonal adjacency inside each inventory. Exposed with an explicit item list so the F9
        /// test can run against throwaway fixtures that are not in the shop.
        /// </summary>
        public static List<CraftingCpuInfo> FindCpus(IEnumerable<GameItem> items)
        {
            List<CraftingCpuInfo> result = new List<CraftingCpuInfo>();
            if (items == null)
            {
                return result;
            }

            // Bucket members by the exact parent inventory instance. Reference identity is required:
            // two different grids that happen to have the same size must never merge.
            List<GameInventory> inventories = new List<GameInventory>();
            List<List<GameItem>> buckets = new List<List<GameItem>>();

            foreach (GameItem item in items)
            {
                if (!IsCraftingPart(item) || IsDestroyed(item) || item.parentInventory == null)
                {
                    continue;
                }

                int index = IndexOfInventory(inventories, item.parentInventory);
                if (index < 0)
                {
                    inventories.Add(item.parentInventory);
                    buckets.Add(new List<GameItem>());
                    index = inventories.Count - 1;
                }

                if (!ContainsReference(buckets[index], item))
                {
                    buckets[index].Add(item);
                }
            }

            for (int i = 0; i < inventories.Count; i++)
            {
                GroupInventory(inventories[i], buckets[i], result);
            }

            result.Sort((a, b) => a.Id.CompareTo(b.Id));
            return result;
        }

        /// <summary>Returns the CPU containing <paramref name="item"/> or null.</summary>
        public static CraftingCpuInfo FindCpuContaining(List<CraftingCpuInfo> cpus, GameItem item)
        {
            if (cpus == null || item == null)
            {
                return null;
            }

            foreach (CraftingCpuInfo cpu in cpus)
            {
                if (cpu != null && cpu.Contains(item))
                {
                    return cpu;
                }
            }

            return null;
        }

        /// <summary>
        /// Recomputes the CPU that contains <paramref name="item"/> inside one inventory. Used by the
        /// event hooks and by 's job-marker check without scanning the whole shop.
        /// </summary>
        public static int FindCpuIdForItem(GameItem item)
        {
            if (item == null || item.parentInventory == null)
            {
                return 0;
            }

            return FindCpuIdInInventory(item.parentInventory, item);
        }

        /// <summary>Same as <see cref="FindCpuIdForItem"/> but for a known inventory instance.</summary>
        public static int FindCpuIdInInventory(GameInventory inventory, GameItem item)
        {
            if (inventory == null || item == null)
            {
                return 0;
            }

            List<GameItem> scan = new List<GameItem>();
            try
            {
                foreach (GameItem child in inventory.childItems)
                {
                    if (IsCraftingPart(child))
                    {
                        scan.Add(child);
                    }
                }
            }
            catch (Exception)
            {
                return 0;
            }

            CraftingCpuInfo cpu = FindCpuContaining(FindCpus(scan), item);
            return cpu != null ? cpu.Id : 0;
        }

        // event hooks

        /// <summary>
        /// Installs the membership hooks on a crafting unit/accelerator. The delegates are owned by
        /// the item itself (never a static), and they call the job cancellation path.
        /// onSlotRemoveItemFunc fires BEFORE the item leaves its inventory (194200 / 197035), so the
        /// old CPU is still visible; onSlotAddItemFunc fires after AddParent (194175 / 197005).
        /// </summary>
        public static void AttachMembershipHooks(GameItem item)
        {
            if (item == null)
            {
                return;
            }

            item.onSlotRemoveItemFunc += OnMemberLeft;
            item.onSlotAddItemFunc += OnMemberJoined;
        }

        private static void OnMemberLeft(GameItem item, GameInventory inventory, SlotMarker slot)
        {
            if (SuppressMembershipHooks || SaveManager.IsDecoding || !IsCraftingPart(item))
            {
                return;
            }

            int cpuId = FindCpuIdInInventory(inventory, item);
            CraftingJobs.CancelForCpu(cpuId, CraftingJobs.REASON_MEMBER_REMOVED);
            Invalidate();
        }

        private static void OnMemberJoined(GameItem item, GameInventory inventory, SlotMarker slot)
        {
            if (SuppressMembershipHooks || SaveManager.IsDecoding || !IsCraftingPart(item))
            {
                return;
            }

            int cpuId = FindCpuIdInInventory(inventory, item);
            CraftingJobs.CancelForCpu(cpuId, CraftingJobs.REASON_MEMBER_ADDED);
            Invalidate();
        }

        // grouping

        private static void GroupInventory(
            GameInventory inventory,
            List<GameItem> members,
            List<CraftingCpuInfo> result)
        {
            if (inventory == null || members == null || members.Count == 0)
            {
                return;
            }

            // Slot inventories force every child to (0,0), so their "coordinates" are not adjacency.
            // Each member becomes a one-item CPU, which also matches 's rule that a CPU
            // lives inside one grid container.
            if (!IsGridInventory(inventory))
            {
                foreach (GameItem member in members)
                {
                    result.Add(BuildCpu(inventory, new List<GameItem> { member }));
                }

                return;
            }

            // Cell sets from modifiedShape. A member with no shape (null) is isolated.
            int count = members.Count;
            List<HashSet<long>> cells = new List<HashSet<long>>(count);
            for (int i = 0; i < count; i++)
            {
                cells.Add(OccupiedCells(members[i]));
            }

            bool[] visited = new bool[count];
            List<GameItem> component = new List<GameItem>();

            for (int i = 0; i < count; i++)
            {
                if (visited[i])
                {
                    continue;
                }

                component.Clear();
                Queue<int> queue = new Queue<int>();
                queue.Enqueue(i);
                visited[i] = true;

                while (queue.Count > 0)
                {
                    int current = queue.Dequeue();
                    component.Add(members[current]);

                    for (int j = 0; j < count; j++)
                    {
                        if (visited[j] || !AreAdjacent(cells[current], cells[j]))
                        {
                            continue;
                        }

                        visited[j] = true;
                        queue.Enqueue(j);
                    }
                }

                result.Add(BuildCpu(inventory, component));
            }
        }

        private static CraftingCpuInfo BuildCpu(GameInventory inventory, List<GameItem> members)
        {
            CraftingCpuInfo cpu = new CraftingCpuInfo();
            cpu.Inventory = inventory;

            for (int i = 0; i < members.Count; i++)
            {
                GameItem member = members[i];
                cpu.Members.Add(member);
                cpu.MemberUniqueIds.Add(SafeUniqueId(member));

                if (IsCraftingUnit(member))
                {
                    cpu.Units.Add(member);
                    if (CraftingUnit.TryGetInstalledTier(member, out CellTier tier))
                    {
                        cpu.CapacityUnits += CellTiers.CapacityUnits(tier);
                    }
                }
                else if (IsAccelerator(member))
                {
                    cpu.Accelerators.Add(member);
                }
            }

            cpu.Parallelism = Math.Min(1 + cpu.Accelerators.Count, MaxParallelism);
            cpu.Id = StableId(cpu.MemberUniqueIds);
            return cpu;
        }

        // coordinates

        private static bool IsGridInventory(GameInventory inventory)
        {
            return inventory is GameGridInventory || inventory is GameGridScrollableInventory;
        }

        private static HashSet<long> OccupiedCells(GameItem item)
        {
            HashSet<long> cells = new HashSet<long>();
            GridShape shape = item != null ? item.modifiedShape : null;
            if (shape == null)
            {
                return cells;
            }

            try
            {
                for (int y = 0; y < shape.height; y++)
                {
                    for (int x = 0; x < shape.width; x++)
                    {
                        if (shape.GetLocal(x, y) != 0)
                        {
                            // GridShapeBuilder.minX/minY are the item's global grid origin (193431/193434).
                            cells.Add(CellKey(shape.minX + x, shape.minY + y));
                        }
                    }
                }
            }
            catch (Exception)
            {
                cells.Clear();
            }

            return cells;
        }

        private static long CellKey(int x, int y)
        {
            return ((long)x << 32) ^ (uint)y;
        }

        /// <summary>Orthogonal (edge-sharing) adjacency between the two occupied-cell sets.</summary>
        private static bool AreAdjacent(HashSet<long> first, HashSet<long> second)
        {
            if (first == null || second == null || first.Count == 0 || second.Count == 0)
            {
                return false;
            }

            foreach (long key in first)
            {
                int x = (int)(key >> 32);
                int y = (int)(key & 0xffffffffL);

                if (second.Contains(CellKey(x + 1, y)) ||
                    second.Contains(CellKey(x - 1, y)) ||
                    second.Contains(CellKey(x, y + 1)) ||
                    second.Contains(CellKey(x, y - 1)))
                {
                    return true;
                }
            }

            return false;
        }

        // identity / helpers

        /// <summary>
        /// Stable per-group id: FNV-1a over the sorted member uniqueIds . Adding or
        /// removing a member intentionally produces a different id, because the CPU is then a
        /// different machine for job-cancellation purposes.
        /// </summary>
        private static int StableId(List<int> uniqueIds)
        {
            List<int> sorted = new List<int>(uniqueIds);
            sorted.Sort();

            uint hash = 2166136261u;
            for (int i = 0; i < sorted.Count; i++)
            {
                hash ^= (uint)sorted[i];
                hash *= 16777619u;
            }

            // 0 is reserved for "no CPU" throughout the API.
            return hash == 0u ? 1 : (int)hash;
        }

        private static int SafeUniqueId(GameItem item)
        {
            if (item == null)
            {
                return 0;
            }

            if (item.uniqueId != 0)
            {
                return item.uniqueId;
            }

            try
            {
                return item.GetUniqueID(); // 201367: assigns on first use
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private static bool IsDestroyed(GameItem item)
        {
            GameItemElement element = item as GameItemElement;
            if (element == null)
            {
                return false;
            }

            try
            {
                return element.IsDestroyed();
            }
            catch (Exception)
            {
                return true;
            }
        }

        private static int IndexOfInventory(List<GameInventory> inventories, GameInventory inventory)
        {
            for (int i = 0; i < inventories.Count; i++)
            {
                if (ReferenceEquals(inventories[i], inventory))
                {
                    return i;
                }
            }

            return -1;
        }

        private static bool ContainsReference(List<GameItem> items, GameItem item)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (ReferenceEquals(items[i], item))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
