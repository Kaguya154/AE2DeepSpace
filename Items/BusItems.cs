// import/export bus item behaviour and their native Configure menu action.
//
// Activation ("激活" in the item context menu / double-click) is the bus action:
// * import bus: rebuild the sink bindings and sweep its target container into AE;
// * export bus: push its configured filters into the target now.
// The game reaches onActivateSlotItemFunc through the item context menu's Activate button
// (ItemContextHandler 214737; canActivate 214958; handler 215191-215196; label 215098/215110),
// double-click ClickAction (215666-215669), and the select/click path (218102-218106). May/Can are
// checked first (199714 / 199741) and ActivateSlotItem invokes the callback (199770).
//
// Configuration is NOT activation. The item carries GeneralHelper.CONFIGURE_TAG (38440) and an
// onConfigureSlotItemFunc, exactly like the base game's outlet hopper (40762-40773). Inside a
// container, MayConfigureSlotItem (199682) then makes the context menu show its native Configure
// button (214959-214961, 215198-215201); pressing it calls ConfigureSlotItem (199704), which
// invokes our callback. The config UI is BusWindow, already a CustomUI paper-layer window, so the
// menu action opens it directly — no PixelWindow is involved and no Configure entry can be hidden
// behind the ME terminal (BusWindow.Build calls CustomUIBuilder.Show -> CustomUIWindow.Show ->
// BringToFront, 150261-150271 / 150348-150354).
//
using System;
using System.Collections.Generic;
using AE2DeepSpace.Core;

namespace AE2DeepSpace.Items
{
    public static class ImportBus
    {
        /// <summary>Menu/double-click activation: sweep the bound container into AE now.</summary>
        public static void Activate(GameItem bus)
        {
            if (bus == null || !NightlyTick.CanRunNow())
            {
                return;
            }

            List<GameItem> candidates = FindAll();
            if (candidates == null)
            {
                return;
            }

            // Install/refresh the event sink before sweeping so later automatic insertions are caught.
            ImportBusInterceptor.RebuildBindings(candidates);

            NetworkStorage network = NetworkStorage.Current;
            network.RebuildFrom(candidates);
            int moved = BusLogic.RunImportBus(network, bus, candidates, CellStore.Log);
            network.Invalidate();

            CellStore.Log?.Log("Import bus #" + SafeUniqueId(bus) +
                " activated: moved " + moved + " units into the network");
        }

        internal static List<GameItem> FindAll()
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                return null;
            }

            try
            {
                return PlayerStore.Instance.FindAllItem();
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal static int SafeUniqueId(GameItem item)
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

    public static class ExportBus
    {
        /// <summary>Push the configured marks/filters to the target now.</summary>
        public static void Activate(GameItem bus)
        {
            if (bus == null || !NightlyTick.CanRunNow())
            {
                return;
            }

            List<GameItem> candidates = ImportBus.FindAll();
            if (candidates == null)
            {
                return;
            }

            NetworkStorage network = NetworkStorage.Current;
            network.RebuildFrom(candidates);
            int moved = BusLogic.RunExportBus(network, bus, candidates, CellStore.Log,
                out int returned);
            network.Invalidate();

            CellStore.Log?.Log("Export bus #" + ImportBus.SafeUniqueId(bus) +
                " activated: moved " + moved + " units to the target, returned " + returned);
        }
    }

    public static class FluidImportBus
    {
        /// <summary>Pull fluid from the bound container(s) into the ME network now.</summary>
        public static long Activate(GameItem bus)
        {
            if (bus == null || !NightlyTick.CanRunNow())
            {
                return 0L;
            }

            List<GameItem> candidates = ImportBus.FindAll();
            if (candidates == null)
            {
                return 0L;
            }

            NetworkStorage network = NetworkStorage.Current;
            network.RebuildFrom(candidates);
            long movedUL = BusLogic.RunFluidImportBus(network, bus, candidates, CellStore.Log);
            network.Invalidate();

            if (movedUL > 0L)
            {
                UI.TerminalWindow.RefreshIfOpen();
            }

            CellStore.Log?.Log("Fluid import bus #" + ImportBus.SafeUniqueId(bus) +
                " activated: moved " + movedUL + " uL into the network");
            return movedUL;
        }

        /// <summary>
        /// Direct drag-use on ANY owned fluid container (WaterHelper.LIQUID_CONTAINER_TAG): binds the
        /// fluid container as this bus's target, pulls fluid into the ME network immediately, and
        /// ensures the 1-second continuous ticker is running.
        /// </summary>
        public static void UseOnFluidContainer(GameItem bus, GameItem fluidContainer)
        {
            if (bus == null || fluidContainer == null || !NightlyTick.CanRunNow())
            {
                return;
            }

            try
            {
                if (!fluidContainer.IsTag(WaterHelper.LIQUID_CONTAINER_TAG) ||
                    !GeneralHelper.IsItemOwned(fluidContainer) ||
                    fluidContainer.IsTag(Ae2.AE2_PART_TAG))
                {
                    return;
                }

                int targetUid = fluidContainer.uniqueId;
                if (targetUid == 0)
                {
                    return;
                }

                BusConfig config = BusConfigCodec.Read(bus);
                config.target = TargetResolver.ItemTarget(targetUid);
                BusConfigCodec.Write(bus, config);
                BusTicker.Start();

                long movedUL = Activate(bus);
                CellStore.Log?.Log("Fluid import bus #" + ImportBus.SafeUniqueId(bus) +
                    " targeted liquid container #" + targetUid + " (moved " + (movedUL / 1000L) + " mL)");
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Fluid import bus target use failed (" + ex.GetType().Name + ")");
            }
        }
    }

    public static class FluidExportBus
    {
        /// <summary>Push marked fluids from the ME network into the bound container(s) now.</summary>
        public static long Activate(GameItem bus)
        {
            if (bus == null || !NightlyTick.CanRunNow())
            {
                return 0L;
            }

            List<GameItem> candidates = ImportBus.FindAll();
            if (candidates == null)
            {
                return 0L;
            }

            NetworkStorage network = NetworkStorage.Current;
            network.RebuildFrom(candidates);
            long movedUL = BusLogic.RunFluidExportBus(network, bus, candidates, CellStore.Log);
            network.Invalidate();

            if (movedUL > 0L)
            {
                UI.TerminalWindow.RefreshIfOpen();
            }

            CellStore.Log?.Log("Fluid export bus #" + ImportBus.SafeUniqueId(bus) +
                " activated: moved " + movedUL + " uL to the target");
            return movedUL;
        }

        /// <summary>Direct drag-use on ANY owned fluid container: binds it as export target and runs once.</summary>
        public static void UseOnFluidContainer(GameItem bus, GameItem fluidContainer)
        {
            if (bus == null || fluidContainer == null || !NightlyTick.CanRunNow())
            {
                return;
            }

            try
            {
                if (!fluidContainer.IsTag(WaterHelper.LIQUID_CONTAINER_TAG) ||
                    !GeneralHelper.IsItemOwned(fluidContainer) ||
                    fluidContainer.IsTag(Ae2.AE2_PART_TAG))
                {
                    return;
                }

                int targetUid = fluidContainer.uniqueId;
                if (targetUid == 0)
                {
                    return;
                }

                BusConfig config = BusConfigCodec.Read(bus);
                config.target = TargetResolver.ItemTarget(targetUid);
                BusConfigCodec.Write(bus, config);
                BusTicker.Start();

                long movedUL = Activate(bus);
                CellStore.Log?.Log("Fluid export bus #" + ImportBus.SafeUniqueId(bus) +
                    " targeted liquid container #" + targetUid + " (moved " + (movedUL / 1000L) + " mL)");
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Fluid export bus target use failed (" + ex.GetType().Name + ")");
            }
        }
    }

    /// <summary>
    /// Gives every bus kind the native Configure context-menu action. This is the same wiring the
    /// base game's outlet hopper uses (EnableTag("CONFIGURE_TAG") + onConfigureSlotItemFunc,
    /// 40762-40773): the menu's Configure button invokes ConfigureSlotItem, which opens BusWindow.
    /// </summary>
    public static class BusConfigure
    {
        // Diagnostics only: uniqueId-derived keys (never GameItem references), one line per bus per
        // stage. A bus created outside an inventory has parentInventory == null, so MayConfigure is
        // false at creation by design; the slot-add stage logs the real state once it is placed.
        private static readonly HashSet<long> diagnosed = new HashSet<long>();

        // Static handler (not a per-item closure) so Attach can be idempotent: the load-time sweep
        // may call it again for an item whose factory callback is already chained.
        private static readonly Action<GameItem, GameInventory, SlotMarker> SlotAddHandler =
            OnBusSlotAdd;

        /// <summary>
        /// Load-time repair for saves created before the Configure action existed. Scans once and
        /// attaches the tag/callback where missing. Never touches AE or inventories.
        /// </summary>
        public static int EnsureAll(ModLog log)
        {
            if (PlayerStore.Instance == null || SaveManager.IsDecoding)
            {
                return 0;
            }

            int ensured = 0;
            try
            {
                List<GameItem> all = PlayerStore.Instance.FindAllItem();
                if (all == null)
                {
                    return 0;
                }

                foreach (GameItem item in all)
                {
                    if (!TryKind(item, out BusKind kind))
                    {
                        continue;
                    }

                    Attach(item, kind);
                    ensured++;
                }
            }
            catch (Exception ex)
            {
                log?.Warning("Bus Configure load sweep failed (" + ex.GetType().Name + ")");
            }

            if (ensured > 0)
            {
                log?.Log("Bus Configure action ensured on " + ensured + " bus item(s)");
            }

            return ensured;
        }

        public static void Attach(GameItem bus, BusKind kind)
        {
            if (bus == null)
            {
                return;
            }

            try
            {
                // 38440 GeneralHelper.CONFIGURE_TAG; 199682 MayConfigureSlotItem requires it.
                bus.EnableTag(GeneralHelper.CONFIGURE_TAG);

                // 202704 property; 199704-199712 ConfigureSlotItem invokes it. BusWindow is already
                // a CustomUI paper-layer window, so this path has no native/PixelWindow layering.
                bus.onConfigureSlotItemFunc = (gameItem, inventory, slot) =>
                    UI.BusWindow.Open(gameItem, kind);

                // The outlet hopper also re-enables its tag whenever the item is slotted (40767).
                // The static handler diagnoses the post-placement state (parentInventory is set by
                // then, so MayConfigureSlotItem/CanConfigureSlotItem reflect what the menu will see).
                if (!ContainsSlotAdd(bus.onSlotAddItemFunc))
                {
                    bus.onSlotAddItemFunc =
                        (Action<GameItem, GameInventory, SlotMarker>)Delegate.Combine(
                            bus.onSlotAddItemFunc, SlotAddHandler);
                }

                Diagnose(bus, kind, "created", false);
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Could not attach the bus Configure action (" +
                    ex.GetType().Name + ")");
            }
        }

        private static void OnBusSlotAdd(GameItem item, GameInventory inventory, SlotMarker slot)
        {
            if (item == null)
            {
                return;
            }

            try
            {
                item.EnableTag(GeneralHelper.CONFIGURE_TAG);
            }
            catch (Exception)
            {
                // Diagnose below reports the state; never break a game insert path.
            }

            Diagnose(item, KindOf(item), "slot-add", true);
        }

        private static bool ContainsSlotAdd(Action<GameItem, GameInventory, SlotMarker> chain)
        {
            if (chain == null)
            {
                return false;
            }

            Delegate[] entries = chain.GetInvocationList();
            for (int i = 0; i < entries.Length; i++)
            {
                if (entries[i] != null && entries[i].Equals(SlotAddHandler))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryKind(GameItem item, out BusKind kind)
        {
            kind = BusKind.Storage;
            if (item == null)
            {
                return false;
            }

            try
            {
                if (item.IsTag(Ae2.AE2_STORAGE_BUS_TAG))
                {
                    kind = BusKind.Storage;
                    return true;
                }

                if (item.IsTag(Ae2.AE2_IMPORT_BUS_TAG))
                {
                    kind = BusKind.Import;
                    return true;
                }

                if (item.IsTag(Ae2.AE2_EXPORT_BUS_TAG))
                {
                    kind = BusKind.Export;
                    return true;
                }

                if (item.IsTag(Ae2.AE2_FLUID_IMPORT_BUS_TAG))
                {
                    kind = BusKind.FluidImport;
                    return true;
                }

                if (item.IsTag(Ae2.AE2_FLUID_EXPORT_BUS_TAG))
                {
                    kind = BusKind.FluidExport;
                    return true;
                }
            }
            catch (Exception)
            {
                // Destroyed item; not a bus.
            }

            return false;
        }

        private static BusKind KindOf(GameItem item)
        {
            return TryKind(item, out BusKind kind) ? kind : BusKind.Storage;
        }

        private static void Diagnose(GameItem bus, BusKind kind, string stage, bool placed)
        {
            if (bus == null)
            {
                return;
            }

            int uniqueId = ImportBus.SafeUniqueId(bus);
            long key = ((long)uniqueId << 1) | (placed ? 1L : 0L);
            if (uniqueId != 0 && !diagnosed.Add(key))
            {
                return;
            }

            try
            {
                bool hasTag = bus.IsTag(GeneralHelper.CONFIGURE_TAG);
                bool hasCallback = bus.onConfigureSlotItemFunc != null;
                bool hasParent = bus.parentInventory != null;
                bool owned = GeneralHelper.IsItemEffectivelyOwned(bus);
                bool may = bus.MayConfigureSlotItem();
                bool can = bus.CanConfigureSlotItem();

                CellStore.Log?.Log("Bus config action #" + uniqueId.ToString() +
                    " (" + kind.ToString() + ", " + stage + "): tag=" + hasTag.ToString() +
                    " callback=" + hasCallback.ToString() +
                    " parentInventory=" + hasParent.ToString() +
                    " owned=" + owned.ToString() +
                    " mayConfigure=" + may.ToString() +
                    " canConfigure=" + can.ToString());
            }
            catch (Exception ex)
            {
                CellStore.Log?.Warning("Bus config diagnostic failed (" + ex.GetType().Name + ")");
            }
        }
    }
}
