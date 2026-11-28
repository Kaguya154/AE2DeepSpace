// in-game self-test for the ItemSnapshot round-trip .
//
// This never runs at load time: it is invoked from the F9 "Test Snapshot Roundtrip" debug button and
// requires a loaded save (PlayerStore.Instance != null) with SaveManager.IsDecoding == false. It never
// throws to the caller; every failure is logged through ModLog and reported in SnapshotTestResult.
//
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using AE2DeepSpace.Items;
using AE2DeepSpace.UI;
using UnityEngine;

namespace AE2DeepSpace.Core
{
    /// <summary>Counts reported by <see cref="SelfTest.RunSnapshotRoundtrip"/>.</summary>
    public sealed class SnapshotTestResult
    {
        public bool Ran;
        public bool Passed;
        public int ItemsChecked;
        public int FeaturesChecked;
        public bool LiquidChecked;
        public int MismatchCount;
        public readonly List<string> Mismatches = new List<string>();
    }

    /// <summary>Counts reported by <see cref="SelfTest.RunCellStorageTest"/> .</summary>
    public sealed class CellStorageTestResult
    {
        public bool Ran;
        public bool Passed;
        public int Checks;
        public int MismatchCount;
        public readonly List<string> Mismatches = new List<string>();
    }

    /// <summary>Counts reported by <see cref="SelfTest.RunNetworkStorageTest"/> .</summary>
    public sealed class NetworkStorageTestResult
    {
        public bool Ran;
        public bool Passed;
        public int Checks;
        public int MismatchCount;
        public readonly List<string> Mismatches = new List<string>();
    }

    /// <summary>Counts reported by <see cref="SelfTest.RunCellDisassemblyTest"/> .</summary>
    public sealed class CellDisassemblyTestResult
    {
        public bool Ran;
        public bool Passed;
        public int Checks;
        public int MismatchCount;
        public readonly List<string> Mismatches = new List<string>();
    }

    /// <summary>Counts reported by <see cref="SelfTest.RunFluidTerminalTest"/> .</summary>
    public sealed class FluidTerminalTestResult
    {
        public bool Ran;
        public bool Passed;
        public int Checks;
        public int MismatchCount;
        public readonly List<string> Mismatches = new List<string>();
    }

    /// <summary>Counts reported by <see cref="SelfTest.RunStorageBusTest"/> .</summary>
    public sealed class StorageBusTestResult
    {
        public bool Ran;
        public bool Passed;
        public int Checks;
        public int MismatchCount;
        public readonly List<string> Mismatches = new List<string>();
    }

    /// <summary>Counts reported by <see cref="SelfTest.RunMachinePresentationTest"/> .</summary>
    public sealed class MachinePresentationTestResult
    {
        public bool Ran;
        public bool Passed;
        public int Checks;
        public int MismatchCount;
        public readonly List<string> Mismatches = new List<string>();
    }

    /// <summary>Counts reported by <see cref="SelfTest.RunImportExportTest"/> .</summary>
    public sealed class ImportExportTestResult
    {
        public bool Ran;
        public bool Passed;
        public int Checks;
        public int MismatchCount;
        public readonly List<string> Mismatches = new List<string>();
    }

    /// <summary>Counts reported by <see cref="SelfTest.RunPatternTest"/> .</summary>
    public sealed class PatternTestResult
    {
        public bool Ran;
        public bool Passed;
        public int Checks;
        public int MismatchCount;
        public readonly List<string> Mismatches = new List<string>();
    }

    /// <summary>Counts reported by <see cref="SelfTest.RunPatternProviderTest"/> .</summary>
    public sealed class PatternProviderTestResult
    {
        public bool Ran;
        public bool Passed;
        public int Checks;
        public int MismatchCount;
        public readonly List<string> Mismatches = new List<string>();
    }

    /// <summary>Counts reported by <see cref="SelfTest.RunCraftingCpuTest"/> .</summary>
    public sealed class CraftingCpuTestResult
    {
        public bool Ran;
        public bool Passed;
        public int Checks;
        public int MismatchCount;
        public readonly List<string> Mismatches = new List<string>();
    }

    /// <summary>Counts reported by <see cref="SelfTest.RunCraftingJobTest"/> .</summary>
    public sealed class CraftingJobTestResult
    {
        public bool Ran;
        public bool Passed;
        public int Checks;
        public int MismatchCount;
        public readonly List<string> Mismatches = new List<string>();
    }

    public static class SelfTest
    {
        private const int MaxScan = 2000;
        private const int TestUnitCount = 37;

        private const long TestUnitValue = 1234567L;
        private const long TestUnitBaseValue = 7654321L;
        private const long TestLateUnitValue = -2222L;
        private const long TestBackupUnitValue = -3333L;

        private const int TestInt = -123456;
        private const float TestFloat = -123.456f;
        private const long TestLong = -9876543210L;
        private const double TestDouble = -12345.6789d;
        private const string TestString = "snapshot round-trip 测试";

        // Base-game identifiers that are known to exist (13961/13966, 11108-11123). They are only a
        // fallback after the DirectoryMaster scan fails.
        private static readonly string[] StateFallbacks = { "metal_ingot", "scrap_metal" };
        private static readonly string[] FeatureFallbacks = { "bottled_water", "small_bottled_water", "water_jug" };
        private static readonly string[] LiquidFallbacks = { "bottled_water", "small_bottled_water", "water_jug" };

        /// <summary>
        /// Runs the full snapshot round-trip proof. Returns a result object; never throws.
        /// </summary>
        public static SnapshotTestResult RunSnapshotRoundtrip(ModLog log)
        {
            SnapshotTestResult result = new SnapshotTestResult();
            try
            {
                if (PlayerStore.Instance == null || SaveManager.IsDecoding)
                {
                    log?.Warning("Snapshot round-trip skipped: no loaded save or save decoding is active");
                    return result;
                }

                result.Ran = true;

                // 1. A real base-game item with meaningful state.
                GameItem source = FindStateCandidate(log);
                if (source == null)
                {
                    log?.Error("Snapshot round-trip FAIL: no suitable base-game item found");
                    return result;
                }

                // 2. Make it adversarial, then prove the JSON path end to end.
                Mutate(source);
                RunCase("state:" + source.identifier, source, result, log);

                // 4. Prove itemFeatures survive, using an item whose factory creates one
                // (liquid containers get a CATEGORY_WATER_PURITY feature in GetWaterFeature 68131-68158).
                GameItem featureSource = FindFeatureCandidate(log);
                if (featureSource != null)
                {
                    result.FeaturesChecked = featureSource.itemFeatures != null ? featureSource.itemFeatures.Count : 0;
                    RunCase("features:" + featureSource.identifier, featureSource, result, log);
                }
                else
                {
                    log?.Warning("Snapshot round-trip: no item with itemFeatures found; feature test skipped");
                }

                // 6. Liquid container: compare GetLiquidParts + GetCurrentCapacityUL before/after.
                GameItem liquid = FindLiquidContainer(log, featureSource);
                if (liquid != null)
                {
                    RunLiquidCase(liquid, result, log);
                }
                else
                {
                    log?.Warning("Snapshot round-trip: no LIQUID_CONTAINER_TAG item found; liquid test skipped");
                }

                result.MismatchCount = result.Mismatches.Count;
                result.Passed = result.ItemsChecked > 0 && result.MismatchCount == 0;
                if (result.Passed)
                {
                    log?.Log("Snapshot round-trip PASS (items=" + result.ItemsChecked.ToString() +
                        ", features=" + result.FeaturesChecked.ToString() +
                        ", liquid=" + (result.LiquidChecked ? "yes" : "no") + ")");
                }
                else
                {
                    log?.Error("Snapshot round-trip FAIL (" + result.MismatchCount.ToString() + " mismatch(es))");
                    foreach (string mismatch in result.Mismatches)
                    {
                        log?.Error("  " + mismatch);
                    }
                }
            }
            catch (Exception ex)
            {
                result.Passed = false;
                log?.Error("Snapshot round-trip threw " + ex.GetType().Name + ": " + ex.Message);
            }

            return result;
        }

        // test cases

        private static void RunCase(string label, GameItem source, SnapshotTestResult result, ModLog log)
        {
            ItemSnapshot captured = SnapshotCodec.Capture(source);
            if (captured == null)
            {
                result.Mismatches.Add(label + ": capture returned null");
                return;
            }

            // Prove the serialized JSON path, not just the in-memory object .
            // SnapshotCodec uses the game's bundled Json.NET: Unity JsonUtility drops custom-class
            // fields from this mod assembly (proved by this very test on 2026-11-10).
            string json = SnapshotCodec.Serialize(captured);
            if (string.IsNullOrEmpty(json))
            {
                result.Mismatches.Add(label + ": SnapshotCodec.Serialize returned empty");
                return;
            }

            ItemSnapshot parsed = SnapshotCodec.Deserialize(json);
            if (parsed == null)
            {
                result.Mismatches.Add(label + ": SnapshotCodec.Deserialize returned null");
                return;
            }

            // One-shot diagnostic, kept because a codec change is exactly where a silent field drop
            // would reappear: it proves capture and the JSON hop preserved the structured payload.
            log?.Log("diag[" + label + "]: captured shape=" + (captured.shape != null ? "yes" : "null") +
                " modifiedShape=" + (captured.modifiedShape != null ? "yes" : "null") +
                " tags=" + (captured.tags != null ? captured.tags.Count.ToString() : "null") +
                " features=" + (captured.features != null ? captured.features.Count.ToString() : "null") +
                " | parsed shape=" + (parsed.shape != null ? "yes" : "null") +
                " tags=" + (parsed.tags != null ? parsed.tags.Count.ToString() : "null") +
                " features=" + (parsed.features != null ? parsed.features.Count.ToString() : "null"));

            List<string> restoreWarnings = new List<string>();
            GameItem restored = SnapshotCodec.Restore(parsed, restoreWarnings);
            result.ItemsChecked++;
            if (restored == null)
            {
                result.Mismatches.Add(label + ": Restore returned null");
                return;
            }

            foreach (string warning in restoreWarnings)
            {
                log?.Warning(label + ": " + warning);
            }

            List<string> differences = SnapshotCodec.Compare(parsed, restored);
            if (differences.Count == 0)
            {
                log?.Log(label + ": PASS (" + json.Length.ToString() + " JSON chars)");
                return;
            }

            foreach (string difference in differences)
            {
                result.Mismatches.Add(label + ": " + difference);
            }
        }

        private static void RunLiquidCase(GameItem container, SnapshotTestResult result, ModLog log)
        {
            string label = "liquid:" + container.identifier;
            try
            {
                // Give the container some liquid when possible so CURRENT_PART_* is non-trivial.
                // AddLiquid is the verified writer (69453-69477); failures (e.g. UI helpers not ready)
                // are irrelevant because we still compare whatever parts exist.
                try
                {
                    if (WaterHelper.GetCurrentCapacityUL(container) <= 0)
                    {
                        WaterHelper.AddLiquid(container, Liquid.LIQUID_WATER, 5000);
                    }
                }
                catch (Exception)
                {
                    // Non-fatal: compare the container's current tags.
                }

                int[] beforeParts = WaterHelper.GetLiquidParts(container);
                int beforeCapacity = WaterHelper.GetCurrentCapacityUL(container);

                ItemSnapshot captured = SnapshotCodec.Capture(container);
                string json = SnapshotCodec.Serialize(captured);
                ItemSnapshot parsed = SnapshotCodec.Deserialize(json);
                List<string> restoreWarnings = new List<string>();
                GameItem restored = SnapshotCodec.Restore(parsed, restoreWarnings);
                result.ItemsChecked++;
                result.LiquidChecked = true;

                if (restored == null)
                {
                    result.Mismatches.Add(label + ": Restore returned null");
                    return;
                }

                int[] afterParts = WaterHelper.GetLiquidParts(restored);
                int afterCapacity = WaterHelper.GetCurrentCapacityUL(restored);
                if (beforeCapacity != afterCapacity)
                {
                    result.Mismatches.Add(label + ": capacity expected " + beforeCapacity.ToString() +
                        ", actual " + afterCapacity.ToString());
                }

                int partCount = Math.Min(beforeParts.Length, afterParts.Length);
                if (beforeParts.Length != afterParts.Length)
                {
                    result.Mismatches.Add(label + ": liquid part count expected " + beforeParts.Length.ToString() +
                        ", actual " + afterParts.Length.ToString());
                }

                for (int i = 0; i < partCount; i++)
                {
                    if (beforeParts[i] != afterParts[i])
                    {
                        result.Mismatches.Add(label + ": part[" + i.ToString() + "] expected " +
                            beforeParts[i].ToString() + ", actual " + afterParts[i].ToString());
                    }
                }

                foreach (string warning in restoreWarnings)
                {
                    log?.Warning(label + ": " + warning);
                }

                List<string> differences = SnapshotCodec.Compare(parsed, restored);
                foreach (string difference in differences)
                {
                    result.Mismatches.Add(label + ": " + difference);
                }

                if (beforeCapacity == afterCapacity && differences.Count == 0)
                {
                    log?.Log(label + ": PASS (capacity " + afterCapacity.ToString() + " µL)");
                }
            }
            catch (Exception ex)
            {
                result.Mismatches.Add(label + ": threw " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        // adversarial mutation

        private static void Mutate(GameItem item)
        {
            item.SetAmount(TestUnitCount); // 199311 -> 199304
            item.unitValue = TestUnitValue;
            item.unitBaseValue = TestUnitBaseValue;
            item.lateUnitValue = TestLateUnitValue;
            item.backupUnitValue = TestBackupUnitValue;
            item.customText = "snapshot-test-custom";

            // One tag of every value type, with negative / non-trivial payloads. ModifyTag validates
            // and refreshes modifiedState (199534-199545).
            item.ModifyTag(Ae2.TEST_TAG_INT, tag => tag.Enable().SetInt(TestInt));
            item.ModifyTag(Ae2.TEST_TAG_FLOAT, tag => tag.Enable().SetFloat(TestFloat));
            item.ModifyTag(Ae2.TEST_TAG_LONG, tag => tag.Enable().SetLong(TestLong));
            item.ModifyTag(Ae2.TEST_TAG_DOUBLE, tag => tag.Enable().SetDouble(TestDouble));
            item.ModifyTag(Ae2.TEST_TAG_BOOL, tag => tag.Enable().SetBool(true));
            item.ModifyTag(Ae2.TEST_TAG_STRING, tag => tag.Enable().SetString(TestString));

            // Multi-cell shape. There is no single verified base-game multi-cell sprite, so the shape
            // is made multi-cell deterministically with a 2x2 mask (SetData(string,int) 193580) after
            // rebuilding from the item's own (known-existing) sprite through SetSpriteAndShape (199178).
            if (!string.IsNullOrEmpty(item.spriteAtlasPath) && !string.IsNullOrEmpty(item.spritePath))
            {
                try
                {
                    item.SetSpriteAndShape(item.spriteAtlasPath, item.spritePath);
                }
                catch (Exception)
                {
                    // Sprite atlas unavailable at this moment; the explicit mask below still applies.
                }
            }

            item.SetShape(new GridShapeBuilder().SetData("1111", 2).SetTransform(-1, 0, true, 1));
        }

        // candidate discovery

        private static GameItem FindStateCandidate(ModLog log)
        {
            GameItem item = ScanForItem(log, requireFeatures: false, requireLiquid: false);
            if (item != null)
            {
                return item;
            }

            foreach (string identifier in StateFallbacks)
            {
                GameItem fallback = TryCreate(identifier);
                if (fallback != null)
                {
                    return fallback;
                }
            }

            return null;
        }

        private static GameItem FindFeatureCandidate(ModLog log)
        {
            foreach (string identifier in FeatureFallbacks)
            {
                GameItem item = TryCreate(identifier);
                if (item != null && item.itemFeatures != null && item.itemFeatures.Count > 0)
                {
                    return item;
                }
            }

            return ScanForItem(log, requireFeatures: true, requireLiquid: false);
        }

        private static GameItem FindLiquidContainer(ModLog log, GameItem alreadyCreated)
        {
            if (alreadyCreated != null && alreadyCreated.IsTag(WaterHelper.LIQUID_CONTAINER_TAG))
            {
                return alreadyCreated;
            }

            foreach (string identifier in LiquidFallbacks)
            {
                GameItem item = TryCreate(identifier);
                if (item != null && item.IsTag(WaterHelper.LIQUID_CONTAINER_TAG))
                {
                    return item;
                }
            }

            return ScanForItem(log, requireFeatures: false, requireLiquid: true);
        }

        /// <summary>
        /// Iterates the item directory. DirectoryMaster.GetIdentifierList&lt;GameItem&gt; aggregates
        /// factoryDictionary.Keys from every Directory&lt;GameItem&gt; (8292-8306); DirectoryMaster.Item
        /// builds one instance with a fresh uniqueId (8472-8494). Scans are capped so a debug button
        /// cannot hang a frame on a huge directory.
        /// </summary>
        private static GameItem ScanForItem(ModLog log, bool requireFeatures, bool requireLiquid)
        {
            List<string> identifiers;
            try
            {
                identifiers = DirectoryMaster.GetIdentifierList<GameItem>();
            }
            catch (Exception ex)
            {
                log?.Warning("Snapshot scan: GetIdentifierList failed (" + ex.GetType().Name + ")");
                return null;
            }

            if (identifiers == null)
            {
                return null;
            }

            int scanned = 0;
            foreach (string identifier in identifiers)
            {
                if (string.IsNullOrEmpty(identifier) || identifier.StartsWith(Ae2.MOD_ID, StringComparison.Ordinal))
                {
                    continue;
                }

                if (++scanned > MaxScan)
                {
                    log?.Warning("Snapshot scan stopped at " + MaxScan.ToString() + " items");
                    break;
                }

                GameItem item = TryCreate(identifier);
                if (item == null)
                {
                    continue;
                }

                if (requireFeatures)
                {
                    if (item.itemFeatures == null || item.itemFeatures.Count == 0)
                    {
                        continue;
                    }

                    return item;
                }

                if (requireLiquid)
                {
                    if (item.IsTag(WaterHelper.LIQUID_CONTAINER_TAG))
                    {
                        return item;
                    }

                    continue;
                }

                if (!HasState(item) || !SnapshotCodec.IsStorable(item, out _))
                {
                    continue;
                }

                return item;
            }

            return null;
        }

        private static bool HasState(GameItem item)
        {
            return item != null && item.state != null && item.state.dict != null && item.state.dict.Count > 0;
        }

        private static GameItem TryCreate(string identifier)
        {
            if (string.IsNullOrEmpty(identifier))
            {
                return null;
            }

            try
            {
                return DirectoryMaster.Item(identifier);
            }
            catch (Exception)
            {
                // Some factories need UI/PlayerStore state that may not exist at this moment. Skip.
                return null;
            }
        }

        // ================================================================ cell storage test
        //
        // Runs from the F9 "Test Cell Storage" command button. It creates its test items through
        // DirectoryMaster.Item , never inserts
        // them into the shop, and destroys everything it created in a finally block. It never throws.

        private const int CellTypeCap = 8;
        private const int CellCapacity1K = 1024;

        public static CellStorageTestResult RunCellStorageTest(ModLog log)
        {
            CellStorageTestResult result = new CellStorageTestResult();
            List<GameItem> cleanup = new List<GameItem>();
            try
            {
                if (PlayerStore.Instance == null || SaveManager.IsDecoding)
                {
                    log?.Warning("Cell storage test skipped: no loaded save or save decoding is active");
                    return result;
                }

                result.Ran = true;
                if (log != null)
                {
                    CellStore.Log = log;
                }

                RunItemRoundTrip(result, cleanup, log);
                RunStateFidelity(result, cleanup, log);
                RunTypeCap(result, cleanup, log);
                RunCapacity(result, cleanup, log);
                RunLiquidContainer(result, cleanup, log);
                RunFluidCell(result, cleanup, log);
                RunPersistence(result, cleanup, log);
                RunPatternStorageWhitelist(result, cleanup, log);

                result.MismatchCount = result.Mismatches.Count;
                result.Passed = result.Checks > 0 && result.MismatchCount == 0;
                if (result.Passed)
                {
                    log?.Log("Cell storage PASS (checks=" + result.Checks.ToString() + ")");
                }
                else
                {
                    log?.Error("Cell storage FAIL (" + result.MismatchCount.ToString() + " mismatch(es))");
                    foreach (string mismatch in result.Mismatches)
                    {
                        log?.Error("  " + mismatch);
                    }
                }
            }
            catch (Exception ex)
            {
                result.Passed = false;
                result.Mismatches.Add("threw " + ex.GetType().Name + ": " + ex.Message);
                result.MismatchCount = result.Mismatches.Count;
                log?.Error("Cell storage FAIL: " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                foreach (GameItem item in cleanup)
                {
                    try
                    {
                        item?.Destroy(); // 202358: expels from the parent (if any) and is idempotent.
                    }
                    catch (Exception)
                    {
                        // Cleanup must never mask the test result.
                    }
                }
            }

            return result;
        }

        // cases

        private static void RunItemRoundTrip(CellStorageTestResult result, List<GameItem> cleanup, ModLog log)
        {
            GameItem cell = CreateCell(Ae2.CELL_ITEM_1K, cleanup);
            GameItem source = CreateTracked("scrap_metal", 100, cleanup);
            if (cell == null || source == null)
            {
                Check(result, false, "item round-trip: missing cell or scrap_metal");
                return;
            }

            ItemSnapshot snapshot = SnapshotCodec.Capture(source);
            string key = CellStore.VariantKey(snapshot);
            bool stored = CellStore.TryAddItem(cell, CellTier.K1, snapshot, 100, out int added);
            Check(result, stored && added == 100, "item round-trip: stored " + added.ToString() + " of 100");
            Check(result, CellStore.UsedUnits(CellStore.Read(cell)) == 100,
                "item round-trip: used units != 100");

            GameItem extracted = CellStorage.CreateItemFromCell(cell, source.identifier, key, 37);
            if (extracted != null)
            {
                cleanup.Add(extracted);
            }

            Check(result, extracted != null && extracted.unitCount == 37,
                "item round-trip: extracted unitCount != 37");
            Check(result, CellStore.UsedUnits(CellStore.Read(cell)) == 63,
                "item round-trip: used units != 63 after extraction");
            if (extracted == null)
            {
                return;
            }

            int restored = CellStorage.StoreIntoFirstCell(extracted, 37, One(cell));
            Check(result, restored == 37, "item round-trip: restored " + restored.ToString() + " of 37");
            Check(result, CellStore.UsedUnits(CellStore.Read(cell)) == 100,
                "item round-trip: used units != 100 after restore");
        }

        private static void RunStateFidelity(CellStorageTestResult result, List<GameItem> cleanup, ModLog log)
        {
            GameItem cell = CreateCell(Ae2.CELL_ITEM_1K, cleanup);
            GameItem source = CreateTracked("metal_ingot", 1, cleanup);
            if (cell == null || source == null)
            {
                Check(result, false, "state fidelity: missing cell or metal_ingot");
                return;
            }

            // Reuse the adversarial mutation: values, one tag of every type, and a 2x2 shape.
            Mutate(source);
            ItemSnapshot expected = SnapshotCodec.Capture(source);
            string key = CellStore.VariantKey(expected);

            bool stored = CellStore.TryAddItem(cell, CellTier.K1, expected, 37, out int added);
            Check(result, stored && added == 37, "state fidelity: stored " + added.ToString() + " of 37");

            GameItem back = CellStorage.CreateItemFromCell(cell, source.identifier, key, 37);
            if (back != null)
            {
                cleanup.Add(back);
            }

            Check(result, back != null, "state fidelity: extraction returned null");
            if (back == null)
            {
                return;
            }

            Check(result, back.unitCount == 37, "state fidelity: unitCount != 37");
            List<string> differences = SnapshotCodec.Compare(expected, back);
            result.Checks++;
            foreach (string difference in differences)
            {
                result.Mismatches.Add("state fidelity: " + difference);
            }
        }

        private static void RunTypeCap(CellStorageTestResult result, List<GameItem> cleanup, ModLog log)
        {
            GameItem cell = CreateCell(Ae2.CELL_ITEM_1K, cleanup);
            GameItem source = CreateTracked("scrap_metal", 1, cleanup);
            if (cell == null || source == null)
            {
                Check(result, false, "type cap: missing cell or scrap_metal");
                return;
            }

            int variants = 0;
            for (int i = 0; i < CellTypeCap; i++)
            {
                // Eight distinct variants of the same identifier: only the state tag differs, which is
                // exactly what VariantKey (identifier + normalized tags) must distinguish.
                source.ModifyTag(Ae2.TEST_TAG_INT, tag => tag.Enable().SetInt(4100 + i));
                bool stored = CellStore.TryAddItem(cell, CellTier.K1, SnapshotCodec.Capture(source), 1, out int added);
                if (stored && added == 1)
                {
                    variants++;
                }
            }

            Check(result, variants == CellTypeCap,
                "type cap: added " + variants.ToString() + " of " + CellTypeCap.ToString() + " variants");
            Check(result, CellStore.TypeCount(CellStore.Read(cell)) == CellTypeCap,
                "type cap: TypeCount != 8");

            source.ModifyTag(Ae2.TEST_TAG_INT, tag => tag.Enable().SetInt(4199));
            int before = source.unitCount;
            int ninth = CellStorage.StoreIntoFirstCell(source, 1, One(cell));
            Check(result, ninth == 0, "type cap: 9th variant was accepted");
            Check(result, source.unitCount == before, "type cap: source item was consumed on rejection");
            Check(result, CellStore.TypeCount(CellStore.Read(cell)) == CellTypeCap,
                "type cap: TypeCount changed after rejection");
        }

        private static void RunCapacity(CellStorageTestResult result, List<GameItem> cleanup, ModLog log)
        {
            GameItem cell = CreateCell(Ae2.CELL_ITEM_1K, cleanup);
            GameItem source = CreateTracked("scrap_metal", 2000, cleanup);
            if (cell == null || source == null)
            {
                Check(result, false, "capacity: missing cell or scrap_metal");
                return;
            }

            int added = CellStorage.StoreIntoFirstCell(source, 2000, One(cell));
            Check(result, added == CellCapacity1K,
                "capacity: stored " + added.ToString() + " != 1024");
            Check(result, CellStore.UsedUnits(CellStore.Read(cell)) == CellCapacity1K,
                "capacity: used units != 1024");
            Check(result, source.unitCount == 2000 - CellCapacity1K,
                "capacity: remainder " + source.unitCount.ToString() + " != 976");

            int again = CellStorage.StoreIntoFirstCell(source, 976, One(cell));
            Check(result, again == 0, "capacity: overfill accepted " + again.ToString() + " units");
            Check(result, source.unitCount == 2000 - CellCapacity1K,
                "capacity: remainder changed after overfill attempt");
        }

        private static void RunLiquidContainer(CellStorageTestResult result, List<GameItem> cleanup, ModLog log)
        {
            GameItem bottle = CreateTracked("bottled_water", 1, cleanup);
            GameItem cell = CreateCell(Ae2.CELL_ITEM_1K, cleanup);
            if (cell == null || bottle == null)
            {
                Check(result, false, "liquid container: missing cell or bottled_water");
                return;
            }

            if (!bottle.IsTag(WaterHelper.LIQUID_CONTAINER_TAG))
            {
                Check(result, false, "liquid container: bottled_water is not a liquid container");
                return;
            }

            try
            {
                if (WaterHelper.GetCurrentCapacityUL(bottle) <= 0)
                {
                    WaterHelper.AddLiquid(bottle, Liquid.LIQUID_WATER, 5000);
                }
            }
            catch (Exception)
            {
                // Compare whatever liquid the factory produced.
            }

            int[] beforeParts = WaterHelper.GetLiquidParts(bottle);
            int beforeUL = WaterHelper.GetCurrentCapacityUL(bottle);
            Check(result, beforeUL > 0, "liquid container: failed to fill bottled_water");

            ItemSnapshot snapshot = SnapshotCodec.Capture(bottle);
            string key = CellStore.VariantKey(snapshot);
            bool stored = CellStore.TryAddItem(cell, CellTier.K1, snapshot, 1, out int added);
            Check(result, stored && added == 1, "liquid container: store failed");

            GameItem back = CellStorage.CreateItemFromCell(cell, bottle.identifier, key, 1);
            if (back != null)
            {
                cleanup.Add(back);
            }

            Check(result, back != null, "liquid container: extraction returned null");
            if (back == null)
            {
                return;
            }

            int afterUL = WaterHelper.GetCurrentCapacityUL(back);
            Check(result, beforeUL == afterUL,
                "liquid container: capacity " + beforeUL.ToString() + " != " + afterUL.ToString());
            CompareParts(result, "liquid container", beforeParts, WaterHelper.GetLiquidParts(back));
        }

        private static void RunFluidCell(CellStorageTestResult result, List<GameItem> cleanup, ModLog log)
        {
            GameItem cell = CreateCell(Ae2.CELL_FLUID_1K, cleanup);
            List<string> ids = FirstLiquidIds(CellTiers.MaxFluidTypes + 1);
            if (cell == null || ids.Count < CellTiers.MaxFluidTypes + 1)
            {
                Check(result, false, "fluid cell: missing cell or fewer than 6 registered liquids");
                return;
            }

            for (int i = 0; i < CellTiers.MaxFluidTypes; i++)
            {
                bool stored = CellStore.TryAddFluid(cell, CellTier.K1, ids[i], 1000L, out long added);
                Check(result, stored && added == 1000L,
                    "fluid cell: add " + ids[i] + " added " + added.ToString());
            }

            CellData data = CellStore.Read(cell);
            Check(result, CellStore.UsedFluidUL(data) == 5000L,
                "fluid cell: used µL != 5000");
            Check(result, CellStore.FluidTypeCount(data) == CellTiers.MaxFluidTypes,
                "fluid cell: type count != 5");
            Check(result, CellStore.FreeFluidUL(data, CellTier.K1) ==
                CellTiers.FluidCapacityUL(CellTier.K1) - 5000L,
                "fluid cell: free capacity mismatch");

            bool sixth = CellStore.TryAddFluid(cell, CellTier.K1, ids[CellTiers.MaxFluidTypes], 1000L,
                out long addedSixth);
            Check(result, !sixth && addedSixth == 0L, "fluid cell: 6th liquid was accepted");
            Check(result, CellStore.FluidTypeCount(CellStore.Read(cell)) == CellTiers.MaxFluidTypes,
                "fluid cell: 6th liquid changed the type count");

            // Exact capacity in µL. The 4k case (4.096e9 µL) cannot fit in an int32, proving long math.
            CheckExactFluidCapacity(result, Ae2.CELL_FLUID_1K, CellTier.K1, ids[0], cleanup);
            CheckExactFluidCapacity(result, Ae2.CELL_FLUID_4K, CellTier.K4, ids[0], cleanup);

            GameItem container = FindEmptyLiquidContainer(cleanup);
            if (container == null)
            {
                Check(result, false, "fluid cell: no liquid container available for extraction");
                return;
            }

            int[] expected = new int[Liquid.Liquids.Count];
            long free = WaterHelper.GetFreeCapacity(container);
            for (int i = 0; i < CellTiers.MaxFluidTypes && free > 0L; i++)
            {
                FluidEntry entry = FindFluid(data, ids[i]);
                if (entry == null || entry.amountUL <= 0L)
                {
                    continue;
                }

                long take = Math.Min(Math.Min(entry.amountUL, free), 1000L);
                if (take <= 0L)
                {
                    continue;
                }

                int before = WaterHelper.GetCurrentCapacityUL(container);
                WaterHelper.AddLiquid(container, ids[i], (int)take);
                int actual = WaterHelper.GetCurrentCapacityUL(container) - before;
                if (actual <= 0)
                {
                    continue;
                }

                long removed = CellStore.TryRemoveFluid(cell, ids[i], actual);
                Check(result, removed == actual,
                    "fluid cell: removed " + removed.ToString() + " != " + actual.ToString());

                int index = LiquidIndex(ids[i]);
                if (index >= 0)
                {
                    expected[index] += actual;
                }

                free -= actual;
            }

            Check(result, WaterHelper.GetCurrentCapacityUL(container) > 0,
                "fluid cell: nothing was extracted into the container");
            CompareParts(result, "fluid cell container", expected, WaterHelper.GetLiquidParts(container));
        }

        private static void CheckExactFluidCapacity(
            CellStorageTestResult result,
            string cellIdentifier,
            CellTier tier,
            string liquidId,
            List<GameItem> cleanup)
        {
            GameItem cell = CreateCell(cellIdentifier, cleanup);
            if (cell == null)
            {
                Check(result, false, "fluid capacity: missing " + cellIdentifier);
                return;
            }

            long capacity = CellTiers.FluidCapacityUL(tier);
            bool stored = CellStore.TryAddFluid(cell, tier, liquidId, capacity + 5000L, out long added);
            Check(result, stored && added == capacity,
                "fluid capacity " + CellTiers.Label(tier) + ": added " + added.ToString() +
                " != " + capacity.ToString());
            Check(result, CellStore.UsedFluidUL(CellStore.Read(cell)) == capacity,
                "fluid capacity " + CellTiers.Label(tier) + ": used != capacity");
            Check(result, CellStore.FreeFluidUL(CellStore.Read(cell), tier) == 0L,
                "fluid capacity " + CellTiers.Label(tier) + ": free != 0");
        }

        private static void RunPersistence(CellStorageTestResult result, List<GameItem> cleanup, ModLog log)
        {
            GameItem cell = CreateCell(Ae2.CELL_ITEM_1K, cleanup);
            GameItem source = CreateTracked("scrap_metal", 10, cleanup);
            if (cell == null || source == null)
            {
                Check(result, false, "persistence: missing cell or scrap_metal");
                return;
            }

            bool stored = CellStore.TryAddItem(cell, CellTier.K1, SnapshotCodec.Capture(source), 10, out int added);
            Check(result, stored && added == 10, "persistence: setup store failed");

            string raw = CellStore.ReadRaw(cell);
            Check(result, !string.IsNullOrEmpty(raw), "persistence: AE2_CELL_DATA is empty");

            CellData first = CellStore.DeserializeData(raw);
            Check(result, first != null, "persistence: CellData did not deserialize");
            if (first == null)
            {
                return;
            }

            // serialize -> copy -> deserialize -> serialize. The string must be byte-for-byte stable,
            // and every nested ItemSnapshot must survive the same Json.NET hop.
            string json1 = CellStore.SerializeData(first);
            string copied = new string(json1.ToCharArray());
            CellData second = CellStore.DeserializeData(copied);
            string json2 = CellStore.SerializeData(second);
            Check(result, string.Equals(raw, json2, StringComparison.Ordinal),
                "persistence: AE2_CELL_DATA changed after round-trip");
            Check(result, string.Equals(json1, json2, StringComparison.Ordinal),
                "persistence: serialized cell JSON is not stable");

            if (second?.items == null)
            {
                Check(result, false, "persistence: round-tripped cell has no item list");
                return;
            }

            foreach (CellEntry entry in second.items)
            {
                if (entry == null)
                {
                    continue;
                }

                string snapshotJson = SnapshotCodec.Serialize(entry.snap);
                ItemSnapshot back = SnapshotCodec.Deserialize(snapshotJson);
                string snapshotJson2 = SnapshotCodec.Serialize(back);
                Check(result, back != null && string.Equals(snapshotJson, snapshotJson2, StringComparison.Ordinal),
                    "persistence: snapshot JSON unstable for '" + (entry.id ?? "?") + "'");
            }
        }

        // helpers

        private static void Check(CellStorageTestResult result, bool condition, string message)
        {
            result.Checks++;
            if (!condition)
            {
                result.Mismatches.Add(message);
            }
        }

        private static void Check(NetworkStorageTestResult result, bool condition, string message)
        {
            result.Checks++;
            if (!condition)
            {
                result.Mismatches.Add(message);
            }
        }

        private static void Check(FluidTerminalTestResult result, bool condition, string message)
        {
            result.Checks++;
            if (!condition)
            {
                result.Mismatches.Add(message);
            }
        }

        private static void Check(StorageBusTestResult result, bool condition, string message)
        {
            result.Checks++;
            if (!condition)
            {
                result.Mismatches.Add(message);
            }
        }

        private static void Check(MachinePresentationTestResult result, bool condition, string message)
        {
            result.Checks++;
            if (!condition)
            {
                result.Mismatches.Add(message);
            }
        }

        private static void Check(ImportExportTestResult result, bool condition, string message)
        {
            result.Checks++;
            if (!condition)
            {
                result.Mismatches.Add(message);
            }
        }

        private static void Check(PatternTestResult result, bool condition, string message)
        {
            result.Checks++;
            if (!condition)
            {
                result.Mismatches.Add(message);
            }
        }

        private static void Check(PatternProviderTestResult result, bool condition, string message)
        {
            result.Checks++;
            if (!condition)
            {
                result.Mismatches.Add(message);
            }
        }

        private static void CompareParts(
            CellStorageTestResult result,
            string label,
            int[] expected,
            int[] actual)
        {
            int expectedLength = expected?.Length ?? 0;
            int actualLength = actual?.Length ?? 0;
            result.Checks++;
            if (expectedLength != actualLength)
            {
                result.Mismatches.Add(label + ": part count " + expectedLength.ToString() +
                    " != " + actualLength.ToString());
                return;
            }

            for (int i = 0; i < expectedLength; i++)
            {
                if (expected[i] != actual[i])
                {
                    result.Mismatches.Add(label + ": part[" + i.ToString() + "] expected " +
                        expected[i].ToString() + ", actual " + actual[i].ToString());
                }
            }
        }

        /// <summary>
        /// Round 2 whitelist proof: blank/encoded patterns and a filled storage cell survive a cell
        /// round-trip with their payload, while machines (drive/controller) are still rejected.
        /// </summary>
        private static void RunPatternStorageWhitelist(CellStorageTestResult result,
            List<GameItem> cleanup, ModLog log)
        {
            GameItem blank = CreateTracked(Ae2.BLANK_PATTERN, 1, cleanup);
            GameItem encoded = CreateTracked(Ae2.BLANK_PATTERN, 1, cleanup);
            GameItem drive = CreateTracked(Ae2.DRIVE, 1, cleanup);
            GameItem controller = CreateTracked(Ae2.CONTROLLER, 1, cleanup);
            GameItem blankCell = CreateCell(Ae2.CELL_ITEM_1K, cleanup);
            GameItem encodedCell = CreateCell(Ae2.CELL_ITEM_1K, cleanup);
            if (blank == null || encoded == null || drive == null || controller == null ||
                blankCell == null || encodedCell == null)
            {
                Check(result, false, "pattern whitelist: fixtures could not be created");
                return;
            }

            Check(result, SnapshotCodec.IsStorable(blank, out _),
                "pattern whitelist: blank pattern is not storable");

            PatternData data = PatternDataOf(
                new List<StackSpec> { PatternItemLine("scrap_metal", 8) },
                new List<StackSpec> { PatternItemLine("metal_ingot", 1) });
            Check(result, PatternDataCodec.TryWrite(encoded, data, out string writeReason),
                "pattern whitelist: encoded fixture could not be written: " + (writeReason ?? "<null>"));
            PatternItem.ApplyEncodedIdentity(encoded);
            Check(result, SnapshotCodec.IsStorable(encoded, out _),
                "pattern whitelist: encoded pattern is not storable");

            bool driveRejected = !SnapshotCodec.IsStorable(drive, out string driveReason) &&
                (driveReason == Ae2.REJECT_CONTAINER_KEY || driveReason == Ae2.REJECT_MACHINE_KEY);
            Check(result, driveRejected, "pattern whitelist: drive was not rejected as a machine");

            bool controllerRejected = !SnapshotCodec.IsStorable(controller, out string controllerReason) &&
                (controllerReason == Ae2.REJECT_CONTAINER_KEY ||
                 controllerReason == Ae2.REJECT_MACHINE_KEY);
            Check(result, controllerRejected,
                "pattern whitelist: controller was not rejected as a machine");

            // Blank pattern: stored and extracted with no payload, still a pattern.
            ItemSnapshot blankSnapshot = SnapshotCodec.Capture(blank);
            string blankKey = CellStore.VariantKey(blankSnapshot);
            bool blankStored = CellStore.TryAddItem(blankCell, CellTier.K1, blankSnapshot, 1, out int blankAdded);
            Check(result, blankStored && blankAdded == 1,
                "pattern whitelist: stored " + blankAdded.ToString() + " of 1 blank pattern");
            GameItem blankBack = CellStorage.CreateItemFromCell(blankCell, Ae2.BLANK_PATTERN, blankKey, 1);
            if (blankBack != null)
            {
                cleanup.Add(blankBack);
            }

            PatternReadResult blankRead = PatternDataCodec.Read(blankBack);
            Check(result, blankBack != null && blankBack.IsTag(Ae2.AE2_PATTERN_TAG) &&
                !blankRead.HasData && !blankRead.IsCorrupt,
                "pattern whitelist: blank pattern did not round-trip as a blank pattern");

            // Encoded pattern: payload, name and sprite survive the cell snapshot.
            ItemSnapshot encodedSnapshot = SnapshotCodec.Capture(encoded);
            PatternReadResult snapshotRead = PatternDataCodec.ReadSnapshot(encodedSnapshot);
            Check(result, snapshotRead.HasData && !snapshotRead.IsCorrupt &&
                snapshotRead.Data != null &&
                PatternDataCodec.Serialize(snapshotRead.Data) == PatternDataCodec.Serialize(data),
                "pattern whitelist: the network variant snapshot did not expose the encoded payload");
            string encodedKey = CellStore.VariantKey(encodedSnapshot);
            bool encodedStored = CellStore.TryAddItem(encodedCell, CellTier.K1, encodedSnapshot, 1,
                out int encodedAdded);
            Check(result, encodedStored && encodedAdded == 1,
                "pattern whitelist: stored " + encodedAdded.ToString() + " of 1 encoded pattern");
            GameItem encodedBack = CellStorage.CreateItemFromCell(encodedCell, Ae2.BLANK_PATTERN,
                encodedKey, 1);
            if (encodedBack != null)
            {
                cleanup.Add(encodedBack);
            }

            PatternReadResult encodedRead = PatternDataCodec.Read(encodedBack);
            Check(result, encodedBack != null && encodedRead.HasData && !encodedRead.IsCorrupt &&
                encodedRead.Data != null &&
                PatternDataCodec.Serialize(encodedRead.Data) == PatternDataCodec.Serialize(data),
                "pattern whitelist: encoded payload did not survive the cell round-trip");
            List<string> differences = encodedBack != null
                ? SnapshotCodec.Compare(encodedSnapshot, encodedBack)
                : new List<string> { "encoded extraction returned null" };
            result.Checks++;
            foreach (string difference in differences)
            {
                result.Mismatches.Add("pattern whitelist: " + difference);
            }

            // A cell stored as an item keeps AE2_CELL_DATA intact (allowed per the new whitelist):
            // fill a cell, store that cell inside a second cell, extract it, compare the payload.
            GameItem filledCell = CreateCell(Ae2.CELL_ITEM_1K, cleanup);
            GameItem holderCell = CreateCell(Ae2.CELL_ITEM_1K, cleanup);
            GameItem filler = CreateTracked("scrap_metal", 1, cleanup);
            if (filledCell != null && holderCell != null && filler != null)
            {
                CellStore.TryAddItem(filledCell, CellTier.K1, SnapshotCodec.Capture(filler), 1, out _);
                Check(result, SnapshotCodec.IsStorable(filledCell, out _),
                    "pattern whitelist: storage cell item is not storable");

                ItemSnapshot cellSnapshot = SnapshotCodec.Capture(filledCell);
                string cellKey = CellStore.VariantKey(cellSnapshot);
                bool cellStored = CellStore.TryAddItem(holderCell, CellTier.K1, cellSnapshot, 1,
                    out int cellAdded);
                Check(result, cellStored && cellAdded == 1,
                    "pattern whitelist: stored " + cellAdded.ToString() + " of 1 filled cell");
                GameItem cellBack = CellStorage.CreateItemFromCell(holderCell, Ae2.CELL_ITEM_1K,
                    cellKey, 1);
                if (cellBack != null)
                {
                    cleanup.Add(cellBack);
                }

                List<string> cellDifferences = cellBack != null
                    ? SnapshotCodec.Compare(cellSnapshot, cellBack)
                    : new List<string> { "filled cell extraction returned null" };
                result.Checks++;
                foreach (string difference in cellDifferences)
                {
                    result.Mismatches.Add("pattern whitelist: cell payload: " + difference);
                }

                CellData restoredCell = cellBack != null ? CellStore.Read(cellBack) : null;
                Check(result, restoredCell != null && CellStore.UsedUnits(restoredCell) == 1,
                    "pattern whitelist: extracted cell lost its AE2_CELL_DATA payload");
            }
        }

        private static GameItem CreateCell(string identifier, List<GameItem> cleanup)
        {
            GameItem cell = TryCreate(identifier);
            if (cell != null)
            {
                cleanup.Add(cell);
            }

            return cell;
        }

        private static GameItem CreateTracked(string identifier, int amount, List<GameItem> cleanup)
        {
            GameItem item = TryCreate(identifier);
            if (item != null)
            {
                if (amount > 0)
                {
                    item.SetAmount(amount);
                }

                cleanup.Add(item);
            }

            return item;
        }

        private static List<GameItem> One(GameItem item)
        {
            return new List<GameItem> { item };
        }

        private static int LiquidIndex(string liquidId)
        {
            for (int i = 0; i < Liquid.Liquids.Count; i++)
            {
                Liquid liquid = Liquid.Liquids[i];
                if (liquid != null && string.Equals(liquid.identifier, liquidId, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }

        private static List<string> FirstLiquidIds(int count)
        {
            List<string> ids = new List<string>();
            foreach (Liquid liquid in Liquid.Liquids)
            {
                if (liquid == null || string.IsNullOrEmpty(liquid.identifier))
                {
                    continue;
                }

                if (!ids.Contains(liquid.identifier))
                {
                    ids.Add(liquid.identifier);
                }

                if (ids.Count >= count)
                {
                    break;
                }
            }

            return ids;
        }

        private static FluidEntry FindFluid(CellData data, string liquidId)
        {
            if (data?.fluids == null)
            {
                return null;
            }

            foreach (FluidEntry entry in data.fluids)
            {
                if (entry != null && string.Equals(entry.liquidId, liquidId, StringComparison.Ordinal))
                {
                    return entry;
                }
            }

            return null;
        }

        private static GameItem FindEmptyLiquidContainer(List<GameItem> cleanup)
        {
            string[] candidates = { "water_jug", "large_bottled_water", "bottled_water", "small_bottled_water" };
            GameItem best = null;
            int bestCapacity = 0;
            foreach (string identifier in candidates)
            {
                GameItem candidate = CreateTracked(identifier, 1, cleanup);
                if (candidate == null || !candidate.IsTag(WaterHelper.LIQUID_CONTAINER_TAG))
                {
                    continue;
                }

                try
                {
                    int current = WaterHelper.GetCurrentCapacityUL(candidate);
                    if (current > 0)
                    {
                        WaterHelper.Remove(candidate, current); // 70043: empties the test container only
                    }
                }
                catch (Exception)
                {
                    continue;
                }

                int capacity = WaterHelper.GetTotalCapacity(candidate);
                if (capacity > bestCapacity)
                {
                    best = candidate;
                    bestCapacity = capacity;
                }
            }

            return best;
        }

        // ================================================================ network storage test
        //
        // Runs from the F9 "Test Network Storage" command button. Everything is created locally through
        // DirectoryMaster.Item and destroyed in
        // a finally block; nothing is inserted into the shop. RebuildFrom is given the explicit
        // candidate list, which is exactly the shape FindAllItem returns (drives plus a loose cell),
        // so D-02 exclusion is proven without moving anything into a shop container.

        private const int NetworkCellCapacity1K = 1024;

        public static NetworkStorageTestResult RunNetworkStorageTest(ModLog log)
        {
            NetworkStorageTestResult result = new NetworkStorageTestResult();
            List<GameItem> cleanup = new List<GameItem>();
            try
            {
                if (PlayerStore.Instance == null || SaveManager.IsDecoding)
                {
                    log?.Warning("Network storage test skipped: no loaded save or save decoding is active");
                    return result;
                }

                result.Ran = true;
                if (log != null)
                {
                    CellStore.Log = log;
                }

                // Two drives with different priorities. Scan order deliberately puts the LOW-priority
                // drive first so priority, not list order, has to decide who fills first.
                GameItem lowDrive = CreateNetworkDrive(0, cleanup, result, log);
                GameItem highDrive = CreateNetworkDrive(10, cleanup, result, log);
                if (lowDrive == null || highDrive == null)
                {
                    return FinishNetworkTest(result, log);
                }

                GameItem lowItemCell = InstallNetworkCell(lowDrive, Ae2.CELL_ITEM_1K, cleanup, result);
                GameItem highItemCell = InstallNetworkCell(highDrive, Ae2.CELL_ITEM_1K, cleanup, result);
                GameItem highFluidCell = InstallNetworkCell(highDrive, Ae2.CELL_FLUID_1K, cleanup, result);
                if (lowItemCell == null || highItemCell == null || highFluidCell == null)
                {
                    return FinishNetworkTest(result, log);
                }

                GameItem source = TryCreate("scrap_metal");
                if (source == null)
                {
                    Check(result, false, "network: could not create scrap_metal");
                    return FinishNetworkTest(result, log);
                }

                cleanup.Add(source);
                source.SetAmount(2000);
                ItemSnapshot snapshot = SnapshotCodec.Capture(source);
                if (snapshot == null)
                {
                    Check(result, false, "network: snapshot capture returned null");
                    return FinishNetworkTest(result, log);
                }

                // A loose cell: owned, carries AE2_CELL_TAG, but is not inside any drive (D-02).
                GameItem looseCell = TryCreate(Ae2.CELL_ITEM_1K);
                if (looseCell == null)
                {
                    Check(result, false, "network: could not create the loose cell");
                    return FinishNetworkTest(result, log);
                }

                cleanup.Add(looseCell);
                bool looseStored = CellStore.TryAddItem(looseCell, CellTier.K1, snapshot, 500, out int looseAdded);
                Check(result, looseStored && looseAdded == 500, "network: could not prefill the loose cell");

                NetworkStorage network = new NetworkStorage();
                network.RebuildFrom(new List<GameItem> { lowDrive, looseCell, highDrive });

                Check(result, network.Drives.Count == 2,
                    "network: expected 2 drives, found " + network.Drives.Count.ToString());
                if (network.Drives.Count < 2)
                {
                    return FinishNetworkTest(result, log);
                }

                // Sorted view: priority 10 before priority 0, regardless of scan order.
                Check(result, network.Drives[0].Priority == 10, "network: drive order is not priority-descending");
                Check(result, network.Drives[1].Priority == 0, "network: drive order tail is not priority 0");

                // D-02: the loose 1k cell (500 units) is not part of the network.
                Check(result, network.CapacityUnits == NetworkCellCapacity1K * 2,
                    "network: loose cell capacity leaked into the network");
                Check(result, network.UsedUnits == 0, "network: loose cell contents leaked into the network");

                // 1. Insertion fills the high-priority drive first.
                bool insertedOk = network.TryInsertItem(snapshot, 1500, out int inserted);
                Check(result, insertedOk && inserted == 1500,
                    "network: inserted " + inserted.ToString() + " of 1500");

                DriveView highView = FindDrive(network, 10);
                DriveView lowView = FindDrive(network, 0);
                Check(result, highView != null && highView.UsedUnits == NetworkCellCapacity1K,
                    "network: high-priority drive did not fill first");
                Check(result, lowView != null && lowView.UsedUnits == 1500 - NetworkCellCapacity1K,
                    "network: low-priority drive did not receive the spill");
                Check(result, network.UsedUnits == 1500, "network: network used units != 1500");
                Check(result, network.TypeCount == 1, "network: item type count != 1");

                // 2. Extraction drains the low-priority drive first.
                bool extractedOk = network.TryExtractItem(source.identifier,
                    CellStore.VariantKey(snapshot), 500, out List<(ItemSnapshot, int)> removed);
                int removedTotal = SumRemoved(removed);
                Check(result, extractedOk && removedTotal == 500,
                    "network: extracted " + removedTotal.ToString() + " of 500");
                Check(result, lowView != null && lowView.UsedUnits == 0,
                    "network: extraction did not drain the low-priority drive first");
                Check(result, highView != null &&
                    highView.UsedUnits == NetworkCellCapacity1K - (500 - (1500 - NetworkCellCapacity1K)),
                    "network: extraction did not take only the remainder from the high-priority drive");
                Check(result, removed.Count == 2, "network: extraction did not report both removals");

                // 4. Insert beyond total capacity reports the exact amount; the rest is untouched.
                int free = network.CapacityUnits - network.UsedUnits;
                bool overOk = network.TryInsertItem(snapshot, 2000, out int overInserted);
                int remainder = 2000 - overInserted;
                Check(result, overOk && overInserted == free,
                    "network: over-capacity insert reported " + overInserted.ToString() + " != " + free.ToString());
                Check(result, remainder == 952, "network: remainder " + remainder.ToString() + " != 952");
                Check(result, network.UsedUnits == network.CapacityUnits,
                    "network: network is not exactly full after over-capacity insert");

                // 5. Fluid and item cells aggregate separately.
                bool fluidOk = network.TryInsertFluid(Liquid.LIQUID_WATER, 1000L, out long fluidInserted);
                Check(result, fluidOk && fluidInserted == 1000L,
                    "network: fluid insert reported " + fluidInserted.ToString() + " of 1000");
                Check(result, network.FluidUsedUL == 1000L, "network: fluid used µL != 1000");
                Check(result, network.FluidCapacityUL == CellTiers.FluidCapacityUL(CellTier.K1),
                    "network: fluid capacity mismatch");
                Check(result, network.FluidTypeCount == 1, "network: fluid type count != 1");
                Check(result, network.UsedUnits == network.CapacityUnits,
                    "network: fluid write changed the item totals");
                Check(result, network.TypeCount == 1, "network: fluid write changed the item type count");

                bool fluidExtracted = network.TryExtractFluid(Liquid.LIQUID_WATER, 400L, out long fluidRemoved);
                Check(result, fluidExtracted && fluidRemoved == 400L,
                    "network: fluid extract reported " + fluidRemoved.ToString() + " of 400");
                Check(result, network.FluidUsedUL == 600L, "network: fluid used µL != 600 after extraction");

                // 6. Invalidate + Rebuild must reproduce identical totals.
                int usedBefore = network.UsedUnits;
                int capacityBefore = network.CapacityUnits;
                int typesBefore = network.TypeCount;
                long fluidUsedBefore = network.FluidUsedUL;
                long fluidCapacityBefore = network.FluidCapacityUL;
                int fluidTypesBefore = network.FluidTypeCount;

                network.Invalidate();
                network.Rebuild();

                Check(result, network.UsedUnits == usedBefore, "network: used units changed after Invalidate + Rebuild");
                Check(result, network.CapacityUnits == capacityBefore,
                    "network: capacity changed after Invalidate + Rebuild");
                Check(result, network.TypeCount == typesBefore, "network: type count changed after Invalidate + Rebuild");
                Check(result, network.FluidUsedUL == fluidUsedBefore,
                    "network: fluid used changed after Invalidate + Rebuild");
                Check(result, network.FluidCapacityUL == fluidCapacityBefore,
                    "network: fluid capacity changed after Invalidate + Rebuild");
                Check(result, network.FluidTypeCount == fluidTypesBefore,
                    "network: fluid type count changed after Invalidate + Rebuild");

                return FinishNetworkTest(result, log);
            }
            catch (Exception ex)
            {
                result.Passed = false;
                result.Mismatches.Add("threw " + ex.GetType().Name + ": " + ex.Message);
                result.MismatchCount = result.Mismatches.Count;
                log?.Error("Network storage FAIL: " + ex.GetType().Name + ": " + ex.Message);
                return result;
            }
            finally
            {
                // Destroying a drive also destroys the cells in its content window (202358 / 199329);
                // Destroy is idempotent, so a cell listed here is safe to destroy twice.
                foreach (GameItem item in cleanup)
                {
                    try
                    {
                        item?.Destroy();
                    }
                    catch (Exception)
                    {
                        // Cleanup must never mask the test result.
                    }
                }
            }
        }

        private static GameItem CreateNetworkDrive(
            int priority,
            List<GameItem> cleanup,
            NetworkStorageTestResult result,
            ModLog log)
        {
            GameItem drive = TryCreate(Ae2.DRIVE);
            if (drive == null)
            {
                Check(result, false, "network: could not create " + Ae2.DRIVE);
                return null;
            }

            cleanup.Add(drive);
            Drive.WritePriority(drive, priority);
            Check(result, Drive.ReadPriority(drive) == priority,
                "network: priority read " + Drive.ReadPriority(drive).ToString() + " != " + priority.ToString());
            Check(result, Drive.IsValid(drive), "network: drive content window has no cell slots");
            return drive;
        }

        private static GameItem InstallNetworkCell(
            GameItem drive,
            string cellIdentifier,
            List<GameItem> cleanup,
            NetworkStorageTestResult result)
        {
            GameItem cell = TryCreate(cellIdentifier);
            if (cell == null)
            {
                Check(result, false, "network: could not create " + cellIdentifier);
                return null;
            }

            cleanup.Add(cell);

            // TryAcceptAll returns the amount it could NOT place. the
            // drive holds ten independent GameSlotInventory slots, not one GameGridInventory.
            bool installed = Drive.TryInstallCell(drive, cell);
            Check(result, installed, "network: could not install " + cellIdentifier + " in the drive");
            return installed ? cell : null;
        }

        private static DriveView FindDrive(NetworkStorage network, int priority)
        {
            foreach (DriveView view in network.Drives)
            {
                if (view.Priority == priority)
                {
                    return view;
                }
            }

            return null;
        }

        private static int SumRemoved(List<(ItemSnapshot, int)> removed)
        {
            int total = 0;
            if (removed == null)
            {
                return total;
            }

            foreach ((ItemSnapshot snapshot, int amount) in removed)
            {
                // The snapshot is deliberately ignored: only the amount matters for this assertion.
                _ = snapshot;
                total += amount;
            }

            return total;
        }

        private static NetworkStorageTestResult FinishNetworkTest(NetworkStorageTestResult result, ModLog log)
        {
            result.MismatchCount = result.Mismatches.Count;
            result.Passed = result.Checks > 0 && result.MismatchCount == 0;
            if (result.Passed)
            {
                log?.Log("Network storage PASS (checks=" + result.Checks.ToString() + ")");
            }
            else
            {
                log?.Error("Network storage FAIL (" + result.MismatchCount.ToString() + " mismatch(es))");
                foreach (string mismatch in result.Mismatches)
                {
                    log?.Error("  " + mismatch);
                }
            }

            return result;
        }

        // ================================================================ machine presentation test
        //
        // Runs from the F9 "Test Machine Presentation" button. It proves the without
        // moving anything into the shop: every fixture is a fresh GameItem created through
        // DirectoryMaster.Item (a fresh uniqueId + ownership) and destroyed in a finally block.
        //
        // The controller animation is proven by calling Controller.ApplyFrame directly once, so the test
        // does not wait on the 0.12 s shared ticker. The sprite key is the observable: the factory starts
        // on ae2_controller_off, a charged battery selects a powered frame, an emptied battery and a
        // removed battery select the off sprite again.

        public static MachinePresentationTestResult RunMachinePresentationTest(ModLog log)
        {
            MachinePresentationTestResult result = new MachinePresentationTestResult();
            List<GameItem> cleanup = new List<GameItem>();
            try
            {
                if (PlayerStore.Instance == null || SaveManager.IsDecoding)
                {
                    log?.Warning("Machine presentation test skipped: no loaded save or save decoding is active");
                    return result;
                }

                result.Ran = true;
                if (log != null)
                {
                    CellStore.Log = log;
                }

                // (1) Controller factory presentation: filled 2x2, off sprite, one battery slot.
                GameItem controller = TryCreate(Ae2.CONTROLLER);
                if (controller == null)
                {
                    Check(result, false, "controller: could not create " + Ae2.CONTROLLER);
                    return FinishMachinePresentationTest(result, log);
                }

                cleanup.Add(controller);
                Check(result, IsFilledShape(controller, 2, 2),
                    "controller: shape is not a filled 2x2 footprint");
                Check(result, HasModSprite(controller, Controller.OffSpriteKey),
                    "controller: expected sprite " + Controller.OffSpriteKey + " from " + Ae2.MOD_ID +
                    ", found " + DescribeSprite(controller));

                bool hasBatterySlot = Controller.TryGetBatterySlot(controller, out GameSlotInventory batterySlot) &&
                    batterySlot != null;
                Check(result, hasBatterySlot, "controller: battery slot was not found");

                // ONE shared ticker must be running after the game-load hook (no per-item coroutine).
                Check(result, Controller.TickerRunning,
                    "controller: the shared animation ticker is not running");

                // The other two 2x2 parts: the factory footprint and art must match the registry.
                CheckFactoryPresentation(Ae2.PATTERN_PROVIDER, "ae2_provider", cleanup, result);
                CheckFactoryPresentation(Ae2.DRIVE, "ae2_drive", cleanup, result);

                if (!hasBatterySlot)
                {
                    return FinishMachinePresentationTest(result, log);
                }

                // (2) Battery in/out toggles powered state and the sprite key.
                Check(result, !Controller.IsPowered(controller),
                    "controller: a factory-fresh controller reports powered");
                Controller.ApplyFrame(new List<GameItem> { controller }, 0);
                Check(result, HasModSprite(controller, Controller.OffSpriteKey),
                    "controller: an unpowered frame is not " + Controller.OffSpriteKey);

                GameItem battery = TryCreate("energy_credit");
                if (battery == null)
                {
                    Check(result, false, "controller: could not create energy_credit");
                    return FinishMachinePresentationTest(result, log);
                }

                cleanup.Add(battery);
                int batteryRemaining = GraphUtils.TryAcceptAll(batterySlot, battery);
                Check(result, batteryRemaining == 0,
                    "controller: battery insert left " + batteryRemaining.ToString() + " unit(s) unplaced");
                Check(result, Controller.IsPowered(controller),
                    "controller: a charged energy_credit did not power the controller");

                bool chargeRead = Controller.TryGetBatteryCharge(controller, out int charge, out int chargeMax);
                Check(result, chargeRead && charge == 100 && chargeMax == 100,
                    "controller: battery charge read " + charge.ToString() + "/" + chargeMax.ToString() + " != 100/100");

                // Drive the shared ticker function directly for frame 3; no wall-clock wait.
                Controller.ApplyFrame(new List<GameItem> { controller }, 3);
                Check(result, HasModSprite(controller, Controller.FrameSpriteKey(3)),
                    "controller: powered frame is not " + Controller.FrameSpriteKey(3) +
                    ", found " + DescribeSprite(controller));

                // A 0-energy plain power source is retained by CanDrawPowerSource(source, 0), so the
                // controller must additionally require positive energy to count it as usable power.
                battery.ModifyTag("power_source_item_energy", state => state.SetInt(0));
                Check(result, !Controller.IsPowered(controller),
                    "controller: a 0-energy power source counted as usable power");
                battery.ModifyTag("power_source_item_energy", state => state.SetInt(100));
                Check(result, Controller.IsPowered(controller),
                    "controller: a restored 100-energy battery did not power the controller");

                bool batteryRemoved = batterySlot.Expel(battery);
                Check(result, batteryRemoved, "controller: could not remove the battery");
                Check(result, !Controller.IsPowered(controller),
                    "controller: still powered after the battery was removed");
                Controller.ApplyFrame(new List<GameItem> { controller }, 4);
                Check(result, HasModSprite(controller, Controller.OffSpriteKey),
                    "controller: the sprite did not return to " + Controller.OffSpriteKey + " after removal");

                // (3) Drive: exactly ten independent cell slots and no battery slot; each slot rejects a
                // non-cell and accepts a cell.
                GameItem drive = TryCreate(Ae2.DRIVE);
                if (drive == null)
                {
                    Check(result, false, "drive: could not create " + Ae2.DRIVE);
                    return FinishMachinePresentationTest(result, log);
                }

                cleanup.Add(drive);
                bool slotsFound = Drive.TryGetCellSlots(drive, out List<CellSlotInventory> slots) &&
                    slots != null && slots.Count == Drive.CellSlotCount;
                Check(result, slotsFound,
                    "drive: expected " + Drive.CellSlotCount.ToString() + " cell slots, found " +
                    (slots == null ? "none" : slots.Count.ToString()));
                if (!slotsFound)
                {
                    return FinishMachinePresentationTest(result, log);
                }

                HashSet<int> indices = new HashSet<int>();
                foreach (CellSlotInventory slot in slots)
                {
                    indices.Add(slot.Index);
                }

                Check(result, indices.Count == Drive.CellSlotCount,
                    "drive: cell slot indices are not unique 0.." + (Drive.CellSlotCount - 1).ToString());

                // No battery slot: every GameSlotInventory in the drive is one of the ten cell slots,
                // and the machine was not marked rechargable by MachineHelper.SetupBatterySlot.
                List<GameSlotInventory> allSlotInventories = GraphUtils.FindAllChildrenType<GameSlotInventory>(drive);
                int nonCellSlotInventories = 0;
                if (allSlotInventories != null)
                {
                    foreach (GameSlotInventory inventory in allSlotInventories)
                    {
                        if (!(inventory is CellSlotInventory))
                        {
                            nonCellSlotInventories++;
                        }
                    }
                }

                Check(result, allSlotInventories != null &&
                    allSlotInventories.Count == Drive.CellSlotCount && nonCellSlotInventories == 0,
                    "drive: expected exactly " + Drive.CellSlotCount.ToString() +
                    " slots and no battery slot, found " +
                    (allSlotInventories == null ? "none" : allSlotInventories.Count.ToString()) +
                    " slot(s), " + nonCellSlotInventories.ToString() + " non-cell slot(s)");
                Check(result, !drive.IsTag("MACHINE_RECHARGABLE_TAG"),
                    "drive: still carries MACHINE_RECHARGABLE_TAG (a battery slot was registered)");

                // `battery` was expelled above, so it is an ordinary unparented non-cell item.
                int rejected = 0;
                foreach (CellSlotInventory slot in slots)
                {
                    bool predicateRejects = slot.mayInventoryAddItemFunc != null &&
                        !slot.mayInventoryAddItemFunc(battery, slot);
                    int remaining = GraphUtils.TryAcceptAll(slot, battery);
                    if (predicateRejects && remaining > 0)
                    {
                        rejected++;
                    }
                }

                Check(result, rejected == slots.Count,
                    "drive: " + (slots.Count - rejected).ToString() + " cell slot(s) accepted a non-cell");

                int installed = 0;
                foreach (CellSlotInventory slot in slots)
                {
                    GameItem cell = TryCreate(Ae2.CELL_ITEM_1K);
                    if (cell == null)
                    {
                        continue;
                    }

                    cleanup.Add(cell);
                    int remaining = GraphUtils.TryAcceptAll(slot, cell);
                    if (remaining == 0 && ReferenceEquals(slot.childItem, cell))
                    {
                        installed++;
                    }
                }

                Check(result, installed == slots.Count,
                    "drive: installed " + installed.ToString() + " of " + slots.Count.ToString() + " cells");

                // (4) The network discovers cells inside all ten slots and reports their capacity.
                NetworkStorage network = new NetworkStorage();
                network.RebuildFrom(new List<GameItem> { drive });
                Check(result, network.DriveCount == 1,
                    "network: expected 1 drive, found " + network.DriveCount.ToString());
                Check(result, network.CapacityUnits == NetworkCellCapacity1K * Drive.CellSlotCount,
                    "network: capacity " + network.CapacityUnits.ToString() + " != " +
                    (NetworkCellCapacity1K * Drive.CellSlotCount).ToString());
                Check(result, network.UsedUnits == 0,
                    "network: fresh cells report " + network.UsedUnits.ToString() + " used units");
                if (network.Drives.Count == 1)
                {
                    Check(result, network.Drives[0].Valid, "network: the drive view is invalid");
                    Check(result, network.Drives[0].CellCount == Drive.CellSlotCount,
                        "network: discovered " + network.Drives[0].CellCount.ToString() + " of " +
                        Drive.CellSlotCount.ToString() + " cells");
                }

                return FinishMachinePresentationTest(result, log);
            }
            catch (Exception ex)
            {
                result.Passed = false;
                result.Mismatches.Add("threw " + ex.GetType().Name + ": " + ex.Message);
                result.MismatchCount = result.Mismatches.Count;
                log?.Error("Machine presentation FAIL: " + ex.GetType().Name + ": " + ex.Message);
                return result;
            }
            finally
            {
                // Destroying a drive also destroys the cells in its content window (202358 / 199329);
                // Destroy is idempotent, so a fixture can be listed more than once safely.
                foreach (GameItem item in cleanup)
                {
                    try
                    {
                        item?.Destroy();
                    }
                    catch (Exception)
                    {
                        // Cleanup must never mask the test result.
                    }
                }
            }
        }

        private static void CheckFactoryPresentation(
            string identifier,
            string spriteKey,
            List<GameItem> cleanup,
            MachinePresentationTestResult result)
        {
            GameItem item = TryCreate(identifier);
            if (item == null)
            {
                Check(result, false, identifier + ": could not create the item");
                return;
            }

            cleanup.Add(item);
            Check(result, IsFilledShape(item, 2, 2),
                identifier + ": shape is not a filled 2x2 footprint");
            Check(result, HasModSprite(item, spriteKey),
                identifier + ": expected sprite " + spriteKey + " from " + Ae2.MOD_ID +
                ", found " + DescribeSprite(item));
        }

        private static bool IsFilledShape(GameItem item, int width, int height)
        {
            GridShape shape = item?.shape;
            if (shape == null || shape.width != width || shape.height != height)
            {
                return false;
            }

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    if (shape.GetLocal(x, y) == 0)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static bool HasModSprite(GameItem item, string spriteKey)
        {
            return item != null && item.useSpriteFromMod &&
                string.Equals(item.spriteAtlasPath, Ae2.MOD_ID, StringComparison.Ordinal) &&
                string.Equals(item.spritePath, spriteKey, StringComparison.Ordinal);
        }

        private static string DescribeSprite(GameItem item)
        {
            if (item == null)
            {
                return "<null item>";
            }

            return (item.spriteAtlasPath ?? "?") + "/" + (item.spritePath ?? "?") +
                (item.useSpriteFromMod ? " (mod)" : " (base)");
        }

        private static MachinePresentationTestResult FinishMachinePresentationTest(
            MachinePresentationTestResult result,
            ModLog log)
        {
            result.MismatchCount = result.Mismatches.Count;
            result.Passed = result.Checks > 0 && result.MismatchCount == 0;
            if (result.Passed)
            {
                log?.Log("Machine presentation PASS (checks=" + result.Checks.ToString() + ")");
            }
            else
            {
                log?.Error("Machine presentation FAIL (" + result.MismatchCount.ToString() + " mismatch(es))");
                foreach (string mismatch in result.Mismatches)
                {
                    log?.Error("  " + mismatch);
                }
            }

            return result;
        }

        // ================================================================ storage bus test
        //
        // Runs from the F9 "Test Storage Bus" button. Every fixture is a fresh GameItem created through
        // DirectoryMaster or ItemDirectory.CreateEmptyItem; nothing is inserted into the shop. The
        // target is a synthetic owned container (ae2_test_container: CONTAINER_TAG + a plain 8x8
        // GameGridInventory content window) addressed by item:<uniqueId>, exactly like a container
        // chosen in the bus window. A synthetic grid carries no base-game mayInventoryAddItemFunc,
        // lock or equip requirement, so a fixture refusal can only come from the engine rules that
        // DescribeGridRefusal reports next to the failure. Everything is destroyed in finally.

        public static StorageBusTestResult RunStorageBusTest(ModLog log)
        {
            StorageBusTestResult result = new StorageBusTestResult();
            List<GameItem> cleanup = new List<GameItem>();
            List<GameGridInventory> grids = new List<GameGridInventory>();
            try
            {
                if (PlayerStore.Instance == null || SaveManager.IsDecoding)
                {
                    log?.Warning("Storage bus test skipped: no loaded save or save decoding is active");
                    return result;
                }

                result.Ran = true;
                if (log != null)
                {
                    CellStore.Log = log;
                }

                // A synthetic, owned container item (ae2_test_container: CONTAINER_TAG + an 8x8
                // GameGridInventory content window). Base-game containers install their own
                // mayInventoryAddItemFunc (ContainerHelper.InitContainerItem) and can refuse a fixture
                // stack for reasons unrelated to the bus; a plain grid has no such predicate. Target
                // item:<uniqueId> at this container, as a player configures it in the bus window.
                GameItem container = CreateBusTestContainer(cleanup, result, out GameGridInventory targetGrid);
                if (container == null || targetGrid == null)
                {
                    return FinishStorageBusTest(result, log);
                }

                grids.Add(targetGrid);

                GameItem scrap = CreateTracked("scrap_metal", 10, cleanup);
                GameItem metal = CreateTracked("metal_ingot", 10, cleanup);
                if (scrap == null || metal == null)
                {
                    Check(result, false, "bus: could not create scrap_metal/metal_ingot");
                    return FinishStorageBusTest(result, log);
                }

                // Prove the fixture grid can take the fixture item BEFORE the bus does anything, and
                // name every engine rule involved if it cannot: a fixture problem must never again
                // look like a storage-bus bug.
                bool fixtureAccepts = false;
                try
                {
                    fixtureAccepts = GraphUtils.CanAccept(targetGrid, scrap);
                }
                catch (Exception)
                {
                    fixtureAccepts = false;
                }

                Check(result, fixtureAccepts,
                    "bus: fixture target grid cannot accept the target item (" +
                    DescribeGridRefusal(targetGrid, scrap) + ")");
                Check(result, GraphUtils.TryAcceptAll(targetGrid, scrap) == 0,
                    "bus: could not put the target item into the target grid (" +
                    DescribeGridRefusal(targetGrid, scrap) + ")");
                ItemSnapshot scrapSnapshot = SnapshotCodec.Capture(scrap);
                ItemSnapshot metalSnapshot = SnapshotCodec.Capture(metal);
                if (scrapSnapshot == null || metalSnapshot == null)
                {
                    Check(result, false, "bus: snapshot capture returned null");
                    return FinishStorageBusTest(result, log);
                }

                string busTarget = TargetResolver.ItemTarget(container.uniqueId);
                GameItem bus = CreateBus(busTarget,
                    Ae2.BUS_MODE_READ_WRITE, Ae2.BUS_FILTER_ALL, null, 10, null, cleanup, result);
                if (bus == null)
                {
                    return FinishStorageBusTest(result, log);
                }

                // The explicit candidate list is exactly what FindAllItem returns in shape: the bus
                // and the real container it targets. ResolveItemTarget scans this list by uniqueId.
                List<GameItem> candidates = new List<GameItem> { bus, container };
                NetworkStorage network = new NetworkStorage();
                network.RebuildFrom(candidates);

                // (1) The bus exposes the container grid's contents in the variant list.
                Check(result, network.StorageBusCount == 1, "bus: expected 1 storage bus");
                Check(result, network.ActiveStorageBusCount == 1, "bus: bus is not active");
                Check(result, network.ProviderCount == 1, "bus: expected 1 provider");
                StorageBusView view = network.StorageBuses.Count > 0 ? network.StorageBuses[0] : null;
                Check(result, view != null && view.Valid,
                    "bus: item:<uniqueId> target did not resolve (" +
                    (view != null && !string.IsNullOrEmpty(view.ErrorKey) ? view.ErrorKey : "no error key") +
                    "; container=" + (container.identifier ?? "?") +
                    " uid=" + container.uniqueId.ToString());
                Check(result, view != null && view.Target != null &&
                    view.Target.Inventories.Count == 1,
                    "bus: resolved target does not expose exactly one inventory");
                Check(result, view == null || view.TargetItemCount == 1,
                    "bus: target item count != 1");
                Check(result, VariantCount(network.ItemVariants(), "scrap_metal") == 10,
                    "bus: target items are not exposed in ItemVariants");

                // (2) Network insert writes the target; extract removes exactly and snapshots the units.
                bool inserted = network.TryInsertItem(metalSnapshot, 5, out int insertedAmount);
                Check(result, inserted && insertedAmount == 5,
                    "bus: insert reported " + insertedAmount.ToString() + " of 5");
                Check(result, CountGridUnits(targetGrid, "metal_ingot") == 5,
                    "bus: insert did not write 5 metal_ingot into the target");

                bool extracted = network.TryExtractItem("metal_ingot",
                    CellStore.VariantKey(metalSnapshot), 3,
                    out List<(ItemSnapshot, int)> removed);
                Check(result, extracted && SumRemoved(removed) == 3,
                    "bus: extract did not report exactly 3 metal_ingot");
                Check(result, CountGridUnits(targetGrid, "metal_ingot") == 2,
                    "bus: extract did not leave 2 metal_ingot in the target");
                Check(result, removed.Count == 1 && removed[0].Item1 != null &&
                    removed[0].Item1.unitCount == 3 &&
                    removed[0].Item1.identifier == "metal_ingot",
                    "bus: extracted snapshot is not 3 x metal_ingot");

                // (3) read_only refuses insert but still allows extract; write_only does the opposite.
                Check(result, ConfigureBus(bus, busTarget, Ae2.BUS_MODE_READ_ONLY,
                    Ae2.BUS_FILTER_ALL, null, 10), "bus: could not write read_only config");
                network.RebuildFrom(candidates);
                bool readOnlyInsert = network.TryInsertItem(metalSnapshot, 4, out int readOnlyAdded);
                Check(result, !readOnlyInsert && readOnlyAdded == 0,
                    "bus: read_only accepted an insert");
                Check(result, CountGridUnits(targetGrid, "metal_ingot") == 2,
                    "bus: read_only insert changed the target");
                bool readOnlyExtract = network.TryExtractItem("metal_ingot",
                    CellStore.VariantKey(metalSnapshot), 1, out List<(ItemSnapshot, int)> readOnlyRemoved);
                Check(result, readOnlyExtract && SumRemoved(readOnlyRemoved) == 1,
                    "bus: read_only refused a valid extract");

                Check(result, ConfigureBus(bus, busTarget, Ae2.BUS_MODE_WRITE_ONLY,
                    Ae2.BUS_FILTER_ALL, null, 10), "bus: could not write write_only config");
                network.RebuildFrom(candidates);
                bool writeOnlyExtract = network.TryExtractItem("metal_ingot",
                    CellStore.VariantKey(metalSnapshot), 1, out _);
                Check(result, !writeOnlyExtract, "bus: write_only accepted an extract");
                bool writeOnlyInsert = network.TryInsertItem(metalSnapshot, 2, out int writeOnlyAdded);
                Check(result, writeOnlyInsert && writeOnlyAdded == 2,
                    "bus: write_only refused an insert");

                // (4) allow lists exactly the listed identifier; block rejects it.
                Check(result, ConfigureBus(bus, busTarget, Ae2.BUS_MODE_READ_WRITE,
                    Ae2.BUS_FILTER_ALLOW, new List<string> { "scrap_metal" }, 10),
                    "bus: could not write allow filter config");
                network.RebuildFrom(candidates);
                bool allowMetal = network.TryInsertItem(metalSnapshot, 3, out int allowMetalAdded);
                Check(result, !allowMetal && allowMetalAdded == 0,
                    "bus: allow filter accepted an unlisted identifier");
                int scrapBefore = CountGridUnits(targetGrid, "scrap_metal");
                bool allowScrap = network.TryInsertItem(scrapSnapshot, 3, out int allowScrapAdded);
                Check(result, allowScrap && allowScrapAdded == 3,
                    "bus: allow filter rejected the listed identifier");
                Check(result, CountGridUnits(targetGrid, "scrap_metal") == scrapBefore + 3,
                    "bus: allow-filter insert did not reach the target");
                IReadOnlyList<ItemVariantView> allowVariants = network.ItemVariants();
                Check(result, VariantCount(allowVariants, "scrap_metal") == scrapBefore + 3,
                    "bus: allow filter did not expose the listed variant");
                Check(result, VariantCount(allowVariants, "metal_ingot") == 0,
                    "bus: allow filter exposed an unlisted variant");

                Check(result, ConfigureBus(bus, busTarget, Ae2.BUS_MODE_READ_WRITE,
                    Ae2.BUS_FILTER_BLOCK, new List<string> { "metal_ingot" }, 10),
                    "bus: could not write block filter config");
                network.RebuildFrom(candidates);
                bool blockMetal = network.TryInsertItem(metalSnapshot, 3, out int blockMetalAdded);
                Check(result, !blockMetal && blockMetalAdded == 0,
                    "bus: block filter accepted a listed identifier");
                int blockScrapBefore = CountGridUnits(targetGrid, "scrap_metal");
                bool blockScrap = network.TryInsertItem(scrapSnapshot, 2, out int blockScrapAdded);
                Check(result, blockScrap && blockScrapAdded == 2,
                    "bus: block filter rejected an unlisted identifier");
                Check(result, CountGridUnits(targetGrid, "scrap_metal") == blockScrapBefore + 2,
                    "bus: block-filter insert did not reach the target");

                // (5) Two buses on the same target count once, and the higher-priority settings win.
                GameItem bus2 = CreateBus(busTarget, Ae2.BUS_MODE_READ_WRITE,
                    Ae2.BUS_FILTER_ALL, null, 5, null, cleanup, result);
                if (bus2 != null)
                {
                    Check(result, ConfigureBus(bus, busTarget, Ae2.BUS_MODE_READ_ONLY,
                        Ae2.BUS_FILTER_ALL, null, 10), "bus: could not set dedupe winner config");
                    Check(result, ConfigureBus(bus2, busTarget, Ae2.BUS_MODE_READ_WRITE,
                        Ae2.BUS_FILTER_ALL, null, 5), "bus: could not set dedupe loser config");

                    List<GameItem> pair = new List<GameItem> { bus, bus2, container };
                    network.RebuildFrom(pair);
                    Check(result, network.StorageBusCount == 2, "bus: expected 2 discovered buses");
                    Check(result, network.ActiveStorageBusCount == 1,
                        "bus: duplicate target was not deduplicated");
                    Check(result, network.ProviderCount == 1,
                        "bus: duplicate target produced more than one provider");

                    StorageBusView winner = FindBusView(network, 10);
                    StorageBusView loser = FindBusView(network, 5);
                    Check(result, winner != null && winner.Valid && !winner.Shadowed,
                        "bus: higher-priority bus did not win the target");
                    Check(result, loser != null && loser.Shadowed,
                        "bus: lower-priority duplicate was not shadowed");

                    int dedupeBefore = CountGridUnits(targetGrid, "scrap_metal");
                    bool dedupeInsert = network.TryInsertItem(scrapSnapshot, 1, out int dedupeAdded);
                    Check(result, !dedupeInsert && dedupeAdded == 0,
                        "bus: dedupe did not keep the winner's read_only settings");
                    Check(result, CountGridUnits(targetGrid, "scrap_metal") == dedupeBefore,
                        "bus: deduped insert changed the target");
                    Check(result, VariantCount(network.ItemVariants(), "scrap_metal") == dedupeBefore,
                        "bus: deduplicated target was counted more than once");
                }

                // (7) A direct add/remove in the target container fires the installed change hook and
                // the deferred, coalesced refresh updates the view. This proves event-driven
                // invalidation without a UI and without depending on wall-clock timing: the test
                // applies the pending refresh directly instead of sleeping.
                int notificationsBefore = NetworkStorage.TargetChangeNotifications;
                // A fresh identifier (never inserted through the bus above) guarantees a new slot, so
                // the game fires onSlotAddItemEndFunc instead of stacking into an existing stack.
                GameItem direct = CreateTracked("raw_meat", 4, cleanup);
                Check(result, direct != null, "bus: could not create the direct-add item");
                if (direct != null)
                {
                    int beforeAdd = CountGridUnits(targetGrid, "raw_meat");
                    network.Invalidate();
                    network.RebuildFrom(candidates);
                    int usedBeforeAdd = network.UsedUnits;

                    Check(result, GraphUtils.TryAcceptAll(targetGrid, direct) == 0,
                        "bus: could not add directly to the target container (" +
                        DescribeGridRefusal(targetGrid, direct) + ")");
                    Check(result, NetworkStorage.TargetChangeNotifications > notificationsBefore,
                        "bus: target change hook did not fire on a direct add");
                    Check(result, NetworkStorage.RefreshPending,
                        "bus: direct add did not defer a coalesced refresh");

                    NetworkStorage.ApplyPendingRefresh(network);
                    Check(result, !NetworkStorage.RefreshPending,
                        "bus: applying the deferred refresh did not clear the pending flag");
                    Check(result, CountGridUnits(targetGrid, "raw_meat") == beforeAdd + 4,
                        "bus: direct add did not reach the target");
                    Check(result, VariantCount(network.ItemVariants(), "raw_meat") == beforeAdd + 4,
                        "bus: variants are stale after the deferred refresh");
                    Check(result, network.UsedUnits == usedBeforeAdd + 4,
                        "bus: used units are stale after the deferred refresh");

                    int beforeRemove = CountGridUnits(targetGrid, "raw_meat");
                    int usedBeforeRemove = network.UsedUnits;
                    bool expelled = true;
                    try
                    {
                        expelled = targetGrid.Expel(direct);
                    }
                    catch (Exception)
                    {
                        expelled = false;
                    }

                    Check(result, expelled && direct.parentInventory == null,
                        "bus: could not remove directly from the target container");
                    Check(result,
                        NetworkStorage.TargetChangeNotifications > notificationsBefore + 1,
                        "bus: target change hook did not fire on a direct remove");
                    Check(result, NetworkStorage.RefreshPending,
                        "bus: direct remove did not defer a coalesced refresh");

                    NetworkStorage.ApplyPendingRefresh(network);
                    Check(result, !NetworkStorage.RefreshPending,
                        "bus: applying the deferred refresh did not clear the pending flag");
                    Check(result, CountGridUnits(targetGrid, "raw_meat") == beforeRemove - 4,
                        "bus: direct remove did not reach the target");
                    Check(result,
                        VariantCount(network.ItemVariants(), "raw_meat") == beforeRemove - 4,
                        "bus: variants are stale after a direct remove");
                    Check(result, network.UsedUnits == usedBeforeRemove - 4,
                        "bus: used units are stale after a direct remove");
                }

                // (6) An invalid target is reported without breaking the rest of the network, and a
                // destroyed target item is likewise reported as invalid.
                GameItem badBus = CreateBus(TargetResolver.ItemTarget(int.MaxValue),
                    Ae2.BUS_MODE_READ_WRITE, Ae2.BUS_FILTER_ALL, null, 0, null, cleanup, result);
                GameItem drive = CreateBusTestDrive(cleanup, result);
                if (badBus != null && drive != null)
                {
                    NetworkStorage other = new NetworkStorage();
                    other.RebuildFrom(new List<GameItem> { badBus, drive });
                    Check(result, other.StorageBusCount == 1, "bus: invalid target bus was not listed");
                    StorageBusView badView = other.StorageBuses.Count > 0 ? other.StorageBuses[0] : null;
                    Check(result, badView != null && !badView.Valid &&
                        !string.IsNullOrEmpty(badView.ErrorKey),
                        "bus: missing target was not reported invalid");
                    Check(result, other.Drives.Count == 1 && other.Drives[0].Valid,
                        "bus: invalid bus broke the drive view");
                    Check(result, other.CapacityUnits == NetworkCellCapacity1K,
                        "bus: invalid bus contributed capacity");
                    bool driveInsert = other.TryInsertItem(metalSnapshot, 10, out int driveAdded);
                    Check(result, driveInsert && driveAdded == 10,
                        "bus: invalid bus prevented a drive insert");
                    Check(result, other.Drives[0].UsedUnits == 10,
                        "bus: drive did not receive the insert beside an invalid bus");

                    GameItem doomed = TryCreate("metal_ingot");
                    if (doomed != null)
                    {
                        cleanup.Add(doomed);
                        int doomedId = doomed.uniqueId;
                        doomed.Destroy();
                        GameItem destroyedTargetBus = CreateBus(TargetResolver.ItemTarget(doomedId),
                            Ae2.BUS_MODE_READ_WRITE, Ae2.BUS_FILTER_ALL, null, 0, null, cleanup, result);
                        if (destroyedTargetBus != null)
                        {
                            NetworkStorage destroyedNetwork = new NetworkStorage();
                            destroyedNetwork.RebuildFrom(new List<GameItem>
                            {
                                destroyedTargetBus, doomed, drive,
                            });
                            Check(result, destroyedNetwork.StorageBusCount == 1,
                                "bus: destroyed-target bus was not listed");
                            StorageBusView destroyedView = destroyedNetwork.StorageBuses.Count > 0
                                ? destroyedNetwork.StorageBuses[0]
                                : null;
                            Check(result, destroyedView != null && !destroyedView.Valid &&
                                !string.IsNullOrEmpty(destroyedView.ErrorKey),
                                "bus: destroyed target was not reported invalid");
                            Check(result, destroyedNetwork.Drives.Count == 1 &&
                                destroyedNetwork.Drives[0].Valid,
                                "bus: destroyed target broke the drive view");
                        }
                    }
                }

                return FinishStorageBusTest(result, log);
            }
            catch (Exception ex)
            {
                result.Passed = false;
                result.Mismatches.Add("threw " + ex.GetType().Name + ": " + ex.Message);
                result.MismatchCount = result.Mismatches.Count;
                log?.Error("Storage bus FAIL: " + ex.GetType().Name + ": " + ex.Message);
                return result;
            }
            finally
            {
                // Destroy every item still inside the fixture grids first (these include inserted items
                // that are not in `cleanup`), then the tracked fixtures. Destroy is idempotent.
                foreach (GameGridInventory grid in grids)
                {
                    try
                    {
                        List<GameItem> children = grid.childItems;
                        if (children == null)
                        {
                            continue;
                        }

                        foreach (GameItem child in children)
                        {
                            try
                            {
                                child?.Destroy();
                            }
                            catch (Exception)
                            {
                                // Cleanup must never mask the test result.
                            }
                        }
                    }
                    catch (Exception)
                    {
                        // Grid already torn down.
                    }
                }

                foreach (GameItem item in cleanup)
                {
                    try
                    {
                        item?.Destroy();
                    }
                    catch (Exception)
                    {
                        // Cleanup must never mask the test result.
                    }
                }
            }
        }

        private static GameItem CreateBus(string target, string mode, string filterMode,
            List<string> filters, int priority, GameGridInventory hostGrid, List<GameItem> cleanup,
            StorageBusTestResult result)
        {
            GameItem bus = CreateTracked(Ae2.STORAGE_BUS, 1, cleanup);
            if (bus == null)
            {
                Check(result, false, "bus: could not create " + Ae2.STORAGE_BUS);
                return null;
            }

            if (!ConfigureBus(bus, target, mode, filterMode, filters, priority))
            {
                Check(result, false, "bus: could not write AE2_BUS_CONFIG");
                return null;
            }

            if (hostGrid != null)
            {
                int remaining = GraphUtils.TryAcceptAll(hostGrid, bus);
                Check(result, remaining == 0, "bus: could not place the bus in its target grid");
                if (remaining != 0)
                {
                    return null;
                }
            }

            return bus;
        }

        // A synthetic container: CONTAINER_TAG, owned, uniqueId from the save allocator, and a plain
        // 8x8 GameGridInventory content window. Targeting it by item:<uniqueId> exercises the same
        // resolver path as the bus window's dropdown. Unlike a base-game container it installs no
        // mayInventoryAddItemFunc, so the grid accepts ordinary owned items exactly like a drive cell
        // grid. The bus itself is never stored inside the container (hostGrid is null).
        private const string BusTestContainerIdentifier = "ae2_test_container";
        private const int BusTestContainerWidth = 8;
        private const int BusTestContainerHeight = 8;

        // A grid caps each placement at one unit unless either the item or the inventory declares a
        // stack amount . The fixtures move artificial
        // stacks (10 x scrap_metal) and the extract scenario proves the partial-stack snapshot path,
        // so the synthetic grid declares a slot capacity explicitly. This is a capacity rule, not an
        // insert restriction: no item is refused.
        private const int BusTestContainerStackLimit = 99;

        private static GameItem CreateBusTestContainer(List<GameItem> cleanup,
            StorageBusTestResult result, out GameGridInventory grid)
        {
            return CreateBusTestContainer(cleanup,
                (ok, message) => Check(result, ok, message), out grid);
        }

        private static GameItem CreateBusTestContainer(List<GameItem> cleanup,
            ImportExportTestResult result, out GameGridInventory grid)
        {
            return CreateBusTestContainer(cleanup,
                (ok, message) => Check(result, ok, message), out grid);
        }

        private static GameItem CreateBusTestContainer(List<GameItem> cleanup,
            Action<bool, string> check, out GameGridInventory grid)
        {
            grid = null;
            GameItem container = null;
            try
            {
                container = ItemDirectory.CreateEmptyItem(BusTestContainerIdentifier);
                container.EnableTag(ContainerHelper.CONTAINER_TAG);

                PixelWindow window = new PixelWindow(false, null, WindowStyle.Machinery);
                GameGridInventory content = new GameGridInventory(
                    BusTestContainerWidth, BusTestContainerHeight);
                content.maxSlotAmountItemFunc =
                    (GameItem _, GameInventory _, SlotMarker _) => BusTestContainerStackLimit;
                window.Attach(content);
                container.SetContentWindow(window);

                GeneralHelper.SetItemOwned(container, true);
                if (container.uniqueId == 0 && PlayerStore.Instance != null)
                {
                    container.uniqueId = PlayerStore.Instance.GetUniqueID();
                }
            }
            catch (Exception)
            {
                container = null;
            }

            if (container == null)
            {
                check(false, "bus: could not create the " + BusTestContainerIdentifier + " container");
                return null;
            }

            cleanup.Add(container);

            check(container.contentWindow != null &&
                container.IsTag(ContainerHelper.CONTAINER_TAG),
                "bus: test container is not a content-window container");
            check(GeneralHelper.IsItemOwned(container), "bus: test container is not owned");
            check(container.uniqueId != 0, "bus: test container has no uniqueId");

            List<GameGridInventory> found = null;
            try
            {
                found = GraphUtils.FindChildrenType<GameGridInventory>(container);
            }
            catch (Exception)
            {
                found = null;
            }

            if (found == null || found.Count == 0 || found[0] == null)
            {
                check(false, "bus: test container has no content grid");
                return null;
            }

            grid = found[0];
            return container;
        }

        /// <summary>
        /// Names every engine rule that can refuse an insert into the fixture grid, so a fixture
        /// failure is diagnosable from the test output alone. Never throws.
        /// </summary>
        private static string DescribeGridRefusal(GameInventory grid, GameItem item)
        {
            if (grid == null)
            {
                return "grid=null";
            }

            if (item == null)
            {
                return "item=null";
            }

            string reason = "insertLocked=" + SafeBool(() => grid.IsInsertLocked());
            reason += ", canAccept=" + SafeBool(() => GraphUtils.CanAccept(grid, item));
            reason += ", mayPlayerInsert=" + SafeBool(() => GeneralHelper.MayPlayerInsertInto(grid));
            reason += ", ownership=" + SafeBool(() => GeneralHelper.MayOwnershipAcceptItem(item, grid));
            reason += ", invPredicate=" + SafeFlag(() => grid.mayInventoryAddItemFunc);
            reason += ", itemPredicate=" + SafeFlag(() => item.mayInventoryAddItemFunc);
            reason += ", itemOwned=" + SafeBool(() => GeneralHelper.IsItemOwned(item));
            reason += ", maxRemove=" + SafeInt(() => item.MaxNumRemove());
            reason += ", stack=" + SafeInt(() => item.unitCount);
            try
            {
                reason += ", shape=" + item.modifiedShape.width.ToString() + "x" +
                    item.modifiedShape.height.ToString();
            }
            catch (Exception)
            {
                reason += ", shape=?";
            }

            return reason;
        }

        private static string SafeBool(Func<bool> read)
        {
            try
            {
                return read() ? "yes" : "no";
            }
            catch (Exception)
            {
                return "?";
            }
        }

        private static string SafeInt(Func<int> read)
        {
            try
            {
                return read().ToString(CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                return "?";
            }
        }

        private static string SafeFlag(Func<object> read)
        {
            try
            {
                return read() == null ? "none" : "set";
            }
            catch (Exception)
            {
                return "?";
            }
        }

        private static bool ConfigureBus(GameItem bus, string target, string mode, string filterMode,
            List<string> filters, int priority)
        {
            if (bus == null)
            {
                return false;
            }

            BusConfig config = new BusConfig
            {
                target = target,
                mode = mode,
                filterMode = filterMode,
                filters = filters != null ? new List<string>(filters) : new List<string>(),
                priority = priority,
            };
            config.Normalize();
            return StorageBus.WriteConfig(bus, config);
        }

        private static GameItem CreateBusTestDrive(List<GameItem> cleanup, StorageBusTestResult result)
        {
            return CreateBusTestDrive(cleanup, (ok, message) => Check(result, ok, message));
        }

        private static GameItem CreateBusTestDrive(List<GameItem> cleanup,
            ImportExportTestResult result)
        {
            return CreateBusTestDrive(cleanup, (ok, message) => Check(result, ok, message));
        }

        private static GameItem CreateBusTestDrive(List<GameItem> cleanup, Action<bool, string> check)
        {
            GameItem drive = CreateTracked(Ae2.DRIVE, 1, cleanup);
            if (drive == null)
            {
                check(false, "bus: could not create " + Ae2.DRIVE);
                return null;
            }

            Drive.WritePriority(drive, 0);
            if (!Drive.TryGetCellSlots(drive, out List<CellSlotInventory> slots) ||
                slots == null || slots.Count != Drive.CellSlotCount)
            {
                check(false, "bus: drive content window has no cell slots");
                return null;
            }

            GameItem cell = CreateTracked(Ae2.CELL_ITEM_1K, 1, cleanup);
            if (cell == null)
            {
                check(false, "bus: could not create " + Ae2.CELL_ITEM_1K);
                return null;
            }

            bool installed = Drive.TryInstallCell(drive, cell);
            check(installed, "bus: could not install the drive cell");
            return installed ? drive : null;
        }

        private static int CountGridUnits(GameInventory grid, string identifier)
        {
            if (grid == null || string.IsNullOrEmpty(identifier))
            {
                return 0;
            }

            int total = 0;
            try
            {
                List<GameItem> children = grid.childItems;
                if (children == null)
                {
                    return 0;
                }

                foreach (GameItem child in children)
                {
                    if (child != null && string.Equals(child.identifier, identifier, StringComparison.Ordinal))
                    {
                        total += child.unitCount;
                    }
                }
            }
            catch (Exception)
            {
                // Destroyed item; report what was counted so far.
            }

            return total;
        }

        private static GameItem FindGridItem(GameInventory grid, string identifier)
        {
            if (grid == null || string.IsNullOrEmpty(identifier))
            {
                return null;
            }

            try
            {
                List<GameItem> children = grid.childItems;
                if (children == null)
                {
                    return null;
                }

                foreach (GameItem child in children)
                {
                    if (child != null &&
                        string.Equals(child.identifier, identifier, StringComparison.Ordinal))
                    {
                        return child;
                    }
                }
            }
            catch (Exception)
            {
                // Destroyed inventory/item; treat as absent.
            }

            return null;
        }

        /// <summary>Total units of <paramref name="identifier"/> across every inventory of a machine.</summary>
        private static int CountMachineUnits(GameItem machine, string identifier)
        {
            if (machine == null || string.IsNullOrEmpty(identifier))
            {
                return 0;
            }

            int total = 0;
            try
            {
                List<GameInventory> inventories = GraphUtils.FindChildrenType<GameInventory>(machine);
                if (inventories == null)
                {
                    return 0;
                }

                foreach (GameInventory inventory in inventories)
                {
                    try
                    {
                        List<GameItem> children = inventory?.childItems;
                        if (children == null)
                        {
                            continue;
                        }

                        foreach (GameItem child in children)
                        {
                            if (child != null && child.unitCount > 0 &&
                                string.Equals(child.identifier, identifier, StringComparison.Ordinal))
                            {
                                total += child.unitCount;
                            }
                        }
                    }
                    catch (Exception)
                    {
                        // Destroyed inventory; keep what was counted.
                    }
                }
            }
            catch (Exception)
            {
                // Destroyed machine; report what was counted so far.
            }

            return total;
        }

        private static int VariantCount(IReadOnlyList<ItemVariantView> variants, string identifier)
        {
            if (variants == null || string.IsNullOrEmpty(identifier))
            {
                return 0;
            }

            int total = 0;
            foreach (ItemVariantView variant in variants)
            {
                if (variant != null && string.Equals(variant.Id, identifier, StringComparison.Ordinal))
                {
                    total += variant.Count;
                }
            }

            return total;
        }

        private static StorageBusView FindBusView(NetworkStorage network, int priority)
        {
            if (network == null)
            {
                return null;
            }

            foreach (StorageBusView bus in network.StorageBuses)
            {
                if (bus != null && bus.Priority == priority)
                {
                    return bus;
                }
            }

            return null;
        }

        private static StorageBusTestResult FinishStorageBusTest(StorageBusTestResult result, ModLog log)
        {
            result.MismatchCount = result.Mismatches.Count;
            result.Passed = result.Checks > 0 && result.MismatchCount == 0;
            if (result.Passed)
            {
                log?.Log("Storage bus PASS (checks=" + result.Checks.ToString() + ")");
            }
            else
            {
                log?.Error("Storage bus FAIL (" + result.MismatchCount.ToString() + " mismatch(es))");
                foreach (string mismatch in result.Mismatches)
                {
                    log?.Error("  " + mismatch);
                }
            }

            return result;
        }

        // ================================================================ import/export test
        //
        // Runs from the F9 "Test Import/Export" button. Correction B: the item activation callback is
        // the bus action, so the test calls the same handler that callback reaches
        // (BusLogic.RunImportBus / RunExportBus); the native Configure menu action is verified separately.
        // The automatic-insertion sink is exercised through the real GraphUtils.TryAcceptAll path,
        // which invokes GameInventory.onSlotAddItemEndFunc .
        //
        // Everything is created locally and destroyed in finally; Current's explicit source is reset
        // so a finished test never leaves the player's terminal looking at destroyed fixtures.

        public static ImportExportTestResult RunImportExportTest(ModLog log)
        {
            ImportExportTestResult result = new ImportExportTestResult();
            List<GameItem> cleanup = new List<GameItem>();
            List<GameGridInventory> grids = new List<GameGridInventory>();
            bool previousForceDrag = ImportBusInterceptor.TestForceManualDrag;
            try
            {
                if (PlayerStore.Instance == null || SaveManager.IsDecoding)
                {
                    log?.Warning("Import/export test skipped: no loaded save or save decoding is active");
                    return result;
                }

                result.Ran = true;
                if (log != null)
                {
                    CellStore.Log = log;
                }

                // (0) Pure rules. The sink must redirect only ordinary automatic insertions, and the
                // nightly gate must close while decoding, without a store, or outside sleep.
                Check(result, ImportBusInterceptor.ShouldIntercept(false, false, false, true, false),
                    "sink: an ordinary automatic insertion must be intercepted");
                Check(result, !ImportBusInterceptor.ShouldIntercept(true, false, false, true, false),
                    "sink: a player drag must stay in the container");
                Check(result, !ImportBusInterceptor.ShouldIntercept(false, true, false, true, false),
                    "sink: a pinned item must stay in the container");
                Check(result, !ImportBusInterceptor.ShouldIntercept(false, false, true, true, false),
                    "sink: a debris pile must stay in the container");
                Check(result, !ImportBusInterceptor.ShouldIntercept(false, false, false, false, false),
                    "sink: an unowned item must stay in the container");
                Check(result, !ImportBusInterceptor.ShouldIntercept(false, false, false, true, true),
                    "sink: an AE2 part must stay in the container");

                Check(result, !NightlyTick.GateAllows(true, true, true),
                    "night: the tick must not run while SaveManager.IsDecoding");
                Check(result, !NightlyTick.GateAllows(false, false, true),
                    "night: the tick must not run without a loaded store");
                Check(result, !NightlyTick.GateAllows(false, true, false),
                    "night: the tick must not run outside the sleep sequence");
                Check(result, NightlyTick.GateAllows(false, true, true),
                    "night: the tick must run during sleep with a loaded save");

                // (1) Fixtures: two synthetic containers, two drives with 1k cells, and one bus each.
                GameItem importContainer = CreateBusTestContainer(cleanup, result,
                    out GameGridInventory importGrid);
                GameItem exportContainer = CreateBusTestContainer(cleanup, result,
                    out GameGridInventory exportGrid);
                GameItem importDrive = CreateBusTestDrive(cleanup, result);
                GameItem exportDrive = CreateBusTestDrive(cleanup, result);
                if (importContainer == null || importGrid == null || exportContainer == null ||
                    exportGrid == null || importDrive == null || exportDrive == null)
                {
                    return FinishImportExportTest(result, log);
                }

                grids.Add(importGrid);
                grids.Add(exportGrid);

                string importTarget = TargetResolver.ItemTarget(importContainer.uniqueId);
                string exportTarget = TargetResolver.ItemTarget(exportContainer.uniqueId);
                GameItem importBus = CreateImportExportBus(Ae2.IMPORT_BUS, importTarget,
                    Ae2.BUS_FILTER_ALL, null, 64, cleanup, result);
                GameItem exportBus = CreateImportExportBus(Ae2.EXPORT_BUS, exportTarget,
                    Ae2.BUS_FILTER_ALLOW, new List<string> { "metal_ingot" }, 8, cleanup, result);
                GameItem storageBus = CreateImportExportBus(Ae2.STORAGE_BUS, importTarget,
                    Ae2.BUS_FILTER_ALL, null, 8, cleanup, result);
                if (importBus == null || exportBus == null || storageBus == null)
                {
                    return FinishImportExportTest(result, log);
                }

                // Activation wiring and the separate native Configure menu action.
                Check(result, importBus.onActivateSlotItemFunc != null &&
                    importBus.canActivateSlotItemFunc != null &&
                    importBus.mayActivateSlotItemFunc != null,
                    "activation: the import bus has no menu activation callbacks");
                Check(result, exportBus.onActivateSlotItemFunc != null &&
                    exportBus.canActivateSlotItemFunc != null &&
                    exportBus.mayActivateSlotItemFunc != null,
                    "activation: the export bus has no menu activation callbacks");
                Check(result, HasConfigureAction(importBus),
                    "config: the import bus has no native Configure menu action");
                Check(result, HasConfigureAction(exportBus),
                    "config: the export bus has no native Configure menu action");
                Check(result, HasConfigureAction(storageBus),
                    "config: the storage bus has no native Configure menu action");

                List<GameItem> sinkCandidates = new List<GameItem>
                {
                    importContainer, importBus, importDrive,
                };
                List<GameItem> exportResolve = new List<GameItem>
                {
                    exportContainer, exportBus, exportDrive,
                };

                // (2) Automatic insertion (no drag, not pinned) is redirected into AE by the real
                // insert hook. The imported stack is destroyed; the container stays empty.
                ImportBusInterceptor.Reset();
                ImportBusInterceptor.RebuildBindings(sinkCandidates);
                NetworkStorage.Current.RebuildFrom(sinkCandidates);

                GameItem automatic = CreateTracked("scrap_metal", 4, cleanup);
                Check(result, automatic != null, "sink: could not create the automatic-insertion item");
                if (automatic != null)
                {
                    Check(result, CanAccept(importGrid, automatic),
                        "sink: fixture grid cannot accept scrap_metal (" +
                        DescribeGridRefusal(importGrid, automatic) + ")");
                    Check(result, TryAcceptAllSafe(importGrid, automatic),
                        "sink: automatic insertion did not complete");
                    Check(result, CountGridUnits(importGrid, "scrap_metal") == 0,
                        "sink: the automatic insertion stayed in the container");
                    Check(result, VariantCount(NetworkStorage.Current.ItemVariants(), "scrap_metal") == 4,
                        "sink: the automatic insertion did not reach the AE network");
                }

                // (3) A pinned item is never pulled out.
                GameItem pinned = CreateTracked("scrap_metal", 2, cleanup);
                Check(result, pinned != null, "sink: could not create the pinned item");
                if (pinned != null)
                {
                    pinned.EnableTag(ItemPinHelper.PINNED_TAG);
                    Check(result, TryAcceptAllSafe(importGrid, pinned),
                        "sink: could not place the pinned item");
                    Check(result, CountGridUnits(importGrid, "scrap_metal") == 2,
                        "sink: the pinned item was pulled out of the container");
                    Check(result, VariantCount(NetworkStorage.Current.ItemVariants(), "scrap_metal") == 4,
                        "sink: the pinned item changed the AE network");
                    pinned.Destroy();
                }

                // (4) A simulated player drag is never pulled out.
                GameItem dragged = CreateTracked("scrap_metal", 2, cleanup);
                Check(result, dragged != null, "sink: could not create the dragged item");
                if (dragged != null)
                {
                    ImportBusInterceptor.TestForceManualDrag = true;
                    try
                    {
                        Check(result, TryAcceptAllSafe(importGrid, dragged),
                            "sink: could not place the simulated dragged item");
                    }
                    finally
                    {
                        ImportBusInterceptor.TestForceManualDrag = previousForceDrag;
                    }

                    Check(result, CountGridUnits(importGrid, "scrap_metal") == 2,
                        "sink: a player drag was pulled into the AE network");
                    Check(result, VariantCount(NetworkStorage.Current.ItemVariants(), "scrap_metal") == 4,
                        "sink: a player drag changed the AE network");
                    dragged.Destroy();
                }

                // (5) Activation (the onActivateSlotItemFunc handler) sweeps items that were already
                // in the container before the bus was configured or activated.
                ImportBusInterceptor.Reset(); // keep the pre-existing placement inert
                GameItem preExisting = CreateTracked("metal_ingot", 3, cleanup);
                Check(result, preExisting != null, "activation: could not create the pre-existing item");
                if (preExisting != null)
                {
                    Check(result, TryAcceptAllSafe(importGrid, preExisting),
                        "activation: could not pre-place metal_ingot");
                }

                Check(result, CountGridUnits(importGrid, "metal_ingot") == 3,
                    "activation: fixture did not start with 3 x metal_ingot");
                NetworkStorage importNetwork = new NetworkStorage();
                importNetwork.RebuildFrom(new List<GameItem> { importDrive, importBus });
                int activationMoved = BusLogic.RunImportBus(importNetwork, importBus, sinkCandidates, log);
                Check(result, activationMoved == 3,
                    "activation: import moved " + activationMoved.ToString() + " units, expected 3");
                Check(result, CountGridUnits(importGrid, "metal_ingot") == 0,
                    "activation: the import sweep left metal_ingot in the container");
                Check(result, VariantCount(importNetwork.ItemVariants(), "metal_ingot") == 3,
                    "activation: the import sweep did not reach the AE network");

                // (6) Budget: 10 units, budget 2 -> 2 units per activation, never the whole stack.
                ImportBusInterceptor.Reset();
                GameItem budgetStack = CreateTracked("metal_ingot", 10, cleanup);
                Check(result, budgetStack != null, "budget: could not create the 10-unit stack");
                if (budgetStack != null)
                {
                    Check(result, TryAcceptAllSafe(importGrid, budgetStack),
                        "budget: could not place the 10-unit stack");
                }

                Check(result, CountGridUnits(importGrid, "metal_ingot") == 10,
                    "budget: fixture did not start with 10 x metal_ingot");
                Check(result, WriteBusConfig(importBus, importTarget, Ae2.BUS_FILTER_ALL, null, 2),
                    "budget: could not write the budget-2 config");
                importNetwork.RebuildFrom(new List<GameItem> { importDrive, importBus });
                int beforeBudget = VariantCount(importNetwork.ItemVariants(), "metal_ingot");
                int firstCall = BusLogic.RunImportBus(importNetwork, importBus, sinkCandidates, log);
                Check(result, firstCall == 2,
                    "budget: first activation moved " + firstCall.ToString() + " units, expected 2");
                Check(result, CountGridUnits(importGrid, "metal_ingot") == 8,
                    "budget: first activation did not leave 8 units in the container");
                Check(result, VariantCount(importNetwork.ItemVariants(), "metal_ingot") == beforeBudget + 2,
                    "budget: first activation did not add 2 units to AE");
                int secondCall = BusLogic.RunImportBus(importNetwork, importBus, sinkCandidates, log);
                Check(result, secondCall == 2,
                    "budget: second activation moved " + secondCall.ToString() + " units, expected 2");
                Check(result, CountGridUnits(importGrid, "metal_ingot") == 6,
                    "budget: second activation did not leave 6 units in the container");
                Check(result, VariantCount(importNetwork.ItemVariants(), "metal_ingot") == beforeBudget + 4,
                    "budget: two activations did not add exactly 4 units to AE");

                // (7) Export activation pushes a filtered unit from AE into the target.
                GameItem metalSource = CreateTracked("metal_ingot", 10, cleanup);
                GameItem scrapSource = CreateTracked("scrap_metal", 3, cleanup);
                ItemSnapshot metalSnapshot = metalSource != null ? SnapshotCodec.Capture(metalSource) : null;
                ItemSnapshot scrapSnapshot = scrapSource != null ? SnapshotCodec.Capture(scrapSource) : null;
                Check(result, metalSnapshot != null && scrapSnapshot != null,
                    "export: could not capture the fixture snapshots");
                if (metalSnapshot != null && scrapSnapshot != null)
                {
                    NetworkStorage exportNetwork = new NetworkStorage();
                    exportNetwork.RebuildFrom(new List<GameItem> { exportDrive, exportBus });
                    Check(result, exportNetwork.TryInsertItem(metalSnapshot, 1, out int exportAdded) &&
                        exportAdded == 1, "export: could not seed 1 x metal_ingot into AE");
                    int exportMoved = BusLogic.RunExportBus(exportNetwork, exportBus, exportResolve,
                        log, out int exportReturned);
                    Check(result, exportMoved == 1,
                        "export: activation moved " + exportMoved.ToString() + " units, expected 1");
                    Check(result, exportReturned == 0,
                        "export: activation returned " + exportReturned.ToString() + " units, expected 0");
                    Check(result, CountGridUnits(exportGrid, "metal_ingot") == 1,
                        "export: the target did not receive metal_ingot");
                    Check(result, VariantCount(exportNetwork.ItemVariants(), "metal_ingot") == 0,
                        "export: AE still reports the exported metal_ingot");

                    // (8) An empty filter exports nothing.
                    Check(result, WriteBusConfig(exportBus, exportTarget, Ae2.BUS_FILTER_ALLOW,
                        new List<string>(), 8), "export: could not write the empty-filter config");
                    Check(result, exportNetwork.TryInsertItem(scrapSnapshot, 3, out int scrapAdded) &&
                        scrapAdded == 3, "export: could not seed 3 x scrap_metal into AE");
                    int emptyMoved = BusLogic.RunExportBus(exportNetwork, exportBus, exportResolve,
                        log, out int emptyReturned);
                    Check(result, emptyMoved == 0,
                        "export: an empty filter exported " + emptyMoved.ToString() + " units");
                    Check(result, emptyReturned == 0,
                        "export: an empty filter returned " + emptyReturned.ToString() + " units");
                    Check(result, CountGridUnits(exportGrid, "scrap_metal") == 0,
                        "export: an empty filter wrote scrap_metal to the target");
                    Check(result, VariantCount(exportNetwork.ItemVariants(), "scrap_metal") == 3,
                        "export: an empty filter changed the AE contents");

                    // (9) A refused target returns every extracted unit to AE (no loss/duplication).
                    // Budget 8 with one filter means the per-filter allowance is 8, but the network
                    // only holds 3 scrap at this point, so the deterministic extracted amount is 3.
                    Check(result, WriteBusConfig(exportBus, exportTarget, Ae2.BUS_FILTER_ALLOW,
                        new List<string> { "scrap_metal" }, 8),
                        "remainder: could not write the scrap_metal export config");
                    int extractedForRefusal = VariantCount(exportNetwork.ItemVariants(), "scrap_metal");
                    Check(result, extractedForRefusal == 3,
                        "remainder: fixture had " + extractedForRefusal.ToString() +
                        " x scrap_metal, expected 3");
                    exportGrid.overrideLockInsert = true;
                    Check(result, exportGrid.IsInsertLocked(),
                        "remainder: fixture target is not insert-locked");
                    try
                    {
                        int refusedMoved = BusLogic.RunExportBus(exportNetwork, exportBus,
                            exportResolve, log, out int refusedReturned);
                        Check(result, refusedMoved == 0,
                            "remainder: an insert-locked target accepted " +
                            refusedMoved.ToString() + " units");
                        Check(result, refusedMoved + refusedReturned == extractedForRefusal,
                            "remainder: placed " + refusedMoved.ToString() + " + returned " +
                            refusedReturned.ToString() + " != extracted " +
                            extractedForRefusal.ToString() + " units");
                        Check(result, refusedReturned == extractedForRefusal,
                            "remainder: returned " + refusedReturned.ToString() + " units, expected " +
                            extractedForRefusal.ToString() + " (nothing could be placed)");
                        Check(result, CountGridUnits(exportGrid, "scrap_metal") == 0,
                            "remainder: an insert-locked target received scrap_metal");
                        Check(result, VariantCount(exportNetwork.ItemVariants(), "scrap_metal") ==
                            extractedForRefusal,
                            "remainder: the unplaced units were lost from AE");
                    }
                    finally
                    {
                        exportGrid.overrideLockInsert = false;
                    }

                    Check(result, !exportGrid.IsInsertLocked(),
                        "remainder: the fixture target stayed insert-locked");
                }

                // (10) A remove-locked source container is never drained by an import activation or
                // by the event sink path. GameInventory.IsRemoveLocked (196401) is inventory-level;
                // GameItem.MayRemove alone does not see it.
                //
                // NOTE: lockedNetwork is built from importDrive/importBus, and importDrive's cell
                // already holds the units moved into it by tests (5) and (6). The correct assertion
                // is therefore "AE is unchanged", not "AE has zero metal_ingot".
                ImportBusInterceptor.Reset();
                int beforeRemoveLocked = CountGridUnits(importGrid, "metal_ingot");
                importGrid.overrideLockRemove = true;
                Check(result, importGrid.IsRemoveLocked(),
                    "safety: fixture container is not remove-locked");
                try
                {
                    NetworkStorage lockedNetwork = new NetworkStorage();
                    lockedNetwork.RebuildFrom(new List<GameItem> { importDrive, importBus });
                    int aeBeforeSweep = VariantCount(lockedNetwork.ItemVariants(), "metal_ingot");

                    GameItem lockedSource = FindGridItem(importGrid, "metal_ingot");
                    bool parentIsGrid = lockedSource != null &&
                        ReferenceEquals(lockedSource.parentInventory, importGrid);
                    log?.Log("Remove-lock probe: grid#" + importGrid.GetHashCode().ToString() +
                        " overrideLockRemove=" + importGrid.overrideLockRemove.ToString() +
                        " isRemoveLocked=" + importGrid.IsRemoveLocked().ToString() +
                        " gridUnits=" + beforeRemoveLocked.ToString() +
                        " sourceUid=" + (lockedSource != null ? lockedSource.uniqueId : 0).ToString() +
                        " sourceUnits=" + (lockedSource != null ? lockedSource.unitCount : -1).ToString() +
                        " parentIsGrid=" + parentIsGrid.ToString() +
                        " aeBefore=" + aeBeforeSweep.ToString());

                    int lockedMoved = BusLogic.RunImportBus(lockedNetwork, importBus,
                        sinkCandidates, log);
                    int aeAfterSweep = VariantCount(lockedNetwork.ItemVariants(), "metal_ingot");
                    Check(result, lockedMoved == 0,
                        "safety: RunImportBus moved " + lockedMoved.ToString() +
                        " units out of a remove-locked container (lock=" +
                        importGrid.IsRemoveLocked().ToString() + ")");
                    Check(result, CountGridUnits(importGrid, "metal_ingot") == beforeRemoveLocked,
                        "safety: RunImportBus lost metal_ingot from the locked container");
                    Check(result, aeAfterSweep == aeBeforeSweep,
                        "safety: RunImportBus changed the AE network (before " +
                        aeBeforeSweep.ToString() + ", after " + aeAfterSweep.ToString() + ")");

                    // Exercise the same guard on the sink path used by onSlotAddItemEndFunc.
                    Check(result, lockedSource != null,
                        "safety: could not find a source item in the locked container");
                    Check(result, parentIsGrid,
                        "safety: the source item's parent inventory is not the locked grid");
                    int aeBeforeSink = aeAfterSweep;
                    int sinkMoved = BusLogic.RouteItemToNetwork(lockedSource, lockedNetwork, 8, log);
                    int aeAfterSink = VariantCount(lockedNetwork.ItemVariants(), "metal_ingot");
                    Check(result, sinkMoved == 0,
                        "safety: RouteItemToNetwork moved " + sinkMoved.ToString() +
                        " units out of a remove-locked container (parentIsGrid=" +
                        parentIsGrid.ToString() + ")");
                    Check(result, CountGridUnits(importGrid, "metal_ingot") == beforeRemoveLocked,
                        "safety: RouteItemToNetwork removed metal_ingot from a locked container");
                    Check(result, aeAfterSink == aeBeforeSink,
                        "safety: RouteItemToNetwork changed the AE network (before " +
                        aeBeforeSink.ToString() + ", after " + aeAfterSink.ToString() + ")");

                    // Interceptor path: bind the import bus to the locked grid, then insert a new
                    // stack. The slot-add callback must see parentInventory.IsRemoveLocked, leave
                    // the stack in the container, and never touch AE.
                    ImportBusInterceptor.RebuildBindings(sinkCandidates);
                    Check(result,
                        ImportBusInterceptor.HasBinding(
                            importContainer != null ? importContainer.uniqueId : 0),
                        "safety: the interceptor was not armed on the locked container");
                    GameItem lockedIncoming = CreateTracked("scrap_metal", 2, cleanup);
                    int aeBeforeIntercept = VariantCount(lockedNetwork.ItemVariants(), "scrap_metal");
                    bool incomingAccepted = TryAcceptAllSafe(importGrid, lockedIncoming);
                    int aeAfterIntercept = VariantCount(lockedNetwork.ItemVariants(), "scrap_metal");
                    Check(result, incomingAccepted && CountGridUnits(importGrid, "scrap_metal") == 2,
                        "safety: the locked-container interceptor fixture was not inserted");
                    Check(result, aeAfterIntercept == aeBeforeIntercept,
                        "safety: the interceptor moved a freshly inserted stack out of a " +
                        "remove-locked container (before " + aeBeforeIntercept.ToString() +
                        ", after " + aeAfterIntercept.ToString() + ")");
                }
                finally
                {
                    importGrid.overrideLockRemove = false;
                }

                Check(result, !importGrid.IsRemoveLocked(),
                    "safety: the fixture container stayed remove-locked");

                return FinishImportExportTest(result, log);
            }
            catch (Exception ex)
            {
                result.Passed = false;
                result.Mismatches.Add("threw " + ex.GetType().Name + ": " + ex.Message);
                result.MismatchCount = result.Mismatches.Count;
                log?.Error("Import/export FAIL: " + ex.GetType().Name + ": " + ex.Message);
                return result;
            }
            finally
            {
                ImportBusInterceptor.TestForceManualDrag = previousForceDrag;
                ImportBusInterceptor.Reset();

                // Destroy every item still inside the fixture grids first, then the tracked fixtures.
                foreach (GameGridInventory grid in grids)
                {
                    try
                    {
                        List<GameItem> children = grid.childItems;
                        if (children == null)
                        {
                            continue;
                        }

                        foreach (GameItem child in children)
                        {
                            try
                            {
                                child?.Destroy();
                            }
                            catch (Exception)
                            {
                                // Cleanup must never mask the test result.
                            }
                        }
                    }
                    catch (Exception)
                    {
                        // Grid already torn down.
                    }
                }

                foreach (GameItem item in cleanup)
                {
                    try
                    {
                        item?.Destroy();
                    }
                    catch (Exception)
                    {
                        // Cleanup must never mask the test result.
                    }
                }

                // The sink uses the shared Current instance, whose explicit source now contains only
                // destroyed fixtures. Restore the normal shop scan so the terminal is usable again.
                try
                {
                    NetworkStorage.Current.ResetSource();
                    NetworkStorage.ForceRebuild();
                }
                catch (Exception)
                {
                    // Never mask the test result.
                }
            }
        }

        private static bool CanAccept(GameInventory grid, GameItem item)
        {
            try
            {
                return GraphUtils.CanAccept(grid, item);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool TryAcceptAllSafe(GameGridInventory grid, GameItem item)
        {
            try
            {
                return GraphUtils.TryAcceptAll(grid, item) == 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool HasConfigureAction(GameItem bus)
        {
            if (bus == null)
            {
                return false;
            }

            // Native Configure menu path: MayConfigureSlotItem (199682) requires CONFIGURE_TAG and
            // an onConfigureSlotItemFunc; ConfigureSlotItem (199704) invokes it. No contentWindow
            // is involved, so this entry cannot be hidden behind the ME terminal.
            return bus.IsTag(GeneralHelper.CONFIGURE_TAG) &&
                bus.onConfigureSlotItemFunc != null;
        }

        private static GameItem CreateImportExportBus(string identifier, string target,
            string filterMode, List<string> filters, int budget, List<GameItem> cleanup,
            ImportExportTestResult result)
        {
            GameItem bus = CreateTracked(identifier, 1, cleanup);
            if (bus == null)
            {
                Check(result, false, "bus: could not create " + identifier);
                return null;
            }

            if (!WriteBusConfig(bus, target, filterMode, filters, budget))
            {
                Check(result, false, "bus: could not write AE2_BUS_CONFIG for " + identifier);
                return null;
            }

            return bus;
        }

        private static bool WriteBusConfig(GameItem bus, string target, string filterMode,
            List<string> filters, int budget)
        {
            if (bus == null)
            {
                return false;
            }

            BusConfig config = new BusConfig
            {
                target = target,
                mode = Ae2.BUS_MODE_READ_WRITE,
                filterMode = filterMode,
                filters = filters != null ? new List<string>(filters) : new List<string>(),
                budget = budget,
            };
            config.Normalize();
            return StorageBus.WriteConfig(bus, config);
        }

        private static ImportExportTestResult FinishImportExportTest(ImportExportTestResult result,
            ModLog log)
        {
            result.MismatchCount = result.Mismatches.Count;
            result.Passed = result.Checks > 0 && result.MismatchCount == 0;
            if (result.Passed)
            {
                log?.Log("Import/export PASS (checks=" + result.Checks.ToString() + ")");
            }
            else
            {
                log?.Error("Import/export FAIL (" + result.MismatchCount.ToString() + " mismatch(es))");
                foreach (string mismatch in result.Mismatches)
                {
                    log?.Error("  " + mismatch);
                }
            }

            return result;
        }

        // ================================================================ fluid terminal test
        //
        // Runs from the F9 "Test Fluid Terminal" button. Locally creates a drive + 1k fluid cell and a
        // bottled_water container (capacity 750,000 µL), then exercises NetworkStorage fluid insertion,
        // FluidTransfer container extraction/store, the container free-capacity limit, and the 5-liquid
        // per-cell cap. Everything is destroyed in finally; nothing is inserted into the shop.

        public static FluidTerminalTestResult RunFluidTerminalTest(ModLog log)
        {
            FluidTerminalTestResult result = new FluidTerminalTestResult();
            List<GameItem> cleanup = new List<GameItem>();
            try
            {
                if (PlayerStore.Instance == null || SaveManager.IsDecoding)
                {
                    log?.Warning("Fluid terminal test skipped: no loaded save or save decoding is active");
                    return result;
                }

                result.Ran = true;
                if (log != null)
                {
                    CellStore.Log = log;
                }

                GameItem drive = CreateTracked(Ae2.DRIVE, 1, cleanup);
                Check(result, drive != null, "fluid: could not create the drive");
                if (drive == null)
                {
                    return FinishFluidTerminalTest(result, log);
                }

                Drive.WritePriority(drive, 0);
                Check(result, Drive.IsValid(drive), "fluid: drive content window has no cell slots");

                GameItem cell = CreateTracked(Ae2.CELL_FLUID_1K, 1, cleanup);
                Check(result, cell != null, "fluid: could not create the 1k fluid cell");
                if (cell == null)
                {
                    return FinishFluidTerminalTest(result, log);
                }

                bool installed = Drive.TryInstallCell(drive, cell);
                Check(result, installed, "fluid: could not install the 1k fluid cell");

                NetworkStorage network = new NetworkStorage();
                network.RebuildFrom(new List<GameItem> { drive });

                // 1. 1000 µL water enters the network; FluidVariants shows one variant.
                bool inserted = network.TryInsertFluid(Liquid.LIQUID_WATER, 1000L, out long added);
                Check(result, inserted && added == 1000L, "fluid: network insert of 1000 µL failed");
                IReadOnlyList<FluidVariantView> variants = network.FluidVariants();
                Check(result, variants.Count == 1 && variants[0].AmountUL == 1000L &&
                    string.Equals(variants[0].LiquidId, Liquid.LIQUID_WATER, StringComparison.Ordinal),
                    "fluid: FluidVariants did not show 1 variant / 1000 µL");

                // 2. Extract 400 µL into a fresh bottled_water container.
                GameItem container = CreateTracked("bottled_water", 1, cleanup);
                Check(result, container != null &&
                    container.IsTag(WaterHelper.LIQUID_CONTAINER_TAG),
                    "fluid: could not create a liquid container");
                if (container == null)
                {
                    return FinishFluidTerminalTest(result, log);
                }

                int initial = WaterHelper.GetCurrentCapacityUL(container);
                if (initial > 0)
                {
                    WaterHelper.Remove(container, initial); // 70043: empty the test container only
                }

                Check(result, WaterHelper.GetTotalCapacity(container) >= 1000,
                    "fluid: test container capacity is too small");

                bool extracted = FluidTransfer.ExtractToContainer(container, Liquid.LIQUID_WATER,
                    400L, network, out long moved, out _);
                Check(result, extracted && moved == 400L, "fluid: extract 400 µL failed");
                Check(result, WaterHelper.GetCurrentCapacityUL(container) == 400,
                    "fluid: container composition != 400 µL");
                int waterIndex = LiquidIndex(Liquid.LIQUID_WATER);
                int[] containerParts = WaterHelper.GetLiquidParts(container);
                Check(result, waterIndex >= 0 && waterIndex < containerParts.Length &&
                    containerParts[waterIndex] == 400,
                    "fluid: container water part != 400 µL");
                Check(result, network.FluidUsedUL == 600L,
                    "fluid: network != 600 µL after extraction");

                // 3. Container free-capacity limit: fill it to capacity-100, request 5000 µL; only 100
                // can fit and the rest stays in the network.
                int free = WaterHelper.GetFreeCapacity(container);
                if (free > 100)
                {
                    WaterHelper.AddLiquid(container, Liquid.LIQUID_WATER, free - 100);
                }

                Check(result, WaterHelper.GetFreeCapacity(container) == 100,
                    "fluid: container was not filled to 100 µL free");
                long beforeNetwork = network.FluidUsedUL;
                bool limited = FluidTransfer.ExtractToContainer(container, Liquid.LIQUID_WATER,
                    5000L, network, out long limitedMoved, out _);
                Check(result, limited && limitedMoved == 100L,
                    "fluid: container free-capacity limit did not move exactly 100 µL");
                Check(result, network.FluidUsedUL == beforeNetwork - 100L,
                    "fluid: network total did not drop by the container-limited amount");
                Check(result, WaterHelper.GetFreeCapacity(container) == 0,
                    "fluid: container should be full after the limited transfer");

                // 4. Store the full container: it becomes empty and the network increases exactly.
                long beforeStore = network.FluidUsedUL;
                int containerVolume = WaterHelper.GetCurrentCapacityUL(container);
                bool stored = FluidTransfer.StoreFromContainer(container, network,
                    out long storedAmount, out _);
                Check(result, stored && storedAmount == containerVolume,
                    "fluid: store-from-container amount mismatch");
                Check(result, WaterHelper.GetCurrentCapacityUL(container) == 0,
                    "fluid: container should be empty after storing");
                Check(result, network.FluidUsedUL == beforeStore + storedAmount,
                    "fluid: network did not increase by the stored amount");

                // 5. Five distinct liquids are accepted; the sixth is rejected.
                List<string> ids = FirstLiquidIds(CellTiers.MaxFluidTypes + 20);
                foreach (string id in ids)
                {
                    if (network.FluidTypeCount >= CellTiers.MaxFluidTypes)
                    {
                        break;
                    }

                    network.TryInsertFluid(id, 1000L, out _);
                }

                Check(result, network.FluidTypeCount == CellTiers.MaxFluidTypes,
                    "fluid: expected 5 distinct liquids before the cap test");

                HashSet<string> present = new HashSet<string>(StringComparer.Ordinal);
                foreach (FluidVariantView variant in network.FluidVariants())
                {
                    present.Add(variant.LiquidId);
                }

                string sixth = null;
                foreach (string id in ids)
                {
                    if (!present.Contains(id))
                    {
                        sixth = id;
                        break;
                    }
                }

                if (sixth == null)
                {
                    Check(result, false, "fluid: no sixth liquid available for the cap test");
                }
                else
                {
                    bool sixthStored = network.TryInsertFluid(sixth, 1000L, out long sixthAmount);
                    Check(result, !sixthStored || sixthAmount == 0L,
                        "fluid: the 6th distinct liquid was accepted");
                    Check(result, network.FluidTypeCount == CellTiers.MaxFluidTypes,
                        "fluid: fluid type count changed after the rejected 6th liquid");
                }

                // 6. Backpack container selection used by the empty-hand click routes (there is no
                // non-drag held-item state for CustomUI cells, so clicks pick from the backpack).
                // Paired containers prove both order-independent predicates.
                GameItem freeContainer = CreateTracked("bottled_water", 1, cleanup);
                GameItem fullContainer = CreateTracked("bottled_water", 1, cleanup);
                Check(result, freeContainer != null && fullContainer != null,
                    "fluid: could not create the container-selection pair");
                if (freeContainer != null && fullContainer != null)
                {
                    int freeInitial = WaterHelper.GetCurrentCapacityUL(freeContainer);
                    if (freeInitial > 0)
                    {
                        WaterHelper.Remove(freeContainer, freeInitial);
                    }

                    int fullInitial = WaterHelper.GetCurrentCapacityUL(fullContainer);
                    if (fullInitial > 0)
                    {
                        WaterHelper.Remove(fullContainer, fullInitial);
                    }

                    int fullCapacity = WaterHelper.GetTotalCapacity(fullContainer);
                    if (fullCapacity > 0)
                    {
                        WaterHelper.AddLiquid(fullContainer, Liquid.LIQUID_WATER, fullCapacity);
                    }

                    Check(result, WaterHelper.GetFreeCapacity(fullContainer) == 0,
                        "fluid: selection container was not filled to capacity");

                    GameItem picked;
                    bool foundFree = FluidTransfer.TryFindContainerWithFreeCapacity(
                        new List<GameItem> { fullContainer, freeContainer }, out picked);
                    Check(result, foundFree && ReferenceEquals(picked, freeContainer),
                        "fluid: free-capacity selection did not choose the empty container");

                    bool foundFull = FluidTransfer.TryFindContainerWithFreeCapacity(
                        new List<GameItem> { fullContainer }, out picked);
                    Check(result, !foundFull && picked == null,
                        "fluid: free-capacity selection accepted the full container");

                    bool foundContent = FluidTransfer.TryFindContainerWithContent(
                        new List<GameItem> { freeContainer, fullContainer }, out picked);
                    Check(result, foundContent && ReferenceEquals(picked, fullContainer),
                        "fluid: content selection did not choose the filled container");

                    bool foundNoContent = FluidTransfer.TryFindContainerWithContent(
                        new List<GameItem> { freeContainer }, out picked);
                    Check(result, !foundNoContent && picked == null,
                        "fluid: content selection accepted the empty container");
                }

                return FinishFluidTerminalTest(result, log);
            }
            catch (Exception ex)
            {
                Check(result, false, "fluid: unexpected " + ex.GetType().Name + ": " + ex.Message);
                return FinishFluidTerminalTest(result, log);
            }
            finally
            {
                for (int i = cleanup.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        cleanup[i]?.Destroy(); // 202358: expels from the parent (if any), idempotent.
                    }
                    catch (Exception)
                    {
                        // Cleanup must never mask the test result.
                    }
                }
            }
        }

        private static FluidTerminalTestResult FinishFluidTerminalTest(
            FluidTerminalTestResult result, ModLog log)
        {
            result.MismatchCount = result.Mismatches.Count;
            result.Passed = result.Checks > 0 && result.MismatchCount == 0;
            if (result.Passed)
            {
                log?.Log("Fluid terminal PASS (checks=" + result.Checks.ToString() + ")");
            }
            else
            {
                log?.Error("Fluid terminal FAIL (" + result.MismatchCount.ToString() + " mismatch(es))");
                foreach (string mismatch in result.Mismatches)
                {
                    log?.Error("  " + mismatch);
                }
            }

            return result;
        }

        // ================================================================ disassembly test
        //
        // Runs from the F9 "Test Cell Disassembly" command button. Everything is created locally through
        // DirectoryMaster.Item and destroyed in a
        // finally block. The test cell is placed into a locally-created drive's cell grid so the
        // disassembly has a real parent inventory to fall back to (tool -> cell.parentInventory), and
        // the produced parts are asserted in that grid. Nothing is inserted into the shop.

        public static CellDisassemblyTestResult RunCellDisassemblyTest(ModLog log)
        {
            CellDisassemblyTestResult result = new CellDisassemblyTestResult();
            List<GameItem> cleanup = new List<GameItem>();
            try
            {
                if (PlayerStore.Instance == null || SaveManager.IsDecoding)
                {
                    log?.Warning("Cell disassembly test skipped: no loaded save or save decoding is active");
                    return result;
                }

                result.Ran = true;
                if (log != null)
                {
                    CellStore.Log = log;
                    CellDisassembly.Log = log;
                }

                RunEmptyItemCellDisassembly(result, cleanup);
                RunNonEmptyItemCellRefusal(result, cleanup);
                RunFluidCellDisassembly(result, cleanup);

                result.MismatchCount = result.Mismatches.Count;
                result.Passed = result.Checks > 0 && result.MismatchCount == 0;
                if (result.Passed)
                {
                    log?.Log("Cell disassembly PASS (checks=" + result.Checks.ToString() + ")");
                }
                else
                {
                    log?.Error("Cell disassembly FAIL (" + result.MismatchCount.ToString() + " mismatch(es))");
                    foreach (string mismatch in result.Mismatches)
                    {
                        log?.Error("  " + mismatch);
                    }
                }
            }
            catch (Exception ex)
            {
                result.Passed = false;
                result.Mismatches.Add("threw " + ex.GetType().Name + ": " + ex.Message);
                result.MismatchCount = result.Mismatches.Count;
                log?.Error("Cell disassembly FAIL: " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                // Destroy is idempotent (GameItemElement.Destroy checks `destroyed`, 202358); destroying
                // the drive first also destroys any parts/cells still inside its grid.
                foreach (GameItem item in cleanup)
                {
                    try
                    {
                        item?.Destroy();
                    }
                    catch (Exception)
                    {
                        // Cleanup must never mask the test result.
                    }
                }
            }

            return result;
        }

        private static void RunEmptyItemCellDisassembly(
            CellDisassemblyTestResult result,
            List<GameItem> cleanup)
        {
            if (!CreateDisassemblyFixture(Ae2.CELL_ITEM_1K, cleanup,
                    out GameGridInventory grid, out GameItem cell, out GameItem tool))
            {
                Check(result, false, "empty item cell: fixture could not be created");
                return;
            }

            // The drive fixture itself proves the cell was placed (cell.parentInventory == grid).
            bool ok = CellDisassembly.TryDisassemble(tool, cell,
                out GameItem housing, out GameItem component);
            if (housing != null)
            {
                cleanup.Add(housing);
            }

            if (component != null)
            {
                cleanup.Add(component);
            }

            Check(result, ok, "empty item cell: disassembly was refused");
            Check(result, housing != null && housing.identifier == Ae2.CELL_ITEM_HOUSING,
                "empty item cell: housing identifier != " + Ae2.CELL_ITEM_HOUSING);
            Check(result, component != null && component.identifier == Ae2.COMPONENT_1K,
                "empty item cell: component identifier != " + Ae2.COMPONENT_1K);
            Check(result, !GridContains(grid, cell) && cell.parentInventory == null,
                "empty item cell: the cell still exists after disassembly");
            Check(result, housing != null && housing.parentInventory == grid,
                "empty item cell: housing was not placed in the cell's inventory");
            Check(result, component != null && component.parentInventory == grid,
                "empty item cell: component was not placed in the cell's inventory");

            // Universal component: tier tag only, no kind tag (correction: components are shared).
            Check(result, component != null && !component.IsTag(Ae2.AE2_CELL_KIND),
                "empty item cell: component unexpectedly carries AE2_CELL_KIND");
            Check(result, ReadStateString(component, Ae2.AE2_CELL_TIER) == "1k",
                "empty item cell: component AE2_CELL_TIER != 1k");
            Check(result, ReadStateString(housing, Ae2.AE2_CELL_KIND) == CellStore.KIND_ITEM,
                "empty item cell: housing AE2_CELL_KIND != item");
        }

        private static void RunNonEmptyItemCellRefusal(
            CellDisassemblyTestResult result,
            List<GameItem> cleanup)
        {
            if (!CreateDisassemblyFixture(Ae2.CELL_ITEM_1K, cleanup,
                    out GameGridInventory grid, out GameItem cell, out GameItem tool))
            {
                Check(result, false, "occupied item cell: fixture could not be created");
                return;
            }

            GameItem source = TryCreate("scrap_metal");
            if (source == null)
            {
                Check(result, false, "occupied item cell: could not create scrap_metal");
                return;
            }

            cleanup.Add(source);
            source.SetAmount(1);
            bool stored = CellStore.TryAddItem(cell, CellTier.K1,
                SnapshotCodec.Capture(source), 1, out int added);
            Check(result, stored && added == 1, "occupied item cell: setup store failed");

            bool ok = CellDisassembly.TryDisassemble(tool, cell,
                out GameItem housing, out GameItem component);
            if (housing != null)
            {
                cleanup.Add(housing);
            }

            if (component != null)
            {
                cleanup.Add(component);
            }

            Check(result, !ok, "occupied item cell: disassembly was NOT refused");
            Check(result, housing == null && component == null,
                "occupied item cell: parts were created despite the refusal");
            Check(result, GridContains(grid, cell) && cell.parentInventory == grid,
                "occupied item cell: the cell was destroyed or removed");
            Check(result, CellStore.UsedUnits(CellStore.Read(cell)) == 1,
                "occupied item cell: stored contents changed");
        }

        private static void RunFluidCellDisassembly(
            CellDisassemblyTestResult result,
            List<GameItem> cleanup)
        {
            if (!CreateDisassemblyFixture(Ae2.CELL_FLUID_1K, cleanup,
                    out GameGridInventory grid, out GameItem cell, out GameItem tool))
            {
                Check(result, false, "fluid cell: fixture could not be created");
                return;
            }

            bool filled = CellStore.TryAddFluid(cell, CellTier.K1, Liquid.LIQUID_WATER, 1000L,
                out long added);
            Check(result, filled && added == 1000L, "fluid cell: setup fluid store failed");

            bool refused = CellDisassembly.TryDisassemble(tool, cell,
                out GameItem refusedHousing, out GameItem refusedComponent);
            if (refusedHousing != null)
            {
                cleanup.Add(refusedHousing);
            }

            if (refusedComponent != null)
            {
                cleanup.Add(refusedComponent);
            }

            Check(result, !refused, "fluid cell: disassembling a filled cell was NOT refused");
            Check(result, GridContains(grid, cell) && cell.parentInventory == grid,
                "fluid cell: the filled cell was destroyed or removed");
            Check(result, CellStore.UsedFluidUL(CellStore.Read(cell)) == 1000L,
                "fluid cell: stored fluid changed");

            // A second, empty fluid cell in the same grid must disassemble into fluid housing + the
            // SAME universal component as an item cell of that tier.
            GameItem empty = TryCreate(Ae2.CELL_FLUID_1K);
            if (empty == null)
            {
                Check(result, false, "fluid cell: could not create the empty cell");
                return;
            }

            cleanup.Add(empty);
            Check(result, GraphUtils.TryAcceptAll(grid, empty) == 0,
                "fluid cell: could not place the empty cell");

            bool ok = CellDisassembly.TryDisassemble(tool, empty,
                out GameItem housing, out GameItem component);
            if (housing != null)
            {
                cleanup.Add(housing);
            }

            if (component != null)
            {
                cleanup.Add(component);
            }

            Check(result, ok, "fluid cell: empty-cell disassembly was refused");
            Check(result, housing != null && housing.identifier == Ae2.CELL_FLUID_HOUSING,
                "fluid cell: housing identifier != " + Ae2.CELL_FLUID_HOUSING);
            Check(result, component != null && component.identifier == Ae2.COMPONENT_1K,
                "fluid cell: component identifier != " + Ae2.COMPONENT_1K);
            Check(result, !GridContains(grid, empty) && empty.parentInventory == null,
                "fluid cell: the empty cell still exists after disassembly");
            Check(result, ReadStateString(housing, Ae2.AE2_CELL_KIND) == CellStore.KIND_FLUID,
                "fluid cell: housing AE2_CELL_KIND != fluid");
            Check(result, ReadStateString(component, Ae2.AE2_CELL_TIER) == "1k",
                "fluid cell: component AE2_CELL_TIER != 1k");
        }

        /// <summary>
        /// Creates a throwaway general-purpose grid + cell + screwdriver. A plain GameGridInventory is
        /// used (not a drive's cell grid): a drive grid only accepts AE2_CELL_TAG items, so the housing
        /// and component produced by disassembly could never be placed there and the operation would be
        /// correctly refused. A generic grid mirrors the player's inventory, which accepts any item.
        /// </summary>
        private static bool CreateDisassemblyFixture(
            string cellIdentifier,
            List<GameItem> cleanup,
            out GameGridInventory grid,
            out GameItem cell,
            out GameItem tool)
        {
            grid = null;
            cell = null;
            tool = null;

            GameGridInventory generalGrid = new GameGridInventory(5, 5);
            grid = generalGrid;

            cell = TryCreate(cellIdentifier);
            if (cell == null)
            {
                return false;
            }

            cleanup.Add(cell);
            if (GraphUtils.TryAcceptAll(grid, cell) != 0)
            {
                return false;
            }

            tool = TryCreate(Ae2.GAME_SCREWDRIVER);
            if (tool == null)
            {
                return false;
            }

            cleanup.Add(tool);
            return true;
        }

        private static bool GridContains(GameGridInventory grid, GameItem item)
        {
            if (grid == null || item == null)
            {
                return false;
            }

            try
            {
                foreach (GameItem child in grid.childItems)
                {
                    if (ReferenceEquals(child, item))
                    {
                        return true;
                    }
                }
            }
            catch (Exception)
            {
                // A destroyed grid cannot contain anything.
            }

            return false;
        }

        /// <summary>Reads the authoritative `state` tag string without creating a tag .</summary>
        private static string ReadStateString(GameItem item, string tagName)
        {
            try
            {
                if (item?.state?.dict == null ||
                    !item.state.dict.TryGetValue(tagName, out TagState tag) || tag == null)
                {
                    return null;
                }

                return tag.GetString();
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void Check(CellDisassemblyTestResult result, bool condition, string message)
        {
            result.Checks++;
            if (!condition)
            {
                result.Mismatches.Add(message);
            }
        }

        private static void Check(CraftingCpuTestResult result, bool condition, string message)
        {
            result.Checks++;
            if (!condition)
            {
                result.Mismatches.Add(message);
            }
        }

        private static void Check(CraftingJobTestResult result, bool condition, string message)
        {
            result.Checks++;
            if (!condition)
            {
                result.Mismatches.Add(message);
            }
        }

        // ================================================================ crafting CPU test
        //
        // Runs from the F9 "Test Crafting CPU" command button. Every fixture is created locally through
        // DirectoryMaster.Item , placed into
        // throwaway GameGridInventory instances with explicit modifiedShape positions, and destroyed in
        // a finally block. Nothing is inserted into the shop and no real player item is touched.

        public static CraftingCpuTestResult RunCraftingCpuTest(ModLog log)
        {
            CraftingCpuTestResult result = new CraftingCpuTestResult();
            List<GameItem> cleanup = new List<GameItem>();
            try
            {
                if (PlayerStore.Instance == null || SaveManager.IsDecoding)
                {
                    log?.Warning("Crafting CPU test skipped: no loaded save or save decoding is active");
                    return result;
                }

                result.Ran = true;
                if (log != null)
                {
                    CraftingDisassembly.Log = log;
                    CraftingJobs.Log = log;
                }

                RunCraftingCpuGrouping(result, cleanup);
                RunCraftingCpuMath(result, cleanup);
                RunCraftingUnitSlotAndArt(result, cleanup);
                RunCraftingCpuDisassembly(result, cleanup);
                RunCraftingCpuLegacyIdentifiers(result);

                result.MismatchCount = result.Mismatches.Count;
                result.Passed = result.Checks > 0 && result.MismatchCount == 0;
                if (result.Passed)
                {
                    log?.Log("Crafting CPU PASS (checks=" + result.Checks.ToString() + ")");
                }
                else
                {
                    log?.Error("Crafting CPU FAIL (" + result.MismatchCount.ToString() + " mismatch(es))");
                    foreach (string mismatch in result.Mismatches)
                    {
                        log?.Error("  " + mismatch);
                    }
                }
            }
            catch (Exception ex)
            {
                result.Passed = false;
                result.Mismatches.Add("threw " + ex.GetType().Name + ": " + ex.Message);
                result.MismatchCount = result.Mismatches.Count;
                log?.Error("Crafting CPU FAIL: " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                // Destroy is idempotent (GameItemElement.Destroy checks `destroyed`, 202358). Units may
                // still hold components in their slots; destroying the unit disposes the whole graph.
                foreach (GameItem item in cleanup)
                {
                    try
                    {
                        item?.Destroy();
                    }
                    catch (Exception)
                    {
                        // Cleanup must never mask the test result.
                    }
                }
            }

            return result;
        }

        private static void RunCraftingCpuGrouping(
            CraftingCpuTestResult result,
            List<GameItem> cleanup)
        {
            // 7x2: A(0,0) and B(2,0) share an edge; C(5,0) has a one-cell gap at x=4.
            GameGridInventory grid = new GameGridInventory(7, 2);
            GameItem a = PlaceFixture(cleanup, grid, Ae2.CRAFTING_UNIT, 0, 0);
            GameItem b = PlaceFixture(cleanup, grid, Ae2.CRAFTING_UNIT, 2, 0);
            GameItem c = PlaceFixture(cleanup, grid, Ae2.CRAFTING_UNIT, 5, 0);
            if (a == null || b == null || c == null)
            {
                Check(result, false, "grouping: could not create/place the adjacent fixtures");
                return;
            }

            List<CraftingCpuInfo> cpus = CraftingCpu.FindCpus(new List<GameItem> { a, b, c });
            Check(result, cpus.Count == 2,
                "grouping: adjacent pair + separated unit should form 2 CPUs, found " +
                cpus.Count.ToString());
            CraftingCpuInfo pair = CraftingCpu.FindCpuContaining(cpus, a);
            CraftingCpuInfo separated = CraftingCpu.FindCpuContaining(cpus, c);
            Check(result, pair != null && pair.Contains(b) && pair.Units.Count == 2,
                "grouping: the adjacent pair did not form one 2-unit CPU");
            Check(result, separated != null && !separated.Contains(b) && separated.Units.Count == 1,
                "grouping: the non-adjacent unit did not form its own CPU");
            Check(result, pair != null && separated != null && pair.Id != separated.Id,
                "grouping: the two CPUs do not have distinct stable ids");

            // 4x4: D(0,0) and E(2,2) touch only at a corner.
            GameGridInventory diagonalGrid = new GameGridInventory(4, 4);
            GameItem d = PlaceFixture(cleanup, diagonalGrid, Ae2.CRAFTING_UNIT, 0, 0);
            GameItem e = PlaceFixture(cleanup, diagonalGrid, Ae2.CRAFTING_UNIT, 2, 2);
            if (d == null || e == null)
            {
                Check(result, false, "diagonal: could not create/place the fixtures");
            }
            else
            {
                List<CraftingCpuInfo> diagonal = CraftingCpu.FindCpus(new List<GameItem> { d, e });
                Check(result, diagonal.Count == 2,
                    "diagonal: corner-touching units must not group, found " +
                    diagonal.Count.ToString() + " CPU(s)");
            }

            // Two different inventory instances: never group, even at identical coordinates.
            GameGridInventory left = new GameGridInventory(4, 2);
            GameGridInventory right = new GameGridInventory(4, 2);
            GameItem f = PlaceFixture(cleanup, left, Ae2.CRAFTING_UNIT, 0, 0);
            GameItem g = PlaceFixture(cleanup, right, Ae2.CRAFTING_UNIT, 0, 0);
            if (f == null || g == null)
            {
                Check(result, false, "cross-inventory: could not create/place the fixtures");
            }
            else
            {
                List<CraftingCpuInfo> split = CraftingCpu.FindCpus(new List<GameItem> { f, g });
                Check(result, split.Count == 2,
                    "cross-inventory: units in different inventories grouped, found " +
                    split.Count.ToString() + " CPU(s)");
                Check(result, !ReferenceEquals(f.parentInventory, g.parentInventory),
                    "cross-inventory: fixture setup did not use two inventories");
            }
        }

        private static void RunCraftingCpuMath(
            CraftingCpuTestResult result,
            List<GameItem> cleanup)
        {
            // Capacity = 1k + 4k = 1024 + 4096; parallelism = 1 + 2 accelerators = 3.
            GameGridInventory grid = new GameGridInventory(8, 2);
            GameItem unit1 = PlaceFixture(cleanup, grid, Ae2.CRAFTING_UNIT, 0, 0);
            GameItem unit2 = PlaceFixture(cleanup, grid, Ae2.CRAFTING_UNIT, 2, 0);
            GameItem accel1 = PlaceFixture(cleanup, grid, Ae2.ACCELERATOR, 4, 0);
            GameItem accel2 = PlaceFixture(cleanup, grid, Ae2.ACCELERATOR, 6, 0);
            GameItem comp1 = TryCreate(Ae2.COMPONENT_1K);
            GameItem comp2 = TryCreate(Ae2.COMPONENT_4K);
            if (unit1 == null || unit2 == null || accel1 == null || accel2 == null ||
                comp1 == null || comp2 == null)
            {
                Check(result, false, "math: could not create the fixtures");
                return;
            }

            cleanup.Add(comp1);
            cleanup.Add(comp2);
            Check(result, CraftingUnit.TryInstallComponent(unit1, comp1),
                "math: could not install the 1k component");
            Check(result, CraftingUnit.TryInstallComponent(unit2, comp2),
                "math: could not install the 4k component");

            List<CraftingCpuInfo> cpus = CraftingCpu.FindCpus(
                new List<GameItem> { unit1, unit2, accel1, accel2 });
            CraftingCpuInfo cpu = CraftingCpu.FindCpuContaining(cpus, unit1);
            Check(result, cpus.Count == 1 && cpu != null,
                "math: the connected block should be exactly one CPU, found " +
                cpus.Count.ToString());
            Check(result, cpu != null && cpu.Units.Count == 2 && cpu.Accelerators.Count == 2,
                "math: expected 2 units + 2 accelerators, got " +
                (cpu != null ? cpu.Units.Count.ToString() : "?") + " + " +
                (cpu != null ? cpu.Accelerators.Count.ToString() : "?"));
            Check(result, cpu != null && cpu.CapacityUnits == 1024 + 4096,
                "math: capacity was " + (cpu != null ? cpu.CapacityUnits.ToString() : "?") +
                ", expected " + (1024 + 4096).ToString());
            Check(result, cpu != null && cpu.Parallelism == 3,
                "math: parallelism was " + (cpu != null ? cpu.Parallelism.ToString() : "?") +
                ", expected 3");

            // 1 unit + 17 accelerators in one line: 1 + 17 is capped at 16.
            GameGridInventory longGrid = new GameGridInventory(36, 2);
            GameItem capUnit = PlaceFixture(cleanup, longGrid, Ae2.CRAFTING_UNIT, 0, 0);
            if (capUnit == null)
            {
                Check(result, false, "cap: could not create/place the unit");
                return;
            }

            List<GameItem> capParts = new List<GameItem> { capUnit };
            for (int i = 0; i < 17; i++)
            {
                GameItem accelerator = PlaceFixture(cleanup, longGrid, Ae2.ACCELERATOR, 2 + i * 2, 0);
                if (accelerator == null)
                {
                    Check(result, false, "cap: could not create/place accelerator " + i.ToString());
                    return;
                }

                capParts.Add(accelerator);
            }

            List<CraftingCpuInfo> capCpus = CraftingCpu.FindCpus(capParts);
            CraftingCpuInfo capCpu = CraftingCpu.FindCpuContaining(capCpus, capUnit);
            Check(result, capCpus.Count == 1 && capCpu != null,
                "cap: the accelerator line should be one CPU, found " +
                capCpus.Count.ToString());
            Check(result, capCpu != null && capCpu.Units.Count == 1 &&
                capCpu.Accelerators.Count == 17,
                "cap: expected 1 unit + 17 accelerators, got " +
                (capCpu != null ? capCpu.Units.Count.ToString() : "?") + " + " +
                (capCpu != null ? capCpu.Accelerators.Count.ToString() : "?"));
            Check(result, capCpu != null && capCpu.Parallelism == CraftingCpu.MaxParallelism &&
                capCpu.Parallelism == 16,
                "cap: parallelism was " + (capCpu != null ? capCpu.Parallelism.ToString() : "?") +
                ", expected 16");
        }

        private static void RunCraftingUnitSlotAndArt(
            CraftingCpuTestResult result,
            List<GameItem> cleanup)
        {
            GameGridInventory grid = new GameGridInventory(4, 4);
            GameItem unit = PlaceFixture(cleanup, grid, Ae2.CRAFTING_UNIT, 0, 0);
            if (unit == null)
            {
                Check(result, false, "slot: could not create/place the unit");
                return;
            }

            CraftingComponentSlot slot = CraftingUnit.GetContentSlot(unit);
            Check(result, slot != null, "slot: the crafting unit has no component slot");
            Check(result, !CraftingUnit.TryGetInstalledTier(unit, out _),
                "slot: a factory unit unexpectedly has a tier");
            Check(result, SpriteKeyOf(unit) == CraftingUnit.SpriteKey(CellTier.None),
                "slot: empty unit art is '" + SpriteKeyOf(unit) + "', expected '" +
                CraftingUnit.SpriteKey(CellTier.None) + "'");

            GameItem scrap = TryCreate("scrap_metal");
            if (scrap == null || slot == null)
            {
                Check(result, false, "slot: could not create the non-component probe");
                return;
            }

            cleanup.Add(scrap);
            int rejected = GraphUtils.TryAcceptAll(slot, scrap);
            Check(result, rejected > 0 && slot.childItem == null,
                "slot: the component slot accepted a non-component item");

            GameItem component = TryCreate(Ae2.COMPONENT_1K);
            if (component == null)
            {
                Check(result, false, "slot: could not create the 1k component");
                return;
            }

            cleanup.Add(component);
            Check(result, CraftingUnit.TryInstallComponent(unit, component),
                "slot: installing a 1k component failed");
            Check(result, ReferenceEquals(slot.childItem, component),
                "slot: the slot does not hold the installed component");
            Check(result, CraftingUnit.TryGetInstalledTier(unit, out CellTier installedTier) &&
                installedTier == CellTier.K1,
                "slot: installed tier is not 1k");
            Check(result, SpriteKeyOf(unit) == CraftingUnit.SpriteKey(CellTier.K1),
                "slot: tier art is '" + SpriteKeyOf(unit) + "', expected '" +
                CraftingUnit.SpriteKey(CellTier.K1) + "'");

            bool expelled = slot.Expel(component);
            Check(result, expelled && slot.childItem == null,
                "slot: removing the component failed");
            Check(result, !CraftingUnit.TryGetInstalledTier(unit, out _),
                "slot: the tier survived component removal");
            Check(result, SpriteKeyOf(unit) == CraftingUnit.SpriteKey(CellTier.None),
                "slot: art after removal is '" + SpriteKeyOf(unit) + "', expected '" +
                CraftingUnit.SpriteKey(CellTier.None) + "'");
        }

        private static void RunCraftingCpuDisassembly(
            CraftingCpuTestResult result,
            List<GameItem> cleanup)
        {
            // (1) Unit + 1k component -> empty unit + the SAME component, both placed.
            GameGridInventory grid = new GameGridInventory(6, 6);
            GameItem unit = PlaceFixture(cleanup, grid, Ae2.CRAFTING_UNIT, 0, 0);
            GameItem tool = TryCreate(Ae2.GAME_SCREWDRIVER);
            GameItem component = TryCreate(Ae2.COMPONENT_1K);
            if (unit == null || tool == null || component == null)
            {
                Check(result, false, "disassembly: could not create the fixtures");
                return;
            }

            cleanup.Add(tool);
            cleanup.Add(component);
            Check(result, CraftingUnit.TryInstallComponent(unit, component),
                "disassembly: could not install the component");
            Check(result, CraftingDisassembly.IsDisassemblable(unit, out _),
                "disassembly: a valid unit was reported as non-disassemblable");

            bool ok = CraftingDisassembly.TryDisassemble(tool, unit,
                out GameItem emptyUnit, out GameItem returnedComponent);
            if (emptyUnit != null)
            {
                cleanup.Add(emptyUnit);
            }

            Check(result, ok, "disassembly: the operation was refused");
            Check(result, emptyUnit != null && emptyUnit.identifier == Ae2.CRAFTING_UNIT,
                "disassembly: the created item is not an empty crafting unit");
            Check(result, returnedComponent != null &&
                ReferenceEquals(returnedComponent, component),
                "disassembly: the returned component is not the installed component");
            Check(result, emptyUnit != null && ReferenceEquals(emptyUnit.parentInventory, grid),
                "disassembly: the empty unit was not placed in the unit's inventory");
            Check(result, returnedComponent != null &&
                ReferenceEquals(returnedComponent.parentInventory, grid),
                "disassembly: the component was not placed in the unit's inventory");
            Check(result, emptyUnit != null &&
                CraftingUnit.GetInstalledComponent(emptyUnit) == null &&
                SpriteKeyOf(emptyUnit) == CraftingUnit.SpriteKey(CellTier.None),
                "disassembly: the new unit is not empty");
            Check(result, !GridContains(grid, unit) && unit.parentInventory == null &&
                ((GameItemElement)unit).IsDestroyed(),
                "disassembly: the original unit still exists");

            // (2) Running-job marker: refuse and leave the unit + component untouched.
            GameGridInventory jobGrid = new GameGridInventory(6, 4);
            GameItem jobUnit = PlaceFixture(cleanup, jobGrid, Ae2.CRAFTING_UNIT, 0, 0);
            GameItem jobComponent = TryCreate(Ae2.COMPONENT_1K);
            if (jobUnit == null || jobComponent == null)
            {
                Check(result, false, "job refusal: could not create the fixtures");
                return;
            }

            cleanup.Add(jobComponent);
            Check(result, CraftingUnit.TryInstallComponent(jobUnit, jobComponent),
                "job refusal: could not install the component");
            jobUnit.ModifyTag(Ae2.AE2_CPU_JOBS,
                tag => tag.Enable().SetString("{\"jobs\":[1]}"));
            Check(result, CraftingJobs.HasJobMarker(jobUnit),
                "job refusal: the test marker was not written");
            Check(result, !CraftingDisassembly.IsDisassemblable(jobUnit, out string jobReason) &&
                jobReason == Ae2.DISASSEMBLY_REASON_CPU_JOB_RUNNING_KEY,
                "job refusal: the running-job marker did not block disassembly");

            bool jobOk = CraftingDisassembly.TryDisassemble(tool, jobUnit,
                out GameItem jobEmpty, out GameItem jobReturned);
            Check(result, !jobOk && jobEmpty == null && jobReturned == null,
                "job refusal: disassembly ran despite the running-job marker");
            Check(result, GridContains(jobGrid, jobUnit) && jobUnit.parentInventory == jobGrid,
                "job refusal: the unit was removed");
            Check(result, ReferenceEquals(CraftingUnit.GetInstalledComponent(jobUnit), jobComponent),
                "job refusal: the component was removed from the unit");

            // (3) No component: nothing to separate.
            GameGridInventory emptyGrid = new GameGridInventory(4, 4);
            GameItem noComponentUnit = PlaceFixture(cleanup, emptyGrid, Ae2.CRAFTING_UNIT, 0, 0);
            if (noComponentUnit == null)
            {
                Check(result, false, "no-component refusal: could not create the unit");
                return;
            }

            Check(result, !CraftingDisassembly.IsDisassemblable(noComponentUnit, out string emptyReason) &&
                emptyReason == Ae2.DISASSEMBLY_REASON_CRAFTING_NO_COMPONENT_KEY,
                "no-component refusal: an empty unit was reported as disassemblable");
            Check(result, !CraftingDisassembly.TryDisassemble(tool, noComponentUnit, out _, out _),
                "no-component refusal: disassembly ran on an empty unit");
            Check(result, GridContains(emptyGrid, noComponentUnit),
                "no-component refusal: the empty unit was destroyed");
        }

        private static void RunCraftingCpuLegacyIdentifiers(CraftingCpuTestResult result)
        {
            string oldProcessor = Ae2.MOD_ID + ".crafting_processor";
            string oldParallel = Ae2.MOD_ID + ".parallel_unit";

            Check(result, !IdentifierRegistered(oldProcessor),
                "legacy: '" + oldProcessor + "' is still registered");
            Check(result, !IdentifierRegistered(oldParallel),
                "legacy: '" + oldParallel + "' is still registered");
            Check(result, IdentifierRegistered(Ae2.CRAFTING_UNIT),
                "legacy: '" + Ae2.CRAFTING_UNIT + "' is not registered");
            Check(result, IdentifierRegistered(Ae2.ACCELERATOR),
                "legacy: '" + Ae2.ACCELERATOR + "' is not registered");

            // An old save payload that names a removed identifier must not decode into a dummy item.
            GameItem restoredProcessor = SnapshotCodec.Restore(new ItemSnapshot { identifier = oldProcessor });
            GameItem restoredParallel = SnapshotCodec.Restore(new ItemSnapshot { identifier = oldParallel });
            Check(result, restoredProcessor == null,
                "legacy: restoring '" + oldProcessor + "' did not return null");
            Check(result, restoredParallel == null,
                "legacy: restoring '" + oldParallel + "' did not return null");
        }

        /// <summary>
        /// Creates a factory item, adds it to the grid, then pins the grid position used by
        /// CraftingCpu. UncheckedAccept runs ValidateShapeState (195017), so the explicit
        /// modifiedShape assignment is repeated afterwards; this is exactly the field SaveManager
        /// persists (227397/227503) and the only coordinate source CraftingCpu reads.
        /// </summary>
        private static GameItem PlaceFixture(
            List<GameItem> cleanup,
            GameGridInventory grid,
            string identifier,
            int x,
            int y)
        {
            GameItem item = TryCreate(identifier);
            if (item == null)
            {
                return null;
            }

            cleanup.Add(item);
            if (grid == null || !grid.UncheckedAccept(item))
            {
                return null;
            }

            item.modifiedShape = new GridShapeBuilder(item.shape).SetPosition(x, y).Build();
            return item;
        }

        private static string SpriteKeyOf(GameItem item)
        {
            if (item == null)
            {
                return null;
            }

            try
            {
                return item.spritePath;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool IdentifierRegistered(string identifier)
        {
            try
            {
                return !string.IsNullOrEmpty(identifier) && DirectoryMaster.Has<GameItem>(identifier);
            }
            catch (Exception)
            {
                return false;
            }
        }

        // ================================================================ pattern test
        //
        // Runs from the F9 "Test Patterns" command button. Fixtures are created through
        // DirectoryMaster.Item and destroyed in a finally
        // block. Nothing here is inserted into the shop or the terminal, and no real player item is
        // touched. Everything is local to this call; the test never throws to its caller.

        private const string PatternCorruptPayload = "{ this is not a pattern";
        private const int PatternFluidOneLitreUL = 1000000; // 1000 mL

        public static PatternTestResult RunPatternTest(ModLog log)
        {
            PatternTestResult result = new PatternTestResult();
            List<GameItem> cleanup = new List<GameItem>();
            try
            {
                result.Ran = true;

                GameItem craftingItem = CreateTracked(Ae2.BLANK_PATTERN, 1, cleanup);
                GameItem fluidItem = CreateTracked(Ae2.BLANK_PATTERN, 1, cleanup);
                GameItem invalidItem = CreateTracked(Ae2.BLANK_PATTERN, 1, cleanup);
                GameItem corruptItem = CreateTracked(Ae2.BLANK_PATTERN, 1, cleanup);
                Check(result, craftingItem != null && fluidItem != null && invalidItem != null &&
                    corruptItem != null, "blank pattern fixtures could not be created");

                if (craftingItem == null || fluidItem == null || invalidItem == null || corruptItem == null)
                {
                    return FinishPatternTest(result, log);
                }

                // 1. Crafting pattern: DTO -> JSON -> DTO -> item payload -> back.
                PatternData crafting = new PatternData
                {
                    v = Ae2.JSON_VERSION,
                    kind = Ae2.PATTERN_KIND_CRAFTING,
                    inputs = new List<StackSpec>
                    {
                        PatternItemLine("scrap_metal", 8),
                        PatternItemLine("metal_ingot", 2),
                    },
                    outputs = new List<StackSpec> { PatternItemLine("metal_ingot", 1) },
                    primary = 0,
                };

                string craftingJson = PatternDataCodec.Serialize(crafting);
                Check(result, !string.IsNullOrEmpty(craftingJson), "crafting pattern serialized to an empty string");
                PatternData craftingBack = PatternDataCodec.Deserialize(craftingJson);
                Check(result, craftingBack != null && PatternDataCodec.Validate(craftingBack, out _),
                    "crafting pattern JSON did not deserialize/validate");
                if (craftingBack != null)
                {
                    Check(result, PatternDataCodec.Serialize(craftingBack) == craftingJson,
                        "crafting pattern serialize(deserialize(json)) != json");
                    Check(result, craftingBack.inputs != null && craftingBack.inputs.Count == 2 &&
                        craftingBack.outputs != null && craftingBack.outputs.Count == 1,
                        "crafting pattern line counts changed across JSON");
                    Check(result, craftingBack.inputs[0] != null && craftingBack.inputs[0].n == 8,
                        "crafting pattern input count changed across JSON");

                    string summary = PatternDataCodec.Summary(craftingBack);
                    Check(result, !string.IsNullOrEmpty(summary) &&
                        summary == PatternDataCodec.Summary(crafting) &&
                        summary.Contains(PatternDataCodec.DisplayName(crafting.outputs[0])),
                        "summary does not describe the primary output");
                }

                Check(result, PatternDataCodec.TryWrite(craftingItem, crafting, out string craftReason),
                    "valid crafting pattern was rejected: " + (craftReason ?? "<null>"));
                PatternReadResult craftingRead = PatternDataCodec.Read(craftingItem);
                Check(result, craftingRead.HasData && !craftingRead.IsCorrupt && craftingRead.Data != null,
                    "production pattern item does not carry AE2_PATTERN_DATA");
                Check(result, craftingItem.IsTag(Ae2.AE2_PATTERN_TAG),
                    "encoded pattern lost AE2_PATTERN_TAG");
                Check(result, !string.IsNullOrEmpty(PatternDataCodec.ReadRaw(craftingItem)),
                    "AE2_PATTERN_DATA payload is empty on the item");
                if (craftingRead.HasData && craftingRead.Data != null)
                {
                    Check(result, PatternDataCodec.Serialize(craftingRead.Data) == craftingJson,
                        "item payload does not round-trip to the original JSON");
                }

                // 2. Processing pattern with a 1000 mL fluid input (n is micro-litres).
                PatternData processing = new PatternData
                {
                    v = Ae2.JSON_VERSION,
                    kind = Ae2.PATTERN_KIND_PROCESSING,
                    inputs = new List<StackSpec>
                    {
                        PatternFluidLine("water", PatternFluidOneLitreUL),
                    },
                    outputs = new List<StackSpec> { PatternItemLine("metal_ingot", 1) },
                    primary = 0,
                };

                string fluidJson = PatternDataCodec.Serialize(processing);
                PatternData fluidBack = PatternDataCodec.Deserialize(fluidJson);
                Check(result, fluidBack != null && PatternDataCodec.Validate(fluidBack, out _),
                    "fluid processing pattern JSON did not deserialize/validate");
                if (fluidBack != null && fluidBack.inputs != null && fluidBack.inputs.Count == 1 &&
                    fluidBack.inputs[0] != null)
                {
                    Check(result, fluidBack.kind == Ae2.PATTERN_KIND_PROCESSING,
                        "processing kind changed across JSON");
                    Check(result, fluidBack.inputs[0].fluid == "water" &&
                        fluidBack.inputs[0].n == PatternFluidOneLitreUL,
                        "fluid input is not water at 1,000,000 uL after JSON");
                    Check(result, PatternDataCodec.Serialize(fluidBack) == fluidJson,
                        "fluid pattern serialize(deserialize(json)) != json");
                }

                Check(result, PatternDataCodec.TryWrite(fluidItem, processing, out string fluidReason),
                    "valid fluid processing pattern was rejected: " + (fluidReason ?? "<null>"));
                PatternReadResult fluidRead = PatternDataCodec.Read(fluidItem);
                Check(result, fluidRead.HasData && fluidRead.Data != null &&
                    fluidRead.Data.inputs != null && fluidRead.Data.inputs.Count == 1 &&
                    fluidRead.Data.inputs[0] != null &&
                    fluidRead.Data.inputs[0].fluid == "water" &&
                    fluidRead.Data.inputs[0].n == PatternFluidOneLitreUL,
                    "fluid uL value did not survive the item payload round-trip");

                // 3. Validation: every rejection reason, and the item stays blank.
                StackSpec goodInput = PatternItemLine("scrap_metal", 8);
                StackSpec goodOutput = PatternItemLine("metal_ingot", 1);

                PatternData noInputs = PatternDataOf(new List<StackSpec>(),
                    new List<StackSpec> { goodOutput });
                Check(result, !PatternDataCodec.Validate(noInputs, out string noInputsReason) &&
                    noInputsReason == Ae2.UI_PATTERN_REJECT_NO_INPUTS_KEY,
                    "zero-input pattern was not rejected for the right reason");

                PatternData noOutputs = PatternDataOf(
                    new List<StackSpec> { goodInput }, new List<StackSpec>());
                Check(result, !PatternDataCodec.Validate(noOutputs, out string noOutputsReason) &&
                    noOutputsReason == Ae2.UI_PATTERN_REJECT_NO_OUTPUTS_KEY,
                    "zero-output pattern was not rejected for the right reason");

                PatternData zeroCount = PatternDataOf(
                    new List<StackSpec> { PatternItemLine("scrap_metal", 0) },
                    new List<StackSpec> { goodOutput });
                Check(result, !PatternDataCodec.Validate(zeroCount, out string zeroReason) &&
                    zeroReason == Ae2.UI_PATTERN_REJECT_BAD_COUNT_KEY,
                    "n=0 line was not rejected for the right reason");

                PatternData partLine = PatternDataOf(
                    new List<StackSpec> { PatternItemLine(Ae2.COMPONENT_1K, 1) },
                    new List<StackSpec> { goodOutput });
                Check(result, !PatternDataCodec.Validate(partLine, out string partReason) &&
                    partReason == Ae2.UI_PATTERN_REJECT_AE2_PART_KEY,
                    "AE2 part was not rejected as a pattern line");

                // A toolbox is a CONTAINER_TAG container. Put a screwdriver in an unlocked slot so the
                // fixture is genuinely non-empty (IsStorable then reports the container reason, which
                // takes precedence over the content-window reason).
                GameItem toolbox = CreateTracked("toolbox", 1, cleanup);
                GameItem toolboxTool = CreateTracked(Ae2.GAME_SCREWDRIVER, 1, cleanup);
                bool toolboxFilled = TryPutIntoFirstSlot(toolbox, toolboxTool);
                Check(result, toolbox != null, "toolbox container fixture could not be created");
                PatternData containerLine = PatternDataOf(
                    new List<StackSpec> { PatternItemLine("toolbox", 1) },
                    new List<StackSpec> { goodOutput });
                Check(result, !PatternDataCodec.Validate(containerLine, out string containerReason) &&
                    containerReason == Ae2.UI_PATTERN_REJECT_CONTAINER_KEY,
                    "container was not rejected as a pattern line (filled=" +
                    (toolboxFilled ? "yes" : "no") + ")");

                string beforeRaw = PatternDataCodec.ReadRaw(invalidItem) ?? string.Empty;
                bool invalidWritten = PatternDataCodec.TryWrite(invalidItem, noOutputs, out string invalidReason);
                Check(result, !invalidWritten && !string.IsNullOrEmpty(invalidReason),
                    "invalid pattern was written without a rejection reason");
                Check(result, (PatternDataCodec.ReadRaw(invalidItem) ?? string.Empty) == beforeRaw,
                    "failed write modified the pattern item payload");
                PatternReadResult invalidRead = PatternDataCodec.Read(invalidItem);
                Check(result, !invalidRead.HasData && !invalidRead.IsCorrupt,
                    "failed write turned the blank pattern into an encoded/corrupt one");

                // 4. Limits: 81/27 accepted, one more rejected.
                List<StackSpec> maxInputs = new List<StackSpec>();
                for (int i = 0; i < Ae2.MaxPatternInputs; i++)
                {
                    maxInputs.Add(PatternItemLine("scrap_metal", 1)); // duplicate ids are allowed
                }

                PatternData atInputLimit = PatternDataOf(maxInputs,
                    new List<StackSpec> { goodOutput });
                Check(result, PatternDataCodec.Validate(atInputLimit, out _),
                    "81-input pattern was rejected");

                List<StackSpec> overInputs = new List<StackSpec>(maxInputs)
                {
                    PatternItemLine("scrap_metal", 1),
                };
                PatternData overInputLimit = PatternDataOf(overInputs,
                    new List<StackSpec> { goodOutput });
                Check(result, !PatternDataCodec.Validate(overInputLimit, out string overInputReason) &&
                    overInputReason == Ae2.UI_PATTERN_REJECT_TOO_MANY_INPUTS_KEY,
                    "82-input pattern was not rejected");

                List<StackSpec> maxOutputs = new List<StackSpec>();
                for (int i = 0; i < Ae2.MaxPatternOutputs; i++)
                {
                    maxOutputs.Add(PatternItemLine("metal_ingot", 1));
                }

                PatternData atOutputLimit = PatternDataOf(
                    new List<StackSpec> { goodInput }, maxOutputs);
                Check(result, PatternDataCodec.Validate(atOutputLimit, out _),
                    "27-output pattern was rejected");

                List<StackSpec> overOutputs = new List<StackSpec>(maxOutputs)
                {
                    PatternItemLine("metal_ingot", 1),
                };
                PatternData overOutputLimit = PatternDataOf(
                    new List<StackSpec> { goodInput }, overOutputs);
                Check(result, !PatternDataCodec.Validate(overOutputLimit, out string overOutputReason) &&
                    overOutputReason == Ae2.UI_PATTERN_REJECT_TOO_MANY_OUTPUTS_KEY,
                    "28-output pattern was not rejected");

                // 5. Corrupt payload: reported, never thrown, item never deleted.
                corruptItem.EnableTag(Ae2.AE2_PATTERN_TAG);
                corruptItem.ModifyTag(Ae2.AE2_PATTERN_DATA,
                    tag => tag.Enable().SetString(PatternCorruptPayload));
                PatternReadResult corruptRead = PatternDataCodec.Read(corruptItem);
                Check(result, corruptRead.IsCorrupt && !corruptRead.HasData,
                    "corrupt AE2_PATTERN_DATA was not reported as corrupt");
                Check(result, corruptRead.Raw == PatternCorruptPayload,
                    "corrupt AE2_PATTERN_DATA raw string was lost");
                Check(result, (PatternDataCodec.ReadRaw(corruptItem) ?? string.Empty) ==
                    PatternCorruptPayload, "corrupt payload was rewritten or deleted");
                Check(result, corruptItem.uniqueId != 0 &&
                    corruptItem.identifier == Ae2.BLANK_PATTERN,
                    "corrupt pattern item was deleted or replaced");

                // 6. Serialize -> deserialize -> serialize is byte-identical, again on both kinds.
                PatternData craftingAgain = PatternDataCodec.Deserialize(craftingJson);
                Check(result, craftingAgain != null &&
                    PatternDataCodec.Serialize(craftingAgain) == craftingJson,
                    "crafting JSON is not stable across a second round-trip");
                PatternData fluidAgain = PatternDataCodec.Deserialize(fluidJson);
                Check(result, fluidAgain != null &&
                    PatternDataCodec.Serialize(fluidAgain) == fluidJson,
                    "fluid JSON is not stable across a second round-trip");

                // 7. encoded identity and in-place reset to blank.
                int identityUniqueId = PatternItem.SafeUniqueId(craftingItem);
                string encodedName = ModHelper.GetLocalized(Ae2.MOD_ID,
                    Ae2.UI_PATTERN_ENCODED_NAME_KEY);
                string encodedDesc = ModHelper.GetLocalized(Ae2.MOD_ID,
                    Ae2.UI_PATTERN_ENCODED_DESC_KEY);
                string blankName = ModHelper.GetLocalized(Ae2.MOD_ID,
                    Ae2.UI_PATTERN_BLANK_NAME_KEY);
                string blankDesc = ModHelper.GetLocalized(Ae2.MOD_ID,
                    Ae2.UI_PATTERN_BLANK_DESC_KEY);

                PatternItem.ApplyEncodedIdentity(craftingItem);
                Check(result, craftingItem.name == encodedName,
                    "encoded pattern name was not localized to the encoded name key");
                Check(result, craftingItem.shortDescription == encodedDesc,
                    "encoded pattern description was not localized");
                Check(result, craftingItem.IsTag(GeneralHelper.CONFIGURE_TAG),
                    "encoded pattern does not expose the native Configure entry");
                Check(result, craftingItem.onConfigureSlotItemFunc != null,
                    "encoded pattern has no onConfigureSlotItemFunc installed");
                Check(result, PatternItem.SafeUniqueId(craftingItem) == identityUniqueId &&
                    craftingItem.identifier == Ae2.BLANK_PATTERN,
                    "applying the encoded identity replaced or renamed the item");

                Check(result, PatternItem.ResetToBlank(craftingItem),
                    "in-place reset to blank reported failure");
                PatternReadResult resetRead = PatternDataCodec.Read(craftingItem);
                Check(result, !resetRead.HasData && !resetRead.IsCorrupt &&
                    string.IsNullOrEmpty(PatternDataCodec.ReadRaw(craftingItem)),
                    "reset did not clear AE2_PATTERN_DATA cleanly");
                Check(result, !craftingItem.IsTag(GeneralHelper.CONFIGURE_TAG),
                    "reset left the Configure entry enabled on the blank pattern");
                Check(result, craftingItem.name == blankName &&
                    craftingItem.shortDescription == blankDesc,
                    "reset did not restore the blank name/description");
                Check(result, PatternItem.SafeUniqueId(craftingItem) == identityUniqueId &&
                    craftingItem.identifier == Ae2.BLANK_PATTERN,
                    "reset deleted or replaced the pattern item instead of resetting it in place");

                // 8. Round 2 page structure (only when the terminal was opened this session):
                // grid cells exist and both editor lists carry the seeded empty row.
                PatternEditorWindow.SelfCheckPage(out string pageFailure, out int pageChecks);
                result.Checks += pageChecks;
                if (pageFailure != null)
                {
                    result.Mismatches.Add("pattern page: " + pageFailure);
                }
            }
            catch (Exception ex)
            {
                result.Mismatches.Add("pattern test threw " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                foreach (GameItem item in cleanup)
                {
                    try
                    {
                        item?.Destroy(); // 202358: expel/destroy; idempotent.
                    }
                    catch (Exception)
                    {
                        // Fixture cleanup must never mask the result.
                    }
                }
            }

            return FinishPatternTest(result, log);
        }

        private static PatternTestResult FinishPatternTest(PatternTestResult result, ModLog log)
        {
            result.MismatchCount = result.Mismatches.Count;
            result.Passed = result.Checks > 0 && result.MismatchCount == 0;
            if (result.Passed)
            {
                log?.Log("Pattern PASS (checks=" + result.Checks.ToString() + ")");
            }
            else
            {
                log?.Error("Pattern FAIL (" + result.MismatchCount.ToString() + " mismatch(es))");
                foreach (string mismatch in result.Mismatches)
                {
                    log?.Error("  " + mismatch);
                }
            }

            return result;
        }

        // ================================================================ crafting jobs
        //
        // Runs from F9 "Test Crafting Jobs". Every CPU/provider/network fixture is local; the test
        // drives CraftingJobs directly (no coroutine, no sleeping), so each scenario is deterministic.
        // CraftingJobs.CpuLookupForTest / RefundNetworkForTest make member-removal and refund paths
        // reach the fixture network instead of the shop. Both seams are cleared in the finally.

        private sealed class JobCpuFixture
        {
            public GameGridInventory Grid;
            public GameItem Unit;
            public GameItem Accelerator;
            public List<GameItem> Candidates;
            public CraftingCpuInfo Cpu;
        }

        public static CraftingJobTestResult RunCraftingJobTest(ModLog log)
        {
            CraftingJobTestResult result = new CraftingJobTestResult();
            List<GameItem> cleanup = new List<GameItem>();
            try
            {
                if (PlayerStore.Instance == null || SaveManager.IsDecoding)
                {
                    log?.Warning("Crafting job test skipped: no loaded save or save decoding is active");
                    return result;
                }

                result.Ran = true;
                CraftingJobs.ResetSession();
                if (log != null)
                {
                    CraftingJobs.Log = log;
                }

                Action<bool, string> check = (ok, message) => Check(result, ok, message);
                RunCraftingJobExecute(result, cleanup, log, check);
                RunCraftingJobCapacity(result, cleanup, log, check);
                RunCraftingJobMissingInputs(result, cleanup, log, check);
                RunCraftingJobParallelism(result, cleanup, log, check);
                RunCraftingJobBlockedDelivery(result, cleanup, log, check);
                RunCraftingJobCancel(result, cleanup, log, check);
                RunCraftingJobMemberRemoval(result, cleanup, log, check);
                RunCraftingJobCorruptPayload(result, cleanup, log, check);
                RunCraftingJobProcessing(result, cleanup, log, check);
                RunCraftingJobProcessingCancel(result, cleanup, log, check);

                result.MismatchCount = result.Mismatches.Count;
                result.Passed = result.Checks > 0 && result.MismatchCount == 0;
                if (result.Passed)
                {
                    log?.Log("Crafting job PASS (checks=" + result.Checks.ToString() + ")");
                }
                else
                {
                    log?.Error("Crafting job FAIL (" + result.MismatchCount.ToString() +
                        " mismatch(es))");
                    foreach (string mismatch in result.Mismatches)
                    {
                        log?.Error("  " + mismatch);
                    }
                }
            }
            catch (Exception ex)
            {
                result.Passed = false;
                result.Mismatches.Add("crafting job test threw " + ex.GetType().Name + ": " +
                    ex.Message);
                result.MismatchCount = result.Mismatches.Count;
                log?.Error("Crafting job FAIL: " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                CraftingJobs.ResetSession();
                foreach (GameItem item in cleanup)
                {
                    try
                    {
                        item?.Destroy(); // 202358: idempotent fixture cleanup
                    }
                    catch (Exception)
                    {
                        // Cleanup must never mask the result.
                    }
                }
            }

            return result;
        }

        private static void RunCraftingJobExecute(CraftingJobTestResult result,
            List<GameItem> cleanup, ModLog log, Action<bool, string> check)
        {
            JobCpuFixture cpu = CreateJobCpu(cleanup, check, "jobs execute", 0);
            if (cpu == null)
            {
                return;
            }

            GameItem provider = CreateJobProvider(cleanup, check, cpu.Candidates,
                Ae2.PATTERN_KIND_CRAFTING, "scrap_metal", 2, "metal_ingot", 1);
            NetworkStorage network = CreateProviderNetwork(cleanup, check, out _);
            if (provider == null || network == null)
            {
                return;
            }

            check(SeedProviderNetwork(network, cleanup, "scrap_metal", 20),
                "jobs execute: could not seed 20 scrap_metal");
            JobSubmitResult submit = CraftingJobs.SubmitForTest("metal_ingot", 10, cpu.Candidates);
            check(submit != null && submit.Ok,
                "jobs execute: submit failed (" + (submit?.ErrorKey ?? "null") + ")");
            check(submit != null && submit.Cpu != null && submit.Cpu.Id == cpu.Cpu.Id,
                "jobs execute: the job was not accepted by the fixture CPU");
            check(submit != null && submit.Used == 20 && submit.Capacity == cpu.Cpu.CapacityUnits,
                "jobs execute: capacity accounting was " + (submit?.Used.ToString() ?? "?") + "/" +
                (submit?.Capacity.ToString() ?? "?") + ", expected 20/" + cpu.Cpu.CapacityUnits);
            check(VariantCount(network.ItemVariants(), "scrap_metal") == 20,
                "jobs execute: submit consumed inputs before the job ran");

            // Persistence round-trip: the payload written by Submit must be readable immediately.
            List<CraftingJob> roundTrip = CraftingJobs.ReadJobs(cpu.Cpu);
            check(submit != null && submit.Job != null && roundTrip.Count == 1 &&
                roundTrip[0] != null &&
                string.Equals(roundTrip[0].id, submit.Job.id, StringComparison.Ordinal),
                "jobs execute: WriteJobs/ReadJobs did not round-trip the submitted job");

            // Evidence for the 8B persistence audit: the raw tag and its parsed shape at both ends of
            // the write/read hop. A truncated or double-escaped payload shows up here immediately.
            string rawJobs = ReadStateString(cpu.Unit, Ae2.AE2_CPU_JOBS) ?? string.Empty;
            CpuJobsData parsedJobs = null;
            try
            {
                parsedJobs = rawJobs.Length > 0 ? SnapshotCodec.DeserializeDto<CpuJobsData>(rawJobs) : null;
            }
            catch (Exception)
            {
                parsedJobs = null;
            }

            log?.Log("jobs execute: AE2_CPU_JOBS after WriteJobs len=" +
                rawJobs.Length.ToString(CultureInfo.InvariantCulture) + " head=" +
                (rawJobs.Length <= 200 ? rawJobs : rawJobs.Substring(0, 200)) + " parsedV=" +
                (parsedJobs != null ? parsedJobs.v.ToString(CultureInfo.InvariantCulture) : "null") +
                " parsedJobs=" + (parsedJobs?.jobs != null
                    ? parsedJobs.jobs.Count.ToString(CultureInfo.InvariantCulture)
                    : "null") + " readJobs=" + roundTrip.Count.ToString(CultureInfo.InvariantCulture));

            for (int i = 0; i < 10; i++)
            {
                CraftingJobs.RunTickForTest(cpu.Candidates, network, log);
            }

            List<CraftingJob> jobs = CraftingJobs.ReadJobs(cpu.Cpu);
            check(jobs.Count == 1,
                "jobs execute: expected 1 stored job, found " + jobs.Count.ToString());
            CraftingJob job = jobs.Count > 0 ? jobs[0] : null;
            check(job != null && job.state == CraftingJobs.STATE_DONE,
                "jobs execute: job state is '" + (job?.state ?? "null") + "', expected done");
            check(job != null && job.remaining == 0,
                "jobs execute: remaining is " + (job?.remaining.ToString() ?? "?") + ", expected 0");
            check(job != null && job.intermediates != null && job.intermediates.Count == 0,
                "jobs execute: the job still holds intermediates after delivery");
            check(VariantCount(network.ItemVariants(), "scrap_metal") == 0,
                "jobs execute: expected 0 scrap_metal left, found " +
                VariantCount(network.ItemVariants(), "scrap_metal"));
            check(VariantCount(network.ItemVariants(), "metal_ingot") == 10,
                "jobs execute: expected 10 delivered metal_ingot, found " +
                VariantCount(network.ItemVariants(), "metal_ingot"));

            // The parsed pattern is the real diagnosis for an "instant" completion: assert that the
            // submitted payload carries both input and output lines, not just the output.
            string summary = submit != null && submit.Job != null
                ? CraftingJobs.DescribePatternForTest(submit.Job.patternJson)
                : null;
            check(summary != null && summary.IndexOf("kind=crafting", StringComparison.Ordinal) >= 0 &&
                summary.IndexOf("inputs=[scrap_metal x2]", StringComparison.Ordinal) >= 0 &&
                summary.IndexOf("outputs=[metal_ingot x1]", StringComparison.Ordinal) >= 0 &&
                summary.IndexOf("inputLines=1", StringComparison.Ordinal) >= 0 &&
                summary.IndexOf("outputLines=1", StringComparison.Ordinal) >= 0,
                "jobs execute: parsed pattern summary was '" + (summary ?? "null") + "'");
        }

        private static void RunCraftingJobCapacity(CraftingJobTestResult result,
            List<GameItem> cleanup, ModLog log, Action<bool, string> check)
        {
            JobCpuFixture cpu = CreateJobCpu(cleanup, check, "jobs capacity", 0);
            if (cpu == null)
            {
                return;
            }

            GameItem provider = CreateJobProvider(cleanup, check, cpu.Candidates,
                Ae2.PATTERN_KIND_CRAFTING, "scrap_metal", 2, "metal_ingot", 1);
            NetworkStorage network = CreateProviderNetwork(cleanup, check, out _);
            if (provider == null || network == null)
            {
                return;
            }

            check(SeedProviderNetwork(network, cleanup, "scrap_metal", 20),
                "jobs capacity: could not seed the network");
            JobSubmitResult submit = CraftingJobs.SubmitForTest("metal_ingot", 2000, cpu.Candidates);
            check(submit != null && !submit.Ok,
                "jobs capacity: an over-capacity job was accepted");
            check(submit != null && submit.ErrorKey == Ae2.UI_JOB_ERROR_CAPACITY_KEY,
                "jobs capacity: error key was '" + (submit?.ErrorKey ?? "null") +
                "', expected " + Ae2.UI_JOB_ERROR_CAPACITY_KEY);
            check(CraftingJobs.ReadJobs(cpu.Cpu).Count == 0,
                "jobs capacity: a refused job was written to the CPU");
            check(VariantCount(network.ItemVariants(), "scrap_metal") == 20,
                "jobs capacity: a refused job consumed inputs");
        }

        private static void RunCraftingJobMissingInputs(CraftingJobTestResult result,
            List<GameItem> cleanup, ModLog log, Action<bool, string> check)
        {
            JobCpuFixture cpu = CreateJobCpu(cleanup, check, "jobs missing", 0);
            if (cpu == null)
            {
                return;
            }

            GameItem provider = CreateJobProvider(cleanup, check, cpu.Candidates,
                Ae2.PATTERN_KIND_CRAFTING, "scrap_metal", 2, "metal_ingot", 1);
            NetworkStorage network = CreateProviderNetwork(cleanup, check, out _);
            if (provider == null || network == null)
            {
                return;
            }

            check(SeedProviderNetwork(network, cleanup, "scrap_metal", 3),
                "jobs missing: could not seed 3 scrap_metal");
            JobSubmitResult submit = CraftingJobs.SubmitForTest("metal_ingot", 10, cpu.Candidates);
            check(submit != null && submit.Ok, "jobs missing: submit failed");
            for (int i = 0; i < 10; i++)
            {
                CraftingJobs.RunTickForTest(cpu.Candidates, network, log);
            }

            List<CraftingJob> jobs = CraftingJobs.ReadJobs(cpu.Cpu);
            CraftingJob job = jobs.Count > 0 ? jobs[0] : null;
            check(job != null && job.state == CraftingJobs.STATE_FAILED,
                "jobs missing: state is '" + (job?.state ?? "null") + "', expected failed");
            check(job != null && !string.IsNullOrEmpty(job.error) &&
                job.error.StartsWith(CraftingJobs.ERROR_MISSING_PREFIX, StringComparison.Ordinal) &&
                job.error.IndexOf("scrap_metal", StringComparison.Ordinal) >= 0,
                "jobs missing: error '" + (job?.error ?? "null") + "' does not list scrap_metal");
            check(VariantCount(network.ItemVariants(), "scrap_metal") == 1,
                "jobs missing: expected 1 scrap_metal left after the failed second step, found " +
                VariantCount(network.ItemVariants(), "scrap_metal"));
            check(VariantCount(network.ItemVariants(), "metal_ingot") == 1,
                "jobs missing: the intermediate metal_ingot was not refunded to the network");
            check(job != null && job.intermediates != null && job.intermediates.Count == 0,
                "jobs missing: the failed job still holds intermediates");
        }

        private static void RunCraftingJobParallelism(CraftingJobTestResult result,
            List<GameItem> cleanup, ModLog log, Action<bool, string> check)
        {
            JobCpuFixture slow = CreateJobCpu(cleanup, check, "jobs parallel slow", 0);
            JobCpuFixture fast = CreateJobCpu(cleanup, check, "jobs parallel fast", 1);
            if (slow == null || fast == null)
            {
                return;
            }

            check(slow.Cpu.Parallelism == 1 && fast.Cpu.Parallelism == 2,
                "jobs parallel: parallelism was " + slow.Cpu.Parallelism.ToString() + "/" +
                fast.Cpu.Parallelism.ToString() + ", expected 1/2");

            GameItem provider = CreateJobProvider(cleanup, check, slow.Candidates,
                Ae2.PATTERN_KIND_CRAFTING, "scrap_metal", 2, "metal_ingot", 1);
            NetworkStorage slowNetwork = CreateProviderNetwork(cleanup, check, out _);
            NetworkStorage fastNetwork = CreateProviderNetwork(cleanup, check, out _);
            if (provider == null || slowNetwork == null || fastNetwork == null)
            {
                return;
            }

            fast.Candidates.Add(provider); // the same provider owns the fast CPU's pattern

            check(SeedProviderNetwork(slowNetwork, cleanup, "scrap_metal", 10) &&
                SeedProviderNetwork(fastNetwork, cleanup, "scrap_metal", 10),
                "jobs parallel: could not seed the networks");
            JobSubmitResult slowSubmit = CraftingJobs.SubmitForTest("metal_ingot", 4, slow.Candidates);
            JobSubmitResult fastSubmit = CraftingJobs.SubmitForTest("metal_ingot", 4, fast.Candidates);
            check(slowSubmit != null && slowSubmit.Ok && fastSubmit != null && fastSubmit.Ok,
                "jobs parallel: submit failed");
            if (slowSubmit == null || !slowSubmit.Ok || fastSubmit == null || !fastSubmit.Ok)
            {
                return;
            }

            CraftingJobs.RunTickForTest(slow.Candidates, slowNetwork, log);
            CraftingJobs.RunTickForTest(fast.Candidates, fastNetwork, log);
            CraftingJob slowJob = FirstJob(CraftingJobs.ReadJobs(slow.Cpu));
            CraftingJob fastJob = FirstJob(CraftingJobs.ReadJobs(fast.Cpu));
            check(slowJob != null && slowJob.remaining == 3,
                "jobs parallel: 1x CPU remaining is " + (slowJob?.remaining.ToString() ?? "?") +
                ", expected 3");
            check(fastJob != null && fastJob.remaining == 2,
                "jobs parallel: 2x CPU remaining is " + (fastJob?.remaining.ToString() ?? "?") +
                ", expected 2 (two steps in one tick)");
        }

        private static void RunCraftingJobBlockedDelivery(CraftingJobTestResult result,
            List<GameItem> cleanup, ModLog log, Action<bool, string> check)
        {
            JobCpuFixture cpu = CreateJobCpu(cleanup, check, "jobs blocked", 0);
            if (cpu == null)
            {
                return;
            }

            GameItem provider = CreateJobProvider(cleanup, check, cpu.Candidates,
                Ae2.PATTERN_KIND_CRAFTING, "scrap_metal", 1, "metal_ingot", 500);
            NetworkStorage network = CreateProviderNetwork(cleanup, check, out _);
            if (provider == null || network == null)
            {
                return;
            }

            // 1k cell = 1024 units: seed it full, leaving room for exactly one output unit.
            check(SeedProviderNetwork(network, cleanup, "scrap_metal", 1024),
                "jobs blocked: could not fill the 1k network");
            JobSubmitResult submit = CraftingJobs.SubmitForTest("metal_ingot", 1, cpu.Candidates);
            check(submit != null && submit.Ok, "jobs blocked: submit failed");
            CraftingJobs.RunTickForTest(cpu.Candidates, network, log);

            CraftingJob job = FirstJob(CraftingJobs.ReadJobs(cpu.Cpu));
            check(job != null && job.state == CraftingJobs.STATE_DONE,
                "jobs blocked: state is '" + (job?.state ?? "null") + "', expected done");
            check(job != null && job.error == CraftingJobs.ERROR_OUTPUT_BLOCKED,
                "jobs blocked: error is '" + (job?.error ?? "null") + "', expected output_blocked");
            check(job != null && SumJobIntermediates(job) == 499,
                "jobs blocked: held " + (job != null ? SumJobIntermediates(job).ToString() : "?") +
                " units, expected 499");
            check(VariantCount(network.ItemVariants(), "metal_ingot") == 1,
                "jobs blocked: expected exactly 1 metal_ingot delivered, found " +
                VariantCount(network.ItemVariants(), "metal_ingot"));

            // Free the cell, then the next tick must deliver everything and clear the error.
            check(network.TryExtractItem("scrap_metal", string.Empty, 1023,
                    out List<(ItemSnapshot, int)> removed) && SumRemoved(removed) == 1023,
                "jobs blocked: could not free the network for the retry");
            CraftingJobs.RunTickForTest(cpu.Candidates, network, log);
            job = FirstJob(CraftingJobs.ReadJobs(cpu.Cpu));
            check(job != null && job.intermediates != null && job.intermediates.Count == 0,
                "jobs blocked: the retry did not empty the intermediates");
            check(job != null && string.IsNullOrEmpty(job.error),
                "jobs blocked: the blocked error was not cleared after delivery");
            check(VariantCount(network.ItemVariants(), "metal_ingot") == 500,
                "jobs blocked: expected 500 metal_ingot after the retry, found " +
                VariantCount(network.ItemVariants(), "metal_ingot"));
        }

        private static void RunCraftingJobCancel(CraftingJobTestResult result,
            List<GameItem> cleanup, ModLog log, Action<bool, string> check)
        {
            JobCpuFixture cpu = CreateJobCpu(cleanup, check, "jobs cancel", 0);
            if (cpu == null)
            {
                return;
            }

            GameItem provider = CreateJobProvider(cleanup, check, cpu.Candidates,
                Ae2.PATTERN_KIND_CRAFTING, "scrap_metal", 2, "metal_ingot", 1);
            NetworkStorage network = CreateProviderNetwork(cleanup, check, out _);
            if (provider == null || network == null)
            {
                return;
            }

            check(SeedProviderNetwork(network, cleanup, "scrap_metal", 20),
                "jobs cancel: could not seed the network");
            JobSubmitResult submit = CraftingJobs.SubmitForTest("metal_ingot", 10, cpu.Candidates);
            check(submit != null && submit.Ok, "jobs cancel: submit failed");
            CraftingJobs.RunTickForTest(cpu.Candidates, network, log);
            CraftingJob job = FirstJob(CraftingJobs.ReadJobs(cpu.Cpu));
            check(job != null && job.remaining == 9 && SumJobIntermediates(job) == 1,
                "jobs cancel: first tick did not hold exactly 1 metal_ingot");
            List<CraftingJob> runningRows = TerminalWindow.CollectJobsForTest(
                new List<CraftingCpuInfo> { cpu.Cpu });
            check(runningRows.Count == 1 && runningRows[0] != null &&
                string.Equals(runningRows[0].state, CraftingJobs.STATE_RUNNING, StringComparison.Ordinal),
                "jobs page: a running job is not listed as running in the 任务 scan");

            check(CraftingJobs.CancelJobForTest(cpu.Candidates, network,
                    submit.Job.id, CraftingJobs.REASON_PLAYER_CANCEL),
                "jobs cancel: CancelJob did not find the job");
            check(CraftingJobs.ReadJobs(cpu.Cpu).Count == 0,
                "jobs cancel: the cancelled job was not cleared");
            check(!CraftingJobs.HasJobMarker(cpu.Unit),
                "jobs cancel: the cancelled job left its marker on the host unit");
            check(VariantCount(network.ItemVariants(), "scrap_metal") == 18,
                "jobs cancel: expected 18 scrap_metal after refunding one intermediate, found " +
                VariantCount(network.ItemVariants(), "scrap_metal"));
            check(VariantCount(network.ItemVariants(), "metal_ingot") == 1,
                "jobs cancel: the held metal_ingot was not refunded");
        }

        private static void RunCraftingJobMemberRemoval(CraftingJobTestResult result,
            List<GameItem> cleanup, ModLog log, Action<bool, string> check)
        {
            JobCpuFixture cpu = CreateJobCpu(cleanup, check, "jobs removal", 1);
            if (cpu == null || cpu.Accelerator == null)
            {
                return;
            }

            GameItem provider = CreateJobProvider(cleanup, check, cpu.Candidates,
                Ae2.PATTERN_KIND_CRAFTING, "scrap_metal", 2, "metal_ingot", 1);
            NetworkStorage network = CreateProviderNetwork(cleanup, check, out _);
            if (provider == null || network == null)
            {
                return;
            }

            check(SeedProviderNetwork(network, cleanup, "scrap_metal", 20),
                "jobs removal: could not seed the network");
            JobSubmitResult submit = CraftingJobs.SubmitForTest("metal_ingot", 10, cpu.Candidates);
            check(submit != null && submit.Ok, "jobs removal: submit failed");
            CraftingJobs.RunTickForTest(cpu.Candidates, network, log);
            CraftingJob job = FirstJob(CraftingJobs.ReadJobs(cpu.Cpu));
            check(job != null && SumJobIntermediates(job) == 2,
                "jobs removal: the 2x CPU tick did not hold exactly 2 metal_ingot");

            // The callback runs before the item leaves its inventory; pin the pre-removal CPU so
            // CancelForCpu resolves the same machine the mutation hook saw.
            CraftingCpuInfo before = cpu.Cpu;
            CraftingJobs.CpuLookupForTest = id => id == before.Id
                ? new List<CraftingCpuInfo> { before }
                : new List<CraftingCpuInfo>();
            CraftingJobs.RefundNetworkForTest = network;
            check(cpu.Grid.Expel(cpu.Accelerator),
                "jobs removal: the accelerator could not be removed from the grid");

            List<CraftingCpuInfo> after = CraftingCpu.FindCpus(new List<GameItem> { cpu.Unit });
            check(after.Count == 1 && CraftingJobs.ReadJobs(after[0]).Count == 0,
                "jobs removal: removing a CPU member did not cancel the job");
            check(!CraftingJobs.HasJobMarker(cpu.Unit),
                "jobs removal: the cancelled job left its marker on the CPU");
            check(VariantCount(network.ItemVariants(), "scrap_metal") == 16,
                "jobs removal: expected 16 scrap_metal after the refund, found " +
                VariantCount(network.ItemVariants(), "scrap_metal"));
            check(VariantCount(network.ItemVariants(), "metal_ingot") == 2,
                "jobs removal: the held metal_ingot was not refunded");
        }

        private static void RunCraftingJobCorruptPayload(CraftingJobTestResult result,
            List<GameItem> cleanup, ModLog log, Action<bool, string> check)
        {
            JobCpuFixture cpu = CreateJobCpu(cleanup, check, "jobs corrupt", 0);
            if (cpu == null)
            {
                return;
            }

            int loggedBefore = CraftingJobs.CorruptPayloadLogCount;
            cpu.Unit.ModifyTag(Ae2.AE2_CPU_JOBS, tag => tag.Enable().SetString("{\"jobs\":[1]}"));
            List<CraftingJob> jobs = null;
            try
            {
                jobs = CraftingJobs.ReadJobs(cpu.Cpu);
            }
            catch (Exception ex)
            {
                check(false, "jobs corrupt: ReadJobs threw " + ex.GetType().Name);
                return;
            }

            check(jobs != null && jobs.Count == 0,
                "jobs corrupt: a corrupt payload was not treated as no jobs");
            check(CraftingJobs.CorruptPayloadLogCount > loggedBefore,
                "jobs corrupt: the corrupt payload was not logged");
            check(CraftingJobs.HasJobMarker(cpu.Unit),
                "jobs corrupt: the test payload was not actually written");
        }

        /// <summary>
        /// Processing patterns are not executed by the CPU: the job must bind to the provider slot
        /// that owns the pattern and wait for that provider's machine. Two recipe cycles prove the
        /// cumulative output counter spans cycles and the job completes exactly once.
        /// </summary>
        private static void RunCraftingJobProcessing(CraftingJobTestResult result,
            List<GameItem> cleanup, ModLog log, Action<bool, string> check)
        {
            // A processing pattern with no machine must be refused at submit, not queued forever.
            JobCpuFixture bareCpu = CreateJobCpu(cleanup, check, "jobs processing bare", 0);
            if (bareCpu == null)
            {
                return;
            }

            GameItem bare = CreateJobProvider(cleanup, check, bareCpu.Candidates,
                Ae2.PATTERN_KIND_PROCESSING, "scrap_metal", 2, "metal_ingot", 1);
            NetworkStorage bareNetwork = CreateProviderNetwork(cleanup, check, out _);
            if (bare == null || bareNetwork == null)
            {
                return;
            }

            JobSubmitResult refused = CraftingJobs.SubmitForTest("metal_ingot", 1, bareCpu.Candidates);
            check(refused != null && !refused.Ok,
                "jobs processing: a machine-less provider accepted a processing job");
            check(refused != null && refused.ErrorKey == Ae2.UI_JOB_ERROR_PROVIDER_NO_MACHINE_KEY,
                "jobs processing: refusal key was '" + (refused?.ErrorKey ?? "null") +
                "', expected " + Ae2.UI_JOB_ERROR_PROVIDER_NO_MACHINE_KEY);
            check(CraftingJobs.ReadJobs(bareCpu.Cpu).Count == 0,
                "jobs processing: a refused processing job was written to the CPU");

            JobCpuFixture cpu = CreateJobCpu(cleanup, check, "jobs processing", 0);
            if (cpu == null)
            {
                return;
            }

            ProviderScenario scenario = CreateJobMachineProvider(cleanup, check, cpu.Candidates);
            NetworkStorage network = CreateProviderNetwork(cleanup, check, out _);
            if (scenario == null || network == null)
            {
                return;
            }

            check(SeedProviderNetwork(network, cleanup, "scrap_metal", 10),
                "jobs processing: could not seed 10 scrap_metal");
            JobSubmitResult submit = CraftingJobs.SubmitForTest("metal_ingot", 2, cpu.Candidates);
            check(submit != null && submit.Ok,
                "jobs processing: submit failed (" + (submit?.ErrorKey ?? "null") + ")");
            CraftingJob job = FirstJob(CraftingJobs.ReadJobs(cpu.Cpu));
            check(job != null && job.state == CraftingJobs.STATE_QUEUED,
                "jobs processing: state is '" + (job?.state ?? "null") + "', expected queued");
            check(job != null && job.providerUid != 0 && job.providerSlot == 0 &&
                job.waitingFor == 2,
                "jobs processing: binding was uid=" + (job?.providerUid.ToString() ?? "?") +
                " slot=" + (job?.providerSlot.ToString() ?? "?") +
                " waitingFor=" + (job?.waitingFor.ToString() ?? "?"));
            // 任务-page seam: the same scan PopulateJobsList uses must already show the new job even
            // though the fixture terminal tab was never opened in this test.
            List<CraftingJob> pageRows = TerminalWindow.CollectJobsForTest(
                new List<CraftingCpuInfo> { cpu.Cpu });
            check(pageRows.Count == 1 && pageRows[0] != null &&
                string.Equals(pageRows[0].id, submit.Job.id, StringComparison.Ordinal) &&
                CraftingJobs.IsActiveState(pageRows[0].state),
                "jobs page: submitted job is missing from the 任务 scan (" +
                pageRows.Count.ToString(CultureInfo.InvariantCulture) + " row(s))");
            check(ProviderSlotStateOf(scenario.Provider, 0) == Ae2.PROVIDER_STATE_IDLE,
                "jobs processing: submit started the machine before the job tick");
            check(VariantCount(network.ItemVariants(), "scrap_metal") == 10,
                "jobs processing: submit consumed inputs while the provider was idle");

            // Cycle 1: provider pushes 2 scrap_metal, the synthetic machine produces 1 ingot, the
            // provider pulls it into the network, then the job tick credits that primary unit.
            ProviderTickResult pushOne = ProviderLogic.RunProviderTick(network,
                scenario.Provider, log, ProviderLogic.CurrentDay());
            check(pushOne.Pushed == 1 && pushOne.Errors == 0,
                "jobs processing: provider push 1 pushed=" + pushOne.Pushed.ToString() +
                " errors=" + pushOne.Errors.ToString());
            check(ProviderSlotStateOf(scenario.Provider, 0) == Ae2.PROVIDER_STATE_WAITING,
                "jobs processing: slot is not waiting after the provider pushed inputs");
            check(VariantCount(network.ItemVariants(), "scrap_metal") == 8,
                "jobs processing: expected 8 scrap_metal after the first push, found " +
                VariantCount(network.ItemVariants(), "scrap_metal"));
            check(CountGridUnits(scenario.Input, "scrap_metal") == 2,
                "jobs processing: the machine did not receive 2 scrap_metal");
            GameItem consumedOne = FindGridItem(scenario.Input, "scrap_metal");
            if (consumedOne != null)
            {
                consumedOne.Destroy();
            }

            check(CountGridUnits(scenario.Input, "scrap_metal") == 0,
                "jobs processing: could not simulate the first machine consumption");
            check(AddGridItem(scenario.Output, "metal_ingot", 1, cleanup),
                "jobs processing: could not simulate the first machine output");
            ProviderTickResult pullOne = ProviderLogic.RunProviderTick(network,
                scenario.Provider, log, ProviderLogic.CurrentDay());
            check(pullOne.Pulled >= 1 && pullOne.Errors == 0,
                "jobs processing: provider pull 1 pulled=" + pullOne.Pulled.ToString() +
                " errors=" + pullOne.Errors.ToString());
            check(VariantCount(network.ItemVariants(), "metal_ingot") == 1,
                "jobs processing: provider did not deliver the first metal_ingot");
            CraftingJobs.RunTickForTest(cpu.Candidates, network, log);
            job = FirstJob(CraftingJobs.ReadJobs(cpu.Cpu));
            check(job != null && job.waitingFor == 1,
                "jobs processing: waitingFor is " + (job?.waitingFor.ToString() ?? "?") +
                " after one delivered unit, expected 1");
            check(job != null && job.state == CraftingJobs.STATE_QUEUED,
                "jobs processing: job left queued state after partial delivery");
            CheckMachineGridConsistency(scenario.Input, "input after pull 1", check);
            CheckMachineGridConsistency(scenario.Output, "output after pull 1", check);

            // Cycle 2: the provider must push again and the job must survive the slot's new recipe
            // cycle (the cumulative primary counter is what makes this work).
            ProviderTickResult pushTwo = ProviderLogic.RunProviderTick(network,
                scenario.Provider, log, ProviderLogic.CurrentDay());
            check(pushTwo.Pushed == 1,
                "jobs processing: provider did not push the second recipe cycle (pushed=" +
                pushTwo.Pushed.ToString() + " errors=" + pushTwo.Errors.ToString() + ")");
            check(VariantCount(network.ItemVariants(), "scrap_metal") == 6,
                "jobs processing: expected 6 scrap_metal after the second push, found " +
                VariantCount(network.ItemVariants(), "scrap_metal"));
            GameItem consumedTwo = FindGridItem(scenario.Input, "scrap_metal");
            if (consumedTwo != null)
            {
                consumedTwo.Destroy();
            }

            check(CountGridUnits(scenario.Input, "scrap_metal") == 0,
                "jobs processing: could not simulate the second machine consumption");
            check(AddGridItem(scenario.Output, "metal_ingot", 1, cleanup),
                "jobs processing: could not simulate the second machine output");
            ProviderTickResult pullTwo = ProviderLogic.RunProviderTick(network,
                scenario.Provider, log, ProviderLogic.CurrentDay());
            check(pullTwo.Pulled >= 1,
                "jobs processing: provider did not pull the second output");
            check(ProviderSlotStateOf(scenario.Provider, 0) == Ae2.PROVIDER_STATE_IDLE,
                "jobs processing: slot is not idle after the last output was pulled");

            // Real ticker ordering: providers run BEFORE CraftingJobs.RunTick, so after the final pull
            // the next tick pushes one more recipe cycle before the job tick observes completion.
            // That extra unrequested cycle must be rolled back by the job's completion handshake.
            ProviderTickResult extraPush = ProviderLogic.RunProviderTick(network,
                scenario.Provider, log, ProviderLogic.CurrentDay());
            check(extraPush.Pushed == 1,
                "jobs processing: extra push before job completion did not run (pushed=" +
                extraPush.Pushed.ToString() + " errors=" + extraPush.Errors.ToString() + ")");
            check(ProviderSlotStateOf(scenario.Provider, 0) == Ae2.PROVIDER_STATE_WAITING,
                "jobs processing: extra cycle did not leave the slot waiting");
            check(VariantCount(network.ItemVariants(), "scrap_metal") == 4,
                "jobs processing: extra cold cycle did not take 2 scrap_metal (found " +
                VariantCount(network.ItemVariants(), "scrap_metal") + ")");
            check(CountGridUnits(scenario.Input, "scrap_metal") == 2,
                "jobs processing: extra cycle did not place 2 scrap_metal in the machine");

            CraftingJobs.RunTickForTest(cpu.Candidates, network, log);

            job = FirstJob(CraftingJobs.ReadJobs(cpu.Cpu));
            check(job != null && job.state == CraftingJobs.STATE_DONE,
                "jobs processing: state is '" + (job?.state ?? "null") + "', expected done");
            List<CraftingJob> doneRows = TerminalWindow.CollectJobsForTest(
                new List<CraftingCpuInfo> { cpu.Cpu });
            check(doneRows.Count == 1 && doneRows[0] != null &&
                string.Equals(doneRows[0].state, CraftingJobs.STATE_DONE, StringComparison.Ordinal),
                "jobs page: completed job is not listed as done in the 任务 scan");
            check(job != null && job.waitingFor == 0 && job.remaining == 0,
                "jobs processing: waitingFor=" + (job?.waitingFor.ToString() ?? "?") +
                " remaining=" + (job?.remaining.ToString() ?? "?") + ", expected 0/0");
            check(ProviderSlotStateOf(scenario.Provider, 0) == Ae2.PROVIDER_STATE_IDLE,
                "jobs processing: completion did not reset the provider slot to idle");
            check(VariantCount(network.ItemVariants(), "scrap_metal") == 6,
                "jobs processing: the extra cycle was not refunded (found " +
                VariantCount(network.ItemVariants(), "scrap_metal") + ", expected 6)");
            check(VariantCount(network.ItemVariants(), "metal_ingot") == 2,
                "jobs processing: expected exactly 2 delivered metal_ingot, found " +
                VariantCount(network.ItemVariants(), "metal_ingot"));
            check(CountGridUnits(scenario.Input, "scrap_metal") == 0 &&
                CountGridUnits(scenario.Output, "metal_ingot") == 0,
                "jobs processing: machine still holds input or output after completion");
            CheckMachineGridConsistency(scenario.Input, "input after completion", check);
            CheckMachineGridConsistency(scenario.Output, "output after completion", check);

            // A second job must be accepted by the same provider immediately: the completion
            // handshake leaves no waiting slot and no leftover request behind.
            string slotBeforeSecond = ProviderSlotStateOf(scenario.Provider, 0);
            JobSubmitResult second = CraftingJobs.SubmitForTest("metal_ingot", 1, cpu.Candidates);
            log?.Log("jobs processing test: second submit ok=" +
                (second != null && second.Ok ? "True" : "False") +
                " key=" + (second?.ErrorKey ?? "null") +
                " slotBefore=" + slotBeforeSecond +
                " slotAfter=" + ProviderSlotStateOf(scenario.Provider, 0));
            check(second != null && second.Ok,
                "jobs processing: second submit to the same provider failed (" +
                (second?.ErrorKey ?? "null") + ", slot=" + slotBeforeSecond + ")");
            check(second != null && second.Job != null && !string.IsNullOrEmpty(second.Job.id) &&
                !string.Equals(second.Job.id, job?.id, StringComparison.Ordinal),
                "jobs processing: second job did not get a distinct id");
            List<CraftingJob> afterSecondSubmit = CraftingJobs.ReadJobs(cpu.Cpu);
            CraftingJob secondJob = FindJobById(afterSecondSubmit,
                second != null && second.Job != null ? second.Job.id : null);
            check(secondJob != null && CraftingJobs.IsActiveState(secondJob.state) &&
                secondJob.waitingFor == 1,
                "jobs processing: second job is not queued for 1 unit (found " +
                (secondJob == null ? "no job" : "state=" + secondJob.state + " waitingFor=" +
                    secondJob.waitingFor.ToString(CultureInfo.InvariantCulture)) + ")");
            ProviderTickResult secondPush = ProviderLogic.RunProviderTick(network,
                scenario.Provider, log, ProviderLogic.CurrentDay());
            check(secondPush.Pushed == 1 && secondPush.Errors == 0,
                "jobs processing: provider did not accept the second job (pushed=" +
                secondPush.Pushed.ToString() + " errors=" + secondPush.Errors.ToString() + ")");
            check(VariantCount(network.ItemVariants(), "scrap_metal") == 4,
                "jobs processing: second job did not push its 2 inputs (found " +
                VariantCount(network.ItemVariants(), "scrap_metal") + ")");
            GameItem consumedThree = FindGridItem(scenario.Input, "scrap_metal");
            if (consumedThree != null)
            {
                consumedThree.Destroy();
            }

            check(AddGridItem(scenario.Output, "metal_ingot", 1, cleanup),
                "jobs processing: could not simulate the second job output");
            ProviderTickResult secondPull = ProviderLogic.RunProviderTick(network,
                scenario.Provider, log, ProviderLogic.CurrentDay());
            check(secondPull.Pulled >= 1,
                "jobs processing: provider did not pull the second job output");
            CraftingJobs.RunTickForTest(cpu.Candidates, network, log);
            secondJob = FindJobById(CraftingJobs.ReadJobs(cpu.Cpu),
                second != null && second.Job != null ? second.Job.id : null);
            check(secondJob != null && secondJob.state == CraftingJobs.STATE_DONE &&
                secondJob.waitingFor == 0 && secondJob.remaining == 0,
                "jobs processing: second job did not complete (state '" +
                (secondJob?.state ?? "null") + "', waitingFor=" +
                (secondJob?.waitingFor.ToString() ?? "?") + ")");
            check(ProviderSlotStateOf(scenario.Provider, 0) == Ae2.PROVIDER_STATE_IDLE,
                "jobs processing: second job left the provider slot waiting");
            check(VariantCount(network.ItemVariants(), "scrap_metal") == 4,
                "jobs processing: second job network delta is wrong (scrap=" +
                VariantCount(network.ItemVariants(), "scrap_metal") + ", expected 4)");
            check(VariantCount(network.ItemVariants(), "metal_ingot") == 3,
                "jobs processing: second job network delta is wrong (ingot=" +
                VariantCount(network.ItemVariants(), "metal_ingot") + ", expected 3)");
            check(CountGridUnits(scenario.Input, "scrap_metal") == 0 &&
                CountGridUnits(scenario.Output, "metal_ingot") == 0,
                "jobs processing: second job left items in the machine");
            CheckMachineGridConsistency(scenario.Input, "input after second job", check);
            CheckMachineGridConsistency(scenario.Output, "output after second job", check);

            // Refresh-gate seam: simulate the ticker's own post-tick call. With the 任务 tab not
            // selected nothing is rebuilt; with it selected the submitted/advanced job is listed.
            TerminalWindow.ResetJobsRefreshStateForTest();
            List<CraftingJob> hiddenRows = TerminalWindow.RefreshJobsIfChangedForTest(
                new List<CraftingCpuInfo> { cpu.Cpu }, false);
            check(hiddenRows == null,
                "jobs page: the refresh gate rebuilt rows while 任务 was not the selected tab");
            List<CraftingJob> autoRows = TerminalWindow.RefreshJobsIfChangedForTest(
                new List<CraftingCpuInfo> { cpu.Cpu }, true);
            bool secondListedDone = false;
            if (autoRows != null)
            {
                for (int i = 0; i < autoRows.Count; i++)
                {
                    CraftingJob listed = autoRows[i];
                    if (listed != null &&
                        string.Equals(listed.id, secondJob.id, StringComparison.Ordinal) &&
                        string.Equals(listed.state, CraftingJobs.STATE_DONE, StringComparison.Ordinal))
                    {
                        secondListedDone = true;
                        break;
                    }
                }
            }

            check(autoRows != null && autoRows.Count == 2 && secondListedDone,
                "jobs page: automatic refresh gate did not surface the completed job (" +
                (autoRows == null ? "null" : autoRows.Count.ToString(CultureInfo.InvariantCulture)) +
                " row(s))");
            check(TerminalWindow.JobsRefreshRepopulated == 1,
                "jobs page: refresh gate repopulated " +
                TerminalWindow.JobsRefreshRepopulated.ToString(CultureInfo.InvariantCulture) +
                " time(s), expected 1");
            check(TerminalWindow.JobsRowsBuilt == 2,
                "jobs page: refresh gate built " +
                TerminalWindow.JobsRowsBuilt.ToString(CultureInfo.InvariantCulture) +
                " row(s), expected 2");
        }

        /// <summary>
        /// Cancelling a processing job must stop its provider request and move the exact pushed input
        /// units back to the network (the machine had consumed nothing yet).
        /// </summary>
        private static void RunCraftingJobProcessingCancel(CraftingJobTestResult result,
            List<GameItem> cleanup, ModLog log, Action<bool, string> check)
        {
            JobCpuFixture cpu = CreateJobCpu(cleanup, check, "jobs processing cancel", 0);
            if (cpu == null)
            {
                return;
            }

            ProviderScenario scenario = CreateJobMachineProvider(cleanup, check, cpu.Candidates);
            NetworkStorage network = CreateProviderNetwork(cleanup, check, out _);
            if (scenario == null || network == null)
            {
                return;
            }

            check(SeedProviderNetwork(network, cleanup, "scrap_metal", 10),
                "jobs processing cancel: could not seed 10 scrap_metal");
            JobSubmitResult submit = CraftingJobs.SubmitForTest("metal_ingot", 2, cpu.Candidates);
            check(submit != null && submit.Ok, "jobs processing cancel: submit failed");
            ProviderLogic.RunProviderTick(network, scenario.Provider, log,
                ProviderLogic.CurrentDay());
            check(ProviderSlotStateOf(scenario.Provider, 0) == Ae2.PROVIDER_STATE_WAITING,
                "jobs processing cancel: provider did not push before the cancel");
            check(VariantCount(network.ItemVariants(), "scrap_metal") == 8,
                "jobs processing cancel: expected 8 scrap_metal after push, found " +
                VariantCount(network.ItemVariants(), "scrap_metal"));

            check(CraftingJobs.CancelJobForTest(cpu.Candidates, network,
                    submit.Job.id, CraftingJobs.REASON_PLAYER_CANCEL),
                "jobs processing cancel: CancelJob did not find the job");
            check(CraftingJobs.ReadJobs(cpu.Cpu).Count == 0,
                "jobs processing cancel: the cancelled job was not removed");
            check(TerminalWindow.CollectJobsForTest(new List<CraftingCpuInfo> { cpu.Cpu }).Count == 0,
                "jobs page: the cancelled job is still listed in the 任务 scan");
            check(ProviderSlotStateOf(scenario.Provider, 0) == Ae2.PROVIDER_STATE_IDLE,
                "jobs processing cancel: provider slot did not return to idle");
            check(CountGridUnits(scenario.Input, "scrap_metal") == 0,
                "jobs processing cancel: the machine kept the refunded inputs");
            check(VariantCount(network.ItemVariants(), "scrap_metal") == 10,
                "jobs processing cancel: expected all 10 scrap_metal refunded, found " +
                VariantCount(network.ItemVariants(), "scrap_metal"));
            check(VariantCount(network.ItemVariants(), "metal_ingot") == 0,
                "jobs processing cancel: a cancelled job delivered output");
        }

        // job test helpers

        /// <summary>
        /// UI-desync guard: every item still in a machine grid must point back at that exact grid (no
        /// stale slot reference after a provider pull/refund), and childItems must agree with the
        /// grid's own child count. The provider logs before/after counts per inventory.
        /// </summary>
        private static void CheckMachineGridConsistency(GameGridInventory grid, string label,
            Action<bool, string> check)
        {
            if (grid == null)
            {
                check(false, label + ": machine grid is missing");
                return;
            }

            int children = 0;
            bool parentsOk = true;
            try
            {
                foreach (GameItem child in grid.childItems)
                {
                    if (child == null)
                    {
                        continue;
                    }

                    children++;
                    if (!ReferenceEquals(child.parentInventory, grid))
                    {
                        parentsOk = false;
                    }
                }
            }
            catch (Exception ex)
            {
                check(false, label + ": could not enumerate machine grid (" + ex.GetType().Name + ")");
                return;
            }

            check(parentsOk, label + ": an item's parentInventory does not point at its grid");
            check(children == grid.childItems.Count,
                label + ": child count mismatch (" + children.ToString(CultureInfo.InvariantCulture) +
                " live vs " + grid.childItems.Count.ToString(CultureInfo.InvariantCulture) + " slots)");
        }

        private static JobCpuFixture CreateJobCpu(List<GameItem> cleanup, Action<bool, string> check,
            string label, int accelerators)
        {
            JobCpuFixture fixture = new JobCpuFixture();
            fixture.Candidates = new List<GameItem>();
            fixture.Grid = new GameGridInventory(2 + Math.Max(0, accelerators) * 2, 2);
            fixture.Unit = PlaceFixture(cleanup, fixture.Grid, Ae2.CRAFTING_UNIT, 0, 0);
            if (fixture.Unit == null)
            {
                check(false, label + ": could not create/place the crafting unit");
                return null;
            }

            fixture.Candidates.Add(fixture.Unit);
            GameItem component = TryCreate(Ae2.COMPONENT_1K);
            if (component == null)
            {
                check(false, label + ": could not create the 1k component");
                return null;
            }

            cleanup.Add(component);
            check(CraftingUnit.TryInstallComponent(fixture.Unit, component),
                label + ": could not install the 1k component");
            for (int i = 0; i < accelerators; i++)
            {
                GameItem accelerator = PlaceFixture(cleanup, fixture.Grid, Ae2.ACCELERATOR,
                    2 + i * 2, 0);
                if (accelerator == null)
                {
                    check(false, label + ": could not place accelerator " + i.ToString());
                    return null;
                }

                fixture.Candidates.Add(accelerator);
                if (i == 0)
                {
                    fixture.Accelerator = accelerator;
                }
            }

            List<CraftingCpuInfo> cpus = CraftingCpu.FindCpus(fixture.Candidates);
            fixture.Cpu = CraftingCpu.FindCpuContaining(cpus, fixture.Unit);
            check(fixture.Cpu != null && fixture.Cpu.CapacityUnits == 1024,
                label + ": CPU capacity was " +
                (fixture.Cpu != null ? fixture.Cpu.CapacityUnits.ToString() : "null") +
                ", expected 1024");
            return fixture.Cpu != null ? fixture : null;
        }

        private static GameItem CreateJobProvider(List<GameItem> cleanup,
            Action<bool, string> check, List<GameItem> candidates, string kind,
            string inputId, int inputCount, string outputId, int outputCount)
        {
            ProviderScenario scenario = CreateProviderScenario(cleanup, check, withMachine: false);
            if (scenario.Provider == null)
            {
                return null;
            }

            GameItem pattern = CreateTracked(Ae2.BLANK_PATTERN, 1, cleanup);
            if (pattern == null)
            {
                check(false, "jobs: could not create the blank pattern fixture");
                return null;
            }

            PatternData data = new PatternData
            {
                v = Ae2.JSON_VERSION,
                kind = kind,
                inputs = new List<StackSpec> { PatternItemLine(inputId, inputCount) },
                outputs = new List<StackSpec> { PatternItemLine(outputId, outputCount) },
                primary = 0,
            };
            if (!PatternDataCodec.TryWrite(pattern, data, out _) ||
                !InstallProviderPattern(scenario.Provider, 0, pattern))
            {
                check(false, "jobs: could not encode/install the " + kind + " pattern");
                return null;
            }

            if (candidates != null && !candidates.Contains(scenario.Provider))
            {
                candidates.Add(scenario.Provider);
            }

            return scenario.Provider;
        }

        /// <summary>
        /// Processing-job fixture: a provider with a synthetic machine and one processing pattern
        /// (scrap_metal x2 -> metal_ingot x1). The provider is added to the CPU candidate list so
        /// pattern discovery sees it.
        /// </summary>
        private static ProviderScenario CreateJobMachineProvider(List<GameItem> cleanup,
            Action<bool, string> check, List<GameItem> candidates)
        {
            ProviderScenario scenario = CreateProviderScenario(cleanup, check, withMachine: true);
            if (scenario.Provider == null || scenario.Machine == null)
            {
                return null;
            }

            GameItem pattern = CreateProviderPattern(cleanup, "scrap_metal", 2, "metal_ingot", 1);
            if (pattern == null || !InstallProviderPattern(scenario.Provider, 0, pattern))
            {
                check(false, "jobs processing: could not encode/install the processing pattern");
                return null;
            }

            if (candidates != null && !candidates.Contains(scenario.Provider))
            {
                candidates.Add(scenario.Provider);
            }

            return scenario;
        }

        private static CraftingJob FirstJob(List<CraftingJob> jobs)
        {
            return jobs != null && jobs.Count > 0 ? jobs[0] : null;
        }

        /// <summary>Finds a job by its persisted id (the list keeps finished jobs ahead of new ones).</summary>
        private static CraftingJob FindJobById(List<CraftingJob> jobs, string id)
        {
            if (jobs == null || string.IsNullOrEmpty(id))
            {
                return null;
            }

            for (int i = 0; i < jobs.Count; i++)
            {
                if (jobs[i] != null && string.Equals(jobs[i].id, id, StringComparison.Ordinal))
                {
                    return jobs[i];
                }
            }

            return null;
        }

        private static int SumJobIntermediates(CraftingJob job)
        {
            if (job == null || job.intermediates == null)
            {
                return 0;
            }

            int total = 0;
            for (int i = 0; i < job.intermediates.Count; i++)
            {
                JobStack stack = job.intermediates[i];
                if (stack != null && stack.count > 0)
                {
                    total += stack.count;
                }
            }

            return total;
        }

        // ================================================================ pattern provider
        //
        // F9 "Test Pattern Provider". Every scenario builds its own provider, synthetic machine and
        // drive network, so no state leaks between scenarios. Nothing is inserted into the shop; all
        // fixtures are destroyed in the finally block. The test drives ProviderLogic directly (no
        // nightly hook, no waiting) and asserts on the persistent AE2_PROVIDER_STATE and inventory
        // contents, so it is deterministic and can be run repeatedly.

        private const string ProviderTestMachineIdentifier = "ae2_test_provider_machine";
        private const int ProviderTestGridSize = 6;
        // Unlimited per-slot stack so a fixture stack arrives in ONE TryAcceptOnce/TryAcceptAll pass
        // (99 was enough for two units but still split larger fixture stacks across many passes).
        private const int ProviderTestStackLimit = int.MaxValue;

        private sealed class ProviderScenario
        {
            public GameItem Provider;
            public GameItem Machine;
            public GameGridInventory Input;
            public GameGridInventory Output;
        }

        public static PatternProviderTestResult RunPatternProviderTest(ModLog log)
        {
            PatternProviderTestResult result = new PatternProviderTestResult();
            List<GameItem> cleanup = new List<GameItem>();
            try
            {
                if (PlayerStore.Instance == null || SaveManager.IsDecoding)
                {
                    log?.Warning("Pattern provider test skipped: no loaded save or save decoding is active");
                    return result;
                }

                result.Ran = true;
                if (log != null)
                {
                    CellStore.Log = log;
                }

                Action<bool, string> check = (ok, message) => Check(result, ok, message);

                // 1. Push inserts exactly the inputs, sets waiting, Pull collects the output.
                ProviderScenario one = CreateProviderScenario(cleanup, check, withMachine: true);
                GameItem patternOne = CreateProviderPattern(cleanup, "scrap_metal", 2, "metal_ingot", 1);
                check(patternOne != null, "provider: could not encode the processing pattern");
                if (one.Provider == null || one.Machine == null || patternOne == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                check(InstallProviderPattern(one.Provider, 0, patternOne),
                    "provider: pattern slot rejected the encoded pattern");

                NetworkStorage networkOne = CreateProviderNetwork(cleanup, check, out GameItem driveOne);
                if (networkOne == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                check(SeedProviderNetwork(networkOne, cleanup, "scrap_metal", 10),
                    "provider: could not seed the network with scrap_metal");

                ProviderRunResult pushOne = ProviderLogic.RunPush(networkOne,
                    new List<GameItem> { one.Provider, driveOne }, log);
                check(pushOne.Providers == 1 && pushOne.Pushed == 1 && pushOne.Errors == 0,
                    "provider push: expected 1 provider / 1 pushed / 0 errors, got " +
                    pushOne.Providers + "/" + pushOne.Pushed + "/" + pushOne.Errors);
                check(CountGridUnits(one.Input, "scrap_metal") == 2,
                    "provider push: machine did not receive exactly 2 scrap_metal");
                check(VariantCount(networkOne.ItemVariants(), "scrap_metal") == 8,
                    "provider push: network did not lose exactly 2 scrap_metal");
                check(ProviderSlotStateOf(one.Provider, 0) == Ae2.PROVIDER_STATE_WAITING,
                    "provider push: slot did not become waiting");

                // Simulate the machine consuming its inputs and producing the output.
                GameItem consumed = FindGridItem(one.Input, "scrap_metal");
                if (consumed != null)
                {
                    consumed.Destroy();
                }

                check(CountGridUnits(one.Input, "scrap_metal") == 0,
                    "provider test: could not simulate machine consumption");
                check(AddGridItem(one.Output, "metal_ingot", 1, cleanup),
                    "provider test: could not simulate the machine output");

                ProviderRunResult pullOne = ProviderLogic.RunPull(networkOne,
                    new List<GameItem> { one.Provider, driveOne }, log);
                check(pullOne.Pulled == 1,
                    "provider pull: expected 1 completed slot, got " + pullOne.Pulled);
                check(VariantCount(networkOne.ItemVariants(), "metal_ingot") == 1,
                    "provider pull: output was not stored in the network");
                check(CountGridUnits(one.Output, "metal_ingot") == 0,
                    "provider pull: output was not removed from the machine");
                check(ProviderSlotStateOf(one.Provider, 0) == Ae2.PROVIDER_STATE_IDLE,
                    "provider pull: slot did not return to idle");

                // 1b. All-inventory input: the first grid refuses, the second accepts.
                ProviderScenario order = CreateProviderScenario(cleanup, check, withMachine: false);
                GameItem orderPattern = CreateProviderPattern(cleanup, "scrap_metal", 2, "metal_ingot", 1);
                GameItem orderMachine = CreateProviderOrderMachine(cleanup, check,
                    out GameGridInventory rejectingGrid, out GameGridInventory acceptingGrid);
                if (order.Provider == null || orderPattern == null || orderMachine == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                if (PatternProvider.TryGetMachineSlot(order.Provider, out ProviderSlotInventory orderMachineSlot))
                {
                    check(GraphUtils.TryAcceptAll(orderMachineSlot, orderMachine) == 0,
                        "provider: machine slot rejected the order-independence machine");
                }
                else
                {
                    check(false, "provider: machine slot is missing for the order scenario");
                }

                check(InstallProviderPattern(order.Provider, 0, orderPattern),
                    "provider: pattern slot rejected the order-independence pattern");
                NetworkStorage orderNetwork = CreateProviderNetwork(cleanup, check, out GameItem orderDrive);
                if (orderNetwork == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                check(SeedProviderNetwork(orderNetwork, cleanup, "scrap_metal", 10),
                    "provider: could not seed the order-independence network");
                ProviderRunResult pushOrder = ProviderLogic.RunPush(orderNetwork,
                    new List<GameItem> { order.Provider, orderDrive }, log);
                check(pushOrder.Pushed == 1 && pushOrder.Errors == 0,
                    "provider push: a rejected first inventory failed an acceptable line (" +
                    pushOrder.Pushed + "/" + pushOrder.Errors + ")");
                check(CountGridUnits(rejectingGrid, "scrap_metal") == 0,
                    "provider push: the rejecting first inventory received input");
                check(CountGridUnits(acceptingGrid, "scrap_metal") == 2,
                    "provider push: the second inventory did not receive both units (got " +
                    CountGridUnits(acceptingGrid, "scrap_metal") + ")");
                check(VariantCount(orderNetwork.ItemVariants(), "scrap_metal") == 8,
                    "provider push: all-inventory insertion did not remove exactly 2 from the network");

                // 1c. Terminal 可合成/全部 index from a provider processing pattern.
                ProviderScenario craftable = CreateProviderScenario(cleanup, check, withMachine: false);
                GameItem craftablePattern = CreateProviderPattern(cleanup, "scrap_metal", 2, "metal_ingot", 1);
                if (craftable.Provider == null || craftablePattern == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                check(InstallProviderPattern(craftable.Provider, 0, craftablePattern),
                    "provider: pattern slot rejected the craftable-index pattern");
                PatternReadResult installedRead = PatternDataCodec.Read(craftablePattern);
                string installedRaw = PatternDataCodec.ReadRaw(craftablePattern);
                log?.Log("provider pattern insert: item='" + SafeItemIdentifierForLog(craftablePattern) +
                    "' rawLen=" + (installedRaw != null ? installedRaw.Length : 0) +
                    " read=" + (installedRead.HasData ? "ok" : installedRead.IsCorrupt ? "corrupt" : "no_data"));
                check(installedRead.HasData && !string.IsNullOrEmpty(installedRaw),
                    "pattern slot insertion lost AE2_PATTERN_DATA (encoded pattern became blank)");
                ProviderSlotInventory craftableSlot = null;
                if (PatternProvider.TryGetSlots(craftable.Provider, out List<ProviderSlotInventory> craftableSlots))
                {
                    ProviderSlotInventory slotZero = null;
                    foreach (ProviderSlotInventory candidateSlot in craftableSlots)
                    {
                        if (candidateSlot.Kind == ProviderSlotKind.Pattern && candidateSlot.Index == 0)
                        {
                            slotZero = candidateSlot;
                            break;
                        }
                    }

                    craftableSlot = slotZero;
                    check(slotZero != null && ReferenceEquals(slotZero.childItem, craftablePattern),
                        "pattern slot holds a different GameItem instance than the encoded item " +
                        "(a drag/insert copy dropped the payload)");
                    check(slotZero == null || PatternDataCodec.Read(slotZero.childItem).HasData,
                        "pattern slot childItem has no readable AE2_PATTERN_DATA");
                }

                // 1c-auto. Provider pattern add/remove must invalidate the lazy index by itself
                // (the slot callbacks are the production refresh path, not a test-only rebuild).
                TerminalWindow.ResetCraftableIndexForTest();
                TerminalWindow.EnsureCraftableIndexForTest(new List<GameItem> { craftable.Provider });
                check(TerminalWindow.CraftableIndexContainsForTest("metal_ingot"),
                    "auto-refresh: the lazily scanned index lacks the pattern's primary output");
                check(TerminalWindow.CraftableListContainsForTest("metal_ingot") ||
                    VariantCount(NetworkStorage.Current.ItemVariants(), "metal_ingot") > 0,
                    "auto-refresh: the visible 可合成 list lacks the pattern's primary output");
                check(VisibleListMarksCraftable("metal_ingot", true),
                    "auto-refresh: 全部 did not list the craftable output");

                // Exact production race: the slot removal lands while the repaint armed by the
                // insertion is still pending. The deferred body must repaint from the CURRENT
                // revision, not the list captured when it was scheduled.
                bool patternRemoved = craftableSlot != null && craftableSlot.Expel(craftablePattern);
                check(patternRemoved, "auto-refresh: could not remove the pattern from its slot");
                TerminalWindow.FlushProviderRepaintForTest(); // run the deferred repaint now
                TerminalWindow.EnsureCraftableIndexForTest(new List<GameItem> { craftable.Provider });
                check(!TerminalWindow.CraftableIndexContainsForTest("metal_ingot"),
                    "auto-refresh: the index still contains the output after pattern removal " +
                    "(slot remove callback did not invalidate or the scan did not clear)");
                List<TerminalWindow.TerminalEntry> emptyCraftableRows =
                    TerminalWindow.BuildVisibleListForTest(true);
                check(emptyCraftableRows.Count == 0,
                    "auto-refresh: the visible 可合成 list still has " +
                    emptyCraftableRows.Count.ToString(CultureInfo.InvariantCulture) +
                    " row(s) after the pattern was removed");
                check(!VisibleListMarksCraftable("metal_ingot", true),
                    "auto-refresh: 全部 still marks the removed output as craftable");

                // Re-insert: the add callback must invalidate again and the scan must see it.
                check(InstallProviderPattern(craftable.Provider, 0, craftablePattern),
                    "auto-refresh: pattern slot rejected the re-inserted pattern");
                TerminalWindow.FlushProviderRepaintForTest();
                TerminalWindow.EnsureCraftableIndexForTest(new List<GameItem> { craftable.Provider });
                check(TerminalWindow.CraftableIndexContainsForTest("metal_ingot"),
                    "auto-refresh: the index did not pick the output up again after re-insertion");
                check(TerminalWindow.CraftableListContainsForTest("metal_ingot") ||
                    VariantCount(NetworkStorage.Current.ItemVariants(), "metal_ingot") > 0,
                    "auto-refresh: the visible 可合成 list did not get the output back");

                try
                {
                    check(TerminalWindow.CraftableIndexContainsForTest("metal_ingot"),
                        "terminal craftable index does not contain the pattern's primary output");

                    List<TerminalWindow.TerminalEntry> craftableRows =
                        TerminalWindow.BuildVisibleListForTest(true);
                    HashSet<string> craftableIds = new HashSet<string>(StringComparer.Ordinal);
                    bool craftableRowFound = false;
                    foreach (TerminalWindow.TerminalEntry entry in craftableRows)
                    {
                        if (entry == null || entry.Item == null)
                        {
                            continue;
                        }

                        check(entry.Craftable, "可合成 listed a non-craftable row: " + entry.Item.Id);
                        check(craftableIds.Add(entry.Item.Id),
                            "可合成 listed duplicate id: " + entry.Item.Id);
                        if (string.Equals(entry.Item.Id, "metal_ingot", StringComparison.Ordinal))
                        {
                            craftableRowFound = true;
                            check(entry.Item.Count <= 0,
                                "可合成 row for a craftable-only output carries a stored count");
                        }
                    }

                    if (!craftableRowFound)
                    {
                        check(false, "metal_ingot is absent from 可合成 although the pattern outputs it");
                    }

                    List<TerminalWindow.TerminalEntry> allRows =
                        TerminalWindow.BuildVisibleListForTest(false);
                    HashSet<string> allIds = new HashSet<string>(StringComparer.Ordinal);
                    foreach (TerminalWindow.TerminalEntry entry in allRows)
                    {
                        if (entry == null || entry.Item == null)
                        {
                            continue;
                        }

                        check(allIds.Add(entry.Item.Id),
                            "全部 listed duplicate id: " + entry.Item.Id);
                        if (string.Equals(entry.Item.Id, "metal_ingot", StringComparison.Ordinal))
                        {
                            check(entry.Craftable,
                                "全部 did not mark the craftable pattern output as craftable");
                        }
                    }

                    check(TerminalWindow.CraftableCountTextForTest(0) == "+",
                        "craftable-only count glyph is not '+'");
                    check(TerminalWindow.CraftableCountTextForTest(1) == "1",
                        "a stored count of 1 rendered as '+' instead of '1'");
                    check(TerminalWindow.CraftableCountTextForTest(2) == "2",
                        "craftable count glyph for 2 units is not the stored count");

                    // 1c-union. Stored + craftable must coexist: 可合成 always shows "+",
                    // 全部 shows the stored count once, and "only +" is reserved for unstored rows.
                    TerminalWindow.SetCraftableViewsForTest(new List<string> { "metal_ingot" });
                    List<ItemVariantView> storedOne = new List<ItemVariantView>
                    {
                        new ItemVariantView
                        {
                            Id = "metal_ingot",
                            StateKey = string.Empty,
                            Sample = null,
                            Count = 1,
                        },
                    };
                    List<TerminalWindow.TerminalEntry> craftableStored =
                        TerminalWindow.BuildVisibleListForTest(true, storedOne);
                    int craftableStoredRows = 0;
                    foreach (TerminalWindow.TerminalEntry entry in craftableStored)
                    {
                        if (entry == null || entry.Item == null ||
                            !string.Equals(entry.Item.Id, "metal_ingot", StringComparison.Ordinal))
                        {
                            continue;
                        }

                        craftableStoredRows++;
                        check(entry.Craftable, "可合成 stored output row is not marked craftable");
                        check(TerminalWindow.CraftableCountTextForTest(entry.Item.Count) == "+",
                            "可合成 did not render '+' for a stored craftable output");
                    }

                    check(craftableStoredRows == 1,
                        "可合成 listed the stored craftable output " +
                        craftableStoredRows.ToString(CultureInfo.InvariantCulture) + " times, expected 1");

                    List<TerminalWindow.TerminalEntry> allStored =
                        TerminalWindow.BuildVisibleListForTest(false, storedOne);
                    int allStoredRows = 0;
                    foreach (TerminalWindow.TerminalEntry entry in allStored)
                    {
                        if (entry == null || entry.Item == null ||
                            !string.Equals(entry.Item.Id, "metal_ingot", StringComparison.Ordinal))
                        {
                            continue;
                        }

                        allStoredRows++;
                        check(entry.Craftable, "全部 stored output row is not marked craftable");
                        check(entry.Item.Count == 1,
                            "全部 preferred the craftable entry over the stored count (count=" +
                            entry.Item.Count.ToString(CultureInfo.InvariantCulture) + ")");
                        check(TerminalWindow.CraftableCountTextForTest(entry.Item.Count) == "1",
                            "全部 rendered '+' for a stored unit instead of '1'");
                    }

                    check(allStoredRows == 1,
                        "全部 listed the stored craftable output " +
                        allStoredRows.ToString(CultureInfo.InvariantCulture) + " times, expected 1");

                    List<TerminalWindow.TerminalEntry> allUnstored =
                        TerminalWindow.BuildVisibleListForTest(false,
                            new List<ItemVariantView>());
                    int allUnstoredRows = 0;
                    foreach (TerminalWindow.TerminalEntry entry in allUnstored)
                    {
                        if (entry == null || entry.Item == null ||
                            !string.Equals(entry.Item.Id, "metal_ingot", StringComparison.Ordinal))
                        {
                            continue;
                        }

                        allUnstoredRows++;
                        check(entry.Craftable && entry.Item.Count <= 0,
                            "全部 unstored craftable row is not a craftable-only entry");
                        check(TerminalWindow.CraftableCountTextForTest(entry.Item.Count) == "+",
                            "全部 unstored craftable row did not render '+'");
                    }

                    check(allUnstoredRows == 1,
                        "全部 listed the unstored craftable output " +
                        allUnstoredRows.ToString(CultureInfo.InvariantCulture) + " times, expected 1");
                }
                finally
                {
                    TerminalWindow.ResetCraftableIndexForTest();
                }

                // 1d. Drag extraction conservation: extract 100, target takes 35, return 65.
                NetworkStorage extractionNetwork = CreateProviderNetwork(cleanup, check,
                    out GameItem extractionDrive);
                if (extractionNetwork == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                check(SeedProviderNetwork(extractionNetwork, cleanup, "scrap_metal", 100),
                    "provider: could not seed the extraction network");
                check(extractionDrive != null, "provider: extraction drive is missing");
                ItemVariantView extractionVariant = null;
                foreach (ItemVariantView candidate in extractionNetwork.ItemVariants())
                {
                    if (candidate != null &&
                        string.Equals(candidate.Id, "scrap_metal", StringComparison.Ordinal))
                    {
                        extractionVariant = candidate;
                        break;
                    }
                }

                check(extractionVariant != null && extractionVariant.Count == 100,
                    "provider: extraction variant is missing or has the wrong count");
                GameSlotInventory extractionTarget = new GameSlotInventory(1, 1);
                extractionTarget.maxSlotAmountItemFunc = (_, __, ___) => 35;
                TerminalWindow.ExtractionAccounting extraction = TerminalWindow.ExtractVariantCore(
                    extractionNetwork, extractionVariant, 100, extractionTarget);
                check(extraction.Extracted == 100,
                    "extraction accounting: extracted=" + extraction.Extracted + ", expected 100");
                check(extraction.Placed == 35,
                    "extraction accounting: placed=" + extraction.Placed + ", expected 35");
                check(extraction.Returned == 65,
                    "extraction accounting: returned=" + extraction.Returned + ", expected 65");
                check(extraction.Held == 0,
                    "extraction accounting: held=" + extraction.Held + ", expected 0");
                check(extraction.Placed + extraction.Returned + extraction.Held == extraction.Extracted,
                    "extraction accounting: placed+returned+held != extracted");
                check(CountGridUnits(extractionTarget, "scrap_metal") == 35,
                    "extraction: target did not receive exactly 35");
                check(VariantCount(extractionNetwork.ItemVariants(), "scrap_metal") == 65,
                    "extraction: network count is not N-35 (got " +
                    VariantCount(extractionNetwork.ItemVariants(), "scrap_metal") + ")");
                GameItem extractionLeftover = FindGridItem(extractionTarget, "scrap_metal");
                if (extractionLeftover != null)
                {
                    cleanup.Add(extractionLeftover); // target is a bare slot; destroy its contents
                }

                // 1d-2. 256-unit store timing: one TryInsertItem pass must take the whole stack.
                NetworkStorage timingNetwork = CreateProviderNetwork(cleanup, check, out GameItem timingDrive);
                if (timingNetwork == null || timingDrive == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                GameItem timingSource = CreateTracked("scrap_metal", 256, cleanup);
                ItemSnapshot timingSnapshot = timingSource != null
                    ? SnapshotCodec.Capture(timingSource)
                    : null;
                Stopwatch storeTiming = Stopwatch.StartNew();
                int timingUnits = 0;
                bool timingStored = timingSnapshot != null &&
                    timingNetwork.TryInsertItem(timingSnapshot, 256, out timingUnits);
                storeTiming.Stop();
                log?.Log("provider store timing: one TryInsertItem stored=" +
                    timingUnits.ToString(CultureInfo.InvariantCulture) + "/256 in " +
                    storeTiming.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture) + " ms");
                check(timingStored && timingUnits == 256,
                    "provider store timing: a 256-unit stack was not stored in one pass (" +
                    timingUnits + "/256)");

                // 1d-3. Real drop store path: 128 separate single-unit stores plus one 256-unit
                // stack through TerminalWindow.TryStoreItem (capture + insert + consume). The burst
                // refresh is bypassed here via the synthetic network, so these numbers measure the
                // per-item work that used to additionally rebuild/repaint the whole terminal.
                NetworkStorage burstNetwork = CreateProviderNetwork(cleanup, check, out GameItem burstDrive);
                if (burstNetwork == null || burstDrive == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                List<GameItem> singles = new List<GameItem>();
                for (int i = 0; i < 128; i++)
                {
                    GameItem single = CreateTracked("scrap_metal", 1, cleanup);
                    if (single == null)
                    {
                        break;
                    }

                    singles.Add(single);
                }

                Stopwatch singlesTiming = Stopwatch.StartNew();
                int singlesStored = 0;
                foreach (GameItem single in singles)
                {
                    if (TerminalWindow.TryStoreItem(single, false, burstNetwork))
                    {
                        singlesStored++;
                    }
                }

                singlesTiming.Stop();
                long singlesPerItemMs = singlesStored > 0
                    ? singlesTiming.ElapsedMilliseconds / singlesStored
                    : 0L;
                log?.Log("provider store burst timing: singles=" +
                    singlesStored.ToString(CultureInfo.InvariantCulture) + "/" +
                    singles.Count.ToString(CultureInfo.InvariantCulture) +
                    ", units=" + singlesStored.ToString(CultureInfo.InvariantCulture) +
                    ", pathMs=" + singlesTiming.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture) +
                    ", perItemMs=" + singlesPerItemMs.ToString(CultureInfo.InvariantCulture));
                check(singles.Count == 128 && singlesStored == 128,
                    "store burst: expected 128/128 single items stored, got " +
                    singlesStored.ToString(CultureInfo.InvariantCulture) + "/" +
                    singles.Count.ToString(CultureInfo.InvariantCulture));
                check(VariantCount(burstNetwork.ItemVariants(), "scrap_metal") == 128,
                    "store burst: the 128 single items did not reach the network");

                GameItem burstStack = CreateTracked("scrap_metal", 256, cleanup);
                Stopwatch stackTiming = Stopwatch.StartNew();
                bool stackStored = burstStack != null &&
                    TerminalWindow.TryStoreItem(burstStack, false, burstNetwork);
                stackTiming.Stop();
                log?.Log("provider store burst timing: stack=256, stored=" +
                    (stackStored ? "256" : "0") + ", pathMs=" +
                    stackTiming.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture));
                check(stackStored, "store burst: the 256-unit stack was not stored");
                check(VariantCount(burstNetwork.ItemVariants(), "scrap_metal") == 384,
                    "store burst: the 256-unit stack did not reach the network");

                // 2. Missing input: nothing inserted, error state, network unchanged.
                ProviderScenario two = CreateProviderScenario(cleanup, check, withMachine: true);
                GameItem patternTwo = CreateProviderPattern(cleanup, "scrap_metal", 2, "metal_ingot", 1);
                if (two.Provider == null || two.Machine == null || patternTwo == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                check(InstallProviderPattern(two.Provider, 0, patternTwo),
                    "provider: pattern slot rejected the missing-input pattern");
                NetworkStorage networkTwo = CreateProviderNetwork(cleanup, check, out GameItem driveTwo);
                if (networkTwo == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                check(SeedProviderNetwork(networkTwo, cleanup, "scrap_metal", 1),
                    "provider: could not seed the missing-input network");
                ProviderRunResult pushTwo = ProviderLogic.RunPush(networkTwo,
                    new List<GameItem> { two.Provider, driveTwo }, log);
                check(pushTwo.Errors == 1 && pushTwo.Pushed == 0,
                    "provider push: missing input was not reported as an error");
                check(CountGridUnits(two.Input, "scrap_metal") == 0,
                    "provider push: missing input still inserted items");
                check(VariantCount(networkTwo.ItemVariants(), "scrap_metal") == 1,
                    "provider push: missing input changed the network");
                check(ProviderSlotStateOf(two.Provider, 0) == Ae2.PROVIDER_STATE_ERROR &&
                    ReadProviderSlot(two.Provider, 0).error == Ae2.PROVIDER_ERROR_MISSING_INPUT,
                    "provider push: error state is not missing_input");

                // 3. Blocking: an existing input identifier skips the push; off pushes normally.
                ProviderScenario three = CreateProviderScenario(cleanup, check, withMachine: true);
                GameItem patternThree = CreateProviderPattern(cleanup, "scrap_metal", 2, "metal_ingot", 1);
                if (three.Provider == null || three.Machine == null || patternThree == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                check(InstallProviderPattern(three.Provider, 0, patternThree),
                    "provider: pattern slot rejected the blocking pattern");
                check(AddGridItem(three.Input, "scrap_metal", 1, cleanup),
                    "provider: could not pre-fill the blocking machine");
                NetworkStorage networkThree = CreateProviderNetwork(cleanup, check, out GameItem driveThree);
                if (networkThree == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                check(SeedProviderNetwork(networkThree, cleanup, "scrap_metal", 10),
                    "provider: could not seed the blocking network");

                PatternProvider.SetBlocking(three.Provider, true);
                check(PatternProvider.ReadBlocking(three.Provider),
                    "provider: blocking toggle did not persist");

                ProviderRunResult pushBlocked = ProviderLogic.RunPush(networkThree,
                    new List<GameItem> { three.Provider, driveThree }, log);
                check(pushBlocked.Pushed == 0,
                    "provider push: blocking did not skip a machine that already holds an input");
                check(CountGridUnits(three.Input, "scrap_metal") == 1,
                    "provider push: blocking changed the machine");
                check(VariantCount(networkThree.ItemVariants(), "scrap_metal") == 10,
                    "provider push: blocking changed the network");
                check(ProviderSlotStateOf(three.Provider, 0) == Ae2.PROVIDER_STATE_IDLE,
                    "provider push: blocked slot should stay idle");

                PatternProvider.SetBlocking(three.Provider, false);
                ProviderRunResult pushUnblocked = ProviderLogic.RunPush(networkThree,
                    new List<GameItem> { three.Provider, driveThree }, log);
                check(pushUnblocked.Pushed == 1,
                    "provider push: unblocked slot was not pushed");
                check(CountGridUnits(three.Input, "scrap_metal") == 3,
                    "provider push: unblocked push did not add 2 scrap_metal (machine=" +
                    CountGridUnits(three.Input, "scrap_metal") + ")");
                check(VariantCount(networkThree.ItemVariants(), "scrap_metal") == 8,
                    "provider push: unblocked push did not remove 2 scrap_metal from the network");

                // 4. Full network: the output stays in the machine, the slot stays waiting.
                ProviderScenario four = CreateProviderScenario(cleanup, check, withMachine: true);
                GameItem patternFour = CreateProviderPattern(cleanup, "scrap_metal", 2, "metal_ingot", 1);
                if (four.Provider == null || four.Machine == null || patternFour == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                check(InstallProviderPattern(four.Provider, 0, patternFour),
                    "provider: pattern slot rejected the full-network pattern");
                check(AddGridItem(four.Output, "metal_ingot", 5, cleanup),
                    "provider: could not pre-fill the machine output");
                SetProviderSlotState(four.Provider, 0, Ae2.PROVIDER_STATE_WAITING,
                    ProviderLogic.CurrentDay(), null);

                NetworkStorage networkFour = CreateProviderNetwork(cleanup, check, out GameItem driveFour);
                if (networkFour == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                // A 1K cell holds 1024 units, so this fills the only item cell completely.
                check(SeedProviderNetwork(networkFour, cleanup, "scrap_metal", CellCapacity1K),
                    "provider: could not fill the 1K network cell");
                check(VariantCount(networkFour.ItemVariants(), "scrap_metal") == CellCapacity1K,
                    "provider: network cell is not full before the pull");

                ProviderRunResult pullFull = ProviderLogic.RunPull(networkFour,
                    new List<GameItem> { four.Provider, driveFour }, log);
                check(pullFull.Pulled == 0,
                    "provider pull: a full network still completed the slot");
                check(CountGridUnits(four.Output, "metal_ingot") == 5,
                    "provider pull: a full network lost or moved the machine output");
                check(VariantCount(networkFour.ItemVariants(), "metal_ingot") == 0,
                    "provider pull: a full network reported a stored output");
                check(ProviderSlotStateOf(four.Provider, 0) == Ae2.PROVIDER_STATE_WAITING,
                    "provider pull: slot should stay waiting while the output cannot be stored");

                // 5. Timeout: an explicit later day turns the slot into error and touches nothing.
                ProviderScenario five = CreateProviderScenario(cleanup, check, withMachine: true);
                GameItem patternFive = CreateProviderPattern(cleanup, "scrap_metal", 2, "metal_ingot", 1);
                if (five.Provider == null || five.Machine == null || patternFive == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                check(InstallProviderPattern(five.Provider, 0, patternFive),
                    "provider: pattern slot rejected the timeout pattern");
                check(AddGridItem(five.Output, "metal_ingot", 3, cleanup),
                    "provider: could not pre-fill the timeout machine");
                SetProviderSlotState(five.Provider, 0, Ae2.PROVIDER_STATE_WAITING, 50, null);

                NetworkStorage networkFive = CreateProviderNetwork(cleanup, check, out GameItem driveFive);
                if (networkFive == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                ProviderRunResult pullTimeout = ProviderLogic.RunPullAtDay(networkFive,
                    new List<GameItem> { five.Provider, driveFive }, log,
                    50 + Ae2.ProviderTimeoutDays);
                check(pullTimeout.Errors == 1 && pullTimeout.Pulled == 0,
                    "provider pull: timeout was not reported as an error");
                check(ProviderSlotStateOf(five.Provider, 0) == Ae2.PROVIDER_STATE_ERROR &&
                    ReadProviderSlot(five.Provider, 0).error == Ae2.PROVIDER_ERROR_TIMEOUT,
                    "provider pull: error state is not timeout");
                check(CountGridUnits(five.Output, "metal_ingot") == 3,
                    "provider pull: timeout changed the machine");
                check(VariantCount(networkFive.ItemVariants(), "metal_ingot") == 0,
                    "provider pull: timeout stored an output");

                // 6. No machine: push reports no_machine, inserts nothing and never throws.
                ProviderScenario six = CreateProviderScenario(cleanup, check, withMachine: false);
                GameItem patternSix = CreateProviderPattern(cleanup, "scrap_metal", 2, "metal_ingot", 1);
                if (six.Provider == null || patternSix == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                check(InstallProviderPattern(six.Provider, 0, patternSix),
                    "provider: pattern slot rejected the no-machine pattern");

                // The empty machine slot must refuse an AE2 part (patterns carry AE2_PART_TAG).
                if (PatternProvider.TryGetMachineSlot(six.Provider, out ProviderSlotInventory emptyMachineSlot))
                {
                    check(!GraphUtils.CanAccept(emptyMachineSlot, patternSix),
                        "provider: machine slot accepted an AE2 part");
                }
                else
                {
                    check(false, "provider: machine slot is missing on a fresh provider");
                }

                NetworkStorage networkSix = CreateProviderNetwork(cleanup, check, out GameItem driveSix);
                if (networkSix == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                check(SeedProviderNetwork(networkSix, cleanup, "scrap_metal", 10),
                    "provider: could not seed the no-machine network");
                ProviderRunResult pushNoMachine = ProviderLogic.RunPush(networkSix,
                    new List<GameItem> { six.Provider, driveSix }, log);
                check(pushNoMachine.Errors == 1 && pushNoMachine.Pushed == 0,
                    "provider push: missing machine was not reported as an error");
                check(ProviderSlotStateOf(six.Provider, 0) == Ae2.PROVIDER_STATE_ERROR &&
                    ReadProviderSlot(six.Provider, 0).error == Ae2.PROVIDER_ERROR_NO_MACHINE,
                    "provider push: error state is not no_machine");
                check(VariantCount(networkSix.ItemVariants(), "scrap_metal") == 10,
                    "provider push: missing machine changed the network");

                // A waiting slot whose pattern was removed reports no_pattern.
                ProviderScenario seven = CreateProviderScenario(cleanup, check, withMachine: true);
                GameItem blankPattern = CreateTracked(Ae2.BLANK_PATTERN, 1, cleanup);
                if (seven.Provider == null || seven.Machine == null || blankPattern == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                check(InstallProviderPattern(seven.Provider, 0, blankPattern),
                    "provider: pattern slot rejected the blank pattern");
                SetProviderSlotState(seven.Provider, 0, Ae2.PROVIDER_STATE_WAITING,
                    ProviderLogic.CurrentDay(), null);
                ProviderRunResult pullNoPattern = ProviderLogic.RunPull(networkSix,
                    new List<GameItem> { seven.Provider }, log);
                check(pullNoPattern.Errors == 1 &&
                    ProviderSlotStateOf(seven.Provider, 0) == Ae2.PROVIDER_STATE_ERROR &&
                    ReadProviderSlot(seven.Provider, 0).error == Ae2.PROVIDER_ERROR_NO_PATTERN,
                    "provider pull: a waiting slot without pattern data did not report no_pattern");

                // 7. Corrupt pattern payload: error state, no insert, item never deleted.
                ProviderScenario eight = CreateProviderScenario(cleanup, check, withMachine: true);
                GameItem corruptPattern = CreateTracked(Ae2.BLANK_PATTERN, 1, cleanup);
                if (eight.Provider == null || eight.Machine == null || corruptPattern == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                corruptPattern.EnableTag(Ae2.AE2_PATTERN_TAG);
                corruptPattern.ModifyTag(Ae2.AE2_PATTERN_DATA,
                    tag => tag.Enable().SetString(PatternCorruptPayload));
                check(InstallProviderPattern(eight.Provider, 0, corruptPattern),
                    "provider: pattern slot rejected the corrupt pattern");
                NetworkStorage networkEight = CreateProviderNetwork(cleanup, check, out GameItem driveEight);
                if (networkEight == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                check(SeedProviderNetwork(networkEight, cleanup, "scrap_metal", 10),
                    "provider: could not seed the corrupt-pattern network");
                ProviderRunResult pushCorrupt = ProviderLogic.RunPush(networkEight,
                    new List<GameItem> { eight.Provider, driveEight }, log);
                check(pushCorrupt.Errors == 1 && pushCorrupt.Pushed == 0,
                    "provider push: corrupt pattern was not reported as an error");
                check(ProviderSlotStateOf(eight.Provider, 0) == Ae2.PROVIDER_STATE_ERROR &&
                    ReadProviderSlot(eight.Provider, 0).error == Ae2.PROVIDER_ERROR_CORRUPT,
                    "provider push: error state is not corrupt");
                check(CountGridUnits(eight.Input, "scrap_metal") == 0,
                    "provider push: corrupt pattern still inserted inputs");
                check(VariantCount(networkEight.ItemVariants(), "scrap_metal") == 10,
                    "provider push: corrupt pattern changed the network");
                check(corruptPattern.uniqueId != 0 &&
                    PatternDataCodec.ReadRaw(corruptPattern) == PatternCorruptPayload,
                    "provider push: corrupt pattern payload was deleted or rewritten");

                // 8. Real machine: a furnace rejects a non-smeltable input, so the provider reports
                // machine_rejected and moves nothing. This exercises real machine predicates separately
                // from the permissive synthetic fixture used by scenarios 1-7.
                ProviderScenario nine = CreateProviderScenario(cleanup, check, withMachine: false);
                GameItem furnace = CreateTracked("furnace", 1, cleanup);
                GameItem patternNine = CreateProviderPattern(cleanup, "metal_ingot", 1, "metal_ingot", 1);
                if (nine.Provider == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                check(furnace != null && furnace.contentWindow != null,
                    "provider: could not create a real furnace fixture");
                check(patternNine != null, "provider: could not encode the furnace pattern");
                if (furnace == null || furnace.contentWindow == null || patternNine == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                if (PatternProvider.TryGetMachineSlot(nine.Provider, out ProviderSlotInventory furnaceSlot))
                {
                    check(GraphUtils.TryAcceptAll(furnaceSlot, furnace) == 0,
                        "provider: machine slot rejected the real furnace");
                }
                else
                {
                    check(false, "provider: machine slot is missing for the furnace scenario");
                }

                check(InstallProviderPattern(nine.Provider, 0, patternNine),
                    "provider: pattern slot rejected the furnace pattern");
                NetworkStorage networkNine = CreateProviderNetwork(cleanup, check, out GameItem driveNine);
                if (networkNine == null)
                {
                    return FinishPatternProviderTest(result, log);
                }

                check(SeedProviderNetwork(networkNine, cleanup, "metal_ingot", 2),
                    "provider: could not seed the furnace network");
                ProviderRunResult pushFurnace = ProviderLogic.RunPush(networkNine,
                    new List<GameItem> { nine.Provider, driveNine }, log);
                check(pushFurnace.Errors == 1 && pushFurnace.Pushed == 0,
                    "provider push: a real furnace accepting no input was not reported as an error");
                check(ProviderSlotStateOf(nine.Provider, 0) == Ae2.PROVIDER_STATE_ERROR &&
                    ReadProviderSlot(nine.Provider, 0).error == Ae2.PROVIDER_ERROR_MACHINE_REJECTED,
                    "provider push: furnace rejection is not machine_rejected");
                check(CountMachineUnits(furnace, "metal_ingot") == 0,
                    "provider push: a rejected furnace input was still moved into the machine");
                check(VariantCount(networkNine.ItemVariants(), "metal_ingot") == 2,
                    "provider push: a rejected furnace push changed the network");
            }
            catch (Exception ex)
            {
                result.Mismatches.Add("pattern provider test threw " + ex.GetType().Name + ": " +
                    ex.Message);
            }
            finally
            {
                foreach (GameItem item in cleanup)
                {
                    try
                    {
                        item?.Destroy(); // 202358: expel/destroy; idempotent.
                    }
                    catch (Exception)
                    {
                        // Fixture cleanup must never mask the result.
                    }
                }
            }

            return FinishPatternProviderTest(result, log);
        }

        private static PatternProviderTestResult FinishPatternProviderTest(
            PatternProviderTestResult result, ModLog log)
        {
            result.MismatchCount = result.Mismatches.Count;
            result.Passed = result.Checks > 0 && result.MismatchCount == 0;
            if (result.Passed)
            {
                log?.Log("Pattern provider PASS (checks=" + result.Checks.ToString() + ")");
            }
            else
            {
                log?.Error("Pattern provider FAIL (" + result.MismatchCount.ToString() + " mismatch(es))");
                foreach (string mismatch in result.Mismatches)
                {
                    log?.Error("  " + mismatch);
                }
            }

            return result;
        }

        private static ProviderScenario CreateProviderScenario(List<GameItem> cleanup,
            Action<bool, string> check, bool withMachine)
        {
            ProviderScenario scenario = new ProviderScenario();
            scenario.Provider = CreateTracked(Ae2.PATTERN_PROVIDER, 1, cleanup);
            if (scenario.Provider == null)
            {
                check(false, "provider: could not create " + Ae2.PATTERN_PROVIDER);
                return scenario;
            }

            check(scenario.Provider.IsTag(Ae2.AE2_PROVIDER_TAG),
                "provider: item does not carry AE2_PROVIDER_TAG");
            check(PatternProvider.TryGetSlots(scenario.Provider, out List<ProviderSlotInventory> slots) &&
                slots.Count == Ae2.ProviderPatternSlots + 1,
                "provider: window does not expose exactly 1 machine + 9 pattern slots");
            check(ProviderSlotStateOf(scenario.Provider, 0) == Ae2.PROVIDER_STATE_IDLE,
                "provider: a fresh provider does not start idle");

            if (!withMachine)
            {
                return scenario;
            }

            scenario.Machine = CreateProviderMachine(cleanup, check,
                out scenario.Input, out scenario.Output);
            if (scenario.Machine == null)
            {
                return scenario;
            }

            check(PatternProvider.TryGetMachineSlot(scenario.Provider,
                    out ProviderSlotInventory machineSlot) &&
                GraphUtils.TryAcceptAll(machineSlot, scenario.Machine) == 0,
                "provider: machine slot rejected the synthetic machine");
            return scenario;
        }

        /// <summary>
        /// Synthetic content-window MACHINE with two plain 6x6 grids (input, output) and no acceptance
        /// predicates of its own, so the provider is tested independently of any real machine's recipe
        /// rules. PixelWindow.Attach keeps only ONE child element, so both grids go through a
        /// MachineryPanelRow: attaching the second grid directly would silently detach the first.
        /// </summary>
        private static GameItem CreateProviderMachine(List<GameItem> cleanup, Action<bool, string> check,
            out GameGridInventory input, out GameGridInventory output)
        {
            input = null;
            output = null;
            GameItem machine = null;
            try
            {
                machine = ItemDirectory.CreateEmptyItem(ProviderTestMachineIdentifier);
                machine.SetGameItemType(TypeHelper.MACHINE);
                machine.EnableTag(ContainerHelper.CONTAINER_TAG);

                input = new GameGridInventory(ProviderTestGridSize, ProviderTestGridSize);
                output = new GameGridInventory(ProviderTestGridSize, ProviderTestGridSize);
                // Permissive fixtures: any normal grid accepts the input, and an explicit 99-unit
                // stack ceiling makes one TryAcceptOnce take the whole test amount (the base-game
                // default can accept a single unit per call, which used to leave scenario 1/3 at 1).
                input.maxSlotAmountItemFunc = (_, __, ___) => ProviderTestStackLimit;
                output.maxSlotAmountItemFunc = (_, __, ___) => ProviderTestStackLimit;

                PixelWindow window = new PixelWindow(false, null, WindowStyle.Machinery);
                MachineryPanelRow row = new MachineryPanelRow();
                row.Add(new MachineryPanel((string)null, input, "input"));
                row.Add(new MachineryPanel((string)null, output, "output"));
                window.Attach(row);
                machine.SetContentWindow(window);

                GeneralHelper.SetItemOwned(machine, true);
                if (machine.uniqueId == 0 && PlayerStore.Instance != null)
                {
                    machine.uniqueId = PlayerStore.Instance.GetUniqueID();
                }
            }
            catch (Exception)
            {
                machine = null;
            }

            if (machine == null)
            {
                check(false, "provider: could not create the synthetic machine");
                return null;
            }

            cleanup.Add(machine);
            check(machine.contentWindow != null && machine.IsTag(ContainerHelper.CONTAINER_TAG) &&
                machine.itemTypes != null && machine.itemTypes.Contains(TypeHelper.MACHINE),
                "provider: synthetic machine is not a content-window MACHINE");
            check(GeneralHelper.IsItemOwned(machine), "provider: synthetic machine is not owned");

            // Fixture-level assertions: both grids must be reachable in the machine graph and a plain
            // grid must accept the test input. If either fails, every later push assertion is noise.
            List<GameInventory> found = null;
            try
            {
                found = GraphUtils.FindAllChildrenType<GameInventory>(machine);
            }
            catch (Exception)
            {
                found = null;
            }

            check(found != null && found.Contains(input) && found.Contains(output),
                "provider: synthetic machine does not expose both 6x6 grids (found=" +
                (found != null ? found.Count.ToString() : "null") + ")");

            GameItem probe = null;
            try
            {
                probe = DirectoryMaster.Item("scrap_metal");
                check(probe != null && GraphUtils.CanAccept(machine, probe),
                    "provider: synthetic machine rejects its own test input (scrap_metal)");
            }
            catch (Exception)
            {
                check(false, "provider: could not probe the synthetic machine");
            }
            finally
            {
                try
                {
                    probe?.Destroy();
                }
                catch (Exception)
                {
                    // Probe cleanup is best-effort.
                }
            }

            return machine;
        }

        /// <summary>
        /// Synthetic MACHINE whose FIRST grid rejects every item while its SECOND grid accepts. Used
        /// to prove push insertion is order-independent: a refused first inventory must not fail the
        /// line when another inventory can take it.
        /// </summary>
        private static GameItem CreateProviderOrderMachine(List<GameItem> cleanup,
            Action<bool, string> check, out GameGridInventory rejecting, out GameGridInventory accepting)
        {
            rejecting = null;
            accepting = null;
            GameItem machine = null;
            try
            {
                machine = ItemDirectory.CreateEmptyItem(ProviderTestMachineIdentifier + "_order");
                machine.SetGameItemType(TypeHelper.MACHINE);
                machine.EnableTag(ContainerHelper.CONTAINER_TAG);

                rejecting = new GameGridInventory(ProviderTestGridSize, ProviderTestGridSize);
                rejecting.mayInventoryAddItemFunc = (_, __) => false; // first inventory refuses all
                rejecting.maxSlotAmountItemFunc = (_, __, ___) => ProviderTestStackLimit;
                accepting = new GameGridInventory(ProviderTestGridSize, ProviderTestGridSize);
                accepting.maxSlotAmountItemFunc = (_, __, ___) => ProviderTestStackLimit;

                PixelWindow window = new PixelWindow(false, null, WindowStyle.Machinery);
                MachineryPanelRow row = new MachineryPanelRow();
                row.Add(new MachineryPanel((string)null, rejecting, "rejecting"));
                row.Add(new MachineryPanel((string)null, accepting, "accepting"));
                window.Attach(row);
                machine.SetContentWindow(window);

                GeneralHelper.SetItemOwned(machine, true);
                if (machine.uniqueId == 0 && PlayerStore.Instance != null)
                {
                    machine.uniqueId = PlayerStore.Instance.GetUniqueID();
                }
            }
            catch (Exception)
            {
                machine = null;
            }

            if (machine == null)
            {
                check(false, "provider: could not create the order-independence machine");
                return null;
            }

            cleanup.Add(machine);
            GameItem probe = null;
            try
            {
                probe = DirectoryMaster.Item("scrap_metal");
                check(probe != null && !GraphUtils.CanAccept(rejecting, probe),
                    "provider: the first inventory of the order machine unexpectedly accepts input");
                check(probe != null && GraphUtils.CanAccept(accepting, probe),
                    "provider: the second inventory of the order machine rejects the input");
            }
            catch (Exception)
            {
                check(false, "provider: could not probe the order-independence machine");
            }
            finally
            {
                try
                {
                    probe?.Destroy();
                }
                catch (Exception)
                {
                    // Probe cleanup is best-effort.
                }
            }

            return machine;
        }

        private static GameItem CreateProviderPattern(List<GameItem> cleanup, string inputId,
            int inputCount, string outputId, int outputCount)
        {
            GameItem pattern = CreateTracked(Ae2.BLANK_PATTERN, 1, cleanup);
            if (pattern == null)
            {
                return null;
            }

            PatternData data = new PatternData
            {
                v = Ae2.JSON_VERSION,
                kind = Ae2.PATTERN_KIND_PROCESSING,
                inputs = new List<StackSpec> { PatternItemLine(inputId, inputCount) },
                outputs = new List<StackSpec> { PatternItemLine(outputId, outputCount) },
                primary = 0,
            };

            return PatternDataCodec.TryWrite(pattern, data, out _) ? pattern : null;
        }

        private static string SafeItemIdentifierForLog(GameItem item)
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
        /// True when the 全部 list contains the identifier with the given craftable flag. 全部 is used
        /// instead of 可合成 because it keeps a row even when the output is already stored, so the
        /// flag — not row presence — proves the index was refreshed.
        /// </summary>
        private static bool VisibleListMarksCraftable(string identifier, bool craftable)
        {
            if (string.IsNullOrEmpty(identifier))
            {
                return false;
            }

            List<TerminalWindow.TerminalEntry> rows = TerminalWindow.BuildVisibleListForTest(false);
            foreach (TerminalWindow.TerminalEntry entry in rows)
            {
                if (entry == null || entry.Item == null)
                {
                    continue;
                }

                if (string.Equals(entry.Item.Id, identifier, StringComparison.Ordinal) &&
                    entry.Craftable == craftable)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool InstallProviderPattern(GameItem provider, int index, GameItem pattern)
        {            if (provider == null || pattern == null ||
                !PatternProvider.TryGetSlots(provider, out List<ProviderSlotInventory> slots))
            {
                return false;
            }

            foreach (ProviderSlotInventory slot in slots)
            {
                if (slot.Kind == ProviderSlotKind.Pattern && slot.Index == index)
                {
                    return GraphUtils.TryAcceptAll(slot, pattern) == 0;
                }
            }

            return false;
        }

        private static NetworkStorage CreateProviderNetwork(List<GameItem> cleanup,
            Action<bool, string> check, out GameItem drive)
        {
            drive = CreateBusTestDrive(cleanup, check);
            if (drive == null)
            {
                return null;
            }

            NetworkStorage network = new NetworkStorage();
            network.RebuildFrom(new List<GameItem> { drive });
            return network;
        }

        private static bool SeedProviderNetwork(NetworkStorage network, List<GameItem> cleanup,
            string identifier, int amount)
        {
            if (network == null || amount <= 0)
            {
                return false;
            }

            GameItem source = CreateTracked(identifier, amount, cleanup);
            if (source == null)
            {
                return false;
            }

            ItemSnapshot snapshot = SnapshotCodec.Capture(source);
            return snapshot != null && network.TryInsertItem(snapshot, amount, out int inserted) &&
                inserted == amount;
        }

        /// <summary>Places a fresh fixture stack into a test grid (simulates a machine output).</summary>
        private static bool AddGridItem(GameGridInventory grid, string identifier, int amount,
            List<GameItem> cleanup)
        {
            if (grid == null)
            {
                return false;
            }

            GameItem item = CreateTracked(identifier, amount, cleanup);
            if (item == null)
            {
                return false;
            }

            return GraphUtils.TryAcceptAll(grid, item) == 0;
        }

        private static void SetProviderSlotState(GameItem provider, int index, string state, int day,
            string error)
        {
            ProviderState data = PatternProvider.ReadState(provider);
            data.slots[index].state = state;
            data.slots[index].day = day;
            data.slots[index].error = error;
            PatternProvider.WriteState(provider, data);
        }

        private static string ProviderSlotStateOf(GameItem provider, int index)
        {
            return ReadProviderSlot(provider, index).state;
        }

        private static ProviderSlotState ReadProviderSlot(GameItem provider, int index)
        {
            ProviderState data = PatternProvider.ReadState(provider);
            return data.slots[index] ?? new ProviderSlotState { state = Ae2.PROVIDER_STATE_IDLE };
        }

        private static PatternData PatternDataOf(List<StackSpec> inputs, List<StackSpec> outputs)
        {
            return new PatternData
            {
                v = Ae2.JSON_VERSION,
                kind = Ae2.PATTERN_KIND_CRAFTING,
                inputs = inputs,
                outputs = outputs,
                primary = 0,
            };
        }

        private static StackSpec PatternItemLine(string identifier, int count)
        {
            return new StackSpec
            {
                id = identifier,
                n = count,
                exact = false,
            };
        }

        private static StackSpec PatternFluidLine(string liquidId, int microLitres)
        {
            return new StackSpec
            {
                fluid = liquidId,
                n = microLitres,
                exact = false,
            };
        }

        /// <summary>Places a test item into the first toolbox slot that accepts it; never throws.</summary>
        private static bool TryPutIntoFirstSlot(GameItem toolbox, GameItem item)
        {
            if (toolbox == null || item == null)
            {
                return false;
            }

            try
            {
                List<GameSlotInventory> slots = ToolboxHelper.GetToolboxSlots(toolbox);
                if (slots == null)
                {
                    return false;
                }

                foreach (GameSlotInventory slot in slots)
                {
                    if (slot == null || !GraphUtils.CanAccept(slot, item))
                    {
                        continue;
                    }

                    return GraphUtils.TryAcceptAll(slot, item) == 0;
                }
            }
            catch (Exception)
            {
                return false;
            }

            return false;
        }
    }
}
