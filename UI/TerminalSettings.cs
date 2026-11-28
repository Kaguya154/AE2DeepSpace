// persisted terminal preferences (filter / sort / order / length).
//
// Preferred backend: ModHelper.GetConfig(manifest.ID) -> ModConfig.Define<int>(...) (ModConfig API in
// decompile 230083+, Define(int) 230086-230106, ConfigEntry<int>.Value 230306, Set saves via
// ModConfig.Save 230183). The guide says to define entries in Init/OnEnable and that Define returns
// the already-loaded saved value. Labels are Func<string>, evaluated when the mod config panel opens,
// so ModHelper.GetLocalized is safe there even though Init runs before localization.
//
// Fallback: UnityEngine.PlayerPrefs with keys namespaced "ae2_deepspace.terminal.*" (explicitly
// allowed by the 3B-2 brief). Values are ints; Filter 0..2, Sort 0..2, Order 0..1, Length 0..4.
//
// The terminal calls Initialize from ModEntry.Init, reads the values once in Open before building,
// and writes them on every top-bar change. No settings are applied twice.
using System;
using AE2DeepSpace.Core;
using UnityEngine;

namespace AE2DeepSpace.UI
{
    public static class TerminalSettings
    {
        private const string Section = "ME Terminal";
        private const string PrefFilter = "ae2_deepspace.terminal.filter";
        private const string PrefSort = "ae2_deepspace.terminal.sort";
        private const string PrefOrder = "ae2_deepspace.terminal.order";
        private const string PrefLength = "ae2_deepspace.terminal.length";

        private static ConfigEntry<int> filter;
        private static ConfigEntry<int> sort;
        private static ConfigEntry<int> order;
        private static ConfigEntry<int> length;
        private static bool initialized;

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

                filter = config.Define("terminal_filter", 0, Section,
                    () => L(Ae2.UI_SETTING_FILTER_KEY), min: 0, max: 2,
                    tooltip: () => L(Ae2.UI_SETTING_FILTER_TOOLTIP_KEY));
                sort = config.Define("terminal_sort", 0, Section,
                    () => L(Ae2.UI_SETTING_SORT_KEY), min: 0, max: 2,
                    tooltip: () => L(Ae2.UI_SETTING_SORT_TOOLTIP_KEY));
                order = config.Define("terminal_order", 0, Section,
                    () => L(Ae2.UI_SETTING_ORDER_KEY), min: 0, max: 1,
                    tooltip: () => L(Ae2.UI_SETTING_ORDER_TOOLTIP_KEY));
                length = config.Define("terminal_length", 2, Section,
                    () => L(Ae2.UI_SETTING_LENGTH_KEY), min: 0, max: 4,
                    tooltip: () => L(Ae2.UI_SETTING_LENGTH_TOOLTIP_KEY));
            }
            catch (Exception)
            {
                // ModConfig is unavailable in some restricted builds; PlayerPrefs remains the fallback.
                filter = null;
                sort = null;
                order = null;
                length = null;
            }
        }

        public static int Filter
        {
            get => Get(filter, PrefFilter, 0, 2, 0);
            set => Set(filter, PrefFilter, value, 0, 2);
        }

        public static int Sort
        {
            get => Get(sort, PrefSort, 0, 2, 0);
            set => Set(sort, PrefSort, value, 0, 2);
        }

        public static int Order
        {
            get => Get(order, PrefOrder, 0, 1, 0);
            set => Set(order, PrefOrder, value, 0, 1);
        }

        public static int Length
        {
            get => Get(length, PrefLength, 0, 4, 2);
            set => Set(length, PrefLength, value, 0, 4);
        }

        private static int Get(ConfigEntry<int> entry, string prefKey, int min, int max, int fallback)
        {
            try
            {
                int value = entry != null ? entry.Value : PlayerPrefs.GetInt(prefKey, fallback);
                return value < min ? min : (value > max ? max : value);
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        private static void Set(ConfigEntry<int> entry, string prefKey, int value, int min, int max)
        {
            if (value < min)
            {
                value = min;
            }
            else if (value > max)
            {
                value = max;
            }

            try
            {
                if (entry != null)
                {
                    entry.Set(value);
                }
                else
                {
                    PlayerPrefs.SetInt(prefKey, value);
                    PlayerPrefs.Save();
                }
            }
            catch (Exception)
            {
                // Persistence must never break a terminal button.
            }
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
