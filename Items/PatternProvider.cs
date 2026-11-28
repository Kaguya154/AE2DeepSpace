// the ME Pattern Provider: one machine slot, nine pattern slots, and its persisted
// AE2_PROVIDER_STATE.
//
// Window primitives mirror the verified drive/controller windows: PixelWindow -> ProviderLayout ->
// MachineryStack / TagElement / ButtonElement / GameSlotInventory. The provider is a native
// content-window machine, so the base game opens it itself: ItemMouseDoubleClickHandler.ClickAction
// calls OpenContentAction (215683) whenever item.contentWindow is non-null.
// The factory therefore leaves onActivateSlotItemFunc unset for this kind (Items/ItemFactory.cs),
// exactly like the drive and the controller. Clicking the machine inside the machine slot runs the
// same native path (contentWindow != null), so no separate "open machine" button is needed.
//
// Save compatibility. SaveManager.EncodeNode (227389-227452) indexes the item's GraphNodeStorage
// children in BFS order (`childItemInventoryNode`), and DecodeNodesInternal (227493-227588) rebuilds
// the factory graph and calls UncheckedAccept into the node with that index. Tags/buttons are not
// GraphNodeStorage and never take an index. The provider layout element deliberately keeps the same
// fixed inventory order the previous single-grid layout exposed:
// PixelWindow 0, ProviderLayout 1, then machine slot 2, pattern slots 3..11, hidden buffer 12.
// ProviderLayout renders through a MachineryStack (vertical order: “样板” label, nine pattern slots
// in one row, blocking toggle, “机器” label, machine slot, status, clear errors) while its `children`
// list stays in that BFS order. The buffer is hidden with handler.gameObject.SetActive(false) and is
// still a graph node, so it saves and decodes normally.
//
// No static GameItem/GameInventory field exists here. The per-window label references live on the
// machine slot instance (a graph node owned by the provider item), so they die with the item.
//
using System;
using System.Collections.Generic;
using System.Globalization;
using AE2DeepSpace.Core;
using AE2DeepSpace.UI;
using TMPro;
using UnityEngine;

namespace AE2DeepSpace.Items
{
    /// <summary>Role of one provider slot inventory in the fixed window graph.</summary>
    public enum ProviderSlotKind
    {
        Machine,
        Pattern,
    }

    /// <summary>
    /// One provider slot. The subclass lets graph discovery tell the machine slot and the nine
    /// pattern slots apart without relying on element coordinates; the game's own checks all use
    /// `is GameSlotInventory`, and saves never encode inventory type names. The label field is a UI
    /// element owned by this provider's window (never static).
    /// </summary>
    public sealed class ProviderSlotInventory : GameSlotInventory
    {
        public readonly ProviderSlotKind Kind;
        public readonly int Index;

        internal ProviderWindowLabels Labels;

        // Provider that owns this slot (window context for the change callbacks) and the one-shot
        // flag that keeps EnsureSlotCallbacks idempotent. Instance fields only: never static.
        internal GameItem Owner;
        internal bool PatternCallbacksHooked;

        public ProviderSlotInventory(ProviderSlotKind kind, int index, int gridWidth = 1,
            int gridHeight = 1)
            : base(gridWidth, gridHeight)
        {
            Kind = kind;
            Index = index;
        }
    }

    /// <summary>
    /// Hidden 3x3 return buffer. A grid (not a single slot) so a rollback can park several different
    /// variants at once; every stack may grow to int.MaxValue. Items are drained into the network on
    /// the next nightly window and never destroyed here.
    /// </summary>
    public sealed class ProviderBufferInventory : GameGridInventory
    {
        public ProviderBufferInventory(int width, int height)
            : base(width, height)
        {
        }
    }

    /// <summary>
    /// The provider window's single content element. It is BOTH the window's PixelElement and the
    /// GraphNodeStorage parent of the provider inventories, but the two roles are deliberately
    /// decoupled:
    /// rendering: a MachineryStack lays out the labels, the pattern row, the toggle, the machine
    /// slot and the clear button vertically (top to bottom, matching the design sketch);
    /// graph/save order: `children` is the fixed list machine slot, pattern slot 0..8, buffer.
    ///
    /// SaveManager.EncodeNode assigns `childItemInventoryNode` by BFS over
    /// non-GameItem GraphNodeStorage children. The previous single-grid provider exposed exactly that
    /// order, so keeping the same `children` order here makes existing provider saves decode into the
    /// same slots even though the visual layout moved the machine slot to the bottom.
    /// </summary>
    internal sealed class ProviderLayout : PixelElement, GraphNodeStorage
    {
        private readonly MachineryStack stack = new MachineryStack();
        private readonly List<GraphNodeStorage> storageOrder = new List<GraphNodeStorage>();
        private GraphNodeStorage logicalParent;
        private bool validateLock;

        public ProviderLayout()
        {
            handler = TreeNodeRender.Instantiate(this, "ProviderLayout");
            inner = TreeNodeRender.Instantiate().SetParent(handler);
            inner.image.enabled = false; // containers draw no sprite of their own (MachineryStack does the same)
            ((PixelElement)stack).SetRenderingParent(this);
            Validate();
        }

        public TreeNodeRender handler { get; }

        public TreeNodeRender inner { get; }

        public RectTransform rectTransform => handler.rectTransform;

        public bool canResize => false;

        public int widthPixels { get; private set; }

        public int heightPixels { get; private set; }

        public GraphNodeStorage parent => logicalParent;

        public List<GraphNodeStorage> parents
        {
            get
            {
                List<GraphNodeStorage> list = new List<GraphNodeStorage>();
                if (logicalParent != null)
                {
                    list.Add(logicalParent);
                }

                return list;
            }
        }

        public List<GraphNodeStorage> children => new List<GraphNodeStorage>(storageOrder);

        /// <summary>Adds an element to the visual stack (top to bottom). Never affects save order.</summary>
        public void AddVisual(PixelElement element)
        {
            stack.Add(element);
            // Publish the size immediately: PixelWindow.Attach reads widthPixels/heightPixels before
            // its own Validate call, and a 0x0 child would distort the first window sizing pass.
            Validate();
        }

        /// <summary>Appends one inventory to the graph/save order. Not a visual operation.</summary>
        public void RegisterStorage(GraphNodeStorage node)
        {
            if (node != null && !storageOrder.Contains(node))
            {
                storageOrder.Add(node);
            }
        }

        public void Validate()
        {
            if (validateLock)
            {
                return;
            }

            validateLock = true;
            try
            {
                stack.Validate();
                widthPixels = stack.widthPixels;
                heightPixels = stack.heightPixels;
            }
            finally
            {
                validateLock = false;
            }
        }

        public void ResizePixels(int width, int height)
        {
            stack.ResizePixels(width, height);
            Validate();
        }

        public int WidthPixelsClamp(int width)
        {
            return widthPixels;
        }

        public int HeightPixelsClamp(int height)
        {
            return heightPixels;
        }

        public int XClamp(int x)
        {
            return 0;
        }

        public int YClamp(int y)
        {
            return 0;
        }

        public bool Attach(PixelElement element)
        {
            return false;
        }

        public bool Detach(PixelElement element)
        {
            return false;
        }

        public bool AddParent(GraphNodeStorage node)
        {
            if (node == null || logicalParent != null)
            {
                return false;
            }

            logicalParent = node;
            return true;
        }

        public bool RemoveParent(GraphNodeStorage node)
        {
            if (!ReferenceEquals(logicalParent, node))
            {
                return false;
            }

            logicalParent = null;
            return true;
        }

        public bool MayHaveValidInventorySlot(GameItem item)
        {
            foreach (GraphNodeStorage child in storageOrder)
            {
                try
                {
                    if (child.MayHaveValidInventorySlot(item))
                    {
                        return true;
                    }
                }
                catch (Exception)
                {
                    // A torn-down slot never blocks the rest of the provider.
                }
            }

            return false;
        }

        public SlotMarker TryFindOneValidInventorySlot(GameItem item)
        {
            foreach (GraphNodeStorage child in storageOrder)
            {
                try
                {
                    SlotMarker marker = child.TryFindOneValidInventorySlot(item);
                    if (marker != null)
                    {
                        return marker;
                    }
                }
                catch (Exception)
                {
                    // A torn-down slot never blocks the rest of the provider.
                }
            }

            return null;
        }
    }

    /// <summary>Live label references for one provider window; held by the machine slot only.</summary>
    internal sealed class ProviderWindowLabels
    {
        public TagElement Status;

        // The single blocking control is the toggle button itself: its label carries the state
        // ("阻塞：开 / 阻塞：关"), so there is no separate status line to keep in sync.
        public ButtonElement Toggle;

        // Kept so a toggle label change can resize the button, its stack and the window in one
        // call. Both are owned by the provider item's window graph, never static.
        public ProviderLayout Layout;
        public PixelWindow Window;
    }

    // persisted state (JSON contract)

    /// <summary>
    /// One input stack a provider pushed into its machine for the current waiting cycle. Persisted so
    /// a cancelled terminal job can remove exactly what that push placed (never a pre-existing stack).
    /// </summary>
    [Serializable]
    public sealed class ProviderPushedStack
    {
        public string id;
        public int count;
    }

    /// <summary>
    /// One slot's runtime state. `state` is one of idle/waiting/error; `day` is the shop day a push
    /// happened; `error` is a localization KEY (letters/digits/underscore only), never prose.
    /// `pushed` / `primaryCollected` are additive fields for terminal jobs: they record what
    /// this waiting cycle moved into the machine and how many primary outputs the provider has
    /// already delivered to the network for that cycle.
    /// </summary>
    [Serializable]
    public sealed class ProviderSlotState
    {
        public string state;
        public int day;
        public string error;
        public List<ProviderPushedStack> pushed = new List<ProviderPushedStack>();
        public int primaryCollected;

        public ProviderSlotState Clone()
        {
            ProviderSlotState copy = new ProviderSlotState
            {
                state = state,
                day = day,
                error = error,
                primaryCollected = primaryCollected,
            };
            if (pushed != null)
            {
                foreach (ProviderPushedStack stack in pushed)
                {
                    if (stack != null)
                    {
                        copy.pushed.Add(new ProviderPushedStack { id = stack.id, count = stack.count });
                    }
                }
            }

            return copy;
        }
    }

    /// <summary>
    /// AE2_PROVIDER_STATE payload. `blocking` is an additive field (missing in older payloads
    /// defaults to false); `slots` always normalizes to exactly nine entries.
    /// </summary>
    [Serializable]
    public sealed class ProviderState
    {
        public int v = Ae2.JSON_VERSION;
        public bool blocking;
        public List<ProviderSlotState> slots = new List<ProviderSlotState>();

        public ProviderSlotState Slot(int index)
        {
            Normalize();
            if (index < 0 || index >= slots.Count)
            {
                return new ProviderSlotState { state = Ae2.PROVIDER_STATE_IDLE };
            }

            return slots[index];
        }

        public ProviderState Clone()
        {
            ProviderState copy = new ProviderState
            {
                v = v,
                blocking = blocking,
            };
            if (slots != null)
            {
                foreach (ProviderSlotState slot in slots)
                {
                    copy.slots.Add(slot?.Clone());
                }
            }

            copy.Normalize();
            return copy;
        }

        /// <summary>
        /// Fills missing slots, clamps days, and maps unknown states to idle. Idle and waiting slots
        /// never carry a stale error string.
        /// </summary>
        public void Normalize()
        {
            v = Ae2.JSON_VERSION;
            if (slots == null)
            {
                slots = new List<ProviderSlotState>();
            }

            if (slots.Count > Ae2.ProviderPatternSlots)
            {
                slots.RemoveRange(Ae2.ProviderPatternSlots, slots.Count - Ae2.ProviderPatternSlots);
            }

            while (slots.Count < Ae2.ProviderPatternSlots)
            {
                slots.Add(null);
            }

            for (int i = 0; i < slots.Count; i++)
            {
                ProviderSlotState slot = slots[i] ?? new ProviderSlotState();
                if (!IsKnownState(slot.state))
                {
                    slot.state = Ae2.PROVIDER_STATE_IDLE;
                }

                if (slot.day < 0)
                {
                    slot.day = 0;
                }

                if (!string.Equals(slot.state, Ae2.PROVIDER_STATE_ERROR, StringComparison.Ordinal))
                {
                    slot.error = null;
                    if (string.Equals(slot.state, Ae2.PROVIDER_STATE_IDLE, StringComparison.Ordinal))
                    {
                        slot.day = 0;
                    }
                }

                if (slot.pushed == null)
                {
                    slot.pushed = new List<ProviderPushedStack>();
                }

                for (int p = slot.pushed.Count - 1; p >= 0; p--)
                {
                    ProviderPushedStack stack = slot.pushed[p];
                    if (stack == null || string.IsNullOrEmpty(stack.id) || stack.count <= 0)
                    {
                        slot.pushed.RemoveAt(p);
                    }
                }

                if (slot.primaryCollected < 0)
                {
                    slot.primaryCollected = 0;
                }

                slots[i] = slot;
            }
        }

        public static bool IsKnownState(string state)
        {
            return string.Equals(state, Ae2.PROVIDER_STATE_IDLE, StringComparison.Ordinal) ||
                string.Equals(state, Ae2.PROVIDER_STATE_WAITING, StringComparison.Ordinal) ||
                string.Equals(state, Ae2.PROVIDER_STATE_ERROR, StringComparison.Ordinal);
        }
    }

    // provider item

    public static class PatternProvider
    {
        // The machine slot is a 2x2 slot so a full-size machine (3x3 shape, e.g. the furnace) still
        // passes the slot's center-point check; the nine pattern slots stay 1x1.
        public const int MachineSlotCells = 2;

        // content window

        /// <summary>
        /// Builds and attaches the provider content window. Runs during main-menu item-directory
        /// init, so it must not touch PlayerStore. Idempotent: a provider that already has a window
        /// is never rebuilt.
        ///
        /// Visual order (top to bottom, matches the design sketch): “样板” label, the nine pattern
        /// slots in one horizontal row, the blocking toggle, the blocking state line, the “机器”
        /// label, the machine slot, the status line and the clear-errors button. There is no separate
        /// “open machine” button: clicking the machine inside its slot uses the base game's own
        /// ClickAction/OpenContentAction content-window path.
        /// </summary>
        public static void AttachContentWindow(GameItem provider)
        {
            if (provider == null || provider.contentWindow != null)
            {
                return;
            }

            PixelWindow window = new PixelWindow(true);
            ProviderLayout layout = new ProviderLayout();

            ProviderSlotInventory machineSlot = new ProviderSlotInventory(ProviderSlotKind.Machine, 0,
                MachineSlotCells, MachineSlotCells);
            // Never allow native drag to split a machine via GetSplitItem (200152-200171), which
            // clones only identifier/amount and drops every tag, battery, and installed module.
            machineSlot.maxSlotAmountItemFunc = (_, __, ___) => int.MaxValue;
            machineSlot.mayInventoryAddItemFunc = (item, _) => IsMachineCandidate(item);
            machineSlot.Owner = provider;

            ProviderWindowLabels labels = new ProviderWindowLabels();
            labels.Status = new TagElement().SetText(StatusLine(provider));
            labels.Layout = layout;
            labels.Window = window;
            machineSlot.Labels = labels;

            TagElement machineLabel = new TagElement().SetText(L(Ae2.UI_PROVIDER_WINDOW_MACHINE_LABEL_KEY));
            TagElement patternLabel = new TagElement().SetText(L(Ae2.UI_PROVIDER_WINDOW_PATTERNS_LABEL_KEY));

            // One horizontal row of nine natively sized 1x1 pattern slots. justifyWidth=false makes
            // every column exactly as wide as the slot itself (the game's grid unit, 1 * gridSize);
            // the default column justification would stretch the row. No background sprite is set:
            // GameSlotInventory.Validate (196729-196733) takes its empty-slot size from the
            // background sprite's native sizeDelta, which is what turned the slots into wide
            // rectangles. Explicit 2px spacing keeps the row compact and fully inside the window.
            GridPixelElement patternRow = new GridPixelElement(Ae2.ProviderPatternSlots, 1, isCentered: true);
            patternRow.justifyWidth = false;
            patternRow.SetSpacing(2, 2);
            patternRow.AddParent(layout); // logical ancestry only; save order is layout.storageOrder
            List<ProviderSlotInventory> patternSlots = new List<ProviderSlotInventory>();
            for (int i = 0; i < Ae2.ProviderPatternSlots; i++)
            {
                ProviderSlotInventory patternSlot = new ProviderSlotInventory(ProviderSlotKind.Pattern, i);
                // Do NOT let the native drag split a pattern stack here: GetSplitItem (200152-200171)
                // copies only the identifier/amount, so a split encoded pattern becomes a BLANK
                // pattern (AE2_PATTERN_DATA never reaches the copy). With an unlimited slot amount the
                // whole transferred item is expelled/moved as the SAME object, payload intact.
                patternSlot.maxSlotAmountItemFunc = (_, __, ___) => int.MaxValue;
                patternSlot.mayInventoryAddItemFunc = (item, _) =>
                    item != null && GeneralHelper.IsItemOwned(item) && item.IsTag(Ae2.AE2_PATTERN_TAG);
                patternSlot.Owner = provider;
                patternRow.Attach(patternSlot, i, 0, minimumWidth: 0, minimumHeight: 0);
                patternSlots.Add(patternSlot);
            }

            // Callbacks are chained through one idempotent method (not lambdas) so a provider whose
            // window was decoded by the game (created before this build) still gets them when the
            // terminal scans its slots.
            List<ProviderSlotInventory> allSlots = new List<ProviderSlotInventory>(patternSlots.Count + 1);
            allSlots.Add(machineSlot);
            allSlots.AddRange(patternSlots);
            EnsureSlotCallbacks(provider, allSlots);

            // One control: the toggle label itself carries the on/off state, auto-sized so both
            // localized strings fit without clipping.
            ButtonElement toggle = new CenteredButtonElement(BlockingToggleText(provider), -1, 16,
                () =>
                {
                    SetBlocking(provider, !ReadBlocking(provider));
                    RefreshLabels(provider);
                });
            labels.Toggle = toggle;
            ButtonElement clearErrors = new CenteredButtonElement(
                L(Ae2.UI_PROVIDER_WINDOW_CLEAR_ERRORS_KEY), 72, 16,
                () =>
                {
                    ClearErrors(provider);
                    RefreshLabels(provider);
                });

            // Render order: top to bottom.
            layout.AddVisual(patternLabel);
            layout.AddVisual(patternRow);
            layout.AddVisual(toggle);
            layout.AddVisual(machineLabel);
            layout.AddVisual(machineSlot);
            layout.AddVisual(labels.Status);
            layout.AddVisual(clearErrors);

            // Save/graph order: machine, patterns 0..8, buffer. This is the order the previous
            // single-grid layout exposed to SaveManager.EncodeNode, so existing provider saves keep
            // decoding their machine/patterns into the same slots.
            layout.RegisterStorage(machineSlot);
            machineSlot.AddParent(layout);
            foreach (ProviderSlotInventory patternSlot in patternSlots)
            {
                layout.RegisterStorage(patternSlot);
            }

            // Hidden return buffer: a 3x3 grid that accepts any stack. It only receives items the
            // machine or the network cannot take; every tick retries it into the network. It is not a
            // ProviderSlotInventory, so TryGetSlots still counts exactly 1 + 9 slots.
            ProviderBufferInventory buffer = new ProviderBufferInventory(3, 3);
            buffer.maxSlotAmountItemFunc = (_, __, ___) => int.MaxValue;
            buffer.mayInventoryAddItemFunc = (item, _) => item != null;
            ((PixelElement)buffer).SetRenderingParent(layout);
            buffer.handler.gameObject.SetActive(false);
            buffer.AddParent(layout);
            layout.RegisterStorage(buffer);

            window.Attach(layout);
            provider.SetContentWindow(window);

            EnsureState(provider);
            MachineryHelper.InitMachinery(provider, 0);
            RefreshLabels(provider);
        }

        private static bool IsMachineCandidate(GameItem item)
        {
            if (item == null || !GeneralHelper.IsItemOwned(item))
            {
                return false;
            }

            // AE2 parts (including every provider, pattern, cell and bus) are never machines here.
            if (item.IsTag(Ae2.AE2_PART_TAG))
            {
                return false;
            }

            try
            {
                // "Machine" means either a real MACHINE-typed item or an item that exposes a content
                // window. A bare CONTAINER_TAG without either is not feedable and is refused here.
                if (item.itemTypes != null && item.itemTypes.Contains(TypeHelper.MACHINE))
                {
                    return true;
                }

                return item.contentWindow != null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // slot discovery

        /// <summary>
        /// Finds every provider inventory and sorts it by kind/index. False when the machine slot,
        /// any pattern slot, or the buffer is missing (a broken provider is reported, never guessed).
        /// </summary>
        public static bool TryGetSlots(GameItem provider, out List<ProviderSlotInventory> slots)
        {
            slots = null;
            if (provider == null || provider.contentWindow == null)
            {
                return false;
            }

            try
            {
                List<GameInventory> found = GraphUtils.FindAllChildrenType<GameInventory>(
                    provider, inventory => inventory is ProviderSlotInventory);
                if (found == null || found.Count == 0)
                {
                    return false;
                }

                List<ProviderSlotInventory> result = new List<ProviderSlotInventory>(found.Count);
                foreach (GameInventory inventory in found)
                {
                    if (inventory is ProviderSlotInventory slot)
                    {
                        result.Add(slot);
                    }
                }

                result.Sort((left, right) =>
                {
                    int byKind = left.Kind.CompareTo(right.Kind);
                    return byKind != 0 ? byKind : left.Index.CompareTo(right.Index);
                });

                if (result.Count != Ae2.ProviderPatternSlots + 1)
                {
                    return false;
                }

                slots = result;
                EnsureSlotCallbacks(provider, result);
                return true;
            }
            catch (Exception)
            {
                slots = null;
                return false;
            }
        }

        public static bool TryGetMachineSlot(GameItem provider, out ProviderSlotInventory slot)
        {
            return TryGetSlot(provider, ProviderSlotKind.Machine, 0, out slot);
        }

        public static bool TryGetBufferSlot(GameItem provider, out ProviderBufferInventory slot)
        {
            slot = null;
            if (provider == null || provider.contentWindow == null)
            {
                return false;
            }

            try
            {
                List<GameInventory> found = GraphUtils.FindAllChildrenType<GameInventory>(
                    provider, inventory => inventory is ProviderBufferInventory);
                if (found != null)
                {
                    foreach (GameInventory inventory in found)
                    {
                        if (inventory is ProviderBufferInventory buffer)
                        {
                            slot = buffer;
                            return true;
                        }
                    }
                }
            }
            catch (Exception)
            {
                slot = null;
            }

            return slot != null;
        }

        private static bool TryGetSlot(GameItem provider, ProviderSlotKind kind, int index,
            out ProviderSlotInventory slot)
        {
            slot = null;
            if (!TryGetSlots(provider, out List<ProviderSlotInventory> slots))
            {
                return false;
            }

            foreach (ProviderSlotInventory candidate in slots)
            {
                if (candidate.Kind == kind && candidate.Index == index)
                {
                    slot = candidate;
                    return true;
                }
            }

            return false;
        }

        /// <summary>The machine item currently in the machine slot, or null. Never throws.</summary>
        public static GameItem GetMachine(GameItem provider)
        {
            if (!TryGetMachineSlot(provider, out ProviderSlotInventory slot) || slot == null)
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

        // persisted state

        /// <summary>Nine idle slots and blocking off; the default for a missing/corrupt payload.</summary>
        public static ProviderState DefaultState()
        {
            ProviderState state = new ProviderState();
            state.Normalize();
            return state;
        }

        /// <summary>
        /// Reads AE2_PROVIDER_STATE from state.dict (the authoritative tag set the save writes).
        /// Missing, malformed or unknown-version payloads return DefaultState and never throw.
        /// </summary>
        public static ProviderState ReadState(GameItem provider)
        {
            try
            {
                if (provider != null && provider.state != null && provider.state.dict != null &&
                    provider.state.dict.TryGetValue(Ae2.AE2_PROVIDER_STATE, out TagState tag) &&
                    tag != null && tag.IsEnabled())
                {
                    string raw = tag.GetString();
                    if (!string.IsNullOrEmpty(raw))
                    {
                        ProviderState state = SnapshotCodec.DeserializeDto<ProviderState>(raw);
                        if (state != null && state.v == Ae2.JSON_VERSION)
                        {
                            state.Normalize();
                            return state;
                        }
                    }
                }
            }
            catch (Exception)
            {
                // A destroyed item throws on member access; the default state is always safe.
            }

            return DefaultState();
        }

        /// <summary>Normalizes and writes AE2_PROVIDER_STATE; never throws.</summary>
        public static bool WriteState(GameItem provider, ProviderState state)
        {
            if (provider == null || state == null)
            {
                return false;
            }

            state.Normalize();
            string json = SnapshotCodec.SerializeDto(state);
            if (string.IsNullOrEmpty(json))
            {
                return false;
            }

            try
            {
                provider.ModifyTag(Ae2.AE2_PROVIDER_STATE, tag => tag.Enable().SetString(json));
                RefreshLabels(provider);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Writes a default state only when no valid payload is present.</summary>
        public static void EnsureState(GameItem provider)
        {
            if (provider == null || provider.state == null || provider.state.dict == null)
            {
                return;
            }

            if (provider.state.dict.ContainsKey(Ae2.AE2_PROVIDER_STATE))
            {
                return;
            }

            WriteState(provider, DefaultState());
        }

        public static bool ReadBlocking(GameItem provider)
        {
            return ReadState(provider).blocking;
        }

        public static void SetBlocking(GameItem provider, bool blocking)
        {
            ProviderState state = ReadState(provider);
            state.blocking = blocking;
            WriteState(provider, state);
        }

        /// <summary>
        /// Returns every error slot — plus any orphaned waiting slot that no active crafting job
        /// claims — back to idle. Never touches the machine or the network.
        /// </summary>
        public static int ClearErrors(GameItem provider)
        {
            ProviderState state = ReadState(provider);
            int cleared = 0;
            for (int i = 0; i < state.slots.Count; i++)
            {
                ProviderSlotState slot = state.slots[i];
                if (slot == null)
                {
                    continue;
                }

                bool isError = string.Equals(slot.state, Ae2.PROVIDER_STATE_ERROR,
                    StringComparison.Ordinal);
                bool isOrphanedWaiting = string.Equals(slot.state, Ae2.PROVIDER_STATE_WAITING,
                    StringComparison.Ordinal) && !CraftingJobs.IsProviderSlotClaimedLive(provider, i);
                if (isError || isOrphanedWaiting)
                {
                    slot.state = Ae2.PROVIDER_STATE_IDLE;
                    slot.day = 0;
                    slot.error = null;
                    slot.pushed = new List<ProviderPushedStack>();
                    cleared++;
                }
            }

            if (cleared > 0)
            {
                WriteState(provider, state);
                if (!ProviderLogic.HasWaitingSlot(provider))
                {
                    ProviderTicker.ForgetProviderRequest(SafeUniqueIdInt(provider));
                }
            }

            return cleared;
        }

        // labels / tooltip

        /// <summary>Repaints the status/blocking labels of one provider; safe when the window is broken.</summary>
        public static void RefreshLabels(GameItem provider)
        {
            if (!TryGetMachineSlot(provider, out ProviderSlotInventory slot) || slot == null)
            {
                return;
            }

            ProviderWindowLabels labels = slot.Labels;
            if (labels == null)
            {
                return;
            }

            try
            {
                labels.Status?.SetText(StatusLine(provider));
                if (labels.Toggle != null)
                {
                    labels.Toggle.Set(BlockingToggleText(provider));
                    // ButtonElement.Set revalidates only the button; resize the stack and window so
                    // the new label width is laid out in the same frame.
                    labels.Layout?.Validate();
                    labels.Window?.Validate();
                }
            }
            catch (Exception)
            {
                // A label can be destroyed during window teardown; the next open rebuilds a fresh one.
            }
        }

        /// <summary>
        /// Chains the machine and pattern add/remove callbacks exactly once per slot instance.
        /// Called from AttachContentWindow AND from TryGetSlots, so providers decoded by an older
        /// build (their slots never saw the new handlers) still get hooked on first scan.
        /// </summary>
        public static void EnsureSlotCallbacks(GameItem provider, List<ProviderSlotInventory> slots)
        {
            if (provider == null || slots == null)
            {
                return;
            }

            foreach (ProviderSlotInventory slot in slots)
            {
                if (slot == null)
                {
                    continue;
                }

                slot.Owner = provider;
                if (slot.maxSlotAmountItemFunc == null)
                {
                    slot.maxSlotAmountItemFunc = (_, __, ___) => int.MaxValue;
                }

                if (slot.PatternCallbacksHooked)
                {
                    continue;
                }

                slot.PatternCallbacksHooked = true;
                try
                {
                    Action<GameItem, GameInventory, SlotMarker> add = slot.Kind == ProviderSlotKind.Machine
                        ? (Action<GameItem, GameInventory, SlotMarker>)OnMachineSlotItemAdded
                        : OnPatternSlotItemAdded;
                    Action<GameItem, GameInventory, SlotMarker> remove = slot.Kind == ProviderSlotKind.Machine
                        ? (Action<GameItem, GameInventory, SlotMarker>)OnMachineSlotItemRemoved
                        : OnPatternSlotItemRemoved;
                    if (!ContainsSlotHook(slot.onSlotAddItemEndFunc, add))
                    {
                        slot.onSlotAddItemEndFunc += add;
                    }

                    if (!ContainsSlotHook(slot.onSlotRemoveItemEndFunc, remove))
                    {
                        slot.onSlotRemoveItemEndFunc += remove;
                    }
                }
                catch (Exception)
                {
                    // A destroyed slot cannot be hooked; its window no longer exists.
                }
            }
        }

        private static void OnMachineSlotItemAdded(GameItem item, GameInventory inventory,
            SlotMarker slotMarker)
        {
            ProviderSlotInventory slot = inventory as ProviderSlotInventory;
            GameItem provider = slot != null ? slot.Owner : null;
            if (provider == null)
            {
                return;
            }

            LogMachineSlotChange(provider, item, "inserted");
            RefreshLabels(provider);
            if (!SaveManager.IsDecoding)
            {
                TerminalWindow.OnProviderCraftablesChanged();
            }
        }

        private static void OnMachineSlotItemRemoved(GameItem item, GameInventory inventory,
            SlotMarker slotMarker)
        {
            ProviderSlotInventory slot = inventory as ProviderSlotInventory;
            GameItem provider = slot != null ? slot.Owner : null;
            if (provider == null)
            {
                return;
            }

            LogMachineSlotChange(provider, item, "removed");
            if (!SaveManager.IsDecoding)
            {
                // Removing the machine invalidates any in-flight waiting slot on this provider.
                ProviderState state = ReadState(provider);
                bool dirty = false;
                for (int i = 0; i < state.slots.Count; i++)
                {
                    ProviderSlotState ps = state.slots[i];
                    if (ps != null && string.Equals(ps.state, Ae2.PROVIDER_STATE_WAITING,
                            StringComparison.Ordinal))
                    {
                        ps.state = Ae2.PROVIDER_STATE_IDLE;
                        ps.day = 0;
                        ps.error = null;
                        ps.pushed = new List<ProviderPushedStack>();
                        dirty = true;
                    }
                }

                if (dirty)
                {
                    WriteState(provider, state);
                }

                if (!ProviderLogic.HasWaitingSlot(provider))
                {
                    ProviderTicker.ForgetProviderRequest(SafeUniqueIdInt(provider));
                }

                TerminalWindow.OnProviderCraftablesChanged();
            }

            RefreshLabels(provider);
        }

        private static void OnPatternSlotItemAdded(GameItem item, GameInventory inventory,
            SlotMarker slotMarker)
        {
            ProviderSlotInventory slot = inventory as ProviderSlotInventory;
            GameItem provider = slot != null ? slot.Owner : null;
            if (provider == null)
            {
                return;
            }

            LogPatternSlotChange(provider, slot, item, "inserted");
            RefreshLabels(provider);
            if (!SaveManager.IsDecoding)
            {
                TerminalWindow.OnProviderCraftablesChanged(); // terminal 可合成 rescans + repaints
            }
        }

        private static void OnPatternSlotItemRemoved(GameItem item, GameInventory inventory,
            SlotMarker slotMarker)
        {
            ProviderSlotInventory slot = inventory as ProviderSlotInventory;
            GameItem provider = slot != null ? slot.Owner : null;
            if (provider == null)
            {
                return;
            }

            LogPatternSlotChange(provider, slot, item, "removed");
            if (!SaveManager.IsDecoding && slot.Index >= 0 && slot.Index < Ae2.ProviderPatternSlots)
            {
                // Pulling a pattern out of a waiting/error slot must release that slot back to idle
                // so re-inserting a pattern can never inherit a stuck state.
                ProviderState state = ReadState(provider);
                ProviderSlotState ps = state.Slot(slot.Index);
                if (ps != null && !string.Equals(ps.state, Ae2.PROVIDER_STATE_IDLE,
                        StringComparison.Ordinal))
                {
                    ps.state = Ae2.PROVIDER_STATE_IDLE;
                    ps.day = 0;
                    ps.error = null;
                    ps.pushed = new List<ProviderPushedStack>();
                    WriteState(provider, state);
                }

                if (!ProviderLogic.HasWaitingSlot(provider))
                {
                    ProviderTicker.ForgetProviderRequest(SafeUniqueIdInt(provider));
                }

                TerminalWindow.OnProviderCraftablesChanged();
            }

            RefreshLabels(provider);
        }

        private static void LogMachineSlotChange(GameItem provider, GameItem machine, string action)
        {
            try
            {
                if (machine == null)
                {
                    CellStore.Log?.Log("Provider machine slot " + action + ": provider#" +
                        SafeUniqueId(provider) + " machine=null");
                    return;
                }

                bool hasBattery = false;
                int batteryEnergy = -1;
                int childCount = 0;
                try
                {
                    GameSlotInventory batterySlot = MachineHelper.GetBatterySlot(machine);
                    if (batterySlot != null && batterySlot.childItem != null)
                    {
                        hasBattery = true;
                        batteryEnergy = batterySlot.childItem
                            .GetTagReadonly(PowerHelper.POWER_SOURCE_ITEM_ENERGY).GetInt();
                    }

                    List<GameItem> children = GraphUtils.FindAllChildrenType<GameItem>(machine);
                    childCount = children != null ? children.Count : 0;
                }
                catch (Exception)
                {
                    // Diagnostics only.
                }

                CellStore.Log?.Log("Provider machine slot " + action + ": provider#" +
                    SafeUniqueId(provider) + " machine='" + SafeIdentifier(machine) + "' uid=" +
                    SafeUniqueId(machine) + " decoding=" + (SaveManager.IsDecoding ? "1" : "0") +
                    " hasBattery=" + (hasBattery ? "1" : "0") + " batteryEnergy=" +
                    batteryEnergy.ToString(CultureInfo.InvariantCulture) + " childItems=" +
                    childCount.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception)
            {
                // Never let diagnostics break a slot callback.
            }
        }

        private static int SafeUniqueIdInt(GameItem item)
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

        private static bool ContainsSlotHook(
            Action<GameItem, GameInventory, SlotMarker> handlers,
            Action<GameItem, GameInventory, SlotMarker> hook)
        {
            if (handlers == null || hook == null)
            {
                return false;
            }

            Delegate[] list = handlers.GetInvocationList();
            for (int i = 0; i < list.Length; i++)
            {
                if (Equals(list[i], hook))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Logs exactly what the game handed to a pattern slot. Native drag moves the same GameItem
        /// object, so comparing this line with the terminal's per-slot scan line proves whether an
        /// encoded payload was present at insertion or was lost before/inside the slot.
        /// </summary>
        private static void LogPatternSlotChange(GameItem provider, ProviderSlotInventory slot,
            GameItem item, string action)
        {
            try
            {
                string detail;
                if (item == null)
                {
                    detail = " item=null";
                }
                else
                {
                    bool hasTag = false;
                    bool enabled = false;
                    int rawLength = 0;
                    try
                    {
                        if (item.state != null && item.state.dict != null &&
                            item.state.dict.TryGetValue(Ae2.AE2_PATTERN_DATA, out TagState tag) &&
                            tag != null)
                        {
                            hasTag = true;
                            enabled = tag.IsEnabled();
                            string raw = tag.GetString();
                            rawLength = raw != null ? raw.Length : 0;
                        }
                    }
                    catch (Exception)
                    {
                        // Diagnostics only.
                    }

                    PatternReadResult read = PatternDataCodec.Read(item);
                    string readState = read == null ? "missing" :
                        read.IsCorrupt ? "corrupt" : read.HasData ? "ok" : "no_data";
                    bool stillInSlot = false;
                    try
                    {
                        stillInSlot = slot != null && ReferenceEquals(slot.childItem, item);
                    }
                    catch (Exception)
                    {
                        stillInSlot = false;
                    }

                    detail = " item='" + SafeIdentifier(item) + "' uid=" + SafeUniqueId(item) +
                        " hasTag=" + (hasTag ? "1" : "0") +
                        " enabled=" + (enabled ? "1" : "0") +
                        " rawLen=" + rawLength.ToString(CultureInfo.InvariantCulture) +
                        " read=" + readState +
                        " stillInSlot=" + (stillInSlot ? "1" : "0");
                }

                CellStore.Log?.Log("Provider pattern slot " + action + ": provider#" +
                    SafeUniqueId(provider) + "/slot" +
                    (slot != null ? slot.Index.ToString(CultureInfo.InvariantCulture) : "?") + detail);
            }
            catch (Exception)
            {
                // Never let diagnostics break a slot callback.
            }
        }

        private static string SafeIdentifier(GameItem item)
        {
            try
            {
                return item != null ? item.identifier : "?";
            }
            catch (Exception)
            {
                return "?";
            }
        }

        private static string SafeUniqueId(GameItem item)
        {
            try
            {
                return item != null ? item.uniqueId.ToString(CultureInfo.InvariantCulture) : "0";
            }
            catch (Exception)
            {
                return "?";
            }
        }

        /// <summary>One-line provider status for the window and the tooltip.</summary>
        public static string StatusLine(GameItem provider)
        {
            return L(Ae2.UI_PROVIDER_STATUS_FORMAT_KEY, StatusText(provider));
        }

        public static string StatusText(GameItem provider)
        {
            GameItem machine = GetMachine(provider);
            ProviderState state = ReadState(provider);
            int waiting = 0;
            int errors = 0;
            bool hasEncodedPattern = false;

            if (TryGetSlots(provider, out List<ProviderSlotInventory> slots))
            {
                foreach (ProviderSlotInventory slot in slots)
                {
                    if (slot.Kind != ProviderSlotKind.Pattern)
                    {
                        continue;
                    }

                    GameItem pattern;
                    try
                    {
                        pattern = slot.childItem;
                    }
                    catch (Exception)
                    {
                        pattern = null;
                    }

                    PatternReadResult read = PatternDataCodec.Read(pattern);
                    if (read.HasData || read.IsCorrupt)
                    {
                        hasEncodedPattern = true;
                    }
                }
            }

            for (int i = 0; i < state.slots.Count; i++)
            {
                ProviderSlotState slot = state.slots[i];
                if (slot == null)
                {
                    continue;
                }

                if (string.Equals(slot.state, Ae2.PROVIDER_STATE_WAITING, StringComparison.Ordinal))
                {
                    waiting++;
                }
                else if (string.Equals(slot.state, Ae2.PROVIDER_STATE_ERROR, StringComparison.Ordinal))
                {
                    errors++;
                }
            }

            if (machine == null && hasEncodedPattern)
            {
                return L(Ae2.UI_PROVIDER_STATUS_NO_MACHINE_KEY);
            }

            if (errors > 0)
            {
                return L(Ae2.UI_PROVIDER_STATUS_ERROR_KEY, errors);
            }

            if (waiting > 0)
            {
                return L(Ae2.UI_PROVIDER_STATUS_WAITING_KEY, waiting);
            }

            return L(Ae2.UI_PROVIDER_STATUS_IDLE_KEY);
        }

        /// <summary>
        /// ButtonElement.Validate (204843-204877) centers its TMP label using a width estimate of
        /// `text.Length * fontWidth` and then applies a -4/+1 pixel fudge, which under-measures CJK
        /// glyphs: the label drifted left and wrapped (“阻塞选项：” / “开” on two lines), and the
        /// 清除错误 label did not sit in the middle of its 72-wide button. This subclass re-anchors
        /// the label to the full button rect with MiddleCenter alignment and no padding offset on
        /// every Validate (constructor, Set, stack relayout, window resize), so the correction is
        /// not lost when the game revalidates the button.
        /// </summary>
        private sealed class CenteredButtonElement : ButtonElement
        {
            public CenteredButtonElement(string text, int width, int height, Action callback)
                : base(text, width, height, callback)
            {
            }

            public override void Validate()
            {
                base.Validate();
                CenterLabel();
            }

            private void CenterLabel()
            {
                try
                {
                    if (handler == null || handler.rectTransform == null)
                    {
                        return;
                    }

                    TextMeshProUGUI label =
                        handler.rectTransform.GetComponentInChildren<TextMeshProUGUI>(true);
                    if (label == null)
                    {
                        return;
                    }

                    label.alignment = TextAlignmentOptions.Center; // horizontal + vertical middle
                    label.enableWordWrapping = false;
                    label.margin = Vector4.zero;
                    RectTransform rect = label.rectTransform;
                    if (rect != null)
                    {
                        rect.anchoredPosition = Vector2.zero; // no padding offset
                        rect.sizeDelta = new Vector2(widthPixels, heightPixels); // = button rect
                    }
                }
                catch (Exception)
                {
                    // A label can be destroyed during window teardown; the next Validate re-applies.
                }
            }
        }

        /// <summary>Single blocking control's label, e.g. “阻塞：开” / “Blocking: on”.</summary>
        public static string BlockingToggleText(GameItem provider)
        {
            return L(Ae2.UI_PROVIDER_WINDOW_BLOCKING_TOGGLE_KEY,
                L(ReadBlocking(provider)
                    ? Ae2.UI_PROVIDER_BLOCKING_ON_KEY
                    : Ae2.UI_PROVIDER_BLOCKING_OFF_KEY));
        }

        /// <summary>Appends provider status/slot/machine/blocking lines; counts only, no raw JSON.</summary>
        public static void AppendTooltip(RichTextBuilder builder, GameItem provider)
        {
            if (builder == null || provider == null)
            {
                return;
            }

            builder.AddLine(L(Ae2.UI_PROVIDER_TOOLTIP_STATUS_KEY, StatusText(provider)));

            ProviderState state = ReadState(provider);
            int waiting = 0;
            int errors = 0;
            for (int i = 0; i < state.slots.Count; i++)
            {
                ProviderSlotState slot = state.slots[i];
                if (slot == null)
                {
                    continue;
                }

                if (string.Equals(slot.state, Ae2.PROVIDER_STATE_WAITING, StringComparison.Ordinal))
                {
                    waiting++;
                }
                else if (string.Equals(slot.state, Ae2.PROVIDER_STATE_ERROR, StringComparison.Ordinal))
                {
                    errors++;
                }
            }

            builder.AddLine(L(Ae2.UI_PROVIDER_TOOLTIP_SLOTS_KEY, waiting, errors,
                Ae2.ProviderPatternSlots));

            GameItem machine = GetMachine(provider);
            builder.AddLine(L(Ae2.UI_PROVIDER_TOOLTIP_MACHINE_KEY,
                machine != null ? machine.GetDisplayName(false) : L(Ae2.UI_PROVIDER_TOOLTIP_NO_MACHINE_KEY)));

            builder.AddLine(L(Ae2.UI_PROVIDER_TOOLTIP_BLOCKING_KEY,
                L(ReadBlocking(provider)
                    ? Ae2.UI_PROVIDER_BLOCKING_ON_KEY
                    : Ae2.UI_PROVIDER_BLOCKING_OFF_KEY)));

            builder.AddLine(L(Ae2.UI_PROVIDER_TOOLTIP_HINT_KEY));
        }

        // helpers

        /// <summary>Resolves an error localization key; unknown values fall back to the generic text.</summary>
        public static string LocalizeError(string errorKey)
        {
            if (string.IsNullOrEmpty(errorKey))
            {
                return string.Empty;
            }

            string localized = L(errorKey);
            return string.Equals(localized, errorKey, StringComparison.Ordinal)
                ? L(Ae2.UI_PROVIDER_ERROR_UNKNOWN_KEY)
                : localized;
        }

        private static string L(string key, params object[] args)
        {
            // localization is loaded before the item-directory hook runs.
            return ModHelper.GetLocalized(Ae2.MOD_ID, key, args);
        }
    }
}
