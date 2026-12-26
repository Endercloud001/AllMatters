using HarmonyLib;
using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;

namespace AllMatters.Relics;

internal sealed class RoseSaltCombatState
{
    private static readonly ConditionalWeakTable<Player, RoseSaltCombatState> States = new();
    private ICombatState? _combat;

    internal static RoseSaltCombatState For(Player player)
    {
        var state = States.GetValue(player, _ => new RoseSaltCombatState());
        if (!ReferenceEquals(state._combat, player.Creature.CombatState))
        {
            state.Clear();
            state._combat = player.Creature.CombatState;
        }
        return state;
    }

    internal bool Active { get; private set; }
    internal CardModel? Pending { get; set; }
    internal int Remaining { get; private set; }
    internal int DrawAttempts { get; private set; }
    internal int RandomSamples { get; private set; }
    internal int Shuffles { get; private set; }
    internal List<CardModel> StartedCards { get; } = [];

    internal void BeginTurn(int amount = 6)
    {
        Active = true;
        Pending = null;
        Remaining = Math.Max(0, amount);
        DrawAttempts = 0;
        RandomSamples = 0;
        Shuffles = 0;
        StartedCards.Clear();
    }

    internal void Clear()
    {
        Active = false;
        Pending = null;
        Remaining = 0;
        DrawAttempts = 0;
        RandomSamples = 0;
        Shuffles = 0;
        StartedCards.Clear();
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
        Remaining--;
        return true;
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


    private static async Task PlaySequentially(PlayerChoiceContext context, Player player, int count,
        CardPilePosition position, bool forceExhaust, Action<CardModel>? cardModification)
    {
        var state = RoseSaltCombatState.For(player);
        var drawPile = PileType.Draw.GetPile(player);
        for (int i = 0; i < count; i++)
        {
            if (!state.CanStart || CombatManager.Instance.IsOverOrEnding || player.Creature.IsDead)
                break;

            bool needsShuffle = drawPile.Cards.Count == 0 && PileType.Discard.GetPile(player).Cards.Count > 0;
            var sourceCards = drawPile.Cards.Count > 0 ? drawPile.Cards : PileType.Discard.GetPile(player).Cards;
            if (!sourceCards.Any(card => IsLegalCandidate(player, card)))
                break;
            if (needsShuffle)
                state.RecordShuffle();
            await CardPileCmd.ShuffleIfNecessary(context, player);

            if (!state.CanStart || CombatManager.Instance.IsOverOrEnding || player.Creature.IsDead)
                break;

            if (drawPile.Cards.Count == 0)
                break;
            state.RecordAttempt(position);
            CardModel? card = position switch
            {
                CardPilePosition.Bottom => drawPile.Cards.LastOrDefault(),
                CardPilePosition.Top => drawPile.Cards.FirstOrDefault(),
                CardPilePosition.Random => player.RunState.Rng.CombatCardSelection.NextItem(drawPile.Cards),
                _ => throw new ArgumentOutOfRangeException(nameof(position), position, null)
            };
            // Unplayable cards stay at the top of the draw pile. Native autoplay
            // would move them to a result pile before the Rose Salt budget check.
            if (card == null || !IsLegalCandidate(player, card))
                break;
            cardModification?.Invoke(card);
            if (!state.CanStart || CombatManager.Instance.IsOverOrEnding || player.Creature.IsDead ||
                card.Pile != drawPile || (cardModification != null && !IsLegalCandidate(player, card)))
                break;

            await CardPileCmd.Add(card, PileType.Play);
            card.ExhaustOnNextPlay = forceExhaust;
            // Native AutoPlay can still reject the card after a pile-change hook.
            // Charge only once its own legality and target checks have passed.
            state.Pending = card;
            try
            {
                await CardCmd.AutoPlay(context, card, null);
                if (state.Pending == card)
                    break;
            }
            finally
            {
                state.Pending = null;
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

[HarmonyPatch(typeof(Hook), nameof(Hook.BeforeCardAutoPlayed))]
internal static class RoseSaltAutoPlayStartPatch
{
    private static void Prefix(CardModel card)
    {
        if (!card.Owner.Relics.OfType<RoseSalt>().Any())
            return;
        var state = RoseSaltCombatState.For(card.Owner);
        if (state.Pending != card)
            return;
        state.Pending = null;
        state.Start(card);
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
                state.Clear();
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
        if (!state.CanStart || CombatManager.Instance.IsOverOrEnding || player.Creature.IsDead ||
            PileType.Draw.GetPile(player).Cards.Count >= state.Remaining ||
            PileType.Discard.GetPile(player).Cards.Count == 0)
            return;
        state.RecordShuffle();
        await CardPileCmd.Shuffle(context, player);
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
