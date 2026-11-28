// TMP script-font + redundant-assignment fixes for CustomUI text.
//
// Every label/button/toggle/header/warning added through CustomUIBuilder funnels into
// CustomUIElement.SetText, which assigns text.text directly without swapping the prefab's
// OfficeCodePro font for a CJK-capable one. The mod's 任务 page rebuilds its rows from Chinese
// strings and its status labels are refreshed by the ticker, so that font mismatch produced
// thousands of TMP missing-glyph warnings.
//
// The prefix below (1) applies the game's ScriptFontSwap.FontForText mapping before the text is
// assigned, so TMP never builds a CJK mesh with OfficeCodePro, and (2) skips the assignment when
// the string is already identical, which stops the per-tick re-application and its layout churn.
// The postfixes cover the CustomUI text paths that bypass SetText: AddInput placeholders,
// dropdown captions/items, tab headers, and CustomUIWindow.SetTitle.
//
// The mod loader applies [HarmonyPatch] classes automatically (see Patches/ScrewdriverPatch.cs).
using System;
using System.Collections.Generic;
using AE2DeepSpace.UI;
using HarmonyLib;
using TMPro;

namespace AE2DeepSpace.Patches
{
    [HarmonyPatch(typeof(CustomUIElement), nameof(CustomUIElement.SetText))]
    public static class CustomUISetTextFontPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(CustomUIElement __instance, string value,
            ref CustomUIElement __result)
        {
            if (__instance == null)
            {
                return true;
            }

            // Never let font handling break a game/mod UI text assignment.
            try
            {
                // Font first: even a brand-new label gets the right font before its text is assigned.
                UiText.ApplyFont(__instance.text, value, ElementName(__instance));

                if (__instance.text == null)
                {
                    return true;
                }

                string current = __instance.text.text ?? string.Empty;
                string next = value ?? string.Empty;
                if (!string.Equals(current, next, StringComparison.Ordinal))
                {
                    return true;
                }

                // Same text: do not re-apply it. SetText returns the element, so preserve the chain.
                __result = __instance;
                return false;
            }
            catch (Exception)
            {
                return true;
            }
        }

        // Prefer a stable name from the element id; fall back to the prefab root name.
        private static string ElementName(CustomUIElement element)
        {
            if (!string.IsNullOrEmpty(element.id))
            {
                return element.id;
            }

            return element.root != null ? element.root.name : "label";
        }
    }

    [HarmonyPatch(typeof(CustomUIBuilder), nameof(CustomUIBuilder.AddInput))]
    public static class CustomUIAddInputFontPatch
    {
        [HarmonyPostfix]
        private static void Postfix(CustomUIBuilder __instance)
        {
            if (__instance == null)
            {
                return;
            }

            try
            {
                UiText.FixInputPlaceholder(__instance.Last);
            }
            catch (Exception)
            {
                // Font handling must never break UI construction.
            }
        }
    }

    [HarmonyPatch(typeof(CustomUIBuilder), nameof(CustomUIBuilder.AddDropdown))]
    public static class CustomUIAddDropdownFontPatch
    {
        [HarmonyPostfix]
        private static void Postfix(CustomUIBuilder __instance, IList<string> options)
        {
            if (__instance == null)
            {
                return;
            }

            try
            {
                UiText.FixDropdown(__instance.Last, options);
            }
            catch (Exception)
            {
                // Font handling must never break UI construction.
            }
        }
    }

    [HarmonyPatch(typeof(CustomUIBuilder), nameof(CustomUIBuilder.BeginTab))]
    public static class CustomUIBeginTabFontPatch
    {
        [HarmonyPostfix]
        private static void Postfix(CustomUIBuilder __instance, string tabName)
        {
            if (__instance == null || string.IsNullOrEmpty(tabName))
            {
                return;
            }

            // BeginTab assigns the caption directly on the spawned header button:
            // tab_pages/<page> -> tabs -> tab_bar. Locate the header by its caption.
            try
            {
                UnityEngine.RectTransform page = __instance.CurrentContainer;
                if (page == null || page.parent == null || page.parent.parent == null)
                {
                    return;
                }

                UnityEngine.Transform bar = page.parent.parent.Find("tab_bar");
                if (bar == null)
                {
                    return;
                }

                TMP_Text[] texts = bar.GetComponentsInChildren<TMP_Text>(true);
                for (int i = 0; i < texts.Length; i++)
                {
                    TMP_Text text = texts[i];
                    if (text == null ||
                        !string.Equals(text.text, tabName, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    UiText.ApplyFont(text, tabName, "tab " + tabName);
                }
            }
            catch (Exception)
            {
                // Font handling must never break UI construction.
            }
        }
    }

    [HarmonyPatch(typeof(CustomUIWindow), nameof(CustomUIWindow.SetTitle))]
    public static class CustomUIWindowTitleFontPatch
    {
        [HarmonyPostfix]
        private static void Postfix(CustomUIWindow __instance, string title)
        {
            try
            {
                UiText.ApplyWindowTitle(__instance, title);
            }
            catch (Exception)
            {
                // Font handling must never break UI construction.
            }
        }
    }

    [HarmonyPatch(typeof(CustomUIBuilder), nameof(CustomUIBuilder.Show))]
    public static class CustomUIShowFontAuditPatch
    {
        [HarmonyPostfix]
        private static void Postfix(CustomUIBuilder __instance)
        {
            try
            {
                CustomUIWindow handle = __instance != null ? __instance.Handle : null;
                if (handle != null && handle.root != null)
                {
                    UiText.AuditFonts(handle.root.transform, "window:" + handle.id);
                }
            }
            catch (Exception)
            {
                // Font auditing is diagnostic only.
            }
        }
    }
}
