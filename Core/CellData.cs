// digital cell data model and store .
//
// JSON contract :
// {"v":1,"kind":"item|fluid","tier":1024,
// "items":[{"id":"...","count":123,"snap":{...}}],
// "fluids":[{"liquidId":"water","amountUL":1000}]}
//
// The `tier` field is the capacity constant T (1024 / 4096 / 16384 / 65536 / 262144), not the enum and
// not the "1k" label. Fluid amounts are µL in a long: 4k and above exceed int32 µL .
//
// Serialization: the game's bundled Json.NET, directly via JsonConvert with NO TypeNameHandling. Never
// UnityEngine.JsonUtility (_NOTES I.2: JsonUtility silently drops custom-class
// fields from this runtime-loaded mod assembly). DTOs use public fields and Lists, never dictionaries
//
using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;

namespace AE2DeepSpace.Core
{
    // DTOs (JSON contract)

    /// <summary>One item variant inside a cell. `count` is authoritative; `snap.unitCount` is not.</summary>
    [Serializable]
    public sealed class CellEntry
    {
        public string id;
        public int count;
        public ItemSnapshot snap;
    }

    /// <summary>One bulk fluid inside a cell. µL is long because 4k+ exceeds int32 .</summary>
    [Serializable]
    public sealed class FluidEntry
    {
        public string liquidId;
        public long amountUL;
    }

    [Serializable]
    public sealed class CellData
    {
        public int v = Ae2.JSON_VERSION;
        public string kind;
        public int tier;
        public List<CellEntry> items = new List<CellEntry>();
        public List<FluidEntry> fluids = new List<FluidEntry>();
    }

    /// <summary>Read-only numbers for the cell window and tooltip (no payload strings).</summary>
    public struct CellSummary
    {
        public string Kind;
        public string TierLabel;
        public bool IsFluid;
        public bool UnsupportedVersion;
        public int ItemUsed;
        public int ItemCapacity;
        public long FluidUsedUL;
        public long FluidCapacityUL;
        public int TypeCount;
        public int MaxTypes;
    }

    // store / service

    public static class CellStore
    {
        public const string KIND_ITEM = "item";
        public const string KIND_FLUID = "fluid";

        // Set from ModEntry.Init. Optional: every path tolerates a null log.
        public static ModLog Log { get; set; }

        // a corrupt payload may be reported at most once per session, and never with
        // the raw JSON body (it can be multi-KB and may contain arbitrary item names).
        private static bool loggedCorrupt;
        private static bool loggedUnsupportedVersion;

        // read

        /// <summary>
        /// Parses AE2_CELL_DATA. Missing data returns an empty model typed from the cell identifier;
        /// corrupt/unsupported data is logged once and never throws .
        /// </summary>
        public static CellData Read(GameItem cell)
        {
            try
            {
                string raw = ReadRaw(cell);
                CellData data = null;
                if (!string.IsNullOrEmpty(raw))
                {
                    try
                    {
                        data = JsonConvert.DeserializeObject<CellData>(raw);
                    }
                    catch (JsonException ex)
                    {
                        LogCorruptOnce(cell, ex);
                        data = null;
                    }
                }

                if (data == null)
                {
                    data = CreateEmpty(cell);
                }

                Normalize(cell, data);
                return data;
            }
            catch (Exception ex)
            {
                // Read must never throw: tooltips and windows call it every time they open.
                LogCorruptOnce(cell, ex);
                return CreateEmpty(cell);
            }
        }

        /// <summary>
        /// Raw AE2_CELL_DATA string, or an empty string. Reads state.dict directly (/
        /// 203333 and P.6): `state` is the authoritative tag set the save writes (227396), while
        /// modifiedState is a derived clone. Avoids GetTagReadonly so a read cannot create a tag.
        /// </summary>
        public static string ReadRaw(GameItem cell)
        {
            if (cell == null || cell.state == null || cell.state.dict == null)
            {
                return string.Empty;
            }

            try
            {
                if (!cell.state.dict.TryGetValue(Ae2.AE2_CELL_DATA, out TagState state) || state == null)
                {
                    return string.Empty;
                }

                return state.GetString() ?? string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        /// <summary>Deserializes a cell JSON payload; null on empty or malformed input.</summary>
        public static CellData DeserializeData(string json)
        {
            if (string.IsNullOrEmpty(json))
            {
                return null;
            }

            try
            {
                return JsonConvert.DeserializeObject<CellData>(json);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>Serializes a cell payload with Json.NET and no TypeNameHandling.</summary>
        public static string SerializeData(CellData data)
        {
            return data == null ? null : JsonConvert.SerializeObject(data, Formatting.None);
        }

        private static CellData CreateEmpty(GameItem cell)
        {
            CellData data = new CellData();
            if (TryDescribe(cell, out string kind, out CellTier tier))
            {
                data.kind = string.IsNullOrEmpty(kind) ? KIND_ITEM : kind;
                data.tier = CellTiers.CapacityUnits(tier);
            }
            else
            {
                data.kind = KIND_ITEM;
                data.tier = 0;
            }

            return data;
        }

        /// <summary>Clamps the model into a usable shape without deleting legitimately stored entries.</summary>
        private static void Normalize(GameItem cell, CellData data)
        {
            if (data.v <= 0)
            {
                data.v = Ae2.JSON_VERSION;
            }

            if (data.items == null)
            {
                data.items = new List<CellEntry>();
            }

            if (data.fluids == null)
            {
                data.fluids = new List<FluidEntry>();
            }

            // The cell item is the authority for kind/tier: a corrupt or stale payload must not turn a
            // fluid cell into an item cell (or vice versa) or change its capacity.
            if (TryDescribe(cell, out string cellKind, out CellTier cellTier))
            {
                if (!string.IsNullOrEmpty(cellKind))
                {
                    data.kind = cellKind;
                }

                if (cellTier != CellTier.None)
                {
                    data.tier = CellTiers.CapacityUnits(cellTier);
                }
            }

            if (data.kind != KIND_ITEM && data.kind != KIND_FLUID)
            {
                data.kind = KIND_ITEM;
            }

            if (data.tier < 0)
            {
                data.tier = 0;
            }

            // Drop unreadable entries but keep every entry that still names a valid variant: a missing
            // snapshot is shown as unknown instead of silently deleting the player's items.
            data.items.RemoveAll(entry =>
                entry == null || string.IsNullOrEmpty(entry.id) || entry.count <= 0);
            data.fluids.RemoveAll(entry =>
                entry == null || string.IsNullOrEmpty(entry.liquidId) || entry.amountUL <= 0);
        }

        // write

        /// <summary>
        /// Writes AE2_CELL_DATA and keeps AE2_CELL_KIND / AE2_CELL_TIER in sync .
        /// Refuses to overwrite a payload written by a newer JSON version .
        /// </summary>
        public static void Write(GameItem cell, CellData data)
        {
            TryWrite(cell, data);
        }

        private static bool TryWrite(GameItem cell, CellData data)
        {
            if (cell == null || data == null)
            {
                return false;
            }

            if (data.v > Ae2.JSON_VERSION)
            {
                LogUnsupportedOnce(cell, data.v);
                return false;
            }

            if (data.v <= 0)
            {
                data.v = Ae2.JSON_VERSION;
            }

            Normalize(cell, data);

            try
            {
                string json = SerializeData(data);
                if (json == null)
                {
                    return false;
                }

                // ModifyTag writes the authoritative `state` tag and refreshes
                // modifiedState. Enable is required because SetString alone does not enable a tag.
                cell.ModifyTag(Ae2.AE2_CELL_DATA, tag => tag.Enable().SetString(json));
                cell.ModifyTag(Ae2.AE2_CELL_KIND, tag => tag.Enable().SetString(data.kind));
                cell.ModifyTag(Ae2.AE2_CELL_TIER, tag => tag.Enable().SetString(TierLabel(data.tier)));
                return true;
            }
            catch (Exception ex)
            {
                Log?.Error("Failed to write AE2 cell data for '" + cell.identifier + "' (" +
                    ex.GetType().Name + ")");
                return false;
            }
        }

        // variants

        /// <summary>
        /// Canonical, order-independent merge key: identifier + every TagState field of every tag, with
        /// tags sorted by key . Display fields (name/descriptions/value), unitCount,
        /// itemTypes, shapes and itemFeatures deliberately do NOT participate: the by
        /// identifier + state, so two stacks differing only in display data are one variant. The first
        /// stored snapshot supplies the display fields.
        ///
        /// Implementation: SnapshotCodec.Serialize on a copy whose only non-default fields are the
        /// identifier and the canonical tags. This keeps the key on the same Json.NET path as the rest
        /// of the payload. SnapshotCodec.Serialize is safe here because ItemSnapshot has a public
        /// parameterless contract and no TypeNameHandling is involved.
        /// </summary>
        public static string VariantKey(ItemSnapshot snap)
        {
            if (snap == null)
            {
                return string.Empty;
            }

            ItemSnapshot canonical = new ItemSnapshot
            {
                v = Ae2.JSON_VERSION,
                identifier = snap.identifier ?? string.Empty,
                tags = CanonicalTags(snap.tags),
            };

            return SnapshotCodec.Serialize(canonical) ?? string.Empty;
        }

        private static List<TagSnapshot> CanonicalTags(List<TagSnapshot> tags)
        {
            List<TagSnapshot> result = new List<TagSnapshot>();
            if (tags == null)
            {
                return result;
            }

            foreach (TagSnapshot tag in tags)
            {
                if (tag == null || string.IsNullOrEmpty(tag.key))
                {
                    continue;
                }

                TagSnapshot copy = new TagSnapshot
                {
                    key = tag.key,
                    enabled = tag.enabled,
                    valueInt = tag.valueInt,
                    valueFloat = tag.valueFloat,
                    valueLong = tag.valueLong,
                    valueDouble = tag.valueDouble,
                    valueBool = tag.valueBool,
                    valueString = tag.valueString ?? string.Empty,
                };

                // TagSystem cannot hold duplicate keys; last wins matches SnapshotCodec.BuildTagSystem.
                int existing = result.FindIndex(item => string.Equals(item.key, tag.key, StringComparison.Ordinal));
                if (existing >= 0)
                {
                    result[existing] = copy;
                }
                else
                {
                    result.Add(copy);
                }
            }

            result.Sort((left, right) => string.CompareOrdinal(left.key, right.key));
            return result;
        }

        // item operations

        /// <summary>
        /// Adds up to `count` item units. Enforces capacity T units and MaxTypes(T) distinct variants;
        /// a new variant needs a free type slot. Returns true when at least one unit was stored and
        /// reports the exact amount in `added`. The caller's item is never modified, so the remainder
        /// cannot be lost.
        /// </summary>
        public static bool TryAddItem(GameItem cell, CellTier tier, ItemSnapshot snap, int count, out int added)
        {
            added = 0;
            if (cell == null || snap == null || string.IsNullOrEmpty(snap.identifier) || count <= 0)
            {
                return false;
            }

            CellData data = Read(cell);
            if (!CanMutate(cell, data) || data.kind != KIND_ITEM)
            {
                return false;
            }

            // The item's own identifier/tag decides the capacity, not a caller-supplied tier.
            if (TryDescribe(cell, out _, out CellTier actualTier) && actualTier != CellTier.None)
            {
                tier = actualTier;
            }

            int capacity = CellTiers.CapacityUnits(tier);
            if (capacity <= 0)
            {
                return false;
            }

            int free = capacity - UsedUnits(data);
            if (free <= 0)
            {
                return false;
            }

            string key = VariantKey(snap);
            CellEntry target = null;
            foreach (CellEntry entry in data.items)
            {
                if (entry == null || !string.Equals(entry.id, snap.identifier, StringComparison.Ordinal))
                {
                    continue;
                }

                if (string.Equals(VariantKey(entry.snap), key, StringComparison.Ordinal))
                {
                    target = entry;
                    break;
                }
            }

            if (target == null)
            {
                if (TypeCount(data) >= CellTiers.MaxTypes(tier))
                {
                    return false;
                }

                target = new CellEntry
                {
                    id = snap.identifier,
                    count = 0,
                    // Store an independent copy so future mutation of the caller's snapshot cannot
                    // corrupt a cell payload. One extra JSON hop per new variant, never per unit.
                    snap = CloneSnapshot(snap),
                };
                data.items.Add(target);
            }

            added = Math.Min(count, free);
            target.count += added;

            if (!TryWrite(cell, data))
            {
                added = 0;
                return false;
            }

            return true;
        }

        /// <summary>
        /// Removes up to `count` units of one variant and deletes emptied entries. `variantKey` empty
        /// means "any state" (identifier only). Returns true when something was removed and reports the
        /// exact removals so callers can restore each snapshot.
        /// </summary>
        public static bool TryRemoveItem(
            GameItem cell,
            CellTier tier,
            string id,
            string variantKey,
            int count,
            out List<(ItemSnapshot, int)> removed)
        {
            removed = new List<(ItemSnapshot, int)>();
            if (cell == null || string.IsNullOrEmpty(id) || count <= 0)
            {
                return false;
            }

            CellData data = Read(cell);
            if (!CanMutate(cell, data))
            {
                return false;
            }

            int remaining = count;
            List<CellEntry> keep = new List<CellEntry>(data.items.Count);
            foreach (CellEntry entry in data.items)
            {
                // A null snapshot cannot be restored; keep the entry (and its units) rather than
                // silently deleting player data.
                bool matches = entry != null && entry.snap != null &&
                    string.Equals(entry.id, id, StringComparison.Ordinal) &&
                    (string.IsNullOrEmpty(variantKey) ||
                     string.Equals(VariantKey(entry.snap), variantKey, StringComparison.Ordinal));
                if (!matches)
                {
                    if (entry != null)
                    {
                        keep.Add(entry);
                    }

                    continue;
                }

                int take = Math.Min(remaining, entry.count);
                if (take > 0)
                {
                    removed.Add((entry.snap, take));
                    entry.count -= take;
                    remaining -= take;
                }

                if (entry.count > 0)
                {
                    keep.Add(entry);
                }
            }

            if (removed.Count == 0)
            {
                return false;
            }

            data.items = keep;
            if (!TryWrite(cell, data))
            {
                removed.Clear();
                return false;
            }

            return true;
        }

        // fluid operations

        /// <summary>
        /// Adds up to `amountUL` of one liquid. Enforces FluidCapacityUL(T) and at most
        /// CellTiers.MaxFluidTypes distinct liquids . All arithmetic is
        /// long because 4k+ exceeds int32 µL .
        /// </summary>
        public static bool TryAddFluid(GameItem cell, CellTier tier, string liquidId, long amountUL, out long added)
        {
            added = 0L;
            if (cell == null || string.IsNullOrEmpty(liquidId) || amountUL <= 0L)
            {
                return false;
            }

            // Liquid.Liquids is the authoritative list used by WaterHelper.GetLiquidParts (140594,
            // 68817-68824). Scan it instead of Liquid.LiquidDict so a liquid appended by another mod
            // is accepted too.
            if (FindLiquid(liquidId) == null)
            {
                return false;
            }

            CellData data = Read(cell);
            if (!CanMutate(cell, data) || data.kind != KIND_FLUID)
            {
                return false;
            }

            if (TryDescribe(cell, out _, out CellTier actualTier) && actualTier != CellTier.None)
            {
                tier = actualTier;
            }

            long capacity = CellTiers.FluidCapacityUL(tier);
            if (capacity <= 0L)
            {
                return false;
            }

            long free = capacity - UsedFluidUL(data);
            if (free <= 0L)
            {
                return false;
            }

            FluidEntry target = null;
            foreach (FluidEntry entry in data.fluids)
            {
                if (entry != null && string.Equals(entry.liquidId, liquidId, StringComparison.Ordinal))
                {
                    target = entry;
                    break;
                }
            }

            if (target == null)
            {
                if (FluidTypeCount(data) >= CellTiers.MaxFluidTypes)
                {
                    return false;
                }

                target = new FluidEntry { liquidId = liquidId, amountUL = 0L };
                data.fluids.Add(target);
            }

            added = Math.Min(amountUL, free);
            target.amountUL += added;

            if (!TryWrite(cell, data))
            {
                added = 0L;
                return false;
            }

            return true;
        }

        /// <summary>Removes up to `amountUL` of one liquid. Returns the exact amount removed.</summary>
        public static long TryRemoveFluid(GameItem cell, string liquidId, long amountUL)
        {
            if (cell == null || string.IsNullOrEmpty(liquidId) || amountUL <= 0L)
            {
                return 0L;
            }

            CellData data = Read(cell);
            if (!CanMutate(cell, data))
            {
                return 0L;
            }

            long removed = 0L;
            List<FluidEntry> keep = new List<FluidEntry>(data.fluids.Count);
            foreach (FluidEntry entry in data.fluids)
            {
                if (entry == null)
                {
                    continue;
                }

                if (!string.Equals(entry.liquidId, liquidId, StringComparison.Ordinal))
                {
                    keep.Add(entry);
                    continue;
                }

                long take = Math.Min(amountUL - removed, entry.amountUL);
                if (take > 0L)
                {
                    entry.amountUL -= take;
                    removed += take;
                }

                if (entry.amountUL > 0L)
                {
                    keep.Add(entry);
                }
            }

            if (removed <= 0L)
            {
                return 0L;
            }

            data.fluids = keep;
            if (!TryWrite(cell, data))
            {
                return 0L;
            }

            return removed;
        }

        // statistics

        /// <summary>Sum of item counts (not distinct types). Saturates instead of overflowing.</summary>
        public static int UsedUnits(CellData data)
        {
            long total = 0L;
            if (data?.items == null)
            {
                return 0;
            }

            foreach (CellEntry entry in data.items)
            {
                if (entry != null && entry.count > 0)
                {
                    total += entry.count;
                }
            }

            return total > int.MaxValue ? int.MaxValue : (int)total;
        }

        /// <summary>Distinct variants (items) or distinct liquid identifiers (fluids).</summary>
        public static int TypeCount(CellData data)
        {
            return data != null && data.kind == KIND_FLUID ? FluidTypeCount(data) : ItemTypeCount(data);
        }

        private static int ItemTypeCount(CellData data)
        {
            List<string> keys = new List<string>();
            if (data?.items == null)
            {
                return 0;
            }

            foreach (CellEntry entry in data.items)
            {
                if (entry == null || string.IsNullOrEmpty(entry.id) || entry.count <= 0)
                {
                    continue;
                }

                string key = entry.id + "\n" + VariantKey(entry.snap);
                if (!keys.Contains(key))
                {
                    keys.Add(key);
                }
            }

            return keys.Count;
        }

        public static int FluidTypeCount(CellData data)
        {
            List<string> ids = new List<string>();
            if (data?.fluids == null)
            {
                return 0;
            }

            foreach (FluidEntry entry in data.fluids)
            {
                if (entry == null || string.IsNullOrEmpty(entry.liquidId) || entry.amountUL <= 0L)
                {
                    continue;
                }

                if (!ids.Contains(entry.liquidId))
                {
                    ids.Add(entry.liquidId);
                }
            }

            return ids.Count;
        }

        public static int FreeUnits(CellData data, CellTier tier)
        {
            if (data != null && data.kind == KIND_FLUID)
            {
                return 0;
            }

            int free = CellTiers.CapacityUnits(tier) - UsedUnits(data);
            return free > 0 ? free : 0;
        }

        public static long UsedFluidUL(CellData data)
        {
            long total = 0L;
            if (data?.fluids == null)
            {
                return 0L;
            }

            foreach (FluidEntry entry in data.fluids)
            {
                if (entry != null && entry.amountUL > 0L)
                {
                    total += entry.amountUL;
                }
            }

            return total;
        }

        public static long FreeFluidUL(CellData data, CellTier tier)
        {
            long free = CellTiers.FluidCapacityUL(tier) - UsedFluidUL(data);
            return free > 0L ? free : 0L;
        }

        /// <summary>Numbers for tooltips/windows; never includes the payload string.</summary>
        public static CellSummary Summarize(CellData data)
        {
            CellSummary summary = new CellSummary();
            if (data == null)
            {
                return summary;
            }

            summary.Kind = data.kind;
            summary.IsFluid = data.kind == KIND_FLUID;
            summary.UnsupportedVersion = data.v > Ae2.JSON_VERSION;
            CellTier tier = TierFromCapacity(data.tier);
            summary.TierLabel = CellTiers.Label(tier);
            summary.TypeCount = TypeCount(data);

            if (summary.IsFluid)
            {
                summary.FluidUsedUL = UsedFluidUL(data);
                summary.FluidCapacityUL = CellTiers.FluidCapacityUL(tier);
                summary.MaxTypes = CellTiers.MaxFluidTypes;
            }
            else
            {
                summary.ItemUsed = UsedUnits(data);
                summary.ItemCapacity = CellTiers.CapacityUnits(tier);
                summary.MaxTypes = CellTiers.MaxTypes(tier);
            }

            return summary;
        }

        // cell identity

        /// <summary>
        /// Resolves a cell item's kind and tier from its identifier (authoritative), falling back to the
        /// redundant AE2_CELL_KIND / AE2_CELL_TIER strings for hand-made items .
        /// </summary>
        public static bool TryDescribe(GameItem cell, out string kind, out CellTier tier)
        {
            kind = string.Empty;
            tier = CellTier.None;
            if (cell == null)
            {
                return false;
            }

            switch (cell.identifier)
            {
                case Ae2.CELL_ITEM_1K:
                    kind = KIND_ITEM;
                    tier = CellTier.K1;
                    return true;
                case Ae2.CELL_ITEM_4K:
                    kind = KIND_ITEM;
                    tier = CellTier.K4;
                    return true;
                case Ae2.CELL_ITEM_16K:
                    kind = KIND_ITEM;
                    tier = CellTier.K16;
                    return true;
                case Ae2.CELL_ITEM_64K:
                    kind = KIND_ITEM;
                    tier = CellTier.K64;
                    return true;
                case Ae2.CELL_ITEM_256K:
                    kind = KIND_ITEM;
                    tier = CellTier.K256;
                    return true;
                case Ae2.CELL_FLUID_1K:
                    kind = KIND_FLUID;
                    tier = CellTier.K1;
                    return true;
                case Ae2.CELL_FLUID_4K:
                    kind = KIND_FLUID;
                    tier = CellTier.K4;
                    return true;
                case Ae2.CELL_FLUID_16K:
                    kind = KIND_FLUID;
                    tier = CellTier.K16;
                    return true;
                case Ae2.CELL_FLUID_64K:
                    kind = KIND_FLUID;
                    tier = CellTier.K64;
                    return true;
                case Ae2.CELL_FLUID_256K:
                    kind = KIND_FLUID;
                    tier = CellTier.K256;
                    return true;
            }

            string kindTag = ReadTagString(cell, Ae2.AE2_CELL_KIND);
            if (kindTag == KIND_ITEM || kindTag == KIND_FLUID)
            {
                kind = kindTag;
            }

            CellTier tagTier = TierFromLabel(ReadTagString(cell, Ae2.AE2_CELL_TIER));
            if (tagTier != CellTier.None)
            {
                tier = tagTier;
            }

            return !string.IsNullOrEmpty(kind) || tier != CellTier.None;
        }

        /// <summary>True for the 10 storage-cell identifiers (item and fluid).</summary>
        public static bool IsCell(GameItem cell)
        {
            return TryDescribe(cell, out _, out _);
        }

        public static CellTier TierOf(GameItem cell)
        {
            return TryDescribe(cell, out _, out CellTier tier) ? tier : CellTier.None;
        }

        /// <summary>
        /// Finds a liquid by identifier in Liquid.Liquids (the list WaterHelper.GetLiquidParts walks,
        /// 140594 / 68817). Returns null for unknown ids; never calls GetLiquidFromId, which logs the
        /// game's own Debug.LogError for a miss (140975-140983).
        /// </summary>
        public static Liquid FindLiquid(string liquidId)
        {
            if (string.IsNullOrEmpty(liquidId) || Liquid.Liquids == null)
            {
                return null;
            }

            foreach (Liquid liquid in Liquid.Liquids)
            {
                if (liquid != null && string.Equals(liquid.identifier, liquidId, StringComparison.Ordinal))
                {
                    return liquid;
                }
            }

            return null;
        }

        public static CellTier TierFromCapacity(int capacity)
        {            switch (capacity)
            {
                case 1024:
                    return CellTier.K1;
                case 4096:
                    return CellTier.K4;
                case 16384:
                    return CellTier.K16;
                case 65536:
                    return CellTier.K64;
                case 262144:
                    return CellTier.K256;
                default:
                    return CellTier.None;
            }
        }

        public static string TierLabel(int capacity)
        {
            return CellTiers.Label(TierFromCapacity(capacity));
        }

        private static CellTier TierFromLabel(string label)
        {
            switch (label)
            {
                case "1k":
                    return CellTier.K1;
                case "4k":
                    return CellTier.K4;
                case "16k":
                    return CellTier.K16;
                case "64k":
                    return CellTier.K64;
                case "256k":
                    return CellTier.K256;
                default:
                    return CellTier.None;
            }
        }

        // helpers

        /// <summary>
        /// Refuses mutations of a newer payload so an unknown version's original string is preserved
        /// Reads still work, and the tooltip/window flag the cell as read-only.
        /// </summary>
        private static bool CanMutate(GameItem cell, CellData data)
        {
            if (data == null)
            {
                return false;
            }

            if (data.v > Ae2.JSON_VERSION)
            {
                LogUnsupportedOnce(cell, data.v);
                return false;
            }

            return true;
        }

        private static string ReadTagString(GameItem cell, string tag)
        {
            try
            {
                if (cell?.state?.dict == null)
                {
                    return string.Empty;
                }

                if (!cell.state.dict.TryGetValue(tag, out TagState state) || state == null)
                {
                    return string.Empty;
                }

                return state.GetString() ?? string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private static ItemSnapshot CloneSnapshot(ItemSnapshot snap)
        {
            try
            {
                ItemSnapshot copy = SnapshotCodec.Deserialize(SnapshotCodec.Serialize(snap));
                return copy ?? snap;
            }
            catch (Exception)
            {
                return snap;
            }
        }

        private static void LogCorruptOnce(GameItem cell, Exception ex)
        {
            if (loggedCorrupt)
            {
                return;
            }

            loggedCorrupt = true;
            string identifier = cell != null ? cell.identifier : "<null>";
            Log?.Warning("AE2 cell data for '" + identifier + "' is unreadable (" +
                ex.GetType().Name + "); treating it as empty");
        }

        private static void LogUnsupportedOnce(GameItem cell, int version)
        {
            if (loggedUnsupportedVersion)
            {
                return;
            }

            loggedUnsupportedVersion = true;
            string identifier = cell != null ? cell.identifier : "<null>";
            Log?.Warning("AE2 cell data for '" + identifier + "' uses unsupported version " +
                version.ToString(CultureInfo.InvariantCulture) + "; it is read-only");
        }
    }
}
