// mod configuration .
//
// Exposes the documented gameplay settings through the game's ModConfig panel
// * power_enabled (bool, default false for smooth migration, toggleable in Mod Config;
// see & )
// * usage_multiplier (float, default 1.0, range 0.0..10.0)
// * import_budget (int, default 256, range 1..4096)
// * export_budget (int, default 256, range 1..4096)
// * provider_timeout_days (int, default 30, range 1..365)
// * max_job_items (int, default 100000, range 1024..1000000)
// * enable_debug_logs (bool, default false)
//
// All getters are safe before Initialize and in unit/self-test contexts (returning defaults), and
// test seams allow temporarily overriding values inside a try/finally block without mutating the
// player's saved config file.
using System;

namespace AE2DeepSpace.Core
{
    public static class Ae2Config
    {
        private const string SectionNetwork = "ME Network";
        private const string SectionAutomation = "Automation & Crafting";

        private static ConfigEntry<bool> powerEnabled;
        private static ConfigEntry<float> usageMultiplier;
        private static ConfigEntry<int> importBudget;
        private static ConfigEntry<int> exportBudget;
        private static ConfigEntry<int> providerTimeoutDays;
        private static ConfigEntry<int> maxJobItems;
        private static ConfigEntry<bool> enableDebugLogs;
        private static bool initialized;

        // Deterministic test overrides (never persisted, cleared in test finally).
        internal static bool? PowerEnabledOverride;
        internal static float? UsageMultiplierOverride;
        internal static int? ProviderTimeoutOverride;
        internal static int? MaxJobItemsOverride;

        public static void Initialize(string modId)
        {
            if (initialized)
            {
                return;
            }

            initialized = true;
            if (string.IsNullOrEmpty(modId))
            {
                return;
            }

            try
            {
                ModConfig config = ModHelper.GetConfig(modId);
                if (config == null)
                {
                    return;
                }

                powerEnabled = config.Define("power_enabled", true, SectionNetwork,
                    () => L(Ae2.UI_CFG_POWER_ENABLED_KEY),
                    tooltip: () => L(Ae2.UI_CFG_POWER_ENABLED_TIP_KEY));

                usageMultiplier = config.Define("usage_multiplier", 1.0f, SectionNetwork,
                    () => L(Ae2.UI_CFG_USAGE_MULT_KEY), min: 0.0f, max: 10.0f,
                    tooltip: () => L(Ae2.UI_CFG_USAGE_MULT_TIP_KEY));

                importBudget = config.Define("import_budget", Ae2.DefaultBusBudget, SectionAutomation,
                    () => L(Ae2.UI_CFG_IMPORT_BUDGET_KEY), min: 1, max: 4096,
                    tooltip: () => L(Ae2.UI_CFG_IMPORT_BUDGET_TIP_KEY));

                exportBudget = config.Define("export_budget", Ae2.DefaultBusBudget, SectionAutomation,
                    () => L(Ae2.UI_CFG_EXPORT_BUDGET_KEY), min: 1, max: 4096,
                    tooltip: () => L(Ae2.UI_CFG_EXPORT_BUDGET_TIP_KEY));

                providerTimeoutDays = config.Define("provider_timeout_days", Ae2.ProviderTimeoutDays,
                    SectionAutomation, () => L(Ae2.UI_CFG_PROVIDER_TIMEOUT_KEY), min: 1, max: 365,
                    tooltip: () => L(Ae2.UI_CFG_PROVIDER_TIMEOUT_TIP_KEY));

                maxJobItems = config.Define("max_job_items", Ae2.MaxPlanExpandedEntries,
                    SectionAutomation, () => L(Ae2.UI_CFG_MAX_JOB_ITEMS_KEY), min: 1024, max: 1000000,
                    tooltip: () => L(Ae2.UI_CFG_MAX_JOB_ITEMS_TIP_KEY));

                enableDebugLogs = config.Define("enable_debug_logs", false, SectionAutomation,
                    () => L(Ae2.UI_CFG_DEBUG_LOGS_KEY),
                    tooltip: () => L(Ae2.UI_CFG_DEBUG_LOGS_TIP_KEY));
            }
            catch (Exception)
            {
                // ModConfig may be unavailable in restricted harnesses; defaults stay active.
                powerEnabled = null;
                usageMultiplier = null;
                importBudget = null;
                exportBudget = null;
                providerTimeoutDays = null;
                maxJobItems = null;
                enableDebugLogs = null;
            }
        }

        public static bool PowerEnabled
        {
            get
            {
                if (PowerEnabledOverride.HasValue)
                {
                    return PowerEnabledOverride.Value;
                }

                try
                {
                    return powerEnabled != null ? powerEnabled.Value : true;
                }
                catch (Exception)
                {
                    return true;
                }
            }
        }

        public static float UsageMultiplier
        {
            get
            {
                if (UsageMultiplierOverride.HasValue)
                {
                    return Math.Max(0f, UsageMultiplierOverride.Value);
                }

                try
                {
                    float val = usageMultiplier != null ? usageMultiplier.Value : 1.0f;
                    return val < 0f ? 0f : (val > 10f ? 10f : val);
                }
                catch (Exception)
                {
                    return 1.0f;
                }
            }
        }

        public static int ImportBudget
        {
            get
            {
                try
                {
                    int val = importBudget != null ? importBudget.Value : Ae2.DefaultBusBudget;
                    return Clamp(val, 1, 4096);
                }
                catch (Exception)
                {
                    return Ae2.DefaultBusBudget;
                }
            }
        }

        public static int ExportBudget
        {
            get
            {
                try
                {
                    int val = exportBudget != null ? exportBudget.Value : Ae2.DefaultBusBudget;
                    return Clamp(val, 1, 4096);
                }
                catch (Exception)
                {
                    return Ae2.DefaultBusBudget;
                }
            }
        }

        public static int ProviderTimeoutDays
        {
            get
            {
                if (ProviderTimeoutOverride.HasValue)
                {
                    return Clamp(ProviderTimeoutOverride.Value, 1, 365);
                }

                try
                {
                    int val = providerTimeoutDays != null ? providerTimeoutDays.Value : Ae2.ProviderTimeoutDays;
                    return Clamp(val, 1, 365);
                }
                catch (Exception)
                {
                    return Ae2.ProviderTimeoutDays;
                }
            }
        }

        public static int MaxJobItems
        {
            get
            {
                if (MaxJobItemsOverride.HasValue)
                {
                    return Clamp(MaxJobItemsOverride.Value, 1024, 1000000);
                }

                try
                {
                    int val = maxJobItems != null ? maxJobItems.Value : Ae2.MaxPlanExpandedEntries;
                    return Clamp(val, 1024, 1000000);
                }
                catch (Exception)
                {
                    return Ae2.MaxPlanExpandedEntries;
                }
            }
        }

        public static bool EnableDebugLogs
        {
            get
            {
                try
                {
                    return enableDebugLogs != null && enableDebugLogs.Value;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        internal static void ClearOverrides()
        {
            PowerEnabledOverride = null;
            UsageMultiplierOverride = null;
            ProviderTimeoutOverride = null;
            MaxJobItemsOverride = null;
        }

        private static int Clamp(int value, int min, int max)
        {
            return value < min ? min : (value > max ? max : value);
        }

        private static string L(string key)
        {
            try
            {
                return ModHelper.GetLocalized(Ae2.MOD_ID, key);
            }
            catch (Exception)
            {
                return key;
            }
        }
    }
}
