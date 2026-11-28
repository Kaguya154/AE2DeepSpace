// ME Network power pool & consumption .
//
// The shop's ME network is powered by the battery slots of owned ME Controllers (ae2_deepspace.controller).
// * PowerHelper.HandlePower only runs in ship/raid turns; shop machinery draws directly from its
// own battery slot via MachineHelper.CanPower + PowerHelper.DrawPowerSource .
// * When Ae2Config.PowerEnabled is false, the network is unconditionally online and free.
// * When Ae2Config.PowerEnabled is true, the network is online iff at least one owned controller
// reports Controller.IsPowered(controller) == true.
// * Nightly upkeep (and optional operation draws) scale with Ae2Config.UsageMultiplier and deduct
// across powered controllers deterministically by uniqueId without leaving partial drains on failure.
// * Never caches GameItem or GameInventory references.
using System;
using System.Collections.Generic;
using System.Globalization;
using AE2DeepSpace.Items;

namespace AE2DeepSpace.Core
{
    public sealed class NetworkPowerStatus
    {
        public bool Online;
        public bool PowerEnabled;
        public int ControllerCount;
        public int PoweredControllers;
        public int AvailableEnergy;
        public int MaxEnergy;
        public bool HasExoticSource;
    }

    public static class NetworkPower
    {
        /// <summary>Evaluates the current network power status from a candidate item scan.</summary>
        public static NetworkPowerStatus Evaluate(IReadOnlyList<GameItem> candidates)
        {
            NetworkPowerStatus status = new NetworkPowerStatus
            {
                PowerEnabled = Ae2Config.PowerEnabled,
                Online = !Ae2Config.PowerEnabled,
            };

            if (candidates == null)
            {
                return status;
            }

            HashSet<int> seen = new HashSet<int>();
            for (int i = 0; i < candidates.Count; i++)
            {
                GameItem item = candidates[i];
                if (item == null)
                {
                    continue;
                }

                try
                {
                    if (!item.IsTag(Ae2.AE2_CONTROLLER_TAG) || !GeneralHelper.IsItemOwned(item))
                    {
                        continue;
                    }

                    int uid = item.uniqueId;
                    if (uid != 0 && !seen.Add(uid))
                    {
                        continue;
                    }

                    status.ControllerCount++;
                    if (Controller.IsPowered(item))
                    {
                        status.PoweredControllers++;
                        if (Controller.TryGetBatteryCharge(item, out int energy, out int maxEnergy))
                        {
                            long sumE = (long)status.AvailableEnergy + Math.Max(0, energy);
                            long sumM = (long)status.MaxEnergy + Math.Max(0, maxEnergy);
                            status.AvailableEnergy = sumE > int.MaxValue ? int.MaxValue : (int)sumE;
                            status.MaxEnergy = sumM > int.MaxValue ? int.MaxValue : (int)sumM;
                        }
                        else
                        {
                            status.HasExoticSource = true;
                        }
                    }
                }
                catch (Exception)
                {
                    // Skip destroyed items mid-scan.
                }
            }

            if (status.PowerEnabled)
            {
                status.Online = status.PoweredControllers > 0;
            }

            return status;
        }

        /// <summary>Evaluates power status by scanning the live shop. Safe when no save is loaded.</summary>
        public static NetworkPowerStatus EvaluateLive()
        {
            if (!Ae2Config.PowerEnabled)
            {
                return new NetworkPowerStatus { Online = true, PowerEnabled = false };
            }

            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                return new NetworkPowerStatus { Online = false, PowerEnabled = true };
            }

            try
            {
                return Evaluate(PlayerStore.Instance.FindAllItem());
            }
            catch (Exception)
            {
                return new NetworkPowerStatus { Online = false, PowerEnabled = true };
            }
        }

        /// <summary>Fast online check for ticks and UI.</summary>
        public static bool IsOnline(IReadOnlyList<GameItem> candidates)
        {
            if (!Ae2Config.PowerEnabled)
            {
                return true;
            }

            return Evaluate(candidates).Online;
        }

        /// <summary>
        /// Computes nightly upkeep cost from active AE2 parts in the shop (drives, buses, providers,
        /// crafting parts), scaled by Ae2Config.UsageMultiplier.
        /// </summary>
        public static int ComputeNightlyUpkeep(IReadOnlyList<GameItem> candidates)
        {
            if (!Ae2Config.PowerEnabled || candidates == null)
            {
                return 0;
            }

            int activeParts = 0;
            for (int i = 0; i < candidates.Count; i++)
            {
                GameItem item = candidates[i];
                if (item == null)
                {
                    continue;
                }

                try
                {
                    if (!item.IsTag(Ae2.AE2_PART_TAG) || !GeneralHelper.IsItemOwned(item))
                    {
                        continue;
                    }

                    if (item.IsTag(Ae2.AE2_DRIVE_TAG) ||
                        item.IsTag(Ae2.AE2_STORAGE_BUS_TAG) ||
                        item.IsTag(Ae2.AE2_IMPORT_BUS_TAG) ||
                        item.IsTag(Ae2.AE2_EXPORT_BUS_TAG) ||
                        item.IsTag(Ae2.AE2_FLUID_IMPORT_BUS_TAG) ||
                        item.IsTag(Ae2.AE2_FLUID_EXPORT_BUS_TAG) ||
                        item.IsTag(Ae2.AE2_PROVIDER_TAG) ||
                        item.IsTag(Ae2.AE2_CRAFTING_UNIT_TAG) ||
                        item.IsTag(Ae2.AE2_ACCELERATOR_TAG))
                    {
                        activeParts++;
                    }
                }
                catch (Exception)
                {
                    // Skip destroyed item.
                }
            }

            if (activeParts <= 0)
            {
                return 0;
            }

            // Gentle, predictable nightly cost: 1 base + 1 per 4 active network parts, scaled by config.
            int baseCost = 1 + (activeParts / 4);
            float mult = Ae2Config.UsageMultiplier;
            if (mult <= 0f)
            {
                return 0;
            }

            int scaled = (int)Math.Ceiling(baseCost * mult);
            return Math.Max(0, scaled);
        }

        /// <summary>
        /// Attempts to draw <paramref name="amount"/> energy from powered controllers in deterministic
        /// uniqueId order. Atomic for plain batteries: verifies total energy >= amount before drawing.
        /// Returns true when power is disabled, amount == 0 (and network online), or energy was drawn.
        /// </summary>
        public static bool TryConsume(IReadOnlyList<GameItem> candidates, int amount, ModLog log)
        {
            if (!Ae2Config.PowerEnabled)
            {
                return true;
            }

            if (candidates == null)
            {
                return false;
            }

            List<GameItem> controllers = new List<GameItem>();
            HashSet<int> seen = new HashSet<int>();
            for (int i = 0; i < candidates.Count; i++)
            {
                GameItem item = candidates[i];
                if (item == null)
                {
                    continue;
                }

                try
                {
                    if (!item.IsTag(Ae2.AE2_CONTROLLER_TAG) || !GeneralHelper.IsItemOwned(item))
                    {
                        continue;
                    }

                    int uid = item.uniqueId;
                    if (uid != 0 && !seen.Add(uid))
                    {
                        continue;
                    }

                    if (Controller.IsPowered(item))
                    {
                        controllers.Add(item);
                    }
                }
                catch (Exception)
                {
                    // Skip destroyed item.
                }
            }

            if (controllers.Count == 0)
            {
                return false;
            }

            if (amount <= 0)
            {
                return true;
            }

            controllers.Sort((a, b) => SafeUid(a).CompareTo(SafeUid(b)));

            // Pass 1: exotic sources (converters / hypertech) handle full draw directly.
            for (int i = 0; i < controllers.Count; i++)
            {
                if (!Controller.TryGetBatterySlot(controllers[i], out GameSlotInventory slot) ||
                    slot == null || slot.childItem == null)
                {
                    continue;
                }

                GameItem source = slot.childItem;
                try
                {
                    if (CurrentConverterHelper.IsCurrentConverter(source) ||
                        HypertechBatteryHelper.IsHypertechBattery(source))
                    {
                        if (PowerHelper.CanDrawPowerSource(source, amount) &&
                            PowerHelper.DrawPowerSource(source, amount))
                        {
                            Controller.NotifyPowerChanged();
                            return true;
                        }
                    }
                }
                catch (Exception)
                {
                    // Try next controller.
                }
            }

            // Pass 2: sum available plain battery energy so we never partially drain on shortfall.
            long totalPlain = 0L;
            List<(GameItem Source, int Energy)> plainSources = new List<(GameItem, int)>();
            for (int i = 0; i < controllers.Count; i++)
            {
                if (!Controller.TryGetBatterySlot(controllers[i], out GameSlotInventory slot) ||
                    slot == null || slot.childItem == null)
                {
                    continue;
                }

                if (Controller.TryGetBatteryCharge(controllers[i], out int energy, out _) && energy > 0)
                {
                    totalPlain += energy;
                    plainSources.Add((slot.childItem, energy));
                }
            }

            if (totalPlain < amount)
            {
                log?.Warning("ME Network offline: need " + amount.ToString(CultureInfo.InvariantCulture) +
                    " energy, available " + totalPlain.ToString(CultureInfo.InvariantCulture));
                return false;
            }

            int remaining = amount;
            for (int i = 0; i < plainSources.Count && remaining > 0; i++)
            {
                int take = Math.Min(remaining, plainSources[i].Energy);
                try
                {
                    if (PowerHelper.DrawPowerSource(plainSources[i].Source, take))
                    {
                        remaining -= take;
                    }
                }
                catch (Exception)
                {
                    // Continue with remaining batteries.
                }
            }

            Controller.NotifyPowerChanged();
            return remaining <= 0;
        }

        private static int SafeUid(GameItem item)
        {
            try
            {
                return item != null ? item.uniqueId : 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }
    }
}
