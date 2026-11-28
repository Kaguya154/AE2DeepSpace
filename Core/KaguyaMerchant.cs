// In-game acquisition: Wild's post-game Advanced upgrade ("Alien Technology") & alien merchant
// "<Alien> Houraisan Kaguya" (蓬莱山辉夜), modeled on vanilla HYPERTECH_SMUGGLER.
//
// Verified game APIs :
// * NetworkUpgradeList.ADVANCED_TAB = "Advanced" (gated automatically on PlayerStore.IsPropertyPaid, 94715).
// * ModHelper.AddNetworkUpgrade / RemoveNetworkUpgrades (231543, 231578).
// * StoreService + PlayerStore.Instance.storeService (105511, 105891, 168322, 98977).
// * PlayerStore.Instance.QueueFuturClient(id, day) (98662) + StoreClientListDict.storeClientDict (130001).
// * StoreClient + AddDirectSellingItemToTable + ModHelper.SetClientSource (120469-120511, 231453).
// * SpriteDict.Instance.spriteDictionary (177757) + ModLoader.Instance.GetMod(Ae2.MOD_ID).Sprites (235120).
//
// Zero System.IO: portrait and upgrade icon PNGs live in Textures/Items/ and are loaded by ModLoader.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace AE2DeepSpace.Core
{
    public static class KaguyaMerchant
    {
        private static bool registered;

        private static readonly string[] CoreMachines =
        {
            Ae2.CONTROLLER,
            Ae2.DRIVE,
            Ae2.TERMINAL,
            Ae2.PATTERN_PROVIDER,
            Ae2.CRAFTING_UNIT,
            Ae2.ACCELERATOR,
        };

        private static readonly string[] BusStock =
        {
            Ae2.STORAGE_BUS,
            Ae2.IMPORT_BUS,
            Ae2.EXPORT_BUS,
            Ae2.FLUID_IMPORT_BUS,
            Ae2.FLUID_EXPORT_BUS,
        };

        private static readonly string[] CellAndComponentStock =
        {
            Ae2.CELL_ITEM_1K,
            Ae2.CELL_ITEM_4K,
            Ae2.CELL_ITEM_16K,
            Ae2.CELL_ITEM_64K,
            Ae2.CELL_FLUID_1K,
            Ae2.CELL_FLUID_4K,
            Ae2.CELL_FLUID_16K,
            Ae2.CELL_FLUID_64K,
            Ae2.COMPONENT_1K,
            Ae2.COMPONENT_4K,
            Ae2.COMPONENT_16K,
            Ae2.COMPONENT_64K,
            Ae2.COMPONENT_256K,
            Ae2.CELL_ITEM_HOUSING,
            Ae2.CELL_FLUID_HOUSING,
        };

        /// <summary>Registers Wild's Advanced upgrade and the custom StoreClient factory.</summary>
        public static void Attach()
        {
            if (registered)
            {
                return;
            }

            try
            {
                ModHelper.AddNetworkUpgrade(
                    Ae2.MOD_ID,
                    Ae2.UPGRADE_ALIEN_TECH,
                    Ae2.AlienTechUpgradeCost,
                    subtitle: "Referral",
                    title: () => ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.UPGRADE_ALIEN_TECH_TITLE_KEY),
                    description: () => ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.UPGRADE_ALIEN_TECH_DESC_KEY),
                    onUnlock: OnAlienTechUnlocked,
                    tab: NetworkUpgradeList.ADVANCED_TAB,
                    iconKey: Ae2.MOD_ID + ":" + Ae2.SPRITE_ALIEN_TECH,
                    recommended: true);
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Could not register Alien Tech network upgrade (" + ex.GetType().Name + ")");
            }

            try
            {
                if (StoreClientListDict.storeClientDict != null)
                {
                    StoreClientListDict.storeClientDict[Ae2.CLIENT_KAGUYA] = CreateClient;
                }
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Could not register Kaguya client factory (" + ex.GetType().Name + ")");
            }

            registered = true;
        }

        public static void Detach()
        {
            if (!registered)
            {
                return;
            }

            try
            {
                ModHelper.RemoveNetworkUpgrades(Ae2.MOD_ID);
            }
            catch (Exception)
            {
                // Best-effort cleanup on disable.
            }

            try
            {
                if (StoreClientListDict.storeClientDict != null)
                {
                    StoreClientListDict.storeClientDict.Remove(Ae2.CLIENT_KAGUYA);
                }
            }
            catch (Exception)
            {
                // Best-effort cleanup on disable.
            }

            registered = false;
        }

        /// <summary>
        /// Injects the mod-loaded portrait into SpriteDict with matching world-space scale and pivot
        /// relative to a vanilla client sprite so Kaguya stands naturally behind the shop counter.
        /// Safe to call repeatedly (OnModAssetsLoaded, OnGameLoadedLate, and before creating Kaguya).
        /// </summary>
        public static void EnsurePortraitRegistered(LoadedMod loadedMod = null)
        {
            try
            {
                SpriteDict dict = SpriteDict.Instance;
                if (dict == null || dict.spriteDictionary == null)
                {
                    return;
                }

                Sprite raw = FindLoadedModSprite(Ae2.SPRITE_KAGUYA, loadedMod);
                if (raw == null || raw.texture == null)
                {
                    return;
                }

                // Compute PPU & normalized pivot from an existing vanilla client portrait so world height matches 1:1.
                float targetWorldHeight = 0f;
                Vector2 normalizedPivot = new Vector2(0.5f, 0.5f);
                foreach (KeyValuePair<string, Sprite> kv in dict.spriteDictionary)
                {
                    if (kv.Key == Ae2.SPRITE_KAGUYA || kv.Value == null)
                    {
                        continue;
                    }

                    Sprite refSprite = kv.Value;
                    if (refSprite.rect.height > 1f && refSprite.pixelsPerUnit > 0f)
                    {
                        targetWorldHeight = refSprite.rect.height / refSprite.pixelsPerUnit;
                        if (refSprite.rect.width > 1f)
                        {
                            normalizedPivot = new Vector2(
                                refSprite.pivot.x / refSprite.rect.width,
                                refSprite.pivot.y / refSprite.rect.height);
                        }

                        break;
                    }
                }

                Texture2D tex = raw.texture;
                float ppu = targetWorldHeight > 0.01f
                    ? (tex.height / targetWorldHeight)
                    : raw.pixelsPerUnit;
                if (ppu <= 0f)
                {
                    ppu = 100f;
                }

                Sprite aligned = Sprite.Create(
                    tex,
                    new Rect(0f, 0f, tex.width, tex.height),
                    normalizedPivot,
                    ppu,
                    0u,
                    SpriteMeshType.FullRect);
                aligned.name = Ae2.SPRITE_KAGUYA;
                dict.spriteDictionary[Ae2.SPRITE_KAGUYA] = aligned;
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Could not register Kaguya portrait sprite (" + ex.GetType().Name + ")");
            }
        }

        /// <summary>
        /// Ensures the nightly sleep-panel StoreService exists with the right localized name and cost
        /// (1000) whenever the Alien Technology upgrade is unlocked. Called on game load and on unlock.
        /// </summary>
        public static StoreService SyncStoreService(bool forceUnlock = false)
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                return null;
            }

            if (PlayerStore.Instance.storeService == null)
            {
                return null;
            }

            bool unlocked = forceUnlock || ModHelper.IsNetworkUpgradeUnlocked(Ae2.UPGRADE_ALIEN_TECH);
            StoreService service = StoreService.FindServiceByID(Ae2.SERVICE_KAGUYA);
            if (service == null)
            {
                if (!unlocked)
                {
                    return null;
                }

                service = CreateStoreService(unlocked: true);
                PlayerStore.Instance.storeService.Add(service);
                return service;
            }

            service.displayName = ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.SERVICE_KAGUYA_NAME_KEY);
            service.cost = Ae2.KaguyaServiceCost;
            if (unlocked && !service.unlocked)
            {
                service.unlocked = true;
                service.introduced = true;
            }

            return service;
        }

        public static StoreService CreateStoreService(bool unlocked)
        {
            return new StoreService
            {
                id = Ae2.SERVICE_KAGUYA,
                displayName = ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.SERVICE_KAGUYA_NAME_KEY),
                cost = Ae2.KaguyaServiceCost,
                unlocked = unlocked,
                introduced = unlocked,
                isUsing = false,
                totalCooldown = 0,
                currentCooldown = 0,
            };
        }

        /// <summary>Wild's Network upgrade purchase callback: unlock nightly service + queue tomorrow's visit.</summary>
        private static void OnAlienTechUnlocked()
        {
            if (PlayerStore.Instance == null)
            {
                return;
            }

            try
            {
                EnsurePortraitRegistered();
                StoreService service = SyncStoreService(forceUnlock: true);
                if (service != null)
                {
                    service.unlocked = true;
                    service.introduced = true;
                    service.currentCooldown = 0;
                }

                PlayerStore.Instance.QueueFuturClient(Ae2.CLIENT_KAGUYA, 1);
                CellStore.Log?.Log("Alien Technology unlocked: Houraisan Kaguya scheduled for tomorrow and sleep service unlocked (1000).");
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Alien Technology unlock handler failed (" + ex.GetType().Name + ")");
            }
        }

        /// <summary>Harmony postfix target for StoreClientManager.HandleServiceClient.</summary>
        public static void HandleServiceClient(StoreClientManager manager)
        {
            if (manager == null || PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                return;
            }

            try
            {
                StoreService service = StoreService.FindServiceByID(Ae2.SERVICE_KAGUYA);
                if (service != null && service.IsActive())
                {
                    EnsurePortraitRegistered();
                    manager.AddClient(CreateClient());
                }
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Kaguya service client spawn failed (" + ex.GetType().Name + ")");
            }
        }

        /// <summary>Builds the StoreClient blueprint for "&lt;Alien&gt; Houraisan Kaguya".</summary>
        public static StoreClient CreateClient()
        {
            EnsurePortraitRegistered();

            StoreClient client = new StoreClient();
            client.identifier = Ae2.CLIENT_KAGUYA;
            client.displayName = ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.CLIENT_KAGUYA_NAME_KEY);
            client.spriteName = Ae2.SPRITE_KAGUYA;
            client.clientIntent = StoreClient.ClientIntent.SELL;
            client.isBargainAvailable = false;
            ModHelper.SetClientSource(client, Ae2.MOD_ID);

            string line1 = ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.CLIENT_KAGUYA_DIALOG_1_KEY);
            string line2 = ModHelper.GetLocalized(Ae2.MOD_ID, Ae2.CLIENT_KAGUYA_DIALOG_2_KEY);

            client.mainDialogue
                .SetText(client.displayName, line1)
                .NextDialogue()
                .SetText(client.displayName, line2)
                .SetEndAction(PlaceKaguyaStockOnTable);

            client.AddBasicDialog();
            client.CompleteClientCreation();
            return client;
        }

        private static void PlaceKaguyaStockOnTable()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                return;
            }

            try
            {
                List<GameItem> owned = null;
                try
                {
                    owned = PlayerStore.Instance.FindAllItem();
                }
                catch (Exception)
                {
                    owned = null;
                }

                List<string> stock = SelectStock(owned, count => count > 0 ? RNG.GetRandomInt(0, count - 1) : 0);
                for (int i = 0; i < stock.Count; i++)
                {
                    PlayerStore.Instance.AddDirectSellingItemToTable(stock[i]);
                }

                CellStore.Log?.Log("Houraisan Kaguya stocked " + stock.Count + " AE2 item(s) on the counter.");
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Kaguya stock placement failed (" + ex.GetType().Name + ")");
            }
        }

        /// <summary>
        /// Pure stock selection logic (testable without PlayerStore). Always offers a balanced table of
        /// AE2 machines, buses (item &amp; fluid), storage cells/components, and blank patterns.
        /// </summary>
        internal static List<string> SelectStock(IReadOnlyList<GameItem> ownedItems, Func<int, int> rollIndex)
        {
            List<string> result = new List<string>();
            if (rollIndex == null)
            {
                rollIndex = count => 0;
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

            // 1. Two core AE2 machines (prioritize missing core starter pieces first).
            List<string> missingCore = new List<string>();
            if (!owned.Contains(Ae2.CONTROLLER)) missingCore.Add(Ae2.CONTROLLER);
            if (!owned.Contains(Ae2.DRIVE)) missingCore.Add(Ae2.DRIVE);
            if (!owned.Contains(Ae2.TERMINAL)) missingCore.Add(Ae2.TERMINAL);

            List<string> machinePool = new List<string>(CoreMachines);
            int machinesPicked = 0;
            while (machinesPicked < 2 && missingCore.Count > 0)
            {
                string pick = missingCore[0];
                missingCore.RemoveAt(0);
                machinePool.Remove(pick);
                result.Add(pick);
                machinesPicked++;
            }

            while (machinesPicked < 2 && machinePool.Count > 0)
            {
                int idx = SafeIndex(rollIndex(machinePool.Count), machinePool.Count);
                result.Add(machinePool[idx]);
                machinePool.RemoveAt(idx);
                machinesPicked++;
            }

            // 2. Two buses (guaranteed variety across item and fluid buses).
            List<string> busPool = new List<string>(BusStock);
            for (int i = 0; i < 2 && busPool.Count > 0; i++)
            {
                int idx = SafeIndex(rollIndex(busPool.Count), busPool.Count);
                result.Add(busPool[idx]);
                busPool.RemoveAt(idx);
            }

            // 3. Two storage cells / storage components.
            List<string> compPool = new List<string>(CellAndComponentStock);
            for (int i = 0; i < 2 && compPool.Count > 0; i++)
            {
                int idx = SafeIndex(rollIndex(compPool.Count), compPool.Count);
                result.Add(compPool[idx]);
                compPool.RemoveAt(idx);
            }

            // 4. One Blank Pattern on every visit.
            result.Add(Ae2.BLANK_PATTERN);
            return result;
        }

        private static int SafeIndex(int raw, int count)
        {
            if (count <= 0)
            {
                return 0;
            }

            int mod = raw % count;
            return mod < 0 ? mod + count : mod;
        }

        private static Sprite FindLoadedModSprite(string key, LoadedMod loadedMod)
        {
            if (string.IsNullOrEmpty(key))
            {
                return null;
            }

            try
            {
                if (loadedMod != null)
                {
                    if (loadedMod.Sprites != null && loadedMod.Sprites.TryGetValue(key, out Sprite itemSprite) && itemSprite != null)
                    {
                        return itemSprite;
                    }

                    if (loadedMod.PaperSprites != null && loadedMod.PaperSprites.TryGetValue(key, out Sprite paperSprite) && paperSprite != null)
                    {
                        return paperSprite;
                    }
                }
            }
            catch (Exception)
            {
                // Fall through to CustomUIManager lookup.
            }

            try
            {
                if (CustomUIManager.Instance != null)
                {
                    Sprite viaUi = CustomUIManager.Instance.GetModSprite(Ae2.MOD_ID, key, quiet: true);
                    if (viaUi != null)
                    {
                        return viaUi;
                    }
                }
            }
            catch (Exception)
            {
                // Ignore if CustomUIManager is not ready yet.
            }

            return null;
        }
    }
}
