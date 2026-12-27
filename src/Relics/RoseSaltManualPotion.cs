using HarmonyLib;
using MegaCrit.Sts2.Core.Models;

namespace AllMatters.Relics;

// Reject only newly requested manual actions. Potion effects already running
// through OnUseWrapper must finish even if the last layer is spent mid-effect.
[HarmonyPatch(typeof(PotionModel), nameof(PotionModel.EnqueueManualUse))]
internal static class RoseSaltManualPotion
{
    private static bool Prefix(PotionModel __instance)
    {
        var owner = __instance.Owner;
        if (!owner.Relics.OfType<RoseSalt>().Any())
            return true;
        var state = RoseSaltCombatState.For(owner);
        return !state.Active || state.CanStart;
    }
}
