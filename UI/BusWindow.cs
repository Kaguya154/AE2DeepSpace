// / Bus Overhaul — ME Storage / Import / Export / Fluid Import / Fluid Export Bus window.
//
// For Storage Bus: target, priority, access mode, filter mode, and filter list.
// For the 4 I/O Buses (Item/Fluid Import & Export):
// * Target selector (includes all owned LIQUID_CONTAINER_TAG items for fluid buses);
// * Transfer mode selector: Traverse (finish current mark first) vs Cycle (round-robin);
// * Up to 9 marked items or fluids, each with an editable per-second quantity (units or mL);
// * World-pick button (picks an item, or picks contained liquid(s) from a fluid container) plus
// a quick registered-liquid dropdown for fluid buses;
// * Save, Run Now, and Cancel controls.
//
// No static GameItem/GameInventory field exists here. The bus is looked up by uniqueId only when the
// window is opened, saved, run, or its status is refreshed.
using System;
using System.Collections.Generic;
using System.Globalization;
using AE2DeepSpace.Core;
using AE2DeepSpace.Items;
using UnityEngine;

namespace AE2DeepSpace.UI
{
    public static class BusWindow
    {
        private const float WindowWidth = 640f;
        private const float StorageWindowHeight = 760f;
        private const float IoWindowHeight = 760f;
        private const float FilterListHeight = 170f;
        private const float MarkedListHeight = 250f;
        private const int PriorityMin = -1000;
        private const int PriorityMax = 1000;

        private sealed class TargetOption
        {
            public string Value;
            public string Label;
        }

        private sealed class LiquidOption
        {
            public string Id;
            public string Label;
        }

        // UI handles only (no game objects/items).
        private static CustomUIWindow window;
        private static RectTransform filterHost;

        // Draft config: strings/ints only. Safe to live in a static; it never references a GameItem.
        private static BusConfig draft;
        private static int busUniqueId;
        private static BusKind busKind = BusKind.Storage;
        private static string lastErrorKey;
        private static string lastInfoKey;
        private static string lastCustomInfo;

        // Quick-add liquid picker selection for fluid buses.
        private static List<LiquidOption> liquidOptions = new List<LiquidOption>();
        private static int selectedLiquidIndex;

        private static bool pickMode;
        private static int pickArmedFrame;

        /// <summary>Opens the config window for one bus. Reads the config immediately, then forgets the item.</summary>
        public static void Open(GameItem bus)
        {
            Open(bus, BusKind.Storage);
        }

        /// <summary>Opens the config window for any bus kind.</summary>
        public static void Open(GameItem bus, BusKind kind)
        {
            if (bus == null || CustomUIManager.Instance == null)
            {
                return;
            }

            int uniqueId;
            try
            {
                uniqueId = bus.uniqueId;
            }
            catch (Exception)
            {
                return;
            }

            busUniqueId = uniqueId;
            busKind = kind;
            draft = BusConfigCodec.Read(bus).Clone();

            // Migrate legacy filters into marked entries when opening an I/O bus that predates marks.
            if (BusConfig.IsIoKind(kind) &&
                (draft.marked == null || draft.marked.Count == 0) &&
                draft.filters != null && draft.filters.Count > 0)
            {
                draft.marked = new List<BusMarkedEntry>();
                int defaultAmt = BusConfig.IsFluidKind(kind)
                    ? Ae2.DefaultFluidBusAmountMl
                    : Ae2.DefaultItemBusAmount;
                for (int i = 0; i < draft.filters.Count && draft.marked.Count < Ae2.MaxBusMarkedEntries; i++)
                {
                    if (!string.IsNullOrEmpty(draft.filters[i]))
                    {
                        draft.marked.Add(new BusMarkedEntry
                        {
                            id = draft.filters[i],
                            amount = defaultAmt,
                        });
                    }
                }
            }

            lastErrorKey = null;
            lastInfoKey = null;
            lastCustomInfo = null;
            pickMode = false;
            selectedLiquidIndex = 0;

            Build();
        }

        /// <summary>Closes the window and drops every UI handle (game load / mod disable).</summary>
        public static void Reset()
        {
            pickMode = false;
            draft = null;
            busUniqueId = 0;
            busKind = BusKind.Storage;
            lastErrorKey = null;
            lastInfoKey = null;
            lastCustomInfo = null;
            filterHost = null;
            liquidOptions.Clear();
            selectedLiquidIndex = 0;

            CustomUIWindow old = window;
            window = null;
            if (old != null && old.IsAlive)
            {
                try
                {
                    old.Close();
                }
                catch (Exception)
                {
                    // The manager may already be tearing down with the scene.
                }
            }
        }

        private static void ClearIfCurrent(CustomUIWindow opened)
        {
            if (!ReferenceEquals(window, opened))
            {
                return;
            }

            window = null;
            filterHost = null;
            pickMode = false;
            draft = null;
            busUniqueId = 0;
            busKind = BusKind.Storage;
            lastCustomInfo = null;
            liquidOptions.Clear();
        }

        // window build

        private static void Build()
        {
            CustomUIBuilder builder = CustomUIManager.Window(Ae2.BUS_WINDOW_ID,
                L(TitleKey()), CustomUIManager.LAYER_PAPER);
            if (builder == null)
            {
                return;
            }

            CustomUIWindow opened = builder.Handle;
            window = opened;
            EnsurePickWatcher(opened);

            bool isIo = BusConfig.IsIoKind(busKind);
            builder.SetSize(WindowWidth, isIo ? IoWindowHeight : StorageWindowHeight)
                .SetDraggable(true)
                .SetCloseOnEscape(false)
                .Center();

            builder.OnClose(() => ClearIfCurrent(opened));

            if (isIo)
            {
                builder.AddLabel(L(Ae2.UI_BUS_TICK_HINT_KEY));
                BuildTargetRow(builder);
                BuildTransferModeRow(builder);
                BuildMarkedRows(builder);
                BuildStatusAndButtons(builder, includeRunNow: true);
            }
            else
            {
                BuildTargetRow(builder);
                BuildPriorityRow(builder);
                BuildBudgetRow(builder);
                BuildStorageModeRows(builder);
                BuildStorageFilterRows(builder);
                BuildStatusAndButtons(builder, includeRunNow: false);
            }

            builder.Show();
            CustomUIBuilder.RebuildLayout(opened.Rect);

            if (isIo)
            {
                RefreshMarkedList();
            }
            else
            {
                RefreshFilterList();
            }

            RefreshStatus();
            UpdatePickControls();
        }

        private static void BuildTargetRow(CustomUIBuilder builder)
        {
            List<TargetOption> options = BuildTargetOptions();
            List<string> labels = new List<string>(options.Count);
            List<string> values = new List<string>(options.Count);
            int selected = -1;
            for (int i = 0; i < options.Count; i++)
            {
                labels.Add(options[i].Label);
                values.Add(options[i].Value);
                if (selected < 0 && string.Equals(options[i].Value, draft.target, StringComparison.Ordinal))
                {
                    selected = i;
                }
            }

            if (selected < 0)
            {
                string unknown = draft.target ?? string.Empty;
                values.Add(unknown);
                labels.Add(L(Ae2.UI_BUS_TARGET_UNKNOWN_KEY) + " " + unknown);
                selected = labels.Count - 1;
            }

            builder.AddLabel(L(Ae2.UI_BUS_TARGET_LABEL_KEY));
            builder.AddDropdown(labels, selected, index =>
            {
                if (index < 0 || index >= values.Count)
                {
                    return;
                }

                draft.target = values[index];
                lastErrorKey = null;
                lastInfoKey = null;
                lastCustomInfo = null;
                RefreshStatus();
            }, "bus_target");
        }

        private static void BuildTransferModeRow(CustomUIBuilder builder)
        {
            int selected = IndexOf(Ae2.BusTransferModeIds, draft.transferMode);
            if (selected < 0)
            {
                selected = 0;
            }

            builder.AddLabel(L(Ae2.UI_BUS_TRANSFER_MODE_LABEL_KEY));
            builder.AddDropdown(new List<string>
            {
                L(Ae2.UI_BUS_TRANSFER_TRAVERSE_KEY),
                L(Ae2.UI_BUS_TRANSFER_CYCLE_KEY),
            }, selected, index =>
            {
                if (index >= 0 && index < Ae2.BusTransferModeIds.Length)
                {
                    draft.transferMode = Ae2.BusTransferModeIds[index];
                }
            }, "bus_transfer_mode");
        }

        private static void BuildMarkedRows(CustomUIBuilder builder)
        {
            bool isFluid = BusConfig.IsFluidKind(busKind);
            builder.AddLabel(MarkedHeaderText(), "bus_marked_header");
            builder.BeginScroll(MarkedListHeight);
            filterHost = builder.CurrentContainer;
            builder.End();

            builder.BeginRow(6f);
            builder.AddButton(L(isFluid ? Ae2.UI_BUS_PICK_FLUID_KEY : Ae2.UI_BUS_PICK_KEY),
                TogglePickMode, "bus_pick");
            builder.AddLabel(string.Empty, "bus_pick_hint");
            builder.AddFlexibleSpace();
            builder.End();

            if (isFluid)
            {
                BuildLiquidQuickAddRow(builder);
            }
        }

        private static void BuildLiquidQuickAddRow(CustomUIBuilder builder)
        {
            liquidOptions = BuildLiquidOptions();
            if (liquidOptions.Count == 0)
            {
                return;
            }

            if (selectedLiquidIndex < 0 || selectedLiquidIndex >= liquidOptions.Count)
            {
                selectedLiquidIndex = 0;
            }

            List<string> labels = new List<string>(liquidOptions.Count);
            for (int i = 0; i < liquidOptions.Count; i++)
            {
                labels.Add(liquidOptions[i].Label);
            }

            builder.BeginRow(6f);
            builder.AddDropdown(labels, selectedLiquidIndex, index =>
            {
                if (index >= 0 && index < liquidOptions.Count)
                {
                    selectedLiquidIndex = index;
                }
            }, "bus_liquid_select");
            builder.AddButton(L(Ae2.UI_BUS_ADD_FLUID_KEY), AddSelectedLiquid, "bus_liquid_add");
            builder.End();
        }

        private static void AddSelectedLiquid()
        {
            if (liquidOptions == null || selectedLiquidIndex < 0 || selectedLiquidIndex >= liquidOptions.Count)
            {
                return;
            }

            string liquidId = liquidOptions[selectedLiquidIndex].Id;
            if (TryAddMarked(liquidId))
            {
                lastErrorKey = null;
                lastInfoKey = Ae2.UI_BUS_PICK_ADDED_KEY;
                lastCustomInfo = null;
            }
            else if (draft != null && draft.marked != null && draft.marked.Count >= Ae2.MaxBusMarkedEntries)
            {
                lastErrorKey = Ae2.UI_BUS_MARKED_FULL_KEY;
                lastInfoKey = null;
                lastCustomInfo = null;
            }
            else
            {
                lastInfoKey = Ae2.UI_BUS_PICK_NONE_KEY;
                lastCustomInfo = null;
            }

            RefreshStatus();
        }

        private static void BuildPriorityRow(CustomUIBuilder builder)
        {
            builder.AddLabel(L(Ae2.UI_BUS_PRIORITY_LABEL_KEY));
            builder.BeginRow(6f);
            builder.AddInput("0", draft.priority.ToString(CultureInfo.InvariantCulture),
                OnPriorityChanged, "bus_priority_input", OnPriorityTyping);
            builder.AddSlider(PriorityMin, PriorityMax,
                Mathf.Clamp(draft.priority, PriorityMin, PriorityMax),
                OnPrioritySlider, true, "bus_priority_slider");
            builder.End();
        }

        private static string TitleKey()
        {
            switch (busKind)
            {
                case BusKind.Import:
                    return Ae2.UI_BUS_WINDOW_TITLE_IMPORT_KEY;
                case BusKind.Export:
                    return Ae2.UI_BUS_WINDOW_TITLE_EXPORT_KEY;
                case BusKind.FluidImport:
                    return Ae2.UI_BUS_WINDOW_TITLE_FLUID_IMPORT_KEY;
                case BusKind.FluidExport:
                    return Ae2.UI_BUS_WINDOW_TITLE_FLUID_EXPORT_KEY;
                default:
                    return Ae2.UI_BUS_WINDOW_TITLE_KEY;
            }
        }

        private static void BuildBudgetRow(CustomUIBuilder builder)
        {
            builder.AddLabel(L(Ae2.UI_BUS_BUDGET_LABEL_KEY));
            builder.BeginRow(6f);
            builder.AddInput("256", draft.budget.ToString(CultureInfo.InvariantCulture),
                OnBudgetChanged, "bus_budget_input", OnBudgetTyping);
            builder.AddSlider(1, Ae2.MaxBusBudget,
                Mathf.Clamp(draft.budget, 1, Ae2.MaxBusBudget),
                OnBudgetSlider, true, "bus_budget_slider");
            builder.End();
        }

        private static void BuildStorageModeRows(CustomUIBuilder builder)
        {
            int modeIndex = IndexOf(Ae2.BusModeIds, draft.mode);
            if (modeIndex < 0)
            {
                modeIndex = 0;
            }

            builder.AddLabel(L(Ae2.UI_BUS_MODE_LABEL_KEY));
            builder.AddDropdown(new List<string>
            {
                L(Ae2.UI_BUS_MODE_READ_WRITE_KEY),
                L(Ae2.UI_BUS_MODE_READ_ONLY_KEY),
                L(Ae2.UI_BUS_MODE_WRITE_ONLY_KEY),
            }, modeIndex, index =>
            {
                if (index >= 0 && index < Ae2.BusModeIds.Length)
                {
                    draft.mode = Ae2.BusModeIds[index];
                }
            }, "bus_mode");

            int filterIndex = IndexOf(Ae2.BusFilterModeIds, draft.filterMode);
            if (filterIndex < 0)
            {
                filterIndex = 0;
            }

            builder.AddLabel(L(Ae2.UI_BUS_FILTER_MODE_LABEL_KEY));
            builder.AddDropdown(new List<string>
            {
                L(Ae2.UI_BUS_FILTER_ALL_KEY),
                L(Ae2.UI_BUS_FILTER_ALLOW_KEY),
                L(Ae2.UI_BUS_FILTER_BLOCK_KEY),
            }, filterIndex, index =>
            {
                if (index >= 0 && index < Ae2.BusFilterModeIds.Length)
                {
                    draft.filterMode = Ae2.BusFilterModeIds[index];
                }
            }, "bus_filter_mode");
        }

        private static void BuildStorageFilterRows(CustomUIBuilder builder)
        {
            builder.AddLabel(L(Ae2.UI_BUS_FILTERS_LABEL_KEY));
            builder.BeginScroll(FilterListHeight);
            filterHost = builder.CurrentContainer;
            builder.End();

            builder.BeginRow(6f);
            builder.AddButton(L(Ae2.UI_BUS_PICK_KEY), TogglePickMode, "bus_pick");
            builder.AddLabel(string.Empty, "bus_pick_hint");
            builder.AddFlexibleSpace();
            builder.End();
        }

        private static void BuildStatusAndButtons(CustomUIBuilder builder, bool includeRunNow)
        {
            builder.AddSeparator();
            builder.AddLabel(string.Empty, "bus_status");
            builder.AddSeparator();
            builder.BeginRow(6f);
            builder.AddButton(L(Ae2.UI_BUS_SAVE_KEY), Save, "bus_save");
            if (includeRunNow)
            {
                builder.AddButton(L(Ae2.UI_BUS_RUN_NOW_KEY), RunNow, "bus_run_now");
            }

            builder.AddButton(L(Ae2.UI_BUS_CANCEL_KEY), Cancel, "bus_cancel");
            builder.AddFlexibleSpace();
            builder.End();
        }

        // target & liquid options

        private static List<TargetOption> BuildTargetOptions()
        {
            List<TargetOption> options = new List<TargetOption>
            {
                new TargetOption
                {
                    Value = Ae2.TARGET_PARENT,
                    Label = L(Ae2.UI_BUS_TARGET_PARENT_KEY),
                },
            };

            foreach (string id in Ae2.BuiltinTargetIds)
            {
                options.Add(new TargetOption
                {
                    Value = id,
                    Label = BuiltinTargetLabel(id),
                });
            }

            bool isFluid = BusConfig.IsFluidKind(busKind);
            List<GameItem> all = ScanItems();
            HashSet<int> seen = new HashSet<int>();
            List<TargetOption> containers = new List<TargetOption>();
            if (all != null)
            {
                foreach (GameItem item in all)
                {
                    if (item == null)
                    {
                        continue;
                    }

                    try
                    {
                        if (!GeneralHelper.IsItemOwned(item) || item.IsTag(Ae2.AE2_PART_TAG))
                        {
                            continue;
                        }

                        bool isContainer = item.IsTag(ContainerHelper.CONTAINER_TAG);
                        bool isLiquid = isFluid && item.IsTag(WaterHelper.LIQUID_CONTAINER_TAG);
                        if (!isContainer && !isLiquid)
                        {
                            continue;
                        }

                        int uniqueId = item.uniqueId;
                        if (uniqueId == 0 || !seen.Add(uniqueId))
                        {
                            continue;
                        }

                        string name = string.IsNullOrEmpty(item.name) ? item.identifier : item.name;
                        string suffix = " (#" + uniqueId.ToString(CultureInfo.InvariantCulture);
                        if (isLiquid)
                        {
                            long curMl = WaterHelper.GetCurrentCapacityUL(item) / 1000L;
                            long maxMl = WaterHelper.GetTotalCapacity(item) / 1000L;
                            suffix += " · " + curMl.ToString(CultureInfo.InvariantCulture) + "/" +
                                maxMl.ToString(CultureInfo.InvariantCulture) + " mL";
                        }

                        suffix += ")";
                        containers.Add(new TargetOption
                        {
                            Value = TargetResolver.ItemTarget(uniqueId),
                            Label = name + suffix,
                        });
                    }
                    catch (Exception)
                    {
                        // Destroyed item in the scan list.
                    }
                }
            }

            containers.Sort((left, right) =>
            {
                int byLabel = string.Compare(left.Label, right.Label, StringComparison.OrdinalIgnoreCase);
                return byLabel != 0
                    ? byLabel
                    : string.CompareOrdinal(left.Value, right.Value);
            });
            options.AddRange(containers);
            return options;
        }

        private static List<LiquidOption> BuildLiquidOptions()
        {
            List<LiquidOption> list = new List<LiquidOption>();
            try
            {
                if (Liquid.Liquids == null)
                {
                    return list;
                }

                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < Liquid.Liquids.Count; i++)
                {
                    Liquid liquid = Liquid.Liquids[i];
                    if (liquid == null || string.IsNullOrEmpty(liquid.identifier) || !seen.Add(liquid.identifier))
                    {
                        continue;
                    }

                    string label = !string.IsNullOrEmpty(liquid.displayName)
                        ? liquid.displayName + " (" + liquid.identifier + ")"
                        : liquid.identifier;
                    list.Add(new LiquidOption { Id = liquid.identifier, Label = label });
                }
            }
            catch (Exception)
            {
                // Ignore if Liquid registry is unavailable.
            }

            list.Sort((a, b) => string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        private static string BuiltinTargetLabel(string id)
        {
            switch (id)
            {
                case Ae2.TARGET_FRONT_COUNTER:
                    return L(Ae2.UI_BUS_TARGET_FRONT_COUNTER_KEY);
                case Ae2.TARGET_BACK_COUNTER:
                    return L(Ae2.UI_BUS_TARGET_BACK_COUNTER_KEY);
                case Ae2.TARGET_BACK_COUNTER_EXTRA:
                    return L(Ae2.UI_BUS_TARGET_BACK_COUNTER_EXTRA_KEY);
                case Ae2.TARGET_DISPLAY_CASE:
                    return L(Ae2.UI_BUS_TARGET_DISPLAY_CASE_KEY);
                case Ae2.TARGET_PLAYER_INVENTORY:
                    return L(Ae2.UI_BUS_TARGET_PLAYER_INVENTORY_KEY);
                case Ae2.TARGET_HIDDEN:
                    return L(Ae2.UI_BUS_TARGET_HIDDEN_KEY);
                case Ae2.TARGET_AFTERHOUR:
                    return L(Ae2.UI_BUS_TARGET_AFTERHOUR_KEY);
                case Ae2.TARGET_HIRELING:
                    return L(Ae2.UI_BUS_TARGET_HIRELING_KEY);
                case Ae2.TARGET_VENDING_MACHINE:
                    return L(Ae2.UI_BUS_TARGET_VENDING_MACHINE_KEY);
                case Ae2.TARGET_VENDING_FOUNTAIN:
                    return L(Ae2.UI_BUS_TARGET_VENDING_FOUNTAIN_KEY);
                case Ae2.TARGET_SOLD:
                    return L(Ae2.UI_BUS_TARGET_SOLD_KEY);
                case Ae2.TARGET_TRASH:
                    return L(Ae2.UI_BUS_TARGET_TRASH_KEY);
                default:
                    return id;
            }
        }

        private static int IndexOf(string[] values, string value)
        {
            if (values == null || value == null)
            {
                return -1;
            }

            for (int i = 0; i < values.Length; i++)
            {
                if (string.Equals(values[i], value, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }

        // priority & budget (storage bus)

        private static void OnPriorityChanged(string text)
        {
            if (!TryApplyPriority(text))
            {
                lastErrorKey = Ae2.UI_BUS_PRIORITY_INVALID_KEY;
                RefreshStatus();
                return;
            }

            lastErrorKey = null;
            SetPrioritySlider();
        }

        private static void OnPriorityTyping(string text)
        {
            if (TryApplyPriority(text))
            {
                lastErrorKey = null;
                SetPrioritySlider();
            }
        }

        private static bool TryApplyPriority(string text)
        {
            int value;
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            {
                return false;
            }

            draft.priority = value;
            return true;
        }

        private static void OnPrioritySlider(float value)
        {
            draft.priority = Mathf.RoundToInt(value);
            lastErrorKey = null;
            CustomUIElement input = window != null ? window.Get("bus_priority_input") : null;
            input?.SetString(draft.priority.ToString(CultureInfo.InvariantCulture));
        }

        private static void SetPrioritySlider()
        {
            CustomUIElement slider = window != null ? window.Get("bus_priority_slider") : null;
            slider?.SetFloat(Mathf.Clamp(draft.priority, PriorityMin, PriorityMax));
        }

        private static void OnBudgetChanged(string text)
        {
            if (!TryApplyBudget(text))
            {
                lastErrorKey = Ae2.UI_BUS_BUDGET_INVALID_KEY;
                RefreshStatus();
                return;
            }

            lastErrorKey = null;
            SetBudgetSlider();
        }

        private static void OnBudgetTyping(string text)
        {
            if (TryApplyBudget(text))
            {
                lastErrorKey = null;
                SetBudgetSlider();
            }
        }

        private static bool TryApplyBudget(string text)
        {
            int value;
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            {
                return false;
            }

            if (value <= 0 || value > Ae2.MaxBusBudget)
            {
                return false;
            }

            draft.budget = value;
            return true;
        }

        private static void OnBudgetSlider(float value)
        {
            draft.budget = Mathf.Clamp(Mathf.RoundToInt(value), 1, Ae2.MaxBusBudget);
            lastErrorKey = null;
            CustomUIElement input = window != null ? window.Get("bus_budget_input") : null;
            input?.SetString(draft.budget.ToString(CultureInfo.InvariantCulture));
        }

        private static void SetBudgetSlider()
        {
            CustomUIElement slider = window != null ? window.Get("bus_budget_slider") : null;
            slider?.SetFloat(Mathf.Clamp(draft.budget, 1, Ae2.MaxBusBudget));
        }

        // marked list (I/O buses, max 9)

        private static string MarkedHeaderText()
        {
            int count = draft != null && draft.marked != null ? draft.marked.Count : 0;
            bool isFluid = BusConfig.IsFluidKind(busKind);
            return L(isFluid ? Ae2.UI_BUS_MARKED_FLUID_LABEL_KEY : Ae2.UI_BUS_MARKED_LABEL_KEY,
                count, Ae2.MaxBusMarkedEntries);
        }

        private static void RefreshMarkedList()
        {
            if (window == null || !window.IsAlive || filterHost == null ||
                CustomUIManager.Instance == null)
            {
                return;
            }

            window.Get("bus_marked_header")?.SetText(MarkedHeaderText());

            bool isFluid = BusConfig.IsFluidKind(busKind);
            int maxAmount = isFluid ? Ae2.MaxFluidBusAmountMl : Ae2.MaxItemBusAmount;
            string unitLabel = L(isFluid ? Ae2.UI_BUS_MARKED_QTY_ML_KEY : Ae2.UI_BUS_MARKED_QTY_UNIT_KEY);

            CustomUIBuilder.ClearContainer(filterHost);
            CustomUIBuilder builder = new CustomUIBuilder(CustomUIManager.Instance, window, filterHost);
            builder.BeginColumn(4f);
            if (draft.marked == null || draft.marked.Count == 0)
            {
                builder.AddLabel(L(Ae2.UI_BUS_MARKED_EMPTY_KEY));
            }
            else
            {
                for (int i = 0; i < draft.marked.Count; i++)
                {
                    BusMarkedEntry entry = draft.marked[i];
                    if (entry == null)
                    {
                        continue;
                    }

                    string capturedId = entry.id;
                    string display = FormatEntryLabel(entry.id, isFluid);
                    string rowTitle = (i + 1).ToString(CultureInfo.InvariantCulture) + ". " + display;

                    builder.BeginRow(6f);
                    builder.AddLabel(rowTitle);
                    builder.AddFlexibleSpace();
                    builder.AddInput(
                        (isFluid ? Ae2.DefaultFluidBusAmountMl : Ae2.DefaultItemBusAmount).ToString(CultureInfo.InvariantCulture),
                        entry.amount.ToString(CultureInfo.InvariantCulture),
                        text => ApplyMarkedAmount(capturedId, text, maxAmount),
                        null,
                        text => ApplyMarkedAmount(capturedId, text, maxAmount));
                    builder.AddLabel(unitLabel);
                    builder.AddButton(L(Ae2.UI_BUS_FILTER_REMOVE_KEY), () => RemoveMarked(capturedId));
                    builder.End();
                }
            }

            builder.End();
            CustomUIBuilder.RebuildLayout(filterHost);
        }

        private static void ApplyMarkedAmount(string id, string text, int maxAmount)
        {
            if (draft == null || draft.marked == null || string.IsNullOrEmpty(id))
            {
                return;
            }

            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            {
                return;
            }

            if (parsed <= 0)
            {
                return;
            }

            int clamped = Math.Min(parsed, maxAmount);
            for (int i = 0; i < draft.marked.Count; i++)
            {
                if (draft.marked[i] != null && string.Equals(draft.marked[i].id, id, StringComparison.Ordinal))
                {
                    draft.marked[i].amount = clamped;
                    break;
                }
            }
        }

        private static void RemoveMarked(string id)
        {
            if (draft == null || draft.marked == null || string.IsNullOrEmpty(id))
            {
                return;
            }

            for (int i = draft.marked.Count - 1; i >= 0; i--)
            {
                if (draft.marked[i] != null && string.Equals(draft.marked[i].id, id, StringComparison.Ordinal))
                {
                    draft.marked.RemoveAt(i);
                    lastInfoKey = null;
                    lastErrorKey = null;
                    lastCustomInfo = null;
                    RefreshMarkedList();
                    RefreshStatus();
                    return;
                }
            }
        }

        private static bool TryAddMarked(string id)
        {
            if (draft == null || string.IsNullOrEmpty(id))
            {
                return false;
            }

            if (draft.marked == null)
            {
                draft.marked = new List<BusMarkedEntry>();
            }

            if (draft.marked.Count >= Ae2.MaxBusMarkedEntries)
            {
                return false;
            }

            for (int i = 0; i < draft.marked.Count; i++)
            {
                if (draft.marked[i] != null && string.Equals(draft.marked[i].id, id, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            int defaultAmount = BusConfig.IsFluidKind(busKind)
                ? Ae2.DefaultFluidBusAmountMl
                : Ae2.DefaultItemBusAmount;
            draft.marked.Add(new BusMarkedEntry
            {
                id = id,
                amount = defaultAmount,
            });
            RefreshMarkedList();
            return true;
        }

        private static string FormatEntryLabel(string id, bool isFluid)
        {
            if (string.IsNullOrEmpty(id))
            {
                return "?";
            }

            if (isFluid)
            {
                Liquid liquid = CellStore.FindLiquid(id);
                if (liquid != null && !string.IsNullOrEmpty(liquid.displayName))
                {
                    return liquid.displayName;
                }

                return id;
            }

            try
            {
                // Avoid spawning a full GameItem just for display unless needed; check owned items first.
                List<GameItem> all = ScanItems();
                if (all != null)
                {
                    for (int i = 0; i < all.Count; i++)
                    {
                        GameItem it = all[i];
                        if (it != null && string.Equals(it.identifier, id, StringComparison.Ordinal) &&
                            !string.IsNullOrEmpty(it.name))
                        {
                            return it.name;
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Fall back to identifier.
            }

            return id;
        }

        // storage filters

        private static void RefreshFilterList()
        {
            if (window == null || !window.IsAlive || filterHost == null ||
                CustomUIManager.Instance == null)
            {
                return;
            }

            CustomUIBuilder.ClearContainer(filterHost);
            CustomUIBuilder builder = new CustomUIBuilder(CustomUIManager.Instance, window, filterHost);
            builder.BeginColumn(4f);
            if (draft.filters == null || draft.filters.Count == 0)
            {
                builder.AddLabel(L(Ae2.UI_BUS_FILTER_EMPTY_KEY));
            }
            else
            {
                foreach (string id in draft.filters)
                {
                    string captured = id;
                    builder.BeginRow(4f);
                    builder.AddLabel(id);
                    builder.AddFlexibleSpace();
                    builder.AddButton(L(Ae2.UI_BUS_FILTER_REMOVE_KEY), () => RemoveFilter(captured));
                    builder.End();
                }
            }

            builder.End();
            CustomUIBuilder.RebuildLayout(filterHost);
        }

        private static void RemoveFilter(string id)
        {
            if (draft == null || draft.filters == null || id == null)
            {
                return;
            }

            if (draft.filters.Remove(id))
            {
                lastInfoKey = null;
                RefreshFilterList();
                RefreshStatus();
            }
        }

        private static bool TryAddFilter(string id)
        {
            if (draft == null || string.IsNullOrEmpty(id))
            {
                return false;
            }

            if (draft.filters == null)
            {
                draft.filters = new List<string>();
            }

            if (draft.filters.Count >= BusConfig.MaxFilters || draft.filters.Contains(id))
            {
                return false;
            }

            draft.filters.Add(id);
            RefreshFilterList();
            return true;
        }

        // pick mode

        private static void TogglePickMode()
        {
            if (pickMode)
            {
                CancelPick(Ae2.UI_BUS_PICK_CANCELLED_KEY);
                return;
            }

            pickMode = true;
            pickArmedFrame = Time.frameCount + 1;
            lastErrorKey = null;
            lastInfoKey = null;
            lastCustomInfo = null;
            UpdatePickControls();
            RefreshStatus();
        }

        private static void CancelPick(string infoKey)
        {
            pickMode = false;
            lastInfoKey = infoKey;
            lastCustomInfo = null;
            UpdatePickControls();
            RefreshStatus();
        }

        private static void UpdatePickControls()
        {
            if (window == null)
            {
                return;
            }

            bool isFluid = BusConfig.IsFluidKind(busKind);
            CustomUIElement button = window.Get("bus_pick");
            button?.SetText(L(pickMode
                ? Ae2.UI_BUS_PICK_CANCELLED_KEY
                : (isFluid ? Ae2.UI_BUS_PICK_FLUID_KEY : Ae2.UI_BUS_PICK_KEY)));
            CustomUIElement hint = window.Get("bus_pick_hint");
            hint?.SetText(pickMode
                ? L(isFluid ? Ae2.UI_BUS_PICK_FLUID_HINT_KEY : Ae2.UI_BUS_PICK_HINT_KEY)
                : string.Empty);
        }

        internal static void TickPick()
        {
            if (!pickMode)
            {
                return;
            }

            if (window == null || !window.IsAlive)
            {
                pickMode = false;
                return;
            }

            if (Input.GetKeyDown(KeyCode.Escape) || Input.GetMouseButtonDown(1))
            {
                CancelPick(Ae2.UI_BUS_PICK_CANCELLED_KEY);
                return;
            }

            if (Time.frameCount < pickArmedFrame || !Input.GetMouseButtonDown(0))
            {
                return;
            }

            if (PointerInsideWindow())
            {
                return;
            }

            GameItem picked = null;
            try
            {
                picked = RenderHandler.RaycastElement<GameItem>(Input.mousePosition);
            }
            catch (Exception)
            {
                picked = null;
            }

            if (picked == null)
            {
                lastInfoKey = Ae2.UI_BUS_PICK_NONE_KEY;
                lastCustomInfo = null;
                RefreshStatus();
                return;
            }

            if (BusConfig.IsFluidKind(busKind))
            {
                HandleFluidPick(picked);
                RefreshStatus();
                return;
            }

            string identifier;
            try
            {
                identifier = picked.identifier;
            }
            catch (Exception)
            {
                identifier = null;
            }

            bool added = BusConfig.IsIoKind(busKind)
                ? TryAddMarked(identifier)
                : TryAddFilter(identifier);

            if (added)
            {
                lastErrorKey = null;
                lastInfoKey = Ae2.UI_BUS_PICK_ADDED_KEY;
            }
            else if (BusConfig.IsIoKind(busKind) && draft != null && draft.marked != null &&
                draft.marked.Count >= Ae2.MaxBusMarkedEntries)
            {
                lastErrorKey = Ae2.UI_BUS_MARKED_FULL_KEY;
                lastInfoKey = null;
            }
            else
            {
                lastInfoKey = Ae2.UI_BUS_PICK_NONE_KEY;
            }

            lastCustomInfo = null;
            RefreshStatus();
        }

        private static void HandleFluidPick(GameItem picked)
        {
            try
            {
                if (!picked.IsTag(WaterHelper.LIQUID_CONTAINER_TAG))
                {
                    lastErrorKey = Ae2.UI_FLUID_NOT_CONTAINER_KEY;
                    lastInfoKey = null;
                    lastCustomInfo = null;
                    return;
                }

                int[] parts = WaterHelper.GetLiquidParts(picked);
                bool anyAdded = false;
                for (int i = 0; i < Liquid.Liquids.Count && i < parts.Length; i++)
                {
                    if (parts[i] <= 0 || Liquid.Liquids[i] == null)
                    {
                        continue;
                    }

                    if (TryAddMarked(Liquid.Liquids[i].identifier))
                    {
                        anyAdded = true;
                    }
                }

                if (anyAdded)
                {
                    lastErrorKey = null;
                    lastInfoKey = Ae2.UI_BUS_PICK_ADDED_KEY;
                }
                else if (draft != null && draft.marked != null && draft.marked.Count >= Ae2.MaxBusMarkedEntries)
                {
                    lastErrorKey = Ae2.UI_BUS_MARKED_FULL_KEY;
                    lastInfoKey = null;
                }
                else
                {
                    lastInfoKey = Ae2.UI_BUS_PICK_NONE_KEY;
                }

                lastCustomInfo = null;
            }
            catch (Exception)
            {
                lastInfoKey = Ae2.UI_BUS_PICK_NONE_KEY;
                lastCustomInfo = null;
            }
        }

        private static bool PointerInsideWindow()
        {
            RectTransform rect = window != null ? window.Rect : null;
            if (rect == null)
            {
                return false;
            }

            try
            {
                Canvas canvas = rect.GetComponentInParent<Canvas>();
                Camera camera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay
                    ? canvas.worldCamera
                    : null;
                return RectTransformUtility.RectangleContainsScreenPoint(rect, Input.mousePosition, camera);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void EnsurePickWatcher(CustomUIWindow target)
        {
            if (target == null || target.root == null)
            {
                return;
            }

            if (target.root.GetComponent<BusPickWatcher>() == null)
            {
                target.root.AddComponent<BusPickWatcher>();
            }
        }

        // status/save/run

        private static void RefreshStatus()
        {
            if (window == null)
            {
                return;
            }

            window.Get("bus_status")?.SetText(BuildStatus());
        }

        private static string BuildStatus()
        {
            if (draft == null)
            {
                return string.Empty;
            }

            GameItem bus;
            TargetStorage target;
            if (!TryResolveDraft(out bus, out target))
            {
                return AppendInfo(L(Ae2.UI_BUS_STATUS_DISCONNECTED_KEY) + " — " +
                    L(Ae2.UI_BUS_MISSING_BUS_KEY));
            }

            if (target == null || !target.IsValid)
            {
                string error = target != null && !string.IsNullOrEmpty(target.ErrorKey)
                    ? L(target.ErrorKey)
                    : L(Ae2.UI_BUS_ERROR_NO_TARGET_KEY);
                return AppendInfo(L(Ae2.UI_BUS_STATUS_DISCONNECTED_KEY) + " — " + error);
            }

            string countText = BusConfig.IsFluidKind(busKind)
                ? L(Ae2.UI_BUS_STATUS_FLUIDS_KEY, target.CountLiquidContainers())
                : L(Ae2.UI_BUS_STATUS_ITEMS_KEY, target.CountItems());
            return AppendInfo(L(Ae2.UI_BUS_STATUS_CONNECTED_KEY) + " · " + countText);
        }

        private static string AppendInfo(string text)
        {
            if (!string.IsNullOrEmpty(lastErrorKey))
            {
                text += " · " + L(lastErrorKey);
            }

            if (!string.IsNullOrEmpty(lastInfoKey))
            {
                text += " · " + L(lastInfoKey);
            }

            if (!string.IsNullOrEmpty(lastCustomInfo))
            {
                text += " · " + lastCustomInfo;
            }

            return text;
        }

        private static bool TryResolveDraft(out GameItem bus, out TargetStorage target)
        {
            bus = null;
            target = null;
            if (draft == null || busUniqueId == 0)
            {
                return false;
            }

            List<GameItem> all = ScanItems();
            if (all == null)
            {
                return false;
            }

            foreach (GameItem item in all)
            {
                if (item == null)
                {
                    continue;
                }

                try
                {
                    if (item.uniqueId == busUniqueId && item.IsTag(TagForKind()))
                    {
                        bus = item;
                        break;
                    }
                }
                catch (Exception)
                {
                    // Destroyed item in the scan list.
                }
            }

            if (bus == null)
            {
                return false;
            }

            target = TargetResolver.Resolve(draft.target, bus, all);
            return true;
        }

        private static string TagForKind()
        {
            switch (busKind)
            {
                case BusKind.Import:
                    return Ae2.AE2_IMPORT_BUS_TAG;
                case BusKind.Export:
                    return Ae2.AE2_EXPORT_BUS_TAG;
                case BusKind.FluidImport:
                    return Ae2.AE2_FLUID_IMPORT_BUS_TAG;
                case BusKind.FluidExport:
                    return Ae2.AE2_FLUID_EXPORT_BUS_TAG;
                default:
                    return Ae2.AE2_STORAGE_BUS_TAG;
            }
        }

        private static bool SaveInternal(out GameItem savedBus)
        {
            savedBus = null;
            if (draft == null)
            {
                return false;
            }

            BusConfig outgoing = draft.Clone();
            if (BusConfig.IsIoKind(busKind))
            {
                // Keep filters synced with marked ids so ImportBusInterceptor and diagnostics stay consistent.
                outgoing.filters = new List<string>();
                if (outgoing.marked != null)
                {
                    for (int i = 0; i < outgoing.marked.Count; i++)
                    {
                        if (outgoing.marked[i] != null && !string.IsNullOrEmpty(outgoing.marked[i].id))
                        {
                            outgoing.filters.Add(outgoing.marked[i].id);
                        }
                    }
                }

                outgoing.filterMode = outgoing.filters.Count > 0
                    ? Ae2.BUS_FILTER_ALLOW
                    : Ae2.BUS_FILTER_ALL;
            }

            outgoing.Normalize();

            if (!TryResolveDraft(out GameItem bus, out _))
            {
                lastErrorKey = Ae2.UI_BUS_MISSING_BUS_KEY;
                RefreshStatus();
                return false;
            }

            if (!BusConfigCodec.Write(bus, outgoing))
            {
                lastErrorKey = Ae2.UI_BUS_MISSING_BUS_KEY;
                RefreshStatus();
                return false;
            }

            draft = outgoing;
            savedBus = bus;

            NetworkStorage.Current.Invalidate();
            TerminalWindow.RefreshIfOpen();

            if (busKind == BusKind.Import)
            {
                List<GameItem> all = ScanItems();
                if (all != null)
                {
                    ImportBusInterceptor.RebuildBindings(all);
                }
            }

            if (BusConfig.IsIoKind(busKind))
            {
                BusTicker.Start();
            }

            return true;
        }

        private static void Save()
        {
            if (!SaveInternal(out _))
            {
                return;
            }

            lastErrorKey = null;
            lastInfoKey = Ae2.UI_BUS_SAVED_KEY;
            lastCustomInfo = null;
            RefreshStatus();
        }

        private static void RunNow()
        {
            if (!SaveInternal(out GameItem bus) || bus == null)
            {
                return;
            }

            List<GameItem> all = ScanItems();
            if (all == null)
            {
                return;
            }

            if (!NetworkPower.IsOnline(all))
            {
                lastErrorKey = Ae2.UI_POWER_OFFLINE_ERROR_KEY;
                lastInfoKey = null;
                lastCustomInfo = null;
                RefreshStatus();
                return;
            }

            NetworkStorage network = NetworkStorage.Current;
            network.RebuildFrom(all);

            lastErrorKey = null;
            lastInfoKey = null;
            if (busKind == BusKind.Import)
            {
                int moved = BusLogic.RunImportBus(network, bus, all, CellStore.Log);
                lastCustomInfo = L(Ae2.UI_BUS_RUN_DONE_KEY, moved);
            }
            else if (busKind == BusKind.Export)
            {
                int moved = BusLogic.RunExportBus(network, bus, all, CellStore.Log, out _);
                lastCustomInfo = L(Ae2.UI_BUS_RUN_DONE_KEY, moved);
            }
            else if (busKind == BusKind.FluidImport)
            {
                long movedUL = BusLogic.RunFluidImportBus(network, bus, all, CellStore.Log);
                lastCustomInfo = L(Ae2.UI_BUS_RUN_FLUID_DONE_KEY, movedUL / 1000L);
            }
            else if (busKind == BusKind.FluidExport)
            {
                long movedUL = BusLogic.RunFluidExportBus(network, bus, all, CellStore.Log);
                lastCustomInfo = L(Ae2.UI_BUS_RUN_FLUID_DONE_KEY, movedUL / 1000L);
            }

            network.Invalidate();
            TerminalWindow.RefreshIfOpen();
            RefreshStatus();
        }

        private static void Cancel()
        {
            if (window != null && window.IsAlive)
            {
                window.Close();
            }
        }

        // helpers

        private static List<GameItem> ScanItems()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                return null;
            }

            try
            {
                return PlayerStore.Instance.FindAllItem();
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string L(string key, params object[] args)
        {
            return ModHelper.GetLocalized(Ae2.MOD_ID, key, args);
        }
    }

    /// <summary>
    /// Input pump for "add from world" pick mode. Attached to the bus window root so Unity destroys it
    /// together with the window; its Update early-outs unless pick mode is active.
    /// </summary>
    internal sealed class BusPickWatcher : MonoBehaviour
    {
        private void Update()
        {
            BusWindow.TickPick();
        }
    }
}
