// Capacity and type tables for storage tiers .
//
// "Capacity constant T" is the number stored in AE2_CELL_DATA.tier: 1024 / 4096 / 16384 / 65536 /
// 262144. Fluid capacity is T * 1,000 mL, accounted internally in µL (1 mL = 1,000 µL). Because
// 4k and above (T >= 4096) exceed the int32 µL limit, FluidCapacityUL returns long: never store a
// fluid total in an int. Single WaterHelper containers still cap at 2,147,483 mL; larger totals
// must be split across containers.
namespace AE2DeepSpace.Core
{
    public enum CellTier
    {
        None,
        K1,
        K4,
        K16,
        K64,
        K256,
    }

    public static class CellTiers
    {
        /// <summary>
        /// Maximum distinct liquid identifiers in one fluid cell . The 6th
        /// liquid is rejected; the player must empty one component first.
        /// </summary>
        public const int MaxFluidTypes = 5;

        public static int CapacityUnits(CellTier tier)
        {
            switch (tier)
            {
                case CellTier.K1:
                    return 1024;
                case CellTier.K4:
                    return 4096;
                case CellTier.K16:
                    return 16384;
                case CellTier.K64:
                    return 65536;
                case CellTier.K256:
                    return 262144;
                default:
                    return 0;
            }
        }

        public static int MaxTypes(CellTier tier)
        {
            switch (tier)
            {
                case CellTier.K1:
                    return 8;
                case CellTier.K4:
                    return 16;
                case CellTier.K16:
                    return 32;
                case CellTier.K64:
                    return 64;
                case CellTier.K256:
                    return 128;
                default:
                    return 0;
            }
        }

        /// <summary>Capacity in µL for fluid cells: T mL, expressed as T * 1000 * 1000 µL.</summary>
        public static long FluidCapacityUL(CellTier tier)
        {
            return (long)CapacityUnits(tier) * 1000L * 1000L;
        }

        public static string Label(CellTier tier)
        {
            switch (tier)
            {
                case CellTier.K1:
                    return "1k";
                case CellTier.K4:
                    return "4k";
                case CellTier.K16:
                    return "16k";
                case CellTier.K64:
                    return "64k";
                case CellTier.K256:
                    return "256k";
                default:
                    return "none";
            }
        }

        // disassembly identifiers
        // Single source of truth shared by the cell window (Deliverable 2) and CellDisassembly
        // (Deliverable 3). Components are UNIVERSAL: item, fluid and (future) crafting cells all
        // disassemble into the same five component items, exactly like AE2. Only the housing carries
        // the cell kind.

        /// <summary>
        /// Housing identifier for an item/fluid cell kind, or null for other kinds. Crafting units do
        /// not use a housing: disassembly returns the empty crafting unit plus its component.
        /// </summary>
        public static string HousingIdentifier(ItemKind kind)
        {
            switch (kind)
            {
                case ItemKind.ItemCell:
                    return Ae2.CELL_ITEM_HOUSING;
                case ItemKind.FluidCell:
                    return Ae2.CELL_FLUID_HOUSING;
                default:
                    return null;
            }
        }

        /// <summary>Universal storage-component identifier for a tier, or null for CellTier.None.</summary>
        public static string ComponentIdentifier(CellTier tier)
        {
            switch (tier)
            {
                case CellTier.K1:
                    return Ae2.COMPONENT_1K;
                case CellTier.K4:
                    return Ae2.COMPONENT_4K;
                case CellTier.K16:
                    return Ae2.COMPONENT_16K;
                case CellTier.K64:
                    return Ae2.COMPONENT_64K;
                case CellTier.K256:
                    return Ae2.COMPONENT_256K;
                default:
                    return null;
            }
        }

        /// <summary>
        /// Reverse of <see cref="ComponentIdentifier"/> for item identifiers. Used by 's
        /// crafting-unit slot to derive the tier (and therefore the art) from the installed component.
        /// Returns false for anything that is not component_1k..component_256k.
        /// </summary>
        public static bool TryComponentTier(string identifier, out CellTier tier)
        {
            tier = CellTier.None;
            if (string.IsNullOrEmpty(identifier))
            {
                return false;
            }

            if (identifier == Ae2.COMPONENT_1K)
            {
                tier = CellTier.K1;
            }
            else if (identifier == Ae2.COMPONENT_4K)
            {
                tier = CellTier.K4;
            }
            else if (identifier == Ae2.COMPONENT_16K)
            {
                tier = CellTier.K16;
            }
            else if (identifier == Ae2.COMPONENT_64K)
            {
                tier = CellTier.K64;
            }
            else if (identifier == Ae2.COMPONENT_256K)
            {
                tier = CellTier.K256;
            }
            else
            {
                return false;
            }

            return true;
        }
    }

    public enum ItemKind
    {
        Drive,
        Controller,
        ItemCell,
        FluidCell,
        StorageBus,
        ImportBus,
        ExportBus,
        FluidImportBus,
        FluidExportBus,
        PatternProvider,
        BlankPattern,
        Terminal,

        // ordinary crafting-CPU multiblock parts.
        CraftingUnit,
        Accelerator,

        // ordinary (non-machine, non-container) disassembly parts.
        Housing,
        Component,
    }
}
