using System.Reflection;
using System.Runtime.CompilerServices;
using AllMatters.Events;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace AllMatters.Jigsaw;

internal static class JigsawHuntingShame
{
    internal const string ActType = "TheShame.Core.ShameAct";
    internal const string StallType = "TheShame.Cards.ShameStall";
    internal const string EventType = "TheShame.Events.ShameMisdeliveredToolbox";
    internal const string EventEncounterType = "TheShame.Monsters.ShameWalkingBedWeak";

    internal static bool IsEventCombat(EventModel parent, CombatRoom combat) =>
        combat.ShouldResumeParentEventAfterCombat &&
        parent.GetType().FullName == EventType &&
        combat.Encounter.GetType().FullName == EventEncounterType;

    internal static bool IsShameEvent(EventModel model) => model.GetType().FullName == EventType;

    internal static EventModel? ResolveEventCombat(ModelId? parentId, ModelId? encounterId, bool resumesParent)
    {
        if (!resumesParent || parentId == null || encounterId == null)
            return null;
        return ModelDb.GetByIdOrNull<AbstractModel>(parentId) is EventModel parent &&
            ModelDb.GetByIdOrNull<AbstractModel>(encounterId) is EncounterModel encounter &&
            parent.GetType().FullName == EventType && encounter.GetType().FullName == EventEncounterType ? parent : null;
    }

    internal static void RestoreEventPhase(EventModel model, bool victory)
    {
        if (victory)
            return;
        const string page = "SHAME_MISDELIVERED_TOOLBOX.pages.WAIT";
        const string leave = "SHAME_MISDELIVERED_TOOLBOX.pages.INITIAL.options.LEAVE";
        EnsureEventsKey(page + ".description");
        EnsureOptionKeys(leave);
        NativeEventActions.State(model, page + ".description", [new EventOption(model, null, leave)]);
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

    private static Type? FindType(string fullName) => AppDomain.CurrentDomain.GetAssemblies()
        .Select(a => a.GetType(fullName, false)).FirstOrDefault(t => t != null);

    private static CardModel? CreateCard(ICombatState combat, Type cardType, Player owner)
    {
        if (!ModelDb.Contains(cardType))
            return null;
        var method = typeof(ModelDb).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .SingleOrDefault(m => m.Name == "Card" && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1);
        if (method?.MakeGenericMethod(cardType).Invoke(null, null) is not CardModel canonical)
            return null;
        return combat.CreateCard(canonical, owner);
    }

    internal static bool IsCurrent(RunState native, CombatRoom room, ICombatState combatState)
    {
        if (!ReferenceEquals(RunManager.Instance.DebugOnlyGetState(), native) || !ReferenceEquals(native.CurrentRoom, room) ||
            !ReferenceEquals(room.CombatState, combatState) || native.Players.FirstOrDefault() is not { } owner ||
            native.Acts.ElementAtOrDefault(native.CurrentActIndex)?.GetType().FullName != ActType ||
            !JigsawHuntingNative.RootIsHunted(owner))
            return false;
        if (room.ParentEventId == null)
            return native.CurrentRoomCount == 1 && room.RoomType == RoomType.Monster;
        return native.CurrentRoomCount == 2 && native.BaseRoom is EventRoom parent &&
            room.ParentEventId == parent.CanonicalEvent.Id && IsEventCombat(parent.CanonicalEvent, room);
    }

    private static readonly ConditionalWeakTable<ICombatState, object> Applied = new();

    [HarmonyPatch(typeof(Hook), nameof(Hook.BeforeCombatStart))]
    private static class Opening
    {
        private static void Postfix(IRunState runState, ICombatState? combatState, ref Task __result)
        {
            if (runState is not RunState native || combatState == null || native.CurrentRoom is not CombatRoom room ||
                !IsCurrent(native, room, combatState) || Applied.TryGetValue(combatState, out _))
                return;
            __result = Apply(__result, native, room, combatState);
        }

        private static async Task Apply(Task original, RunState native, CombatRoom room, ICombatState combatState)
        {
            await original;
            if (!IsCurrent(native, room, combatState) || Applied.TryGetValue(combatState, out _))
                return;
            Applied.Add(combatState, new object());
            var cardType = FindType(StallType);
            if (cardType == null)
                return;
            foreach (var player in combatState.Players)
            {
                for (int i = 0; i < 3; i++)
                {
                    var card = CreateCard(combatState, cardType, player);
                    if (card == null)
                        return;
                    await CardPileCmd.Add(card, PileType.Draw, CardPilePosition.Random, null, skipVisuals: true);
                }
            }
        }
    }
}
