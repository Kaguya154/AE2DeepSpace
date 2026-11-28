using System;

namespace AE2DeepSpace.Core
{
    /// <summary>
    /// Single source of truth for the mod id, item identifiers, tag names, and localization key scheme.
    /// No other file may contain a literal item id or AE2 tag name.
    /// </summary>
    public static class Ae2
    {
        public const string MOD_ID = "ae2_deepspace";

        /// <summary>Version written into every AE2 JSON payload and the AE2_VERSION tag.</summary>
        public const int JSON_VERSION = 1;

        // item identifiers (27)

        public const string DRIVE = MOD_ID + ".drive";

        // the ME Controller is a native content-window machine with one battery
        // slot. Its item sprite cycles through the 12 AE2 controller_lights frames while powered.
        public const string CONTROLLER = MOD_ID + ".controller";

        // Cell shells and the universal storage components inside them (screwdriver
        // disassembly). Components are shared by item and fluid cells, exactly like AE2; the future
        // crafting processor installs the same five component items directly.
        public const string CELL_ITEM_HOUSING = MOD_ID + ".cell_item_housing";
        public const string CELL_FLUID_HOUSING = MOD_ID + ".cell_fluid_housing";

        public const string COMPONENT_1K = MOD_ID + ".component_1k";
        public const string COMPONENT_4K = MOD_ID + ".component_4k";
        public const string COMPONENT_16K = MOD_ID + ".component_16k";
        public const string COMPONENT_64K = MOD_ID + ".component_64k";
        public const string COMPONENT_256K = MOD_ID + ".component_256k";

        public const string CELL_ITEM_1K = MOD_ID + ".cell_item_1k";
        public const string CELL_ITEM_4K = MOD_ID + ".cell_item_4k";
        public const string CELL_ITEM_16K = MOD_ID + ".cell_item_16k";
        public const string CELL_ITEM_64K = MOD_ID + ".cell_item_64k";
        public const string CELL_ITEM_256K = MOD_ID + ".cell_item_256k";

        public const string CELL_FLUID_1K = MOD_ID + ".cell_fluid_1k";
        public const string CELL_FLUID_4K = MOD_ID + ".cell_fluid_4k";
        public const string CELL_FLUID_16K = MOD_ID + ".cell_fluid_16k";
        public const string CELL_FLUID_64K = MOD_ID + ".cell_fluid_64k";
        public const string CELL_FLUID_256K = MOD_ID + ".cell_fluid_256k";

        public const string STORAGE_BUS = MOD_ID + ".storage_bus";
        public const string IMPORT_BUS = MOD_ID + ".import_bus";
        public const string EXPORT_BUS = MOD_ID + ".export_bus";
        public const string FLUID_IMPORT_BUS = MOD_ID + ".fluid_import_bus";
        public const string FLUID_EXPORT_BUS = MOD_ID + ".fluid_export_bus";

        // / Bus overhaul: transfer budget, marked entries (up to 9), fluid mL limits, and modes.
        public const int DefaultBusBudget = 256;
        public const int MaxBusBudget = 4096;
        public const int MaxBusMarkedEntries = 9;
        public const int DefaultItemBusAmount = 1;
        public const int MaxItemBusAmount = 4096;
        public const int DefaultFluidBusAmountMl = 1000;
        public const int MaxFluidBusAmountMl = 1000000;

        public const string BUS_TRANSFER_TRAVERSE = "traverse";
        public const string BUS_TRANSFER_CYCLE = "cycle";

        public static readonly string[] BusTransferModeIds =
        {
            BUS_TRANSFER_TRAVERSE,
            BUS_TRANSFER_CYCLE,
        };

        // In-game acquisition: Wild's post-game Advanced upgrade ("Alien Technology") + Houraisan Kaguya.
        public const string UPGRADE_ALIEN_TECH = MOD_ID + ".ALIEN_TECH";
        public const string SERVICE_KAGUYA = "AE2_KAGUYA_SERVICE";
        public const string CLIENT_KAGUYA = MOD_ID + ".kaguya";
        public const string SPRITE_KAGUYA = "ae2_kaguya_female";
        public const string SPRITE_ALIEN_TECH = "ae2_alien_tech";
        public const int AlienTechUpgradeCost = 2500;
        public const int KaguyaServiceCost = 1000;

        public const string PATTERN_PROVIDER = MOD_ID + ".pattern_provider";
        public const string BLANK_PATTERN = MOD_ID + ".blank_pattern";
        public const string TERMINAL = MOD_ID + ".terminal";

        // the crafting CPU is a multiblock made of ordinary items. A
        // crafting unit holds one universal AE2_COMPONENT_TAG item (component_1k..256k) in its
        // content window; each installed component contributes CellTiers.CapacityUnits(tier).
        // An accelerator contributes +1 parallel operation to the CPU it touches.
        // The pre-8A single-block items (crafting_processor, parallel_unit) are removed.
        public const string CRAFTING_UNIT = MOD_ID + ".crafting_unit";
        public const string ACCELERATOR = MOD_ID + ".accelerator";

        // tag namespace
        // Every tag this mod owns starts with this prefix. All "is this ours?" checks go through
        // IsAe2Tag so the prefix has exactly one definition .

        public const string AE2_TAG_PREFIX = "AE2_";

        /// <summary>True when <paramref name="key"/> is in the mod's AE2_ tag namespace.</summary>
        public static bool IsAe2Tag(string key)
        {
            return key != null && key.StartsWith(AE2_TAG_PREFIX, StringComparison.Ordinal);
        }

        // role tags

        public const string AE2_PART_TAG = "AE2_PART_TAG";
        public const string AE2_DRIVE_TAG = "AE2_DRIVE_TAG";
        public const string AE2_CONTROLLER_TAG = "AE2_CONTROLLER_TAG";
        public const string AE2_CELL_TAG = "AE2_CELL_TAG";
        public const string AE2_HOUSING_TAG = "AE2_HOUSING_TAG";
        public const string AE2_COMPONENT_TAG = "AE2_COMPONENT_TAG";
        public const string AE2_STORAGE_BUS_TAG = "AE2_STORAGE_BUS_TAG";
        public const string AE2_IMPORT_BUS_TAG = "AE2_IMPORT_BUS_TAG";
        public const string AE2_EXPORT_BUS_TAG = "AE2_EXPORT_BUS_TAG";
        public const string AE2_FLUID_IMPORT_BUS_TAG = "AE2_FLUID_IMPORT_BUS_TAG";
        public const string AE2_FLUID_EXPORT_BUS_TAG = "AE2_FLUID_EXPORT_BUS_TAG";
        public const string AE2_PROVIDER_TAG = "AE2_PROVIDER_TAG";
        public const string AE2_PATTERN_TAG = "AE2_PATTERN_TAG";
        public const string AE2_TERMINAL_TAG = "AE2_TERMINAL_TAG";
        public const string AE2_CRAFTING_UNIT_TAG = "AE2_CRAFTING_UNIT_TAG";
        public const string AE2_ACCELERATOR_TAG = "AE2_ACCELERATOR_TAG";
        public const string AE2_VERSION = "AE2_VERSION";

        /// <summary>
        /// Base-game screwdriver identifier . Declared here
        /// so the tooltip's held-item check has no item-id literal in another file.
        /// </summary>
        public const string GAME_SCREWDRIVER = "screwdriver";

        /// <summary>Base-game water jug, used only as the diagnostic baseline for container shape.</summary>
        public const string GAME_WATER_JUG = "water_jug";

        // payload tags
        // + writes JSON / bulk values into these. Declared now so TagFormat.IsPayloadTag can
        // use constants instead of string literals and tooltips never paste multi-KB payloads.

        public const string AE2_CELL_DATA = "AE2_CELL_DATA";
        public const string AE2_CELL_REF = "AE2_CELL_REF";
        public const string AE2_CELL_KIND = "AE2_CELL_KIND";
        public const string AE2_CELL_TIER = "AE2_CELL_TIER";
        public const string AE2_DRIVE_PRIORITY = "AE2_DRIVE_PRIORITY";
        public const string AE2_BUS_CONFIG = "AE2_BUS_CONFIG";

        // storage bus targets
        // Target ids are JSON/config values, never item ids. Builtin ids map 1:1 to EmporiumEntry
        // public fields ; `item:<uniqueId>` targets one owned container item; `parent`
        // targets the inventory the bus itself sits in.

        public const string TARGET_PARENT = "parent";
        public const string TARGET_FRONT_COUNTER = "front_counter";
        public const string TARGET_BACK_COUNTER = "back_counter";
        public const string TARGET_BACK_COUNTER_EXTRA = "back_counter_extra";
        public const string TARGET_DISPLAY_CASE = "display_case";
        public const string TARGET_PLAYER_INVENTORY = "player_inventory";
        public const string TARGET_HIDDEN = "hidden";
        public const string TARGET_AFTERHOUR = "afterhour";
        public const string TARGET_HIRELING = "hireling";
        public const string TARGET_VENDING_MACHINE = "vending_machine";
        public const string TARGET_VENDING_FOUNTAIN = "vending_fountain";
        public const string TARGET_SOLD = "sold";
        public const string TARGET_TRASH = "trash";
        public const string TARGET_ITEM_PREFIX = "item:";

        public static readonly string[] BuiltinTargetIds =
        {
            TARGET_FRONT_COUNTER,
            TARGET_BACK_COUNTER,
            TARGET_BACK_COUNTER_EXTRA,
            TARGET_DISPLAY_CASE,
            TARGET_PLAYER_INVENTORY,
            TARGET_HIDDEN,
            TARGET_AFTERHOUR,
            TARGET_HIRELING,
            TARGET_VENDING_MACHINE,
            TARGET_VENDING_FOUNTAIN,
            TARGET_SOLD,
            TARGET_TRASH,
        };

        // Access modes and filter modes (AE2 semantics). read_only refuses inserts, write_only hides
        // contents and refuses extraction.
        public const string BUS_MODE_READ_WRITE = "read_write";
        public const string BUS_MODE_READ_ONLY = "read_only";
        public const string BUS_MODE_WRITE_ONLY = "write_only";

        public const string BUS_FILTER_ALL = "all";
        public const string BUS_FILTER_ALLOW = "allow";
        public const string BUS_FILTER_BLOCK = "block";

        public static readonly string[] BusModeIds =
        {
            BUS_MODE_READ_WRITE,
            BUS_MODE_READ_ONLY,
            BUS_MODE_WRITE_ONLY,
        };

        public static readonly string[] BusFilterModeIds =
        {
            BUS_FILTER_ALL,
            BUS_FILTER_ALLOW,
            BUS_FILTER_BLOCK,
        };

        /// <summary>CustomUI window id for the storage-bus configuration window.</summary>
        public const string BUS_WINDOW_ID = MOD_ID + ".bus_config";
        public const string AE2_PROVIDER_STATE = "AE2_PROVIDER_STATE";
        public const string AE2_PATTERN_DATA = "AE2_PATTERN_DATA";
        public const string AE2_CPU_JOBS = "AE2_CPU_JOBS";
        public const string AE2_CPU_STATE = "AE2_CPU_STATE";

        // patterns
        // PatternData.kind values . `fluid` in StackSpec is a Liquid.identifier;
        // `n` is a unit count for item lines and micro-litres (1 mL = 1,000 µL) for fluid lines.
        public const string PATTERN_KIND_CRAFTING = "crafting";
        public const string PATTERN_KIND_PROCESSING = "processing";

        // Blank/encoded art are 16x16 AE2 item textures (1x1 grid cells). The identifier never changes
        // when a pattern is encoded; only AE2_PATTERN_DATA and the sprite key change.
        public const string PATTERN_SPRITE_BLANK = "ae2_blank_pattern";
        public const string PATTERN_SPRITE_ENCODED = "ae2_encoded_pattern";

        public const string PATTERN_EDITOR_WINDOW_ID = MOD_ID + ".pattern_editor";
        public const string PATTERN_PREVIEW_WINDOW_ID = MOD_ID + ".pattern_preview";
        public const string PATTERN_MENU_WINDOW_ID = MOD_ID + ".pattern_menu";

        // Validation limits .
        public const int MaxPatternInputs = 81;
        public const int MaxPatternOutputs = 27;
        // Vertical room reserved for the embedded pattern editor below the 样板 page's storage grid.
        public const float PatternEditorPanelHeight = 320f;

        // snapshot rejection reasons
        // Every reason is a localization KEY (letters/digits/underscore only), never user-facing
        // text, so IsStorable callers can render it in the active language .

        public const string REJECT_UNKNOWN_KEY = "ae2ds_reject_unknown";
        public const string REJECT_CONTAINER_KEY = "ae2ds_reject_container";
        public const string REJECT_MACHINE_KEY = "ae2ds_reject_machine";
        public const string REJECT_CONTENT_KEY = "ae2ds_reject_content";
        public const string REJECT_AE2_PART_KEY = "ae2ds_reject_ae2_part";
        public const string REJECT_PATTERN_KEY = "ae2ds_reject_pattern";

        // self-test tags. These are written only to throwaway test items and never appear in
        // shipped data; they live here so no other file contains an AE2_ literal.
        public const string TEST_TAG_INT = "AE2_SNAPSHOT_TEST_INT";
        public const string TEST_TAG_FLOAT = "AE2_SNAPSHOT_TEST_FLOAT";
        public const string TEST_TAG_LONG = "AE2_SNAPSHOT_TEST_LONG";
        public const string TEST_TAG_DOUBLE = "AE2_SNAPSHOT_TEST_DOUBLE";
        public const string TEST_TAG_BOOL = "AE2_SNAPSHOT_TEST_BOOL";
        public const string TEST_TAG_STRING = "AE2_SNAPSHOT_TEST_STRING";

        // debug fill: marks the second demo variant so the cell window shows two rows. Like
        // the test tags it is only written to debug-generated items.
        public const string TAG_FILLED_CELL_VARIANT = "AE2_FILLED_CELL_VARIANT";

        // localization keys
        // Keys may only contain letters, digits and underscores .

        public const string DEBUG_SPAWN_KIT_KEY = "ae2ds_debug_spawn_kit";
        public const string DEBUG_SNAPSHOT_TEST_KEY = "ae2ds_debug_snapshot_test";
        public const string DEBUG_CELL_STORAGE_TEST_KEY = "ae2ds_debug_cell_storage_test";
        public const string DEBUG_GIVE_FILLED_CELL_KEY = "ae2ds_debug_give_filled_cell";

        // network debug commands .
        public const string DEBUG_DUMP_NETWORK_KEY = "ae2ds_debug_dump_network";
        public const string DEBUG_FORCE_REBUILD_KEY = "ae2ds_debug_force_rebuild";
        public const string DEBUG_NETWORK_TEST_KEY = "ae2ds_debug_network_test";

        // controller/drive/provider presentation proof.
        public const string DEBUG_MACHINE_PRESENTATION_TEST_KEY = "ae2ds_debug_machine_presentation_test";

        public const string UI_NOT_IMPLEMENTED_TITLE_KEY = "ae2ds_ui_not_implemented_title";
        public const string UI_NOT_IMPLEMENTED_HEADER_KEY = "ae2ds_ui_not_implemented_header";
        public const string UI_NOT_IMPLEMENTED_BODY_KEY = "ae2ds_ui_not_implemented_body";
        public const string UI_NOT_IMPLEMENTED_ID_KEY = "ae2ds_ui_not_implemented_id";
        public const string UI_NOT_IMPLEMENTED_TAGS_KEY = "ae2ds_ui_not_implemented_tags";
        public const string UI_NOT_IMPLEMENTED_NO_TAGS_KEY = "ae2ds_ui_not_implemented_no_tags";
        public const string UI_NOT_IMPLEMENTED_CLOSE_KEY = "ae2ds_ui_not_implemented_close";

        // cell window / tooltip
        // the cell window and tooltip show counts only; AE2_CELL_DATA is never printed.

        public const string UI_CELL_WINDOW_HEADER_KEY = "ae2ds_cell_window_header";
        public const string UI_CELL_WINDOW_KIND_KEY = "ae2ds_cell_window_kind";
        public const string UI_CELL_WINDOW_USED_KEY = "ae2ds_cell_window_used";
        public const string UI_CELL_WINDOW_USED_FLUID_KEY = "ae2ds_cell_window_used_fluid";
        public const string UI_CELL_WINDOW_TYPES_KEY = "ae2ds_cell_window_types";
        public const string UI_CELL_WINDOW_VARIANTS_KEY = "ae2ds_cell_window_variants";
        public const string UI_CELL_WINDOW_EMPTY_KEY = "ae2ds_cell_window_empty";
        public const string UI_CELL_WINDOW_MORE_KEY = "ae2ds_cell_window_more";
        public const string UI_CELL_WINDOW_CLOSE_KEY = "ae2ds_cell_window_close";
        public const string UI_CELL_KIND_ITEM_KEY = "ae2ds_cell_kind_item";
        public const string UI_CELL_KIND_FLUID_KEY = "ae2ds_cell_kind_fluid";
        public const string UI_CELL_VARIANT_LINE_KEY = "ae2ds_cell_variant_line";
        public const string UI_CELL_FLUID_LINE_KEY = "ae2ds_cell_fluid_line";
        public const string UI_CELL_ITEM_UNKNOWN_KEY = "ae2ds_cell_item_unknown";
        public const string UI_CELL_LIQUID_UNKNOWN_KEY = "ae2ds_cell_liquid_unknown";
        public const string UI_CELL_TOOLTIP_KIND_KEY = "ae2ds_cell_tooltip_kind";
        public const string UI_CELL_TOOLTIP_CAPACITY_KEY = "ae2ds_cell_tooltip_capacity";
        public const string UI_CELL_TOOLTIP_FLUID_CAPACITY_KEY = "ae2ds_cell_tooltip_fluid_capacity";
        public const string UI_CELL_TOOLTIP_TYPES_KEY = "ae2ds_cell_tooltip_types";
        public const string UI_CELL_TOOLTIP_FLUIDS_KEY = "ae2ds_cell_tooltip_fluids";
        public const string UI_CELL_UNSUPPORTED_VERSION_KEY = "ae2ds_cell_unsupported_version";

        // cell disassembly
        // The read-only cell window shows the stuck component above the contents; hovering a cell while
        // dragging a screwdriver appends the disassemble hint to the tooltip.

        public const string UI_CELL_COMPONENT_NAME_KEY = "ae2ds_cell_component_name";
        public const string UI_CELL_COMPONENT_STUCK_KEY = "ae2ds_cell_component_stuck";
        public const string UI_CELL_TOOLTIP_DISASSEMBLE_KEY = "ae2ds_cell_tooltip_disassemble";

        public const string DEBUG_CELL_DISASSEMBLY_TEST_KEY = "ae2ds_debug_cell_disassembly_test";

        // Disassembly results are localization KEYS so TryDisassemble can log in the active language.
        public const string DISASSEMBLY_SUCCESS_KEY = "ae2ds_disassembly_success";
        public const string DISASSEMBLY_FAILED_KEY = "ae2ds_disassembly_failed";
        public const string DISASSEMBLY_REASON_NOT_CELL_KEY = "ae2ds_disassembly_reason_not_cell";
        public const string DISASSEMBLY_REASON_NOT_EMPTY_KEY = "ae2ds_disassembly_reason_not_empty";
        public const string DISASSEMBLY_REASON_NO_SPACE_KEY = "ae2ds_disassembly_reason_no_space";
        public const string DISASSEMBLY_REASON_CREATE_FAILED_KEY = "ae2ds_disassembly_reason_create_failed";

        // drive window / tooltip
        // The drive window is native content (PixelWindow), so only its cell label needs localization;
        // there is no battery label or battery slot, and the tooltip renders counts only (it never
        // prints AE2_CELL_DATA).

        public const string UI_DRIVE_WINDOW_CELLS_LABEL_KEY = "ae2ds_drive_window_cells_label";
        public const string UI_DRIVE_TOOLTIP_CELLS_KEY = "ae2ds_drive_tooltip_cells";
        public const string UI_DRIVE_TOOLTIP_CAPACITY_KEY = "ae2ds_drive_tooltip_capacity";
        public const string UI_DRIVE_TOOLTIP_TYPES_KEY = "ae2ds_drive_tooltip_types";
        public const string UI_DRIVE_TOOLTIP_FLUID_KEY = "ae2ds_drive_tooltip_fluid";
        public const string UI_DRIVE_TOOLTIP_PRIORITY_KEY = "ae2ds_drive_tooltip_priority";
        public const string UI_DRIVE_TOOLTIP_STATUS_KEY = "ae2ds_drive_tooltip_status";
        public const string UI_DRIVE_STATUS_VALID_KEY = "ae2ds_drive_status_valid";
        public const string UI_DRIVE_STATUS_INVALID_KEY = "ae2ds_drive_status_invalid";

        // ME Controller window / tooltip
        // The controller window is native content (PixelWindow + GridPixelElement): one status label,
        // one battery label and the battery slot. The tooltip shows powered state and the battery
        // charge only; no raw payload tag is ever rendered.

        public const string UI_CONTROLLER_WINDOW_STATUS_LABEL_KEY = "ae2ds_controller_window_status_label";
        public const string UI_CONTROLLER_WINDOW_BATTERY_LABEL_KEY = "ae2ds_controller_window_battery_label";
        public const string UI_CONTROLLER_STATUS_FORMAT_KEY = "ae2ds_controller_status_format";
        public const string UI_CONTROLLER_STATUS_POWERED_KEY = "ae2ds_controller_status_powered";
        public const string UI_CONTROLLER_STATUS_UNPOWERED_KEY = "ae2ds_controller_status_unpowered";
        public const string UI_CONTROLLER_TOOLTIP_STATUS_KEY = "ae2ds_controller_tooltip_status";
        public const string UI_CONTROLLER_TOOLTIP_CHARGE_KEY = "ae2ds_controller_tooltip_charge";
        public const string UI_CONTROLLER_TOOLTIP_NO_BATTERY_KEY = "ae2ds_controller_tooltip_no_battery";

        // terminal (storage page)
        // as amended by in-game feedback: tabs, the top control bar, search/filter/sort/
        // order/length and the native inventory drop zone. Keys stay letters/digits/underscore only

        public const string UI_TERMINAL_TITLE_KEY = "ae2ds_terminal_title";
        public const string UI_TAB_STORAGE_KEY = "ae2ds_tab_storage";
        public const string UI_TAB_CRAFTING_KEY = "ae2ds_tab_crafting";
        public const string UI_TAB_PATTERNS_KEY = "ae2ds_tab_patterns";
        public const string UI_TAB_JOBS_KEY = "ae2ds_tab_jobs";
        public const string UI_COMING_LATER_KEY = "ae2ds_coming_later";

        public const string UI_STORAGE_SEARCH_KEY = "ae2ds_storage_search";
        public const string UI_FILTER_ALL_KEY = "ae2ds_filter_all";
        public const string UI_FILTER_ITEMS_KEY = "ae2ds_filter_items";
        public const string UI_FILTER_FLUIDS_KEY = "ae2ds_filter_fluids";
        public const string UI_VIEW_SOURCE_KEY = "ae2ds_view_source";
        public const string UI_VIEW_TYPE_KEY = "ae2ds_view_type";
        public const string UI_SOURCE_STORED_KEY = "ae2ds_source_stored";
        public const string UI_SOURCE_CRAFTABLE_KEY = "ae2ds_source_craftable";
        public const string UI_SORT_BY_KEY = "ae2ds_sort_by";
        public const string UI_SORT_NAME_KEY = "ae2ds_sort_name";
        public const string UI_SORT_MOD_KEY = "ae2ds_sort_mod";
        public const string UI_SORT_COUNT_KEY = "ae2ds_sort_count";
        public const string UI_ORDER_BY_KEY = "ae2ds_order_by";
        public const string UI_ORDER_ASC_KEY = "ae2ds_order_asc";
        public const string UI_ORDER_DESC_KEY = "ae2ds_order_desc";
        public const string UI_TERMINAL_LENGTH_KEY = "ae2ds_terminal_length";
        public const string UI_LENGTH_SHORTEST_KEY = "ae2ds_length_shortest";
        public const string UI_LENGTH_SHORT_KEY = "ae2ds_length_short";
        public const string UI_LENGTH_MEDIUM_KEY = "ae2ds_length_medium";
        public const string UI_LENGTH_LONG_KEY = "ae2ds_length_long";
        public const string UI_LENGTH_LONGEST_KEY = "ae2ds_length_longest";
        public const string UI_DROP_HINT_KEY = "ae2ds_drop_hint";
        public const string UI_STORAGE_TOOLTIP_KEY = "ae2ds_storage_tooltip";
        public const string UI_STORAGE_TOOLTIP_CRAFTABLE_KEY = "ae2ds_storage_tooltip_craftable";
        public const string UI_DROP_NO_SPACE_KEY = "ae2ds_drop_no_space";
        public const string UI_DROP_HELD_KEY = "ae2ds_drop_held";
        public const string UI_DROP_PARTIAL_KEY = "ae2ds_drop_partial";
        public const string UI_EXTRACT_NONE_KEY = "ae2ds_extract_none";
        public const string UI_EXTRACT_SUCCESS_KEY = "ae2ds_extract_success";
        public const string UI_EXTRACT_PARTIAL_KEY = "ae2ds_extract_partial";
        public const string UI_EXTRACT_FAILED_KEY = "ae2ds_extract_failed";
        public const string UI_EXTRACT_NO_TARGET_KEY = "ae2ds_extract_no_target";
        public const string UI_EXTRACT_DRAG_PARTIAL_KEY = "ae2ds_extract_drag_partial";

        // fluids + persisted terminal settings.
        public const string UI_SETTING_FILTER_KEY = "ae2ds_setting_filter";
        public const string UI_SETTING_SORT_KEY = "ae2ds_setting_sort";
        public const string UI_SETTING_ORDER_KEY = "ae2ds_setting_order";
        public const string UI_SETTING_LENGTH_KEY = "ae2ds_setting_length";
        public const string UI_SETTING_FILTER_TOOLTIP_KEY = "ae2ds_setting_filter_tooltip";
        public const string UI_SETTING_SORT_TOOLTIP_KEY = "ae2ds_setting_sort_tooltip";
        public const string UI_SETTING_ORDER_TOOLTIP_KEY = "ae2ds_setting_order_tooltip";
        public const string UI_SETTING_LENGTH_TOOLTIP_KEY = "ae2ds_setting_length_tooltip";
        public const string UI_FLUID_HOLD_CONTAINER_KEY = "ae2ds_fluid_hold_container";
        public const string UI_FLUID_CONTAINER_FULL_KEY = "ae2ds_fluid_container_full";
        public const string UI_FLUID_NETWORK_EMPTY_KEY = "ae2ds_fluid_network_empty";
        public const string UI_FLUID_NOT_CONTAINER_KEY = "ae2ds_fluid_not_container";
        public const string UI_FLUID_STORED_KEY = "ae2ds_fluid_stored";
        public const string UI_FLUID_EXTRACTED_KEY = "ae2ds_fluid_extracted";
        public const string UI_FLUID_TRANSFER_FAILED_KEY = "ae2ds_fluid_transfer_failed";
        public const string UI_FLUID_TOOLTIP_KEY = "ae2ds_fluid_tooltip";

        // gesture diagnostics. Every fluid gesture reports exactly one outcome through
        // ModLog and the terminal's top-bar status, so a gesture is never a silent no-op.
        public const string UI_FLUID_NO_LIQUID_KEY = "ae2ds_fluid_no_liquid";
        public const string UI_FLUID_NO_CAPACITY_KEY = "ae2ds_fluid_no_capacity";
        public const string UI_FLUID_NO_VARIANT_KEY = "ae2ds_fluid_no_variant";
        public const string UI_FLUID_PARTIAL_KEY = "ae2ds_fluid_partial";
        public const string UI_FLUID_NO_BACKPACK_CONTAINER_KEY = "ae2ds_fluid_no_backpack_container";
        public const string UI_FLUID_NO_BACKPACK_CONTENT_KEY = "ae2ds_fluid_no_backpack_content";
        public const string UI_FLUID_PENDING_KEY = "ae2ds_fluid_pending";
        public const string UI_FLUID_PENDING_CANCELLED_KEY = "ae2ds_fluid_pending_cancelled";
        public const string UI_FLUID_PENDING_PATTERN_KEY = "ae2ds_fluid_pending_pattern";

        public const string DEBUG_FLUID_TERMINAL_TEST_KEY = "ae2ds_debug_fluid_terminal_test";
        public const string DEBUG_PROBE_FLUID_GESTURE_KEY = "ae2ds_debug_probe_fluid_gesture";

        public const string DEBUG_DUMP_VARIANTS_KEY = "ae2ds_debug_dump_variants";
        public const string DEBUG_DROP_PROBE_KEY = "ae2ds_debug_drop_probe";
        public const string DEBUG_TERMINAL_SHAPE_KEY = "ae2ds_debug_terminal_shape";

        // pattern editor / tooltips
        public const string UI_PATTERN_KIND_CRAFTING_KEY = "ae2ds_pattern_kind_crafting";
        public const string UI_PATTERN_KIND_PROCESSING_KEY = "ae2ds_pattern_kind_processing";
        public const string UI_PATTERN_TOOLTIP_KIND_KEY = "ae2ds_pattern_tooltip_kind";
        public const string UI_PATTERN_TOOLTIP_PRIMARY_KEY = "ae2ds_pattern_tooltip_primary";
        public const string UI_PATTERN_TOOLTIP_COUNTS_KEY = "ae2ds_pattern_tooltip_counts";
        public const string UI_PATTERN_TOOLTIP_INPUTS_KEY = "ae2ds_pattern_tooltip_inputs";
        public const string UI_PATTERN_TOOLTIP_OUTPUTS_KEY = "ae2ds_pattern_tooltip_outputs";
        public const string UI_PATTERN_PRIMARY_MARK_KEY = "ae2ds_pattern_primary_mark";
        public const string UI_PATTERN_CORRUPT_KEY = "ae2ds_pattern_corrupt";
        public const string UI_PATTERN_BLANK_HINT_KEY = "ae2ds_pattern_blank_hint";
        public const string UI_PATTERN_UNKNOWN_ITEM_KEY = "ae2ds_pattern_unknown_item";
        public const string UI_PATTERN_UNKNOWN_LIQUID_KEY = "ae2ds_pattern_unknown_liquid";
        public const string UI_PATTERN_SUMMARY_KEY = "ae2ds_pattern_summary";

        public const string UI_PATTERN_NEW_KEY = "ae2ds_pattern_new";
        public const string UI_PATTERN_NO_BLANK_KEY = "ae2ds_pattern_no_blank";
        public const string UI_PATTERN_BACKPACK_FULL_KEY = "ae2ds_pattern_backpack_full";
        public const string UI_PATTERN_CREATE_FAILED_KEY = "ae2ds_pattern_create_failed";
        public const string UI_PATTERN_NOT_BLANK_KEY = "ae2ds_pattern_not_blank";
        public const string UI_PATTERN_MISSING_ITEM_KEY = "ae2ds_pattern_missing_item";
        public const string UI_PATTERN_SAVED_KEY = "ae2ds_pattern_saved";
        public const string UI_PATTERN_CANCELLED_KEY = "ae2ds_pattern_cancelled";
        public const string UI_PATTERN_EDITOR_TITLE_KEY = "ae2ds_pattern_editor_title";
        public const string UI_PATTERN_PREVIEW_TITLE_KEY = "ae2ds_pattern_preview_title";
        public const string UI_PATTERN_KIND_LABEL_KEY = "ae2ds_pattern_kind_label";
        public const string UI_PATTERN_INPUTS_LABEL_KEY = "ae2ds_pattern_inputs_label";
        public const string UI_PATTERN_OUTPUTS_LABEL_KEY = "ae2ds_pattern_outputs_label";
        public const string UI_PATTERN_PICK_KEY = "ae2ds_pattern_pick";
        public const string UI_PATTERN_PICK_HINT_KEY = "ae2ds_pattern_pick_hint";
        public const string UI_PATTERN_PICK_NONE_KEY = "ae2ds_pattern_pick_none";
        public const string UI_PATTERN_PICK_CANCELLED_KEY = "ae2ds_pattern_pick_cancelled";
        public const string UI_PATTERN_PICK_ADDED_KEY = "ae2ds_pattern_pick_added";
        public const string UI_PATTERN_PICK_REJECTED_KEY = "ae2ds_pattern_pick_rejected";
        public const string UI_PATTERN_PICK_EMPTY_FLUID_KEY = "ae2ds_pattern_pick_empty_fluid";
        public const string UI_PATTERN_REMOVE_KEY = "ae2ds_pattern_remove";
        public const string UI_PATTERN_PRIMARY_KEY = "ae2ds_pattern_primary";
        public const string UI_PATTERN_EMPTY_INPUTS_KEY = "ae2ds_pattern_empty_inputs";
        public const string UI_PATTERN_EMPTY_OUTPUTS_KEY = "ae2ds_pattern_empty_outputs";
        public const string UI_PATTERN_SAVE_KEY = "ae2ds_pattern_save";
        public const string UI_PATTERN_CANCEL_KEY = "ae2ds_pattern_cancel";
        public const string UI_PATTERN_CLOSE_KEY = "ae2ds_pattern_close";
        public const string UI_PATTERN_VIEW_KEY = "ae2ds_pattern_view";
        public const string UI_PATTERN_LIST_EMPTY_KEY = "ae2ds_pattern_list_empty";

        // encoded identity, reset paths, and the terminal-page layout.
        public const string UI_PATTERN_ENCODED_NAME_KEY = "ae2ds_pattern_encoded_name";
        public const string UI_PATTERN_ENCODED_DESC_KEY = "ae2ds_pattern_encoded_desc";
        public const string UI_PATTERN_BLANK_NAME_KEY = "ae2ds_item_blank_pattern_name";
        public const string UI_PATTERN_BLANK_DESC_KEY = "ae2ds_item_blank_pattern_desc";
        public const string UI_PATTERN_RESET_KEY = "ae2ds_pattern_reset";
        public const string UI_PATTERN_RESET_DONE_KEY = "ae2ds_pattern_reset_done";
        public const string UI_PATTERN_RESET_CONFIRM_KEY = "ae2ds_pattern_reset_confirm";
        public const string UI_PATTERN_RESET_FAILED_KEY = "ae2ds_pattern_reset_failed";
        public const string UI_PATTERN_MENU_RESET_KEY = "ae2ds_pattern_menu_reset";
        public const string UI_PATTERN_PAGE_HINT_KEY = "ae2ds_pattern_page_hint";
        public const string UI_PATTERN_OPEN_HINT_KEY = "ae2ds_pattern_open_hint";
        public const string UI_PATTERN_TOP_SLOT_KEY = "ae2ds_pattern_top_slot";
        public const string UI_PATTERN_SLOT_EMPTY_KEY = "ae2ds_pattern_slot_empty";
        public const string UI_PATTERN_SLOT_BLANK_KEY = "ae2ds_pattern_slot_blank";
        public const string UI_PATTERN_SLOT_ENCODED_KEY = "ae2ds_pattern_slot_encoded";
        public const string UI_PATTERN_SLOT_CORRUPT_KEY = "ae2ds_pattern_slot_corrupt";
        public const string UI_PATTERN_SLOT_HINT_KEY = "ae2ds_pattern_slot_hint";
        public const string UI_PATTERN_ENCODE_KEY = "ae2ds_pattern_encode";
        public const string UI_PATTERN_ENCODE_DONE_KEY = "ae2ds_pattern_encode_done";
        public const string UI_PATTERN_ENCODE_FAILED_KEY = "ae2ds_pattern_encode_failed";
        public const string UI_PATTERN_LOAD_DONE_KEY = "ae2ds_pattern_load_done";
        public const string UI_PATTERN_OUTPUT_SLOT_KEY = "ae2ds_pattern_output_slot";
        public const string UI_PATTERN_OUTPUT_EMPTY_KEY = "ae2ds_pattern_output_empty";
        public const string UI_PATTERN_OUTPUT_TAKEN_KEY = "ae2ds_pattern_output_taken";
        public const string UI_PATTERN_OUTPUT_IN_BAG_KEY = "ae2ds_pattern_output_in_bag";
        public const string UI_PATTERN_DROP_HINT_KEY = "ae2ds_pattern_drop_hint";
        public const string UI_PATTERN_FOCUS_INPUTS_KEY = "ae2ds_pattern_focus_inputs";
        public const string UI_PATTERN_FOCUS_OUTPUTS_KEY = "ae2ds_pattern_focus_outputs";
        public const string UI_PATTERN_CLICK_ADD_KEY = "ae2ds_pattern_click_add";
        public const string UI_PATTERN_CLEAR_KEY = "ae2ds_pattern_clear";
        public const string UI_PATTERN_CLEAR_DONE_KEY = "ae2ds_pattern_clear_done";
        public const string UI_PATTERN_QTY_INVALID_KEY = "ae2ds_pattern_qty_invalid";
        public const string UI_PATTERN_LIST_LABEL_KEY = "ae2ds_pattern_list_label";
        public const string UI_PATTERN_LIST_HINT_KEY = "ae2ds_pattern_list_hint";
        public const string UI_PATTERN_NO_BLANK_ANYWHERE_KEY = "ae2ds_pattern_no_blank_anywhere";
        public const string UI_PATTERN_SLOT_OCCUPIED_KEY = "ae2ds_pattern_slot_occupied";
        public const string UI_PATTERN_OVERWRITE_CONFIRM_KEY = "ae2ds_pattern_overwrite_confirm";

        // Pattern-specific validation reasons. IsStorable's REJECT_* keys are worded for digital
        // storage, so they are translated to these before reaching the editor/tooltip.
        public const string UI_PATTERN_REJECT_NO_INPUTS_KEY = "ae2ds_pattern_reject_no_inputs";
        public const string UI_PATTERN_REJECT_NO_OUTPUTS_KEY = "ae2ds_pattern_reject_no_outputs";
        public const string UI_PATTERN_REJECT_EMPTY_ID_KEY = "ae2ds_pattern_reject_empty_id";
        public const string UI_PATTERN_REJECT_BAD_COUNT_KEY = "ae2ds_pattern_reject_bad_count";
        public const string UI_PATTERN_REJECT_TOO_MANY_INPUTS_KEY = "ae2ds_pattern_reject_too_many_inputs";
        public const string UI_PATTERN_REJECT_TOO_MANY_OUTPUTS_KEY = "ae2ds_pattern_reject_too_many_outputs";
        public const string UI_PATTERN_REJECT_UNKNOWN_KIND_KEY = "ae2ds_pattern_reject_unknown_kind";
        public const string UI_PATTERN_REJECT_UNKNOWN_ITEM_KEY = "ae2ds_pattern_reject_unknown_item";
        public const string UI_PATTERN_REJECT_UNKNOWN_LIQUID_KEY = "ae2ds_pattern_reject_unknown_liquid";
        public const string UI_PATTERN_REJECT_AE2_PART_KEY = "ae2ds_pattern_reject_ae2_part";
        public const string UI_PATTERN_REJECT_PATTERN_KEY = "ae2ds_pattern_reject_pattern";
        public const string UI_PATTERN_REJECT_CONTAINER_KEY = "ae2ds_pattern_reject_container";
        public const string UI_PATTERN_REJECT_MACHINE_KEY = "ae2ds_pattern_reject_machine";
        public const string UI_PATTERN_REJECT_CONTENT_KEY = "ae2ds_pattern_reject_content";

        public const string DEBUG_PATTERN_TEST_KEY = "ae2ds_debug_pattern_test";
        public const string DEBUG_DUMP_PATTERN_PAGE_KEY = "ae2ds_debug_dump_pattern_page";

        // pattern provider
        // The provider is a native content-window machine: one machine slot, nine pattern slots and a
        // hidden return buffer. Its per-slot runtime state lives in AE2_PROVIDER_STATE as
        // {"v":1,"blocking":false,"slots":[{"state":"idle|waiting|error","day":N,"error":"key"}]}.
        public const int ProviderPatternSlots = 9;
        public const int ProviderTimeoutDays = 30;
        public const int ProviderBufferWidth = 3;
        public const int ProviderBufferHeight = 3;

        public const string PROVIDER_STATE_IDLE = "idle";
        public const string PROVIDER_STATE_WAITING = "waiting";
        public const string PROVIDER_STATE_ERROR = "error";

        // Error values stored in a slot state. Always localization KEYS, never prose.
        public const string PROVIDER_ERROR_NO_MACHINE = "ae2ds_provider_error_no_machine";
        public const string PROVIDER_ERROR_NO_PATTERN = "ae2ds_provider_error_no_pattern";
        public const string PROVIDER_ERROR_CORRUPT = "ae2ds_provider_error_corrupt";
        public const string PROVIDER_ERROR_FLUID = "ae2ds_provider_error_fluid";
        public const string PROVIDER_ERROR_MISSING_INPUT = "ae2ds_provider_error_missing_input";
        public const string PROVIDER_ERROR_MACHINE_REJECTED = "ae2ds_provider_error_machine_rejected";
        public const string PROVIDER_ERROR_TIMEOUT = "ae2ds_provider_error_timeout";
        public const string PROVIDER_ERROR_RESTORE = "ae2ds_provider_error_restore";

        public const string UI_PROVIDER_STATUS_FORMAT_KEY = "ae2ds_provider_status_format";
        public const string UI_PROVIDER_STATUS_IDLE_KEY = "ae2ds_provider_status_idle";
        public const string UI_PROVIDER_STATUS_WAITING_KEY = "ae2ds_provider_status_waiting";
        public const string UI_PROVIDER_STATUS_ERROR_KEY = "ae2ds_provider_status_error";
        public const string UI_PROVIDER_STATUS_NO_MACHINE_KEY = "ae2ds_provider_status_no_machine";

        public const string UI_PROVIDER_WINDOW_MACHINE_LABEL_KEY = "ae2ds_provider_window_machine_label";
        public const string UI_PROVIDER_WINDOW_PATTERNS_LABEL_KEY = "ae2ds_provider_window_patterns_label";
        public const string UI_PROVIDER_WINDOW_BLOCKING_TOGGLE_KEY = "ae2ds_provider_window_blocking_toggle";
        public const string UI_PROVIDER_WINDOW_CLEAR_ERRORS_KEY = "ae2ds_provider_window_clear_errors";
        public const string UI_PROVIDER_BLOCKING_ON_KEY = "ae2ds_provider_blocking_on";
        public const string UI_PROVIDER_BLOCKING_OFF_KEY = "ae2ds_provider_blocking_off";

        public const string UI_PROVIDER_TOOLTIP_STATUS_KEY = "ae2ds_provider_tooltip_status";
        public const string UI_PROVIDER_TOOLTIP_SLOTS_KEY = "ae2ds_provider_tooltip_slots";
        public const string UI_PROVIDER_TOOLTIP_MACHINE_KEY = "ae2ds_provider_tooltip_machine";
        public const string UI_PROVIDER_TOOLTIP_NO_MACHINE_KEY = "ae2ds_provider_tooltip_no_machine";
        public const string UI_PROVIDER_TOOLTIP_BLOCKING_KEY = "ae2ds_provider_tooltip_blocking";
        public const string UI_PROVIDER_TOOLTIP_HINT_KEY = "ae2ds_provider_tooltip_hint";

        public const string UI_PROVIDER_ERROR_UNKNOWN_KEY = "ae2ds_provider_error_unknown";

        public const string DEBUG_TEST_PATTERN_PROVIDER_KEY = "ae2ds_debug_test_pattern_provider";
        public const string DEBUG_DUMP_PROVIDERS_KEY = "ae2ds_debug_dump_providers";

        // crafting CPU
        // a crafting unit's content window has one component slot. Adjacent units and
        // accelerators in the same grid inventory form one CPU; the terminal's crafting/jobs pages
        // and the job engine are (not implemented here).

        public const string UI_CRAFTING_UNIT_WINDOW_HEADER_KEY = "ae2ds_crafting_unit_window_header";
        public const string UI_CRAFTING_UNIT_SLOT_LABEL_KEY = "ae2ds_crafting_unit_slot_label";
        public const string UI_CRAFTING_UNIT_STATUS_EMPTY_KEY = "ae2ds_crafting_unit_status_empty";
        public const string UI_CRAFTING_UNIT_STATUS_FORMAT_KEY = "ae2ds_crafting_unit_status_format";
        public const string UI_CRAFTING_UNIT_TOOLTIP_COMPONENT_KEY = "ae2ds_crafting_unit_tooltip_component";
        public const string UI_CRAFTING_UNIT_TOOLTIP_CAPACITY_KEY = "ae2ds_crafting_unit_tooltip_capacity";
        public const string UI_CRAFTING_UNIT_TOOLTIP_EMPTY_KEY = "ae2ds_crafting_unit_tooltip_empty";
        public const string UI_CRAFTING_UNIT_TOOLTIP_DISASSEMBLE_KEY = "ae2ds_crafting_unit_tooltip_disassemble";
        public const string UI_ACCELERATOR_TOOLTIP_KEY = "ae2ds_accelerator_tooltip";

        public const string DISASSEMBLY_REASON_CRAFTING_NO_COMPONENT_KEY =
            "ae2ds_disassembly_reason_crafting_no_component";
        public const string DISASSEMBLY_REASON_CPU_JOB_RUNNING_KEY = "ae2ds_disassembly_reason_cpu_job_running";

        public const string DEBUG_CRAFTING_CPU_TEST_KEY = "ae2ds_debug_crafting_cpu_test";

        // crafting jobs
        // Terminal 任务 page, the two-step craft window and the single-step job engine

        public const string UI_JOB_STATE_QUEUED_KEY = "ae2ds_job_state_queued";
        public const string UI_JOB_STATE_RUNNING_KEY = "ae2ds_job_state_running";
        public const string UI_JOB_STATE_DONE_KEY = "ae2ds_job_state_done";
        public const string UI_JOB_STATE_FAILED_KEY = "ae2ds_job_state_failed";
        public const string UI_JOB_STATE_CANCELLED_KEY = "ae2ds_job_state_cancelled";

        public const string UI_JOB_STATE_LABEL_KEY = "ae2ds_job_state_label";
        public const string UI_JOB_ERROR_LABEL_KEY = "ae2ds_job_error_label";
        public const string UI_JOB_PROGRESS_KEY = "ae2ds_job_progress";
        // remaining product units only. Inputs already sent to a provider machine are
        // never shown as pending work.
        public const string UI_JOB_REMAINING_KEY = "ae2ds_job_remaining";
        public const string UI_JOB_CPU_FORMAT_KEY = "ae2ds_job_cpu_format";
        public const string UI_JOB_CPU_STATUS_KEY = "ae2ds_job_cpu_status";
        public const string UI_JOB_ITEM_LINE_KEY = "ae2ds_job_item_line";
        public const string UI_JOB_TITLE_KEY = "ae2ds_job_title";
        public const string UI_JOB_LIST_EMPTY_KEY = "ae2ds_job_list_empty";
        public const string UI_JOB_CANCEL_KEY = "ae2ds_job_cancel";
        public const string UI_JOB_CLEAR_FINISHED_KEY = "ae2ds_job_clear_finished";
        public const string UI_JOB_REFRESH_KEY = "ae2ds_job_refresh";
        public const string UI_JOB_CLEARED_KEY = "ae2ds_job_cleared";
        public const string UI_JOB_CANCELLED_OK_KEY = "ae2ds_job_cancelled_ok";
        public const string UI_JOB_BLOCKED_HINT_KEY = "ae2ds_job_blocked_hint";
        public const string UI_JOB_SELECTED_KEY = "ae2ds_job_selected";
        public const string UI_JOB_SELECT_ITEM_KEY = "ae2ds_job_select_item";
        public const string UI_JOB_QUANTITY_LABEL_KEY = "ae2ds_job_quantity_label";
        public const string UI_JOB_SUBMIT_KEY = "ae2ds_job_submit";
        public const string UI_JOB_ACCEPTED_KEY = "ae2ds_job_accepted";
        public const string UI_JOB_NO_CRAFTABLE_KEY = "ae2ds_job_no_craftable";
        public const string UI_JOB_NO_CPU_HINT_KEY = "ae2ds_job_no_cpu_hint";
        public const string UI_JOB_PROCESSING_QUEUED_KEY = "ae2ds_job_processing_queued";

        public const string UI_JOB_ERROR_NO_SAVE_KEY = "ae2ds_job_error_no_save";
        public const string UI_JOB_ERROR_QTY_KEY = "ae2ds_job_error_qty";
        public const string UI_JOB_ERROR_NO_PATTERN_KEY = "ae2ds_job_error_no_pattern";
        public const string UI_JOB_ERROR_NO_CPU_KEY = "ae2ds_job_error_no_cpu";
        public const string UI_JOB_ERROR_CPU_FAILED_KEY = "ae2ds_job_error_cpu_failed";
        public const string UI_JOB_ERROR_CPU_BUSY_KEY = "ae2ds_job_error_cpu_busy";
        public const string UI_JOB_ERROR_CAPACITY_KEY = "ae2ds_job_error_capacity";
        public const string UI_JOB_ERROR_CAPACITY_RUN_KEY = "ae2ds_job_error_capacity_run";
        public const string UI_JOB_ERROR_WRITE_KEY = "ae2ds_job_error_write";
        public const string UI_JOB_ERROR_MISSING_KEY = "ae2ds_job_error_missing";
        public const string UI_JOB_ERROR_OUTPUT_BLOCKED_KEY = "ae2ds_job_error_output_blocked";
        public const string UI_JOB_ERROR_PATTERN_KEY = "ae2ds_job_error_pattern";
        public const string UI_JOB_ERROR_FLUID_KEY = "ae2ds_job_error_fluid";
        public const string UI_JOB_ERROR_RESTORE_KEY = "ae2ds_job_error_restore";
        public const string UI_JOB_ERROR_UNKNOWN_KEY = "ae2ds_job_error_unknown";
        public const string UI_JOB_ERROR_NO_PROVIDER_KEY = "ae2ds_job_error_no_provider";
        public const string UI_JOB_ERROR_PROVIDER_BUSY_KEY = "ae2ds_job_error_provider_busy";
        public const string UI_JOB_ERROR_PROVIDER_GONE_KEY = "ae2ds_job_error_provider_gone";
        public const string UI_JOB_ERROR_PROVIDER_NO_MACHINE_KEY = "ae2ds_job_error_provider_no_machine";
        public const string UI_JOB_ERROR_PROVIDER_INPUT_KEY = "ae2ds_job_error_provider_input";
        public const string UI_JOB_ERROR_PROVIDER_TIMEOUT_KEY = "ae2ds_job_error_provider_timeout";
        public const string UI_JOB_ERROR_PROVIDER_FAILED_KEY = "ae2ds_job_error_provider_failed";

        // Two-step craft window (opened from a 可合成 row in the storage list).
        public const string UI_JOB_PLAN_TITLE_KEY = "ae2ds_job_plan_title";
        public const string UI_JOB_PLAN_STEP1_KEY = "ae2ds_job_plan_step1";
        public const string UI_JOB_PLAN_STEP2_KEY = "ae2ds_job_plan_step2";
        public const string UI_JOB_PLAN_INPUT_KEY = "ae2ds_job_plan_input";
        public const string UI_JOB_PLAN_OUTPUT_KEY = "ae2ds_job_plan_output";
        public const string UI_JOB_PLAN_MISSING_KEY = "ae2ds_job_plan_missing";
        public const string UI_JOB_PLAN_CPUS_KEY = "ae2ds_job_plan_cpus";
        public const string UI_JOB_PLAN_CPU_OPTION_KEY = "ae2ds_job_plan_cpu_option";
        public const string UI_JOB_PLAN_NO_CPU_KEY = "ae2ds_job_plan_no_cpu";
        public const string UI_JOB_PLAN_CONFIRM_KEY = "ae2ds_job_plan_confirm";
        public const string UI_JOB_PLAN_CANCEL_KEY = "ae2ds_job_plan_cancel";
        public const string UI_JOB_PLAN_CLOSE_KEY = "ae2ds_job_plan_close";
        public const string UI_JOB_PLAN_RESULT_KEY = "ae2ds_job_plan_result";
        public const string UI_JOB_PLAN_STALE_KEY = "ae2ds_job_plan_stale";

        // recursive crafting
        public const int MaxPlanDepth = 16;
        public const int MaxPlanExpandedEntries = 100000;

        public const string UI_JOB_ERROR_CYCLE_KEY = "ae2ds_job_error_cycle";
        public const string UI_JOB_ERROR_TOO_DEEP_KEY = "ae2ds_job_error_too_deep";
        public const string UI_JOB_ERROR_TOO_LARGE_KEY = "ae2ds_job_error_too_large";
        public const string UI_JOB_PLAN_STEP2_TREE_KEY = "ae2ds_job_plan_step2_tree";
        public const string UI_JOB_PLAN_TREE_HEADER_KEY = "ae2ds_job_plan_tree_header";
        public const string UI_JOB_PLAN_TREE_NODE_KEY = "ae2ds_job_plan_tree_node";
        public const string UI_JOB_PLAN_TREE_MISSING_KEY = "ae2ds_job_plan_tree_missing";
        public const string UI_JOB_PLAN_BYPRODUCTS_KEY = "ae2ds_job_plan_byproducts";
        public const string UI_JOB_PLAN_PEAK_KEY = "ae2ds_job_plan_peak";
        public const string UI_JOB_STEP_LINE_KEY = "ae2ds_job_step_line";
        public const string UI_JOB_STEP_WAITING_KEY = "ae2ds_job_step_waiting";
        public const string UI_JOB_STEP_DONE_KEY = "ae2ds_job_step_done";
        public const string UI_JOB_KIND_CRAFTING_KEY = "ae2ds_job_kind_crafting";
        public const string UI_JOB_KIND_PROCESSING_KEY = "ae2ds_job_kind_processing";
        public const string DEBUG_RECURSIVE_CRAFTING_TEST_KEY = "ae2ds_debug_recursive_crafting_test";

        // config, power & acquisition
        public const string UI_POWER_OFFLINE_BANNER_KEY = "ae2ds_power_offline_banner";
        public const string UI_POWER_ONLINE_STATUS_KEY = "ae2ds_power_online_status";
        public const string UI_POWER_OFFLINE_ERROR_KEY = "ae2ds_power_offline_error";

        public const string UI_CFG_POWER_ENABLED_KEY = "ae2ds_cfg_power_enabled";
        public const string UI_CFG_POWER_ENABLED_TIP_KEY = "ae2ds_cfg_power_enabled_tip";
        public const string UI_CFG_USAGE_MULT_KEY = "ae2ds_cfg_usage_mult";
        public const string UI_CFG_USAGE_MULT_TIP_KEY = "ae2ds_cfg_usage_mult_tip";
        public const string UI_CFG_IMPORT_BUDGET_KEY = "ae2ds_cfg_import_budget";
        public const string UI_CFG_IMPORT_BUDGET_TIP_KEY = "ae2ds_cfg_import_budget_tip";
        public const string UI_CFG_EXPORT_BUDGET_KEY = "ae2ds_cfg_export_budget";
        public const string UI_CFG_EXPORT_BUDGET_TIP_KEY = "ae2ds_cfg_export_budget_tip";
        public const string UI_CFG_PROVIDER_TIMEOUT_KEY = "ae2ds_cfg_provider_timeout";
        public const string UI_CFG_PROVIDER_TIMEOUT_TIP_KEY = "ae2ds_cfg_provider_timeout_tip";
        public const string UI_CFG_MAX_JOB_ITEMS_KEY = "ae2ds_cfg_max_job_items";
        public const string UI_CFG_MAX_JOB_ITEMS_TIP_KEY = "ae2ds_cfg_max_job_items_tip";
        public const string UI_CFG_DEBUG_LOGS_KEY = "ae2ds_cfg_debug_logs";
        public const string UI_CFG_DEBUG_LOGS_TIP_KEY = "ae2ds_cfg_debug_logs_tip";
        public const string DEBUG_PHASE10_TEST_KEY = "ae2ds_debug_phase10_test";

        public const string DEBUG_CRAFTING_JOB_TEST_KEY = "ae2ds_debug_crafting_job_test";

        // storage bus window
        public const string UI_BUS_WINDOW_TITLE_KEY = "ae2ds_bus_window_title";
        public const string UI_BUS_WINDOW_TITLE_IMPORT_KEY = "ae2ds_bus_window_title_import";
        public const string UI_BUS_WINDOW_TITLE_EXPORT_KEY = "ae2ds_bus_window_title_export";
        public const string UI_BUS_WINDOW_TITLE_FLUID_IMPORT_KEY = "ae2ds_bus_window_title_fluid_import";
        public const string UI_BUS_WINDOW_TITLE_FLUID_EXPORT_KEY = "ae2ds_bus_window_title_fluid_export";
        public const string UI_BUS_BUDGET_LABEL_KEY = "ae2ds_bus_budget_label";
        public const string UI_BUS_BUDGET_INVALID_KEY = "ae2ds_bus_budget_invalid";
        public const string UI_BUS_TOOLTIP_HINT_KEY = "ae2ds_bus_tooltip_hint";
        public const string UI_BUS_TOOLTIP_IMPORT_KEY = "ae2ds_bus_tooltip_import";
        public const string UI_BUS_TOOLTIP_FLUID_IMPORT_KEY = "ae2ds_bus_tooltip_fluid_import";
        public const string UI_BUS_TOOLTIP_FLUID_EXPORT_KEY = "ae2ds_bus_tooltip_fluid_export";
        public const string UI_BUS_TRANSFER_MODE_LABEL_KEY = "ae2ds_bus_transfer_mode_label";
        public const string UI_BUS_TRANSFER_TRAVERSE_KEY = "ae2ds_bus_transfer_traverse";
        public const string UI_BUS_TRANSFER_CYCLE_KEY = "ae2ds_bus_transfer_cycle";
        public const string UI_BUS_MARKED_LABEL_KEY = "ae2ds_bus_marked_label";
        public const string UI_BUS_MARKED_FLUID_LABEL_KEY = "ae2ds_bus_marked_fluid_label";
        public const string UI_BUS_MARKED_EMPTY_KEY = "ae2ds_bus_marked_empty";
        public const string UI_BUS_MARKED_FULL_KEY = "ae2ds_bus_marked_full";
        public const string UI_BUS_MARKED_QTY_UNIT_KEY = "ae2ds_bus_marked_qty_unit";
        public const string UI_BUS_MARKED_QTY_ML_KEY = "ae2ds_bus_marked_qty_ml";
        public const string UI_BUS_ADD_FLUID_KEY = "ae2ds_bus_add_fluid";
        public const string UI_BUS_PICK_FLUID_KEY = "ae2ds_bus_pick_fluid";
        public const string UI_BUS_PICK_FLUID_HINT_KEY = "ae2ds_bus_pick_fluid_hint";
        public const string UI_BUS_RUN_NOW_KEY = "ae2ds_bus_run_now";
        public const string UI_BUS_RUN_DONE_KEY = "ae2ds_bus_run_done";
        public const string UI_BUS_RUN_FLUID_DONE_KEY = "ae2ds_bus_run_fluid_done";
        public const string UI_BUS_STATUS_FLUIDS_KEY = "ae2ds_bus_status_fluids";
        public const string UI_BUS_TICK_HINT_KEY = "ae2ds_bus_tick_hint";

        // Alien Technology Wild Advanced upgrade & Houraisan Kaguya merchant.
        public const string UPGRADE_ALIEN_TECH_TITLE_KEY = "ae2ds_upgrade_alien_tech_title";
        public const string UPGRADE_ALIEN_TECH_DESC_KEY = "ae2ds_upgrade_alien_tech_desc";
        public const string SERVICE_KAGUYA_NAME_KEY = "ae2ds_service_kaguya_name";
        public const string CLIENT_KAGUYA_NAME_KEY = "ae2ds_kaguya_name";
        public const string CLIENT_KAGUYA_DIALOG_1_KEY = "ae2ds_kaguya_dialog_1";
        public const string CLIENT_KAGUYA_DIALOG_2_KEY = "ae2ds_kaguya_dialog_2";
        public const string UI_BUS_TARGET_LABEL_KEY = "ae2ds_bus_target_label";
        public const string UI_BUS_TARGET_UNKNOWN_KEY = "ae2ds_bus_target_unknown";
        public const string UI_BUS_PRIORITY_LABEL_KEY = "ae2ds_bus_priority_label";
        public const string UI_BUS_PRIORITY_INVALID_KEY = "ae2ds_bus_priority_invalid";
        public const string UI_BUS_MODE_LABEL_KEY = "ae2ds_bus_mode_label";
        public const string UI_BUS_MODE_READ_WRITE_KEY = "ae2ds_bus_mode_read_write";
        public const string UI_BUS_MODE_READ_ONLY_KEY = "ae2ds_bus_mode_read_only";
        public const string UI_BUS_MODE_WRITE_ONLY_KEY = "ae2ds_bus_mode_write_only";
        public const string UI_BUS_FILTER_MODE_LABEL_KEY = "ae2ds_bus_filter_mode_label";
        public const string UI_BUS_FILTER_ALL_KEY = "ae2ds_bus_filter_all";
        public const string UI_BUS_FILTER_ALLOW_KEY = "ae2ds_bus_filter_allow";
        public const string UI_BUS_FILTER_BLOCK_KEY = "ae2ds_bus_filter_block";
        public const string UI_BUS_FILTERS_LABEL_KEY = "ae2ds_bus_filters_label";
        public const string UI_BUS_FILTER_EMPTY_KEY = "ae2ds_bus_filter_empty";
        public const string UI_BUS_FILTER_REMOVE_KEY = "ae2ds_bus_filter_remove";
        public const string UI_BUS_PICK_KEY = "ae2ds_bus_pick";
        public const string UI_BUS_PICK_HINT_KEY = "ae2ds_bus_pick_hint";
        public const string UI_BUS_PICK_ADDED_KEY = "ae2ds_bus_pick_added";
        public const string UI_BUS_PICK_NONE_KEY = "ae2ds_bus_pick_none";
        public const string UI_BUS_PICK_CANCELLED_KEY = "ae2ds_bus_pick_cancelled";
        public const string UI_BUS_STATUS_LABEL_KEY = "ae2ds_bus_status_label";
        public const string UI_BUS_STATUS_CONNECTED_KEY = "ae2ds_bus_status_connected";
        public const string UI_BUS_STATUS_DISCONNECTED_KEY = "ae2ds_bus_status_disconnected";
        public const string UI_BUS_STATUS_ITEMS_KEY = "ae2ds_bus_status_items";
        public const string UI_BUS_SAVE_KEY = "ae2ds_bus_save";
        public const string UI_BUS_CANCEL_KEY = "ae2ds_bus_cancel";
        public const string UI_BUS_SAVED_KEY = "ae2ds_bus_saved";
        public const string UI_BUS_MISSING_BUS_KEY = "ae2ds_bus_missing_bus";

        // Target display names (key suffix is the target id).
        public const string UI_BUS_TARGET_PARENT_KEY = "ae2ds_bus_target_parent";
        public const string UI_BUS_TARGET_FRONT_COUNTER_KEY = "ae2ds_bus_target_front_counter";
        public const string UI_BUS_TARGET_BACK_COUNTER_KEY = "ae2ds_bus_target_back_counter";
        public const string UI_BUS_TARGET_BACK_COUNTER_EXTRA_KEY = "ae2ds_bus_target_back_counter_extra";
        public const string UI_BUS_TARGET_DISPLAY_CASE_KEY = "ae2ds_bus_target_display_case";
        public const string UI_BUS_TARGET_PLAYER_INVENTORY_KEY = "ae2ds_bus_target_player_inventory";
        public const string UI_BUS_TARGET_HIDDEN_KEY = "ae2ds_bus_target_hidden";
        public const string UI_BUS_TARGET_AFTERHOUR_KEY = "ae2ds_bus_target_afterhour";
        public const string UI_BUS_TARGET_HIRELING_KEY = "ae2ds_bus_target_hireling";
        public const string UI_BUS_TARGET_VENDING_MACHINE_KEY = "ae2ds_bus_target_vending_machine";
        public const string UI_BUS_TARGET_VENDING_FOUNTAIN_KEY = "ae2ds_bus_target_vending_fountain";
        public const string UI_BUS_TARGET_SOLD_KEY = "ae2ds_bus_target_sold";
        public const string UI_BUS_TARGET_TRASH_KEY = "ae2ds_bus_target_trash";

        // Target-resolution failure reasons; shown in the status line, never raw prose.
        public const string UI_BUS_ERROR_NO_PARENT_KEY = "ae2ds_bus_error_no_parent";
        public const string UI_BUS_ERROR_NO_TARGET_KEY = "ae2ds_bus_error_no_target";
        public const string UI_BUS_ERROR_AE2_PART_KEY = "ae2ds_bus_error_ae2_part";
        public const string UI_BUS_ERROR_NO_INVENTORY_KEY = "ae2ds_bus_error_no_inventory";
        public const string UI_BUS_ERROR_SELF_KEY = "ae2ds_bus_error_self";

        public const string DEBUG_STORAGE_BUS_TEST_KEY = "ae2ds_debug_storage_bus_test";

        // import/export bus + nightly tick commands.
        public const string DEBUG_IMPORT_EXPORT_TEST_KEY = "ae2ds_debug_import_export_test";
        public const string DEBUG_RUN_NIGHT_TICK_KEY = "ae2ds_debug_run_night_tick";
        public const string DEBUG_DUMP_BUS_STATE_KEY = "ae2ds_debug_dump_bus_state";
        public const string BUS_KIND_STORAGE = "storage";
        public const string BUS_KIND_IMPORT = "import";
        public const string BUS_KIND_EXPORT = "export";
        public const string BUS_KIND_FLUID_IMPORT = "fluid_import";
        public const string BUS_KIND_FLUID_EXPORT = "fluid_export";

        /// <summary>Identifier suffix after the "ae2_deepspace." prefix, used as the localization slug.</summary>
        public static string ItemSlug(string identifier)
        {
            string prefix = MOD_ID + ".";
            return identifier.StartsWith(prefix, StringComparison.Ordinal)
                ? identifier.Substring(prefix.Length)
                : identifier;
        }

        public static string ItemNameKey(string identifier) => "ae2ds_item_" + ItemSlug(identifier) + "_name";

        public static string ItemDescriptionKey(string identifier) => "ae2ds_item_" + ItemSlug(identifier) + "_desc";

        public static string ItemFlavorKey(string identifier) => "ae2ds_item_" + ItemSlug(identifier) + "_flavor";
    }
}
