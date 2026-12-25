using System.Reflection;
using System.Runtime.CompilerServices;
using AllMatters.Events;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace AllMatters.Jigsaw;

internal static class JigsawHuntingJourney
{
    internal const string ActType = "STS2_Things.Acts.ThingsJourney";
    internal const string BlindnessPowerType = "STS2_Things.Powers.ThingsLanternBlindnessPower";
    internal const string SilkPowerType = "STS2_Things.Powers.ThingsSilkThreadPower";
    internal const string EventType = "STS2_Things.Events.ThingsMisfiledCatalog";
    internal const string EventEncounterType = "STS2_Things.Encounters.ThingsGreedyTomeElite";

    // ThingsJourney's event catalog (3.3.2/3.4.1) has one battle event:
    // ThingsMisfiledCatalog enters ThingsGreedyTomeElite and resumes its parent.
    internal static bool IsEventCombat(EventModel parent, CombatRoom combat) =>
        combat.ShouldResumeParentEventAfterCombat && MatchesEventCombat(parent, combat.Encounter);

    internal static bool IsJourneyEvent(EventModel model) => model.GetType().FullName == EventType;

    internal static EventModel? ResolveEventCombat(ModelId? parentId, ModelId? encounterId, bool resumesParent)
    {
        if (!resumesParent || parentId == null || encounterId == null)
            return null;
        return ModelDb.GetByIdOrNull<AbstractModel>(parentId) is EventModel parent &&
            ModelDb.GetByIdOrNull<AbstractModel>(encounterId) is EncounterModel encounter &&
            MatchesEventCombat(parent, encounter) ? parent : null;
    }

    private static bool MatchesEventCombat(EventModel parent, EncounterModel encounter) =>
        parent.GetType().FullName == EventType && encounter.GetType().FullName == EventEncounterType;

    internal static void RestoreEventPhase(EventModel model, bool victory)
    {
        string entry = model.Id.Entry;
        if (victory)
        {
            // ThingsMisfiledCatalog.Resume restores _settling and opens its VICTORY page.
            EnsureEventsKey(entry + ".pages.VICTORY.description");
            EnsureOptionKeys(entry + ".pages.VICTORY.options.TEAR_OUT_PAGE");
            EnsureOptionKeys(entry + ".pages.VICTORY.options.LEAVE_AFTER");
            _ = model.Resume(null!);
            return;
        }
        // The accepted fight is the INITIAL page's RAID_SHELF option. Keep only an
        // inert locked option so a restored parent cannot replay SIGN_DEBT.
        string page = entry + ".pages.INITIAL";
        EnsureEventsKey(page + ".description");
        EnsureOptionKeys(page + ".options.RAID_SHELF");
        NativeEventActions.State(model, page + ".description", [new EventOption(model, null, page + ".options.RAID_SHELF")]);
    }

    private static void EnsureEventsKey(string key)
    {
        var table = LocManager.Instance.GetTable("events");
        var translations = (Dictionary<string, string>)typeof(LocTable)
            .GetField("_translations", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(table)!;
        translations.TryAdd(key, key);
    }

    private static void EnsureOptionKeys(string optionKey)
    {
        EnsureEventsKey(optionKey + ".title");
        EnsureEventsKey(optionKey + ".description");
    }

    internal static Type? FindType(string fullName) => AppDomain.CurrentDomain.GetAssemblies()
        .Select(assembly => assembly.GetType(fullName, false)).FirstOrDefault(type => type != null);
}

[HarmonyPatch(typeof(Hook), nameof(Hook.BeforeCombatStart))]
internal static class JigsawHuntingJourneyOpening
{
    private static readonly ConditionalWeakTable<ICombatState, object> Applied = new();

    private static void Postfix(IRunState runState, ICombatState? combatState, ref Task __result)
    {
        if (runState is not RunState native || combatState == null || native.CurrentRoom is not CombatRoom room ||
            !IsCurrent(native, room, combatState) || Applied.TryGetValue(combatState, out _))
            return;
        __result = Apply(__result, native, room, combatState);
    }

    private static bool IsCurrent(RunState native, CombatRoom room, ICombatState combatState)
    {
        if (!ReferenceEquals(RunManager.Instance.DebugOnlyGetState(), native) ||
            !ReferenceEquals(native.CurrentRoom, room) ||
            !ReferenceEquals(room.CombatState, combatState) ||
            native.Players.FirstOrDefault() is not { } owner ||
            native.Acts.ElementAtOrDefault(native.CurrentActIndex)?.GetType().FullName != JigsawHuntingJourney.ActType ||
            !JigsawHuntingNative.RootIsHunted(owner))
            return false;
        if (room.ParentEventId == null)
            return native.CurrentRoomCount == 1 && room.RoomType is RoomType.Monster or RoomType.Elite;
        return native.CurrentRoomCount == 2 && native.BaseRoom is EventRoom parent &&
            room.ParentEventId == parent.CanonicalEvent.Id &&
            JigsawHuntingJourney.IsEventCombat(parent.CanonicalEvent, room);
    }

    private static async Task Apply(Task original, RunState native, CombatRoom room, ICombatState combatState)
    {
        await original;
        if (!IsCurrent(native, room, combatState) || Applied.TryGetValue(combatState, out _))
            return;
        // Event battles use the ordinary row even when their encounter is Elite.
        bool elite = room.ParentEventId == null && room.RoomType == RoomType.Elite;
        var powerType = JigsawHuntingJourney.FindType(elite
            ? JigsawHuntingJourney.SilkPowerType : JigsawHuntingJourney.BlindnessPowerType);
        if (powerType == null || !typeof(PowerModel).IsAssignableFrom(powerType) || !ModelDb.Contains(powerType))
            return;
        Applied.Add(combatState, new object());
        foreach (var player in combatState.Players)
        {
            if (!IsCurrent(native, room, combatState))
                return;
            if (ModelDb.GetByIdOrNull<AbstractModel>(ModelDb.GetId(powerType)) is not PowerModel canonical)
                return;
            var power = canonical.ToMutable();
            await PowerCmd.Apply(new ThrowingPlayerChoiceContext(), power, player.Creature, elite ? 1 : 2, null, null);
        }
    }
}
