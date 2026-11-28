// lossless-ish GameItem snapshot layer .
//
// Every game member read/written here is recorded in docs/Decompile line references are
// to the full reference at game assembly
//
// Design rules:
// * DTOs are [Serializable] classes with PUBLIC FIELDS and LISTS, never dictionaries .
// * Serialization uses the game's bundled Newtonsoft.Json, NOT UnityEngine.JsonUtility. Proven in-game
// on 2026-11-10: JsonUtility.ToJson silently omitted every field whose type is a custom class from
// this runtime-loaded mod assembly (shape, modifiedShape, tags, features survived as null/empty),
// while scalars and List<string> were kept. Json.NET has no such restriction, and the ModdingGuide
// "能力声明与扫描器" lists Newtonsoft.Json without TypeNameHandling as free - never set
// TypeNameHandling, and reference the game's copy (Private=false) rather than shipping one.
// * TagState has no type discriminator: all of valueEnabled/valueInt/valueFloat/valueLong/
// valueDouble/valueBool/valueString coexist (203132-203145, 203153) and the game save writes all
// of them (SaveItemNode.OnBeforeSerialize, 227320-227332). We therefore copy every field verbatim
// instead of guessing a type.
// * No reflection anywhere. A field with no public reader/writer is either captured through a public
// read method or deliberately skipped (and named in the report / restoreWarnings), never reflected.
using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;

namespace AE2DeepSpace.Core
{
    // DTOs (JSON contract)

    [Serializable]
    public sealed class ItemSnapshot
    {
        public int v;
        public string identifier;
        public int unitCount;
        public string name;
        public string shortDescription;
        public string flavorText;
        public string customText;
        public long unitValue;
        public long unitBaseValue;
        public long lateUnitValue;
        public long backupUnitValue;
        public string spriteAtlasPath;
        public string spritePath;
        public List<string> itemTypes = new List<string>();
        public List<TagSnapshot> tags = new List<TagSnapshot>();

        // says capture item.shape (authoritative) and record modifiedShape if it differs.
        // They CAN differ: ValidateShapeState/ComputeModifiedShapeState folds parent item/inventory
        // shape + state modifiers into modifiedShape (200232-200297). Both are captured so a restore
        // can reproduce the exact pair the way SaveManager does (227397-227398 / 227503-227504).
        public ShapeSnapshot shape;
        public ShapeSnapshot modifiedShape;

        public List<FeatureSnapshot> features = new List<FeatureSnapshot>();
    }

    /// <summary>
    /// Verbatim copy of one TagState. The game's save writes the same six value fields plus enabled
    /// (227320-227332), so a "typed" snapshot would silently drop data.
    /// Field/property sources: valueEnabled 203132, valueInt 203137, valueFloat 203139,
    /// valueLong 203141, valueDouble 203143, valueBool 203145, valueString property 203153.
    /// Getters GetString/GetInt/GetFloat/GetLong/GetDouble/GetBool are at 203225-203253 and the
    /// matching setters SetString/SetInt/SetFloat/SetLong/SetDouble/SetBool at 203255-203289.
    /// TagState is constructed per key by TagSystem.GetTag -> InitTagString (203361-203375), which
    /// sets identifier=key and identifierName=StringToDisplayString(key); no separate type tag exists.
    /// </summary>
    [Serializable]
    public sealed class TagSnapshot
    {
        public string key;
        public bool enabled;
        public int valueInt;
        public float valueFloat;
        public long valueLong;
        public double valueDouble;
        public bool valueBool;
        public string valueString;
    }

    /// <summary>
    /// GridShape fields: minX 193431, minY 193434, flipped 193465, orientation 193468, width 193471,
    /// height 193474 (GridShapeBuilder) and the GridShape contract 193161-193185. The occupied cells
    /// are captured through GridShape.GetLocal (interface default method 193185 / impl 193665) as a
    /// row-major '0'/'1' string, never through GridShapeBuilder's private data array.
    /// outside mirrors GridShape.GetOutsideBounds (193187-193190), backed by GridShapeBuilder.outside
    /// (193428/193612). It is stored as int so JsonUtility never has to handle byte.
    /// </summary>
    [Serializable]
    public sealed class ShapeSnapshot
    {
        public int width;
        public int height;
        public int orientation;
        public bool flipped;
        public int minX;
        public int minY;
        public int outside;
        public string mask;
    }

    /// <summary>
    /// Public surface of ItemFeature (138550-138643) plus the private fields that expose a public
    /// getter/setter pair. Condition fields are nested copies of ItemCondition (137594-137624).
    /// The private `initiallyShown` field (138594) is intentionally NOT captured: it has a public
    /// getter only (IsInitiallyShown, 138709) and no setter, and the scanner may reject reflection on
    /// external members. This is an accepted cosmetic loss (the game itself does not persist it).
    /// usePreExposeValue/preExposeValueModifier have no getters; they are captured best-effort from
    /// the public display/value helpers and flagged in the report.
    /// </summary>
    [Serializable]
    public sealed class FeatureSnapshot
    {
        // ItemFeature public fields
        public int featureType;          // FeatureType 138573
        public int valueStage;           // ValueStage 138576
        public int parentItemUniqueId;   // 138579 (reassigned on restore; never compared)
        public bool isExposing;
        public bool useCondition;
        public bool isExposable;
        public bool isPublicHidden;
        public int customIntValue1;
        public bool isDisabled;

        // ItemFeature public settable properties
        public string identifier;
        public string category;
        public bool isFeatureMatch;

        // Private fields with a public getter AND setter (full fidelity, no reflection)
        public string publicDisplay;     // publicDisplay 138582; read via GetBaseFakeDisplay 138831, write SetPublicDisplay 138887
        public string actualDisplay;     // actualDisplay 138585; read via GetBaseRealDisplay 138822, write SetActualDisplay 138893
        public string removedByTool;     // removedByTool 138588; read via GetToolNeeded 138954, write SetTool 138948
        public int valueModifier;        // valueModifier 138591; read via GetActualValueModifier 138719, write SetValueModifier 138899
        public bool isFeatureExposed;    // isFeatureExposed 138597; read via IsExposed 138714, write SetExposed 138993
        public bool isFeatureDiscovered; // isFeatureDiscovered 138603; read via IsFeatureDiscovered 138847, write SetFeatureDiscovered 138852

        // Private fields with only partial public access (best-effort, see ReadPreExpose)
        public int preExposeValueModifier; // preExposeValueModifier 138618
        public bool usePreExposeValue;     // usePreExposeValue 138615

        public ConditionSnapshot fakeCondition;
        public ConditionSnapshot realCondition;
    }

    /// <summary>
    /// ItemCondition is entirely public fields (137594-137624). originally omitted
    /// `identifier` (137600); it is included here.
    /// </summary>
    [Serializable]
    public sealed class ConditionSnapshot
    {
        public string display;
        public string identifier;
        public int modValue;
        public int modValueDisplay;
        public bool isTransformative;
        public string category;
        public bool hiddenAsPublic;
        public int customValue;
        public string onActivateActionId;
        public int compareValue;
    }

    // capture / restore / compare

    public static class SnapshotCodec
    {
        // JSON

        /// <summary>
        /// Serializes a snapshot with the game's bundled Json.NET. Never enable TypeNameHandling: the
        /// scanner treats it as dynamic-code, and a snapshot never needs polymorphic type names.
        /// </summary>
        public static string Serialize(ItemSnapshot snapshot)
        {
            return snapshot == null ? null : JsonConvert.SerializeObject(snapshot, Formatting.None);
        }

        public static ItemSnapshot Deserialize(string json)
        {
            if (string.IsNullOrEmpty(json))
            {
                return null;
            }

            try
            {
                return JsonConvert.DeserializeObject<ItemSnapshot>(json);
            }
            catch (JsonException)
            {
                // Callers (cells, terminal) must treat a corrupt payload as unreadable, never throw.
                return null;
            }
        }

        /// <summary>
        /// Serializes any of the mod's small JSON DTOs (e.g. BusConfig) with the game's bundled
        /// Json.NET. Kept generic so there is exactly one serializer configuration in the mod; never
        /// enable TypeNameHandling .
        /// </summary>
        public static string SerializeDto<T>(T dto) where T : class
        {
            return dto == null ? null : JsonConvert.SerializeObject(dto, Formatting.None);
        }

        /// <summary>Deserializes a small JSON DTO; a corrupt payload returns null instead of throwing.</summary>
        public static T DeserializeDto<T>(string json) where T : class
        {
            if (string.IsNullOrEmpty(json))
            {
                return null;
            }

            try
            {
                return JsonConvert.DeserializeObject<T>(json);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        // Capture

        /// <summary>
        /// Captures a lossless snapshot from item.state (the authoritative tag set saved by the game,
        /// SaveManager.EncodeNode 227396). modifiedState is a derived clone (ValidateShapeState
        /// 200209-200230) and is NOT used as the tag source.
        /// </summary>
        public static ItemSnapshot Capture(GameItem item)
        {
            if (item == null)
            {
                return null;
            }

            ItemSnapshot snapshot = new ItemSnapshot
            {
                v = Ae2.JSON_VERSION,
                identifier = item.identifier,
                unitCount = item.unitCount,
                name = item.name,
                shortDescription = item.shortDescription,
                flavorText = item.flavorText,
                customText = item.customText,
                unitValue = item.unitValue,
                unitBaseValue = item.unitBaseValue,
                lateUnitValue = item.lateUnitValue,
                backupUnitValue = item.backupUnitValue,
                spriteAtlasPath = item.spriteAtlasPath,
                spritePath = item.spritePath,
                itemTypes = item.itemTypes != null ? new List<string>(item.itemTypes) : new List<string>(),
                tags = CaptureTags(item.state),
                shape = CaptureShape(item.shape),
                modifiedShape = CaptureShape(item.modifiedShape),
                features = CaptureFeatures(item.itemFeatures),
            };

            return snapshot;
        }

        private static List<TagSnapshot> CaptureTags(TagSystem state)
        {
            List<TagSnapshot> result = new List<TagSnapshot>();
            if (state == null || state.dict == null)
            {
                return result;
            }

            // Deterministic JSON: sort by key with ordinal comparison.
            List<string> keys = new List<string>(state.dict.Keys);
            keys.Sort(StringComparer.Ordinal);
            foreach (string key in keys)
            {
                TagState tag = state.dict[key];
                if (tag == null)
                {
                    continue;
                }

                result.Add(new TagSnapshot
                {
                    key = key,
                    enabled = tag.valueEnabled,
                    valueInt = tag.valueInt,
                    valueFloat = tag.valueFloat,
                    valueLong = tag.valueLong,
                    valueDouble = tag.valueDouble,
                    valueBool = tag.valueBool,
                    valueString = tag.valueString ?? string.Empty,
                });
            }

            return result;
        }

        private static ShapeSnapshot CaptureShape(GridShape shape)
        {
            if (shape == null)
            {
                return null;
            }

            int width = Math.Max(0, shape.width);
            int height = Math.Max(0, shape.height);
            StringBuilder mask = new StringBuilder(width * height);
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    // GetLocal returns the local mask cell (193665-193672); nonzero means occupied.
                    mask.Append(shape.GetLocal(x, y) == 0 ? '0' : '1');
                }
            }

            return new ShapeSnapshot
            {
                width = width,
                height = height,
                orientation = shape.orientation,
                flipped = shape.flipped,
                minX = shape.minX,
                minY = shape.minY,
                outside = shape.GetOutsideBounds(),
                mask = mask.ToString(),
            };
        }

        private static List<FeatureSnapshot> CaptureFeatures(List<ItemFeature> features)
        {
            List<FeatureSnapshot> result = new List<FeatureSnapshot>();
            if (features == null)
            {
                return result;
            }

            foreach (ItemFeature feature in features)
            {
                if (feature == null)
                {
                    continue;
                }

                int preExposeValue;
                bool usePreExposeValue;
                ReadPreExpose(feature, out preExposeValue, out usePreExposeValue);

                result.Add(new FeatureSnapshot
                {
                    featureType = (int)feature.featureType,
                    valueStage = (int)feature.valueStage,
                    parentItemUniqueId = feature.parentItemUniqueId,
                    isExposing = feature.isExposing,
                    useCondition = feature.useCondition,
                    isExposable = feature.isExposable,
                    isPublicHidden = feature.isPublicHidden,
                    customIntValue1 = feature.customIntValue1,
                    isDisabled = feature.isDisabled,
                    identifier = feature.identifier,
                    category = feature.category,
                    isFeatureMatch = feature.isFeatureMatch,
                    publicDisplay = feature.GetBaseFakeDisplay(),
                    actualDisplay = feature.GetBaseRealDisplay(),
                    removedByTool = feature.GetToolNeeded(),
                    valueModifier = feature.GetActualValueModifier(),
                    isFeatureExposed = feature.IsExposed(),
                    isFeatureDiscovered = feature.IsFeatureDiscovered(),
                    preExposeValueModifier = preExposeValue,
                    usePreExposeValue = usePreExposeValue,
                    fakeCondition = CaptureCondition(feature.fakeCondition),
                    realCondition = CaptureCondition(feature.realCondition),
                });
            }

            return result;
        }

        private static ConditionSnapshot CaptureCondition(ItemCondition condition)
        {
            if (condition == null)
            {
                return null;
            }

            return new ConditionSnapshot
            {
                display = condition.display,
                identifier = condition.identifier,
                modValue = condition.modValue,
                modValueDisplay = condition.modValueDisplay,
                isTransformative = condition.isTransformative,
                category = condition.category,
                hiddenAsPublic = condition.hiddenAsPublic,
                customValue = condition.customValue,
                onActivateActionId = condition.onActivateActionId,
                compareValue = condition.compareValue,
            };
        }

        // preExposeValueModifier/usePreExposeValue are private with no getter (138615/138618). The
        // public helpers fully determine them when useCondition is false:
        // GetFakeValueModifier -> preExposeValueModifier (138728-138735)
        // GetCurrentValueMod -> preExposeValueModifier only when usePreExposeValue (138927-138946)
        // When useCondition is true the real/fake condition drives everything, so these two fields do
        // not affect behaviour; we store 0/false and note the limitation in the report.
        private static void ReadPreExpose(ItemFeature feature, out int value, out bool used)
        {
            if (feature.useCondition)
            {
                value = 0;
                used = false;
                return;
            }

            value = feature.GetFakeValueModifier();
            used = !feature.IsExposed() && value != 0 && feature.GetCurrentValueMod() == value;
        }

        // Restore

        public static GameItem Restore(ItemSnapshot snapshot)
        {
            return Restore(snapshot, null);
        }

        /// <summary>
        /// Rebuilds a brand-new GameItem. Mirrors SaveManager.DecodeNodesInternal (227493-227520):
        /// DirectoryMaster.Item assigns a fresh uniqueId + ownership (8472-8494); state and
        /// modifiedState are both set from the captured tag set; shape and modifiedShape are assigned
        /// directly (227503-227504) instead of through SetShape, because SetShape recomputes
        /// modifiedShape from the OLD transform (200209-200214) and would drop the captured
        /// orientation/flip/offset. contentWindow/examineWindow are never restored.
        /// </summary>
        public static GameItem Restore(ItemSnapshot snapshot, List<string> restoreWarnings)
        {
            if (snapshot == null || string.IsNullOrEmpty(snapshot.identifier))
            {
                return null;
            }

            // Unknown identifiers (removed items in an old cell/network payload) must not become the
            // base game's empty dummy item: restore them as null and let the caller keep or re-report
            // the stored data. DirectoryMaster.Item(unknown) would otherwise return a dummy.
            if (!DirectoryMaster.Has<GameItem>(snapshot.identifier))
            {
                CellStore.Log?.Warning("Snapshot references unknown item identifier '" +
                    snapshot.identifier + "'; restore skipped");
                return null;
            }

            GameItem item = DirectoryMaster.Item(snapshot.identifier);
            if (item == null)
            {
                return null;
            }

            item.unitCount = snapshot.unitCount;
            item.name = snapshot.name;
            item.shortDescription = snapshot.shortDescription;
            item.flavorText = snapshot.flavorText;
            item.customText = snapshot.customText;
            item.unitValue = snapshot.unitValue;
            item.unitBaseValue = snapshot.unitBaseValue;
            item.lateUnitValue = snapshot.lateUnitValue;
            item.backupUnitValue = snapshot.backupUnitValue;
            item.itemTypes = snapshot.itemTypes != null ? new List<string>(snapshot.itemTypes) : new List<string>();
            item.SetSprite(snapshot.spriteAtlasPath, snapshot.spritePath);

            item.state = BuildTagSystem(snapshot.tags);
            item.modifiedState = item.state.Clone();

            if (snapshot.shape != null)
            {
                GridShape shape = BuildShape(snapshot.shape);
                if (shape != null)
                {
                    item.shape = shape;
                }
            }

            if (snapshot.modifiedShape != null)
            {
                GridShape modified = BuildShape(snapshot.modifiedShape);
                if (modified != null)
                {
                    item.modifiedShape = modified;
                }
            }
            else if (snapshot.shape != null && item.shape != null)
            {
                item.modifiedShape = item.shape.Clone();
            }

            item.itemFeatures = new List<ItemFeature>();
            if (snapshot.features != null)
            {
                int uniqueId = item.GetUniqueID();
                foreach (FeatureSnapshot feature in snapshot.features)
                {
                    if (feature == null)
                    {
                        continue;
                    }

                    item.itemFeatures.Add(BuildFeature(feature, uniqueId, restoreWarnings));
                }
            }

            return item;
        }

        private static TagSystem BuildTagSystem(List<TagSnapshot> tags)
        {
            TagSystem state = new TagSystem();
            if (tags == null)
            {
                return state;
            }

            foreach (TagSnapshot snapshot in tags)
            {
                if (snapshot == null || string.IsNullOrEmpty(snapshot.key))
                {
                    continue;
                }

                // GetTag creates the TagState with the key as identifier (203361-203375), then every
                // value field is written verbatim (setters 203255-203289 / public fields 203132-203145).
                TagState tag = state.GetTag(snapshot.key);
                tag.valueEnabled = snapshot.enabled;
                tag.valueInt = snapshot.valueInt;
                tag.valueFloat = snapshot.valueFloat;
                tag.valueLong = snapshot.valueLong;
                tag.valueDouble = snapshot.valueDouble;
                tag.valueBool = snapshot.valueBool;
                tag.valueString = snapshot.valueString ?? string.Empty;
            }

            return state;
        }

        private static GridShape BuildShape(ShapeSnapshot snapshot)
        {
            if (snapshot == null)
            {
                return null;
            }

            int width = snapshot.width > 0 ? snapshot.width : 1;
            int height = snapshot.height > 0 ? snapshot.height : 1;
            string mask = snapshot.mask ?? string.Empty;
            int expected = width * height;
            if (mask.Length != expected)
            {
                char[] cells = new char[expected];
                for (int i = 0; i < expected; i++)
                {
                    cells[i] = i < mask.Length && mask[i] == '1' ? '1' : '0';
                }
                mask = new string(cells);
            }

            // SetData(string,int) decodes '0'/'1' into the byte mask (193580-193593).
            // SetTransform(int,int,bool,int) restores offset/flip/rotation (193555-193566).
            // SetDataOutside restores GetOutsideBounds (193612-193616); captured values are 0-255.
            GridShapeBuilder builder = new GridShapeBuilder()
                .SetData(mask, width)
                .SetDataOutside((byte)snapshot.outside)
                .SetTransform(snapshot.minX, snapshot.minY, snapshot.flipped, snapshot.orientation);
            return builder;
        }

        private static ItemFeature BuildFeature(FeatureSnapshot snapshot, int parentUniqueId, List<string> restoreWarnings)
        {
            // ItemFeature has a public parameterless constructor (138645-138649).
            ItemFeature feature = new ItemFeature
            {
                featureType = (ItemFeature.FeatureType)snapshot.featureType,
                valueStage = (ItemFeature.ValueStage)snapshot.valueStage,
                identifier = snapshot.identifier,
                category = snapshot.category,
                isFeatureMatch = snapshot.isFeatureMatch,
                isExposing = snapshot.isExposing,
                isExposable = snapshot.isExposable,
                isPublicHidden = snapshot.isPublicHidden,
                customIntValue1 = snapshot.customIntValue1,
                isDisabled = snapshot.isDisabled,
                useCondition = snapshot.useCondition,
                fakeCondition = BuildCondition(snapshot.fakeCondition),
                realCondition = BuildCondition(snapshot.realCondition),
            };

            feature.SetTool(snapshot.removedByTool);
            feature.SetPublicDisplay(snapshot.publicDisplay);
            feature.SetActualDisplay(snapshot.actualDisplay);
            feature.SetValueModifier(snapshot.valueModifier);
            // SetPreExposedValueMod writes both the value and the use flag (138911-138916), so the
            // best-effort pre-expose pair round-trips when it was inferable during capture.
            feature.SetPreExposedValueMod(snapshot.preExposeValueModifier, snapshot.usePreExposeValue);
            feature.SetFeatureDiscovered(snapshot.isFeatureDiscovered);

            // SetExposed is public (138993) but executes the exposed/fake condition's on-activate
            // action (138996-139006). Skip it when that would mutate the item, and record the skip.
            if (WouldRunConditionAction(snapshot))
            {
                if (restoreWarnings != null)
                {
                    restoreWarnings.Add("feature '" + (snapshot.identifier ?? "?") +
                        "': exposed state not restored (condition on-activate action would run)");
                }
            }
            else
            {
                feature.SetExposed(snapshot.isFeatureExposed);
            }

            // Direct list insertion instead of AddItemFeature (201171-201190): AddItemFeature also
            // executes condition actions and dedupes by identifier, neither of which belongs in a
            // pure restore. The parent link is the one thing it does that we must reproduce.
            feature.parentItemUniqueId = parentUniqueId;
            return feature;
        }

        private static bool WouldRunConditionAction(FeatureSnapshot snapshot)
        {
            if (!snapshot.useCondition)
            {
                return false;
            }

            // SetExposed dereferences realCondition/fakeCondition whenever useCondition is true
            // (138996-139006), so a missing condition must also be treated as "do not call".
            ConditionSnapshot active = snapshot.isFeatureExposed ? snapshot.realCondition : snapshot.fakeCondition;
            return active == null || !string.IsNullOrEmpty(active.onActivateActionId);
        }

        private static ItemCondition BuildCondition(ConditionSnapshot snapshot)
        {
            if (snapshot == null)
            {
                return null;
            }

            return new ItemCondition
            {
                display = snapshot.display,
                identifier = snapshot.identifier,
                modValue = snapshot.modValue,
                modValueDisplay = snapshot.modValueDisplay,
                isTransformative = snapshot.isTransformative,
                category = snapshot.category,
                hiddenAsPublic = snapshot.hiddenAsPublic,
                customValue = snapshot.customValue,
                onActivateActionId = snapshot.onActivateActionId,
                compareValue = snapshot.compareValue,
            };
        }

        // Compare (the self-test oracle)

        /// <summary>
        /// Field-by-field comparison of a snapshot against a live GameItem, including tag-by-tag,
        /// shape, and feature-by-feature (with nested conditions). Returns human-readable mismatches.
        /// parentItemUniqueId is deliberately not compared: Restore intentionally assigns the new
        /// item's uniqueId , so the value is expected to change.
        /// </summary>
        public static List<string> Compare(ItemSnapshot expected, GameItem actual)
        {
            List<string> mismatches = new List<string>();
            if (expected == null)
            {
                mismatches.Add("snapshot: expected is null");
                return mismatches;
            }

            if (actual == null)
            {
                mismatches.Add("item: actual is null");
                return mismatches;
            }

            CompareValue(mismatches, "identifier", expected.identifier, actual.identifier);
            CompareValue(mismatches, "unitCount", expected.unitCount, actual.unitCount);
            CompareValue(mismatches, "name", expected.name, actual.name);
            CompareValue(mismatches, "shortDescription", expected.shortDescription, actual.shortDescription);
            CompareValue(mismatches, "flavorText", expected.flavorText, actual.flavorText);
            CompareValue(mismatches, "customText", expected.customText, actual.customText);
            CompareValue(mismatches, "unitValue", expected.unitValue, actual.unitValue);
            CompareValue(mismatches, "unitBaseValue", expected.unitBaseValue, actual.unitBaseValue);
            CompareValue(mismatches, "lateUnitValue", expected.lateUnitValue, actual.lateUnitValue);
            CompareValue(mismatches, "backupUnitValue", expected.backupUnitValue, actual.backupUnitValue);
            CompareValue(mismatches, "spriteAtlasPath", expected.spriteAtlasPath, actual.spriteAtlasPath);
            CompareValue(mismatches, "spritePath", expected.spritePath, actual.spritePath);

            CompareStringList(mismatches, "itemTypes", expected.itemTypes, actual.itemTypes);
            CompareTags(mismatches, expected.tags, actual.state);
            CompareShape(mismatches, "shape", expected.shape, actual.shape);
            CompareShape(mismatches, "modifiedShape", expected.modifiedShape, actual.modifiedShape);
            CompareFeatures(mismatches, expected.features, actual);

            return mismatches;
        }

        private static void CompareTags(List<string> mismatches, List<TagSnapshot> expected, TagSystem actual)
        {
            Dictionary<string, TagState> actualTags = actual != null && actual.dict != null
                ? actual.dict
                : new Dictionary<string, TagState>();

            int expectedCount = expected != null ? expected.Count : 0;
            if (expected != null)
            {
                foreach (TagSnapshot tag in expected)
                {
                    if (tag == null || string.IsNullOrEmpty(tag.key))
                    {
                        continue;
                    }

                    if (!actualTags.TryGetValue(tag.key, out TagState live) || live == null)
                    {
                        mismatches.Add("tag[" + tag.key + "]: missing");
                        continue;
                    }

                    string prefix = "tag[" + tag.key + "]";
                    CompareValue(mismatches, prefix + ".enabled", tag.enabled, live.valueEnabled);
                    CompareValue(mismatches, prefix + ".valueInt", tag.valueInt, live.valueInt);
                    CompareFloat(mismatches, prefix + ".valueFloat", tag.valueFloat, live.valueFloat);
                    CompareValue(mismatches, prefix + ".valueLong", tag.valueLong, live.valueLong);
                    CompareDouble(mismatches, prefix + ".valueDouble", tag.valueDouble, live.valueDouble);
                    CompareValue(mismatches, prefix + ".valueBool", tag.valueBool, live.valueBool);
                    CompareValue(mismatches, prefix + ".valueString", tag.valueString, live.valueString ?? string.Empty);
                }
            }

            if (actualTags.Count != expectedCount)
            {
                mismatches.Add("tag count: expected " + expectedCount.ToString() + ", actual " + actualTags.Count.ToString());
            }
        }

        private static void CompareShape(List<string> mismatches, string label, ShapeSnapshot expected, GridShape actual)
        {
            if (expected == null && actual == null)
            {
                return;
            }

            if (expected == null || actual == null)
            {
                mismatches.Add(label + ": expected " + (expected == null ? "null" : "a shape") +
                    ", actual " + (actual == null ? "null" : "a shape"));
                return;
            }

            CompareValue(mismatches, label + ".width", expected.width, actual.width);
            CompareValue(mismatches, label + ".height", expected.height, actual.height);
            CompareValue(mismatches, label + ".orientation", expected.orientation, actual.orientation);
            CompareValue(mismatches, label + ".flipped", expected.flipped, actual.flipped);
            CompareValue(mismatches, label + ".minX", expected.minX, actual.minX);
            CompareValue(mismatches, label + ".minY", expected.minY, actual.minY);
            CompareValue(mismatches, label + ".outside", expected.outside, (int)actual.GetOutsideBounds());

            ShapeSnapshot live = CaptureShape(actual);
            CompareValue(mismatches, label + ".mask", expected.mask, live != null ? live.mask : null);
        }

        private static void CompareFeatures(List<string> mismatches, List<FeatureSnapshot> expected, GameItem actual)
        {
            List<ItemFeature> live = actual.itemFeatures ?? new List<ItemFeature>();
            int expectedCount = expected != null ? expected.Count : 0;
            if (live.Count != expectedCount)
            {
                mismatches.Add("features: expected " + expectedCount.ToString() + ", actual " + live.Count.ToString());
            }

            int count = Math.Min(expectedCount, live.Count);
            int actualUniqueId = actual.GetUniqueID();
            for (int i = 0; i < count; i++)
            {
                FeatureSnapshot wanted = expected[i];
                ItemFeature feature = live[i];
                string prefix = "feature[" + i.ToString() + "](" + (wanted?.identifier ?? "?") + ")";
                if (wanted == null || feature == null)
                {
                    mismatches.Add(prefix + ": null feature");
                    continue;
                }

                CompareValue(mismatches, prefix + ".featureType", wanted.featureType, (int)feature.featureType);
                CompareValue(mismatches, prefix + ".valueStage", wanted.valueStage, (int)feature.valueStage);
                CompareValue(mismatches, prefix + ".isExposing", wanted.isExposing, feature.isExposing);
                CompareValue(mismatches, prefix + ".useCondition", wanted.useCondition, feature.useCondition);
                CompareValue(mismatches, prefix + ".isExposable", wanted.isExposable, feature.isExposable);
                CompareValue(mismatches, prefix + ".isPublicHidden", wanted.isPublicHidden, feature.isPublicHidden);
                CompareValue(mismatches, prefix + ".customIntValue1", wanted.customIntValue1, feature.customIntValue1);
                CompareValue(mismatches, prefix + ".isDisabled", wanted.isDisabled, feature.isDisabled);
                CompareValue(mismatches, prefix + ".identifier", wanted.identifier, feature.identifier);
                CompareValue(mismatches, prefix + ".category", wanted.category, feature.category);
                CompareValue(mismatches, prefix + ".isFeatureMatch", wanted.isFeatureMatch, feature.isFeatureMatch);
                CompareValue(mismatches, prefix + ".publicDisplay", wanted.publicDisplay, feature.GetBaseFakeDisplay());
                CompareValue(mismatches, prefix + ".actualDisplay", wanted.actualDisplay, feature.GetBaseRealDisplay());
                CompareValue(mismatches, prefix + ".removedByTool", wanted.removedByTool, feature.GetToolNeeded());
                CompareValue(mismatches, prefix + ".valueModifier", wanted.valueModifier, feature.GetActualValueModifier());
                CompareValue(mismatches, prefix + ".isFeatureExposed", wanted.isFeatureExposed, feature.IsExposed());
                CompareValue(mismatches, prefix + ".isFeatureDiscovered", wanted.isFeatureDiscovered, feature.IsFeatureDiscovered());

                int actualPreExpose;
                bool actualUsePreExpose;
                ReadPreExpose(feature, out actualPreExpose, out actualUsePreExpose);
                CompareValue(mismatches, prefix + ".preExposeValueModifier", wanted.preExposeValueModifier, actualPreExpose);
                CompareValue(mismatches, prefix + ".usePreExposeValue", wanted.usePreExposeValue, actualUsePreExpose);

                CompareCondition(mismatches, prefix + ".fakeCondition", wanted.fakeCondition, feature.fakeCondition);
                CompareCondition(mismatches, prefix + ".realCondition", wanted.realCondition, feature.realCondition);
                CompareValue(mismatches, prefix + ".parentItemUniqueId", actualUniqueId, feature.parentItemUniqueId);
            }
        }

        private static void CompareCondition(List<string> mismatches, string prefix, ConditionSnapshot expected, ItemCondition actual)
        {
            if (expected == null && actual == null)
            {
                return;
            }

            if (expected == null || actual == null)
            {
                mismatches.Add(prefix + ": expected " + (expected == null ? "null" : "a condition") +
                    ", actual " + (actual == null ? "null" : "a condition"));
                return;
            }

            CompareValue(mismatches, prefix + ".display", expected.display, actual.display);
            CompareValue(mismatches, prefix + ".identifier", expected.identifier, actual.identifier);
            CompareValue(mismatches, prefix + ".modValue", expected.modValue, actual.modValue);
            CompareValue(mismatches, prefix + ".modValueDisplay", expected.modValueDisplay, actual.modValueDisplay);
            CompareValue(mismatches, prefix + ".isTransformative", expected.isTransformative, actual.isTransformative);
            CompareValue(mismatches, prefix + ".category", expected.category, actual.category);
            CompareValue(mismatches, prefix + ".hiddenAsPublic", expected.hiddenAsPublic, actual.hiddenAsPublic);
            CompareValue(mismatches, prefix + ".customValue", expected.customValue, actual.customValue);
            CompareValue(mismatches, prefix + ".onActivateActionId", expected.onActivateActionId, actual.onActivateActionId);
            CompareValue(mismatches, prefix + ".compareValue", expected.compareValue, actual.compareValue);
        }

        private static void CompareStringList(List<string> mismatches, string label, List<string> expected, List<string> actual)
        {
            int expectedCount = expected != null ? expected.Count : 0;
            int actualCount = actual != null ? actual.Count : 0;
            if (expectedCount != actualCount)
            {
                mismatches.Add(label + ": expected " + expectedCount.ToString() + ", actual " + actualCount.ToString());
                return;
            }

            for (int i = 0; i < expectedCount; i++)
            {
                if (!string.Equals(expected[i], actual[i], StringComparison.Ordinal))
                {
                    mismatches.Add(label + "[" + i.ToString() + "]: expected '" + expected[i] + "', actual '" + actual[i] + "'");
                }
            }
        }

        private static void CompareValue<T>(List<string> mismatches, string label, T expected, T actual)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                mismatches.Add(label + ": expected '" + expected + "', actual '" + actual + "'");
            }
        }

        // JsonUtility emits round-trippable floats/doubles in this Unity version (the game itself
        // serializes SaveItemNode's long/double fields through JsonUtility, 98235/227598/227615).
        // A tiny tolerance keeps the oracle from failing on last-bit formatting differences.
        private static void CompareFloat(List<string> mismatches, string label, float expected, float actual)
        {
            float tolerance = 1e-5f * Math.Max(1f, Math.Abs(expected));
            if (Math.Abs(expected - actual) > tolerance)
            {
                mismatches.Add(label + ": expected '" + expected + "', actual '" + actual + "'");
            }
        }

        private static void CompareDouble(List<string> mismatches, string label, double expected, double actual)
        {
            double tolerance = 1e-9 * Math.Max(1d, Math.Abs(expected));
            if (Math.Abs(expected - actual) > tolerance)
            {
                mismatches.Add(label + ": expected '" + expected + "', actual '" + actual + "'");
            }
        }

        // storable predicate

        /// <summary>
        /// Storage whitelist (round 2). ALLOWED: plain items, patterns (blank and encoded), storage
        /// cells (their AE2_CELL_DATA payload is snapshot-preserved), housings, universal components
        /// and storage/import/export buses. REJECTED: machines — TypeHelper.MACHINE or
        /// CONTAINER_TAG (drives, controller, pattern provider, crafting processor/unit, anything
        /// whose content window holds items) — plus unknown/removed identifiers.
        /// On rejection, <paramref name="reason"/> is a localization key (Ae2.REJECT_*), never prose.
        /// Liquid containers (WaterHelper.LIQUID_CONTAINER_TAG) are explicitly allowed: they are not
        /// CONTAINER_TAG and their liquid lives in CURRENT_PART_* tags that the snapshot preserves (D-07).
        /// </summary>
        public static bool IsStorable(GameItem item, out string reason)
        {
            reason = null;
            if (item == null || string.IsNullOrEmpty(item.identifier))
            {
                reason = Ae2.REJECT_UNKNOWN_KEY;
                return false;
            }

            // Unknown/removed identifiers (old saves, uninstalled item mods) cannot be restored from a
            // snapshot; refuse them at store time instead of capturing an unrestorable entry.
            try
            {
                if (!DirectoryMaster.Has<GameItem>(item.identifier))
                {
                    reason = Ae2.REJECT_UNKNOWN_KEY;
                    return false;
                }
            }
            catch (Exception)
            {
                // Directory unavailable during teardown: let the remaining checks decide.
            }

            // 1. CONTAINER_TAG (35449): drives, the controller, the pattern provider, crafting
            // processor/unit and every other real container are machines by the storage rule.
            if (item.IsTag(ContainerHelper.CONTAINER_TAG))
            {
                reason = Ae2.REJECT_CONTAINER_KEY;
                return false;
            }

            // 2. MACHINE item type (TypeHelper.MACHINE 66472 / 201166).
            if (item.itemTypes != null && item.itemTypes.Contains(TypeHelper.MACHINE))
            {
                reason = Ae2.REJECT_MACHINE_KEY;
                return false;
            }

            // Explicit exception: liquid containers are allowed (D-07).
            if (item.IsTag(WaterHelper.LIQUID_CONTAINER_TAG))
            {
                return true;
            }

            // 3. Recursion guard: any content window that actually holds child items is non-empty and
            // must not be stored (it could contain machines/containers itself). A storage cell's
            // AE2_CELL_DATA is a tag payload, not child GameItems, so cells remain storable.
            if (item.contentWindow != null)
            {
                List<GameItem> children = GraphUtils.FindAllChildrenType<GameItem>(item.contentWindow);
                if (children != null && children.Count > 0)
                {
                    reason = Ae2.REJECT_CONTENT_KEY;
                    return false;
                }
            }

            return true;
        }
    }
}
