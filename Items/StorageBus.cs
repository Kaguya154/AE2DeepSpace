// ME Storage Bus item behaviour.
//
// The bus is a normal AE2 part whose only persistent payload is AE2_BUS_CONFIG. Activation opens the
// CustomUI config window (UI/BusWindow.cs) instead of the placeholder. Network membership is
// discovered by NetworkStorage from the item graph each rebuild; this class never stores a target
// reference.
//
using AE2DeepSpace.Core;

namespace AE2DeepSpace.Items
{
    public static class StorageBus
    {
        /// <summary>Creation-time default config (target=parent, read_write, all, priority 0).</summary>
        public static void EnsureConfigTag(GameItem bus)
        {
            BusConfigCodec.EnsureDefault(bus);
        }

        /// <summary>Live config read; missing/corrupt data is repaired with a logged warning.</summary>
        public static BusConfig ReadConfig(GameItem bus)
        {
            return BusConfigCodec.Read(bus);
        }

        public static bool WriteConfig(GameItem bus, BusConfig config)
        {
            return BusConfigCodec.Write(bus, config);
        }

        public static int ReadPriority(GameItem bus)
        {
            return bus == null ? 0 : BusConfigCodec.Read(bus).priority;
        }

        public static bool IsStorageBus(GameItem item)
        {
            if (item == null)
            {
                return false;
            }

            try
            {
                return item.IsTag(Ae2.AE2_STORAGE_BUS_TAG);
            }
            catch (System.Exception)
            {
                return false;
            }
        }
    }
}
