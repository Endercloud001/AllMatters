using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;

namespace AllMatters.Relics;

/// <summary>
/// Rose Salt post-auto-play selection. The authored screen result is an ordered
/// instance list, not the screen's native selection set. The chosen instances are
/// moved one by one in click order and retain their selected identity across piles.
/// </summary>
internal static class RoseSaltSelection
{
    internal const string PromptKey = "ALL_MATTERS_ROSE_SALT";
    internal const string PromptTable = "card_selection";
    internal static readonly Func<CardModel, bool> CandidateFilter = static _ => true;

    private static readonly ConditionalWeakTable<Player, PendingSelection> Pending = new();
    private static readonly ConditionalWeakTable<Player, LockState> Locks = new();

    private sealed class PendingSelection
    {
        internal bool Running;
    }

    private sealed class LockState
    {
        internal ICombatState? Combat;
        internal bool HandLocked;
    }

    internal static async Task ChooseAsync(PlayerChoiceContext context, Player player)
    {
        if (player == null || context == null)
            return;
        if (!HoldsRoseSalt(player))
            return;
        var state = RoseSaltCombatState.For(player);
        if (!state.Active || state.SelectionConfirmed)
            return;
        if (CombatManager.Instance.IsOverOrEnding || player.Creature.IsDead)
            return;

        var pending = Pending.GetOrCreateValue(player);
        if (pending.Running)
            return;
        pending.Running = true;
        try
        {
            if (state.SelectionConfirmed)
                return;

            // The hand shown after P0's refill shuffle is the locked opening hand.
            foreach (var card in PileType.Hand.GetPile(player).Cards)
                state.LockedCards.Add(card);
            MarkHandLocked(player);

            var limit = state.Remaining;
            if (limit <= 0)
            {
                state.SelectionConfirmed = true;
                return;
            }

            var prefs = new CardSelectorPrefs(new LocString(PromptTable, PromptKey), 0, limit);
            IEnumerable<CardModel> chosen;
            try
            {
                chosen = await CardSelectCmd.FromCombatPile(
                    context, PileType.Draw.GetPile(player), player, prefs, CandidateFilter);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (!HoldsRoseSalt(player) || !state.Active ||
                CombatManager.Instance.IsOverOrEnding || player.Creature.IsDead)
                return;

            var ordered = new List<CardModel>();
            var seen = new HashSet<CardModel>(ReferenceEqualityComparer.Instance);
            var cap = Math.Min(limit, Math.Max(0, state.Remaining));
            foreach (var card in chosen)
            {
                if (ordered.Count >= cap)
                    break;
                if (card == null || !card.IsMutable || !ReferenceEquals(card.Owner, player) ||
                    card.Pile?.Type != PileType.Draw || !seen.Add(card))
                    continue;
                ordered.Add(card);
            }

            foreach (var card in ordered)
            {
                if (card.Pile?.Type != PileType.Draw)
                    continue;
                state.SelectedCards.Add(card);
                state.LockedCards.Remove(card);
                await CardPileCmd.Add(card, PileType.Hand);
            }
            state.SelectionConfirmed = true;
        }
        finally
        {
            pending.Running = false;
        }
    }

    internal static bool HoldsRoseSalt(Player? player) =>
        player != null && player.Relics.OfType<RoseSalt>().Any();

    internal static RelicModel? HolderRelic(Player? player) =>
        player?.Relics.OfType<RoseSalt>().FirstOrDefault();

    internal static void MarkHandLocked(Player player)
    {
        var lockState = Locks.GetOrCreateValue(player);
        lockState.Combat = player.Creature.CombatState;
        lockState.HandLocked = true;
    }

    internal static bool IsHandLocked(Player player)
    {
        if (!Locks.TryGetValue(player, out var lockState))
            return false;
        if (!ReferenceEquals(lockState.Combat, player.Creature.CombatState))
        {
            lockState.HandLocked = false;
            lockState.Combat = player.Creature.CombatState;
            return false;
        }
        return lockState.HandLocked;
    }

    internal static void ResetHandLock(Player player)
    {
        if (!Locks.TryGetValue(player, out var lockState))
            return;
        lockState.HandLocked = false;
        lockState.Combat = null;
    }

    internal static bool IsManualPlayLocked(CardModel card)
    {
        if (card == null || !card.IsMutable)
            return false;
        // Only manual hand plays are locked. Cards in Play/Draw/Discard piles keep
        // their native CanPlay result for automatic effects such as Omniscience.
        if (card.Pile?.Type != PileType.Hand)
            return false;
        var owner = card.Owner;
        if (owner == null || !HoldsRoseSalt(owner))
            return false;
        var state = RoseSaltCombatState.For(owner);
        if (!state.Active)
            return false;
        if (state.Remaining <= 0)
            return true;
        if (state.SelectedCards.Contains(card))
            return false;
        return state.LockedCards.Contains(card);
    }

    internal static bool IsAuthorizedDrawOrderViewer(Player? owner) =>
        owner != null && LocalContext.IsMe(owner) && owner.Relics.OfType<KnowingSkullRelic>().Any();

    // A selected instance's copy inherits the selected identity. A locked hand
    // card's copy likewise keeps the locked identity; generated or recycled cards
    // that were never selected or locked never gain an identity.
    internal static void InheritCardIdentity(CardModel source, CardModel clone)
    {
        if (source == null || clone == null || ReferenceEquals(source, clone))
            return;
        if (!source.IsMutable || !clone.IsMutable)
            return;
        var sourceOwner = source.Owner;
        if (sourceOwner == null || !HoldsRoseSalt(sourceOwner))
            return;
        var sourceState = RoseSaltCombatState.For(sourceOwner);
        if (!sourceState.Active)
            return;

        var selected = sourceState.SelectedCards.Contains(source);
        var locked = !selected && sourceState.LockedCards.Contains(source);
        if (!selected && !locked)
            return;

        var cloneOwner = clone.Owner;
        if (cloneOwner == null)
            return;
        if (ReferenceEquals(cloneOwner, sourceOwner))
        {
            if (selected)
            {
                sourceState.SelectedCards.Add(clone);
                sourceState.LockedCards.Remove(clone);
            }
            else
            {
                sourceState.LockedCards.Add(clone);
                sourceState.SelectedCards.Remove(clone);
            }
            return;
        }

        if (!HoldsRoseSalt(cloneOwner))
            return;
        var cloneState = RoseSaltCombatState.For(cloneOwner);
        if (!cloneState.Active)
            return;
        if (selected)
        {
            cloneState.SelectedCards.Add(clone);
            cloneState.LockedCards.Remove(clone);
        }
        else
        {
            cloneState.LockedCards.Add(clone);
            cloneState.SelectedCards.Remove(clone);
        }
    }

    // Beta's CreateCloneForPlayer changes the owner after CreateClone already
    // assigned the clone's identity to the source owner.
    internal static void TransferCloneOwner(CardModel source, CardModel clone)
    {
        if (source == null || clone == null || !source.IsMutable || !clone.IsMutable)
            return;
        var sourceOwner = source.Owner;
        var cloneOwner = clone.Owner;
        if (sourceOwner == null || cloneOwner == null || ReferenceEquals(sourceOwner, cloneOwner))
            return;
        if (!HoldsRoseSalt(sourceOwner))
            return;

        var sourceState = RoseSaltCombatState.For(sourceOwner);
        var wasSelected = sourceState.SelectedCards.Remove(clone);
        var wasLocked = sourceState.LockedCards.Remove(clone);
        if (!wasSelected && !wasLocked)
        {
            InheritCardIdentity(source, clone);
            return;
        }
        if (!HoldsRoseSalt(cloneOwner))
            return;
        var cloneState = RoseSaltCombatState.For(cloneOwner);
        if (!cloneState.Active)
            return;
        if (wasSelected)
        {
            cloneState.SelectedCards.Add(clone);
            cloneState.LockedCards.Remove(clone);
        }
        else
        {
            cloneState.LockedCards.Add(clone);
            cloneState.SelectedCards.Remove(clone);
        }
    }
}
