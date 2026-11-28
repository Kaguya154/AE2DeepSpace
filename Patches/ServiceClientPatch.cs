// Harmony patch for nightly sleep-panel service clients: summons Houraisan Kaguya when
// AE2_KAGUYA_SERVICE is active (cost 1000 credits, unlocked via Wild's "Alien Technology" upgrade).
using AE2DeepSpace.Core;
using HarmonyLib;

namespace AE2DeepSpace.Patches
{
    [HarmonyPatch(typeof(StoreClientManager), "HandleServiceClient")]
    public static class ServiceClientPatch
    {
        [HarmonyPostfix]
        private static void Postfix(StoreClientManager __instance)
        {
            KaguyaMerchant.HandleServiceClient(__instance);
        }
    }
}
