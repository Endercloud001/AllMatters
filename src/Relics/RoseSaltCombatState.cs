using AllMatters.Powers;
using HarmonyLib;
using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Extensions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Random;

namespace AllMatters.Relics;

internal sealed class RoseSaltCombatState(Player owner)
{
    private static readonly ConditionalWeakTable<Player, RoseSaltCombatState> States = new();
    private ICombatState? _combat;
    private RoseSaltPower? _power;
    private RoseSaltPower? _pendingRemoval;

    internal static RoseSaltCombatState For(Player player)
    {
        var state = States.GetValue(player, static p => new RoseSaltCombatState(p));
        if (!ReferenceEquals(state._combat, player.Creature.CombatState))
        {
            state.Clear();
            state._combat = player.Creature.CombatState;
        }
        return state;
    }

    internal bool Active { get; private set; }
    internal bool ForcedEndRequested { get; private set; }
    internal CardModel? PendingDrawPileAutoPlayCard { get; set; }
    internal int PendingDrawPileAutoPlayIndex { get; set; } = -1;
    internal Action<List<CardModel>>? PendingShuffleCheck { get; set; }
    // A selected instance stays eligible across pile changes. Membership is independent
    // of the ordered choice result used for movement and synchronization.
    internal HashSet<CardModel> SelectedCards { get; } = new(ReferenceEqualityComparer.Instance);
    internal HashSet<CardModel> LockedCards { get; } = new(ReferenceEqualityComparer.Instance);
    internal bool SelectionConfirmed { get; set; }
    internal int Remaining => Active ? _power?.Amount ?? 0 : 0;
    internal int DrawAttempts { get; private set; }
    internal int RandomSamples { get; private set; }
    internal int Shuffles { get; private set; }
    internal List<CardModel> StartedCards { get; } = [];

    internal void BeginTurn(int amount = 6)
    {
        _pendingRemoval = null;
        Active = true;
        SelectionConfirmed = false;
        SelectedCards.Clear();
        LockedCards.Clear();
        PendingShuffleCheck = null;
        ForcedEndRequested = false;
        PendingDrawPileAutoPlayCard = null;
        PendingDrawPileAutoPlayIndex = -1;
        DrawAttempts = 0;
        RandomSamples = 0;
        Shuffles = 0;
        StartedCards.Clear();

        // This runs synchronously before the first native turn listener. Applying a delta
        // through PowerCmd would let modifiers change the reset value or stack it twice.
        var existing = owner.Creature.GetPower<RoseSaltPower>();
        TrackPower(existing);
        if (amount <= 0)
            RemovePower();
        else if (existing != null)
            existing.SetAmount(amount);
        else
        {
            var power = (RoseSaltPower)ModelDb.Power<RoseSaltPower>().ToMutable();
            TrackPower(power);
            power.ApplyInternal(owner.Creature, amount);
        }
    }

    internal void Clear(bool keepPower = false)
    {
        _pendingRemoval = null;
        Active = false;
        SelectionConfirmed = false;
        SelectedCards.Clear();
        LockedCards.Clear();
        PendingShuffleCheck = null;
        ForcedEndRequested = false;
        PendingDrawPileAutoPlayCard = null;
        PendingDrawPileAutoPlayIndex = -1;
        DrawAttempts = 0;
        RandomSamples = 0;
        Shuffles = 0;
        StartedCards.Clear();
        if (!keepPower)
            RemovePower();
    }

    private void TrackPower(RoseSaltPower? power)
    {
        if (_power == power)
            return;
        if (_power != null)
            _power.Removed -= OnPowerRemoving;
        _power = power;
        if (_power != null)
            _power.Removed += OnPowerRemoving;
    }

    private void RemovePower(bool spent = false)
    {
        var power = _power;
        TrackPower(null);
        if (spent)
            power?.SetAmount(0);
        if (power != null && owner.Creature.GetPower<RoseSaltPower>() == power)
            power.RemoveInternal();
    }

    // Removed runs before Creature.PowerRemoved. Close the budget immediately, but
    // wait for this instance's AfterRemoved before dispatching the end of the turn.
    private void OnPowerRemoving()
    {
        var power = _power;
        TrackPower(null);
        if (power == null || !Active || !owner.Relics.OfType<RoseSalt>().Any())
            return;
        _pendingRemoval = power;
        ForcedEndRequested = true;
    }

    internal void OnPowerRemoved(RoseSaltPower power)
    {
        if (_pendingRemoval != power)
            return;
        _pendingRemoval = null;
        RoseSaltReplay.TryConsumeForcedEndIfIdle(owner);
    }

    internal bool CanStart => Remaining > 0;

    internal bool Start(CardModel card)
    {
        if (!TryStart())
            return false;
        StartedCards.Add(card);
        return true;
    }

    internal bool TryStart()
    {
        if (!CanStart)
            return false;
        var power = _power!;
        if (power.Amount == 1)
        {
            // Precharged autoplay has no play frame yet. Only CompletePlay may dispatch
            // this request once the final card and its nested effects have settled.
            ForcedEndRequested = true;
            RemovePower(spent: true);
        }
        else
            power.SetAmount(power.Amount - 1);
        return true;
    }

    // The outer play resolution consumes this once, after nested effects and victory checks.
    internal bool TryConsumeForcedEndRequest(bool combatWon)
    {
        if (!ForcedEndRequested || (_pendingRemoval != null && !combatWon))
            return false;
        ForcedEndRequested = false;
        return !combatWon && !CombatManager.Instance.IsOverOrEnding;
    }

    internal void RecordAttempt(CardPilePosition position)
    {
        DrawAttempts++;
        if (position == CardPilePosition.Random)
            RandomSamples++;
    }

    internal void RecordShuffle() => Shuffles++;
}

/// <summary>
/// Replaces the native batch prefetch for Rose Salt holders with a sequential
/// draw/play loop. Cards beyond the available budget are never moved from draw.
/// </summary>
[HarmonyPatch]
internal static class RoseSaltAutoPlayFromDrawPilePatch
{
    private static bool Prefix(PlayerChoiceContext choiceContext, Player player, int count,
        CardPilePosition position, bool forceExhaust, ref Task __result, object[] __args)
    {
        if (!player.Relics.OfType<RoseSalt>().Any() || !RoseSaltCombatState.For(player).Active)
            return true;

        var cardModification = __args.Length > 5 ? __args[5] as Action<CardModel> : null;
        __result = PlaySequentially(choiceContext, player, count, position, forceExhaust, cardModification);
        return false;
    }

    private static IEnumerable<System.Reflection.MethodBase> TargetMethods() =>
        AccessTools.GetDeclaredMethods(typeof(CardPileCmd)).Where(method =>
            method.Name == nameof(CardPileCmd.AutoPlayFromDrawPile) &&
            method.GetParameters().Length is 5 or 6);

    private static Rng CopyRng(Rng rng)
    {
#if STS2_PUBLIC
        return new Rng(rng.Seed, rng.Counter);
#else
        return new Rng(rng.ToSerializable());
#endif
    }

    private static CardModel? SelectCandidate(IReadOnlyList<CardModel> cards, CardPilePosition position, Rng selection) =>
        position switch
        {
            CardPilePosition.Bottom => cards.LastOrDefault(),
            CardPilePosition.Top => cards.FirstOrDefault(),
            CardPilePosition.Random => selection.NextItem(cards),
            _ => throw new ArgumentOutOfRangeException(nameof(position), position, null)
        };

    private static bool CanPlayAfterShuffle(Player player, CardPilePosition position)
    {
        var discard = PileType.Discard.GetPile(player).Cards;
        if (discard.Count == 0 || player.Creature.CombatState == null)
            return false;
        var preview = discard.ToList();
        preview.StableShuffle(CopyRng(player.RunState.Rng.Shuffle));
        var candidate = ShuffleCandidate(position, preview, CopyRng(player.RunState.Rng.CombatCardSelection));
        return candidate != null && IsLegalCandidate(player, candidate);
    }

    private static CardModel? ShuffleCandidate(CardPilePosition position, List<CardModel> preview, Rng selection)
    {
        if (CombatManager.Instance.DebugForcedTopCardOnNextShuffle is { } forced && preview.Remove(forced))
            preview.Insert(0, forced);
        return SelectCandidate(preview, position, selection);
    }

    private sealed class RejectedShuffle : Exception { }

    // Both branches call this void hook after randomizing a local list but before moving any cards.
    // Unwind only our own shuffle if a listener changed the actual candidate to an illegal card.
    [HarmonyPatch(typeof(Hook), nameof(Hook.ModifyShuffleOrder))]
    private static class FinalShuffleOrder
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Player player, List<CardModel> cards, bool isInitialShuffle)
        {
            if (isInitialShuffle || !player.Relics.OfType<RoseSalt>().Any())
                return;
            var state = RoseSaltCombatState.For(player);
            var check = state.PendingShuffleCheck;
            state.PendingShuffleCheck = null;
            check?.Invoke(cards);
        }
    }

    private static async Task PlaySequentially(PlayerChoiceContext context, Player player, int count,
        CardPilePosition position, bool forceExhaust, Action<CardModel>? cardModification)
    {
        var state = RoseSaltCombatState.For(player);
        var drawPile = PileType.Draw.GetPile(player);
        for (int i = 0; i < count; i++)
        {
            if (!state.CanStart || CombatManager.Instance.IsOverOrEnding || player.Creature.IsDead)
                break;

            CardModel? modified = null;
            if (drawPile.Cards.Count == 0)
            {
                if (!CanPlayAfterShuffle(player, position))
                    break;
                state.PendingShuffleCheck = cards =>
                {
                    if (!state.CanStart || CombatManager.Instance.IsOverOrEnding || player.Creature.IsDead)
                        throw new RejectedShuffle();
                    // A modifier may itself use CombatCardSelection. Reserve its actual
                    // instance first, just as the native six-argument overload does.
                    var selection = player.RunState.Rng.CombatCardSelection;
                    var candidate = ShuffleCandidate(position, cards.ToList(),
                        cardModification == null ? CopyRng(selection) : selection);
                    if (candidate == null || !IsLegalCandidate(player, candidate))
                        throw new RejectedShuffle();
                    // Beta's modifier can veto the card. Apply it once, after shuffle
                    // listeners have picked the real order but before discard moves.
                    if (cardModification == null)
                        return;
                    state.RecordAttempt(position);
                    cardModification(candidate);
                    modified = candidate;
                    if (!state.CanStart || CombatManager.Instance.IsOverOrEnding || player.Creature.IsDead ||
                        candidate.Pile?.Type != PileType.Discard || !IsLegalCandidate(player, candidate))
                        throw new RejectedShuffle();
                };
                try
                {
                    await CardPileCmd.ShuffleIfNecessary(context, player);
                    state.RecordShuffle();
                }
                catch (RejectedShuffle)
                {
                    break;
                }
                finally
                {
                    state.PendingShuffleCheck = null;
                }
            }

            if (!state.CanStart || CombatManager.Instance.IsOverOrEnding || player.Creature.IsDead)
                break;

            if (drawPile.Cards.Count == 0)
                break;
            if (modified == null)
                state.RecordAttempt(position);
            var card = modified ?? SelectCandidate(drawPile.Cards, position, player.RunState.Rng.CombatCardSelection);
            // Unplayable cards stay at the top of the draw pile. Native autoplay
            // would move them to a result pile before the Rose Salt budget check.
            if (card == null || !IsLegalCandidate(player, card))
                break;
            if (modified == null)
                cardModification?.Invoke(card);
            if (!state.CanStart || CombatManager.Instance.IsOverOrEnding || player.Creature.IsDead ||
                card.Pile != drawPile || (cardModification != null && !IsLegalCandidate(player, card)))
                break;

            // Native AutoPlay expects draw-pile callers to move the card into Play first.
            // This is the visible draw-to-play movement and keeps pile counts truthful.
            bool previousExhaust = card.ExhaustOnNextPlay;
            state.PendingDrawPileAutoPlayIndex = drawPile.Cards.IndexOf(card);
            await CardPileCmd.Add(card, PileType.Play);
            card.ExhaustOnNextPlay = forceExhaust;
            state.PendingDrawPileAutoPlayCard = card;
            try
            {
                await CardCmd.AutoPlay(context, card, null);
                if (state.PendingDrawPileAutoPlayCard == card)
                    break;
            }
            finally
            {
                if (state.PendingDrawPileAutoPlayCard == card)
                    card.ExhaustOnNextPlay = previousExhaust;
                state.PendingDrawPileAutoPlayCard = null;
                state.PendingDrawPileAutoPlayIndex = -1;
            }
        }
    }

    private static bool IsLegalCandidate(Player player, CardModel card)
    {
        if (card.Keywords.Contains(CardKeyword.Unplayable))
            return false;
        var combatState = player.Creature.CombatState;
        if (combatState == null)
            return false;
        if (card.TargetType == TargetType.AnyEnemy && !combatState.HittableEnemies.Any())
            return false;
        if (card.TargetType == TargetType.AnyAlly && !combatState.Allies.Any(creature => creature.IsAlive && creature.IsPlayer && creature != player.Creature))
            return false;
        return Hook.ShouldPlay(combatState, card, out _, AutoPlayType.Default);
    }
}

// AutoPlay routes a late rejection through this helper, which otherwise moves even a draw-pile card.
[HarmonyPatch(typeof(CardCmd), "MoveToResultPileWithoutPlaying")]
internal static class RoseSaltRejectedAutoPlayPatch
{
    private static bool Prefix(CardModel card, ref Task __result)
    {
        if (!card.Owner.Relics.OfType<RoseSalt>().Any() ||
            RoseSaltCombatState.For(card.Owner).PendingDrawPileAutoPlayCard != card)
            return true;
        // Late native rejection happens after the real draw-to-play move. Restore
        // the exact instance silently so an over-limit attempt remains in Draw.
        if (card.Pile?.Type == PileType.Play)
        {
            var state = RoseSaltCombatState.For(card.Owner);
            int index = state.PendingDrawPileAutoPlayIndex;
            card.Pile.RemoveInternal(card);
            PileType.Draw.GetPile(card.Owner).AddInternal(card, index, silent: true);
        }
        __result = Task.CompletedTask;
        return false;
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.BeforeCardAutoPlayed))]
internal static class RoseSaltAutoPlayStartPatch
{
    private static void Prefix(CardModel card)
    {
        if (!card.Owner.Relics.OfType<RoseSalt>().Any())
            return;
        var state = RoseSaltCombatState.For(card.Owner);
        if (state.PendingDrawPileAutoPlayCard != card)
            return;
        state.PendingDrawPileAutoPlayCard = null;
        if (state.Start(card))
            RoseSaltReplay.MarkPrecharged(card);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.BeforeSideTurnStart))]
internal static class RoseSaltTurnStartPatch
{
    private static void Prefix(ICombatState combatState, CombatSide side, IReadOnlyList<Creature> participants)
    {
        foreach (var player in combatState.Players)
        {
            if (!player.Relics.OfType<RoseSalt>().Any())
                continue;
            var state = RoseSaltCombatState.For(player);
            if (side == CombatSide.Player && participants.Contains(player.Creature))
                state.BeginTurn();
            else
                state.Clear(keepPower: true);
        }
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterAutoPrePlayPhaseEntered))]
internal static class RoseSaltAfterAutoPlayPatch
{
    private static void Postfix(HookPlayerChoiceContext playerChoiceContext, Player player, ref Task __result)
    {
        if (player.Relics.OfType<RoseSalt>().Any())
            __result = RefillAfterAutoPlay(__result, playerChoiceContext, player);
    }

    private static async Task RefillAfterAutoPlay(Task original, PlayerChoiceContext context, Player player)
    {
        await original;
        var state = RoseSaltCombatState.For(player);
        if (!state.CanStart || state.SelectionConfirmed || CombatManager.Instance.IsOverOrEnding || player.Creature.IsDead)
            return;
        if (PileType.Draw.GetPile(player).Cards.Count < state.Remaining &&
            PileType.Discard.GetPile(player).Cards.Count > 0)
        {
            state.RecordShuffle();
            await CardPileCmd.Shuffle(context, player);
        }
        if (state.CanStart && !CombatManager.Instance.IsOverOrEnding && player.Creature.IsAlive)
            await RoseSaltSelection.ChooseAsync(context, player);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterCombatEnd))]
internal static class RoseSaltCombatEndPatch
{
    private static void Prefix(ICombatState? combatState)
    {
        if (combatState == null)
            return;
        foreach (var player in combatState.Players)
            RoseSaltCombatState.For(player).Clear();
    }
}

[HarmonyPatch(typeof(RelicCmd), nameof(RelicCmd.Remove))]
internal static class RoseSaltRelicRemovedPatch
{
    private static void Prefix(RelicModel relic)
    {
        if (relic is RoseSalt && relic.Owner != null)
            RoseSaltCombatState.For(relic.Owner).Clear();
    }
}
