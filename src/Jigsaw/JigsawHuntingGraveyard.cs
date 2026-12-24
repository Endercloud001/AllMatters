using System.Reflection;
using AllMatters.Events;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace AllMatters.Jigsaw;

internal static class JigsawHuntingGraveyard
{
    internal const string ActType = "Graveyard.Core.Acts.Graveyard";
    internal const string LightLanternType = "Graveyard.Core.Monsters.GyLanternGhost";
    internal const string StoneMuncherType = "Graveyard.Core.Events.GyStoneMuncher";
    internal const string ZombiesEncounterType = "Graveyard.Core.Monsters.GyZombiesEvent";
    internal static readonly string[] CandidateTypes =
    [
        "Graveyard.Core.Monsters.GyGraveMistSmall",
        LightLanternType,
        "Graveyard.Core.Monsters.GyBoneCrow",
        "Graveyard.Core.Monsters.GyPaperDoll",
        "Graveyard.Core.Monsters.GyTwinDark",
        "Graveyard.Core.Monsters.GyTwinMourner",
        "Graveyard.Core.Monsters.GyPallbearer",
    ];
    private static readonly PropertyInfo RngProperty = typeof(EncounterModel)
        .GetProperty("Rng", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;

    internal static bool IsAct(IRunState native)
    {
        if (native is not RunState run)
            return false;
        int index = run.CurrentActIndex;
        return index >= 0 && index < run.Acts.Count && run.Acts[index].GetType().FullName == ActType;
    }

    internal static bool Reinforces(IRunState native, EncounterModel encounter)
    {
        if (native is not RunState run || run.Players.Count == 0 ||
            JigsawNativeSession.TryGet(run)?.Map is not { } map ||
            !JigsawHuntingNative.RootIsHunted(run.Players[0]) || !IsAct(run))
            return false;
        if (encounter.RoomType == RoomType.Boss)
            return false;
        int? nodeId = map.CurrentNode ?? map.PendingEntry?.NodeId;
        if (nodeId == null)
            return false;
        return map.Nodes.SingleOrDefault(node => node.Id == nodeId)?.Room is
            JigsawRoom.Combat or JigsawRoom.Unknown or JigsawRoom.Elite;
    }

    internal static MonsterModel? CreateAddition(EncounterModel encounter, IRunState native)
    {
        if (native is not RunState run || run.Players.Count == 0 || !IsAct(run))
            return null;
        if (RngProperty.GetValue(encounter) is not Rng rng)
            return null;
        var assembly = run.Act.GetType().Assembly;
        var candidates = new List<MonsterModel>(CandidateTypes.Length);
        foreach (string name in CandidateTypes)
        {
            var type = assembly.GetType(name, throwOnError: false);
            if (type == null || !typeof(MonsterModel).IsAssignableFrom(type))
                continue;
            var canonical = ModelDb.GetByIdOrNull<MonsterModel>(ModelDb.GetId(type));
            if (canonical != null)
                candidates.Add(canonical);
        }
        if (candidates.Count == 0)
            return null;
        MonsterModel addition = candidates[rng.NextInt(candidates.Count)].ToMutable();
        if (addition.GetType().FullName == LightLanternType &&
            addition.GetType().GetProperty("WithCrow", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                is { CanWrite: true } withCrow)
            withCrow.SetValue(addition, true);
        return addition;
    }

    internal static bool IsStoneMuncher(EventModel model) => model.GetType().FullName == StoneMuncherType;

    internal static bool IsStoneMuncher(ModelId id) =>
        ModelDb.GetByIdOrNull<EventModel>(id) is { } model && IsStoneMuncher(model);

    internal static bool IsStoneMuncherEventCombat(EventModel parent, CombatRoom combat) =>
        IsStoneMuncher(parent) && combat.Encounter.GetType().FullName == ZombiesEncounterType &&
        !combat.ShouldResumeParentEventAfterCombat;

    internal static bool IsStoneMuncherEventCombat(ModelId parentId, ModelId encounterId, bool resumesParent) =>
        !resumesParent &&
        ModelDb.GetByIdOrNull<EncounterModel>(encounterId)?.GetType().FullName == ZombiesEncounterType &&
        IsStoneMuncher(parentId);

    internal static void RestoreStoneMuncherPhase(EventModel model) =>
        NativeEventActions.State(model, "GY_STONE_MUNCHER.pages.LEAVE.description",
            [new EventOption(model, null, "GY_STONE_MUNCHER.pages.LEAVE.options.FIGHT")]);
}
