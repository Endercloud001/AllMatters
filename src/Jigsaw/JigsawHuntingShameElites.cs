using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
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
    private const string BlankCast = "TheShame.Monsters.ShameBlankCast";
    private static readonly ConditionalWeakTable<Creature, object> Applied = new();

    internal static bool IsHuntedElite(IRunState state, EncounterModel encounter)
    {
        if (state is not RunState run || encounter.RoomType != RoomType.Elite ||
            encounter.GetType().FullName is not (Funeral or Dimensions or OverseerEncounter) ||
            run.Acts.ElementAtOrDefault(run.CurrentActIndex)?.GetType().FullName != JigsawHuntingShame.ActType ||
            run.Players.Count == 0 || !JigsawHuntingNative.RootIsHunted(run.Players[0]) ||
            run.CurrentRoomCount != 1 || run.CurrentRoom is not CombatRoom { ParentEventId: null } room ||
            !ReferenceEquals(room.Encounter, encounter))
            return false;
        return true;
    }

    internal static bool IsCurrent(IRunState state, ICombatState? combatState) =>
        combatState?.Encounter is { } encounter &&
        IsHuntedElite(state, encounter) &&
        state is RunState run &&
        run.CurrentRoom is CombatRoom room &&
        ReferenceEquals(room.CombatState, combatState);

    internal static bool IsEliteEncounter(EncounterModel encounter) =>
        encounter.GetType().FullName is Funeral or Dimensions or OverseerEncounter;

    internal static bool NeedsReinforcement(EncounterModel encounter, IRunState state) =>
        IsHuntedElite(state, encounter) && encounter.GetType().FullName == OverseerEncounter &&
        !encounter.MonstersWithSlots.Any(pair => pair.Item1.GetType().FullName == BlankCast);

    internal static MonsterModel? CreateBlankCast(EncounterModel encounter)
    {
        Type? type = encounter.GetType().Assembly.GetType(BlankCast, throwOnError: false) ??
            AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType(BlankCast, false))
                .FirstOrDefault(candidate => candidate != null);
        if (type == null || !typeof(MonsterModel).IsAssignableFrom(type) || !ModelDb.Contains(type))
            return null;
        return ModelDb.GetById<MonsterModel>(ModelDb.GetId(type)).ToMutable();
    }

    internal static async Task ApplyOpening(ICombatState combatState, Task original)
    {
        await original;
        if (!IsCurrent(combatState.RunState, combatState) || combatState.Encounter is not { } encounter)
            return;
        string encounterType = encounter.GetType().FullName ?? string.Empty;
        var context = new ThrowingPlayerChoiceContext();
        foreach (var creature in combatState.Enemies.ToArray())
        {
            if (creature.Monster is not { } monster || Applied.TryGetValue(creature, out _))
                continue;
            string type = monster.GetType().FullName ?? string.Empty;
            if (encounterType == Funeral && type == LiftingHand)
            {
                Applied.Add(creature, new object());
                if (!creature.HasPower<BarricadePower>())
                    await PowerCmd.Apply<BarricadePower>(context, creature, 1, creature, null, silent: true);
                if (creature.Block < creature.MaxHp)
                    await CreatureCmd.GainBlock(creature, creature.MaxHp - creature.Block,
                        ValueProp.Unpowered, null, fast: true);
            }
            else if (encounterType == Dimensions && type is MeasuringKnight or Counterweight)
            {
                Applied.Add(creature, new object());
                if (!creature.HasPower<BufferPower>())
                    await PowerCmd.Apply<BufferPower>(context, creature, 1, creature, null, silent: true);
            }
        }
    }
}

[HarmonyPatch(typeof(EncounterModel), nameof(EncounterModel.GenerateMonstersWithSlots))]
internal static class JigsawHuntingShameEliteReinforcement
{
    private static void Postfix(EncounterModel __instance, IRunState runState, ref IReadOnlyList<(MonsterModel, string?)> ____monstersWithSlots)
    {
        if (!JigsawHuntingShameElites.NeedsReinforcement(__instance, runState))
            return;
        if (JigsawHuntingShameElites.CreateBlankCast(__instance) is not { } blankCast)
            return;
        if (__instance.HasScene)
        {
            JigsawHuntingCombat.RegisterLayout(__instance);
            ____monstersWithSlots = [.. ____monstersWithSlots,
                (blankCast, JigsawHuntingCombat.AdditionSlot)];
        }
        else
            ____monstersWithSlots = [(blankCast, null), .. ____monstersWithSlots];
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.BeforeCombatStart))]
internal static class JigsawHuntingShameEliteOpening
{
    private static void Postfix(IRunState runState, ICombatState? combatState, ref Task __result)
    {
        if (combatState != null && JigsawHuntingShameElites.IsCurrent(runState, combatState))
            __result = JigsawHuntingShameElites.ApplyOpening(combatState, __result);
    }
}
