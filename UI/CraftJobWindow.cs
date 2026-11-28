// two-step craft window, opened by clicking a craftable row in the terminal's 存储 list.
//
// Step 1: quantity + Cancel/Confirm.
// Step 2: single-step (inputs required vs available, missing highlighted red, output count),
// a CPU list showing used/total capacity and parallelism (ineligible CPUs show the reason
// and cannot be selected), then Cancel/Confirm.
// Step 3: the submitted job id and state.
//
// The window keeps only ids/counts (CraftingPlan has no live GameItem/GameInventory references), so
// it can stay static across frames without violating the "no static item references" rule. Every
// confirm re-evaluates the , so a CPU that lost capacity or was removed cannot accept a stale
// job. will replace the with the recursive tree; the window structure stays.
using System;
using System.Collections.Generic;
using System.Globalization;
using AE2DeepSpace.Core;
using TMPro;
using UnityEngine;

namespace AE2DeepSpace.UI
{
    public static class CraftJobWindow
    {
        private const string WindowId = Ae2.MOD_ID + ".craft_job";
        private const float WindowWidth = 540f;
        private const float Step1Height = 210f;
        private const float Step2Height = 480f;
        private const float Step2RecursiveHeight = 560f;
        private const float ResultHeight = 220f;
        private const float PlanTreeHeight = 160f;
        private const float CpuListHeight = 140f;
        private const float LabelSpacing = 6f;

        private static CustomUIWindow window;
        private static RectTransform contentHost;
        private static string requestedId = string.Empty;
        private static string quantityText = "1";
        private static string statusText = string.Empty;
        private static string resultJobId = string.Empty;
        private static string resultState = string.Empty;
        private static int step;
        private static int selectedCpuId;
        private static CraftingPlan plan;

        /// <summary>Opens the window for one craftable output id. Never stores the item itself.</summary>
        public static void Open(string identifier)
        {
            if (CustomUIManager.Instance == null || string.IsNullOrEmpty(identifier))
            {
                return;
            }

            Reset();
            requestedId = identifier;
            quantityText = "1";
            statusText = string.Empty;
            step = 0;
            selectedCpuId = 0;
            plan = null;
            resultJobId = string.Empty;
            resultState = string.Empty;

            CustomUIBuilder builder = CustomUIManager.Window(WindowId,
                L(Ae2.UI_JOB_PLAN_TITLE_KEY), CustomUIManager.LAYER_PAPER);
            if (builder == null)
            {
                requestedId = string.Empty;
                return;
            }

            CustomUIWindow opened = builder.Handle;
            window = opened;
            contentHost = opened != null ? opened.ContentRoot : null;
            builder.SetSize(WindowWidth, Step1Height).SetDraggable(true).Center();
            builder.OnClose(() => ClearIfCurrent(opened));
            builder.Show();

            Render();
        }

        /// <summary>Terminal close/reset: the craft window belongs to the terminal session.</summary>
        public static void Reset()
        {
            CloseWindow();
            requestedId = string.Empty;
            quantityText = "1";
            statusText = string.Empty;
            resultJobId = string.Empty;
            resultState = string.Empty;
            step = 0;
            selectedCpuId = 0;
            plan = null;
        }

        private static void CloseWindow()
        {
            CustomUIWindow old = window;
            window = null;
            contentHost = null;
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
            contentHost = null;
        }

        private static void Render()
        {
            if (window == null || !window.IsAlive || contentHost == null ||
                CustomUIManager.Instance == null)
            {
                return;
            }

            CustomUIBuilder.ClearContainer(contentHost);
            CustomUIBuilder builder = new CustomUIBuilder(CustomUIManager.Instance, window, contentHost);
            builder.BeginColumn(LabelSpacing);
            if (step == 0)
            {
                RenderQuantity(builder);
            }
            else if (step == 1)
            {
                RenderPlan(builder);
            }
            else
            {
                RenderResult(builder);
            }

            builder.End();
            CustomUIBuilder.RebuildLayout(contentHost);

            float height = step == 0
                ? Step1Height
                : (step == 1
                    ? (plan != null && plan.IsRecursive ? Step2RecursiveHeight : Step2Height)
                    : ResultHeight);
            window.SetSize(WindowWidth, height);
            window.Center();
        }

        // step 1

        private static void RenderQuantity(CustomUIBuilder builder)
        {
            // No element ids: CustomUIWindow keeps every registered id for the lifetime of the
            // window, so re-rendering the same content would overwrite ids and log a warning each
            // time. Nothing here looks elements up by id.
            builder.AddLabel(L(Ae2.UI_JOB_PLAN_STEP1_KEY, DisplayName(requestedId)));
            builder.BeginRow(6f);
            builder.AddLabel(L(Ae2.UI_JOB_QUANTITY_LABEL_KEY));
            builder.AddInput("1", quantityText, OnQuantityChanged);
            builder.End();
            AddStatus(builder);
            builder.BeginRow(6f);
            builder.AddButton(L(Ae2.UI_JOB_PLAN_CANCEL_KEY), CloseWindow);
            builder.AddFlexibleSpace();
            builder.AddButton(L(Ae2.UI_JOB_PLAN_CONFIRM_KEY), ConfirmQuantity);
            builder.End();
        }

        private static void OnQuantityChanged(string value)
        {
            quantityText = value ?? string.Empty;
        }

        private static void ConfirmQuantity()
        {
            if (!int.TryParse(quantityText, NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out int count) || count <= 0 || count > CraftingJobs.MaxRequestedCount)
            {
                statusText = L(Ae2.UI_JOB_ERROR_QTY_KEY);
                Render();
                return;
            }

            CraftingPlan built = CraftingJobs.BuildPlan(requestedId, count);
            if (built == null || !built.Ok)
            {
                string errKey = string.IsNullOrEmpty(built?.ErrorKey)
                    ? Ae2.UI_JOB_ERROR_UNKNOWN_KEY
                    : built.ErrorKey;
                statusText = !string.IsNullOrEmpty(built?.CycleDetail)
                    ? L(errKey, built.CycleDetail)
                    : L(errKey);
                Render();
                return;
            }

            plan = built;
            selectedCpuId = FirstEligibleCpu(built);
            statusText = string.Empty;
            step = 1;
            Render();
        }

        // step 2

        private static void RenderPlan(CustomUIBuilder builder)
        {
            if (plan == null)
            {
                statusText = L(Ae2.UI_JOB_ERROR_UNKNOWN_KEY);
                step = 0;
                RenderQuantity(builder);
                return;
            }

            builder.AddLabel(L(plan.IsRecursive
                ? Ae2.UI_JOB_PLAN_STEP2_TREE_KEY
                : Ae2.UI_JOB_PLAN_STEP2_KEY));
            if (plan.IsProcessing && !plan.IsRecursive)
            {
                builder.AddLabel(L(Ae2.UI_JOB_PROCESSING_QUEUED_KEY));
            }

            if (plan.IsRecursive && plan.TreeNodes.Count > 0)
            {
                builder.AddLabel(L(Ae2.UI_JOB_PLAN_TREE_HEADER_KEY, plan.PlanSteps.Count));
                builder.BeginScroll(PlanTreeHeight);
                builder.BeginColumn(2f);
                for (int i = 0; i < plan.TreeNodes.Count; i++)
                {
                    CraftingPlanTreeNode node = plan.TreeNodes[i];
                    string indent = node.Depth > 0 ? new string(' ', node.Depth * 2) + "- " : string.Empty;
                    string kindTag = node.ToCraft > 0
                        ? " [" + L(node.IsProcessing
                            ? Ae2.UI_JOB_KIND_PROCESSING_KEY
                            : Ae2.UI_JOB_KIND_CRAFTING_KEY) + "]"
                        : string.Empty;
                    string lineText = node.Missing > 0
                        ? indent + L(Ae2.UI_JOB_PLAN_TREE_MISSING_KEY, DisplayName(node.Id),
                            node.Required, node.FromStock, node.Missing)
                        : indent + L(Ae2.UI_JOB_PLAN_TREE_NODE_KEY, DisplayName(node.Id) + kindTag,
                            node.Required, node.FromStock, node.ToCraft);
                    builder.AddLabel(lineText);
                    if (node.Missing > 0)
                    {
                        builder.Last?.SetTextColor(new Color(1f, 0.45f, 0.35f, 1f));
                    }
                }

                builder.End();
                builder.End();

                if (plan.Byproducts.Count > 0)
                {
                    List<string> byp = new List<string>(plan.Byproducts.Count);
                    for (int i = 0; i < plan.Byproducts.Count; i++)
                    {
                        byp.Add(DisplayName(plan.Byproducts[i].Id) + " x" +
                            plan.Byproducts[i].Count.ToString(CultureInfo.InvariantCulture));
                    }

                    builder.AddLabel(L(Ae2.UI_JOB_PLAN_BYPRODUCTS_KEY, string.Join(", ", byp.ToArray())));
                }
            }
            else
            {
                for (int i = 0; i < plan.Inputs.Count; i++)
                {
                    CraftingPlanLine line = plan.Inputs[i];
                    bool missing = line.Available < line.Required;
                    string text = L(Ae2.UI_JOB_PLAN_INPUT_KEY, DisplayName(line.Id), line.Required,
                        line.Available);
                    if (missing)
                    {
                        text += "  " + L(Ae2.UI_JOB_PLAN_MISSING_KEY);
                    }

                    builder.AddLabel(text);
                    if (missing)
                    {
                        builder.Last?.SetTextColor(new Color(1f, 0.45f, 0.35f, 1f));
                    }
                }

                for (int i = 0; i < plan.Outputs.Count; i++)
                {
                    CraftingPlanLine line = plan.Outputs[i];
                    builder.AddLabel(L(Ae2.UI_JOB_PLAN_OUTPUT_KEY, DisplayName(line.Id), line.Count));
                }
            }

            if (plan.PeakUnits > 0)
            {
                builder.AddLabel(L(Ae2.UI_JOB_PLAN_PEAK_KEY, plan.PeakUnits));
            }

            NetworkPowerStatus power = NetworkPower.EvaluateLive();
            bool offline = power.PowerEnabled && !power.Online;
            if (offline)
            {
                AddReasonLabel(builder, L(Ae2.UI_POWER_OFFLINE_BANNER_KEY));
            }

            builder.AddSpace(4f); // the separator prefab is not guaranteed to be assigned
            builder.AddLabel(L(Ae2.UI_JOB_PLAN_CPUS_KEY));

            builder.BeginScroll(CpuListHeight);
            builder.BeginColumn(3f);
            if (plan.Cpus.Count == 0)
            {
                AddReasonLabel(builder, L(Ae2.UI_JOB_PLAN_NO_CPU_KEY));
            }
            else
            {
                for (int i = 0; i < plan.Cpus.Count; i++)
                {
                    CraftingPlanCpu cpu = plan.Cpus[i];
                    string text = L(Ae2.UI_JOB_PLAN_CPU_OPTION_KEY, cpu.CpuId, cpu.Used,
                        cpu.Capacity, cpu.Parallelism);
                    if (!cpu.Eligible)
                    {
                        text += "  " + L(string.IsNullOrEmpty(cpu.ReasonKey)
                            ? Ae2.UI_JOB_ERROR_NO_CPU_KEY
                            : cpu.ReasonKey);
                    }

                    int capturedId = cpu.CpuId;
                    builder.AddButton(text, () => SelectCpu(capturedId));
                    CustomUIElement row = builder.Last;
                    if (row != null)
                    {
                        // Ineligible rows stay visible so the reason is discoverable, but cannot
                        // become the selected CPU.
                        row.SetInteractable(cpu.Eligible);
                        if (!cpu.Eligible)
                        {
                            row.SetTextColor(new Color(1f, 0.55f, 0.45f, 1f));
                        }
                        else if (cpu.CpuId == selectedCpuId)
                        {
                            row.SetTextColor(new Color(0.55f, 1f, 0.6f, 1f));
                        }
                    }
                }
            }

            builder.End();
            builder.End();

            if (!HasEligibleCpu(plan))
            {
                AddReasonLabel(builder, L(Ae2.UI_JOB_PLAN_NO_CPU_KEY));
            }

            AddStatus(builder);
            builder.BeginRow(6f);
            builder.AddButton(L(Ae2.UI_JOB_PLAN_CANCEL_KEY), CloseWindow);
            builder.AddFlexibleSpace();
            builder.AddButton(L(Ae2.UI_JOB_PLAN_CONFIRM_KEY), ConfirmSubmit);
            builder.Last?.SetInteractable(!offline && !plan.HasMissing && !plan.HasCycle &&
                HasEligibleCpu(plan) && IsSelectedEligible(plan));
            builder.End();
        }

        private static void AddReasonLabel(CustomUIBuilder builder, string text)
        {
            builder.AddLabel(text);
            builder.Last?.SetTextColor(new Color(1f, 0.55f, 0.45f, 1f));
        }

        private static void SelectCpu(int cpuId)
        {
            selectedCpuId = cpuId;
            statusText = string.Empty;
            Render();
        }

        private static void ConfirmSubmit()
        {
            if (plan == null || string.IsNullOrEmpty(requestedId))
            {
                CloseWindow();
                return;
            }

            // Re-evaluate against the live network/CPUs. A stale window must not write a job the
            // engine would immediately fail (or double-book a CPU).
            CraftingPlan fresh = CraftingJobs.BuildPlan(requestedId, plan.RequestedCount);
            if (fresh == null || !fresh.Ok)
            {
                statusText = L(string.IsNullOrEmpty(fresh?.ErrorKey)
                    ? Ae2.UI_JOB_ERROR_UNKNOWN_KEY
                    : fresh.ErrorKey);
                plan = fresh != null && fresh.Ok ? fresh : plan;
                Render();
                return;
            }

            plan = fresh;
            CraftingPlanCpu chosen = FindCpu(fresh, selectedCpuId);
            if (chosen == null || !chosen.Eligible)
            {
                selectedCpuId = FirstEligibleCpu(fresh);
                statusText = L(Ae2.UI_JOB_PLAN_STALE_KEY);
                Render();
                return;
            }

            JobSubmitResult result = CraftingJobs.SubmitToCpu(requestedId, fresh.RequestedCount,
                chosen.CpuId);
            if (result == null || !result.Ok)
            {
                string errKey = string.IsNullOrEmpty(result?.ErrorKey)
                    ? Ae2.UI_JOB_ERROR_UNKNOWN_KEY
                    : result.ErrorKey;
                statusText = !string.IsNullOrEmpty(result?.Detail)
                    ? L(errKey, result.Detail)
                    : L(errKey);
                Render();
                return;
            }

            resultJobId = result.Job != null ? result.Job.id : string.Empty;
            resultState = result.Job != null ? result.Job.state : string.Empty;
            statusText = string.Empty;
            step = 2;
            Render();
            TerminalWindow.RefreshJobsAfterSubmit();
        }

        // step 3

        private static void RenderResult(CustomUIBuilder builder)
        {
            builder.AddLabel(L(Ae2.UI_JOB_PLAN_RESULT_KEY, resultJobId,
                L(CraftingJobs.StateLabelKey(resultState))));
            if (string.Equals(resultState, CraftingJobs.STATE_QUEUED, StringComparison.Ordinal))
            {
                builder.AddLabel(L(Ae2.UI_JOB_PROCESSING_QUEUED_KEY));
            }

            builder.BeginRow(6f);
            builder.AddFlexibleSpace();
            builder.AddButton(L(Ae2.UI_JOB_PLAN_CLOSE_KEY), CloseWindow);
            builder.End();
        }

        // helpers

        private static void AddStatus(CustomUIBuilder builder)
        {
            if (!string.IsNullOrEmpty(statusText))
            {
                builder.AddLabel(statusText);
                builder.Last?.SetTextColor(new Color(1f, 0.55f, 0.45f, 1f));
            }
        }

        private static bool HasEligibleCpu(CraftingPlan value)
        {
            return FirstEligibleCpu(value) != 0;
        }

        private static bool IsSelectedEligible(CraftingPlan value)
        {
            CraftingPlanCpu cpu = FindCpu(value, selectedCpuId);
            return cpu != null && cpu.Eligible;
        }

        private static int FirstEligibleCpu(CraftingPlan value)
        {
            if (value == null || value.Cpus == null)
            {
                return 0;
            }

            for (int i = 0; i < value.Cpus.Count; i++)
            {
                CraftingPlanCpu cpu = value.Cpus[i];
                if (cpu != null && cpu.Eligible)
                {
                    return cpu.CpuId;
                }
            }

            return 0;
        }

        private static CraftingPlanCpu FindCpu(CraftingPlan value, int cpuId)
        {
            if (value == null || value.Cpus == null || cpuId == 0)
            {
                return null;
            }

            for (int i = 0; i < value.Cpus.Count; i++)
            {
                CraftingPlanCpu cpu = value.Cpus[i];
                if (cpu != null && cpu.CpuId == cpuId)
                {
                    return cpu;
                }
            }

            return null;
        }

        private static string DisplayName(string identifier)
        {
            return PatternDataCodec.ItemDisplayName(identifier);
        }

        private static string L(string key, params object[] args)
        {
            // localization is loaded before any item/UI hook runs.
            return ModHelper.GetLocalized(Ae2.MOD_ID, key, args);
        }
    }
}
