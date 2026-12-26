using HarmonyLib;
using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;

namespace AllMatters.Relics;

/// <summary>
/// Combat-owned state for Rose Salt. The relic implementation owns when a turn is
/// opened and cleared. This seam only governs direct draw-pile autoplay.
/// </summary>
internal sealed class RoseSaltCombatState
{
    private static readonly ConditionalWeakTable<Player, RoseSaltCombatState> States = new();

    internal static RoseSaltCombatState For(Player player) => States.GetValue(player, _ => new());

    internal int Remaining { get; private set; }
    internal int DrawAttempts { get; private set; }
    internal int RandomSamples { get; private set; }
    internal int Shuffles { get; private set; }
    internal List<CardModel> StartedCards { get; } = [];

    internal void BeginTurn(int amount = 6)
    {
        Remaining = Math.Max(0, amount);
        DrawAttempts = 0;
        RandomSamples = 0;
        Shuffles = 0;
        StartedCards.Clear();
    }

    internal void Clear()
    {
        Remaining = 0;
        DrawAttempts = 0;
        RandomSamples = 0;
        Shuffles = 0;
        StartedCards.Clear();
    }

    internal bool CanStart => Remaining > 0;

    internal bool Start(CardModel card)
    {
        if (!CanStart)
            return false;
        Remaining--;
        StartedCards.Add(card);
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
[HarmonyPatch(typeof(CardPileCmd), nameof(CardPileCmd.AutoPlayFromDrawPile),
    [typeof(PlayerChoiceContext), typeof(Player), typeof(int), typeof(CardPilePosition), typeof(bool), typeof(Action<CardModel>)])]
internal static class RoseSaltAutoPlayFromDrawPilePatch
{
    private static bool Prefix(PlayerChoiceContext choiceContext, Player player, int count,
        CardPilePosition position, bool forceExhaust, Action<CardModel> cardModification, ref Task __result)
    {
        if (!HasRoseSalt(player))
            return true;

        __result = PlaySequentially(choiceContext, player, count, position, forceExhaust, cardModification);
        return false;
    }

    private static bool HasRoseSalt(Player player) =>
        player.Relics.Any(relic => relic.GetType().Name is "RoseSalt" or "RoseSaltRelic");

    private static async Task PlaySequentially(PlayerChoiceContext context, Player player, int count,
        CardPilePosition position, bool forceExhaust, Action<CardModel> cardModification)
    {
        var state = RoseSaltCombatState.For(player);
        var drawPile = PileType.Draw.GetPile(player);
        for (int i = 0; i < count && state.CanStart; i++)
        {
            if (CombatManager.Instance.IsOverOrEnding || player.Creature.IsDead)
                break;

            bool needsShuffle = drawPile.Cards.Count == 0 && PileType.Discard.GetPile(player).Cards.Count > 0;
            if (needsShuffle)
                state.RecordShuffle();
            await CardPileCmd.ShuffleIfNecessary(context, player);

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
            if (card == null || card.Keywords.Contains(CardKeyword.Unplayable))
                break;

            cardModification(card);
            await CardPileCmd.Add(card, PileType.Play);
            if (!state.Start(card))
                break;
            card.ExhaustOnNextPlay = forceExhaust;
            await CardCmd.AutoPlay(context, card, null);
        }
    }
}
