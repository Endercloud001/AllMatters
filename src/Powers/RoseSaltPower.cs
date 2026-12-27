using AllMatters.Relics;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using STS2RitsuLib.Interop.AutoRegistration;
using STS2RitsuLib.Scaffolding.Content;

namespace AllMatters.Powers;

[RegisterPower]
public sealed class RoseSaltPower : ModPowerTemplate
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;
    public override bool AllowNegative => false;
    public override PowerAssetProfile AssetProfile => new(
        IconPath: "res://AllMatters/images/relics/rose_salt.png",
        BigIconPath: "res://AllMatters/images/relics/big/rose_salt.png");

    public override Task AfterRemoved(Creature oldOwner)
    {
        if (oldOwner.Player is { } player)
            RoseSaltCombatState.For(player).OnPowerRemoved(this);
        return Task.CompletedTask;
    }
}

// Clamp the final delta before PowerCmd records history, notifies listeners and returns the total.
[HarmonyPatch(typeof(Hook), nameof(Hook.ModifyPowerAmountReceived))]
internal static class RoseSaltPowerDeltaPatch
{
    private static void Postfix(PowerModel canonicalPower, ref decimal __result)
    {
        if (canonicalPower is RoseSaltPower)
            __result = Math.Max(-canonicalPower.Amount, __result);
    }
}

// Direct writes bypass PowerCmd. Never publish a negative counter to the creature or HUD.
[HarmonyPatch(typeof(PowerModel), nameof(PowerModel.SetAmount))]
internal static class RoseSaltPowerAmountPatch
{
    private static void Prefix(PowerModel __instance, ref int amount)
    {
        if (__instance is RoseSaltPower)
            amount = Math.Max(0, amount);
    }

    private static void Postfix(PowerModel __instance)
    {
        if (__instance is not RoseSaltPower { Amount: 0 } power ||
            RoseSaltModifyAmountScope.Current.Value == power ||
            power.Owner?.Player is not { } player || player.Creature.GetPower<RoseSaltPower>() != power)
            return;

        power.RemoveInternal();
        RoseSaltCombatState.For(player).OnPowerRemoved(power);
    }
}

// ModifyAmount owns removal after its asynchronous change callbacks. A bare SetAmount
// has no such continuation, so only that path needs to remove the icon itself.
[HarmonyPatch(typeof(PowerCmd), nameof(PowerCmd.ModifyAmount))]
internal static class RoseSaltModifyAmountScope
{
    internal static readonly AsyncLocal<RoseSaltPower?> Current = new();

    private static void Prefix(PowerModel power, out RoseSaltPower? __state)
    {
        __state = Current.Value;
        if (power is RoseSaltPower salt)
            Current.Value = salt;
    }

    private static void Postfix(RoseSaltPower? __state) => Current.Value = __state;
}
