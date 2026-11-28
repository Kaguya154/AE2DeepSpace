// TMP script-font helper for every text component the mod creates or updates.
//
// CustomUI instantiates labels, buttons, toggles, tab headers, dropdowns, input placeholders and
// window titles from prefabs whose font is OfficeCodePro-Regular SDF, which has no CJK glyphs.
// Setting a localized Chinese string on such a TMP makes it emit "The character with Unicode value
// was not found" warnings every time TMP rebuilds the mesh. The game itself solves this with
// ScriptFontSwap.FontForText (Assembly-CSharp 25846): it maps the script of the string to the
// loaded font asset (simplified Chinese / Japanese / Korean) and leaves Latin-only text on the
// prefab font. This helper applies that mapping before the text is assigned, remembers which
// element kinds were still on OfficeCodePro, and logs each such element once so a missed component
// can be found in a single run.
//
// No GameItem/GameInventory reference is held here; only TMP components and strings.
using System;
using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;

namespace AE2DeepSpace.UI
{
    internal static class UiText
    {
        // Manifest-scoped log, assigned by ModEntry.Init. Null-safe at every call site.
        internal static ModLog Log;

        // Element names already reported as still using a non-CJK font. Diagnostics only.
        private static readonly HashSet<string> WarnedElements =
            new HashSet<string>(StringComparer.Ordinal);

        // Cached list of the game's script font assets (simplified Chinese, Japanese, Korean).
        // Rebuilt if FontLoader changes or a cached asset is destroyed by a scene unload.
        private static List<TMP_FontAsset> scriptFonts;

        // One-time Unity log listener that reports the first remaining missing-glyph warning.
        private static bool logHookInstalled;
        private static int glyphMissWarnings;

        /// <summary>
        /// True when the string contains a character that OfficeCodePro cannot render (Han, kana,
        /// hangul, CJK punctuation or fullwidth forms). Mirrors the ranges in ScriptFontSwap.
        /// </summary>
        internal static bool HasScriptText(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return false;
            }

            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c >= '　' && c <= 'ヿ') return true; // CJK punctuation + kana
                if (c >= '㄰' && c <= '㆏') return true; // hangul compatibility jamo
                if (c >= '㐀' && c <= '䶿') return true; // CJK extension A
                if (c >= '一' && c <= '鿿') return true; // CJK unified ideographs
                if (c >= '가' && c <= '힯') return true; // hangul syllables
                if (c >= '豈' && c <= '﫿') return true; // CJK compatibility ideographs
                if (c >= '＀' && c <= '￯') return true; // fullwidth forms
                if (char.IsSurrogate(c)) return true; // supplementary
            }

            return false;
        }

        /// <summary>
        /// Assigns the game's script-aware font for <paramref name="value"/> when it needs one.
        /// Latin-only text keeps the prefab font. Logs once per element name when the text still
        /// ends up on OfficeCodePro (i.e. FontForText could not resolve a script font).
        /// </summary>
        internal static void ApplyFont(TMP_Text text, string value, string elementName)
        {
            if (text == null || !HasScriptText(value))
            {
                return;
            }

            // Global safety net: a shared prefab font may also be used by TMP components we never
            // touch (tooltips, game-created labels). Script fallbacks on the asset itself make TMP
            // resolve CJK glyphs even when our per-text assignment path is bypassed.
            EnsureFontFallbacks(text.font);

            TMP_FontAsset font = ScriptFontSwap.FontForText(value);
            if (font == null && FontLoader.Instance != null)
            {
                // Last resort: FontLoader is up but the script-specific asset was not loaded. Noto
                // Sans still covers Han on most builds; better than OfficeCodePro's boxes.
                font = FontLoader.Instance.notoSans;
            }

            if (font != null && text.font != font)
            {
                text.font = font;
            }

            if (text.font == null || string.IsNullOrEmpty(text.font.name) ||
                text.font.name.IndexOf("OfficeCodePro", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return;
            }

            string name = string.IsNullOrEmpty(elementName) ? "unnamed" : elementName;
            if (WarnedElements.Add(name))
            {
                Log?.Log("TMP font check: element '" + name + "' still uses '" + text.font.name +
                    "' for script text; CJK glyphs may be missing");
            }
        }

        /// <summary>
        /// Sets a TMP's text only when it actually changed, applying the script font first so TMP
        /// never builds a mesh with the wrong font. Used for direct TMP writes that bypass
        /// CustomUIElement.SetText (e.g. the terminal's cell count labels).
        /// </summary>
        internal static void Set(TMP_Text text, string value, string elementName)
        {
            if (text == null)
            {
                return;
            }

            ApplyFont(text, value, elementName);
            if (!string.Equals(text.text ?? string.Empty, value ?? string.Empty, StringComparison.Ordinal))
            {
                text.text = value;
            }
        }

        /// <summary>Applies the script font of <paramref name="hint"/> to every TMP under a root.</summary>
        internal static void ApplyFontToTree(Transform root, string hint, string elementName)
        {
            if (root == null || !HasScriptText(hint))
            {
                return;
            }

            TMP_Text[] texts = root.GetComponentsInChildren<TMP_Text>(true);
            for (int i = 0; i < texts.Length; i++)
            {
                ApplyFont(texts[i], hint, elementName);
            }
        }

        /// <summary>
        /// Input placeholders are assigned by CustomUIBuilder.AddInput directly on the TMP, not via
        /// CustomUIElement.SetText, so the SetText patch cannot see them.
        /// </summary>
        internal static void FixInputPlaceholder(CustomUIElement element)
        {
            if (element == null || element.input == null)
            {
                return;
            }

            if (element.input.placeholder is TMP_Text placeholder)
            {
                ApplyFont(placeholder, placeholder.text, "input placeholder");
            }
        }

        /// <summary>
        /// Dropdown captions and their template item labels are created and filled by TMP_Dropdown
        /// without going through SetText. The options list is the reliable script hint (the caption
        /// only holds the selected entry).
        /// </summary>
        internal static void FixDropdown(CustomUIElement element, IList<string> options)
        {
            if (element == null || element.root == null || element.dropdown == null ||
                options == null || options.Count == 0)
            {
                return;
            }

            StringBuilder hint = new StringBuilder();
            for (int i = 0; i < options.Count; i++)
            {
                hint.Append(options[i]);
            }

            string text = hint.ToString();
            TMP_Dropdown dropdown = element.dropdown;
            TMP_Text caption = dropdown.captionText;
            if (caption != null)
            {
                ApplyFont(caption, text, "dropdown caption");
            }

            TMP_Text item = dropdown.itemText;
            if (item != null)
            {
                ApplyFont(item, text, "dropdown item");
            }

            // Template clones inherit the font of the template's label.
            ApplyFontToTree(element.root.transform, text, "dropdown");
        }

        /// <summary>Window titles are assigned by CustomUIWindow.SetTitle outside SetText.</summary>
        internal static void ApplyWindowTitle(CustomUIWindow window, string title)
        {
            if (window == null || window.frame == null || window.frame.titleText == null)
            {
                return;
            }

            ApplyFont(window.frame.titleText, title, "window title");
        }

        // global fallback tables
        //
        // The per-text assignment above only helps components whose text assignment we intercept.
        // A TMP prefab instantiated elsewhere (the CustomUI tooltip is one example) assigns directly
        // and keeps emitting missing-glyph warnings. TMP consults a font asset's
        // fallbackFontAssetTable when a glyph is absent, so appending the game's Chinese/Japanese/
        // Korean fonts to the shared OfficeCodePro asset removes the warnings for every component
        // that uses that asset, regardless of how its string was set. Verified against the shipped
        // TMP build (TMP 1.4.0): `public List<TMP_FontAsset> fallbackFontAssetTable { get; set; }`
        // and `TMP_Settings.fallbackFontAssets` (global list consulted by HasCharacter).

        /// <summary>
        /// Appends simplified Chinese, Japanese and Korean font assets as fallbacks to every font the
        /// CustomUI stack uses. Idempotent; safe to call from both asset-load and game-load hooks.
        /// Logs each font asset it actually changes with its fallback count before and after.
        /// </summary>
        internal static void InstallScriptFallbacks()
        {
            try
            {
                List<TMP_FontAsset> scripts = ScriptFonts();
                if (scripts.Count == 0)
                {
                    return;
                }

                int patched = 0;
                FontLoader loader = FontLoader.Instance;
                if (loader != null)
                {
                    if (EnsureFontFallbacks(loader.westernFont)) patched++;
                    if (EnsureFontFallbacks(loader.notoSans)) patched++;
                    if (EnsureFontFallbacks(loader.notoSans_Normal)) patched++;
                }

                // Any loaded font asset named OfficeCodePro, plus every other loaded base font that
                // has no script glyphs at all (covers prefab-local copies and fonts not reachable
                // through FontLoader or the manager prefabs).
                TMP_FontAsset[] loaded = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
                for (int i = 0; i < loaded.Length; i++)
                {
                    TMP_FontAsset font = loaded[i];
                    if (font == null)
                    {
                        continue;
                    }

                    bool named = !string.IsNullOrEmpty(font.name) &&
                        font.name.IndexOf("OfficeCodePro", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!named && !LacksScriptGlyphs(font))
                    {
                        continue;
                    }

                    if (EnsureFontFallbacks(font)) patched++;
                }

                // Fonts referenced by the CustomUI prefabs: labels, buttons, toggles, inputs,
                // dropdowns, scroll views, window frames and the tooltip.
                CustomUIManager manager = CustomUIManager.Instance;
                if (manager != null)
                {
                    patched += PatchPrefabFonts(manager.windowPrefab);
                    patched += PatchPrefabFonts(manager.labelPrefab);
                    patched += PatchPrefabFonts(manager.buttonPrefab);
                    patched += PatchPrefabFonts(manager.imagePrefab);
                    patched += PatchPrefabFonts(manager.togglePrefab);
                    patched += PatchPrefabFonts(manager.sliderPrefab);
                    patched += PatchPrefabFonts(manager.inputFieldPrefab);
                    patched += PatchPrefabFonts(manager.dropdownPrefab);
                    patched += PatchPrefabFonts(manager.progressBarPrefab);
                    patched += PatchPrefabFonts(manager.scrollViewPrefab);
                    patched += PatchPrefabFonts(manager.tooltipPrefab);
                    patched += PatchPrefabFonts(manager.closeButtonPrefab);
                    patched += PatchPrefabFonts(manager.metaButtonPrefab);
                    patched += PatchPrefabFonts(manager.metaDropdownPrefab);
                    patched += PatchPrefabFonts(manager.metaScrollViewPrefab);
                    patched += PatchPrefabFonts(manager.metaSeparatorPrefab);
                    patched += PatchPrefabFonts(manager.metaSliderPrefab);
                    patched += PatchPrefabFonts(manager.metaTMPElementPrefab);
                    patched += PatchPrefabFonts(manager.metaTMPHeaderPrefab);
                    patched += PatchPrefabFonts(manager.metaTMPWarningPrefab);
                    patched += PatchPrefabFonts(manager.metaTogglePrefab);
                    patched += PatchPrefabFonts(manager.metaCloseButtonPrefab);
                    patched += PatchPrefabFonts(manager.metaTextfieldPrefab);
                    patched += PatchPrefabFonts(manager.metaPanelPrefab);
                    patched += PatchPrefabFonts(manager.optionUIPrefab);
                    patched += PatchPrefabFonts(manager.networkUIPrefab);
                    patched += PatchPrefabFonts(manager.newGameSpecializationPrefab);
                    patched += PatchPrefabFonts(manager.newGamePerksPrefab);
                    patched += PatchPrefabFonts(manager.newGameDifficultyPrefab);
                    patched += PatchPrefabFonts(manager.creditsPrefab);
                    patched += PatchPrefabFonts(manager.loadGamePrefab);
                }

                // TMP's global fallback list is also consulted before it gives up on a glyph, and
                // the default font asset is the last resort for components with no explicit font.
                if (EnsureGlobalFallbacks(scripts))
                {
                    patched++;
                }

                if (EnsureDefaultFontFallbacks())
                {
                    patched++;
                }

                // Any font created outside the assets above still gets a fallback table the first
                // time one of its texts is rendered through our helpers.
                if (patched > 0)
                {
                    Log?.Log("TMP fallback install: patched " + patched +
                        " font asset(s) with " + scripts.Count + " script fallback(s)");
                }

                EnsureLogHook();
            }
            catch (Exception ex)
            {
                Log?.Warning("TMP fallback install failed (" + ex.GetType().Name + ")");
            }
        }

        /// <summary>Removes the diagnostic log listener (game unload).</summary>
        internal static void DetachDiagnostics()
        {
            if (logHookInstalled)
            {
                Application.logMessageReceived -= OnUnityLog;
                logHookInstalled = false;
            }

            glyphMissWarnings = 0;
        }

        private static List<TMP_FontAsset> ScriptFonts()
        {
            if (scriptFonts != null && scriptFonts.Count > 0)
            {
                for (int i = 0; i < scriptFonts.Count; i++)
                {
                    if (scriptFonts[i] != null)
                    {
                        return scriptFonts;
                    }
                }
            }

            scriptFonts = new List<TMP_FontAsset>(3);
            FontLoader loader = FontLoader.Instance;
            if (loader == null)
            {
                return scriptFonts;
            }

            AddUnique(scriptFonts, loader.simplifiedChineseFont);
            AddUnique(scriptFonts, loader.japaneseFont);
            AddUnique(scriptFonts, loader.koreanFont);
            return scriptFonts;
        }

        private static void AddUnique(List<TMP_FontAsset> list, TMP_FontAsset font)
        {
            if (font != null && !list.Contains(font))
            {
                list.Add(font);
            }
        }

        /// <summary>
        /// True when the font has none of the representative script glyphs (Chinese, kana, hangul).
        /// Used to widen the loaded-asset sweep beyond fonts named OfficeCodePro without touching
        /// fonts that already cover CJK themselves. No glyph is added (tryAddCharacter is false).
        /// </summary>
        private static bool LacksScriptGlyphs(TMP_FontAsset font)
        {
            if (font == null)
            {
                return false;
            }

            try
            {
                if (font.HasCharacter('中', false, false)) return false;
                if (font.HasCharacter('あ', false, false)) return false;
                if (font.HasCharacter('가', false, false)) return false;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Appends the script fonts to one font asset's fallback table. Returns true only when the
        /// table actually changed, so repeated install passes stay silent.
        /// </summary>
        private static bool EnsureFontFallbacks(TMP_FontAsset target)
        {
            if (target == null)
            {
                return false;
            }

            List<TMP_FontAsset> scripts = ScriptFonts();
            if (scripts.Count == 0 || scripts.Contains(target))
            {
                return false;
            }

            List<TMP_FontAsset> table = target.fallbackFontAssetTable;
            if (table == null)
            {
                table = new List<TMP_FontAsset>();
                target.fallbackFontAssetTable = table;
            }

            int before = table.Count;
            for (int i = 0; i < scripts.Count; i++)
            {
                AddUnique(table, scripts[i]);
            }

            if (table.Count == before)
            {
                return false;
            }

            Log?.Log("TMP fallbacks: '" + FontName(target) + "' " + before + " -> " + table.Count);
            return true;
        }

        private static int PatchPrefabFonts(GameObject prefab)
        {
            if (prefab == null)
            {
                return 0;
            }

            int patched = 0;
            TMP_Text[] texts = prefab.GetComponentsInChildren<TMP_Text>(true);
            for (int i = 0; i < texts.Length; i++)
            {
                if (texts[i] != null && EnsureFontFallbacks(texts[i].font))
                {
                    patched++;
                }
            }

            return patched;
        }

        private static bool EnsureGlobalFallbacks(List<TMP_FontAsset> scripts)
        {
            List<TMP_FontAsset> global;
            try
            {
                global = TMP_Settings.fallbackFontAssets;
            }
            catch (Exception)
            {
                return false;
            }

            if (global == null)
            {
                return false;
            }

            int before = global.Count;
            for (int i = 0; i < scripts.Count; i++)
            {
                AddUnique(global, scripts[i]);
            }

            if (global.Count == before)
            {
                return false;
            }

            Log?.Log("TMP fallbacks: TMP_Settings global list " + before + " -> " + global.Count);
            return true;
        }

        private static bool EnsureDefaultFontFallbacks()
        {
            TMP_FontAsset defaultFont;
            try
            {
                defaultFont = TMP_Settings.defaultFontAsset;
            }
            catch (Exception)
            {
                return false;
            }

            return EnsureFontFallbacks(defaultFont);
        }

        private static string FontName(TMP_FontAsset font)
        {
            return font != null && !string.IsNullOrEmpty(font.name) ? font.name : "<unnamed>";
        }

        private static void EnsureLogHook()
        {
            if (logHookInstalled)
            {
                return;
            }

            logHookInstalled = true;
            Application.logMessageReceived += OnUnityLog;
        }

        // Unity's own warning is the ground truth that a glyph is still missing. Count them without
        // spamming: the first one after install is reported once with its font/object, the rest are
        // only counted silently.
        private static void OnUnityLog(string condition, string stackTrace, LogType type)
        {
            if (string.IsNullOrEmpty(condition) ||
                condition.IndexOf("was not found in the", StringComparison.Ordinal) < 0 ||
                condition.IndexOf("font asset", StringComparison.Ordinal) < 0)
            {
                return;
            }

            glyphMissWarnings++;
            if (glyphMissWarnings != 1)
            {
                return;
            }

            // Avoid matching our own diagnostic line in the log hook.
            string message = condition.Replace("was not found in the", "was-not-found-in");
            if (message.Length > 400)
            {
                message = message.Substring(0, 400) + "...";
            }

            Log?.Log("TMP glyph-miss warning after fallback install (count=1): " + message);
        }

        /// <summary>
        /// One-shot scan of a freshly shown window. Catches any text component whose assignment
        /// path we did not patch (or that was filled by game code) and reports it in the log, so a
        /// missed element is identified in a single run instead of by scrolling warning spam.
        /// </summary>
        internal static void AuditFonts(Transform root, string scope)
        {
            if (root == null)
            {
                return;
            }

            int scriptTexts = 0;
            int stillMissing = 0;
            TMP_Text[] texts = root.GetComponentsInChildren<TMP_Text>(true);
            for (int i = 0; i < texts.Length; i++)
            {
                TMP_Text text = texts[i];
                if (text == null)
                {
                    continue;
                }

                string value = text.text;
                if (!HasScriptText(value))
                {
                    continue;
                }

                scriptTexts++;
                ApplyFont(text, value, scope + ":" + text.gameObject.name);
                if (text.font == null || string.IsNullOrEmpty(text.font.name) ||
                    text.font.name.IndexOf("OfficeCodePro", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    stillMissing++;
                }
            }

            if (scriptTexts > 0)
            {
                Log?.Log("TMP font audit (" + scope + "): scriptTexts=" + scriptTexts +
                    " stillMissing=" + stillMissing);
            }
        }
    }
}
