using HarmonyLib;
using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;

namespace AllMatters.Relics;

/// <summary>
/// Combat-owned state for Rose Salt. The relic implementation owns when a turn is
/// opened and cleared. This seam only governs direct draw-pile autoplay.
/// </summary>
internal sealed class RoseSaltCombatState
{
    private static readonly ConditionalWeakTable<Player, RoseSaltCombatState> States = new();
    private static readonly List<WeakReference<Player>> KnownPlayers = [];

    internal static RoseSaltCombatState For(Player player)
    {
        var state = States.GetValue(player, _ =>
        {
            KnownPlayers.Add(new WeakReference<Player>(player));
            return new RoseSaltCombatState();
        });
        return state;
    }

    internal static void ClearAll()
    {
        foreach (var reference in KnownPlayers.ToArray())
            if (reference.TryGetTarget(out var player) && States.TryGetValue(player, out var state))
                state.Clear();
        KnownPlayers.RemoveAll(reference => !reference.TryGetTarget(out _));
    }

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
        if (!HasRoseSalt(player))
            return true;

        var cardModification = __args.Length > 5 ? __args[5] as Action<CardModel> : null;
        __result = PlaySequentially(choiceContext, player, count, position, forceExhaust, cardModification);
        return false;
    }

    private static IEnumerable<System.Reflection.MethodBase> TargetMethods() =>
        AccessTools.GetDeclaredMethods(typeof(CardPileCmd)).Where(method =>
            method.Name == nameof(CardPileCmd.AutoPlayFromDrawPile) &&
            method.GetParameters().Length is 5 or 6);

    private static bool HasRoseSalt(Player player) =>
        player.Relics.Any(relic => relic.GetType().Name is "RoseSalt" or "RoseSaltRelic");

    private static async Task PlaySequentially(PlayerChoiceContext context, Player player, int count,
        CardPilePosition position, bool forceExhaust, Action<CardModel>? cardModification)
    {
        var state = RoseSaltCombatState.For(player);
        var drawPile = PileType.Draw.GetPile(player);
        for (int i = 0; i < count && state.CanStart; i++)
        {
            if (CombatManager.Instance.IsOverOrEnding || player.Creature.IsDead)
                break;

            bool needsShuffle = drawPile.Cards.Count == 0 && PileType.Discard.GetPile(player).Cards.Count > 0;
            var sourceCards = drawPile.Cards.Count > 0 ? drawPile.Cards : PileType.Discard.GetPile(player).Cards;
            if (!sourceCards.Any(card => IsLegalCandidate(player, card)))
                break;
            if (needsShuffle)
                state.RecordShuffle();
            await CardPileCmd.ShuffleIfNecessary(context, player);

            if (CombatManager.Instance.IsOverOrEnding || player.Creature.IsDead)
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
            // Query the same play gate before moving the card. This keeps cards
            // blocked by a hook in their original draw-pile position as well.
            cardModification?.Invoke(card);
            if (!state.Start(card))
                break;
            await CardPileCmd.Add(card, PileType.Play);
            card.ExhaustOnNextPlay = forceExhaust;
            await CardCmd.AutoPlay(context, card, null);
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

[HarmonyPatch(typeof(MegaCrit.Sts2.Core.Hooks.Hook), nameof(MegaCrit.Sts2.Core.Hooks.Hook.AfterAutoPostPlayPhaseEntered))]
internal static class RoseSaltTurnStartPatch
{
    private static void Postfix(Player player, ref Task __result)
    {
        if (!HasRoseSalt(player))
            return;
        __result = ResetAfterAutoPlay(__result, player);
    }

    private static async Task ResetAfterAutoPlay(Task original, Player player)
    {
        await original;
        RoseSaltCombatState.For(player).BeginTurn();
    }

    private static bool HasRoseSalt(Player player) =>
        player.Relics.Any(relic => relic.GetType().Name is "RoseSalt" or "RoseSaltRelic");
}

[HarmonyPatch(typeof(MegaCrit.Sts2.Core.Hooks.Hook), nameof(MegaCrit.Sts2.Core.Hooks.Hook.AfterCombatEnd))]
internal static class RoseSaltCombatEndPatch
{
    private static void Postfix() => RoseSaltCombatState.ClearAll();
}

// Both game branches retain this private transition method, while its parameter
// list differs. A parameterless prefix therefore works against both assemblies.
[HarmonyPatch(typeof(CombatManager), "AfterAllPlayersReadyToBeginEnemyTurn")]
internal static class RoseSaltEnemyTurnPatch
{
    private static void Prefix() => RoseSaltCombatState.ClearAll();
}

[HarmonyPatch(typeof(RelicCmd), nameof(RelicCmd.Remove))]
internal static class RoseSaltRelicRemovedPatch
{
    private static void Prefix(RelicModel relic)
    {
        if (relic.GetType().Name is "RoseSalt" or "RoseSaltRelic" && relic.Owner != null)
            RoseSaltCombatState.For(relic.Owner).Clear();
    }
}
