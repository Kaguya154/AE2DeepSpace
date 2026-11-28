// normal-gameplay item acquisition .
//
// Two sanctioned, economy-safe channels :
// 1. Vanilla loot tables (ModHelper.AddLootEntry, 232122): low weights so AE2 parts appear as
// rare, exciting finds without diluting vanilla drops (vanilla tables sum to ~1000).
// Fluid cells and 64k/256k components are restricted to late-game t2moduleTable.
// 2. Dr. Jackson (ModHook.OnPlaceInventorInventoryItemLate, 232963): inspects allOwnedItems and
// offers starter pieces (drive, controller, terminal, 1k cell, blank pattern) at moderate
// odds scaled by Jackson unlock tier, plus mid/late automation parts as the player progresses.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace AE2DeepSpace.Core
{
    public static class ItemAcquisition
    {
        private static bool attached;
        private static bool lootRegistered;

        public static void Attach()
        {
            if (!attached)
            {
                ModHook.OnPlaceInventorInventoryItemLate -= OnPlaceInventorInventoryLate;
                ModHook.OnPlaceInventorInventoryItemLate += OnPlaceInventorInventoryLate;
                attached = true;
            }

            if (!lootRegistered)
            {
                RegisterLootTables();
                lootRegistered = true;
            }
        }

        public static void Detach()
        {
            if (attached)
            {
                ModHook.OnPlaceInventorInventoryItemLate -= OnPlaceInventorInventoryLate;
                attached = false;
            }
        }

        /// <summary>
        /// Registers low-weight entries in vanilla loot tables .
        /// Idempotent: ModHelper.AddLootEntry replaces weight if already present.
        /// </summary>
        public static void RegisterLootTables()
        {
            try
            {
                // Starter & everyday automation parts in toolTable (~2.1% combined share)
                ModHelper.AddLootEntry(Ae2.MOD_ID, "toolTable", Ae2.BLANK_PATTERN, 6f);
                ModHelper.AddLootEntry(Ae2.MOD_ID, "toolTable", Ae2.COMPONENT_1K, 5f);
                ModHelper.AddLootEntry(Ae2.MOD_ID, "toolTable", Ae2.CELL_ITEM_1K, 3f);
                ModHelper.AddLootEntry(Ae2.MOD_ID, "toolTable", Ae2.STORAGE_BUS, 3f);
                ModHelper.AddLootEntry(Ae2.MOD_ID, "toolTable", Ae2.IMPORT_BUS, 2.5f);
                ModHelper.AddLootEntry(Ae2.MOD_ID, "toolTable", Ae2.EXPORT_BUS, 2.5f);
                ModHelper.AddLootEntry(Ae2.MOD_ID, "toolTable", Ae2.FLUID_IMPORT_BUS, 2.2f);
                ModHelper.AddLootEntry(Ae2.MOD_ID, "toolTable", Ae2.FLUID_EXPORT_BUS, 2.2f);

                // Tier 1 modules: housings and early components (~2.1% combined)
                ModHelper.AddLootEntry(Ae2.MOD_ID, "t1moduleTable", Ae2.COMPONENT_1K, 8f);
                ModHelper.AddLootEntry(Ae2.MOD_ID, "t1moduleTable", Ae2.COMPONENT_4K, 4f);
                ModHelper.AddLootEntry(Ae2.MOD_ID, "t1moduleTable", Ae2.CELL_ITEM_HOUSING, 6f);
                ModHelper.AddLootEntry(Ae2.MOD_ID, "t1moduleTable", Ae2.CELL_FLUID_HOUSING, 3f);

                // Tier 2 modules: high-tier components, fluid cells, providers & crafting CPU (~2.1% combined)
                ModHelper.AddLootEntry(Ae2.MOD_ID, "t2moduleTable", Ae2.COMPONENT_16K, 5f);
                ModHelper.AddLootEntry(Ae2.MOD_ID, "t2moduleTable", Ae2.COMPONENT_64K, 2f);
                ModHelper.AddLootEntry(Ae2.MOD_ID, "t2moduleTable", Ae2.COMPONENT_256K, 0.6f);
                ModHelper.AddLootEntry(Ae2.MOD_ID, "t2moduleTable", Ae2.CELL_FLUID_1K, 3f);
                ModHelper.AddLootEntry(Ae2.MOD_ID, "t2moduleTable", Ae2.CELL_FLUID_4K, 1.5f);
                ModHelper.AddLootEntry(Ae2.MOD_ID, "t2moduleTable", Ae2.CELL_FLUID_16K, 0.8f);
                ModHelper.AddLootEntry(Ae2.MOD_ID, "t2moduleTable", Ae2.PATTERN_PROVIDER, 3f);
                ModHelper.AddLootEntry(Ae2.MOD_ID, "t2moduleTable", Ae2.CRAFTING_UNIT, 3f);
                ModHelper.AddLootEntry(Ae2.MOD_ID, "t2moduleTable", Ae2.ACCELERATOR, 2.5f);
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Could not register AE2 loot entries (" + ex.GetType().Name + ")");
            }
        }

        /// <summary>
        /// Evaluates which AE2 items Dr. Jackson should stock on this visit (pure selection logic
        /// exposed for the self-test). Uses <paramref name="roll"/> in [0, 100).
        /// </summary>
        internal static List<string> SelectInventorStock(
            IReadOnlyList<GameItem> ownedItems,
            int jacksonTier,
            Func<int> rollPercent)
        {
            List<string> offered = new List<string>();
            if (rollPercent == null)
            {
                return offered;
            }

            HashSet<string> owned = new HashSet<string>(StringComparer.Ordinal);
            if (ownedItems != null)
            {
                for (int i = 0; i < ownedItems.Count; i++)
                {
                    GameItem item = ownedItems[i];
                    if (item == null)
                    {
                        continue;
                    }

                    try
                    {
                        if (!string.IsNullOrEmpty(item.identifier))
                        {
                            owned.Add(item.identifier);
                        }
                    }
                    catch (Exception)
                    {
                        // Ignore destroyed items.
                    }
                }
            }

            // Starter kit progression (chance scales with Jackson network upgrades: 25% / 45% / 70%).
            int starterChance = jacksonTier >= 2 ? 70 : (jacksonTier >= 1 ? 45 : 25);
            bool hasCore = owned.Contains(Ae2.DRIVE) && owned.Contains(Ae2.TERMINAL) &&
                owned.Contains(Ae2.CONTROLLER);

            if (!hasCore && rollPercent() < starterChance)
            {
                if (!owned.Contains(Ae2.DRIVE))
                {
                    offered.Add(Ae2.DRIVE);
                }

                if (!owned.Contains(Ae2.TERMINAL))
                {
                    offered.Add(Ae2.TERMINAL);
                }

                if (!owned.Contains(Ae2.CONTROLLER))
                {
                    offered.Add(Ae2.CONTROLLER);
                }

                offered.Add(Ae2.CELL_ITEM_1K);
                offered.Add(Ae2.BLANK_PATTERN);
            }
            else if (hasCore)
            {
                // Mid-game expansion: buses, providers, crafting CPU parts, and blank patterns.
                int expansionChance = jacksonTier >= 2 ? 60 : (jacksonTier >= 1 ? 40 : 25);
                if (rollPercent() < expansionChance)
                {
                    string[] midPool =
                    {
                        Ae2.STORAGE_BUS,
                        Ae2.IMPORT_BUS,
                        Ae2.EXPORT_BUS,
                        Ae2.FLUID_IMPORT_BUS,
                        Ae2.FLUID_EXPORT_BUS,
                        Ae2.PATTERN_PROVIDER,
                        Ae2.CRAFTING_UNIT,
                        Ae2.ACCELERATOR,
                        Ae2.CELL_ITEM_4K,
                        Ae2.COMPONENT_4K,
                    };
                    offered.Add(midPool[Math.Abs(rollPercent()) % midPool.Length]);
                    offered.Add(Ae2.BLANK_PATTERN);
                }
            }

            // Late-game advanced stock (fluid cells & high-tier components) only at Jackson tier 1+.
            if (jacksonTier >= 1 && rollPercent() < (jacksonTier >= 2 ? 45 : 20))
            {
                string[] highPool = jacksonTier >= 2
                    ? new[] { Ae2.CELL_FLUID_1K, Ae2.CELL_FLUID_4K, Ae2.CELL_FLUID_16K, Ae2.COMPONENT_16K, Ae2.COMPONENT_64K }
                    : new[] { Ae2.CELL_FLUID_1K, Ae2.COMPONENT_4K, Ae2.COMPONENT_16K };
                offered.Add(highPool[Math.Abs(rollPercent()) % highPool.Length]);
            }

            return offered;
        }

        private static void OnPlaceInventorInventoryLate(List<GameItem> allOwnedItems)
        {
            if (SaveManager.IsDecoding || PlayerStore.Instance == null)
            {
                return;
            }

            try
            {
                int tier = 0;
                if (NetworkUpgrade.IsJackson2Unlocked())
                {
                    tier = 2;
                }
                else if (NetworkUpgrade.IsJackson1Unlocked())
                {
                    tier = 1;
                }

                List<string> toStock = SelectInventorStock(allOwnedItems, tier,
                    () => UnityEngine.Random.Range(0, 100));
                for (int i = 0; i < toStock.Count; i++)
                {
                    PlayerStore.Instance.AddDirectSellingItemToTable(toStock[i]);
                }

                if (toStock.Count > 0 && Ae2Config.EnableDebugLogs)
                {
                    CellStore.Log?.Log("Dr. Jackson stocked " + toStock.Count +
                        " AE2 item(s): " + string.Join(", ", toStock.ToArray()));
                }
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Dr. Jackson AE2 stock hook failed (" + ex.GetType().Name + ")");
            }
        }
    }
}
