// shared terminal UI helpers .
//
// IconFor caches every resolved Sprite by (spriteAtlasPath, spritePath). The terminal rebuilds its
// grid on every mutation/search keystroke, so resolving an atlas per cell would call
// RenderHandler.LoadFromAtlas once per frame; the cache makes that happen once per distinct sprite.
//
// * Base-game items: RenderHandler.LoadFromAtlas(atlasPath, name) .
// * Mod items: CustomUIManager.GetModSprite(modId, key) / GetSprite("modId:key") (151194, 151234).
// ItemFactory sets spriteAtlasPath = mod id for SetSpriteAndShapeFromMod items (199225-199233).
//
// FormatCount/Truncate are display-only helpers; no game state is touched.
//
using System;
using System.Collections.Generic;
using System.Globalization;
using AE2DeepSpace.Core;
using UnityEngine;

namespace AE2DeepSpace.UI
{
    public static class UiKit
    {
        // Key: spriteAtlasPath + ":" + spritePath. A null Sprite is cached too (as a present key), so a
        // missing sprite does not make every rebuild spam the game's own LoadFromAtlas warning.
        private static readonly Dictionary<string, Sprite> IconCache =
            new Dictionary<string, Sprite>(StringComparer.Ordinal);

        /// <summary>
        /// Resolves and caches the icon for an item snapshot. Returns null when the snapshot has no
        /// sprite information or the manager is unavailable (main menu / scene transition).
        /// </summary>
        public static Sprite IconFor(string identifier, string spriteAtlasPath, string spritePath)
        {
            if (string.IsNullOrEmpty(spriteAtlasPath) || string.IsNullOrEmpty(spritePath))
            {
                return null;
            }

            string key = spriteAtlasPath + ":" + spritePath;
            if (IconCache.TryGetValue(key, out Sprite cached))
            {
                return cached;
            }

            Sprite sprite = Resolve(identifier, spriteAtlasPath, spritePath);
            IconCache[key] = sprite;
            return sprite;
        }

        private static Sprite Resolve(string identifier, string spriteAtlasPath, string spritePath)
        {
            try
            {
                if (string.Equals(spriteAtlasPath, Ae2.MOD_ID, StringComparison.Ordinal))
                {
                    // GetModSprite is the direct LoadedMod.Sprites lookup.
                    CustomUIManager manager = CustomUIManager.Instance;
                    return manager != null ? manager.GetModSprite(spriteAtlasPath, spritePath) : null;
                }

                // A mod-set atlas path is a bare mod id (no Resources path separator); resolve it
                // through the manager's "modId:key" form so other mods' items render too.
                if (spriteAtlasPath.IndexOf('/') < 0 && spriteAtlasPath.IndexOf('\\') < 0)
                {
                    CustomUIManager manager = CustomUIManager.Instance;
                    return manager != null ? manager.GetSprite(spriteAtlasPath + ":" + spritePath) : null;
                }

                // base-game Resources atlas. LoadFromAtlas returns the game's
                // unknown sprite on a miss; that is preferable to a blank cell.
                return RenderHandler.LoadFromAtlas(spriteAtlasPath, spritePath);
            }
            catch (Exception)
            {
                // Never let a missing/destroyed sprite break the terminal; the cell renders text-only.
                return null;
            }
        }

        /// <summary>Compact count: 999, 1.2k, 12.3k, 123k, 1.2M.</summary>
        public static string FormatCount(int count)
        {
            if (count <= 0)
            {
                return "0";
            }

            if (count < 1000)
            {
                return count.ToString(CultureInfo.InvariantCulture);
            }

            double thousands = count / 1000d;
            if (thousands < 999.5d)
            {
                return Scaled(thousands, "k");
            }

            return Scaled(count / 1000000d, "M");
        }

        private static string Scaled(double value, string suffix)
        {
            // One decimal below 100, whole numbers above: 1.2k, 12.3k, 123k.
            string format = value < 100d ? "0.#" : "0";
            return value.ToString(format, CultureInfo.InvariantCulture) + suffix;
        }

        /// <summary>Exact count with thousands separators (Shift-held tooltip).</summary>
        public static string FormatExactCount(int count)
        {
            return count.ToString("N0", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Fluid label: below 1000 mL -> "N mL"; below 1,000,000 mL -> "N.N L"; otherwise "N.N kL".
        /// 1,493,176 µL -> "1.5 L", 1,024,000,000 µL -> "1.0 kL".
        /// </summary>
        public static string FormatFluid(long amountUL)
        {
            if (amountUL <= 0L)
            {
                return "0 mL";
            }

            double milliliters = amountUL / 1000.0;
            if (milliliters < 1000.0)
            {
                return milliliters.ToString("0.#", CultureInfo.InvariantCulture) + " mL";
            }

            double liters = milliliters / 1000.0;
            if (liters < 1000.0)
            {
                return liters.ToString("0.#", CultureInfo.InvariantCulture) + " L";
            }

            return (liters / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + " kL";
        }

        /// <summary>Exact micro-litre value with thousands separators (Shift-held tooltip).</summary>
        public static string FormatExactFluid(long amountUL)
        {
            return amountUL.ToString("N0", CultureInfo.InvariantCulture) + " µL";
        }

        /// <summary>Parses Liquid.color (six hex digits, with or without '#').</summary>
        public static Color ColorFromHex(string hex, Color fallback)
        {
            if (string.IsNullOrEmpty(hex))
            {
                return fallback;
            }

            string value = hex[0] == '#' ? hex.Substring(1) : hex;
            if (value.Length < 6)
            {
                return fallback;
            }

            try
            {
                int r = int.Parse(value.Substring(0, 2), NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture);
                int g = int.Parse(value.Substring(2, 2), NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture);
                int b = int.Parse(value.Substring(4, 2), NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture);
                return new Color(r / 255f, g / 255f, b / 255f, 1f);
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        /// <summary>
        /// The mod's fluid icon, tinted per liquid by the caller. It is frame 0 (top-left 16x16) of
        /// modwork/image.png, a 16x512 32-frame strip, exported as Textures/Items/ae2_fluid.png.
        /// </summary>
        public static Sprite FluidIcon()
        {
            return IconFor(Ae2.MOD_ID, Ae2.MOD_ID, "ae2_fluid");
        }

        /// <summary>Truncates to at most <paramref name="maxLength"/> characters, ending in an ellipsis.</summary>
        public static string Truncate(string text, int maxLength)
        {
            if (string.IsNullOrEmpty(text) || maxLength <= 0)
            {
                return string.Empty;
            }

            if (text.Length <= maxLength)
            {
                return text;
            }

            if (maxLength == 1)
            {
                return "…";
            }

            return text.Substring(0, maxLength - 1) + "…";
        }
    }
}
