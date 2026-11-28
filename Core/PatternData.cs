// pattern payload .
//
// A blank pattern item keeps its identifier when encoded; the only persisted difference is the
// AE2_PATTERN_DATA JSON tag (plus the AE2_PATTERN_TAG role tag every pattern already carries).
//
// Contract :
// * [Serializable] DTOs with PUBLIC FIELDS and LISTS, never dictionaries.
// * Serialized with the game's bundled Json.NET through SnapshotCodec (never JsonUtility, never
// TypeNameHandling).
//
// Units:
// * Item line: `id` is the item identifier, `fluid` is null/empty, `n` is a whole unit count.
// * Fluid line: `fluid` is a Liquid.identifier, `id` is null/empty, `n` is micro-litres.
// 1 mL = 1,000 µL, so the editor's default 1000 mL bottle line is n = 1,000,000.
// * `exact` is reserved for a later "exact amount" mode; always writes false.
//
// Corrupt/missing/unknown-version payloads never throw and are never deleted: PatternReadResult
// keeps the raw string so a future migration can salvage it, and IsCorrupt drives the localized
// "样板损坏" line.
//
using System;
using System.Collections.Generic;
using System.Globalization;

namespace AE2DeepSpace.Core
{
    // DTOs (JSON contract)

    [Serializable]
    public sealed class PatternData
    {
        public int v;
        public string kind;
        public List<StackSpec> inputs = new List<StackSpec>();
        public List<StackSpec> outputs = new List<StackSpec>();
        public int primary;

        public PatternData Clone()
        {
            PatternData copy = new PatternData
            {
                v = v,
                kind = kind,
                primary = primary,
            };
            if (inputs != null)
            {
                foreach (StackSpec spec in inputs)
                {
                    copy.inputs.Add(spec?.Clone());
                }
            }

            if (outputs != null)
            {
                foreach (StackSpec spec in outputs)
                {
                    copy.outputs.Add(spec?.Clone());
                }
            }

            return copy;
        }

        /// <summary>Fills missing lists, drops null lines, clamps the primary index, sets v.</summary>
        public void Normalize()
        {
            v = Ae2.JSON_VERSION;
            if (string.IsNullOrEmpty(kind))
            {
                kind = Ae2.PATTERN_KIND_CRAFTING;
            }

            inputs = Clean(inputs);
            outputs = Clean(outputs);
            if (outputs.Count == 0)
            {
                primary = 0;
            }
            else if (primary < 0 || primary >= outputs.Count)
            {
                primary = 0;
            }

            foreach (StackSpec spec in inputs)
            {
                NormalizeSpec(spec);
            }

            foreach (StackSpec spec in outputs)
            {
                NormalizeSpec(spec);
            }
        }

        private static List<StackSpec> Clean(List<StackSpec> source)
        {
            List<StackSpec> result = new List<StackSpec>();
            if (source == null)
            {
                return result;
            }

            foreach (StackSpec spec in source)
            {
                if (spec != null)
                {
                    result.Add(spec);
                }
            }

            return result;
        }

        private static void NormalizeSpec(StackSpec spec)
        {
            if (!string.IsNullOrEmpty(spec.fluid))
            {
                spec.id = null;
                spec.exact = false;
                spec.stateKey = null;
            }
            else
            {
                spec.fluid = null;
                if (!spec.exact || string.IsNullOrEmpty(spec.stateKey))
                {
                    spec.stateKey = null;
                }
            }
        }
    }

    /// <summary>
    /// One input or output line. See the units table in the file header; duplicate ids are allowed
    /// and stay separate lines (AE2 semantics).
    /// </summary>
    [Serializable]
    public sealed class StackSpec
    {
        public string id;
        public int n;
        public bool exact;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string stateKey;
        public string fluid;

        public StackSpec Clone()
        {
            return new StackSpec
            {
                id = id,
                n = n,
                exact = exact,
                stateKey = stateKey,
                fluid = fluid,
            };
        }
    }

    /// <summary>Result of reading AE2_PATTERN_DATA. Never throws; Raw is always preserved.</summary>
    public sealed class PatternReadResult
    {
        public string Raw = string.Empty;
        public PatternData Data;
        public bool HasData;
        public bool IsCorrupt;
    }

    // codec / validation / display

    public static class PatternDataCodec
    {
        // Validation/name/icon caches hold strings only (no GameItem references). Item factory
        // metadata and localized names are stable for the session, so a probe runs once per identifier.
        private static readonly Dictionary<string, string> ItemReasonCache =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> ItemNameCache =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string[]> ItemVisualCache =
            new Dictionary<string, string[]>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> LiquidNameCache =
            new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Serializes a pattern payload exactly as given (no normalization).</summary>
        public static string Serialize(PatternData data)
        {
            return SnapshotCodec.SerializeDto(data);
        }

        /// <summary>Deserializes a payload; null on empty/malformed input. Never throws.</summary>
        public static PatternData Deserialize(string json)
        {
            return SnapshotCodec.DeserializeDto<PatternData>(json);
        }

        /// <summary>
        /// Normalizes and re-serializes a pattern JSON string so payloads encoded before and after
        /// optional fields (such as <see cref="StackSpec.stateKey"/>) compare equal. Never throws.
        /// </summary>
        public static string CanonicalJson(string json)
        {
            if (string.IsNullOrEmpty(json))
            {
                return string.Empty;
            }

            PatternData parsed = Deserialize(json);
            if (parsed == null)
            {
                return json;
            }

            parsed.Normalize();
            return Serialize(parsed) ?? json;
        }

        /// <summary>
        /// True when two serialized pattern JSON strings represent the same normalized pattern.
        /// Handles legacy payloads that omit null optional fields alongside newer ones that emit them.
        /// </summary>
        public static bool AreEquivalent(string jsonA, string jsonB)
        {
            if (string.IsNullOrEmpty(jsonA) || string.IsNullOrEmpty(jsonB))
            {
                return false;
            }

            if (string.Equals(jsonA, jsonB, StringComparison.Ordinal))
            {
                return true;
            }

            return string.Equals(CanonicalJson(jsonA), CanonicalJson(jsonB), StringComparison.Ordinal);
        }

        /// <summary>
        /// Reads state.dict directly : `state` is the authoritative tag set the
        /// save writes, and a read must not create a tag on modifiedState.
        /// </summary>
        public static string ReadRaw(GameItem item)
        {
            if (item == null || item.state == null || item.state.dict == null)
            {
                return string.Empty;
            }

            try
            {
                if (!item.state.dict.TryGetValue(Ae2.AE2_PATTERN_DATA, out TagState tag) || tag == null)
                {
                    return string.Empty;
                }

                return tag.GetString() ?? string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        /// <summary>
        /// Same payload read as <see cref="Read"/>, but from an ItemSnapshot (a network variant's
        /// sample). Used by the 样板 page when a pattern is dragged straight out of the AE network:
        /// the stored variant is read without materializing/consuming an item. Never throws.
        /// </summary>
        public static PatternReadResult ReadSnapshot(ItemSnapshot snapshot)
        {
            PatternReadResult result = new PatternReadResult();
            try
            {
                bool hasTag = false;
                if (snapshot != null && snapshot.tags != null)
                {
                    foreach (TagSnapshot tag in snapshot.tags)
                    {
                        if (tag == null ||
                            !string.Equals(tag.key, Ae2.AE2_PATTERN_DATA, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        hasTag = tag.enabled;
                        if (hasTag)
                        {
                            result.Raw = tag.valueString ?? string.Empty;
                        }

                        break;
                    }
                }

                if (!hasTag)
                {
                    return result;
                }

                if (string.IsNullOrEmpty(result.Raw))
                {
                    result.IsCorrupt = true;
                    return result;
                }

                PatternData data = Deserialize(result.Raw);
                if (data == null || data.v != Ae2.JSON_VERSION)
                {
                    result.IsCorrupt = true;
                    return result;
                }

                if (data.inputs == null)
                {
                    data.inputs = new List<StackSpec>();
                }

                if (data.outputs == null)
                {
                    data.outputs = new List<StackSpec>();
                }

                result.Data = data;
                result.HasData = true;
            }
            catch (Exception)
            {
                result.IsCorrupt = !string.IsNullOrEmpty(result.Raw);
            }

            return result;
        }

        /// <summary>
        /// Reads a pattern item. Missing data means a blank pattern (not corrupt). Malformed JSON or
        /// an unknown version is corrupt: Raw stays available, nothing is deleted or rewritten.
        /// </summary>
        public static PatternReadResult Read(GameItem item)
        {
            PatternReadResult result = new PatternReadResult();
            try
            {
                bool hasTag = false;
                if (item != null && item.state != null && item.state.dict != null &&
                    item.state.dict.TryGetValue(Ae2.AE2_PATTERN_DATA, out TagState rawTag) &&
                    rawTag != null && rawTag.IsEnabled())
                {
                    hasTag = true;
                    result.Raw = rawTag.GetString() ?? string.Empty;
                }

                if (!hasTag)
                {
                    return result; // No payload at all: a blank pattern, not corruption.
                }

                if (string.IsNullOrEmpty(result.Raw))
                {
                    result.IsCorrupt = true; // The tag exists but holds no payload.
                    return result;
                }

                PatternData data = Deserialize(result.Raw);
                if (data == null || data.v != Ae2.JSON_VERSION)
                {
                    result.IsCorrupt = true;
                    return result;
                }

                if (data.inputs == null)
                {
                    data.inputs = new List<StackSpec>();
                }

                if (data.outputs == null)
                {
                    data.outputs = new List<StackSpec>();
                }

                result.Data = data;
                result.HasData = true;
            }
            catch (Exception)
            {
                // A read must never break a tooltip or activation path.
                result.IsCorrupt = !string.IsNullOrEmpty(result.Raw);
            }

            return result;
        }

        /// <summary>
        /// Clears AE2_PATTERN_DATA in place (reset to blank). TagState.Destroy resets the payload and
        /// disables the tag, so Read sees a blank pattern. The item, its uniqueId and its position are
        /// never changed. Never throws; returns false when the game item is unavailable.
        /// </summary>
        public static bool Clear(GameItem item)
        {
            if (item == null)
            {
                return false;
            }

            try
            {
                item.ModifyTag(Ae2.AE2_PATTERN_DATA, tag => tag.Destroy());
                item.EnableTag(Ae2.AE2_PATTERN_TAG);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Validates then writes AE2_PATTERN_DATA. On failure the item is untouched and reasonKey is a
        /// localization key (never prose). Never throws.
        /// </summary>
        public static bool TryWrite(GameItem item, PatternData data, out string reasonKey)
        {
            reasonKey = null;
            if (item == null)
            {
                reasonKey = Ae2.UI_PATTERN_MISSING_ITEM_KEY;
                return false;
            }

            PatternData normalized = data?.Clone();
            if (normalized == null)
            {
                reasonKey = Ae2.UI_PATTERN_REJECT_NO_OUTPUTS_KEY;
                return false;
            }

            normalized.Normalize();
            if (!Validate(normalized, out reasonKey))
            {
                return false;
            }

            string json = Serialize(normalized);
            if (string.IsNullOrEmpty(json))
            {
                reasonKey = Ae2.UI_PATTERN_CREATE_FAILED_KEY;
                return false;
            }

            try
            {
                item.ModifyTag(Ae2.AE2_PATTERN_DATA, tag => tag.Enable().SetString(json));
                item.EnableTag(Ae2.AE2_PATTERN_TAG);
                return true;
            }
            catch (Exception)
            {
                reasonKey = Ae2.UI_PATTERN_CREATE_FAILED_KEY;
                return false;
            }
        }

        // validation

        /// <summary>
        /// at least one input and one output, non-empty ids, n &gt; 0, 81/27 line
        /// limits, and item ids must be ordinary item results (no AE2 parts or patterns, no
        /// containers, no machines, no items with contents). Pattern-line validation stays stricter
        /// than the round-2 network storage whitelist, which does allow patterns/parts to be stored.
        /// Duplicate ids are allowed.
        /// </summary>
        public static bool Validate(PatternData data, out string reasonKey)
        {
            reasonKey = null;
            if (data == null)
            {
                reasonKey = Ae2.UI_PATTERN_REJECT_NO_OUTPUTS_KEY;
                return false;
            }

            if (!IsKnownKind(data.kind))
            {
                reasonKey = Ae2.UI_PATTERN_REJECT_UNKNOWN_KIND_KEY;
                return false;
            }

            int inputCount = data.inputs != null ? data.inputs.Count : 0;
            int outputCount = data.outputs != null ? data.outputs.Count : 0;
            if (inputCount == 0)
            {
                reasonKey = Ae2.UI_PATTERN_REJECT_NO_INPUTS_KEY;
                return false;
            }

            if (outputCount == 0)
            {
                reasonKey = Ae2.UI_PATTERN_REJECT_NO_OUTPUTS_KEY;
                return false;
            }

            if (inputCount > Ae2.MaxPatternInputs)
            {
                reasonKey = Ae2.UI_PATTERN_REJECT_TOO_MANY_INPUTS_KEY;
                return false;
            }

            if (outputCount > Ae2.MaxPatternOutputs)
            {
                reasonKey = Ae2.UI_PATTERN_REJECT_TOO_MANY_OUTPUTS_KEY;
                return false;
            }

            foreach (StackSpec spec in data.inputs)
            {
                if (!ValidateSpec(spec, out reasonKey))
                {
                    return false;
                }
            }

            foreach (StackSpec spec in data.outputs)
            {
                if (!ValidateSpec(spec, out reasonKey))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Validates one line only (used by the editor's pick mode before adding it).</summary>
        public static bool ValidateLine(StackSpec spec, out string reasonKey)
        {
            return ValidateSpec(spec, out reasonKey);
        }

        private static bool ValidateSpec(StackSpec spec, out string reasonKey)
        {
            reasonKey = null;
            if (spec == null)
            {
                reasonKey = Ae2.UI_PATTERN_REJECT_EMPTY_ID_KEY;
                return false;
            }

            if (spec.n <= 0)
            {
                reasonKey = Ae2.UI_PATTERN_REJECT_BAD_COUNT_KEY;
                return false;
            }

            if (!string.IsNullOrEmpty(spec.fluid))
            {
                if (CellStore.FindLiquid(spec.fluid) == null)
                {
                    reasonKey = Ae2.UI_PATTERN_REJECT_UNKNOWN_LIQUID_KEY;
                    return false;
                }

                return true;
            }

            if (string.IsNullOrEmpty(spec.id))
            {
                reasonKey = Ae2.UI_PATTERN_REJECT_EMPTY_ID_KEY;
                return false;
            }

            string itemReason = ValidateItemIdentifier(spec.id);
            if (itemReason != null)
            {
                reasonKey = itemReason;
                return false;
            }

            return true;
        }

        /// <summary>
        /// Probes a factory item for one identifier and applies IsStorable. The probe is never stored
        /// in a container and is destroyed immediately; only the reason key is cached.
        /// </summary>
        private static string ValidateItemIdentifier(string identifier)
        {
            if (string.IsNullOrEmpty(identifier))
            {
                return Ae2.UI_PATTERN_REJECT_EMPTY_ID_KEY;
            }

            if (ItemReasonCache.TryGetValue(identifier, out string cached))
            {
                return cached;
            }

            string reason = null;
            GameItem probe = null;
            try
            {
                if (!DirectoryMaster.Has<GameItem>(identifier))
                {
                    reason = Ae2.UI_PATTERN_REJECT_UNKNOWN_ITEM_KEY;
                }
                else
                {
                    probe = DirectoryMaster.Item(identifier, false);
                    if (probe == null)
                    {
                        reason = Ae2.UI_PATTERN_REJECT_UNKNOWN_ITEM_KEY;
                    }
                    else if (probe.IsTag(Ae2.AE2_PATTERN_TAG))
                    {
                        // Patterns also carry AE2_PART_TAG (factory-wide), so check the pattern tag
                        // first to report the more specific 样板 reason.
                        reason = Ae2.UI_PATTERN_REJECT_PATTERN_KEY;
                    }
                    else if (probe.IsTag(Ae2.AE2_PART_TAG))
                    {
                        // Round 2: AE2 parts are storable in the network, but they are still not valid
                        // pattern inputs/outputs (validation stays stricter than the storage whitelist).
                        reason = Ae2.UI_PATTERN_REJECT_AE2_PART_KEY;
                    }
                    else if (!SnapshotCodec.IsStorable(probe, out string storageReason))
                    {
                        reason = MapStorageReason(storageReason);
                    }
                }
            }
            catch (Exception)
            {
                reason = Ae2.UI_PATTERN_REJECT_UNKNOWN_ITEM_KEY;
            }
            finally
            {
                DestroyProbe(probe);
            }

            ItemReasonCache[identifier] = reason;
            return reason;
        }

        private static string MapStorageReason(string storageReason)
        {
            if (string.Equals(storageReason, Ae2.REJECT_AE2_PART_KEY, StringComparison.Ordinal))
            {
                return Ae2.UI_PATTERN_REJECT_AE2_PART_KEY;
            }

            if (string.Equals(storageReason, Ae2.REJECT_PATTERN_KEY, StringComparison.Ordinal))
            {
                return Ae2.UI_PATTERN_REJECT_PATTERN_KEY;
            }

            if (string.Equals(storageReason, Ae2.REJECT_CONTAINER_KEY, StringComparison.Ordinal))
            {
                return Ae2.UI_PATTERN_REJECT_CONTAINER_KEY;
            }

            if (string.Equals(storageReason, Ae2.REJECT_MACHINE_KEY, StringComparison.Ordinal))
            {
                return Ae2.UI_PATTERN_REJECT_MACHINE_KEY;
            }

            if (string.Equals(storageReason, Ae2.REJECT_CONTENT_KEY, StringComparison.Ordinal))
            {
                return Ae2.UI_PATTERN_REJECT_CONTENT_KEY;
            }

            return Ae2.UI_PATTERN_REJECT_UNKNOWN_ITEM_KEY;
        }

        private static void DestroyProbe(GameItem probe)
        {
            if (probe == null)
            {
                return;
            }

            try
            {
                probe.Destroy(); // 202358: unparented, so this only destroys the probe.
            }
            catch (Exception)
            {
                // A probe must never leak an exception into validation.
            }
        }

        public static bool IsKnownKind(string kind)
        {
            return string.Equals(kind, Ae2.PATTERN_KIND_CRAFTING, StringComparison.Ordinal) ||
                string.Equals(kind, Ae2.PATTERN_KIND_PROCESSING, StringComparison.Ordinal);
        }

        // display helpers

        public static int PrimaryIndex(PatternData data)
        {
            if (data?.outputs == null || data.outputs.Count == 0)
            {
                return 0;
            }

            return data.primary < 0 || data.primary >= data.outputs.Count ? 0 : data.primary;
        }

        public static string KindLabel(string kind)
        {
            return ModHelper.GetLocalized(Ae2.MOD_ID,
                string.Equals(kind, Ae2.PATTERN_KIND_PROCESSING, StringComparison.Ordinal)
                    ? Ae2.UI_PATTERN_KIND_PROCESSING_KEY
                    : Ae2.UI_PATTERN_KIND_CRAFTING_KEY);
        }

        /// <summary>Localized item/liquid display name; unknown ids fall back to the raw id.</summary>
        public static string DisplayName(StackSpec spec)
        {
            if (spec == null)
            {
                return string.Empty;
            }

            if (!string.IsNullOrEmpty(spec.fluid))
            {
                return LiquidDisplayName(spec.fluid);
            }

            return ItemDisplayName(spec.id);
        }

        public static string ItemDisplayName(string identifier)
        {
            if (string.IsNullOrEmpty(identifier))
            {
                return string.Empty;
            }

            if (ItemNameCache.TryGetValue(identifier, out string cached))
            {
                return cached;
            }

            string name = identifier;
            GameItem probe = null;
            try
            {
                if (DirectoryMaster.Has<GameItem>(identifier))
                {
                    probe = DirectoryMaster.Item(identifier, false);
                    if (probe != null)
                    {
                        string display = probe.GetDisplayName(false);
                        if (!string.IsNullOrEmpty(display))
                        {
                            name = display;
                        }
                    }
                }
            }
            catch (Exception)
            {
                name = identifier;
            }
            finally
            {
                DestroyProbe(probe);
            }

            ItemNameCache[identifier] = name;
            return name;
        }

        public static string LiquidDisplayName(string liquidId)
        {
            if (string.IsNullOrEmpty(liquidId))
            {
                return string.Empty;
            }

            if (LiquidNameCache.TryGetValue(liquidId, out string cached))
            {
                return cached;
            }

            Liquid liquid = CellStore.FindLiquid(liquidId);
            string name = liquid != null && !string.IsNullOrEmpty(liquid.displayName)
                ? liquid.displayName
                : liquidId;
            LiquidNameCache[liquidId] = name;
            return name;
        }

        /// <summary>Item sprite atlas/path for list/editor icons; null when unknown.</summary>
        public static string[] ItemVisual(string identifier)
        {
            if (string.IsNullOrEmpty(identifier))
            {
                return null;
            }

            if (ItemVisualCache.TryGetValue(identifier, out string[] cached))
            {
                return cached;
            }

            string[] visual = null;
            GameItem probe = null;
            try
            {
                if (DirectoryMaster.Has<GameItem>(identifier))
                {
                    probe = DirectoryMaster.Item(identifier, false);
                    if (probe != null)
                    {
                        visual = new[] { probe.spriteAtlasPath, probe.spritePath };
                    }
                }
            }
            catch (Exception)
            {
                visual = null;
            }
            finally
            {
                DestroyProbe(probe);
            }

            ItemVisualCache[identifier] = visual;
            return visual;
        }

        /// <summary>
        /// Compact list-row/tooltip summary: primary output name × n plus the input count.
        /// Items use an exact unit count; fluids use whole millilitres (µL / 1000).
        /// </summary>
        public static string Summary(PatternData data)
        {
            if (data?.outputs == null || data.outputs.Count == 0)
            {
                return string.Empty;
            }

            StackSpec primary = data.outputs[PrimaryIndex(data)];
            string count = primary == null
                ? "0"
                : primary.fluid != null && primary.fluid.Length > 0
                    ? FormatMillilitres(primary.n)
                    : FormatExactUnits(primary.n);
            int inputCount = data.inputs != null ? data.inputs.Count : 0;
            return ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.UI_PATTERN_SUMMARY_KEY,
                DisplayName(primary), count, inputCount);
        }

        /// <summary>One full line, e.g. "Scrap metal ×8" or "Water bottle 1,000,000 µL (主)".</summary>
        public static string FormatSpec(StackSpec spec, bool primary, bool includePrimaryMark)
        {
            return FormatSpec(spec, primary, includePrimaryMark, false);
        }

        /// <summary>
        /// One full line. <paramref name="useMillilitres"/> converts fluid µL to mL (editor rows and
        /// the read-only preview); the Shift tooltip deliberately keeps exact µL.
        /// </summary>
        public static string FormatSpec(StackSpec spec, bool primary, bool includePrimaryMark,
            bool useMillilitres)
        {
            if (spec == null)
            {
                return string.Empty;
            }

            string text = !string.IsNullOrEmpty(spec.fluid)
                ? DisplayName(spec) + " " +
                    (useMillilitres ? FormatMillilitres(spec.n) : FormatExactVolume(spec.n))
                : DisplayName(spec) + " ×" + FormatExactUnits(spec.n);
            if (includePrimaryMark && primary)
            {
                text += " " + ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.UI_PATTERN_PRIMARY_MARK_KEY);
            }

            return text;
        }

        /// <summary>Exact integer millilitres for UI rows (µL / 1000, like Cells/terminal).</summary>
        public static string FormatMillilitres(int microLitres)
        {
            long millilitres = microLitres / 1000L;
            return millilitres.ToString("N0", CultureInfo.InvariantCulture) + " mL";
        }

        private static string FormatExactUnits(int count)
        {
            return count.ToString("N0", CultureInfo.InvariantCulture);
        }

        private static string FormatExactVolume(int microLitres)
        {
            return microLitres.ToString("N0", CultureInfo.InvariantCulture) + " µL";
        }
    }
}
