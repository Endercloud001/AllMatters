using MegaCrit.Sts2.Core.Events;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Combat;

namespace AllMatters.Jigsaw;

[HarmonyPatch(typeof(Hook), nameof(Hook.BeforeCombatStart))]
internal static class JigsawHuntingVaultOpening
{
    private const string VaultAct = "TreasureVault.Core.Acts.TreasureVault";
    private const string WaxCard = "TreasureVault.Monsters.Cards.WaxCard";
    private static readonly ConditionalWeakTable<ICombatState, object> Applied = new();

    internal static bool IsEventCombat(EventModel parent, CombatRoom combat) =>
        (parent.GetType().FullName ?? "") is "TreasureVault.Events.ForgeryGallery" or "TreasureVault.Events.VaultStoreroom" &&
        ((parent.GetType().FullName ?? "").EndsWith("ForgeryGallery", StringComparison.Ordinal)
            ? !combat.ShouldResumeParentEventAfterCombat : combat.ShouldResumeParentEventAfterCombat);

    internal static bool IsVaultEvent(EventModel model) =>
        (model.GetType().FullName ?? "") is "TreasureVault.Events.ForgeryGallery" or "TreasureVault.Events.VaultStoreroom";

    internal static void RestoreEventPhase(EventModel model, bool victory)
    {
        bool forgery = (model.GetType().FullName ?? "").EndsWith("ForgeryGallery", StringComparison.Ordinal);
        if (victory && !forgery)
        {
            // VaultStoreroom resumes its crate sequence after the ambush. Its native
            // Resume implementation restores _opened/_ambushed and regenerates options.
            EnsureEventsKey("VAULT_STOREROOM.pages.AFTER_AMBUSH.description");
            EnsureOptionKeys("VAULT_STOREROOM.pages.ALL.options.OPEN_SAFE");
            EnsureOptionKeys("VAULT_STOREROOM.pages.ALL.options.OPEN_LAST");
            EnsureOptionKeys("VAULT_STOREROOM.pages.ALL.options.LEAVE");
            _ = model.Resume(null!);
            return;
        }
        string page = forgery ? "FORGERY_GALLERY.pages.FAKE" : "VAULT_STOREROOM.pages.AMBUSH";
        EnsureEventsKey(page + ".description");
        EnsureOptionKeys(page + ".options.FIGHT");
        if (victory)
            AllMatters.Events.NativeEventActions.Finish(model, page + ".description");
        else
            AllMatters.Events.NativeEventActions.State(model, page + ".description", [new EventOption(model, null, page + ".options.FIGHT")]);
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

    internal static EventModel? ResolveEvent(string parentId, bool resumes)
    {
        var type = FindType(resumes ? "TreasureVault.Events.VaultStoreroom" : "TreasureVault.Events.ForgeryGallery");
        var method = typeof(ModelDb).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .SingleOrDefault(m => m.Name == "Event" && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1);
        if (type == null || method?.MakeGenericMethod(type).Invoke(null, null) is not EventModel eventModel || eventModel.Id.Entry != parentId)
            return null;
        return eventModel;
    }

    private static void Postfix(IRunState runState, ICombatState? combatState, ref Task __result)
    {
        if (runState is not RunState native || combatState == null || native.CurrentRoom is not CombatRoom room ||
            !IsCurrent(native, room, combatState) || Applied.TryGetValue(combatState, out _))
            return;
        __result = Apply(__result, native, room, combatState);
    }

    private static bool IsCurrent(RunState native, CombatRoom room, ICombatState combatState)
    {
        if (!ReferenceEquals(RunManager.Instance.DebugOnlyGetState(), native) || !ReferenceEquals(native.CurrentRoom, room) ||
            !ReferenceEquals(room.CombatState, combatState) || native.Players.FirstOrDefault() is not { } owner ||
            native.Acts.ElementAtOrDefault(native.CurrentActIndex)?.GetType().FullName != VaultAct || !JigsawHuntingNative.RootIsHunted(owner))
            return false;
        if (room.ParentEventId == null)
            return native.CurrentRoomCount == 1 && room.RoomType is RoomType.Monster or RoomType.Elite;
        return native.CurrentRoomCount == 2 && native.BaseRoom is EventRoom parent &&
            room.ParentEventId == parent.CanonicalEvent.Id &&
            IsEventCombat(parent.CanonicalEvent, room);
    }

    private static bool IsElite(CombatRoom room) => room.ParentEventId == null && room.RoomType == RoomType.Elite;

    private static async Task Apply(Task original, RunState native, CombatRoom room, ICombatState combatState)
    {
        await original;
        if (!IsCurrent(native, room, combatState) || Applied.TryGetValue(combatState, out _))
            return;
        Applied.Add(combatState, new object());
        var context = new ThrowingPlayerChoiceContext();
        if (IsElite(room))
        {
            foreach (var player in combatState.Players)
            {
                await PowerCmd.Apply<VulnerablePower>(context, player.Creature, 1, null, null);
                await PowerCmd.Apply<WeakPower>(context, player.Creature, 1, null, null);
            }
            return;
        }
        var cardType = FindType(WaxCard);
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

    private static CardModel? CreateCard(ICombatState combat, Type cardType, Player owner)
    {
        var method = typeof(ModelDb).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .SingleOrDefault(m => m.Name == "Card" && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1);
        if (method?.MakeGenericMethod(cardType).Invoke(null, null) is not CardModel canonical)
            return null;
        return combat.CreateCard(canonical, owner);
    }

    private static Type? FindType(string fullName) => AppDomain.CurrentDomain.GetAssemblies()
        .Select(a => a.GetType(fullName, false)).FirstOrDefault(t => t != null);
}
