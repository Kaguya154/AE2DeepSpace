// the ME Controller: a 2x2 machine with one battery slot and a status label.
//
// The controller is a native content-window machine (like the drive), so the base game opens its
// window itself: ItemMouseDoubleClickHandler.ClickAction
// calls OpenContentAction (215683) whenever item.contentWindow is non-null. The factory therefore
// leaves onActivateSlotItemFunc unset for this kind (Items/ItemFactory.cs).
//
// Power state. The window's battery slot is created by MachineHelper.SetupBatterySlot (51209), which
// installs the base-game `power_source_item` predicate and the battery fade art. "Powered" means:
// MachineHelper.CanPower(controller, slot) (51267)
// > PowerHelper.CanDrawPowerSource(slot.childItem, usage) (58113)
// > `power_source_item_energy - amount >= 0` (58132-58139)
// The controller is initialized with MachineryHelper.InitMachinery(controller, 0) (52192), exactly as
// the task specifies, so its drawn power is 0. CanDrawPowerSource(anySource, 0) is true even for an
// empty source, so a plain `power_source_item` must additionally report energy > 0 to count as
// usable power. Converters/hypertech supplies are delegated entirely to CanPower.
//
// Animation. ONE shared ticker (no per-item coroutines) runs on ModHelper.StartCoroutine (232325)
// with a real-time 0.12 s interval (48 interpolated frames, full cycle 5.76 s). The coroutine is an
// indefinite while loop that re-schedules itself until OnDisable, not an event-only refresh. Each tick
// performs exactly one PlayerStore.Instance.FindAllItem pass (99050), filters AE2_CONTROLLER_TAG
// items and sets the shared frame sprite only when the item is not already on that sprite. The sprite
// swap uses SetSpriteQuick (199163) -> ((GameItemElement)this).ValidatePartialSprite (201670), which
// resolves the mod sprite and updates the item's background/fakeBackground images in the same tick
// without waiting for an inventory operation. The ticker is skipped while SaveManager.IsDecoding or
// before a save exists, and it never retains a GameItem/GameInventory in a static field.
//
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using AE2DeepSpace.Core;
using UnityEngine;

namespace AE2DeepSpace.Items
{
    public static class Controller
    {
        public const int FrameCount = 48;

        /// <summary>Item sprite key while the controller has no usable power.</summary>
        public const string OffSpriteKey = "ae2_controller_off";

        /// <summary>Prefix of the 48 smooth frame keys (ae2_controller_p00 .. ae2_controller_p47).</summary>
        public const string FrameSpritePrefix = "ae2_controller_p";

        // 48 interpolated frames at 0.12 s = a 5.76 s full colour cycle. ONE ticker for every
        // controller in the shop; no per-item coroutine. When no powered controller exists in the
        // shop, back off the FindAllItem scan so an idle shop doesn't scan 8+ times per second.
        public const float FrameIntervalSeconds = 0.12f;
        private const float UnpoweredScanIntervalSeconds = 0.5f;
        private const float IdleScanIntervalSeconds = 2.0f;

        private const string PowerSourceTag = "power_source_item";
        private const string PowerSourceEnergyTag = "power_source_item_energy";
        private const string PowerSourceMaxEnergyTag = "power_source_item_max_energy";

        // Static strings only (no GameItem/GameInventory reference is ever retained).
        private static readonly string[] FrameSprites = BuildFrameSprites();

        private static bool tickerEnabled;
        private static bool tickerRunning;
        private static int tickerGeneration;
        private static int tickerFrame;
        private static float currentIntervalSeconds = FrameIntervalSeconds;

        // content window

        /// <summary>
        /// Builds and attaches the controller content window: status label, battery label and one
        /// battery slot. Runs during main-menu item-directory init, so it must not touch PlayerStore.
        /// The battery slot is attached at GridPixelElement (0, 1) so the base-game
        /// MachineHelper.GetBatterySlot (51301 -> GetBodyStorage(index 0, row 1)) finds it.
        /// </summary>
        public static void AttachContentWindow(GameItem controller)
        {
            if (controller == null)
            {
                return;
            }

            if (controller.contentWindow != null)
            {
                return;
            }

            PixelWindow window = new PixelWindow(true);
            GridPixelElement layout = new GridPixelElement(2, 2, isCentered: true);
            GameSlotInventory batterySlot = new GameSlotInventory();

            TagElement statusLabel = new TagElement().SetText(StatusLine(controller));
            TagElement batteryLabel = new TagElement().SetText(L(Ae2.UI_CONTROLLER_WINDOW_BATTERY_LABEL_KEY));

            layout.Attach(statusLabel, 0, 0, minimumWidth: 20, minimumHeight: 20);
            layout.Attach(batteryLabel, 1, 0, minimumWidth: 20, minimumHeight: 20);
            layout.Attach(batterySlot, 0, 1, minimumWidth: 20, minimumHeight: 20);
            window.Attach(layout);

            // binds the window to the item and calls window.AddParent(item).
            controller.SetContentWindow(window);

            // MACHINE_RECHARGABLE_TAG, power_source_item filter, battery art and
            // insert/remove sounds.
            MachineHelper.SetupBatterySlot(batterySlot, controller);

            // Recompute the status label from the slot's contents. The closure is owned by the item's
            // own inventory graph (never a static), so it cannot keep items alive across scenes.
            batterySlot.onSlotAddItemEndFunc += (item, inventory, slot) =>
            {
                statusLabel.SetText(StatusLine(controller));
                NotifyPowerChanged();
            };
            batterySlot.onSlotRemoveItemEndFunc += (item, inventory, slot) =>
            {
                statusLabel.SetText(StatusLine(controller));
                NotifyPowerChanged();
            };

            // Start from the verified saved state (a factory-fresh controller has no battery).
            statusLabel.SetText(StatusLine(controller));

            // tags the controller as machinery with 0 idle draw.
            MachineryHelper.InitMachinery(controller, 0);

            // The factory already selected the off sprite; this is a cheap no-op when it matches.
            ApplySprite(controller, false);
        }

        // power state

        /// <summary>
        /// True when the battery slot holds a usable power source. See the file header for the exact
        /// base-game call chain; a 0-draw machine still needs a non-empty plain power source.
        /// </summary>
        public static bool IsPowered(GameItem controller)
        {
            if (!TryGetBatterySlot(controller, out GameSlotInventory slot) || slot == null)
            {
                return false;
            }

            GameItem source = null;
            try
            {
                source = slot.childItem;
            }
            catch (Exception)
            {
                return false;
            }

            if (source == null)
            {
                return false;
            }

            try
            {
                // 51267: MachineHelper.CanPower(machine, batterySlot) -> PowerHelper.CanDrawPowerSource.
                if (!MachineHelper.CanPower(controller, slot))
                {
                    return false;
                }

                // The controller's drawn power is 0 (InitMachinery(controller, 0)), so CanDrawPowerSource
                // accepts a 0-energy power_source_item. Require actual charge only for a *plain* power
                // source: CurrentConverterHelper.InitCurrentConverter (36990) and
                // HypertechBatteryHelper.InitHypertechBattery (44504) also call InitPowerSourceItem with
                // energy 0, but CanDrawPowerSource already delegated them to their own supply checks
                // (58087-58097). Their 0 `power_source_item_energy` must not veto that result.
                if (source.IsTag(PowerSourceTag) &&
                    !CurrentConverterHelper.IsCurrentConverter(source) &&
                    !HypertechBatteryHelper.IsHypertechBattery(source))
                {
                    return source.GetTagReadonly(PowerSourceEnergyTag).GetInt() > 0;
                }

                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Battery charge for the tooltip; false when the slot is empty or not a plain source.</summary>
        public static bool TryGetBatteryCharge(GameItem controller, out int energy, out int maxEnergy)
        {
            energy = 0;
            maxEnergy = 0;

            if (!TryGetBatterySlot(controller, out GameSlotInventory slot) || slot == null)
            {
                return false;
            }

            GameItem source = null;
            try
            {
                source = slot.childItem;
                if (source == null || !source.IsTag(PowerSourceTag))
                {
                    return false;
                }

                // Converters/hypertech cells keep a 0/0 placeholder in the plain energy tags; their
                // real output lives elsewhere, so do not report a misleading 0/0 charge.
                if (CurrentConverterHelper.IsCurrentConverter(source) ||
                    HypertechBatteryHelper.IsHypertechBattery(source))
                {
                    return false;
                }

                energy = source.GetTagReadonly(PowerSourceEnergyTag).GetInt();
                maxEnergy = source.GetTagReadonly(PowerSourceMaxEnergyTag).GetInt();
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>True when the battery slot holds any power source item (plain or exotic).</summary>
        public static bool HasBattery(GameItem controller)
        {
            if (!TryGetBatterySlot(controller, out GameSlotInventory slot) || slot == null)
            {
                return false;
            }

            try
            {
                return slot.childItem != null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool TryGetBatterySlot(GameItem controller, out GameSlotInventory slot)
        {
            slot = null;
            if (controller == null || controller.contentWindow == null)
            {
                return false;
            }

            // 51301: standard machinery layout lookup (battery at grid element (0, 1)).
            try
            {
                slot = MachineHelper.GetBatterySlot(controller);
            }
            catch (Exception)
            {
                slot = null;
            }

            if (slot != null)
            {
                return true;
            }

            // Fallback for a window that is not the standard grid: the controller has exactly one
            // GameSlotInventory, so the first one found is the battery slot.
            try
            {
                List<GameSlotInventory> slots = GraphUtils.FindAllChildrenType<GameSlotInventory>(controller);
                if (slots != null && slots.Count > 0)
                {
                    slot = slots[0];
                }
            }
            catch (Exception)
            {
                slot = null;
            }

            return slot != null;
        }

        // tooltip

        /// <summary>Powered/unpowered plus battery charge. Counts only; no payload tag is printed.</summary>
        public static void AppendTooltip(RichTextBuilder builder, GameItem controller)
        {
            if (builder == null || controller == null)
            {
                return;
            }

            builder.AddLine(L(Ae2.UI_CONTROLLER_TOOLTIP_STATUS_KEY,
                L(IsPowered(controller) ? Ae2.UI_CONTROLLER_STATUS_POWERED_KEY : Ae2.UI_CONTROLLER_STATUS_UNPOWERED_KEY)));

            if (TryGetBatteryCharge(controller, out int energy, out int maxEnergy))
            {
                builder.AddLine(L(Ae2.UI_CONTROLLER_TOOLTIP_CHARGE_KEY,
                    energy.ToString("N0", CultureInfo.InvariantCulture),
                    maxEnergy.ToString("N0", CultureInfo.InvariantCulture)));
            }
            else if (!HasBattery(controller))
            {
                builder.AddLine(L(Ae2.UI_CONTROLLER_TOOLTIP_NO_BATTERY_KEY));
            }
            // An exotic source (converter/hypertech cell) is powered but has no plain charge to show.
        }

        // shared animation ticker

        /// <summary>
        /// Starts the single shared ticker. Idempotent; safe to call on every game load. The coroutine
        /// holds no item reference while suspended.
        /// </summary>
        public static void StartTicker()
        {
            if (tickerEnabled)
            {
                return;
            }

            tickerEnabled = true;
            tickerRunning = true;
            int generation = ++tickerGeneration;

            try
            {
                // 232325: the mod loader owns the coroutine and stops it on mod disable.
                ModHelper.StartCoroutine(Ae2.MOD_ID, TickLoop(generation));
            }
            catch (Exception)
            {
                tickerEnabled = false;
                tickerRunning = false;
            }
        }

        /// <summary>Stops the shared ticker; the queued coroutine exits on its next resume.</summary>
        public static void StopTicker()
        {
            tickerEnabled = false;
            tickerRunning = false;
            tickerGeneration++;
            currentIntervalSeconds = FrameIntervalSeconds;
        }

        /// <summary>Wakes the animation ticker back to 0.12 s when a battery or controller changes.</summary>
        public static void NotifyPowerChanged()
        {
            currentIntervalSeconds = FrameIntervalSeconds;
        }

        internal static bool TickerRunning => tickerRunning;

        internal static int CurrentFrame => tickerFrame;

        private static IEnumerator TickLoop(int generation)
        {
            // Indefinite loop: every iteration yields for one real-time frame interval and then
            // re-schedules itself. It only exits when StopTicker/OnDisable bumps the generation, so the
            // lights keep animating without any inventory event.
            while (tickerEnabled && generation == tickerGeneration)
            {
                // Real time: the shop's own time scale must not freeze the lights.
                yield return new WaitForSecondsRealtime(currentIntervalSeconds);

                if (!tickerEnabled || generation != tickerGeneration)
                {
                    break;
                }

                // Read guards (the task requires both): never scan during a save decode and never
                // before a save is loaded.
                if (SaveManager.IsDecoding || PlayerStore.Instance == null)
                {
                    continue;
                }

                TickOnce();
            }

            if (generation == tickerGeneration)
            {
                tickerRunning = false;
            }
        }

        /// <summary>
        /// One tick: advance the shared frame and apply it to every live controller using exactly one
        /// PlayerStore.Instance.FindAllItem pass. Never called per frame.
        /// </summary>
        internal static void TickOnce()
        {
            tickerFrame = (tickerFrame + 1) % FrameCount;

            IReadOnlyList<GameItem> items = null;
            try
            {
                items = PlayerStore.Instance.FindAllItem();
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Controller animation scan failed (" + ex.GetType().Name + ")");
                return;
            }

            ApplyFrame(items, tickerFrame, out int controllerCount, out int poweredCount);
            if (poweredCount > 0)
            {
                currentIntervalSeconds = FrameIntervalSeconds;
            }
            else if (controllerCount > 0)
            {
                currentIntervalSeconds = UnpoweredScanIntervalSeconds;
            }
            else
            {
                currentIntervalSeconds = IdleScanIntervalSeconds;
            }
        }

        /// <summary>
        /// Applies one animation frame to a controller list and returns how many sprites changed.
        /// Exposed to the self-test so it can drive a fixture controller without waiting 0.12 s; it
        /// allocates nothing and keeps no references.
        /// </summary>
        internal static int ApplyFrame(IReadOnlyList<GameItem> controllers, int frame)
        {
            return ApplyFrame(controllers, frame, out _, out _);
        }

        private static int ApplyFrame(IReadOnlyList<GameItem> controllers, int frame,
            out int controllerCount, out int poweredCount)
        {
            controllerCount = 0;
            poweredCount = 0;
            if (controllers == null)
            {
                return 0;
            }

            int index = frame % FrameCount;
            if (index < 0)
            {
                index += FrameCount;
            }

            int updated = 0;
            foreach (GameItem item in controllers)
            {
                if (item == null)
                {
                    continue;
                }

                try
                {
                    if (!item.IsTag(Ae2.AE2_CONTROLLER_TAG))
                    {
                        continue;
                    }

                    controllerCount++;
                    bool powered = IsPowered(item);
                    if (powered)
                    {
                        poweredCount++;
                    }

                    if (ApplySprite(item, powered, index))
                    {
                        updated++;
                    }
                }
                catch (Exception)
                {
                    // A GameItem destroyed mid-scan throws MissingReferenceException; skip it.
                }
            }

            return updated;
        }

        private static bool ApplySprite(GameItem controller, bool powered)
        {
            return ApplySprite(controller, powered, tickerFrame);
        }

        private static bool ApplySprite(GameItem controller, bool powered, int frame)
        {
            string key = powered ? FrameSpriteKey(frame) : OffSpriteKey;

            try
            {
                if (controller.useSpriteFromMod &&
                    string.Equals(controller.spriteAtlasPath, Ae2.MOD_ID, StringComparison.Ordinal) &&
                    string.Equals(controller.spritePath, key, StringComparison.Ordinal))
                {
                    return false;
                }

                // 199163: sprite-only swap with an immediate partial validation. SetSpriteQuick calls
                // ((GameItemElement)this).ValidatePartialSprite (201670) -> ResolveSpriteByName
                // (201650), so the visible background updates in this tick instead of waiting for the
                // next inventory operation. The 2x2 shape derived at creation is preserved.
                controller.useSpriteFromMod = true;
                controller.SetSpriteQuick(Ae2.MOD_ID, key);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Sprite key for one powered animation frame (wraps around).</summary>
        public static string FrameSpriteKey(int frame)
        {
            int index = frame % FrameCount;
            if (index < 0)
            {
                index += FrameCount;
            }

            return FrameSprites[index];
        }

        private static string[] BuildFrameSprites()
        {
            string[] keys = new string[FrameCount];
            for (int i = 0; i < FrameCount; i++)
            {
                // Two digits: p00..p47. The art generator writes the same names.
                keys[i] = FrameSpritePrefix + i.ToString("D2", CultureInfo.InvariantCulture);
            }

            return keys;
        }

        private static string StatusLine(GameItem controller)
        {
            string state = L(IsPowered(controller)
                ? Ae2.UI_CONTROLLER_STATUS_POWERED_KEY
                : Ae2.UI_CONTROLLER_STATUS_UNPOWERED_KEY);
            return L(Ae2.UI_CONTROLLER_STATUS_FORMAT_KEY, state);
        }

        private static string L(string key, params object[] args)
        {
            // localization is loaded before the item-directory hook runs.
            return ModHelper.GetLocalized(Ae2.MOD_ID, key, args);
        }
    }
}
