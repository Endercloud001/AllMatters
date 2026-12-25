using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.ValueProps;

namespace AllMatters.Jigsaw;

internal static class JigsawHuntingShameElites
{
    private const string Funeral = "TheShame.Monsters.ShameFuneralFrameElite";
    private const string Dimensions = "TheShame.Monsters.ShameQualifiedDimensionsElite";
    private const string OverseerEncounter = "TheShame.Monsters.ShameUnsignedOverseerElite";
    private const string LiftingHand = "TheShame.Monsters.ShameLiftingHand";
    private const string MeasuringKnight = "TheShame.Monsters.ShameMeasuringKnight";
    private const string Counterweight = "TheShame.Monsters.ShameCounterweightAttendant";
    private const string Overseer = "TheShame.Monsters.ShameUnsignedOverseer";
    private static readonly ConditionalWeakTable<Creature, object> Applied = new();

    internal static bool IsHuntedElite(IRunState state, EncounterModel encounter)
    {
        if (state is not RunState run || encounter.RoomType != RoomType.Elite ||
            encounter.GetType().FullName is not (Funeral or Dimensions or OverseerEncounter) ||
            run.Acts.ElementAtOrDefault(run.CurrentActIndex)?.GetType().FullName != JigsawHuntingShame.ActType ||
            run.Players.FirstOrDefault() is not { } owner || !JigsawHuntingNative.RootIsHunted(owner) ||
            run.CurrentRoomCount != 1 || run.CurrentRoom is not CombatRoom { ParentEventId: null } room ||
            !ReferenceEquals(room.Encounter, encounter))
            return false;
        return true;
    }

    internal static bool IsHuntedElite(MonsterModel monster) =>
        monster.CombatState is { RunState: { } state } && IsHuntedElite(state, monster.CombatState.Encounter);

    internal static bool IsEliteEncounter(EncounterModel encounter) =>
        encounter.GetType().FullName is Funeral or Dimensions or OverseerEncounter;

    internal static bool NeedsReinforcement(EncounterModel encounter, IRunState state) =>
        IsHuntedElite(state, encounter) && encounter.GetType().FullName == OverseerEncounter &&
        !encounter.MonstersWithSlots.Any(pair => pair.Item1.GetType().FullName == typeof(DevotedSculptor).FullName);

    internal static async Task ApplyOpening(MonsterModel monster, Task original)
    {
        await original;
        if (!IsHuntedElite(monster) || Applied.TryGetValue(monster.Creature, out _))
            return;
        Applied.Add(monster.Creature, new object());
        string type = monster.GetType().FullName ?? string.Empty;
        var context = new ThrowingPlayerChoiceContext();
        if (type == LiftingHand)
        {
            await PowerCmd.Apply<BarricadePower>(context, monster.Creature, 1, monster.Creature, null, silent: true);
            await CreatureCmd.GainBlock(monster.Creature, monster.Creature.MaxHp, ValueProp.Unpowered, null, fast: true);
        }
        else if (type is MeasuringKnight or Counterweight)
            await PowerCmd.Apply<BufferPower>(context, monster.Creature, 1, monster.Creature, null, silent: true);
    }

    internal static bool IsTarget(MonsterModel monster) =>
        monster.GetType().FullName is LiftingHand or MeasuringKnight or Counterweight;
}

[HarmonyPatch(typeof(EncounterModel), nameof(EncounterModel.GenerateMonstersWithSlots))]
internal static class JigsawHuntingShameEliteReinforcement
{
    private static void Postfix(EncounterModel __instance, IRunState runState, ref IReadOnlyList<(MonsterModel, string?)> ____monstersWithSlots)
    {
        if (!JigsawHuntingShameElites.NeedsReinforcement(__instance, runState))
            return;
        JigsawHuntingCombat.RegisterLayout(__instance);
        ____monstersWithSlots = [.. ____monstersWithSlots,
            (ModelDb.Monster<DevotedSculptor>().ToMutable(),
                __instance.HasScene ? JigsawHuntingCombat.AdditionSlot : null)];
    }
}

[HarmonyPatch(typeof(MonsterModel), nameof(MonsterModel.AfterAddedToRoom))]
internal static class JigsawHuntingShameEliteOpening
{
    private static void Postfix(MonsterModel __instance, ref Task __result)
    {
        if (JigsawHuntingShameElites.IsTarget(__instance))
            __result = JigsawHuntingShameElites.ApplyOpening(__instance, __result);
    }
}



