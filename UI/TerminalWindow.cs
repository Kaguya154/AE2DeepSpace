// ME Terminal, STORAGE page (items only), revised for in-game feedback.
//
// Layout :
// * Window id ae2_deepspace.terminal, paper layer (the layer the game's own item windows use:
// storage coordinator 83646, hoppers 41517/41736; paper sorts below the drag overlay, unlike the
// topmost "overlay" layer), draggable, resized as a whole by the terminal-length control.
// * Tabs 存储 / 样板 / 任务. 存储 is the item/fluid grid; 可合成 rows open the two-step craft
// window ; 样板 opens the standalone editor; 任务 lists CPU jobs/progress/errors and
// cancels. There is no dedicated 合成 page.
// * A top bar directly under the tabs, left→right:
// sort attribute (cycles 名称/模组/数量), view source (已存储/可合成/全部),
// view type (全部/仅物品/仅流体), sort order (正序/倒序), terminal length (cycles),
// flexible space, search box right-aligned.
// The second top-bar row holds the drop hint and a reserved anchor for the real
// GameGridInventory drop zone (see UI/TerminalDropZone.cs).
// * The 9-column grid uses the full window width. Cell width is chosen so all 9 columns plus the
// scrollbar fit; the scrollbar is hidden unless the content exceeds the viewport.
// * Count labels are bottom-right, smaller, bold and outlined against the item art.
// * Search keeps focus because typing only clears/repopulates the grid. Sort/source/type/order/
// length changes preserve the search text and the normalized scroll position.
//
// DROP TARGET: CustomUI buttons cannot receive game drags. ItemMouseDragHandler.UpdateDropTarget
// (217100-217180) resolves drops with RenderHandler.RaycastElement<GameItem> /
// RaycastFindParentElement<GameInventory> (213349/213368), which require a TreeNodeRender whose
// PixelElement is a GameInventory. TerminalDropZone embeds a real 2x1 GameGridInventory into the
// window's Unity canvas and positions/scales it to the game's pixel scale. Its
// onSlotAddItemEndFunc inserts each dropped item into NetworkStorage and consumes exactly the
// inserted amount, leaving any remainder in the drop grid.
//
// SEAMS for 可合成 lists EVERY usable processing-pattern primary output (stored or not,
// always "+"), while 全部 merges those rows with the stored variants without duplicates and keeps the
// stored count (even 1); only a not-stored craftable row renders "+" instead of a count.
//
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using AE2DeepSpace.Core;
using AE2DeepSpace.Items;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace AE2DeepSpace.UI
{
    public static class TerminalWindow
    {
        public const string WindowId = Ae2.MOD_ID + ".terminal";

        // Layout. Cells are square (the feedback screenshot showed wide rectangles); CellSize leaves
        // room for the vertical scrollbar so the 9th column is never clipped.
        private const int Columns = 9;
        private const float CellSize = 64f;
        private const float GridSpacing = 4f;
        private const float WindowWidth = 720f;
        private const float ChromeHeight = 200f; // title + tabs + top bar + content padding
        private const float ScreenMargin = 80f;
        private const int MinRows = 3;
        private const int MaxAutoRows = 30;
        private const float RowPitch = CellSize + GridSpacing;
        private const float SearchWidth = 220f;

        // In-memory terminal settings. 3B-2 persists these; 3B-1 deliberately starts fresh.
        private enum StorageFilter
        {
            All,
            Items,
            Fluids,
        }

        private enum StorageSort
        {
            Name,
            Mod,
            Count,
        }

        private enum ViewSource
        {
            Stored,
            Craftable,
            All,
        }

        private enum TerminalLength
        {
            Shortest,
            Short,
            Medium,
            Long,
            Longest,
        }

        // Unified storage-page cell: exactly one of Item/Fluid is non-null. Internal so the 样板 page
        // can render the same list with the same filters/sort .
        internal sealed class TerminalEntry
        {
            public ItemVariantView Item;
            public FluidVariantView Fluid;

            // True when a provider pattern can produce this output. Craftable-only rows carry a
            // synthetic ItemVariantView (Id/StateKey/Sample, Count 0) and render the "+" glyph instead
            // of a count; merged rows keep the stored view and show the stored count when it is > 1.
            public bool Craftable;

            public bool IsFluid => Fluid != null;

            public string Id => IsFluid
                ? (Fluid != null ? Fluid.LiquidId : string.Empty)
                : (Item != null ? Item.Id : string.Empty);

            public string StateKey => IsFluid || Item == null ? string.Empty : Item.StateKey;

            // Mixed-list quantity axis : item units vs fluid mL, both long.
            public long Count => IsFluid
                ? (Fluid != null ? Fluid.AmountUL / 1000L : 0L)
                : (Item != null ? Item.Count : 0);
        }

        private static StorageFilter filter = StorageFilter.All;
        private static StorageSort sort = StorageSort.Name;
        private static ViewSource source = ViewSource.Stored;
        private static bool descending;
        private static TerminalLength length = TerminalLength.Medium;
        private static string searchText = string.Empty;

        // UI handles only (no static GameItem/GameInventory field). The drop zone component owns the
        // single GameGridInventory instance and is nulled on mod disable / game load.
        private static CustomUIWindow window;
        private static RectTransform gridHost;
        private static ScrollRect scrollRect;
        private static TerminalDropZone dropZone;
        // Cancels a queued DeferredScrollbarCheck when the window closes or resets. The deferred
        // callback runs one frame after scheduling; without this generation guard it can re-attach
        // the drop host into a window that was already closed/rebuilt (leading to grid Validate on
        // destroyed item elements).
        private static int dropZoneGeneration;
        private static Scrollbar trackedScrollbar;
        private static readonly List<GameObject> HiddenScrollVisuals = new List<GameObject>();
        private static int visibleRowCount;
        private static int contentRowCount;

        // (design change): the 样板 tab is an ACTION. It does not render an embedded
        // page; clicking it opens the standalone pattern editor window (separate paper-layer window)
        // while 存储 stays visible behind it.
        private static Button storageTabButton;
        private static Button patternsTabButton;
        private static Button jobsTabButton;

        // gesture diagnostics. A click on a CustomUI cell never sets ItemMouseDragHandler's
        // private currentItem , so "held item"
        // is null for terminal clicks. These counters prove that a click reached the terminal and the
        // F9 "Probe Fluid Gesture" command dumps them. Nothing here runs per frame.
        private static int leftClickCellCount;
        private static int rightClickCellCount;
        private static int rightClickRelayCount;
        private static int rightClickSuppressedCount;
        private static int fluidGestureCount;
        private static string lastLeftClickCell = "none";
        private static string lastRightClickCell = "none";
        private static string lastFluidOutcome = "none";

        // Last "item left the drop grid / was placed into an inventory" transform report. The drop
        // grid is scaled to 68/16 = 4.25 canvas units per 16 px cell (TerminalDropZone.AttachToHost);
        // the game's Expel -> TreeNodeRender.ResetParent (214319) re-parents with
        // worldPositionStays: true, which bakes that 4.25 into the item's handler.localScale. The
        // reset normalizes it back to 1 (Core/ItemPresentation.cs). Surfaced by F9 "Probe Fluid
        // Gesture" as lastReturn=.
        private static string lastItemTransform = "none";

        // ModSourceHelper.GetItemModName needs a GameItem (53529), so sort-by-mod resolves a probe item
        // once per identifier and caches the label. null is normalized to "" (base-game = vanilla).
        private static readonly Dictionary<string, string> ModNameCache =
            new Dictionary<string, string>(StringComparer.Ordinal);

        // craftable index

        // Provider pattern slots indexed by their primary item output. Holds only synthesized
        // ItemVariantView values (strings + ItemSnapshot), never a live GameItem/GameInventory, so the
        // cache may stay static safely. Invalidated by Open/Reset and by provider pattern changes.
        private static readonly Dictionary<string, ItemVariantView> CraftableViews =
            new Dictionary<string, ItemVariantView>(StringComparer.Ordinal);

        // Item-definition snapshots for craftable outputs that are not stored in the network. Probes
        // are factory products destroyed immediately (same contract as ModName); only DTOs are kept.
        private static readonly Dictionary<string, ItemSnapshot> SnapshotCache =
            new Dictionary<string, ItemSnapshot>(StringComparer.Ordinal);

        private static bool craftableIndexValid;
        private static bool providerRepaintScheduled;
        // Bumped on EVERY provider-craftable change. A deferred repaint captures the revision it
        // was scheduled for; a change that lands in the meantime (e.g. an insert followed by a
        // removal in the same frame) is therefore detectable, and the repaint still runs after it.
        private static int craftableRevision;

        // crafting job page
        // UI-text/handle state only; no GameItem/GameInventory is ever kept here. 可合成 clicks open
        // the two-step CraftJobWindow; the 任务 page repopulates from the CPU job tags on open /
        // Refresh / after any action.
        private const float JobsListHeight = 300f;
        private const float JobRowSpacing = 6f;
        private const float JobRowHeight = 100f;
        private static RectTransform jobsHost;
        // ScrollRect that owns jobsHost. Its content is configured with a vertical layout plus a
        // ContentSizeFitter (pattern-editor list pattern); without that the content rect stays
        // zero-height and the rows are clipped/invisible even though they exist.
        private static ScrollRect jobsScroll;
        // Plain (non-scroll) list host shown for small job counts; the ScrollRect proved unreliable
        // for this page and a short list must always be visible. Jobs above the threshold use the
        // scroll content (jobsHost) instead.
        private static RectTransform jobsPlainHost;
        private static RectTransform jobsPageRoot;
        private static bool jobsUseScroll;
        private const int JobsScrollThreshold = 5;
        // Set when the 任务 tab is activated. The next tick/refresh repaints once even if the job
        // revision is unchanged, so selecting the tab always repaints the rows.
        private static bool jobsActivationRepaintPending;

        // Last job/cpu revision rendered into jobsHost. RefreshJobsIfChanged rebuilds only when one of
        // these differs, which is the ticker-facing seam for submit/step/completion/failure/cancel and
        // CPU membership changes. They are set only after a successful populate.
        private static int jobsRevisionSeen;
        private static int jobsCpuGenerationSeen;
        private static bool jobsPagePopulated;
        // Number of rows produced by the last real PopulateJobsList call (diagnostic/test counter).
        internal static int JobsRowsBuilt { get; private set; }
        // explicit "the player is looking at the 任务 tab" flag. Unity reports
        // activeInHierarchy=false for a tab's content while its parent page is inactive even when the
        // window itself is open (the tab system only activates one page), so visibility is tracked
        // from tab clicks instead of from the content object.
        private static bool jobsTabSelected;
        // True once Open finished building the terminal. The activator component is added while the
        // pages are still being constructed, so its first OnEnable must not repopulate mid-build.
        private static bool jobsActivatorReady;
        // Refresh-attempt diagnostics/test seams. Attempts counts every ticker call; Repopulated
        // counts calls that actually rebuilt the rows.
        internal static int JobsRefreshAttempts { get; private set; }
        internal static int JobsRefreshRepopulated { get; private set; }

        // store burst (perf)
        //
        // A drag of N items used to rebuild the network and repaint the grid for EVERY item. The
        // insert itself is already one native pass (the drop grid's maxSlotAmountItemFunc is
        // int.MaxValue), so the per-item cost was entirely our own Invalidate/Rebuild/PopulateGrid.
        // Now each successful store only writes to the already-built NetworkStorage and bumps these
        // counters; one trailing-debounced flush performs the single rebuild + repaint. Counters are
        // primitives only: no GameItem/GameInventory is ever kept in a static field here.
        private const int StoreBurstDelayMs = 150;
        // static readonly (not const) so the compiler does not flag the diagnostic block unreachable.
        private static readonly bool VerboseStoreLogging = false; // per-item lines only when diagnosing

        private static int storeBurstItems;
        private static int storeBurstUnits;
        private static int storeBurstRevision;
        private static bool storeBurstScheduled;
        private static long storeBurstStartTicks;
        private static long storeBurstWorkTicks;

        // lifecycle

        private static void LoadPersistedSettings()
        {
            filter = (StorageFilter)Mathf.Clamp(TerminalSettings.Filter, 0, 2);
            sort = (StorageSort)Mathf.Clamp(TerminalSettings.Sort, 0, 2);
            descending = TerminalSettings.Order != 0;
            length = (TerminalLength)Mathf.Clamp(TerminalSettings.Length, 0, 4);
        }

        /// <summary>
        /// Opens (or replaces) the terminal window. This is an explicit rebuild point: the network is
        /// rescanned once here, never per frame .
        /// </summary>
        public static void Open()
        {
            CustomUIManager manager = CustomUIManager.Instance;
            if (manager == null)
            {
                return;
            }

            // Saved filter/sort/order/length are applied before the window is built, so there is never
            // a second rebuild on open.
            LoadPersistedSettings();
            craftableIndexValid = false; // a new save may have different providers/patterns
            jobsTabSelected = false; // the terminal always opens on 存储
            jobsActivatorReady = false; // do not repopulate while the tab pages are still built
            EnsureProviderInventoryHooks(); // providers may be added/removed while the terminal is closed

            NetworkStorage network = NetworkStorage.Current;
            network.Invalidate();
            network.Rebuild();

            // One provider/pattern diagnostic scan per terminal open (also primes 可合成 so a later
            // source switch does not need a second pass). Pattern add/remove invalidates it again.
            EnsureCraftableIndex();

            CustomUIBuilder builder = CustomUIManager.Window(WindowId,
                L(Ae2.UI_TERMINAL_TITLE_KEY), CustomUIManager.LAYER_PAPER);
            if (builder == null)
            {
                return;
            }

            // Assign the handle before sizing so HeightFor/AutoRows can read the canvas scale (the
            // CustomUI canvas is 1920x1080-reference scaled; using raw Screen.height would overflow
            // the window at 1440p/4K).
            CustomUIWindow opened = builder.Handle;
            window = opened;
            EnsureGestureWatcher(opened);
            trackedScrollbar = null;
            HiddenScrollVisuals.Clear();

            int rows = RowsFor(length);
            builder.SetSize(WindowWidth, HeightFor(rows))
                .SetDraggable(true)
                .Center();

            builder.OnClose(() => ClearIfCurrent(opened));

            builder.BeginTabs();
            builder.BeginTab(L(Ae2.UI_TAB_STORAGE_KEY));
            BuildStoragePage(builder);
            builder.End();
            BuildPatternLauncherTab(builder); // 样板 opens the standalone editor (action tab)
            BuildJobsPage(builder); // 任务 lists CPU jobs, progress, errors and cancel
            builder.EndTabs();

            builder.Show();

            // Pin the frame's content to the top so overflow clips the bottom, never the top bar.
            AlignContentToTop(opened);
            CustomUIBuilder.RebuildLayout(opened.Rect);

            ClampWindowToScreen(opened);
            UpdateControlStates();
            SetStatus(string.Empty);
            PopulateGrid();
            PopulateJobsList();
            EnsureDropZone(rows);
            AttachDropZone();

            // The 样板 tab header is rewired as an action button (opens the standalone editor); the
            // storage tab stays selected, so no tab page ever needs sizing logic.
            WireTabButtons(opened);
            jobsActivatorReady = true;
        }

        /// <summary>
        /// 样板 tab placeholder page. The tab never becomes visible: its header button is rewired to
        /// open the standalone editor window, and the built-in tab switch listener is removed.
        /// </summary>
        private static void BuildPatternLauncherTab(CustomUIBuilder builder)
        {
            builder.BeginTab(L(Ae2.UI_TAB_PATTERNS_KEY));
            builder.AddLabel(L(Ae2.UI_PATTERN_OPEN_HINT_KEY));
            builder.End();
        }

        /// <summary>VerticalLayoutGroup of the CustomUI frame content, aligned to the top edge.</summary>
        private static void AlignContentToTop(CustomUIWindow opened)
        {
            RectTransform contentRoot = opened != null ? opened.ContentRoot : null;
            if (contentRoot == null)
            {
                return;
            }

            VerticalLayoutGroup group = contentRoot.GetComponent<VerticalLayoutGroup>();
            if (group != null)
            {
                group.childAlignment = TextAnchor.UpperLeft;
            }
        }

        /// <summary>Closes the window and drops every cached UI handle (game load / mod disable).</summary>
        public static void Reset()
        {
            CancelGestures();
            dropZoneGeneration++; // cancel any queued DeferredScrollbarCheck
            craftableIndexValid = false;
            providerRepaintScheduled = false; // a queued repaint becomes a no-op after reset
            craftableRevision++; // supersede any queued repaint for the old save
            ResetStoreBurstForTest(); // drop counters and cancel the queued burst refresh
            CustomUIWindow old = window;
            window = null;
            gridHost = null;
            scrollRect = null;
            trackedScrollbar = null;
            HiddenScrollVisuals.Clear();
            storageTabButton = null;
            patternsTabButton = null;
            jobsTabButton = null;
            jobsHost = null;
            jobsScroll = null;
            jobsPlainHost = null;
            jobsPageRoot = null;
            jobsUseScroll = false;
            jobsActivationRepaintPending = false;
            jobsPagePopulated = false;
            jobsTabSelected = false;
            jobsActivatorReady = false;
            jobsRevisionSeen = 0;
            jobsCpuGenerationSeen = 0;
            JobsRowsBuilt = 0;
            JobsRefreshAttempts = 0;
            JobsRefreshRepopulated = 0;

            DestroyDropZone();
            CraftJobWindow.Reset(); // the craft window belongs to the terminal session
            PatternEditorWindow.Reset(); // close the editor/preview and drop tab handles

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
            if (ReferenceEquals(window, opened))
            {
                CancelGestures();
                dropZoneGeneration++; // cancel any queued DeferredScrollbarCheck
                // Move the drop zone out of the window before its root is destroyed.
                DetachDropZone();
                CraftJobWindow.Reset();
                PatternEditorWindow.OnTerminalClosed();
                window = null;
                gridHost = null;
                scrollRect = null;
                storageTabButton = null;
                patternsTabButton = null;
                jobsTabButton = null;
                jobsHost = null;
                jobsScroll = null;
                jobsPlainHost = null;
                jobsPageRoot = null;
                jobsUseScroll = false;
                jobsActivationRepaintPending = false;
                jobsPagePopulated = false;
                jobsTabSelected = false;
                jobsActivatorReady = false;
                jobsRevisionSeen = 0;
                jobsCpuGenerationSeen = 0;
                JobsRowsBuilt = 0;
                JobsRefreshAttempts = 0;
                JobsRefreshRepopulated = 0;
            }
        }

        /// <summary>
        /// 任务 page . The scroll content is a dynamic host rebuilt by PopulateJobsList on
        /// open, on Refresh and after every cancel/clear action; progress itself is refreshed by the
        /// shared 1-second ticker, so Refresh is the only manual UI step needed while it runs.
        /// </summary>
        private const float JobsPageWidth = WindowWidth - 36f;

        private static void BuildJobsPage(CustomUIBuilder builder)
        {
            builder.BeginTab(L(Ae2.UI_TAB_JOBS_KEY));
            jobsPageRoot = builder.CurrentContainer;
            if (jobsPageRoot != null)
            {
                // Keep the 任务 page full-width even after page_存储 deactivates on tab switch.
                VerticalLayoutGroup pageGroup = jobsPageRoot.GetComponent<VerticalLayoutGroup>();
                if (pageGroup != null)
                {
                    pageGroup.childControlWidth = true;
                    pageGroup.childControlHeight = true;
                    pageGroup.childForceExpandWidth = true;
                    pageGroup.childForceExpandHeight = false;
                }

                LayoutElement pageLayout = jobsPageRoot.GetComponent<LayoutElement>();
                if (pageLayout == null)
                {
                    pageLayout = jobsPageRoot.gameObject.AddComponent<LayoutElement>();
                }

                pageLayout.minWidth = JobsPageWidth;
                pageLayout.preferredWidth = JobsPageWidth;
                pageLayout.flexibleWidth = 1f;
            }

            builder.AddLabel(L(Ae2.UI_JOB_TITLE_KEY));
            builder.BeginRow(6f);
            builder.AddButton(L(Ae2.UI_JOB_REFRESH_KEY), RefreshJobsPage, "job_refresh");
            builder.AddButton(L(Ae2.UI_JOB_CLEAR_FINISHED_KEY), ClearFinishedJobs, "job_clear_finished");
            builder.AddFlexibleSpace();
            builder.End();
            builder.AddLabel(string.Empty, "job_list_status");

            builder.BeginScrollFlexible(JobsListHeight);
            jobsScroll = ConfigureJobsScroll(builder);
            jobsHost = builder.CurrentContainer;
            builder.End();

            jobsPlainHost = null;
            builder.End();

            AttachJobsPageActivator(jobsPageRoot);
        }

        /// <summary>
        /// Same container recipe the pattern editor lists use (there the rows are visible): the scroll
        /// content gets its own VerticalLayoutGroup and a vertical ContentSizeFitter, and is anchored
        /// top-stretch with sizeDelta.x = 0. Without this the content RectTransform keeps whatever
        /// zero/centre rect the prefab has, so a populated row list can exist but render outside the
        /// viewport (the empty-panel symptom).
        /// </summary>
        private static ScrollRect ConfigureJobsScroll(CustomUIBuilder builder)
        {
            RectTransform content = builder != null ? builder.CurrentContainer : null;
            ScrollRect scroll = content != null ? content.GetComponentInParent<ScrollRect>() : null;
            if (scroll == null)
            {
                CellStore.Log?.Warning("jobs scroll: ScrollRect not found under the 任务 page");
                return null;
            }

            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;

            // The page is built while its tab is inactive, so the page's vertical layout may never
            // have sized this root. Give the scroll box an explicit, self-sufficient rect as well as
            // layout hints: top-stretch anchors and sizeDelta (0, 300).
            RectTransform scrollRoot = scroll.transform as RectTransform;
            if (scrollRoot != null)
            {
                scrollRoot.anchorMin = new Vector2(0f, 1f);
                scrollRoot.anchorMax = new Vector2(1f, 1f);
                scrollRoot.pivot = new Vector2(0f, 1f);
                scrollRoot.anchoredPosition = new Vector2(0f, scrollRoot.anchoredPosition.y);
                scrollRoot.sizeDelta = new Vector2(0f, JobsListHeight);
            }

            LayoutElement layout = scroll.GetComponent<LayoutElement>();
            if (layout == null)
            {
                layout = scroll.gameObject.AddComponent<LayoutElement>();
            }

            layout.minWidth = JobsPageWidth;
            layout.preferredWidth = JobsPageWidth;
            layout.minHeight = JobsListHeight;
            layout.preferredHeight = JobsListHeight;
            layout.flexibleWidth = 1f;
            layout.flexibleHeight = 0f;

            // The viewport must fill the scroll box; a collapsed viewport clips every row.
            RectTransform viewport = scroll.viewport;
            if (viewport != null)
            {
                viewport.anchorMin = Vector2.zero;
                viewport.anchorMax = Vector2.one;
                viewport.offsetMin = Vector2.zero;
                viewport.offsetMax = Vector2.zero;
            }

            RectTransform scrollContent = scroll.content;
            if (scrollContent == null)
            {
                CellStore.Log?.Warning("jobs scroll: ScrollRect has no content");
                return scroll;
            }

            HorizontalOrVerticalLayoutGroup group =
                scrollContent.GetComponent<HorizontalOrVerticalLayoutGroup>();
            if (group == null)
            {
                VerticalLayoutGroup created = scrollContent.gameObject.AddComponent<VerticalLayoutGroup>();
                created.spacing = JobRowSpacing;
                created.childAlignment = TextAnchor.UpperLeft;
                group = created;
            }

            group.childControlWidth = true;
            group.childControlHeight = true;
            group.childForceExpandWidth = true;
            group.childForceExpandHeight = false;
            group.childAlignment = TextAnchor.UpperLeft;
            group.spacing = JobRowSpacing;
            group.padding = new RectOffset(4, 4, 4, 4);

            // Always drive the fitter modes: the prefab may already carry a ContentSizeFitter tuned
            // for something else (e.g. vertical Unconstrained), which would keep the content at 0.
            ContentSizeFitter fitter = scrollContent.GetComponent<ContentSizeFitter>();
            if (fitter == null)
            {
                fitter = scrollContent.gameObject.AddComponent<ContentSizeFitter>();
            }

            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            // Top-stretch content: width follows the viewport (sizeDelta.x = 0) so long job lines
            // cannot widen it past the column.
            scrollContent.anchorMin = new Vector2(0f, 1f);
            scrollContent.anchorMax = new Vector2(1f, 1f);
            scrollContent.pivot = new Vector2(0f, 1f);
            scrollContent.anchoredPosition = Vector2.zero;
            scrollContent.sizeDelta = new Vector2(0f, scrollContent.sizeDelta.y);
            return scroll;
        }

        /// <summary>
        /// the authoritative "player is on 任务" signal. CustomUI activates/deactivates the
        /// tab's content object, so OnEnable/OnDisable on that object tracks tab selection even though
        /// activeInHierarchy of a sibling page is not a reliable query. The click listener remains as
        /// a redundant path; both are logged.
        /// </summary>
        private static void AttachJobsPageActivator(RectTransform pageRoot)
        {
            RectTransform target = pageRoot != null ? pageRoot : jobsHost;
            if (target == null || target.gameObject == null)
            {
                CellStore.Log?.Warning("jobs tab activator: 任务 page root is missing");
                return;
            }

            try
            {
                if (target.gameObject.GetComponent<JobsPageActivator>() == null)
                {
                    target.gameObject.AddComponent<JobsPageActivator>();
                    CellStore.Log?.Log("jobs tab activator attached to the 任务 page");
                }
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("jobs tab activator could not be attached (" +
                    ex.GetType().Name + ")");
            }
        }

        /// <summary>Called by the page activator on both activation paths.</summary>
        internal static void NotifyJobsPageActive(bool active)
        {
            jobsTabSelected = active;
            if (active)
            {
                // A tab activation must always repaint once. Set the flag before the readiness check
                // so a click that lands during construction is still serviced by the next tick.
                jobsActivationRepaintPending = true;
                CellStore.Log?.Log("jobs tab activated (OnEnable)");
                if (!jobsActivatorReady)
                {
                    return; // still building the terminal; the tab click/populate path runs later
                }

                try
                {
                    RefreshJobsPage();
                }
                catch (Exception)
                {
                    // The window may be closing; the next open rebuilds from the tags.
                }
            }
            else
            {
                CellStore.Log?.Log("jobs tab deactivated (OnDisable)");
            }
        }

        private static void RefreshJobsPage()
        {
            jobsTabSelected = true;
            PopulateJobsList();
            SetJobListStatus(string.Empty);
        }

        private static void SetJobListStatus(string text)
        {
            window?.Get("job_list_status")?.SetText(text ?? string.Empty);
        }

        private static void OnCancelJob(string jobId)
        {
            bool cancelled = CraftingJobs.CancelJob(jobId, CraftingJobs.REASON_PLAYER_CANCEL);
            SetJobListStatus(cancelled
                ? L(Ae2.UI_JOB_CANCELLED_OK_KEY)
                : L(Ae2.UI_JOB_ERROR_UNKNOWN_KEY, jobId));
            PopulateJobsList();
        }

        private static void ClearFinishedJobs()
        {
            int cleared = CraftingJobs.ClearFinished();
            SetJobListStatus(L(Ae2.UI_JOB_CLEARED_KEY, cleared));
            PopulateJobsList();
        }

        /// <summary>Rebuilds the 任务 list from the authoritative AE2_CPU_JOBS tags.</summary>
        private static void PopulateJobsList()
        {
            if (window == null || !window.IsAlive ||
                (jobsHost == null && jobsPlainHost == null) ||
                CustomUIManager.Instance == null)
            {
                return;
            }

            List<CraftingCpuInfo> cpus = CraftingCpu.FindCpus();
            List<string> diagnostics = new List<string>();
            List<(CraftingCpuInfo Cpu, CraftingJob Job)> rows = CollectJobRows(cpus, diagnostics);

            RectTransform target = ChooseJobsHost(rows.Count);
            if (target == null)
            {
                return;
            }

            CustomUIBuilder.ClearContainer(jobsHost);
            if (jobsPlainHost != null)
            {
                CustomUIBuilder.ClearContainer(jobsPlainHost);
            }

            CustomUIBuilder builder = new CustomUIBuilder(CustomUIManager.Instance, window, target);
            // Rows are direct children of the scroll content: its own VerticalLayoutGroup (installed
            // by ConfigureJobsScroll) spaces them, so no intermediate wrapper can collapse to zero.

            for (int i = 0; i < rows.Count; i++)
            {
                BuildJobRow(builder, rows[i].Cpu, rows[i].Job);
            }

            if (rows.Count == 0)
            {
                // No explicit id: PopulateJobsList rebuilds this label on every refresh, and a reused
                // CustomUI id would log an "already has an element" warning each time.
                builder.AddLabel(L(Ae2.UI_JOB_LIST_EMPTY_KEY));
            }

            CustomUIBuilder.RebuildLayout(target);
            RebuildJobsScrollLayout();
            if (jobsUseScroll)
            {
                EnsureJobContentHeight(rows.Count);
            }
            else
            {
                EnsurePlainJobsHeight(target, rows.Count);
            }

            JobsRowsBuilt = rows.Count;
            jobsRevisionSeen = CraftingJobs.Revision;
            jobsCpuGenerationSeen = CraftingCpu.Generation;
            jobsPagePopulated = true;
            jobsActivationRepaintPending = false;

            CellStore.Log?.Log("Job list refresh: visible=" + JobsPageVisible().ToString() +
                " mode=" + (jobsUseScroll ? "scroll" : "plain") +
                " cpus=" + cpus.Count.ToString(CultureInfo.InvariantCulture) +
                " rows=" + rows.Count.ToString(CultureInfo.InvariantCulture) +
                " revision=" + CraftingJobs.Revision.ToString(CultureInfo.InvariantCulture) +
                " cpuGen=" + CraftingCpu.Generation.ToString(CultureInfo.InvariantCulture) +
                " " + string.Join("; ", diagnostics.ToArray()));
            LogJobsLayout(target, rows.Count);
            LogJobsScreen(target, rows.Count);
        }

        /// <summary>
        /// Picks the plain list for short job lists and the ScrollRect only above the threshold.
        /// The mode is toggled here so a previously active host cannot overlap the new one.
        /// </summary>
        private static RectTransform ChooseJobsHost(int rowCount)
        {
            // Always use the dedicated ScrollRect host (now protected from Storage tab's
            // HideScrollVisuals) and guarantee its GameObject is active.
            jobsUseScroll = jobsHost != null;
            if (jobsScroll != null && !jobsScroll.gameObject.activeSelf)
            {
                jobsScroll.gameObject.SetActive(true);
            }

            return jobsHost;
        }

        /// <summary>Forces canvases, the window layout and the scroll hierarchy so rects are valid.</summary>
        private static void RebuildJobsScrollLayout()
        {
            try
            {
                Canvas.ForceUpdateCanvases();
            }
            catch (Exception)
            {
                // No canvas yet during teardown; the explicit rebuilds below still run.
            }

            // Rebuild from the window down so the tab page, its tab_pages parent and the scroll root
            // all get real sizes. The page was built while inactive, so its own parent layout could
            // have been skipped and left the scroll root collapsed.
            if (window != null && window.IsAlive)
            {
                CustomUIBuilder.RebuildLayout(window.Rect);
            }

            if (jobsPageRoot != null)
            {
                CustomUIBuilder.RebuildLayout(jobsPageRoot);
            }

            if (!jobsUseScroll)
            {
                if (jobsPlainHost != null)
                {
                    CustomUIBuilder.RebuildLayout(jobsPlainHost);
                }

                return;
            }

            if (jobsScroll == null)
            {
                return;
            }

            CustomUIBuilder.RebuildLayout(jobsScroll.transform as RectTransform);
            if (jobsScroll.viewport != null)
            {
                CustomUIBuilder.RebuildLayout(jobsScroll.viewport);
            }

            if (jobsScroll.content != null)
            {
                CustomUIBuilder.RebuildLayout(jobsScroll.content);
                // Fresh list: content top edge at the viewport top (pivot is (0,1)).
                jobsScroll.content.anchoredPosition = Vector2.zero;
            }
        }

        /// <summary>
        /// Gives a job row panel an explicit preferred height. Without this the scroll content's
        /// layout group/fitter has no height source and collapses to 0 even though the row exists.
        /// </summary>
        private static void EnsureJobRowBox(CustomUIElement row, float minHeight = JobRowHeight)
        {
            if (row == null || row.root == null)
            {
                return;
            }

            // Ensure a subtle card background on LAYER_PAPER (where ElementKind.Panel has no prefab)
            // and let the row's VerticalLayoutGroup grow naturally to fit every label and button.
            if (row.root.GetComponent<Image>() == null)
            {
                Image bg = row.root.AddComponent<Image>();
                bg.color = new Color(0.12f, 0.14f, 0.18f, 0.45f);
                bg.raycastTarget = false;
            }

            VerticalLayoutGroup group = row.root.GetComponent<VerticalLayoutGroup>();
            if (group != null)
            {
                group.childAlignment = TextAnchor.UpperLeft;
                group.childControlWidth = true;
                group.childControlHeight = true;
                group.childForceExpandWidth = true;
                group.childForceExpandHeight = false;
            }

            LayoutElement layout = row.root.GetComponent<LayoutElement>();
            if (layout == null)
            {
                layout = row.root.AddComponent<LayoutElement>();
            }

            layout.minHeight = minHeight > 0f ? minHeight : JobRowHeight;
            layout.preferredHeight = -1f; // auto-fit children without clipping
            layout.flexibleHeight = 0f;
            layout.flexibleWidth = 1f;
        }

        /// <summary>
        /// Same-frame fallback: if the fitter still reports a short content, size the content rect
        /// explicitly so the rows are inside the viewport while the next layout pass settles.
        /// </summary>
        private static void EnsureJobContentHeight(int rowCount)
        {
            if (jobsHost == null || rowCount <= 0)
            {
                return;
            }

            float expected = rowCount * JobRowHeight +
                Mathf.Max(0, rowCount - 1) * JobRowSpacing;
            float current = jobsHost.rect.height;
            if (current + 0.5f >= expected)
            {
                return;
            }

            jobsHost.sizeDelta = new Vector2(0f, expected);
            CellStore.Log?.Log("Job list content height fallback: contentH=" + F(current) +
                " -> " + F(expected) +
                " rows=" + rowCount.ToString(CultureInfo.InvariantCulture));
            CustomUIBuilder.RebuildLayout(jobsHost);
        }

        /// <summary>
        /// Diagnostic for the empty-panel symptom: host and row rects/active state after a populate,
        /// plus a hard one-line alarm when rows exist but cannot be seen.
        /// </summary>
        private static void LogJobsLayout(RectTransform host, int rowCount)
        {
            if (host == null)
            {
                CellStore.Log?.Log("Job list layout: host=null");
                return;
            }

            Rect hostRect = host.rect;
            int childCount = host.childCount;
            // Rows are direct children of the list host (no wrapper column).
            int builtRows = childCount;
            RectTransform firstRow = childCount > 0 ? host.GetChild(0) as RectTransform : null;
            int activeRows = 0;
            StringBuilder rows = new StringBuilder();
            for (int i = 0; i < builtRows; i++)
            {
                RectTransform row = host.GetChild(i) as RectTransform;
                if (row == null)
                {
                    continue;
                }

                bool active = row.gameObject.activeInHierarchy;
                if (active)
                {
                    activeRows++;
                }

                if (rows.Length > 0)
                {
                    rows.Append(' ');
                }

                Rect r = row.rect;
                rows.Append('#').Append(i)
                    .Append(" name=").Append(row.name)
                    .Append(" rect=").Append(F(r.width)).Append('x').Append(F(r.height))
                    .Append(" activeSelf=").Append(row.gameObject.activeSelf.ToString())
                    .Append(" activeInHier=").Append(active.ToString());
            }

            float contentHeight = jobsUseScroll && jobsScroll != null && jobsScroll.content != null
                ? jobsScroll.content.rect.height
                : -1f;
            float viewportHeight = jobsUseScroll && jobsScroll != null && jobsScroll.viewport != null
                ? jobsScroll.viewport.rect.height
                : -1f;
            float scrollHeight = jobsUseScroll && jobsScroll != null
                ? (jobsScroll.transform as RectTransform).rect.height
                : -1f;
            string parent0 = firstRow != null && firstRow.parent != null
                ? firstRow.parent.name
                : "none";

            CellStore.Log?.Log("Job list layout: mode=" + (jobsUseScroll ? "scroll" : "plain") +
                " host=" + F(hostRect.width) + "x" + F(hostRect.height) +
                " childCount=" + childCount.ToString(CultureInfo.InvariantCulture) +
                " contentH=" + F(contentHeight) +
                " viewportH=" + F(viewportHeight) +
                " scrollH=" + F(scrollHeight) +
                " rows=" + rowCount.ToString(CultureInfo.InvariantCulture) +
                " built=" + builtRows.ToString(CultureInfo.InvariantCulture) +
                " active=" + activeRows.ToString(CultureInfo.InvariantCulture) +
                " parent0=" + parent0 +
                (rows.Length > 0 ? " " + rows : string.Empty));

            Rect firstRect = firstRow != null ? firstRow.rect : Rect.zero;
            if (rowCount > 0 && (hostRect.height <= 0.5f || firstRect.height <= 0.5f ||
                activeRows == 0 ||
                (jobsUseScroll && (contentHeight <= 0.5f || viewportHeight <= 0.5f ||
                    scrollHeight <= 0.5f))))
            {
                CellStore.Log?.Warning("JOB LIST ROWS NOT VISIBLE: host=" +
                    F(hostRect.width) + "x" + F(hostRect.height) +
                    " firstRow=" + F(firstRect.width) + "x" + F(firstRect.height) +
                    " contentH=" + F(contentHeight) +
                    " viewportH=" + F(viewportHeight) +
                    " scrollH=" + F(scrollHeight) +
                    " rows=" + rowCount.ToString(CultureInfo.InvariantCulture) +
                    " built=" + builtRows.ToString(CultureInfo.InvariantCulture) +
                    " active=" + activeRows.ToString(CultureInfo.InvariantCulture) +
                    " parent0=" + parent0);
            }
        }

        /// <summary>
        /// Defense for the plain list: page layout normally sizes it, but if the rect is still short
        /// this frame, set it explicitly so the rows are inside the page.
        /// </summary>
        private static void EnsurePlainJobsHeight(RectTransform host, int rowCount)
        {
            if (host == null || rowCount <= 0)
            {
                return;
            }

            float expected = rowCount * JobRowHeight +
                Mathf.Max(0, rowCount - 1) * JobRowSpacing;
            float current = host.rect.height;
            if (current + 0.5f >= expected)
            {
                return;
            }

            host.sizeDelta = new Vector2(host.sizeDelta.x, expected);
            CellStore.Log?.Log("Job plain list height fallback: contentH=" + F(current) +
                " -> " + F(expected) +
                " rows=" + rowCount.ToString(CultureInfo.InvariantCulture));
            CustomUIBuilder.RebuildLayout(host);
        }

        /// <summary>
        /// Screen-space visibility diagnostic: row/viewport/page screen rects, canvas ordering,
        /// parent chain, and each label's text, alpha, enabled state and screen rect.
        /// </summary>
        private static void LogJobsScreen(RectTransform host, int rowCount)
        {
            if (host == null || rowCount <= 0 || host.childCount == 0)
            {
                return;
            }

            RectTransform row = host.GetChild(0) as RectTransform;
            if (row == null)
            {
                return;
            }

            Rect rowScreen = ScreenRect(row);
            Rect hostScreen = ScreenRect(host);
            Rect reference = hostScreen;
            string referenceName = host.name;
            if (jobsUseScroll && jobsScroll != null && jobsScroll.viewport != null)
            {
                reference = ScreenRect(jobsScroll.viewport);
                referenceName = "viewport";
            }
            else if (jobsPageRoot != null)
            {
                reference = ScreenRect(jobsPageRoot);
                referenceName = "page";
            }

            bool inside = reference.width > 0f && reference.height > 0f &&
                rowScreen.xMax >= reference.xMin - 1f && rowScreen.xMin <= reference.xMax + 1f &&
                rowScreen.yMax >= reference.yMin - 1f && rowScreen.yMin <= reference.yMax + 1f;

            Canvas canvas = row.GetComponentInParent<Canvas>();
            int sortingOrder = canvas != null ? canvas.sortingOrder : 0;

            TMP_Text[] labels = row.GetComponentsInChildren<TMP_Text>(true);
            int enabledLabels = 0;
            float maxAlpha = 0f;
            StringBuilder textLog = new StringBuilder();
            for (int i = 0; i < labels.Length; i++)
            {
                TMP_Text label = labels[i];
                if (label == null)
                {
                    continue;
                }

                if (label.enabled && label.gameObject.activeInHierarchy)
                {
                    enabledLabels++;
                }

                float alpha = label.color.a;
                if (alpha > maxAlpha)
                {
                    maxAlpha = alpha;
                }

                string value = label.text ?? string.Empty;
                if (value.Length > 24)
                {
                    value = value.Substring(0, 24);
                }

                if (textLog.Length > 0)
                {
                    textLog.Append(' ');
                }

                textLog.Append("label#").Append(i)
                    .Append(" '").Append(value).Append('\'')
                    .Append(" a=").Append(F(alpha))
                    .Append(" enabled=").Append(label.enabled.ToString())
                    .Append(" active=").Append(label.gameObject.activeInHierarchy.ToString())
                    .Append(" screen=").Append(S(ScreenRect(label.rectTransform)));
            }

            CellStore.Log?.Log("Job row screen: rowScreen=" + S(rowScreen) +
                " hostScreen=" + S(hostScreen) +
                " " + referenceName + "Screen=" + S(reference) +
                " inside=" + inside.ToString() +
                " alpha=" + F(maxAlpha) +
                " enabledLabels=" + enabledLabels.ToString(CultureInfo.InvariantCulture) +
                " sortingOrder=" + sortingOrder.ToString(CultureInfo.InvariantCulture) +
                " siblingIndex=" + row.GetSiblingIndex().ToString(CultureInfo.InvariantCulture) +
                " chain=" + ParentChain(row) +
                (textLog.Length > 0 ? " " + textLog : string.Empty));

            if (!inside || maxAlpha <= 0.01f || enabledLabels == 0)
            {
                CellStore.Log?.Warning("JOB ROW NOT ON SCREEN: rowScreen=" + S(rowScreen) +
                    " hostScreen=" + S(hostScreen) +
                    " " + referenceName + "Screen=" + S(reference) +
                    " inside=" + inside.ToString() +
                    " alpha=" + F(maxAlpha) +
                    " enabled=" + (enabledLabels > 0).ToString() +
                    " sortingOrder=" + sortingOrder.ToString(CultureInfo.InvariantCulture) +
                    " siblingIndex=" + row.GetSiblingIndex().ToString(CultureInfo.InvariantCulture) +
                    " chain=" + ParentChain(row));
            }
        }

        private static Rect ScreenRect(RectTransform rect)
        {
            if (rect == null)
            {
                return Rect.zero;
            }

            Vector3[] corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            Canvas canvas = rect.GetComponentInParent<Canvas>();
            Camera camera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay
                ? canvas.worldCamera
                : null;
            Vector2 min = RectTransformUtility.WorldToScreenPoint(camera, corners[0]);
            Vector2 max = min;
            for (int i = 1; i < corners.Length; i++)
            {
                Vector2 point = RectTransformUtility.WorldToScreenPoint(camera, corners[i]);
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }

            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }

        private static string S(Rect rect)
        {
            return F(rect.xMin) + "," + F(rect.yMin) + "," +
                F(rect.width) + "x" + F(rect.height);
        }

        private static string ParentChain(Transform transform)
        {
            StringBuilder chain = new StringBuilder();
            Transform current = transform;
            for (int depth = 0; current != null && depth < 8; depth++)
            {
                if (chain.Length > 0)
                {
                    chain.Append('<');
                }

                chain.Append(current.name);
                current = current.parent;
            }

            return chain.ToString();
        }

        private static string F(float value)
        {
            return value.ToString("0.#", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Shared scan used by the real page and the F9 seam. One diagnostic fragment per CPU names
        /// the deterministic host item, the number of jobs read, their ids/states and why anything was
        /// skipped (no host, no job tag, null job).
        /// </summary>
        private static List<(CraftingCpuInfo Cpu, CraftingJob Job)> CollectJobRows(
            IReadOnlyList<CraftingCpuInfo> cpus, List<string> diagnostics)
        {
            List<(CraftingCpuInfo Cpu, CraftingJob Job)> rows =
                new List<(CraftingCpuInfo Cpu, CraftingJob Job)>();
            if (cpus == null)
            {
                diagnostics?.Add("cpus=null");
                return rows;
            }

            for (int c = 0; c < cpus.Count; c++)
            {
                CraftingCpuInfo cpu = cpus[c];
                if (cpu == null)
                {
                    diagnostics?.Add("cpu=null skipped=null-cpu");
                    continue;
                }

                List<CraftingJob> jobs = CraftingJobs.ReadJobs(cpu);
                int hostUid = 0;
                try
                {
                    GameItem host = CraftingJobs.FindHost(cpu);
                    hostUid = host != null ? host.uniqueId : 0;
                }
                catch (Exception)
                {
                    hostUid = 0;
                }

                int taken = 0;
                int nullJobs = 0;
                string ids = string.Empty;
                for (int i = 0; i < jobs.Count; i++)
                {
                    CraftingJob job = jobs[i];
                    if (job == null)
                    {
                        nullJobs++;
                        continue;
                    }

                    rows.Add((cpu, job));
                    taken++;
                    ids += (ids.Length > 0 ? "," : string.Empty) + job.id + ":" + job.state;
                }

                string reason = string.Empty;
                if (jobs.Count == 0)
                {
                    reason = " skipped=" + (hostUid == 0 ? "no-host" : "no-job-tag");
                }
                else if (nullJobs > 0)
                {
                    reason = " skipped=null-jobs:" + nullJobs.ToString(CultureInfo.InvariantCulture);
                }

                diagnostics?.Add("cpu#" + cpu.Id.ToString(CultureInfo.InvariantCulture) +
                    " host=" + hostUid.ToString(CultureInfo.InvariantCulture) +
                    " members=" + (cpu.Members != null ? cpu.Members.Count : 0)
                    .ToString(CultureInfo.InvariantCulture) +
                    " units=" + (cpu.Units != null ? cpu.Units.Count : 0)
                    .ToString(CultureInfo.InvariantCulture) +
                    " read=" + jobs.Count.ToString(CultureInfo.InvariantCulture) +
                    (taken > 0 ? " jobs=[" + ids + "]" : string.Empty) + reason);
            }

            return rows;
        }

        /// <summary>
        /// Event seam for the shared ticker: rebuild only when the persisted job set or the CPU
        /// grouping changed and the player selected 任务. Selection is tracked from the tab click
        /// (see <see cref="jobsTabSelected"/>), never from activeInHierarchy: CustomUI keeps the
        /// non-active tab content objects inactive even while the terminal is open, so the old check
        /// suppressed every automatic refresh while the player was looking at the jobs page.
        /// </summary>
        internal static void RefreshJobsIfChanged()
        {
            JobsRefreshAttempts++;
            int seenRevision = jobsRevisionSeen;
            int seenCpuGeneration = jobsCpuGenerationSeen;
            int currentRevision = CraftingJobs.Revision;
            int currentCpuGeneration = CraftingCpu.Generation;
            bool windowOpen = window != null && window.IsAlive;
            bool visible = windowOpen && jobsHost != null && jobsTabSelected;
            bool upToDate = jobsPagePopulated && seenRevision == currentRevision &&
                seenCpuGeneration == currentCpuGeneration;
            // A tab activation sets this flag and must repaint once even when the revision has not
            // moved; otherwise the tick can answer "up-to-date" and leave a stale/empty host.
            bool forceRepaint = jobsActivationRepaintPending && visible;
            bool repopulated = false;
            string reason;

            if (!windowOpen || jobsHost == null)
            {
                reason = "no-terminal";
            }
            else if (upToDate && !forceRepaint)
            {
                reason = "up-to-date";
            }
            else if (!visible)
            {
                reason = "tab-not-selected";
            }
            else
            {
                // PopulateJobsList records the new revision/generation only after a real rebuild
                // (window/manager/jobs host still valid), so this also detects a skipped populate.
                PopulateJobsList();
                repopulated = jobsPagePopulated && jobsRevisionSeen == currentRevision &&
                    jobsCpuGenerationSeen == currentCpuGeneration;
                reason = forceRepaint && repopulated
                    ? "activation"
                    : (repopulated ? "changed" : "populate-skipped");
            }

            if (repopulated)
            {
                JobsRefreshRepopulated++;
            }

            CellStore.Log?.Log("Job list refresh attempt: seenRev=" +
                seenRevision.ToString(CultureInfo.InvariantCulture) +
                " currentRev=" + currentRevision.ToString(CultureInfo.InvariantCulture) +
                " seenCpuGen=" + seenCpuGeneration.ToString(CultureInfo.InvariantCulture) +
                " currentCpuGen=" + currentCpuGeneration.ToString(CultureInfo.InvariantCulture) +
                " windowOpen=" + windowOpen.ToString() +
                " tabSelected=" + jobsTabSelected.ToString() +
                " visible=" + visible.ToString() +
                " upToDate=" + upToDate.ToString() +
                " force=" + forceRepaint.ToString() +
                " repopulated=" + repopulated.ToString() +
                " reason=" + reason);
        }

        /// <summary>
        /// True when the terminal is open and the player selected the 任务 tab. Deliberately does NOT
        /// read activeInHierarchy: the CustomUI tab system reports false for a content object whose
        /// page is not the active one, which is not the same as "the player is not on 任务".
        /// </summary>
        private static bool JobsPageVisible()
        {
            return window != null && window.IsAlive && jobsHost != null && jobsTabSelected;
        }

        /// <summary>F9: drop the seen-revision state so the ticker gate can be exercised from zero.</summary>
        internal static void ResetJobsRefreshStateForTest()
        {
            jobsPagePopulated = false;
            jobsRevisionSeen = 0;
            jobsCpuGenerationSeen = 0;
            JobsRowsBuilt = 0;
            JobsRefreshAttempts = 0;
            JobsRefreshRepopulated = 0;
        }

        /// <summary>
        /// F9 seam for the ticker refresh gate. Mirrors <see cref="RefreshJobsIfChanged"/> without
        /// requiring a Unity window: returns the rows that would be rebuilt when the 任务 tab is
        /// selected and the job set/CPU generation moved, or null when the gate skips the rebuild.
        /// Updates the same seen-revision state a real rebuild would update.
        /// </summary>
        internal static List<CraftingJob> RefreshJobsIfChangedForTest(
            IReadOnlyList<CraftingCpuInfo> cpus, bool tabSelected)
        {
            int currentRevision = CraftingJobs.Revision;
            int currentCpuGeneration = CraftingCpu.Generation;
            bool upToDate = jobsPagePopulated && jobsRevisionSeen == currentRevision &&
                jobsCpuGenerationSeen == currentCpuGeneration;
            if (upToDate || !tabSelected)
            {
                return null;
            }

            List<(CraftingCpuInfo Cpu, CraftingJob Job)> rows = CollectJobRows(cpus, null);
            List<CraftingJob> jobs = new List<CraftingJob>(rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                jobs.Add(rows[i].Job);
            }

            JobsRowsBuilt = rows.Count;
            jobsRevisionSeen = currentRevision;
            jobsCpuGenerationSeen = currentCpuGeneration;
            jobsPagePopulated = true;
            JobsRefreshAttempts++;
            JobsRefreshRepopulated++;
            CellStore.Log?.Log("Job list refresh attempt (test seam): seenRev=" +
                currentRevision.ToString(CultureInfo.InvariantCulture) +
                " currentRev=" + currentRevision.ToString(CultureInfo.InvariantCulture) +
                " seenCpuGen=" + currentCpuGeneration.ToString(CultureInfo.InvariantCulture) +
                " currentCpuGen=" + currentCpuGeneration.ToString(CultureInfo.InvariantCulture) +
                " windowOpen=False tabSelected=" + tabSelected.ToString() +
                " visible=" + tabSelected.ToString() + " upToDate=False repopulated=True rows=" +
                rows.Count.ToString(CultureInfo.InvariantCulture));
            return jobs;
        }

        /// <summary>
        /// Called by <see cref="CraftJobWindow"/> after a successful submit so the 任务 page reflects
        /// the new job without the player having to press refresh. The page is built eagerly with the
        /// terminal, so this works even when 任务 has never been clicked. No-op when the terminal (or
        /// its jobs host) is not built.
        /// </summary>
        internal static void RefreshJobsAfterSubmit()
        {
            PopulateJobsList();
        }

        /// <summary>F9 seam: the exact rows the 任务 page builds, from an explicit CPU list.</summary>
        internal static List<CraftingJob> CollectJobsForTest(IReadOnlyList<CraftingCpuInfo> cpus)
        {
            List<(CraftingCpuInfo Cpu, CraftingJob Job)> rows = CollectJobRows(cpus, null);
            List<CraftingJob> jobs = new List<CraftingJob>(rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                jobs.Add(rows[i].Job);
            }

            return jobs;
        }

        private static void BuildJobRow(CustomUIBuilder builder, CraftingCpuInfo cpu, CraftingJob job)
        {
            int stepLines = CraftingJobs.IsMultiStep(job) ? Math.Min(job.steps.Count, 8) : 0;
            float rowHeight = JobRowHeight + stepLines * 18f;

            builder.BeginPanel(width: -1f, height: -1f, alignment: TextAnchor.UpperLeft, padding: 8f, spacing: 4f);
            EnsureJobRowBox(builder.Last, rowHeight);
            builder.AddLabel(L(Ae2.UI_JOB_ITEM_LINE_KEY,
                PatternDataCodec.ItemDisplayName(job.requestedId), job.requestedCount));
            builder.AddLabel(L(Ae2.UI_JOB_STATE_LABEL_KEY,
                L(CraftingJobs.StateLabelKey(job.state))));
            // pending work is the remaining primary OUTPUT only (requested - delivered).
            // Inputs already pushed to the provider machine are deliberately not listed as pending.
            builder.AddLabel(L(Ae2.UI_JOB_REMAINING_KEY,
                CraftingJobs.RemainingUnits(job), job.requestedCount));
            builder.AddLabel(L(Ae2.UI_JOB_CPU_FORMAT_KEY, cpu.Id) + "  (" +
                cpu.CapacityUnits.ToString(CultureInfo.InvariantCulture) + " units, x" +
                cpu.Parallelism.ToString(CultureInfo.InvariantCulture) + ")");

            if (CraftingJobs.IsMultiStep(job))
            {
                int shown = Math.Min(job.steps.Count, 8);
                for (int s = 0; s < shown; s++)
                {
                    JobStep st = job.steps[s];
                    if (st == null)
                    {
                        continue;
                    }

                    string kind = L(st.isCrafting
                        ? Ae2.UI_JOB_KIND_CRAFTING_KEY
                        : Ae2.UI_JOB_KIND_PROCESSING_KEY);
                    string outName = PatternDataCodec.ItemDisplayName(st.outputId);
                    string stepText;
                    if (st.remainingCrafts <= 0 && st.waitingFor <= 0)
                    {
                        stepText = L(Ae2.UI_JOB_STEP_DONE_KEY, kind, outName, st.totalCrafts);
                    }
                    else if (st.waitingFor > 0)
                    {
                        stepText = L(Ae2.UI_JOB_STEP_WAITING_KEY, kind, outName, st.waitingFor,
                            st.remainingCrafts, st.totalCrafts);
                    }
                    else
                    {
                        stepText = L(Ae2.UI_JOB_STEP_LINE_KEY, kind, outName,
                            st.remainingCrafts, st.totalCrafts);
                    }

                    builder.AddLabel("  " + stepText);
                }
            }

            if (!string.IsNullOrEmpty(job.error))
            {
                builder.AddLabel(L(Ae2.UI_JOB_ERROR_LABEL_KEY, CraftingJobs.DescribeError(job.error)));
            }

            if (string.Equals(job.state, CraftingJobs.STATE_DONE, StringComparison.Ordinal) &&
                job.intermediates != null && job.intermediates.Count > 0)
            {
                builder.AddLabel(L(Ae2.UI_JOB_BLOCKED_HINT_KEY));
            }

            if (string.Equals(job.state, CraftingJobs.STATE_QUEUED, StringComparison.Ordinal))
            {
                builder.AddLabel(L(Ae2.UI_JOB_PROCESSING_QUEUED_KEY));
            }

            builder.BeginRow(4f);
            if (CraftingJobs.IsActiveState(job.state) ||
                (job.intermediates != null && job.intermediates.Count > 0))
            {
                string captured = job.id;
                builder.AddButton(L(Ae2.UI_JOB_CANCEL_KEY), () => OnCancelJob(captured), null);
            }

            builder.AddFlexibleSpace();
            builder.End();
            builder.End();
        }

        // top bar + grid

        private static void BuildStoragePage(CustomUIBuilder builder)
        {
            BuildTopBar(builder, "terminal", Ae2.UI_DROP_HINT_KEY, "terminal_status");

            int rows = RowsFor(length);
            gridHost = BuildItemGrid(builder, rows, out scrollRect);
        }

        /// <summary>
        /// The one grid builder shared by 存储 and 样板 (round 2 structural fix): same scroll prefab,
        /// same LayoutElement sizing, same 9-column GridLayoutGroup. Returns the grid host; the caller
        /// keeps it for population. <paramref name="scroll"/> is the ScrollRect root's component.
        /// </summary>
        internal static RectTransform BuildItemGrid(CustomUIBuilder builder, int rows,
            out ScrollRect scroll)
        {
            float gridHeight = GridHeight(rows);
            builder.BeginScrollFlexible(gridHeight);
            RectTransform content = builder.CurrentContainer;
            scroll = content != null ? content.GetComponentInParent<ScrollRect>() : null;
            SetScrollHeight(scroll, gridHeight);

            if (scroll != null)
            {
                // The prefab ships the scrollbar active; let the ScrollRect hide it when the content
                // fits (the game itself uses this mode at 147884). The manual toggle below is a
                // same-frame fallback for prefabs whose scrollbar reference is not assigned.
                scroll.verticalScrollbarVisibility =
                    ScrollRect.ScrollbarVisibility.AutoHideAndExpandViewport;
                ConfigureScrollContentLayout(scroll);
            }

            builder.BeginGrid(Columns, CellSize, CellSize, GridSpacing);
            RectTransform host = builder.CurrentContainer;
            ConfigureGrid(host);
            EnsureGridHeightSource(host);
            builder.End(); // grid
            builder.End(); // scroll
            return host;
        }

        /// <summary>
        /// Shared top bar used by the 存储 and 样板 pages. <paramref name="prefix"/> keeps element ids
        /// unique across tabs (both pages are built eagerly); the filter/sort/order/length state is
        /// shared, so changing either bar updates both grids.
        /// </summary>
        internal static void BuildTopBar(CustomUIBuilder builder, string prefix, string hintKey,
            string statusId)
        {
            builder.BeginRow(6f);
            MakeRowFullWidth(builder.CurrentContainer);

            AddCycleButton(builder, prefix + "_sort", SortLabel(), Ae2.UI_SORT_BY_KEY, OnCycleSort);
            AddCycleButton(builder, prefix + "_source", SourceLabel(), Ae2.UI_VIEW_SOURCE_KEY, OnCycleSource);
            AddCycleButton(builder, prefix + "_type", TypeLabel(), Ae2.UI_VIEW_TYPE_KEY, OnCycleType);
            AddCycleButton(builder, prefix + "_order", OrderLabel(), Ae2.UI_ORDER_BY_KEY, OnToggleOrder);
            AddCycleButton(builder, prefix + "_length", LengthLabel(), Ae2.UI_TERMINAL_LENGTH_KEY,
                OnCycleLength);

            builder.AddFlexibleSpace();
            builder.AddInput(L(Ae2.UI_STORAGE_SEARCH_KEY), searchText,
                OnSearchChanged, prefix + "_search", OnSearchTyping);
            builder.Last?.SetFixedWidth(SearchWidth);
            builder.End();

            builder.BeginRow(6f);
            MakeRowFullWidth(builder.CurrentContainer);
            // Plain hint above the grid: the whole visible list is the drop target, so there is no
            // separate drop box or anchor element. The status label shows localized transfer prompts.
            builder.AddLabel(L(hintKey));
            builder.AddFlexibleSpace();
            builder.AddLabel(string.Empty, statusId);
            builder.End();
        }

        // tab pages

        private static void WireTabButtons(CustomUIWindow opened)
        {
            storageTabButton = FindTabButton(opened, L(Ae2.UI_TAB_STORAGE_KEY));
            patternsTabButton = FindTabButton(opened, L(Ae2.UI_TAB_PATTERNS_KEY));
            jobsTabButton = FindTabButton(opened, L(Ae2.UI_TAB_JOBS_KEY));

            // CustomUI's own listener switches the page first (added by BeginTab); this
            // later listener records the explicit selection flag and then repopulates from the job
            // tags so opening 任务 always shows current progress without requiring Refresh.
            if (jobsTabButton != null)
            {
                jobsTabButton.onClick.AddListener(OnJobsTabClicked);
            }

            // 存储 is the page that is active after Open; selecting it retires the jobs flag so the
            // ticker does not rebuild an off-screen list.
            if (storageTabButton != null)
            {
                storageTabButton.onClick.AddListener(OnStorageTabClicked);
            }

            // 样板 is an ACTION tab: remove CustomUI's page-switch listener (added by BeginTab) and
            // open the standalone editor window instead. 存储 stays selected and visible behind it.
            if (patternsTabButton != null)
            {
                patternsTabButton.onClick.RemoveAllListeners();
                patternsTabButton.onClick.AddListener(OpenPatternEditor);
            }
            else
            {
                CellStore.Log?.Warning("Pattern tab header not found; open the editor from a pattern item");
            }
        }

        private static void OnJobsTabClicked()
        {
            // Redundant path: the page activator's OnEnable is authoritative, but keep this listener
            // in case CustomUI's header button survives a future rebuild.
            CellStore.Log?.Log("jobs tab clicked");
            jobsTabSelected = true;
            RefreshJobsPage();
        }

        private static void OnStorageTabClicked()
        {
            jobsTabSelected = false;
        }

        private static void OpenPatternEditor()
        {
            PatternEditorWindow.OpenStandalone();
        }

        private static Button FindTabButton(CustomUIWindow opened, string localizedTitle)
        {
            if (opened == null || opened.root == null || string.IsNullOrEmpty(localizedTitle))
            {
                return null;
            }

            string name = "tab_" + localizedTitle;
            Transform[] all = opened.root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                Transform transform = all[i];
                if (transform == null || !string.Equals(transform.name, name, StringComparison.Ordinal))
                {
                    continue;
                }

                Button button = transform.GetComponent<Button>();
                return button != null ? button : transform.GetComponentInChildren<Button>(true);
            }

            return null;
        }

        /// <summary>
        /// Opens the standalone pattern editor (used when a pattern item is activated). Kept as the
        /// historical entry point so callers do not depend on the tab page that no longer exists.
        /// </summary>
        internal static void SelectPatternsTab()
        {
            PatternEditorWindow.OpenStandalone();
        }

        internal static List<TerminalEntry> BuildVisibleListForPatterns()
        {
            // The pattern editor lists stored items only; provider craftable entries never appear there.
            return BuildVisibleList(false);
        }

        internal static string EntryDisplayName(TerminalEntry entry)
        {
            return DisplayName(entry);
        }

        internal static float GridHeightForRows(int rows)
        {
            return GridHeight(rows);
        }

        /// <summary>Canvas-scale-aware screen height used by both windows for row/window sizing.</summary>
        internal static float ScreenUnits()
        {
            return ScreenHeightUnits();
        }

        internal static void SetStatus(string message)
        {
            window?.Get("terminal_status")?.SetText(message ?? string.Empty);
        }

        private static void AddCycleButton(CustomUIBuilder builder, string id, string label,
            string tooltipKey, Action onClick)
        {
            builder.AddButton(label, onClick, id);
            builder.Last?.SetTooltip(L(tooltipKey));
        }

        private static void MakeRowFullWidth(RectTransform row)
        {
            LayoutElement layout = EnsureLayout(row);
            if (layout != null)
            {
                layout.flexibleWidth = 1f;
            }
        }

        private static void ConfigureGrid(RectTransform host)
        {
            if (host == null)
            {
                return;
            }

            GridLayoutGroup grid = host.GetComponent<GridLayoutGroup>();
            if (grid == null)
            {
                return;
            }

            // GridLayoutGroup has no childForceExpandWidth/Height (those live on
            // HorizontalOrVerticalLayoutGroup); the fixed cellSize + FixedColumnCount below is the
            // authoritative layout. Direct cell children are never stretched by parent layout groups.
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = Columns;
            grid.cellSize = new Vector2(CellSize, CellSize);
            grid.spacing = new Vector2(GridSpacing, GridSpacing);
            grid.childAlignment = TextAnchor.UpperLeft;
            grid.startCorner = GridLayoutGroup.Corner.UpperLeft;
        }

        private static void ConfigureScrollContentLayout(ScrollRect scroll)
        {
            if (scroll == null || scroll.content == null)
            {
                return;
            }

            // If the scroll prefab's content is a layout group, make sure it does not force-expand the
            // grid container (which the report suspected could distort the cells).
            HorizontalOrVerticalLayoutGroup group =
                scroll.content.GetComponent<HorizontalOrVerticalLayoutGroup>();
            if (group == null)
            {
                return;
            }

            group.childControlWidth = true;
            group.childControlHeight = true;
            group.childForceExpandWidth = false;
            group.childForceExpandHeight = false;
        }

        private static LayoutElement EnsureLayout(RectTransform rect)
        {
            if (rect == null)
            {
                return null;
            }

            LayoutElement layout = rect.GetComponent<LayoutElement>();
            return layout != null ? layout : rect.gameObject.AddComponent<LayoutElement>();
        }

        private static void SetScrollHeight(ScrollRect scroll, float height)
        {
            if (scroll == null)
            {
                return;
            }

            LayoutElement layout = EnsureLayout(scroll.transform as RectTransform);
            if (layout == null)
            {
                return;
            }

            layout.minHeight = height;
            layout.preferredHeight = height;
            layout.flexibleHeight = 0f;
            layout.flexibleWidth = 1f;
        }

        private static void EnsureGridHeightSource(RectTransform grid)
        {
            if (grid == null || grid.parent == null)
            {
                return;
            }

            // If the scroll prefab's content already has a layout group, it consumes the grid's
            // preferred height (GridLayoutGroup implements ILayoutElement). Otherwise give the grid a
            // ContentSizeFitter so the ScrollRect has scrollable content.
            if (grid.parent.GetComponent<LayoutGroup>() != null)
            {
                return;
            }

            if (grid.GetComponent<ContentSizeFitter>() == null)
            {
                ContentSizeFitter fitter = grid.gameObject.AddComponent<ContentSizeFitter>();
                fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
                fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            }
        }

        // grid population

        private static void PopulateGrid()
        {
            if (window == null || gridHost == null || CustomUIManager.Instance == null)
            {
                return;
            }

            float previousScroll = 1f;
            bool restoreScroll = scrollRect != null;
            if (restoreScroll)
            {
                previousScroll = scrollRect.verticalNormalizedPosition;
            }

            CustomUIBuilder.ClearContainer(gridHost);
            CustomUIBuilder builder = new CustomUIBuilder(CustomUIManager.Instance, window, gridHost);

            // surface network power state clearly without blocking read-only inspection.
            NetworkPowerStatus power = NetworkPower.EvaluateLive();
            if (power.PowerEnabled && !power.Online)
            {
                SetStatus(L(Ae2.UI_POWER_OFFLINE_BANNER_KEY));
            }

            List<TerminalEntry> visible = BuildVisibleList();
            int visibleRows = RowsFor(length);
            int minimumCells = visibleRows * Columns;
            int contentCells = visible.Count > 0
                ? ((visible.Count + Columns - 1) / Columns) * Columns
                : 0;
            int cells = Mathf.Max(minimumCells, contentCells);
            visibleRowCount = visibleRows;
            contentRowCount = (cells + Columns - 1) / Columns;

            for (int i = 0; i < cells; i++)
            {
                if (i < visible.Count)
                {
                    TerminalEntry entry = visible[i];
                    AddEntryCell(builder, entry);
                }
                else
                {
                    AddEmptyCell(builder);
                }
            }

            CustomUIBuilder.RebuildLayout(gridHost);
            ForceLayoutNow();
            UpdateScrollbarVisibility();
            if (restoreScroll && scrollRect != null && scrollRect.content != null)
            {
                CustomUIBuilder.RebuildLayout(scrollRect.transform as RectTransform);
                CustomUIBuilder.RebuildLayout(scrollRect.content);
                UpdateScrollbarVisibility();
                scrollRect.verticalNormalizedPosition = previousScroll;
            }

            // Layout may not be final in the same frame; re-check once on the next frame.
            ScheduleScrollbarCheck();
        }

        private static void AddEntryCell(CustomUIBuilder builder, TerminalEntry entry)
        {
            if (entry == null)
            {
                return;
            }

            if (entry.IsFluid)
            {
                AddFluidCell(builder, entry.Fluid);
            }
            else
            {
                AddItemCell(builder, entry.Item, null, null, entry.Craftable);
            }
        }

        // Count glyph rule: only a craftable-only row (no stored units) renders "+". A row that is also
        // stored always shows its stored count, including 1, in both 全部 and 可合成.
        private const string CraftableGlyph = "+";

        private static void AddItemCell(CustomUIBuilder builder, ItemVariantView variant)
        {
            AddItemCell(builder, variant, null, null);
        }

        /// <summary>
        /// 样板 page cell: same art/count/tooltip as storage, but a plain click and a drag release are
        /// routed to the embedded pattern editor instead of extracting from the network.
        /// </summary>
        internal static void AddPatternItemCell(CustomUIBuilder builder, ItemVariantView variant,
            Action<ItemVariantView> onClick, Action<ItemVariantView, Vector2> onDragRelease)
        {
            AddItemCell(builder, variant, onClick, onDragRelease);
        }

        private static void AddItemCell(CustomUIBuilder builder, ItemVariantView variant,
            Action<ItemVariantView> onClick, Action<ItemVariantView, Vector2> onDragRelease,
            bool craftable = false)
        {
            bool craftableOnly = craftable && variant.Count <= 0;
            string countText = craftableOnly
                ? CraftableGlyph
                : UiKit.FormatCount(variant.Count);
            // A plain click on a stored row is intentionally inert (extraction is drag-only). A
            // craftable-only row has no drag component, so the button itself opens the window; a
            // stored craftable row routes its plain click through TerminalItemDrag, which knows
            // whether the pointer moved and therefore cannot pop the window on a drag-release.
            Action clickAction = craftableOnly
                ? (Action)(() => CraftJobWindow.Open(variant.Id))
                : NoOp;
            builder.AddButton(countText, clickAction, id: null);
            CustomUIElement cell = builder.Last;
            if (cell == null)
            {
                return;
            }

            Sprite icon = UiKit.IconFor(variant.Id,
                variant.Sample != null ? variant.Sample.spriteAtlasPath : null,
                variant.Sample != null ? variant.Sample.spritePath : null);
            if (icon != null)
            {
                cell.SetSprite(icon);
                if (cell.image != null)
                {
                    // The button prefab uses a sliced frame; an item icon must not inherit that border.
                    cell.image.type = Image.Type.Simple;
                    cell.image.preserveAspect = true;
                }
            }

            ConfigureCountLabel(cell, countText);
            if (craftableOnly)
            {
                cell.SetTooltip(L(Ae2.UI_STORAGE_TOOLTIP_CRAFTABLE_KEY, DisplayName(variant)));
                return;
            }

            // The Shift refresher is attached BEFORE SetTooltip so it runs before the game's own
            // IPointerEnterHandler on the same GameObject and can replace the compact count with the
            // exact one while Shift is held.
            AttachShiftTooltip(cell,
                () => L(Ae2.UI_STORAGE_TOOLTIP_KEY, DisplayName(variant), UiKit.FormatCount(variant.Count)),
                () => L(Ae2.UI_STORAGE_TOOLTIP_KEY, DisplayName(variant),
                    UiKit.FormatExactCount(variant.Count)));
            cell.SetTooltip(L(Ae2.UI_STORAGE_TOOLTIP_KEY, DisplayName(variant), countText));
            Action<ItemVariantView> dragClick = onClick;
            if (dragClick == null && craftable)
            {
                dragClick = itemVariant => CraftJobWindow.Open(itemVariant.Id);
            }

            AttachItemDrag(cell, variant, icon, dragClick, onDragRelease);
        }

        private static void AddFluidCell(CustomUIBuilder builder, FluidVariantView fluid)
        {
            AddFluidCell(builder, fluid, null, true);
        }

        /// <summary>样板 page fluid cell: a click adds this liquid to the focused pattern list.</summary>
        internal static void AddPatternFluidCell(CustomUIBuilder builder, FluidVariantView fluid,
            Action<FluidVariantView> onClick)
        {
            AddFluidCell(builder, fluid, onClick, false);
        }

        private static void AddFluidCell(CustomUIBuilder builder, FluidVariantView fluid,
            Action<FluidVariantView> onClick, bool storageGestures)
        {
            string amountText = UiKit.FormatFluid(fluid.AmountUL);
            if (onClick != null)
            {
                FluidVariantView captured = fluid;
                builder.AddButton(amountText, () => onClick(captured), id: null);
            }
            else
            {
                builder.AddButton(amountText, () => OnFluidCellClicked(fluid), id: null);
            }

            CustomUIElement cell = builder.Last;
            if (cell == null)
            {
                return;
            }

            Sprite fluidIcon = UiKit.FluidIcon();
            Color tint = new Color(0.4f, 0.7f, 0.7f, 1f);
            if (fluidIcon != null)
            {
                cell.SetSprite(fluidIcon);
                if (cell.image != null)
                {
                    cell.image.type = Image.Type.Simple;
                    cell.image.preserveAspect = true;
                }

                Liquid liquid = CellStore.FindLiquid(fluid.LiquidId);
                tint = liquid != null
                    ? UiKit.ColorFromHex(liquid.color, tint)
                    : tint;
                cell.SetImageColor(tint);
            }

            ConfigureCountLabel(cell, amountText);
            AttachShiftTooltip(cell,
                () => L(Ae2.UI_FLUID_TOOLTIP_KEY, FluidName(fluid), UiKit.FormatFluid(fluid.AmountUL)),
                () => L(Ae2.UI_FLUID_TOOLTIP_KEY, FluidName(fluid),
                    UiKit.FormatExactFluid(fluid.AmountUL)));
            cell.SetTooltip(L(Ae2.UI_FLUID_TOOLTIP_KEY, FluidName(fluid), amountText));
            // Right-click starts the virtual-fluid fill mode: the next click on a liquid container
            // (anywhere) fills it from this cell's liquid. The 样板 page has no fluid extraction.
            if (storageGestures)
            {
                AttachRightClick(cell, () => OnFluidCellRightClicked(fluid));
            }
        }

        private static void AttachShiftTooltip(CustomUIElement cell, Func<string> normalText,
            Func<string> shiftedText)
        {
            if (cell == null || cell.root == null)
            {
                return;
            }

            TerminalShiftTooltip refresher = cell.root.GetComponent<TerminalShiftTooltip>();
            if (refresher == null)
            {
                refresher = cell.root.AddComponent<TerminalShiftTooltip>();
            }

            refresher.Configure(normalText, shiftedText);
        }

        private static void AttachItemDrag(CustomUIElement cell, ItemVariantView variant, Sprite icon)
        {
            AttachItemDrag(cell, variant, icon, null, null);
        }

        private static void AttachItemDrag(CustomUIElement cell, ItemVariantView variant, Sprite icon,
            Action<ItemVariantView> onClick, Action<ItemVariantView, Vector2> onDragRelease)
        {
            if (cell == null || cell.root == null)
            {
                return;
            }

            TerminalItemDrag drag = cell.root.GetComponent<TerminalItemDrag>();
            if (drag == null)
            {
                drag = cell.root.AddComponent<TerminalItemDrag>();
            }

            drag.Configure(variant, icon, onClick, onDragRelease);
        }

        private static void AttachRightClick(CustomUIElement cell, Action onRightClick)
        {
            if (cell == null || cell.root == null)
            {
                return;
            }

            TerminalCellRightClick relay = cell.root.GetComponent<TerminalCellRightClick>();
            if (relay == null)
            {
                relay = cell.root.AddComponent<TerminalCellRightClick>();
            }

            relay.Configure(onRightClick);
        }

        private static void AddEmptyCell(CustomUIBuilder builder)
        {
            // A real button target with no left-click action. The right-click relay is attached here
            // too: before the first fluid is stored every fluid cell is empty, and without this relay
            // a right-click ran no handler at all (the reported "UI accepts the click, nothing
            // happens"). Empty-cell right-click stores the first backpack container's liquid.
            builder.AddButton(string.Empty, NoOp, id: null);
            AttachRightClick(builder.Last, OnEmptyCellRightClicked);
        }

        private static void ConfigureCountLabel(CustomUIElement cell, string countText)
        {
            TextMeshProUGUI text = cell.text;
            if (text == null || cell.root == null)
            {
                return;
            }

            // The count must be a direct child of the cell and the LAST sibling, otherwise the icon's
            // Image (or the button's own container) can cover it.
            Transform root = cell.root.transform;
            if (text.transform.parent != root)
            {
                text.transform.SetParent(root, false);
            }

            text.transform.SetAsLastSibling();
            text.gameObject.SetActive(true);
            text.enabled = true;

            CanvasGroup cellGroup = cell.root.GetComponent<CanvasGroup>();
            if (cellGroup != null)
            {
                cellGroup.alpha = 1f;
            }

            CanvasGroup textGroup = text.GetComponent<CanvasGroup>();
            if (textGroup != null)
            {
                textGroup.alpha = 1f;
            }

            // The button prefab centers its label through layout groups. Disable them on this button so
            // the count can be anchored to the bottom-right corner of the cell.
            LayoutGroup[] groups = cell.root.GetComponentsInChildren<LayoutGroup>(true);
            for (int i = 0; i < groups.Length; i++)
            {
                if (groups[i] != null)
                {
                    groups[i].enabled = false;
                }
            }

            ContentSizeFitter fitter = text.GetComponent<ContentSizeFitter>();
            if (fitter != null)
            {
                fitter.enabled = false;
            }

            RectTransform rect = text.rectTransform;
            rect.anchorMin = new Vector2(1f, 0f);
            rect.anchorMax = new Vector2(1f, 0f);
            rect.pivot = new Vector2(1f, 0f);
            rect.anchoredPosition = new Vector2(-2f, 2f);
            rect.sizeDelta = new Vector2(CellSize - 4f, 16f);
            rect.localScale = Vector3.one;

            // Dedupe + script font: count labels are rebuilt with every grid repaint, so assigning
            // an unchanged string would make TMP rebuild its mesh for nothing.
            UiText.Set(text, countText, "terminal cell count");
            text.color = Color.white;
            text.raycastTarget = false;
            text.enableAutoSizing = false;
            text.enableWordWrapping = false;
            text.alignment = TextAlignmentOptions.BottomRight;
            text.fontSize = 12f;
            text.fontStyle = FontStyles.Bold;
            // TMP's own outline renders reliably with the TMP material (a UI Outline component can be
            // ignored by TMP's shader). This keeps the count readable over bright/dark item art.
            // Craftable-only rows can reuse a header/prefab text whose TMP mesh has not been built
            // yet; SetOutlineThickness dereferences that mesh, so configure the outline only when it
            // exists (the label itself is already fully positioned/colored above).
            if (text.mesh != null && text.fontMaterial != null)
            {
                text.outlineWidth = 0.2f;
                text.outlineColor = new Color32(0, 0, 0, 220);
            }
        }

        private static void NoOp()
        {
        }

        // extraction

        private static void OnFluidCellClicked(FluidVariantView fluid)
        {
            if (fluid == null || SaveManager.IsDecoding)
            {
                return;
            }

            NoteLeftClickCell("fluid cell " + (fluid.LiquidId ?? "?"));

            if (string.IsNullOrEmpty(fluid.LiquidId))
            {
                ReportFluidGesture("no fluid variant on the clicked cell",
                    L(Ae2.UI_FLUID_NO_VARIANT_KEY));
                return;
            }

            // Equipped-container shortcut ONLY (3B-2 feedback round 3). The old "first backpack
            // container with free capacity" fallback is intentionally gone: a left-click must never
            // silently fill a random bottle. Right-click is the virtual-fluid pending mode, which
            // fills whichever container the player actually clicks.
            GameItem equippedItem;
            if (!TryGetEquippedContainer(out equippedItem))
            {
                ReportFluidGesture("left-click: no equipped liquid container",
                    L(Ae2.UI_FLUID_HOLD_CONTAINER_KEY));
                return;
            }

            if (!FluidTransfer.IsLiquidContainer(equippedItem))
            {
                ReportFluidGesture("equipped item '" + SafeIdentifier(equippedItem) +
                    "' is not a container",
                    FluidReasonText(Ae2.UI_FLUID_NOT_CONTAINER_KEY, ContainerName(equippedItem)));
                return;
            }

            GameItem container = equippedItem;
            const string route = "equipped";

            if (FluidTransfer.ExtractToContainer(container, fluid.LiquidId, long.MaxValue,
                    NetworkStorage.Current, out long moved, out string reasonKey))
            {
                ReportFluidGesture(route + ": extracted " + moved + " µL into '" +
                    SafeIdentifier(container) + "'",
                    L(Ae2.UI_FLUID_EXTRACTED_KEY, UiKit.FormatFluid(moved), FluidName(fluid)));
                RefreshAfterDrop();
            }
            else
            {
                ReportFluidGesture(route + ": extract failed (" + (reasonKey ?? "?") + ") into '" +
                    SafeIdentifier(container) + "'", FluidReasonText(reasonKey, FluidName(fluid)));
            }
        }

        private static void OnFluidCellRightClicked(FluidVariantView fluid)
        {
            if (fluid == null || SaveManager.IsDecoding)
            {
                return;
            }

            NoteRightClickCell("fluid cell " + (fluid.LiquidId ?? "?"));

            if (string.IsNullOrEmpty(fluid.LiquidId))
            {
                ReportFluidGesture("no fluid variant on the clicked cell",
                    L(Ae2.UI_FLUID_NO_VARIANT_KEY));
                return;
            }

            // Virtual-fluid fill mode: remember this liquid, show a ghost of the fluid icon, and let
            // the next click on any liquid container (terminal, inventory, world) fill that
            // container. A click anywhere else cancels with a localized status.
            BeginFluidPending(fluid);
        }

        private static void BeginFluidPending(FluidVariantView fluid)
        {
            Liquid liquid = null;
            try
            {
                liquid = CellStore.FindLiquid(fluid.LiquidId);
            }
            catch (Exception)
            {
                liquid = null;
            }

            Color tint = liquid != null
                ? UiKit.ColorFromHex(liquid.color, new Color(0.4f, 0.7f, 0.7f, 1f))
                : new Color(0.4f, 0.7f, 0.7f, 1f);
            TerminalFluidPending.Begin(fluid.LiquidId, UiKit.FluidIcon(), tint, GhostCanvasRoot());
            ReportFluidGesture("fluid pending for '" + fluid.LiquidId +
                "': click a liquid container to fill it",
                L(Ae2.UI_FLUID_PENDING_KEY, FluidName(fluid)));
        }

        /// <summary>Called once per frame by TerminalGestureWatcher (no game-state polling).</summary>
        internal static void TickGestures()
        {
            if (window == null || !window.IsAlive)
            {
                CancelGestures();
                return;
            }

            TerminalItemDrag.TickEscape();
            TerminalFluidPending.Tick();
        }

        private static void CancelGestures()
        {
            TerminalItemDrag.CancelActive();
            if (TerminalFluidPending.IsActive)
            {
                TerminalFluidPending.Clear();
            }
        }

        /// <summary>
        /// Virtual-fluid fill resolution. Called by TerminalFluidPending on the next click after a
        /// fluid cell was right-clicked. Only a liquid container is filled; anything else cancels.
        /// </summary>
        internal static void ResolveFluidPending(Vector2 screenPosition)
        {
            if (!TerminalFluidPending.IsActive)
            {
                return;
            }

            string liquidId = TerminalFluidPending.LiquidId;
            TerminalFluidPending.Clear();

            // Pattern-editor marking: while a fluid is pending, a click on an encoder list adds a
            // fluid line (1000 mL, editable) and consumes the click. Containers elsewhere still fill
            // exactly as before.
            if (PatternEditorWindow.TryAcceptFluidPending(liquidId, screenPosition))
            {
                ReportFluidGesture("pending: added fluid line '" + (liquidId ?? "?") +
                    "' to the pattern editor",
                    L(Ae2.UI_FLUID_PENDING_PATTERN_KEY, LiquidName(liquidId)));
                return;
            }

            GameItem item = null;
            try
            {
                item = RenderHandler.RaycastElement<GameItem>(screenPosition);
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Fluid pending: raycast failed (" + ex.GetType().Name + ")");
            }

            if (item == null)
            {
                ReportFluidGesture("pending: release over no item",
                    L(Ae2.UI_FLUID_PENDING_CANCELLED_KEY));
                return;
            }

            if (!FluidTransfer.IsLiquidContainer(item))
            {
                ReportFluidGesture("pending: '" + SafeIdentifier(item) + "' is not a container",
                    FluidReasonText(Ae2.UI_FLUID_NOT_CONTAINER_KEY, ContainerName(item)));
                return;
            }

            if (FluidTransfer.ExtractToContainer(item, liquidId, long.MaxValue,
                    NetworkStorage.Current, out long moved, out string reasonKey))
            {
                ReportFluidGesture("pending: extracted " + moved + " µL into '" +
                    SafeIdentifier(item) + "'",
                    L(Ae2.UI_FLUID_EXTRACTED_KEY, UiKit.FormatFluid(moved),
                        LiquidName(liquidId)));
                RefreshAfterDrop();
            }
            else
            {
                ReportFluidGesture("pending: extract failed (" + (reasonKey ?? "?") +
                    ") into '" + SafeIdentifier(item) + "'",
                    FluidReasonText(reasonKey, LiquidName(liquidId)));
            }
        }

        internal static void CancelFluidPending()
        {
            if (!TerminalFluidPending.IsActive)
            {
                return;
            }

            TerminalFluidPending.Clear();
            ReportFluidGesture("pending: cancelled by player",
                L(Ae2.UI_FLUID_PENDING_CANCELLED_KEY));
        }

        private static string LiquidName(string liquidId)
        {
            try
            {
                Liquid liquid = CellStore.FindLiquid(liquidId);
                return liquid != null && !string.IsNullOrEmpty(liquid.displayName)
                    ? liquid.displayName
                    : liquidId ?? string.Empty;
            }
            catch (Exception)
            {
                return liquidId ?? string.Empty;
            }
        }

        /// <summary>Canvas root used by gesture ghosts (topmost canvas of the terminal hierarchy).</summary>
        internal static RectTransform GhostCanvasRoot()
        {
            return window != null && window.root != null
                ? TerminalGhost.CanvasRoot(window.root.transform)
                : null;
        }

        private static void EnsureGestureWatcher(CustomUIWindow target)
        {
            if (target == null || target.root == null)
            {
                return;
            }

            if (target.root.GetComponent<TerminalGestureWatcher>() == null)
            {
                target.root.AddComponent<TerminalGestureWatcher>();
            }
        }

        /// <summary>
        /// Empty-cell right-click. CustomUI cells are not GameItemElements, so there is no non-drag
        /// "item under the cursor" state. Priority: equipped container (ItemSelectHandler), then a
        /// dragged container, then the first backpack container that holds liquid. Every branch
        /// reports an outcome, so this can never be a silent no-op.
        /// </summary>
        private static void OnEmptyCellRightClicked()
        {
            if (SaveManager.IsDecoding)
            {
                return;
            }

            NoteRightClickCell("empty cell");

            GameItem equippedItem;
            GameItem container;
            string route;
            if (TryGetEquippedContainer(out equippedItem))
            {
                if (!FluidTransfer.IsLiquidContainer(equippedItem))
                {
                    ReportFluidGesture("equipped item '" + SafeIdentifier(equippedItem) +
                        "' is not a container",
                        FluidReasonText(Ae2.UI_FLUID_NOT_CONTAINER_KEY, ContainerName(equippedItem)));
                    return;
                }

                container = equippedItem;
                route = "equipped";
            }
            else
            {
                GameItem held = CurrentHeldItem();
                if (held != null)
                {
                    if (!FluidTransfer.IsLiquidContainer(held))
                    {
                        ReportFluidGesture("held item '" + SafeIdentifier(held) + "' is not a container",
                            FluidReasonText(Ae2.UI_FLUID_NOT_CONTAINER_KEY, ContainerName(held)));
                        return;
                    }

                    container = held;
                    route = "held";
                }
                else
                {
                    if (!FluidTransfer.TryFindBackpackContainerWithContent(out container))
                    {
                        ReportFluidGesture("no equipped or backpack container with liquid",
                            L(Ae2.UI_FLUID_NO_BACKPACK_CONTENT_KEY));
                        return;
                    }

                    route = "backpack";
                }
            }

            if (StoreFluidFromContainer(container, fromDropGrid: false, route: route))
            {
                RefreshAfterDrop();
            }
        }

        /// <summary>
        /// Single store path shared by Shift+drag-drop and the click routes. Never destroys a
        /// container, not even an emptied one: after a drop it always returns the (possibly empty)
        /// container to the backpack through the same remainder path used for partial stores.
        /// </summary>
        private static bool StoreFluidFromContainer(GameItem container, bool fromDropGrid,
            string route = "drop")
        {
            if (container == null || !FluidTransfer.IsLiquidContainer(container))
            {
                ReportFluidGesture(route + ": not a container",
                    FluidReasonText(Ae2.UI_FLUID_NOT_CONTAINER_KEY,
                        container != null ? ContainerName(container) : "?"));
                return false;
            }

            NetworkStorage network = NetworkStorage.Current;
            network.Invalidate();
            network.Rebuild();

            long volume;
            try
            {
                volume = WaterHelper.GetCurrentCapacityUL(container); // 69029, µL
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Fluid gesture: could not read container volume (" +
                    ex.GetType().Name + ")");
                volume = 0L;
            }

            if (volume <= 0L)
            {
                if (fromDropGrid)
                {
                    ReturnToBackpack(container);
                }

                ReportFluidGesture(route + ": no liquid in '" + SafeIdentifier(container) + "'",
                    L(Ae2.UI_FLUID_NO_LIQUID_KEY));
                return false;
            }

            long freeFluid = network.FluidCapacityUL - network.FluidUsedUL;
            if (freeFluid <= 0L)
            {
                if (fromDropGrid)
                {
                    ReturnToBackpack(container);
                }

                ReportFluidGesture(route + ": network has no fluid capacity (" +
                    network.FluidUsedUL.ToString(CultureInfo.InvariantCulture) + "/" +
                    network.FluidCapacityUL.ToString(CultureInfo.InvariantCulture) + " µL)",
                    L(Ae2.UI_FLUID_NO_CAPACITY_KEY));
                return false;
            }

            if (!FluidTransfer.StoreFromContainer(container, network, out long stored,
                    out string reasonKey))
            {
                if (fromDropGrid)
                {
                    ReturnToBackpack(container);
                }

                ReportFluidGesture(route + ": store failed (" + (reasonKey ?? "?") + ") for '" +
                    SafeIdentifier(container) + "'",
                    FluidReasonText(reasonKey, ContainerName(container)));
                return false;
            }

            long remaining;
            try
            {
                remaining = WaterHelper.GetCurrentCapacityUL(container);
            }
            catch (Exception)
            {
                // Unknown: treat as non-empty and never destroy it.
                remaining = 1L;
            }

            if (remaining > 0L)
            {
                // Partial store: the remainder stays in the container and goes back to the backpack.
                if (fromDropGrid)
                {
                    ReturnToBackpack(container);
                }

                ReportFluidGesture(route + ": partial " + stored + " µL stored, " + remaining +
                    " µL remains in '" + SafeIdentifier(container) + "'",
                    L(Ae2.UI_FLUID_PARTIAL_KEY, UiKit.FormatFluid(stored),
                        UiKit.FormatFluid(remaining)));
                return true;
            }

            ReportFluidGesture(route + ": stored " + stored + " µL from '" +
                SafeIdentifier(container) + "'",
                L(Ae2.UI_FLUID_STORED_KEY, UiKit.FormatFluid(stored), ContainerName(container)));

            if (fromDropGrid)
            {
                // Player containers are never destroyed, even when the store emptied them. The empty
                // container goes back to the backpack through the normal remainder path (Flush's
                // OnSlotRemoved still normalizes the render transform on the way out).
                ReturnToBackpack(container);
                CellStore.Log?.Log("Fluid gesture: returned empty container '" +
                    SafeIdentifier(container) + "' to the backpack");
            }

            return true;
        }

        private static GameItem CurrentHeldItem()
        {
            ItemMouseDragHandler handler = ItemMouseDragHandler.current;
            return handler != null ? handler.GetCurrentItem() : null;
        }

        /// <summary>
        /// Equipped item via ItemSelectHandler (decompile 217817; IsEquipped 217855,
        /// GetEquippedItem 217858, TryEquipItem 217874). It is a scene singleton installed by
        /// [RuntimeInitializeOnLoadMethod] (Awake 217849), so it stays valid across UI clicks; it can
        /// still be null during scene transitions and is always null-checked. Returns true when an
        /// item is equipped even if that item is not a container, so callers can report "not a
        /// container" instead of silently falling back to the backpack.
        /// </summary>
        private static bool TryGetEquippedContainer(out GameItem item)
        {
            item = null;
            try
            {
                ItemSelectHandler selector = ItemSelectHandler.current;
                if (selector == null || !selector.IsEquipped)
                {
                    return false;
                }

                item = selector.GetEquippedItem();
                return true;
            }
            catch (Exception)
            {
                item = null;
                return false;
            }
        }

        private static string ContainerName(GameItem container)
        {
            try
            {
                if (container != null && !string.IsNullOrEmpty(container.name))
                {
                    return container.name;
                }
            }
            catch (Exception)
            {
                // Fall through to the identifier.
            }

            return SafeIdentifier(container);
        }

        private static string FluidReasonText(string reasonKey, string subject)
        {
            string name = string.IsNullOrEmpty(subject) ? "?" : subject;
            if (string.IsNullOrEmpty(reasonKey))
            {
                return L(Ae2.UI_FLUID_TRANSFER_FAILED_KEY, name);
            }

            if (string.Equals(reasonKey, Ae2.UI_FLUID_CONTAINER_FULL_KEY, StringComparison.Ordinal) ||
                string.Equals(reasonKey, Ae2.UI_FLUID_NO_LIQUID_KEY, StringComparison.Ordinal) ||
                string.Equals(reasonKey, Ae2.UI_FLUID_NO_CAPACITY_KEY, StringComparison.Ordinal) ||
                string.Equals(reasonKey, Ae2.UI_FLUID_NO_VARIANT_KEY, StringComparison.Ordinal))
            {
                return L(reasonKey);
            }

            return L(reasonKey, name);
        }

        /// <summary>
        /// Single diagnostic exit for every fluid gesture: one ModLog line (English) plus a localized
        /// top-bar status. This is what makes "accepted the click but nothing happened" impossible.
        /// </summary>
        private static void ReportFluidGesture(string outcome, string status)
        {
            fluidGestureCount++;
            lastFluidOutcome = outcome;
            SetStatus(status);
            CellStore.Log?.Log("Fluid gesture: " + outcome);
        }

        private static void NoteLeftClickCell(string cell)
        {
            leftClickCellCount++;
            lastLeftClickCell = cell;
        }

        private static void NoteRightClickCell(string cell)
        {
            rightClickCellCount++;
            lastRightClickCell = cell;
        }

        /// <summary>Called by TerminalCellRightClick for every right-click it receives.</summary>
        internal static void NoteRightClickRelay(bool suppressedByDrag)
        {
            rightClickRelayCount++;
            if (suppressedByDrag)
            {
                rightClickSuppressedCount++;
            }
        }

        /// <summary>
        /// Drag extraction entry point (TerminalItemDrag). Plain clicks never reach here: extraction
        /// happens only for a pointer that moved more than the click threshold. A valid target
        /// inventory receives exactly `requestedCount` units; anything it refuses goes straight back
        /// into the network. Releasing over nothing, or over the terminal's own drop grid, removes
        /// nothing at all.
        /// </summary>
        internal static void ResolveItemDragDrop(ItemVariantView variant, int requestedCount,
            Vector2 screenPosition)
        {
            if (variant == null || SaveManager.IsDecoding)
            {
                return;
            }

            ItemMouseDragHandler drag = ItemMouseDragHandler.current;
            if (drag != null && drag.IsDraggingItem)
            {
                CellStore.Log?.Log("Drag extract: ignored while the game is dragging an item");
                return;
            }

            GameInventory target = null;
            try
            {
                target = RenderHandler.RaycastFindParentElement<GameInventory>(screenPosition);
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Drag extract: target raycast failed (" +
                    ex.GetType().Name + ")");
            }

            int count = requestedCount > 0 ? Math.Min(requestedCount, variant.Count) : variant.Count;
            if (count <= 0)
            {
                SetStatus(L(Ae2.UI_EXTRACT_NONE_KEY));
                return;
            }

            if (target == null || IsDropGrid(target))
            {
                // No place to put the items: do not drain the network. A no-target release is a
                // pure no-op, which is safer than a drain-and-reinsert round trip.
                SetStatus(L(Ae2.UI_EXTRACT_NO_TARGET_KEY, count, DisplayName(variant)));
                CellStore.Log?.Log("Drag extract: released over no valid target; " +
                    count.ToString(CultureInfo.InvariantCulture) + " x '" + variant.Id +
                    "' stays in the network");
                return;
            }

            ExtractVariantTo(variant, count, target);
        }

        /// <summary>Per-snapshot accounting for one drag extraction; sums must match Extracted.</summary>
        internal sealed class ExtractionAccounting
        {
            public int Extracted;
            public int Placed;
            public int Returned;
            public int Held;
        }

        /// <summary>
        /// Moves `requestedCount` units out of the network and offers each restored stack to exactly
        /// one target inventory. Whatever the target refuses is re-inserted into the network with an
        /// EXACT remainder snapshot (unitCount = extracted - placed, never the original amount). The
        /// terminal drop grid is only a last-resort hold. No item unit is ever created or destroyed
        /// by this method.
        /// </summary>
        private static void ExtractVariantTo(ItemVariantView variant, int requestedCount,
            GameInventory target)
        {
            NetworkStorage network = NetworkStorage.Current;
            network.Invalidate();
            network.Rebuild();

            ExtractionAccounting accounting = ExtractVariantCore(network, variant, requestedCount, target);
            RefreshAfterExtraction();
            LogExtractionAccounting(variant, accounting);

            if (accounting.Extracted <= 0)
            {
                SetStatus(L(Ae2.UI_EXTRACT_NONE_KEY));
                CellStore.Log?.Warning(L(Ae2.UI_EXTRACT_NONE_KEY));
                return;
            }

            if (accounting.Returned > 0)
            {
                SetStatus(L(Ae2.UI_EXTRACT_DRAG_PARTIAL_KEY, accounting.Placed, accounting.Returned,
                    DisplayName(variant)));
                CellStore.Log?.Warning("Drag extract: placed " +
                    accounting.Placed.ToString(CultureInfo.InvariantCulture) + ", returned " +
                    accounting.Returned.ToString(CultureInfo.InvariantCulture) + ", held " +
                    accounting.Held.ToString(CultureInfo.InvariantCulture) + " x '" + variant.Id +
                    "'");
            }
            else if (accounting.Placed > 0)
            {
                SetStatus(L(Ae2.UI_EXTRACT_SUCCESS_KEY, accounting.Placed, DisplayName(variant)));
                CellStore.Log?.Log("Drag extract: placed " +
                    accounting.Placed.ToString(CultureInfo.InvariantCulture) + " x '" + variant.Id + "'");
            }
            else
            {
                SetStatus(L(Ae2.UI_EXTRACT_FAILED_KEY, DisplayName(variant)));
                CellStore.Log?.Warning(L(Ae2.UI_EXTRACT_FAILED_KEY, DisplayName(variant)));
            }
        }

        /// <summary>
        /// Test seam and shared implementation: never touches CustomUI state, so F9 can prove the
        /// conservation rule (extracted = placed + returned + held) on a synthetic network/target.
        /// </summary>
        internal static ExtractionAccounting ExtractVariantCore(NetworkStorage network,
            ItemVariantView variant, int requestedCount, GameInventory target)
        {
            ExtractionAccounting accounting = new ExtractionAccounting();
            if (network == null || variant == null || target == null)
            {
                return accounting;
            }

            int count = requestedCount > 0 ? Math.Min(requestedCount, variant.Count) : variant.Count;
            if (count <= 0)
            {
                return accounting;
            }

            // Baseline for the final reconciliation (network delta must explain returned units).
            int networkBefore = 0;
            try
            {
                networkBefore = CountNetworkUnits(network, variant.Id, variant.StateKey);
            }
            catch (Exception)
            {
                networkBefore = 0;
            }

            int dropGridBefore = CountDropGridUnits(variant.Id);

            if (!network.TryExtractItem(variant.Id, variant.StateKey, count,
                    out List<(ItemSnapshot, int)> removed) || removed == null || removed.Count == 0)
            {
                return accounting;
            }

            foreach ((ItemSnapshot snapshot, int amount) in removed)
            {
                if (snapshot == null || amount <= 0)
                {
                    continue;
                }

                accounting.Extracted += amount;

                GameItem item = null;
                try
                {
                    item = SnapshotCodec.Restore(snapshot);
                }
                catch (Exception ex)
                {
                    CellStore.Log?.Warning("Extraction restore failed (" + ex.GetType().Name + ")");
                }

                if (item == null)
                {
                    // Restore failed after the network already removed the entry: put the data back.
                    if (network.TryInsertItem(snapshot, amount, out int restored) && restored > 0)
                    {
                        accounting.Returned += restored;
                        accounting.Held += Math.Max(0, amount - restored);
                    }
                    else
                    {
                        accounting.Held += amount;
                        CellStore.Log?.Error("Extraction could not restore or re-insert '" +
                            variant.Id + "'");
                    }

                    continue;
                }

                try
                {
                    item.SetAmount(amount);
                }
                catch (Exception)
                {
                    // Restore already produced the stored unitCount.
                }

                int unplaced;
                try
                {
                    unplaced = GraphUtils.TryAcceptAll(target, item);
                }
                catch (Exception ex)
                {
                    CellStore.Log?.Warning("Drag extract: target placement failed (" +
                        ex.GetType().Name + ")");
                    unplaced = SafeLiveUnitCount(item, amount);
                }

                // Placing into the target inventory re-parents through
                // TreeNodeRender.ResetParent/SetParent (214319/214299). Normalize the item's local
                // scale chain so a scaled source inventory can never leave a baked scale on it.
                RecordItemTransformReset(item, "extract");

                unplaced = Math.Max(0, Math.Min(amount, unplaced));

                // `amount - unplaced` is what the target accepted. The live carrier may have a
                // different unitCount (TryAcceptOnce splits through GameItem.GetSplitItem), so the
                // REMAINDER is defined by this accounting, never by item.unitCount alone.
                int placedNow = amount - unplaced;
                accounting.Placed += placedNow;

                if (unplaced <= 0)
                {
                    // The whole offered stack was accepted. The carrier is empty or reparented.
                    continue;
                }

                int remainderUnits = unplaced;

                // Defensive: the game may have inserted the carrier into some inventory even though
                // TryAcceptAll reported a remainder. Count it as placed and never re-insert it: a
                // parented carrier cannot be moved, and returning data for units that already sit in
                // an inventory would duplicate them in the network.
                if (item.parentInventory != null)
                {
                    int takenByGame = Math.Min(remainderUnits, SafeLiveUnitCount(item, remainderUnits));
                    accounting.Placed += remainderUnits;
                    if (takenByGame < remainderUnits)
                    {
                        CellStore.Log?.Warning("Extraction: a parented carrier reported " +
                            takenByGame.ToString(CultureInfo.InvariantCulture) + " of " +
                            remainderUnits.ToString(CultureInfo.InvariantCulture) + " remaining units");
                    }

                    continue;
                }

                // Return the remainder to the network. The snapshot's unitCount must equal the
                // remainder: re-inserting the original (full) snapshot is the duplication bug.
                ItemSnapshot remainder = null;
                try
                {
                    remainder = SnapshotCodec.Capture(item);
                }
                catch (Exception)
                {
                    remainder = null;
                }

                if (remainder != null)
                {
                    int liveUnits = SafeLiveUnitCount(item, remainderUnits);
                    if (liveUnits > 0 && liveUnits < remainderUnits)
                    {
                        remainderUnits = liveUnits;
                    }

                    remainder.unitCount = remainderUnits;
                }

                // Return the remainder to the network. `returned` counts ONLY units the network
                // accepted; `held` counts ONLY units that genuinely stay in the drop grid. A unit is
                // never counted in both. GameItemElement.Destroy only destroys the render
                // GameObject, so the managed unitCount stays readable: deciding "still alive" from
                // unitCount alone re-held an already-returned stack in the drop grid (duplication).
                int reinserted = 0;
                bool returnedToNetwork = remainder != null &&
                    network.TryInsertItem(remainder, remainderUnits, out reinserted) && reinserted > 0;

                if (returnedToNetwork)
                {
                    accounting.Returned += reinserted;
                    int surplus = Math.Max(0, remainderUnits - reinserted);

                    // Consume exactly the units the network now owns. TryDestroyAll destroys a fully
                    // consumed stack and SetAmounts a partial one to the exact leftover
                    // (192753-192780). IsItemConsumed recognizes both outcomes.
                    if (!IsItemConsumed(item))
                    {
                        try
                        {
                            GraphUtils.TryDestroyAll(new List<GameItem> { item }, reinserted);
                        }
                        catch (Exception ex)
                        {
                            CellStore.Log?.Warning("Drag extract: consuming the returned stack failed (" +
                                ex.GetType().Name + ")");
                        }
                    }

                    if (surplus > 0 && !IsItemConsumed(item))
                    {
                        int live = Math.Max(0, Math.Min(surplus, SafeLiveUnitCount(item, surplus)));
                        if (SafeLiveUnitCount(item, surplus) > surplus)
                        {
                            // Never hold more units than the network did not take.
                            try
                            {
                                item.SetAmount(surplus);
                                live = Math.Max(0, Math.Min(surplus, SafeLiveUnitCount(item, surplus)));
                            }
                            catch (Exception)
                            {
                                live = surplus;
                            }
                        }

                        if (live > 0)
                        {
                            HoldOverflow(item);
                            accounting.Held += live;
                        }
                    }
                    else if (!IsItemConsumed(item))
                    {
                        // Defensive: the carrier outlived the consumption call although the network
                        // took every remainder unit. Any genuinely remaining units are held once.
                        int leftover = Math.Max(0, Math.Min(remainderUnits,
                            SafeLiveUnitCount(item, 0)));
                        if (leftover > 0)
                        {
                            HoldOverflow(item);
                            accounting.Held += leftover;
                        }
                    }

                    continue;
                }

                // The network accepted nothing: the whole remainder is genuinely not returned.
                if (IsItemConsumed(item))
                {
                    accounting.Held += remainderUnits;
                    CellStore.Log?.Error("Extraction lost " +
                        remainderUnits.ToString(CultureInfo.InvariantCulture) + " unit(s) of '" +
                        SafeIdentifier(item) + "' before it could be returned or held");
                    continue;
                }

                int heldUnits = Math.Max(0, Math.Min(remainderUnits, SafeLiveUnitCount(item, remainderUnits)));
                if (heldUnits > 0)
                {
                    HoldOverflow(item);
                    accounting.Held += heldUnits;
                    CellStore.Log?.Warning(L(Ae2.UI_DROP_HELD_KEY, SafeIdentifier(item)));
                }
            }

            ReconcileExtractionAccounting(network, variant, networkBefore, dropGridBefore, accounting);
            return accounting;
        }

        /// <summary>
        /// Requirement: placed + returned + held == extracted must hold against the real inventory
        /// state, not only against the local counters. Re-reads the network and recomputes:
        /// actualReturned = (networkAfter - networkBefore) + extracted
        /// actualHeld = extracted - placed - actualReturned
        /// If a callback (drop-grid store, game-side split) changed the truth mid-flight, the counters
        /// are corrected here and the correction is logged.
        /// </summary>
        private static void ReconcileExtractionAccounting(NetworkStorage network, ItemVariantView variant,
            int networkBefore, int dropGridBefore, ExtractionAccounting accounting)
        {
            if (network == null || variant == null || accounting == null || accounting.Extracted <= 0)
            {
                return;
            }

            int networkAfter;
            try
            {
                network.Invalidate();
                network.Rebuild();
                networkAfter = CountNetworkUnits(network, variant.Id, variant.StateKey);
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Drag extract reconciliation could not re-read the network (" +
                    ex.GetType().Name + ")");
                return;
            }

            // returned = what the network actually gained (net of the extraction).
            int actualReturned = networkAfter - networkBefore + accounting.Extracted;
            if (actualReturned < 0)
            {
                actualReturned = 0;
            }

            // held = what the drop grid actually gained. Units neither placed nor returned must sit
            // there; if the drop grid was already flushed, the implied remainder is used instead.
            int dropGridAfter = CountDropGridUnits(variant.Id);
            int actualHeld = Math.Max(0, dropGridAfter - dropGridBefore);
            int impliedHeld = accounting.Extracted - accounting.Placed - actualReturned;
            if (actualHeld != impliedHeld && impliedHeld >= 0)
            {
                // The two views can disagree only if a callback consumed the held stack after it was
                // parked; the network delta plus placement is authoritative for the invariant.
                actualHeld = impliedHeld;
            }

            if (actualHeld < 0)
            {
                actualHeld = 0;
            }

            if (actualReturned != accounting.Returned || actualHeld != accounting.Held)
            {
                CellStore.Log?.Warning("Drag extract reconciliation: networkBefore=" +
                    networkBefore.ToString(CultureInfo.InvariantCulture) + ", networkAfter=" +
                    networkAfter.ToString(CultureInfo.InvariantCulture) + ", dropGridBefore=" +
                    dropGridBefore.ToString(CultureInfo.InvariantCulture) + ", dropGridAfter=" +
                    dropGridAfter.ToString(CultureInfo.InvariantCulture) + ", corrected returned/held " +
                    accounting.Returned.ToString(CultureInfo.InvariantCulture) + "/" +
                    accounting.Held.ToString(CultureInfo.InvariantCulture) + " -> " +
                    actualReturned.ToString(CultureInfo.InvariantCulture) + "/" +
                    actualHeld.ToString(CultureInfo.InvariantCulture) + " x '" + variant.Id + "'");
                accounting.Returned = actualReturned;
                accounting.Held = actualHeld;
            }
        }

        /// <summary>Units of one identifier currently parked in the terminal's hidden drop grid.</summary>
        private static int CountDropGridUnits(string id)
        {
            if (dropZone == null || dropZone.Grid == null || string.IsNullOrEmpty(id))
            {
                return 0;
            }

            int total = 0;
            try
            {
                foreach (GameItem item in dropZone.Grid.childItems)
                {
                    if (item == null || !string.Equals(item.identifier, id, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    long next = (long)total + Math.Max(0, item.unitCount);
                    total = next > int.MaxValue ? int.MaxValue : (int)next;
                }
            }
            catch (Exception)
            {
                return total;
            }

            return total;
        }

        private static int CountNetworkUnits(NetworkStorage network, string id, string stateKey)
        {
            if (network == null || string.IsNullOrEmpty(id))
            {
                return 0;
            }

            long total = 0;
            foreach (ItemVariantView v in network.ItemVariants())
            {
                if (v == null || !string.Equals(v.Id, id, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(stateKey) &&
                    !string.Equals(v.StateKey, stateKey, StringComparison.Ordinal))
                {
                    continue;
                }

                total += Math.Max(0, v.Count);
            }

            return total > int.MaxValue ? int.MaxValue : (int)total;
        }

        private static void LogExtractionAccounting(ItemVariantView variant, ExtractionAccounting accounting)
        {
            if (accounting == null)
            {
                return;
            }

            CellStore.Log?.Log("Drag extract accounting: extracted=" +
                accounting.Extracted.ToString(CultureInfo.InvariantCulture) + ", placed=" +
                accounting.Placed.ToString(CultureInfo.InvariantCulture) + ", returned=" +
                accounting.Returned.ToString(CultureInfo.InvariantCulture) + ", held=" +
                accounting.Held.ToString(CultureInfo.InvariantCulture) + " x '" +
                (variant != null ? variant.Id : "?") + "'");

            int accounted = accounting.Placed + accounting.Returned + accounting.Held;
            if (accounted != accounting.Extracted)
            {
                CellStore.Log?.Error("Drag extract accounting mismatch: extracted=" +
                    accounting.Extracted.ToString(CultureInfo.InvariantCulture) + " but placed+returned+held=" +
                    accounted.ToString(CultureInfo.InvariantCulture) + " x '" +
                    (variant != null ? variant.Id : "?") + "'");
            }
        }

        private static int SafeLiveUnitCount(GameItem item, int fallback)
        {
            try
            {
                return item != null ? item.unitCount : fallback;
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        /// <summary>
        /// True when the game item is gone. GameItemElement.Destroy (202358) destroys the render
        /// GameObject but keeps the managed unitCount readable, so unitCount alone cannot prove that a
        /// stack was consumed for the network. Without this check a returned stack was also held in the
        /// drop grid and later stored a second time (the duplication bug).
        /// </summary>
        private static bool IsItemConsumed(GameItem item)
        {
            if (item == null)
            {
                return true;
            }

            try
            {
                GameItemElement element = item as GameItemElement;
                if (element == null)
                {
                    return false;
                }

                return element.IsDestroyed() || element.handler == null;
            }
            catch (Exception)
            {
                // MissingReferenceException means the Unity side is gone: treat as consumed.
                return true;
            }
        }

        private static void HoldOverflow(GameItem item)
        {
            if (item == null)
            {
                return;
            }

            if (dropZone != null && dropZone.HoldOverflow(item))
            {
                CellStore.Log?.Warning(L(Ae2.UI_DROP_HELD_KEY, SafeIdentifier(item)));
                return;
            }

            CellStore.Log?.Error("Extraction could not return '" + SafeIdentifier(item) +
                "'; the item is not in any container");
        }

        private static void RefreshAfterExtraction()
        {
            NetworkStorage.Current.Invalidate();
            NetworkStorage.Current.Rebuild();
            PopulateGrid();
            if (dropZone != null)
            {
                dropZone.SuppressNonInventoryRaycasts();
            }
        }

        internal static List<TerminalEntry> BuildVisibleList()
        {
            return BuildVisibleList(true);
        }

        /// <summary>
        /// Builds the visible rows for the current source/filter/sort. 可合成 lists EVERY provider
        /// pattern output, including ones already stored (those rows still render "+"). 全部 is the
        /// union of stored variants and craftable outputs, deduped by identifier: a stored item keeps
        /// its stored count (even 1) and only a not-stored craftable row renders "+". Fluids never
        /// produce craftable rows.
        /// </summary>
        private static List<TerminalEntry> BuildVisibleList(bool includeCraftable,
            IReadOnlyList<ItemVariantView> storedOverride = null)
        {
            List<TerminalEntry> visible = new List<TerminalEntry>();
            string query = searchText != null ? searchText.Trim() : string.Empty;
            bool wantCraftable = includeCraftable && source != ViewSource.Stored &&
                filter != StorageFilter.Fluids;
            if (wantCraftable)
            {
                EnsureCraftableIndex();
            }

            if (includeCraftable && source == ViewSource.Craftable)
            {
                if (!wantCraftable)
                {
                    return visible; // 仅流体 has no craftable rows
                }

                // 可合成 is the pattern catalogue, not the network contents: a stored output must
                // stay listed (with the "+" glyph) because it can still be crafted.
                foreach (ItemVariantView craftable in CraftableViews.Values)
                {
                    if (craftable == null)
                    {
                        continue;
                    }

                    if (query.Length > 0 && DisplayName(craftable)
                        .IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }

                    visible.Add(new TerminalEntry { Item = craftable, Craftable = true });
                }

                visible.Sort(CompareEntries);
                return visible;
            }

            HashSet<string> listedIds = new HashSet<string>(StringComparer.Ordinal);

            if (filter != StorageFilter.Fluids)
            {
                IReadOnlyList<ItemVariantView> storedVariants =
                    storedOverride ?? NetworkStorage.Current.ItemVariants();
                foreach (ItemVariantView variant in storedVariants)
                {
                    if (variant == null)
                    {
                        continue;
                    }

                    if (query.Length > 0 &&
                        DisplayName(variant).IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }

                    if (!string.IsNullOrEmpty(variant.Id))
                    {
                        listedIds.Add(variant.Id);
                    }

                    visible.Add(new TerminalEntry
                    {
                        Item = variant,
                        Craftable = wantCraftable && variant.Id != null && CraftableViews.ContainsKey(variant.Id),
                    });
                }

                if (wantCraftable)
                {
                    foreach (ItemVariantView craftable in CraftableViews.Values)
                    {
                        if (craftable == null || listedIds.Contains(craftable.Id))
                        {
                            continue; // already listed as a stored variant (that row shows the count/"+" glyph)
                        }

                        if (query.Length > 0 && DisplayName(craftable)
                            .IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            continue;
                        }

                        visible.Add(new TerminalEntry { Item = craftable, Craftable = true });
                    }
                }
            }

            if (filter != StorageFilter.Items)
            {
                foreach (FluidVariantView fluid in NetworkStorage.Current.FluidVariants())
                {
                    if (fluid == null)
                    {
                        continue;
                    }

                    if (query.Length > 0 &&
                        FluidName(fluid).IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }

                    visible.Add(new TerminalEntry { Fluid = fluid });
                }
            }

            visible.Sort(CompareEntries);
            return visible;
        }

        // provider craftable index

        /// <summary>Forces the next 可合成/全部 rebuild to rescan provider pattern slots.</summary>
        internal static void InvalidateCraftableIndex()
        {
            craftableIndexValid = false;
        }

        /// <summary>
        /// Provider pattern add/remove hook: invalidate the craftable index (and bump the revision)
        /// and, when the terminal is open, arm one deferred repaint so 可合成/全部 reflect the new
        /// pattern. The repaint never runs inside the game's UncheckedAccept/Expel callback; it is
        /// queued for the end of the frame. PopulateGrid reads the current source/filter/searchText,
        /// so the visible 可合成/全部 choice, search text and sort order are preserved.
        /// </summary>
        internal static void OnProviderCraftablesChanged()
        {
            craftableIndexValid = false;
            // Every change gets a new revision. A repaint armed before this change is therefore
            // identifiable when it runs, and because it rebuilds from the CURRENT index it always
            // shows the newest state (fixes: insert schedules repaint -> remove arrives -> the stale
            // row survived because the cached craftable views were never cleared).
            craftableRevision++;
            ScheduleProviderRepaint(craftableRevision);
        }

        /// <summary>
        /// Arms exactly one deferred repaint (0 s => end of frame). If one is already pending it is
        /// left in place: when it runs it rebuilds from the CURRENT index, so any later change in the
        /// meantime is already included (and its revision is logged).
        /// </summary>
        private static void ScheduleProviderRepaint(int revision)
        {
            if (!IsOpen || gridHost == null || SaveManager.IsDecoding || providerRepaintScheduled)
            {
                return;
            }

            providerRepaintScheduled = true;
            try
            {
                ModHelper.Delay(Ae2.MOD_ID, 0f, () => ApplyProviderRepaint(revision));
            }
            catch (Exception)
            {
                // Mod stop/scene teardown rejects new coroutines; the next open rebuilds anyway.
                providerRepaintScheduled = false;
            }
        }

        private static void ApplyProviderRepaint(int scheduledRevision)
        {
            providerRepaintScheduled = false;
            if (!IsOpen || gridHost == null || SaveManager.IsDecoding)
            {
                return;
            }

            int revisionAtStart = craftableRevision;
            if (scheduledRevision != revisionAtStart)
            {
                // This callback was armed before the newest change (the insert-then-remove race).
                // PopulateGrid below still shows the newest state because BuildVisibleList ->
                // EnsureCraftableIndex clears and rescans the CURRENT provider slots.
                CellStore.Log?.Log("Provider craftable repaint: scheduled revision " +
                    scheduledRevision.ToString(CultureInfo.InvariantCulture) + " superseded by " +
                    revisionAtStart.ToString(CultureInfo.InvariantCulture));
            }

            PopulateGrid(); // clears the old cells, rebuilds the list from the fresh index
            if (revisionAtStart != craftableRevision)
            {
                // A change landed while repainting: arm exactly one more repaint for the newest state.
                ScheduleProviderRepaint(craftableRevision);
            }
        }

        /// <summary>Self-test seam: runs the deferred repaint body for the current revision.</summary>
        internal static void FlushProviderRepaintForTest()
        {
            ApplyProviderRepaint(craftableRevision);
        }

        /// <summary>
        /// A provider item added to / removed from a shop container may bring or take away patterns
        /// even while the terminal is closed, so the lazy scan must be invalidated then too. Hooks
        /// are installed on the twelve built-in EmporiumEntry inventories; a backpack/container is
        /// covered separately because its own slots bubble the change through its parent inventory.
        /// Idempotent: the multicast invocation list itself records the hook, so no static
        /// GameInventory field is needed.
        /// </summary>
        private static void EnsureProviderInventoryHooks()
        {
            EmporiumEntry entry = EmporiumEntry.Instance;
            if (entry == null)
            {
                return;
            }

            WatchProviderInventory(entry.frontInvinvElement);
            WatchProviderInventory(entry.backInvinvElement);
            WatchProviderInventory(entry.backInvinvElementCounter);
            WatchProviderInventory(entry.showcaseElement);
            WatchProviderInventory(entry.invElement);
            WatchProviderInventory(entry.hiddenElement);
            WatchProviderInventory(entry.afterhourInventory);
            WatchProviderInventory(entry.hirelingInv);
            WatchProviderInventory(entry.vendingMachineElement);
            WatchProviderInventory(entry.vendingFountainElement);
            WatchProviderInventory(entry.soldElement);
            WatchProviderInventory(entry.trashcanInvElement);
        }

        private static void WatchProviderInventory(GameInventory inventory)
        {
            if (inventory == null)
            {
                return;
            }

            try
            {
                Action<GameItem, GameInventory, SlotMarker> hook = OnProviderInventoryChanged;
                if (!ContainsSlotHook(inventory.onSlotAddItemEndFunc, hook))
                {
                    inventory.onSlotAddItemEndFunc += hook;
                }

                if (!ContainsSlotHook(inventory.onSlotRemoveItemEndFunc, hook))
                {
                    inventory.onSlotRemoveItemEndFunc += hook;
                }
            }
            catch (Exception)
            {
                // A destroyed inventory cannot be hooked; the next scan tries the live instance.
            }
        }

        private static void OnProviderInventoryChanged(GameItem item, GameInventory inventory,
            SlotMarker slot)
        {
            if (item == null)
            {
                return;
            }

            bool isProvider;
            try
            {
                isProvider = item.IsTag(Ae2.AE2_PROVIDER_TAG);
            }
            catch (Exception)
            {
                return;
            }

            // Unrelated shop churn must not invalidate the scan.
            if (isProvider)
            {
                OnProviderCraftablesChanged();
            }
        }

        private static bool ContainsSlotHook(Action<GameItem, GameInventory, SlotMarker> handlers,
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

        // self-test seams
        // These exist only so F9 can exercise the index and the 可合成/全部 lists without a real
        // PlayerStore inventory layout. They never add state beyond the normal scan caches.

        internal static void RebuildCraftableIndexForTest(IReadOnlyList<GameItem> candidates)
        {
            craftableIndexValid = true;
            IndexCraftableCandidates(candidates, null); // clears the view dictionary first
        }

        /// <summary>
        /// Runs the REAL lazy path against an injected candidate list: it rescans only when the index
        /// was invalidated, and clears the views through the same code the production scan uses. A
        /// provider slot callback that fails to invalidate — or a scan that does not clear removed
        /// entries — therefore shows up as a stale index instead of being masked by a rebuild.
        /// </summary>
        internal static void EnsureCraftableIndexForTest(IReadOnlyList<GameItem> candidates)
        {
            if (craftableIndexValid)
            {
                return;
            }

            RebuildCraftableIndexForTest(candidates);
        }

        internal static bool CraftableIndexContainsForTest(string identifier)
        {
            return !string.IsNullOrEmpty(identifier) && CraftableViews.ContainsKey(identifier);
        }

        /// <summary>
        /// True when the VISIBLE 可合成 page (default filter/search) shows the identifier as a
        /// craftable row. Uses the same BuildVisibleList path as a real repaint, so it catches a
        /// correct index that never reached the visible list (stale cells / stale cached views).
        /// </summary>
        internal static bool CraftableListContainsForTest(string identifier)
        {
            if (string.IsNullOrEmpty(identifier))
            {
                return false;
            }

            foreach (TerminalEntry entry in BuildVisibleListForTest(true))
            {
                if (entry != null && entry.Craftable && entry.Item != null &&
                    string.Equals(entry.Item.Id, identifier, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        internal static void SetCraftableViewsForTest(IReadOnlyList<string> identifiers)
        {
            CraftableViews.Clear();
            craftableIndexValid = true;
            if (identifiers == null)
            {
                return;
            }

            foreach (string identifier in identifiers)
            {
                if (string.IsNullOrEmpty(identifier) || CraftableViews.ContainsKey(identifier))
                {
                    continue;
                }

                CraftableViews.Add(identifier, new ItemVariantView
                {
                    Id = identifier,
                    StateKey = string.Empty,
                    Sample = null,
                    Count = 0,
                });
            }
        }

        internal static void ResetCraftableIndexForTest()
        {
            CraftableViews.Clear();
            craftableIndexValid = false;
        }

        /// <summary>Builds the 可合成 (true) or 全部 (false) rows with the default filter/search.</summary>
        internal static List<TerminalEntry> BuildVisibleListForTest(bool craftableSource)
        {
            return BuildVisibleListForTest(craftableSource, null);
        }

        /// <summary>
        /// Same seam with an explicit stored-variant list, so the union/count rules can be tested
        /// deterministically against a known network snapshot without touching the live terminal.
        /// </summary>
        internal static List<TerminalEntry> BuildVisibleListForTest(bool craftableSource,
            IReadOnlyList<ItemVariantView> storedOverride)
        {
            ViewSource previousSource = source;
            StorageFilter previousFilter = filter;
            string previousSearch = searchText;
            try
            {
                source = craftableSource ? ViewSource.Craftable : ViewSource.All;
                filter = StorageFilter.All;
                searchText = string.Empty;
                return BuildVisibleList(true, storedOverride);
            }
            finally
            {
                source = previousSource;
                filter = previousFilter;
                searchText = previousSearch;
            }
        }

        /// <summary>
        /// Count glyph rule: a craftable-only row (no stored units) renders "+"; a stored count of 1
        /// renders "1" because presence in 已存储/全部 must win over the craftable marker.
        /// </summary>
        internal static string CraftableCountTextForTest(int count)
        {
            return count <= 0 ? CraftableGlyph : UiKit.FormatCount(count);
        }

        /// <summary>
        /// Scans every owned provider's nine pattern slots and indexes the primary item output of each
        /// usable processing pattern. Runs lazily (UI open / first 可合成/全部 rebuild), never per frame,
        /// and is a no-op with no save or with no providers/patterns.
        /// </summary>
        private static void EnsureCraftableIndex()
        {
            if (craftableIndexValid)
            {
                return;
            }

            craftableIndexValid = true; // a failed scan leaves an empty index instead of retrying in a loop
            EnsureProviderInventoryHooks();
            List<GameItem> all = null;
            PlayerStore store = PlayerStore.Instance;
            if (store != null && !SaveManager.IsDecoding)
            {
                try
                {
                    // FindAllItem walks every shop inventory window (front/back/inv/afterhour/...), and
                    // GraphUtils.FindAllChildrenType descends into backpacks/containers, so a provider
                    // carried inside a backpack is included. Diagnostics below report the counts so a
                    // missing provider is visible in the log instead of an unexplained empty 可合成.
                    all = store.FindAllItem();
                }
                catch (Exception)
                {
                    all = null;
                }
            }

            // IndexCraftableCandidates clears the cached views first, so a removed pattern really
            // disappears from 可合成 even when the new scan finds nothing (null => empty index).
            IndexCraftableCandidates(all, CellStore.Log);
        }

        /// <summary>
        /// Shared indexing pass for the terminal craftable list. Logs one diagnostic line per
        /// provider/pattern, including the exact skip reason (blank/corrupt/unknown_kind/
        /// no_item_output/invalid), so an empty 合成 page can be diagnosed from F9 logs.
        /// </summary>
        private static void IndexCraftableCandidates(IReadOnlyList<GameItem> candidates, ModLog log)
        {
            // ALWAYS start from an empty index. The visible list must reflect the CURRENT provider
            // slots, not the union of every scan this session: removing a pattern used to leave its
            // output in CraftableViews even though the rescan logged indexed=0, which left a stale
            // 可合成 row behind. Clearing here is shared by the production scan and both test seams.
            CraftableViews.Clear();
            if (candidates == null)
            {
                log?.Log("Craftable scan: no candidates (empty index)");
                return;
            }

            int taggedProviders = 0;
            int ownedProviders = 0;
            foreach (GameItem candidate in candidates)
            {
                if (candidate == null)
                {
                    continue;
                }

                try
                {
                    if (!candidate.IsTag(Ae2.AE2_PROVIDER_TAG))
                    {
                        continue;
                    }

                    taggedProviders++;
                    if (GeneralHelper.IsItemOwned(candidate))
                    {
                        ownedProviders++;
                    }
                }
                catch (Exception)
                {
                    // Diagnostics only; the real discovery pass below is independent.
                }
            }

            List<GameItem> providers = ProviderLogic.FindProviders(candidates);
            int patternCount = 0;
            int indexedCount = 0;
            int duplicateCount = 0;
            int skippedCount = 0;
            string indexedIds = string.Empty;
            string skipReasons = string.Empty;
            log?.Log("Craftable scan: candidates=" + candidates.Count.ToString(CultureInfo.InvariantCulture) +
                ", tagged providers=" + taggedProviders.ToString(CultureInfo.InvariantCulture) +
                ", owned providers=" + ownedProviders.ToString(CultureInfo.InvariantCulture) +
                ", discovered=" + providers.Count.ToString(CultureInfo.InvariantCulture));

            foreach (GameItem provider in providers)
            {
                if (provider == null || !PatternProvider.TryGetSlots(provider, out List<ProviderSlotInventory> slots))
                {
                    log?.Warning("Craftable scan: a provider did not expose its window slots");
                    continue;
                }

                // Providers can also live inside a backpack/container that is not one of the twelve
                // built-in EmporiumEntry inventories. Hook the container that currently holds the
                // provider so taking it out (or putting another one in) invalidates the next scan.
                try
                {
                    WatchProviderInventory(provider.parentInventory);
                }
                catch (Exception)
                {
                    // Diagnostics-only container lookup; the built-in hooks still cover the shop.
                }

                int providerPatterns = 0;
                foreach (ProviderSlotInventory slot in slots)
                {
                    if (slot == null || slot.Kind != ProviderSlotKind.Pattern)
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

                    patternCount++;
                    providerPatterns++;

                    if (!TryPrimaryOutputId(pattern, out string outputId, out string reason))
                    {
                        skippedCount++;
                        skipReasons += " provider#" + ProviderIdForLog(provider) + "/slot" +
                            slot.Index.ToString(CultureInfo.InvariantCulture) + "=" + reason;
                        // One line per slot proves whether the slot is EMPTY (no item), holds a BLANK
                        // pattern (item but no AE2_PATTERN_DATA), is corrupt, or is a usable pattern.
                        log?.Log("Craftable scan slot:" +
                            DescribePatternSlot(provider, slot.Index, pattern, reason));
                        continue;
                    }

                    log?.Log("Craftable scan slot:" +
                        DescribePatternSlot(provider, slot.Index, pattern, "indexed=" + outputId));

                    if (CraftableViews.ContainsKey(outputId))
                    {
                        duplicateCount++;
                        continue;
                    }

                    CraftableViews.Add(outputId, new ItemVariantView
                    {
                        Id = outputId,
                        StateKey = string.Empty,
                        Sample = ProbeSnapshot(outputId),
                        Count = 0,
                    });
                    indexedCount++;
                    indexedIds += (indexedIds.Length > 0 ? "," : string.Empty) + outputId;
                }

                log?.Log("Craftable scan: provider#" + ProviderIdForLog(provider) +
                    " pattern slots=" + providerPatterns.ToString(CultureInfo.InvariantCulture));
            }

            log?.Log("Craftable scan: patterns=" + patternCount.ToString(CultureInfo.InvariantCulture) +
                ", indexed=" + indexedCount.ToString(CultureInfo.InvariantCulture) +
                " [" + indexedIds + "], duplicates=" + duplicateCount.ToString(CultureInfo.InvariantCulture) +
                ", skipped=" + skippedCount.ToString(CultureInfo.InvariantCulture) + skipReasons);
        }

        private static string ProviderIdForLog(GameItem provider)
        {
            try
            {
                return provider != null ? provider.uniqueId.ToString(CultureInfo.InvariantCulture) : "?";
            }
            catch (Exception)
            {
                return "?";
            }
        }

        /// <summary>
        /// Detailed per-slot diagnostic for the craftable scan. Distinguishes:
        /// hasItem=0 -> empty slot
        /// hasItem=1 hasTag=0 -> blank pattern item (no AE2_PATTERN_DATA at all)
        /// hasTag=1 enabled=0 -> payload tag exists but is disabled
        /// read=corrupt / ok -> codec result, plus kind/primary
        /// This proves whether the user placed blank patterns or an encoded payload was lost before
        /// the scan (e.g. by a drag copy). The same information is logged again at slot insertion.
        /// </summary>
        private static string DescribePatternSlot(GameItem provider, int slotIndex, GameItem pattern,
            string result)
        {
            string identifier = "null";
            int uniqueId = 0;
            bool hasTag = false;
            bool enabled = false;
            int rawLength = 0;

            if (pattern != null)
            {
                try
                {
                    identifier = pattern.identifier ?? "?";
                }
                catch (Exception)
                {
                    identifier = "?";
                }

                try
                {
                    uniqueId = pattern.uniqueId;
                }
                catch (Exception)
                {
                    uniqueId = 0;
                }

                try
                {
                    if (pattern.state != null && pattern.state.dict != null &&
                        pattern.state.dict.TryGetValue(Ae2.AE2_PATTERN_DATA, out TagState tag) &&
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
                    // Diagnostics only: a damaged tag reads as absent here.
                }
            }

            string readState;
            string kind = "-";
            string primary = "-";
            try
            {
                PatternReadResult read = PatternDataCodec.Read(pattern);
                if (pattern == null)
                {
                    readState = "missing";
                }
                else if (read == null || read.IsCorrupt)
                {
                    readState = "corrupt";
                }
                else if (!read.HasData || read.Data == null)
                {
                    readState = "no_data";
                }
                else
                {
                    readState = "ok";
                    kind = read.Data.kind ?? "-";
                    int p = PatternDataCodec.PrimaryIndex(read.Data);
                    if (read.Data.outputs != null && p >= 0 && p < read.Data.outputs.Count &&
                        read.Data.outputs[p] != null && !string.IsNullOrEmpty(read.Data.outputs[p].id))
                    {
                        primary = read.Data.outputs[p].id;
                    }
                }
            }
            catch (Exception)
            {
                readState = "error";
            }

            return " provider#" + ProviderIdForLog(provider) + "/slot" +
                slotIndex.ToString(CultureInfo.InvariantCulture) +
                " item='" + identifier + "' uid=" + uniqueId.ToString(CultureInfo.InvariantCulture) +
                " hasItem=" + (pattern != null ? "1" : "0") +
                " hasTag=" + (hasTag ? "1" : "0") +
                " enabled=" + (enabled ? "1" : "0") +
                " rawLen=" + rawLength.ToString(CultureInfo.InvariantCulture) +
                " read=" + readState + " kind=" + kind + " primary=" + primary + " " + result;
        }

        /// <summary>
        /// Primary item output of a usable pattern. Returns false with a stable ASCII reason code when
        /// the pattern cannot contribute to 可合成. accepts BOTH crafting and processing
        /// patterns: crafting outputs are submitted as CPU jobs, processing outputs are dispatched
        /// to the provider slot that owns the pattern and its machine. Mirrors
        /// ProviderLogic.TryBuildOutputs: the declared primary wins,
        /// otherwise the first item line.
        /// </summary>
        private static bool TryPrimaryOutputId(GameItem pattern, out string outputId, out string reason)
        {
            outputId = null;
            reason = null;
            if (pattern == null)
            {
                reason = "empty"; // no item in the slot at all
                return false;
            }

            PatternReadResult read = PatternDataCodec.Read(pattern);
            if (read == null)
            {
                reason = "blank";
                return false;
            }

            if (read.IsCorrupt)
            {
                reason = "corrupt";
                return false;
            }

            if (!read.HasData || read.Data == null)
            {
                reason = "blank";
                return false;
            }

            PatternData data = read.Data;
            if (!PatternDataCodec.IsKnownKind(data.kind))
            {
                reason = "unknown_kind";
                return false;
            }

            if (data.outputs == null || data.outputs.Count == 0)
            {
                reason = "no_item_output";
                return false;
            }

            if (!PatternDataCodec.Validate(data, out string validateReason))
            {
                reason = "invalid(" + (validateReason ?? "?") + ")";
                return false;
            }

            int primary = PatternDataCodec.PrimaryIndex(data);
            string fallback = null;
            bool anyItemLine = false;
            for (int i = 0; i < data.outputs.Count; i++)
            {
                StackSpec spec = data.outputs[i];
                if (spec == null || string.IsNullOrEmpty(spec.id) ||
                    !string.IsNullOrEmpty(spec.fluid) || spec.n <= 0)
                {
                    continue;
                }

                anyItemLine = true;
                if (i == primary)
                {
                    outputId = spec.id;
                    return true;
                }

                if (fallback == null)
                {
                    fallback = spec.id;
                }
            }

            if (fallback != null)
            {
                outputId = fallback;
                return true;
            }

            reason = anyItemLine ? "no_primary" : "no_item_output";
            return false;
        }

        /// <summary>Definition snapshot for a craftable output (name/icon). Probes are destroyed.</summary>
        private static ItemSnapshot ProbeSnapshot(string identifier)
        {
            if (string.IsNullOrEmpty(identifier))
            {
                return null;
            }

            if (SnapshotCache.TryGetValue(identifier, out ItemSnapshot cached))
            {
                return cached;
            }

            ItemSnapshot snapshot = null;
            GameItem probe = null;
            try
            {
                // factory product only (no uniqueId/ownership).
                Func<GameItem> factory = DirectoryMaster.GetFactory<GameItem>(identifier);
                if (factory != null)
                {
                    probe = factory();
                }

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
                        probe.Destroy(); // 199487 / 202358; standalone factory product, no inventory
                    }
                    catch (Exception)
                    {
                        // Destroying a probe that the factory already cleaned up is harmless.
                    }
                }
            }

            SnapshotCache[identifier] = snapshot;
            return snapshot;
        }

        private static int CompareEntries(TerminalEntry left, TerminalEntry right)
        {
            int primary;
            switch (sort)
            {
                case StorageSort.Mod:
                    primary = string.Compare(ModNameOf(left), ModNameOf(right),
                        StringComparison.OrdinalIgnoreCase);
                    break;
                case StorageSort.Count:
                    // Item unitCount vs fluid mL on the same long axis .
                    primary = left.Count.CompareTo(right.Count);
                    break;
                default:
                    primary = CompareEntryName(left, right);
                    break;
            }

            // 正序/倒序 reverses the primary key only.
            if (descending)
            {
                primary = -primary;
            }

            if (primary != 0)
            {
                return primary;
            }

            // Name is always the stable tie-break, ascending, then identifier and state key.
            int byName = CompareEntryName(left, right);
            if (byName != 0)
            {
                return byName;
            }

            int byId = string.CompareOrdinal(left.Id ?? string.Empty, right.Id ?? string.Empty);
            if (byId != 0)
            {
                return byId;
            }

            return string.CompareOrdinal(left.StateKey ?? string.Empty, right.StateKey ?? string.Empty);
        }

        private static int CompareEntryName(TerminalEntry left, TerminalEntry right)
        {
            return string.Compare(DisplayName(left), DisplayName(right), StringComparison.OrdinalIgnoreCase);
        }

        internal static string DisplayName(TerminalEntry entry)
        {
            if (entry == null)
            {
                return string.Empty;
            }

            return entry.IsFluid ? FluidName(entry.Fluid) : DisplayName(entry.Item);
        }

        private static string FluidName(FluidVariantView fluid)
        {
            if (fluid == null)
            {
                return string.Empty;
            }

            return string.IsNullOrEmpty(fluid.DisplayName) ? fluid.LiquidId ?? string.Empty : fluid.DisplayName;
        }

        private static string ModNameOf(TerminalEntry entry)
        {
            // Liquids are base-game data; only item identifiers can resolve a mod name.
            return entry != null && !entry.IsFluid ? ModName(entry.Id) : string.Empty;
        }

        private static string DisplayName(ItemVariantView variant)
        {
            if (variant != null && variant.Sample != null && !string.IsNullOrEmpty(variant.Sample.name))
            {
                return variant.Sample.name;
            }

            return variant != null ? variant.Id ?? string.Empty : string.Empty;
        }

        private static string ModName(string identifier)
        {
            if (string.IsNullOrEmpty(identifier))
            {
                return string.Empty;
            }

            if (ModNameCache.TryGetValue(identifier, out string cached))
            {
                return cached;
            }

            string result = string.Empty;
            GameItem probe = null;
            try
            {
                // invoke the directory factory directly so the probe never gets a
                // uniqueId or ownership state (unlike DirectoryMaster.Item, 8472).
                Func<GameItem> factory = DirectoryMaster.GetFactory<GameItem>(identifier);
                if (factory != null)
                {
                    probe = factory();
                }

                // null/empty means the item is from the base game.
                string name = ModSourceHelper.GetItemModName(probe);
                result = name ?? string.Empty;
            }
            catch (Exception)
            {
                result = string.Empty;
            }
            finally
            {
                if (probe != null)
                {
                    try
                    {
                        probe.Destroy(); // 199487 / 202358; standalone factory product, no inventory.
                    }
                    catch (Exception)
                    {
                        // Nothing to clean up if the factory item was already invalid.
                    }
                }
            }

            ModNameCache[identifier] = result;
            return result;
        }

        // search / control callbacks

        private static void OnSearchChanged(string value)
        {
            searchText = value ?? string.Empty;
            PopulateGrid();
        }

        private static void OnSearchTyping(string value)
        {
            searchText = value ?? string.Empty;
            PopulateGrid();
        }

        private static void OnCycleSort()
        {
            sort = (StorageSort)(((int)sort + 1) % 3);
            TerminalSettings.Sort = (int)sort;
            UpdateControlStates();
            PopulateGrid();
        }

        private static void OnCycleSource()
        {
            source = (ViewSource)(((int)source + 1) % 3);
            UpdateControlStates();
            PopulateGrid();
        }

        private static void OnCycleType()
        {
            filter = (StorageFilter)(((int)filter + 1) % 3);
            TerminalSettings.Filter = (int)filter;
            UpdateControlStates();
            PopulateGrid();
        }

        private static void OnToggleOrder()
        {
            descending = !descending;
            TerminalSettings.Order = descending ? 1 : 0;
            UpdateControlStates();
            PopulateGrid();
        }

        private static void OnCycleLength()
        {
            length = (TerminalLength)(((int)length + 1) % 5);
            TerminalSettings.Length = (int)length;
            ApplyLength();
        }

        private static void ApplyLength()
        {
            int rows = RowsFor(length);
            if (window != null)
            {
                window.SetSize(WindowWidth, HeightFor(rows));
                CustomUIBuilder.RebuildLayout(window.Rect);
                ClampWindowToScreen(window);
            }

            SetScrollHeight(scrollRect, GridHeight(rows));
            UpdateControlStates();
            PopulateGrid();
            if (dropZone != null)
            {
                dropZone.Resize(rows);
            }

            AttachDropZone();
        }

        private static void UpdateControlStates()
        {
            SetButtonText("terminal_sort", SortLabel());
            SetButtonText("terminal_source", SourceLabel());
            SetButtonText("terminal_type", TypeLabel());
            SetButtonText("terminal_order", OrderLabel());
            SetButtonText("terminal_length", LengthLabel());
        }

        private static void SetButtonText(string id, string text)
        {
            window?.Get(id)?.SetText(text);
        }

        private static string SortLabel()
        {
            switch (sort)
            {
                case StorageSort.Mod:
                    return L(Ae2.UI_SORT_MOD_KEY);
                case StorageSort.Count:
                    return L(Ae2.UI_SORT_COUNT_KEY);
                default:
                    return L(Ae2.UI_SORT_NAME_KEY);
            }
        }

        private static string SourceLabel()
        {
            switch (source)
            {
                case ViewSource.Craftable:
                    return L(Ae2.UI_SOURCE_CRAFTABLE_KEY);
                case ViewSource.All:
                    return L(Ae2.UI_FILTER_ALL_KEY);
                default:
                    return L(Ae2.UI_SOURCE_STORED_KEY);
            }
        }

        private static string TypeLabel()
        {
            switch (filter)
            {
                case StorageFilter.Items:
                    return L(Ae2.UI_FILTER_ITEMS_KEY);
                case StorageFilter.Fluids:
                    return L(Ae2.UI_FILTER_FLUIDS_KEY);
                default:
                    return L(Ae2.UI_FILTER_ALL_KEY);
            }
        }

        private static string OrderLabel()
        {
            return descending ? L(Ae2.UI_ORDER_DESC_KEY) : L(Ae2.UI_ORDER_ASC_KEY);
        }

        private static string LengthLabel()
        {
            switch (length)
            {
                case TerminalLength.Shortest:
                    return L(Ae2.UI_LENGTH_SHORTEST_KEY);
                case TerminalLength.Short:
                    return L(Ae2.UI_LENGTH_SHORT_KEY);
                case TerminalLength.Long:
                    return L(Ae2.UI_LENGTH_LONG_KEY);
                case TerminalLength.Longest:
                    return L(Ae2.UI_LENGTH_LONGEST_KEY);
                default:
                    return L(Ae2.UI_LENGTH_MEDIUM_KEY);
            }
        }

        // drop zone

        private static void EnsureDropZone(int rows)
        {
            if (dropZone != null)
            {
                dropZone.Resize(rows);
                return;
            }

            if (RenderHandler.current == null)
            {
                return;
            }

            GameObject host = new GameObject("AE2 Terminal Drop Zone", typeof(RectTransform));
            TerminalDropZone zone = host.AddComponent<TerminalDropZone>();
            if (!zone.Initialize(Columns, rows))
            {
                UnityEngine.Object.Destroy(host);
                return;
            }

            dropZone = zone;
        }

        private static void AttachDropZone()
        {
            if (dropZone == null || window == null || !window.IsAlive || !window.IsVisible ||
                gridHost == null || scrollRect == null || RenderHandler.current == null)
            {
                // A deferred attach can arrive after the window closed/rebuilt; never touch the grid
                // in that state (its item elements may already be destroyed).
                return;
            }

            // Generation guard around the WHOLE attach (not only the deferred call): any close/reset
            // while this runs cancels the remaining steps instead of touching a torn-down window.
            int generation = dropZoneGeneration;

            try
            {
                AttachDropZoneCore(generation);
            }
            catch (Exception ex)
            {
                // AttachToHost already guards itself; this second guard keeps a coroutine caller from
                // ever seeing a teardown race as an unhandled NullReferenceException.
                CellStore.Log?.Warning("Terminal drop zone position failed (" + ex.GetType().Name + ")");
            }
        }

        private static void AttachDropZoneCore(int generation)
        {
            if (generation != dropZoneGeneration)
            {
                return;
            }

            RectTransform windowRect = window.Rect;
            RectTransform contentRoot = window.ContentRoot;
            if (windowRect == null && contentRoot == null)
            {
                return;
            }

            RectTransform viewport = scrollRect.viewport;
            RectTransform scrollRoot = scrollRect.transform as RectTransform;
            RectTransform parent;
            RectTransform target;

            // Prefer the viewport, but only if it really belongs to this window and is the content's
            // ancestor. Some prefabs share a full-canvas/outer viewport reference; trusting it blindly
            // puts the drop host off-window.
            bool viewportOwnsContent = viewport != null &&
                (scrollRect.content == null || scrollRect.content == viewport ||
                 scrollRect.content.IsChildOf(viewport));
            if (viewportOwnsContent && IsInsideWindow(viewport, windowRect, contentRoot))
            {
                parent = viewport;
                target = viewport;
            }
            else if (IsInsideWindow(scrollRoot, windowRect, contentRoot))
            {
                parent = scrollRoot;
                target = scrollRoot;
            }
            else if (contentRoot != null)
            {
                parent = contentRoot;
                target = gridHost;
            }
            else
            {
                parent = windowRect;
                target = gridHost;
            }

            if (parent == null)
            {
                return;
            }

            int rows = RowsFor(length);
            float pitch = CellSize + GridSpacing;
            float widthUnits = Columns * pitch;
            float heightUnits = rows * pitch;

            dropZone.gameObject.SetActive(true);
            if (generation != dropZoneGeneration)
            {
                return;
            }

            dropZone.AttachToHost(parent, pitch, widthUnits, heightUnits);
            if (generation != dropZoneGeneration)
            {
                return;
            }

            Vector3 topLeft;
            if (!TryTopLeft(target, out topLeft) &&
                !TryTopLeft(gridHost, out topLeft) &&
                !TryTopLeft(parent, out topLeft))
            {
                return;
            }

            RectTransform host = dropZone.Rect;
            if (host == null)
            {
                return;
            }

            // Explicit top-left position (pivot is top-left), then keep the whole target inside the
            // window content so it can never land on another console/canvas.
            host.position = topLeft;
            RectTransform clampRect = contentRoot != null ? contentRoot : windowRect;
            ClampRectInside(host, clampRect);
        }

        private static bool IsInsideWindow(RectTransform rect, RectTransform windowRect,
            RectTransform contentRoot)
        {
            if (rect == null)
            {
                return false;
            }

            if (windowRect != null && (rect == windowRect || rect.IsChildOf(windowRect)))
            {
                return true;
            }

            return contentRoot != null && (rect == contentRoot || rect.IsChildOf(contentRoot));
        }

        private static bool TryTopLeft(RectTransform rect, out Vector3 topLeft)
        {
            topLeft = default(Vector3);
            if (rect == null)
            {
                return false;
            }

            Vector3[] corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            topLeft = corners[1]; // GetWorldCorners: BL, TL, TR, BR
            return true;
        }

        private static void ClampRectInside(RectTransform rect, RectTransform clampTo)
        {
            if (rect == null || clampTo == null)
            {
                return;
            }

            Vector3[] corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            float minX = float.MaxValue;
            float maxX = float.MinValue;
            float minY = float.MaxValue;
            float maxY = float.MinValue;
            for (int i = 0; i < corners.Length; i++)
            {
                minX = Mathf.Min(minX, corners[i].x);
                maxX = Mathf.Max(maxX, corners[i].x);
                minY = Mathf.Min(minY, corners[i].y);
                maxY = Mathf.Max(maxY, corners[i].y);
            }

            Vector3[] bounds = new Vector3[4];
            clampTo.GetWorldCorners(bounds);
            float boundMinX = float.MaxValue;
            float boundMaxX = float.MinValue;
            float boundMinY = float.MaxValue;
            float boundMaxY = float.MinValue;
            for (int i = 0; i < bounds.Length; i++)
            {
                boundMinX = Mathf.Min(boundMinX, bounds[i].x);
                boundMaxX = Mathf.Max(boundMaxX, bounds[i].x);
                boundMinY = Mathf.Min(boundMinY, bounds[i].y);
                boundMaxY = Mathf.Max(boundMaxY, bounds[i].y);
            }

            float dx = 0f;
            float dy = 0f;
            if (maxX > boundMaxX)
            {
                dx = boundMaxX - maxX;
            }

            if (minX + dx < boundMinX)
            {
                dx += boundMinX - (minX + dx);
            }

            if (maxY > boundMaxY)
            {
                dy = boundMaxY - maxY;
            }

            if (minY + dy < boundMinY)
            {
                dy += boundMinY - (minY + dy);
            }

            if (dx != 0f || dy != 0f)
            {
                rect.position += new Vector3(dx, dy, 0f);
            }
        }

        private static void DetachDropZone()
        {
            if (dropZone == null)
            {
                return;
            }

            RectTransform host = dropZone.Rect;
            if (host != null)
            {
                if (RenderHandler.current != null && RenderHandler.current.tempRoot != null)
                {
                    host.SetParent(RenderHandler.current.tempRoot.rectTransform, false);
                }
                else
                {
                    host.SetParent(null, false);
                }

                host.gameObject.SetActive(false);
            }
        }

        private static void DestroyDropZone()
        {
            TerminalDropZone zone = dropZone;
            dropZone = null;
            if (zone == null)
            {
                return;
            }

            zone.Flush();
            UnityEngine.Object.Destroy(zone.gameObject);
        }

        /// <summary>
        /// Inserts one dropped item into the network and consumes exactly the inserted amount. The
        /// remainder stays in the drop grid (GraphUtils.TryDestroyAll destroys a fully consumed stack
        /// and SetAmount's a partial one, 192753-192780). Called from TerminalDropZone's
        /// onSlotAddItemEndFunc.
        /// </summary>
        internal static bool TryStoreItem(GameItem item)
        {
            return TryStoreItem(item, false);
        }

        internal static bool TryStoreItem(GameItem item, bool asFluid)
        {
            return TryStoreItem(item, asFluid, null);
        }

        /// <summary>
        /// Drop entry point. <paramref name="asFluid"/> is the Shift state captured by the drop zone at
        /// drop time: Shift + a liquid container stores its liquid instead of the bottle item. Without
        /// Shift the container is stored as an ordinary item (D-07), so nothing existing changes.
        /// <paramref name="networkOverride"/> is a self-test seam: a synthetic network is inserted into
        /// directly and never schedules the live terminal's debounced refresh.
        /// </summary>
        internal static bool TryStoreItem(GameItem item, bool asFluid, NetworkStorage networkOverride)
        {
            if (item == null || SaveManager.IsDecoding)
            {
                return false;
            }

            if (asFluid && FluidTransfer.IsLiquidContainer(item))
            {
                return StoreFluidFromContainer(item, fromDropGrid: true);
            }

            if (!SnapshotCodec.IsStorable(item, out _))
            {
                return false;
            }

            int amount = item.unitCount;
            if (amount <= 0)
            {
                return false;
            }

            ItemSnapshot snapshot = SnapshotCodec.Capture(item);
            if (snapshot == null)
            {
                return false;
            }

            NetworkStorage network = networkOverride != null ? networkOverride : NetworkStorage.Current;
            bool liveNetwork = ReferenceEquals(network, NetworkStorage.Current);
            long startTicks = Stopwatch.GetTimestamp();

            // No Invalidate/Rebuild here: TryInsertItem already ensures the network is built, and
            // inserting only mutates the current view. Rebuilding per item is what made a single-item
            // drag cost a full save scan + grid repaint per unit.
            if (!network.TryInsertItem(snapshot, amount, out int inserted) || inserted <= 0)
            {
                // The game-side predicate should already have refused this drop. Safety net: never
                // leave the stack silently hidden in the transparent drop grid.
                CellStore.Log?.Warning(L(Ae2.UI_DROP_NO_SPACE_KEY));
                ReturnToBackpack(item);
                return false;
            }

            long workTicks = Stopwatch.GetTimestamp() - startTicks;

            if (inserted < amount)
            {
                CellStore.Log?.Warning(L(Ae2.UI_DROP_PARTIAL_KEY, inserted, amount));
            }

            if (VerboseStoreLogging)
            {
                CellStore.Log?.Log("Terminal store item: offered=" +
                    amount.ToString(CultureInfo.InvariantCulture) + ", stored=" +
                    inserted.ToString(CultureInfo.InvariantCulture) + ", retained=" +
                    Math.Max(0, amount - inserted).ToString(CultureInfo.InvariantCulture) +
                    " x '" + SafeIdentifier(item) + "'");
            }

            int residual = GraphUtils.TryDestroyAll(new List<GameItem> { item }, inserted);
            if (residual != 0)
            {
                CellStore.Log?.Error("Terminal drop zone: consumed " +
                    (inserted - residual).ToString(CultureInfo.InvariantCulture) + " of " +
                    inserted.ToString(CultureInfo.InvariantCulture) + " inserted units");
            }

            if (liveNetwork)
            {
                NoteStoreBurst(inserted, workTicks);
            }

            return true;
        }

        /// <summary>
        /// Accumulates one successful store into the current burst and guarantees exactly one
        /// trailing-debounced refresh. If more items arrive during the delay the callback re-arms
        /// itself instead of refreshing mid-drag, so a 128-item drag produces one rebuild + repaint.
        /// </summary>
        private static void NoteStoreBurst(int units, long workTicks)
        {
            if (storeBurstItems == 0)
            {
                storeBurstStartTicks = Stopwatch.GetTimestamp();
            }

            storeBurstItems++;
            storeBurstUnits += units;
            storeBurstWorkTicks += workTicks;
            storeBurstRevision++;
            if (storeBurstScheduled)
            {
                return;
            }

            ScheduleStoreBurst();
        }

        private static void ScheduleStoreBurst()
        {
            storeBurstScheduled = true;
            int revision = storeBurstRevision;
            try
            {
                ModHelper.Delay(Ae2.MOD_ID, StoreBurstDelayMs / 1000f,
                    () => FlushStoreBurst(revision));
            }
            catch (Exception)
            {
                // Mod stop/scene teardown rejects new coroutines; the next open rebuilds anyway.
                storeBurstScheduled = false;
            }
        }

        private static void FlushStoreBurst(int scheduledRevision)
        {
            if (scheduledRevision != storeBurstRevision)
            {
                // Items are still arriving: debounce one more window (trailing edge).
                ScheduleStoreBurst();
                return;
            }

            storeBurstScheduled = false;
            int items = storeBurstItems;
            int units = storeBurstUnits;
            long workTicks = storeBurstWorkTicks;
            long spanTicks = storeBurstStartTicks != 0
                ? Stopwatch.GetTimestamp() - storeBurstStartTicks
                : 0L;
            storeBurstItems = 0;
            storeBurstUnits = 0;
            storeBurstWorkTicks = 0;
            storeBurstStartTicks = 0;
            if (items <= 0)
            {
                return;
            }

            double workMs = workTicks * 1000.0 / Stopwatch.Frequency;
            double spanMs = spanTicks * 1000.0 / Stopwatch.Frequency;
            CellStore.Log?.Log("Terminal store burst: items=" +
                items.ToString(CultureInfo.InvariantCulture) + ", units=" +
                units.ToString(CultureInfo.InvariantCulture) + ", totalMs=" +
                workMs.ToString("F2", CultureInfo.InvariantCulture) + " (store path), spanMs=" +
                spanMs.ToString("F2", CultureInfo.InvariantCulture));

            // ONE rebuild + repaint for the whole burst.
            RefreshAfterDrop();
        }

        /// <summary>Self-test seam: drop burst counters without waiting for the coroutine.</summary>
        internal static void ResetStoreBurstForTest()
        {
            storeBurstRevision++;
            storeBurstScheduled = false;
            storeBurstItems = 0;
            storeBurstUnits = 0;
            storeBurstWorkTicks = 0;
            storeBurstStartTicks = 0;
        }

        /// <summary>Self-test seam: flush the pending burst synchronously (invokes the live refresh).</summary>
        internal static void FlushStoreBurstForTest()
        {
            FlushStoreBurst(storeBurstRevision);
        }

        /// <summary>
        /// Safety net for a drop the network could not take: return the whole stack to the player's
        /// backpack. If even that fails, the item stays in the (non-destructive) drop grid and a
        /// visible warning is logged.
        /// </summary>
        private static void ReturnToBackpack(GameItem item)
        {
            if (item == null)
            {
                return;
            }

            try
            {
                EmporiumEntry entry = EmporiumEntry.Instance;
                if (entry != null && entry.invElement != null)
                {
                    GameInventory before = item.parentInventory;
                    int unplaced = GraphUtils.TryAcceptAll(entry.invElement, item);
                    if (!ReferenceEquals(item.parentInventory, before))
                    {
                        // The game removed the item from the (4.25x scaled) drop grid with
                        // TreeNodeRender.ResetParent(worldPositionStays: true), which baked the grid
                        // scale into handler.localScale. Normalize now that it is back in the
                        // backpack, otherwise the item renders 4.25x too big there (201590-201604,
                        // 211782-211790, 214319).
                        RecordItemTransformReset(item, "return");
                    }

                    if (unplaced <= 0 || item.parentInventory == entry.invElement)
                    {
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Terminal drop zone return-to-backpack failed (" +
                    ex.GetType().Name + ")");
            }

            CellStore.Log?.Warning(L(Ae2.UI_DROP_HELD_KEY, SafeIdentifier(item)));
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

        /// <summary>
        /// Normalizes an item's render transform after OUR code moved it out of the terminal drop
        /// grid (or placed an extracted item) and records a BEFORE / reset / AFTER scale chain for
        /// the F9 probe. The drop grid is scaled to cellPitch/16 (68/16 = 4.25); the game's
        /// Expel -> TreeNodeRender.ResetParent uses SetParent(tempRoot, worldPositionStays: true)
        /// (214319, 211782-211790) and therefore bakes that factor into the item's handler.localScale.
        /// Idempotent: a second call on a normalized item changes nothing.
        /// </summary>
        internal static void RecordItemTransformReset(GameItem item, string context)
        {
            if (item == null)
            {
                return;
            }

            try
            {
                GameItemElement element = item as GameItemElement;
                if (element != null && element.IsDestroyed()) // 202384: being consumed, nodes go away
                {
                    return;
                }

                string before = ItemPresentation.DescribeScaleChain(item);
                string reset = ItemPresentation.ResetTransform(item);
                string after = ItemPresentation.DescribeScaleChain(item);
                string entry = context + " before[" + before + "] reset[" + reset +
                    "] after[" + after + "]";

                // Keep a short history: the exit callback logs the BAKED scale chain, the later
                // return/place call logs the already-normalized one. Both are useful in the probe.
                if (string.IsNullOrEmpty(lastItemTransform) || lastItemTransform == "none")
                {
                    lastItemTransform = entry;
                }
                else
                {
                    lastItemTransform = lastItemTransform + " || " + entry;
                }

                const int maxLength = 1600;
                if (lastItemTransform.Length > maxLength)
                {
                    lastItemTransform = lastItemTransform.Substring(
                        lastItemTransform.Length - maxLength);
                }

                CellStore.Log?.Log("Item transform reset (" + context + "): " + entry);
            }
            catch (Exception ex)
            {
                lastItemTransform = context + " error(" + ex.GetType().Name + ")";
            }
        }

        internal static void RefreshAfterDrop()
        {
            NetworkStorage.Current.Invalidate();
            NetworkStorage.Current.Rebuild();
            PopulateGrid();
            if (dropZone != null)
            {
                dropZone.SuppressNonInventoryRaycasts();
            }
        }

        /// <summary>True while the terminal window exists and its root is alive.</summary>
        internal static bool IsOpen => window != null && window.IsAlive;

        /// <summary>
        /// True only while the terminal is open/alive AND the pointer is inside the window rect.
        /// Used by the identity/time-scoped Harmony guards for ItemSelectHandler: right-clicking a
        /// terminal cell must not un-equip the player's liquid container (218062-218070 / 218051-218060).
        /// The camera/null choice matches ClampWindowToScreen (ScreenSpaceOverlay uses null).
        /// </summary>
        internal static bool IsPointerOverWindow()
        {
            try
            {
                if (window == null || !window.IsAlive || !window.IsVisible)
                {
                    return false;
                }

                RectTransform rect = window.Rect;
                if (rect == null)
                {
                    return false;
                }

                Canvas canvas = rect.GetComponentInParent<Canvas>();
                Camera camera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay
                    ? canvas.worldCamera
                    : null;
                return RectTransformUtility.RectangleContainsScreenPoint(rect, Input.mousePosition,
                    camera);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Event-driven refresh used by Drive cell/drive callbacks. Cheap when closed; when open it
        /// performs exactly one network rebuild + grid repopulate (no polling).
        /// </summary>
        internal static void RefreshIfOpen()
        {
            if (window == null || !window.IsAlive)
            {
                return;
            }

            if (SaveManager.IsDecoding)
            {
                NetworkStorage.Current.Invalidate();
                return;
            }

            NetworkStorage.Current.Invalidate();
            NetworkStorage.Current.Rebuild();
            PopulateGrid();
            if (dropZone != null)
            {
                dropZone.SuppressNonInventoryRaycasts();
            }
        }

        /// <summary>
        /// Called by the shared job/provider ticker after it changed cell contents (job outputs,
        /// machine products). CellStore tag mutations bypass the inventory accept/remove hooks, so
        /// without this explicit rebuild the storage grid would show stale counts.
        /// </summary>
        internal static void RefreshAfterJobTick()
        {
            RefreshIfOpen();
            RefreshJobsIfChanged();
        }

        /// <summary>Diagnostics for the F9 "Debug Drop Probe" command.</summary>
        internal static string DebugDropZoneState()
        {
            if (dropZone == null)
            {
                return "dropZone=null";
            }

            RectTransform windowRect = window != null ? window.Rect : null;
            RectTransform viewport = scrollRect != null ? scrollRect.viewport : null;
            RectTransform host = dropZone.Rect;
            RectTransform pixel = dropZone.PixelHost != null && dropZone.PixelHost.handler != null
                ? dropZone.PixelHost.handler.rectTransform
                : null;
            RectTransform grid = dropZone.Grid != null && dropZone.Grid.handler != null
                ? dropZone.Grid.handler.rectTransform
                : null;
            RectTransform backdrop = dropZone.VisibleBackdrop;

            string gridSize = dropZone.Grid != null
                ? dropZone.Grid.widthPixels.ToString(CultureInfo.InvariantCulture) + "x" +
                  dropZone.Grid.heightPixels.ToString(CultureInfo.InvariantCulture)
                : "?";

            string handlerPixels = dropZone.HandlerColumns.ToString(CultureInfo.InvariantCulture) +
                "x" + dropZone.HandlerRows.ToString(CultureInfo.InvariantCulture) + " cells";

            string result = "dropZone viewport=" + ScreenBounds(viewport) +
                " host=" + ScreenBounds(host) +
                " pixelHost=" + ScreenBounds(pixel) +
                " grid=" + ScreenBounds(grid) +
                " backdrop=" + ScreenBounds(backdrop) +
                " window=" + ScreenBounds(windowRect) +
                " gridPixels=" + gridSize +
                " pixelLocal/lossyScale=" + ScaleText(pixel) +
                " hostLocal/lossyScale=" + ScaleText(host) +
                " gridShape=" + dropZone.GridColumns.ToString(CultureInfo.InvariantCulture) + "x" +
                dropZone.GridRows.ToString(CultureInfo.InvariantCulture) +
                " handlerGrid=" + dropZone.HandlerColumns.ToString(CultureInfo.InvariantCulture) + "x" +
                dropZone.HandlerRows.ToString(CultureInfo.InvariantCulture) +
                " handlerCells=" + handlerPixels +
                " visibleGrid=" + dropZone.Columns.ToString(CultureInfo.InvariantCulture) + "x" +
                dropZone.Rows.ToString(CultureInfo.InvariantCulture) +
                " " + dropZone.DebugTopLeftMapping() +
                " layer=paper";

            Vector2 hostMin;
            Vector2 hostMax;
            Vector2 windowMin;
            Vector2 windowMax;
            if (TryScreenBounds(host, out hostMin, out hostMax) &&
                TryScreenBounds(windowRect, out windowMin, out windowMax))
            {
                Vector2 center = (hostMin + hostMax) * 0.5f;
                bool inside = center.x >= windowMin.x && center.x <= windowMax.x &&
                    center.y >= windowMin.y && center.y <= windowMax.y;
                result += " hostInsideWindow=" + inside;
                if (!inside)
                {
                    result += "\nDROP ZONE OUTSIDE WINDOW: center=" +
                        center.x.ToString("0", CultureInfo.InvariantCulture) + "," +
                        center.y.ToString("0", CultureInfo.InvariantCulture) +
                        " window=" + windowMin.x.ToString("0", CultureInfo.InvariantCulture) + "," +
                        windowMin.y.ToString("0", CultureInfo.InvariantCulture) + ".." +
                        windowMax.x.ToString("0", CultureInfo.InvariantCulture) + "," +
                        windowMax.y.ToString("0", CultureInfo.InvariantCulture);
                }
            }

            Vector2 backdropMin;
            Vector2 backdropMax;
            if (TryScreenBounds(host, out hostMin, out hostMax) &&
                TryScreenBounds(backdrop, out backdropMin, out backdropMax))
            {
                const float tolerance = 4f;
                bool backdropInside = BoundsInside(backdropMin, backdropMax, hostMin, hostMax, tolerance);
                result += " backdropInsideHost=" + backdropInside;
                if (!backdropInside)
                {
                    result += "\nDROP ZONE GRID NOT ATTACHED: host=" + ScreenBounds(host) +
                        " backdrop=" + ScreenBounds(backdrop);
                }
            }
            else
            {
                result += " backdropInsideHost=False\nDROP ZONE GRID NOT ATTACHED: host=" +
                    ScreenBounds(host) + " backdrop=" + ScreenBounds(backdrop);
            }

            return result;
        }

        private static bool BoundsInside(Vector2 innerMin, Vector2 innerMax,
            Vector2 outerMin, Vector2 outerMax, float tolerance)
        {
            return innerMin.x >= outerMin.x - tolerance &&
                innerMin.y >= outerMin.y - tolerance &&
                innerMax.x <= outerMax.x + tolerance &&
                innerMax.y <= outerMax.y + tolerance;
        }

        private static string ScreenBounds(RectTransform rect)
        {
            Vector2 min;
            Vector2 max;
            if (!TryScreenBounds(rect, out min, out max))
            {
                return "null";
            }

            return min.x.ToString("0", CultureInfo.InvariantCulture) + "," +
                min.y.ToString("0", CultureInfo.InvariantCulture) + ".." +
                max.x.ToString("0", CultureInfo.InvariantCulture) + "," +
                max.y.ToString("0", CultureInfo.InvariantCulture);
        }

        private static bool TryScreenBounds(RectTransform rect, out Vector2 min, out Vector2 max)
        {
            min = default(Vector2);
            max = default(Vector2);
            if (rect == null)
            {
                return false;
            }

            Canvas canvas = rect.GetComponentInParent<Canvas>();
            Camera camera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay
                ? canvas.worldCamera
                : null;

            Vector3[] corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            min = new Vector2(float.MaxValue, float.MaxValue);
            max = new Vector2(float.MinValue, float.MinValue);
            for (int i = 0; i < corners.Length; i++)
            {
                Vector2 screen = RectTransformUtility.WorldToScreenPoint(camera, corners[i]);
                min = new Vector2(Mathf.Min(min.x, screen.x), Mathf.Min(min.y, screen.y));
                max = new Vector2(Mathf.Max(max.x, screen.x), Mathf.Max(max.y, screen.y));
            }

            return true;
        }

        /// <summary>Probe helper: "local/lossy" X scale of a rect, so the drop-grid factor is visible.</summary>
        private static string ScaleText(RectTransform rect)
        {
            if (rect == null)
            {
                return "null";
            }

            Vector3 local = rect.localScale;
            Vector3 world = rect.lossyScale;
            return local.x.ToString("0.###", CultureInfo.InvariantCulture) + "/" +
                world.x.ToString("0.###", CultureInfo.InvariantCulture);
        }

        /// <summary>Screen point at the center of the terminal's native drop grid.</summary>
        internal static bool TryGetDropZoneScreenPoint(out Vector2 screen)
        {
            screen = default(Vector2);
            if (dropZone == null || dropZone.Grid == null || dropZone.Grid.handler == null)
            {
                return false;
            }

            RectTransform rect = dropZone.VisibleBackdrop;
            if (rect == null)
            {
                rect = dropZone.Grid != null && dropZone.Grid.handler != null
                    ? dropZone.Grid.handler.rectTransform
                    : null;
            }

            if (rect == null)
            {
                return false;
            }

            Canvas canvas = rect.GetComponentInParent<Canvas>();
            Camera camera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay
                ? canvas.worldCamera
                : null;
            screen = RectTransformUtility.WorldToScreenPoint(camera,
                rect.TransformPoint(rect.rect.center));
            return true;
        }

        /// <summary>A screen point 100px outside the terminal window, for the drop-raycast leak check.</summary>
        internal static bool TryGetOutsideWindowPoint(out Vector2 point)
        {
            point = default(Vector2);
            if (window == null || !window.IsAlive || window.Rect == null)
            {
                return false;
            }

            Vector2 min;
            Vector2 max;
            if (!TryScreenBounds(window.Rect, out min, out max))
            {
                return false;
            }

            point = new Vector2(max.x + 100f, (min.y + max.y) * 0.5f);
            if (point.x > Screen.width - 2f)
            {
                point.x = Mathf.Max(2f, min.x - 100f);
            }

            return true;
        }

        internal static bool IsDropGrid(GameInventory inventory)
        {
            return inventory != null && dropZone != null && dropZone.Grid != null &&
                ReferenceEquals(inventory, dropZone.Grid);
        }

        /// <summary>Scrollbar diagnostics for the F9 "Debug Drop Probe" command.</summary>
        internal static string DebugScrollState()
        {
            if (scrollRect == null)
            {
                return "scrollRect=null";
            }

            float contentHeight = scrollRect.content != null ? scrollRect.content.rect.height : -1f;
            float viewportHeight = scrollRect.viewport != null ? scrollRect.viewport.rect.height : -1f;
            Scrollbar bar = scrollRect.verticalScrollbar;
            return "contentH=" + contentHeight.ToString("0.#", CultureInfo.InvariantCulture) +
                " viewportH=" + viewportHeight.ToString("0.#", CultureInfo.InvariantCulture) +
                " rows=" + visibleRowCount.ToString(CultureInfo.InvariantCulture) + "/" +
                contentRowCount.ToString(CultureInfo.InvariantCulture) +
                " barActive=" + (bar != null && bar.gameObject.activeSelf) +
                " vertical=" + scrollRect.vertical +
                " barVisibility=" + scrollRect.verticalScrollbarVisibility;
        }

        // sizing / clamping

        private static int RowsFor(TerminalLength option)
        {
            switch (option)
            {
                case TerminalLength.Shortest:
                    return 3;
                case TerminalLength.Short:
                    return 4;
                case TerminalLength.Long:
                    return 9;
                case TerminalLength.Longest:
                    return AutoRows();
                default:
                    return 6;
            }
        }

        private static int AutoRows()
        {
            float available = ScreenHeightUnits() - ScreenMargin - ChromeHeight;
            int rows = Mathf.FloorToInt(available / RowPitch);
            return Mathf.Clamp(rows, MinRows, MaxAutoRows); // , minimum 3
        }

        private static float GridHeight(int rows)
        {
            if (rows <= 0)
            {
                return 0f;
            }

            return rows * CellSize + (rows - 1) * GridSpacing;
        }

        private static float HeightFor(int rows)
        {
            float height = ChromeHeight + GridHeight(rows);
            float maximum = ScreenHeightUnits() - 40f;
            if (maximum < ChromeHeight)
            {
                return ChromeHeight;
            }

            return Mathf.Min(height, maximum);
        }

        /// <summary>Current CustomUI canvas scale (1920x1080-reference CanvasScaler).</summary>
        private static float CanvasScale()
        {
            if (window == null || window.Rect == null)
            {
                return 1f;
            }

            Canvas canvas = window.Rect.GetComponentInParent<Canvas>();
            return canvas != null && canvas.scaleFactor > 0.0001f ? canvas.scaleFactor : 1f;
        }

        internal static float ScreenHeightUnits()
        {
            return Screen.height / CanvasScale();
        }

        private static void UpdateScrollbarVisibility()
        {
            if (scrollRect == null || scrollRect.content == null)
            {
                return;
            }

            float viewportHeight = scrollRect.viewport != null
                ? scrollRect.viewport.rect.height
                : (scrollRect.transform as RectTransform).rect.height;
            float contentHeight = scrollRect.content.rect.height;
            // Row count is authoritative: the grid content can include prefab padding, and 0/9/2-row
            // content must not show the bar. The rect comparison is kept as a fallback/diagnostic.
            bool overflow = contentRowCount > 0 && visibleRowCount > 0
                ? contentRowCount > visibleRowCount
                : contentHeight > viewportHeight + 1f;

            if (trackedScrollbar == null)
            {
                trackedScrollbar = FindVerticalScrollbar();
            }

            if (overflow)
            {
                RestoreScrollVisuals();
                if (trackedScrollbar != null)
                {
                    trackedScrollbar.gameObject.SetActive(true);
                    // Reattach the reference so the ScrollRect can drive it again.
                    scrollRect.verticalScrollbar = trackedScrollbar;
                }

                scrollRect.vertical = true;
                return;
            }

            // Content fits: drop the ScrollRect's reference, disable scrolling, and force-hide every
            // bar/scroll-named visual under the scroll view. This is stronger than AutoHide and works
            // with prefabs whose bar is a plain Image or has a hidden reference.
            HideScrollVisuals();
            scrollRect.verticalScrollbar = null;
            scrollRect.vertical = false;

            if (contentHeight <= viewportHeight + 1f)
            {
                Vector2 position = scrollRect.content.anchoredPosition;
                scrollRect.content.anchoredPosition = new Vector2(position.x, 0f);
            }
        }

        private static Scrollbar FindVerticalScrollbar()
        {
            if (scrollRect == null)
            {
                return null;
            }

            Scrollbar direct = scrollRect.verticalScrollbar;
            if (direct != null)
            {
                return direct;
            }

            Scrollbar[] bars = scrollRect.GetComponentsInChildren<Scrollbar>(true);
            for (int i = 0; i < bars.Length; i++)
            {
                if (bars[i] != null &&
                    (bars[i].direction == Scrollbar.Direction.BottomToTop ||
                     bars[i].direction == Scrollbar.Direction.TopToBottom))
                {
                    return bars[i];
                }
            }

            return bars.Length > 0 ? bars[0] : null;
        }

        private static void HideScrollVisuals()
        {
            if (scrollRect == null)
            {
                return;
            }

            HiddenScrollVisuals.Clear();

            Transform viewport = scrollRect.viewport;
            Transform content = scrollRect.content;
            // Scope strictly to the STORAGE tab's own ScrollRect! Searching window.ContentRoot used
            // to match the 任务 tab's ScrollView GameObject (named "scroll" by CustomUIBuilder) and
            // call SetActive(false) on it every time PopulateGrid ran.
            Transform searchRoot = scrollRect.transform;
            Transform[] all = searchRoot.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                Transform transform = all[i];
                if (transform == null)
                {
                    continue;
                }

                GameObject go = transform.gameObject;
                if (go == scrollRect.gameObject ||
                    (viewport != null && go == viewport.gameObject) ||
                    (content != null && go == content.gameObject))
                {
                    continue;
                }

                // Defense-in-depth: never touch anything belonging to the 任务 tab.
                if ((jobsScroll != null && (go == jobsScroll.gameObject || transform.IsChildOf(jobsScroll.transform))) ||
                    (jobsPageRoot != null && (go == jobsPageRoot.gameObject || transform.IsChildOf(jobsPageRoot))))
                {
                    continue;
                }

                // Never hide an ancestor of the content (that would hide the item list itself).
                if (content != null && content.IsChildOf(transform))
                {
                    continue;
                }

                // Never hide the native drop inventory (it is behind the content by design).
                if (dropZone != null && go == dropZone.gameObject)
                {
                    continue;
                }

                // Never hide the tab bar (its name contains "bar" but it is navigation, not a scrollbar).
                if (go.name.IndexOf("tab", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continue;
                }

                bool isScrollbar = go.GetComponent<Scrollbar>() != null;
                string name = go.name;
                bool looksLikeScrollVisual = isScrollbar ||
                    name.IndexOf("scroll", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("bar", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!looksLikeScrollVisual || !go.activeSelf || HiddenScrollVisuals.Contains(go))
                {
                    continue;
                }

                go.SetActive(false);
                HiddenScrollVisuals.Add(go);
            }
        }

        private static void RestoreScrollVisuals()
        {
            for (int i = 0; i < HiddenScrollVisuals.Count; i++)
            {
                GameObject go = HiddenScrollVisuals[i];
                if (go != null)
                {
                    go.SetActive(true);
                }
            }

            HiddenScrollVisuals.Clear();
        }

        /// <summary>Raw scrollbar/child diagnostics for the F9 "Debug Drop Probe" command.</summary>
        internal static string DebugScrollVisuals()
        {
            if (scrollRect == null)
            {
                return "scrollRect=null";
            }

            StringBuilder text = new StringBuilder();
            text.Append("verticalScrollbar=");
            text.Append(scrollRect.verticalScrollbar != null
                ? scrollRect.verticalScrollbar.name
                : "null");
            text.Append(" tracked=");
            text.Append(trackedScrollbar != null ? trackedScrollbar.name : "null");

            Scrollbar[] bars = (window != null && window.ContentRoot != null
                    ? window.ContentRoot
                    : scrollRect.transform)
                .GetComponentsInChildren<Scrollbar>(true);
            text.Append(" scrollbars=");
            text.Append(bars.Length.ToString(CultureInfo.InvariantCulture));
            for (int i = 0; i < bars.Length; i++)
            {
                Scrollbar bar = bars[i];
                if (bar == null)
                {
                    continue;
                }

                text.Append("\n  scrollbar '");
                text.Append(bar.name);
                text.Append("' activeSelf=");
                text.Append(bar.gameObject.activeSelf);
                text.Append(" activeHierarchy=");
                text.Append(bar.gameObject.activeInHierarchy);
                text.Append(" isVerticalRef=");
                text.Append(bar == scrollRect.verticalScrollbar);
            }

            AppendChildren(text, scrollRect.transform, "root");
            if (scrollRect.viewport != null)
            {
                AppendChildren(text, scrollRect.viewport, "viewport");
            }

            return text.ToString();
        }

        private static void AppendChildren(StringBuilder text, Transform parent, string label)
        {
            if (parent == null)
            {
                return;
            }

            for (int i = 0; i < parent.childCount; i++)
            {
                Transform child = parent.GetChild(i);
                if (child == null)
                {
                    continue;
                }

                GameObject go = child.gameObject;
                Scrollbar bar = go.GetComponent<Scrollbar>();
                bool isVerticalRef = bar != null && bar == scrollRect.verticalScrollbar;
                text.Append("\n  ");
                text.Append(label);
                text.Append(" child '");
                text.Append(go.name);
                text.Append("' activeSelf=");
                text.Append(go.activeSelf);
                text.Append(" activeHierarchy=");
                text.Append(go.activeInHierarchy);
                text.Append(" scrollbar=");
                text.Append(bar != null);
                text.Append(" image=");
                text.Append(go.GetComponent<Image>() != null);
                text.Append(" isVerticalRef=");
                text.Append(isVerticalRef);
            }
        }

        /// <summary>Forces Unity layout so viewport/content heights are valid in the same frame.</summary>
        private static void ForceLayoutNow()
        {
            Canvas.ForceUpdateCanvases();
            if (scrollRect == null)
            {
                return;
            }

            CustomUIBuilder.RebuildLayout(scrollRect.transform as RectTransform);
            if (scrollRect.viewport != null)
            {
                CustomUIBuilder.RebuildLayout(scrollRect.viewport);
            }

            if (scrollRect.content != null)
            {
                CustomUIBuilder.RebuildLayout(scrollRect.content);
            }
        }

        private static void ScheduleScrollbarCheck()
        {
            try
            {
                // ModHelper.Delay runs the action on the next frame without a
                // per-frame Update. Capture the drop-zone generation so a close/reset between here and
                // the callback cancels it instead of touching a destroyed window/grid.
                int generation = dropZoneGeneration;
                ModHelper.Delay(Ae2.MOD_ID, 0f, () => DeferredScrollbarCheck(generation));
            }
            catch (Exception)
            {
                // A mod-stop teardown can reject new coroutines; the same-frame check already ran.
            }
        }

        private static void DeferredScrollbarCheck(int generation)
        {
            if (generation != dropZoneGeneration)
            {
                return; // window closed/reset after this check was scheduled
            }

            if (window == null || !window.IsAlive || !window.IsVisible || gridHost == null ||
                scrollRect == null || RenderHandler.current == null)
            {
                return;
            }

            ForceLayoutNow();
            UpdateScrollbarVisibility();
            // Layout is now final for this frame; re-apply the drop host's explicit geometry.
            AttachDropZone();
        }

        /// <summary>
        /// Keeps the whole window inside the screen after a resize: the top edge never goes above the
        /// screen, and horizontal overflow is shifted back in. Uses CustomUIWindow.SetPosition
        /// (150332) after CustomUIWindow.SetSize (150324); Rect is 150215.
        /// </summary>
        private static void ClampWindowToScreen(CustomUIWindow target)
        {
            if (target == null)
            {
                return;
            }

            RectTransform rect = target.Rect;
            if (rect == null)
            {
                return;
            }

            Canvas canvas = rect.GetComponentInParent<Canvas>();
            Camera camera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay
                ? canvas.worldCamera
                : null;

            Vector3[] corners = new Vector3[4];
            rect.GetWorldCorners(corners);

            float minX = float.MaxValue;
            float maxX = float.MinValue;
            float minY = float.MaxValue;
            float maxY = float.MinValue;
            for (int i = 0; i < corners.Length; i++)
            {
                Vector2 screen = RectTransformUtility.WorldToScreenPoint(camera, corners[i]);
                minX = Mathf.Min(minX, screen.x);
                maxX = Mathf.Max(maxX, screen.x);
                minY = Mathf.Min(minY, screen.y);
                maxY = Mathf.Max(maxY, screen.y);
            }

            const float margin = 8f;
            float dx = 0f;
            float dy = 0f;

            if (maxY > Screen.height - margin)
            {
                dy = (Screen.height - margin) - maxY;
            }

            if (minY + dy < margin)
            {
                dy += margin - (minY + dy);
            }

            if (maxX > Screen.width - margin)
            {
                dx = (Screen.width - margin) - maxX;
            }

            if (minX + dx < margin)
            {
                dx += margin - (minX + dx);
            }

            if (dx == 0f && dy == 0f)
            {
                return;
            }

            float scale = canvas != null && canvas.scaleFactor > 0.0001f
                ? canvas.scaleFactor
                : Mathf.Max(0.0001f, rect.lossyScale.x);
            target.SetPosition(rect.anchoredPosition + new Vector2(dx / scale, dy / scale));
        }

        // helpers

        /// <summary>
        /// Shift state read at drop time. The game consumes Shift itself while dragging (it halves the
        /// dragged stack, decompile 216128), but Input.GetKey remains reliable for the whole drag.
        /// </summary>
        internal static bool IsShiftHeld()
        {
            try
            {
                return Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Diagnostics for the F9 "Probe Fluid Gesture" command.</summary>
        internal static string DebugFluidGesture()
        {
            StringBuilder report = new StringBuilder();
            report.Append("terminalOpen=").Append(IsOpen);
            report.Append(" leftClicks=").Append(leftClickCellCount.ToString(CultureInfo.InvariantCulture));
            report.Append(" rightClicks=").Append(rightClickCellCount.ToString(CultureInfo.InvariantCulture));
            report.Append(" relayHits=").Append(rightClickRelayCount.ToString(CultureInfo.InvariantCulture));
            report.Append(" relaySuppressedByDrag=")
                .Append(rightClickSuppressedCount.ToString(CultureInfo.InvariantCulture));
            report.Append(" fluidGestures=").Append(fluidGestureCount.ToString(CultureInfo.InvariantCulture));
            report.Append(" lastLeftCell=").Append(lastLeftClickCell);
            report.Append(" lastRightCell=").Append(lastRightClickCell);
            report.Append(" lastFluidOutcome=").Append(lastFluidOutcome);

            ItemMouseDragHandler drag = ItemMouseDragHandler.current;
            report.Append(" dragging=").Append(drag != null && drag.IsDraggingItem);
            report.Append(" held=").Append(DescribeItem(drag != null ? drag.GetCurrentItem() : null));

            bool equippedFlag = false;
            GameItem equippedItem = null;
            try
            {
                ItemSelectHandler selector = ItemSelectHandler.current;
                equippedFlag = selector != null && selector.IsEquipped;
                equippedItem = equippedFlag ? selector.GetEquippedItem() : null;
            }
            catch (Exception)
            {
                equippedFlag = false;
                equippedItem = null;
            }

            report.Append(" equipped=").Append(equippedFlag).Append("(")
                .Append(DescribeItem(equippedItem)).Append(")");
            report.Append(" lastContainer=")
                .Append(string.IsNullOrEmpty(FluidTransfer.LastContainerDiagnostics)
                    ? "none"
                    : FluidTransfer.LastContainerDiagnostics);
            report.Append(" lastReturn=")
                .Append(string.IsNullOrEmpty(lastItemTransform) ? "none" : lastItemTransform);
            report.Append(" pendingFluid=")
                .Append(TerminalFluidPending.IsActive ? TerminalFluidPending.LiquidId : "none");
            // Factory-fresh jug baseline (never touched by the terminal), created and destroyed only
            // for this diagnostic. Compare its shapes/overlays with lastContainer.
            report.Append(' ').Append(FluidTransfer.DescribeFreshJug());

            try
            {
                NetworkStorage network = NetworkStorage.Current;
                report.Append(" networkFluid=")
                    .Append(network.FluidUsedUL.ToString(CultureInfo.InvariantCulture)).Append("/")
                    .Append(network.FluidCapacityUL.ToString(CultureInfo.InvariantCulture)).Append(" µL");
                report.Append(" fluidTypes=")
                    .Append(network.FluidTypeCount.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception ex)
            {
                report.Append(" networkFluid=? (")
                    .Append(ex.GetType().Name).Append(")");
            }

            IReadOnlyList<GameItem> backpack = FluidTransfer.BackpackItems();
            int containers = 0;
            int withContent = 0;
            int withFree = 0;
            StringBuilder identifiers = new StringBuilder();
            for (int i = 0; i < backpack.Count; i++)
            {
                GameItem item = backpack[i];
                if (!FluidTransfer.IsLiquidContainer(item))
                {
                    continue;
                }

                containers++;
                try
                {
                    if (WaterHelper.GetCurrentCapacityUL(item) > 0L)
                    {
                        withContent++;
                    }
                }
                catch (Exception)
                {
                    // Count falls through as "no content".
                }

                try
                {
                    if (WaterHelper.GetFreeCapacity(item) > 0)
                    {
                        withFree++;
                    }
                }
                catch (Exception)
                {
                    // Count falls through as "no free capacity".
                }

                if (identifiers.Length < 160)
                {
                    if (identifiers.Length > 0)
                    {
                        identifiers.Append('/');
                    }

                    identifiers.Append(SafeIdentifier(item));
                }
            }

            report.Append(" backpackContainers=").Append(containers.ToString(CultureInfo.InvariantCulture));
            report.Append(" withContent=").Append(withContent.ToString(CultureInfo.InvariantCulture));
            report.Append(" withFreeCapacity=").Append(withFree.ToString(CultureInfo.InvariantCulture));
            report.Append(" ids=").Append(identifiers.Length > 0 ? identifiers.ToString() : "none");
            return report.ToString();
        }

        private static string DescribeItem(GameItem item)
        {
            if (item == null)
            {
                return "null";
            }

            StringBuilder text = new StringBuilder();
            text.Append(SafeIdentifier(item));
            text.Append(" liquidContainer=").Append(FluidTransfer.IsLiquidContainer(item));

            try
            {
                text.Append(" volume=")
                    .Append(WaterHelper.GetCurrentCapacityUL(item).ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception)
            {
                text.Append(" volume=?");
            }

            try
            {
                if (item.shape != null)
                {
                    text.Append(" shape=").Append(item.shape.width.ToString(CultureInfo.InvariantCulture))
                        .Append('x').Append(item.shape.height.ToString(CultureInfo.InvariantCulture));
                }

                if (item.modifiedShape != null)
                {
                    text.Append(" modifiedShape=")
                        .Append(item.modifiedShape.width.ToString(CultureInfo.InvariantCulture))
                        .Append('x').Append(item.modifiedShape.height.ToString(CultureInfo.InvariantCulture));
                }

                text.Append(" sprite=").Append(item.spriteAtlasPath ?? string.Empty).Append('/')
                    .Append(item.spritePath ?? string.Empty);
                text.Append(" totalVolume=")
                    .Append(WaterHelper.GetTotalVolume(item).ToString(CultureInfo.InvariantCulture));
                text.Append(" unitCount=").Append(item.unitCount.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception)
            {
                text.Append(" shape=?");
            }

            text.Append(" tags=[");
            try
            {
                TagSystem state = item.state;
                if (state != null && state.dict != null)
                {
                    int count = 0;
                    foreach (KeyValuePair<string, TagState> pair in state.dict)
                    {
                        if (pair.Value == null || !pair.Value.IsEnabled())
                        {
                            continue;
                        }

                        if (count >= 12)
                        {
                            text.Append(",...");
                            break;
                        }

                        if (count > 0)
                        {
                            text.Append(',');
                        }

                        text.Append(pair.Key);
                        count++;
                    }
                }
            }
            catch (Exception)
            {
                text.Append('?');
            }

            text.Append(']');
            return text.ToString();
        }

        private static string L(string key, params object[] args)
        {
            // localization is loaded before any item/UI hook runs.
            return ModHelper.GetLocalized(Ae2.MOD_ID, key, args);
        }
    }
}
