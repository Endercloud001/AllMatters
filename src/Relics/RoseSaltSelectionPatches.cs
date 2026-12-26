using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;

namespace AllMatters.Relics;

// Tracks click order for Rose Salt's own pile-selection screens without changing
// any other FromCombatPile consumer. The filter instance is the screen identity.
internal static class RoseSaltSelectionScreen
{
    private sealed class Tracker
    {
        internal List<CardModel> Ordered { get; } = [];
    }

    private static readonly ConditionalWeakTable<NCombatPileCardSelectScreen, Tracker> Trackers = new();
    private static readonly FieldInfo FilterField = AccessTools.Field(typeof(NCombatPileCardSelectScreen), "_filter")!;
    private static readonly FieldInfo PrefsField = AccessTools.Field(typeof(NCombatPileCardSelectScreen), "_prefs")!;
    private static readonly FieldInfo PileField = AccessTools.Field(typeof(NCombatPileCardSelectScreen), "_pile")!;
    private static readonly FieldInfo SelectedField = AccessTools.Field(typeof(NCombatPileCardSelectScreen), "_selectedCards")!;
    private static readonly FieldInfo GridField = AccessTools.Field(typeof(NCardGridSelectionScreen), "_grid")!;
    private static readonly FieldInfo CompletionField = AccessTools.Field(typeof(NCardGridSelectionScreen), "_completionSource")!;
    private static readonly MethodInfo UnsubscribeMethod = AccessTools.Method(typeof(NCombatPileCardSelectScreen), "UnsubscribeFromPile")!;
    private static readonly MethodInfo UpdateConfirmMethod = AccessTools.Method(typeof(NCombatPileCardSelectScreen), "UpdateConfirmButton")!;

    internal static bool IsRoseSaltScreen(NCombatPileCardSelectScreen screen) =>
        ReferenceEquals(FilterField.GetValue(screen), RoseSaltSelection.CandidateFilter);

    private static Tracker For(NCombatPileCardSelectScreen screen) =>
        Trackers.GetValue(screen, _ => new Tracker());

    internal static List<CardModel> OrderedFor(NCombatPileCardSelectScreen screen) => For(screen).Ordered;

    internal static void FilterToValid(NCombatPileCardSelectScreen screen)
    {
        var pile = (CardPile)PileField.GetValue(screen)!;
        var filter = FilterField.GetValue(screen) as Func<CardModel, bool>;
        var valid = filter == null ? pile.Cards.ToList() : pile.Cards.Where(filter).ToList();
        var ordered = For(screen).Ordered;
        ordered.RemoveAll(card => !valid.Exists(candidate => ReferenceEquals(candidate, card)));
    }

    internal static List<CardModel> ValidOrdered(NCombatPileCardSelectScreen screen)
    {
        FilterToValid(screen);
        return For(screen).Ordered.ToList();
    }

    internal static void MarkOrdered(NCombatPileCardSelectScreen screen, CardModel card)
    {
        var ordered = For(screen).Ordered;
        ordered.RemoveAll(item => ReferenceEquals(item, card));
        ordered.Add(card);
    }

    internal static void UnmarkOrdered(NCombatPileCardSelectScreen screen, CardModel card)
    {
        For(screen).Ordered.RemoveAll(item => ReferenceEquals(item, card));
    }

    internal static bool IsCompleted(NCombatPileCardSelectScreen screen)
    {
        var completion = (TaskCompletionSource<IEnumerable<CardModel>>)CompletionField.GetValue(screen)!;
        return completion.Task.IsCompleted;
    }

    internal static TaskCompletionSource<IEnumerable<CardModel>> Completion(NCombatPileCardSelectScreen screen) =>
        (TaskCompletionSource<IEnumerable<CardModel>>)CompletionField.GetValue(screen)!;

    internal static HashSet<CardModel> SelectedSet(NCombatPileCardSelectScreen screen) =>
        (HashSet<CardModel>)SelectedField.GetValue(screen)!;

    internal static CardSelectorPrefs Prefs(NCombatPileCardSelectScreen screen) =>
        (CardSelectorPrefs)PrefsField.GetValue(screen)!;

    internal static CardPile Pile(NCombatPileCardSelectScreen screen) =>
        (CardPile)PileField.GetValue(screen)!;

    internal static NCardGrid Grid(NCombatPileCardSelectScreen screen) =>
        (NCardGrid)GridField.GetValue(screen)!;

    internal static void UnsubscribeFromPile(NCombatPileCardSelectScreen screen) =>
        UnsubscribeMethod.Invoke(screen, null);

    internal static void RefreshConfirmButton(NCombatPileCardSelectScreen screen) =>
        UpdateConfirmMethod.Invoke(screen, null);

    internal static void RestoreSelectionHighlights(NCombatPileCardSelectScreen screen)
    {
        // SetCards rebuilds the holders without consulting the previous highlight
        // list, so reapply the currently selected ordered/selected instances.
        var grid = Grid(screen);
        var selected = SelectedSet(screen);
        var restored = new HashSet<CardModel>(ReferenceEqualityComparer.Instance);
        foreach (var card in OrderedFor(screen))
            if (selected.Contains(card) && restored.Add(card))
                grid.HighlightCard(card);
        foreach (var card in selected)
            if (restored.Add(card))
                grid.HighlightCard(card);
    }
}

[HarmonyPatch(typeof(NCombatPileCardSelectScreen), "OnCardClicked")]
internal static class RoseSaltSelectionClickPatch
{
    private static bool Prefix(NCombatPileCardSelectScreen __instance, CardModel card)
    {
        if (!RoseSaltSelectionScreen.IsRoseSaltScreen(__instance))
            return true;
        if (RoseSaltSelectionScreen.IsCompleted(__instance))
            return false;

        var selected = RoseSaltSelectionScreen.SelectedSet(__instance);
        var prefs = RoseSaltSelectionScreen.Prefs(__instance);
        var grid = RoseSaltSelectionScreen.Grid(__instance);
        if (selected.Contains(card))
        {
            selected.Remove(card);
            grid.UnhighlightCard(card);
            RoseSaltSelectionScreen.UnmarkOrdered(__instance, card);
        }
        else if (selected.Count < prefs.MaxSelect)
        {
            selected.Add(card);
            grid.HighlightCard(card);
            RoseSaltSelectionScreen.MarkOrdered(__instance, card);
        }
        RoseSaltSelectionScreen.RefreshConfirmButton(__instance);
        return false;
    }
}

[HarmonyPatch(typeof(NCombatPileCardSelectScreen), "UpdatePileContents")]
internal static class RoseSaltSelectionPileUpdatePatch
{
    private static void Prefix(NCombatPileCardSelectScreen __instance, out bool __state)
    {
        __state = false;
        if (!RoseSaltSelectionScreen.IsRoseSaltScreen(__instance))
            return;
        __state = true;
        // Native prunes its set after reading the pile. Filter the ordered list
        // before auto-complete can call CompleteSelection.
        RoseSaltSelectionScreen.FilterToValid(__instance);
    }

    private static void Postfix(NCombatPileCardSelectScreen __instance, bool __state)
    {
        if (!__state || RoseSaltSelectionScreen.IsCompleted(__instance))
            return;
        var pile = RoseSaltSelectionScreen.Pile(__instance);
        if (pile.Type != PileType.Draw)
            return;
        var owner = pile.Cards.Count > 0 ? pile.Cards[0].Owner : null;
        if (!RoseSaltSelection.IsAuthorizedDrawOrderViewer(owner))
            return;
        var filter = AccessTools.Field(typeof(NCombatPileCardSelectScreen), "_filter")!.GetValue(__instance) as Func<CardModel, bool>;
        var valid = filter == null ? pile.Cards.ToList() : pile.Cards.Where(filter).ToList();
        if (valid.Count == 0)
            return;
        RoseSaltSelectionScreen.Grid(__instance).SetCards(valid, pile.Type, [SortingOrders.Ascending]);
        RoseSaltSelectionScreen.RestoreSelectionHighlights(__instance);
    }
}

[HarmonyPatch(typeof(NCombatPileCardSelectScreen), "CompleteSelection")]
internal static class RoseSaltSelectionCompletePatch
{
    private static bool Prefix(NCombatPileCardSelectScreen __instance)
    {
        if (!RoseSaltSelectionScreen.IsRoseSaltScreen(__instance))
            return true;
        if (RoseSaltSelectionScreen.IsCompleted(__instance))
            return false;

        var ordered = RoseSaltSelectionScreen.ValidOrdered(__instance);
        RoseSaltSelectionScreen.UnsubscribeFromPile(__instance);
        RoseSaltSelectionScreen.Completion(__instance).TrySetResult(ordered);
        NOverlayStack.Instance?.Remove(__instance);
        return false;
    }
}

[HarmonyPatch]
internal static class RoseSaltManualPlayLockPatch
{
    private static MethodBase TargetMethod() =>
        AccessTools.Method(typeof(CardModel), nameof(CardModel.CanPlay),
            [typeof(UnplayableReason).MakeByRefType(), typeof(AbstractModel).MakeByRefType()])!;

    private static void Postfix(CardModel __instance, ref UnplayableReason reason,
        ref AbstractModel? preventer, ref bool __result)
    {
        if (!__result)
            return;
        if (!RoseSaltSelection.IsManualPlayLocked(__instance))
            return;
        __result = false;
        reason |= UnplayableReason.BlockedByHook;
        preventer ??= RoseSaltSelection.HolderRelic(__instance.Owner);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterCardDrawn))]
internal static class RoseSaltSelectionExtraDrawPatch
{
    private static void Postfix(CardModel card)
    {
        var owner = card?.Owner;
        if (owner == null || !RoseSaltSelection.HoldsRoseSalt(owner))
            return;
        var state = RoseSaltCombatState.For(owner);
        if (!state.Active || state.SelectedCards.Contains(card))
            return;
        if (!RoseSaltSelection.IsHandLocked(owner))
            return;
        state.LockedCards.Add(card);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.BeforeSideTurnStart))]
internal static class RoseSaltSelectionTurnStartPatch
{
    private static void Prefix(ICombatState combatState, CombatSide side, IReadOnlyList<Creature> participants)
    {
        foreach (var player in combatState.Players)
            RoseSaltSelection.ResetHandLock(player);
    }
}

[HarmonyPatch(typeof(CardModel), nameof(CardModel.CreateClone))]
internal static class RoseSaltSelectionClonePatch
{
    private static void Postfix(CardModel __instance, CardModel __result)
    {
        RoseSaltSelection.InheritCardIdentity(__instance, __result);
    }
}

#if !STS2_PUBLIC
[HarmonyPatch(typeof(CardModel), nameof(CardModel.CreateCloneForPlayer))]
internal static class RoseSaltSelectionCloneForPlayerPatch
{
    private static void Postfix(CardModel __instance, CardModel __result)
    {
        RoseSaltSelection.TransferCloneOwner(__instance, __result);
    }
}
#endif
