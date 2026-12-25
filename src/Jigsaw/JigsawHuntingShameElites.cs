using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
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

    internal static bool IsHuntedElite(MonsterModel monster) =>
        monster.CombatState is { RunState: { } state, Encounter: { } encounter } && IsHuntedElite(state, encounter);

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

    internal static async Task ApplyOpening(MonsterModel monster, Task original)
    {
        await original;
        if (!IsHuntedElite(monster) || Applied.TryGetValue(monster.Creature, out _))
            return;
        string encounterType = monster.CombatState?.Encounter?.GetType().FullName ?? string.Empty;
        string type = monster.GetType().FullName ?? string.Empty;
        var context = new ThrowingPlayerChoiceContext();
        if (encounterType == Funeral && type == LiftingHand)
        {
            Applied.Add(monster.Creature, new object());
            if (!monster.Creature.HasPower<BarricadePower>())
                await PowerCmd.Apply<BarricadePower>(context, monster.Creature, 1, monster.Creature, null, silent: true);
            if (monster.Creature.Block < monster.Creature.MaxHp)
                await CreatureCmd.GainBlock(monster.Creature, monster.Creature.MaxHp - monster.Creature.Block,
                    ValueProp.Unpowered, null, fast: true);
        }
        else if (encounterType == Dimensions && type is MeasuringKnight or Counterweight)
        {
            Applied.Add(monster.Creature, new object());
            if (!monster.Creature.HasPower<BufferPower>())
                await PowerCmd.Apply<BufferPower>(context, monster.Creature, 1, monster.Creature, null, silent: true);
        }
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

[HarmonyPatch(typeof(MonsterModel), nameof(MonsterModel.AfterAddedToRoom))]
internal static class JigsawHuntingShameEliteOpening
{
    private static void Postfix(MonsterModel __instance, ref Task __result)
    {
        if (JigsawHuntingShameElites.IsTarget(__instance))
            __result = JigsawHuntingShameElites.ApplyOpening(__instance, __result);
    }
}
