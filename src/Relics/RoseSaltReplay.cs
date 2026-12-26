using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using AllMatters.Cards;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;

namespace AllMatters.Relics;

/// <summary>
/// Per-round Rose Salt budget gate for CardModel.OnPlayWrapper (replays, Omniscience,
/// direct draw-pile plays, and nested plays). P0 charges round 0 of AutoPlayFromDrawPile
/// in Hook.BeforeCardAutoPlayed; this layer tracks that precharge per async call so
/// round 0 is never double-charged, re-checks every subsequent round before hooks/history,
/// and consumes ForcedEndRequested only after the outermost play settles.
/// </summary>
internal static class RoseSaltReplay
{
    private sealed class OwnerDepth
    {
        internal int ActiveDepth;
    }

    internal sealed class PrechargeBox
    {
        internal CardModel? PrechargedCard;
    }

    internal sealed class PlayFrame(
        CardModel card,
        Player owner,
        bool counted,
        bool firstRoundAlreadyCharged,
        bool trackDepth,
        PlayFrame? parent)
    {
        internal CardModel Card { get; } = card;
        internal Player Owner { get; } = owner;
        internal bool Counted { get; } = counted;
        internal bool FirstRoundAlreadyCharged { get; } = firstRoundAlreadyCharged;
        internal bool TrackDepth { get; } = trackDepth;
        internal PlayFrame? Parent { get; } = parent;
    }

    private sealed class CombatVictoryTracker
    {
        internal bool SawPrimaryEnemy;
    }

    private static readonly ConditionalWeakTable<Player, OwnerDepth> Depths = new();
    private static readonly ConditionalWeakTable<ICombatState, CombatVictoryTracker> CombatTrackers = new();
    internal static readonly AsyncLocal<PrechargeBox?> CurrentPrecharge = new();
    internal static readonly AsyncLocal<PlayFrame?> CurrentFrame = new();

    internal static void ObserveEnemies(ICombatState? combatState)
    {
        if (combatState != null && combatState.Enemies.Any(enemy => enemy != null && enemy.IsPrimaryEnemy))
            CombatTrackers.GetOrCreateValue(combatState).SawPrimaryEnemy = true;
    }

    internal static void MarkPrecharged(CardModel card)
    {
        if (CurrentPrecharge.Value is { } box)
            box.PrechargedCard = card;
    }

    internal static bool HasActivePlay(Player owner)
        => Depths.TryGetValue(owner, out var depth) && depth.ActiveDepth > 0;

    internal static void EnterPlay(PlayFrame frame)
    {
        ObserveEnemies(frame.Card.CombatState ?? frame.Owner.Creature.CombatState);
        if (frame.TrackDepth)
            Depths.GetOrCreateValue(frame.Owner).ActiveDepth++;
    }

    internal static async Task CompletePlay(Task nativePlay, PlayFrame frame)
    {
        try
        {
            await nativePlay;
        }
        finally
        {
            if (frame.TrackDepth && Depths.TryGetValue(frame.Owner, out var depth))
                depth.ActiveDepth = Math.Max(0, depth.ActiveDepth - 1);
            TryConsumeForcedEndIfIdle(frame.Owner);
        }
    }

    internal static async Task SkipBlockedCard(
        CardModel card,
        PlayerChoiceContext choiceContext,
        bool fromOmniscience,
        bool skipCardPileVisuals)
    {
        if (card.Type == CardType.Power)
        {
            if (fromOmniscience || card.Pile?.Type == PileType.Play)
                await CardPileCmd.RemoveFromCombat(card, skipCardPileVisuals);
            return;
        }

        if (fromOmniscience || (card.Pile?.Type == PileType.Play && card.Keywords.Contains(CardKeyword.Exhaust)))
        {
            if (card.Pile != null && card.Pile.Type != PileType.Exhaust)
                await CardCmd.Exhaust(choiceContext, card, causedByEthereal: false, skipCardPileVisuals);
        }
    }

    internal static bool CanBeginRound(CardModel card, int playIndex)
    {
        var frame = FindFrame(card);
        if (frame == null || !frame.Counted)
            return true;

        var owner = card.Owner;
        if (!owner.Relics.OfType<RoseSalt>().Any())
            return true;

        var combatState = card.CombatState ?? owner.Creature.CombatState;
        if (IsCombatWon(combatState))
        {
            ClearOnVictory(owner);
            return false;
        }
        if (!CombatManager.Instance.IsInProgress || owner.Creature.IsDead)
            return false;

        var state = RoseSaltCombatState.For(owner);
        if (!state.Active)
            return true;

        if (playIndex == 0 && frame.FirstRoundAlreadyCharged)
            return true;

        return state.Start(card);
    }

    internal static bool IsCombatWon(ICombatState? combatState)
    {
        if (combatState == null || CombatManager.Instance.IsAboutToLose ||
            combatState.Players.All(player => player.Creature.IsDead))
            return false;
        if (CombatManager.Instance.IsEnding)
            return true;

        ObserveEnemies(combatState);
        if (combatState.Enemies.Any(enemy => enemy != null && enemy.IsPrimaryEnemy && enemy.IsAlive))
            return false;

        bool sawPrimary = CombatTrackers.TryGetValue(combatState, out var tracker) && tracker.SawPrimaryEnemy;
        return sawPrimary && !Hook.ShouldStopCombatFromEnding(combatState);
    }

    internal static void ClearOnVictory(Player owner)
    {
        var state = RoseSaltCombatState.For(owner);
        state.TryConsumeForcedEndRequest(combatWon: true);
        state.Clear();
    }

    internal static void TryConsumeForcedEndIfIdle(Player owner)
    {
        if (!owner.Relics.OfType<RoseSalt>().Any())
            return;

        var combatState = owner.Creature.CombatState;
        if (IsCombatWon(combatState))
        {
            ClearOnVictory(owner);
            return;
        }

        if (HasActivePlay(owner) || OmniscienceResolution.HasPendingWork(owner))
            return;

        var state = RoseSaltCombatState.For(owner);
        if (owner.Creature.IsDead)
        {
            state.TryConsumeForcedEndRequest(combatWon: false);
            return;
        }

        // Only consume and dispatch EndTurn during a real active player turn.
        // Headless P0 tests keep Phase == PlayerTurnPhase.None so they can inspect ForcedEndRequested.
        if (!CombatManager.Instance.IsInProgress || CombatManager.Instance.IsOverOrEnding ||
            CombatManager.Instance.IsAboutToLose ||
            combatState == null || combatState.CurrentSide != CombatSide.Player ||
            owner.PlayerCombatState?.Phase != PlayerTurnPhase.Play)
            return;

        if (state.TryConsumeForcedEndRequest(combatWon: false))
            PlayerCmd.EndTurn(owner, canBackOut: false);
    }

    private static PlayFrame? FindFrame(CardModel card)
    {
        for (var frame = CurrentFrame.Value; frame != null; frame = frame.Parent)
        {
            if (ReferenceEquals(frame.Card, card))
                return frame;
        }
        return null;
    }
}

[HarmonyPatch(typeof(PlayerCombatState), nameof(PlayerCombatState.Phase), MethodType.Setter)]
internal static class RoseSaltPlayPhaseEntered
{
    private static readonly FieldInfo PlayerField =
        AccessTools.Field(typeof(PlayerCombatState), "_player")
        ?? throw new MissingFieldException(typeof(PlayerCombatState).FullName, "_player");

    private static void Postfix(PlayerCombatState __instance, PlayerTurnPhase value)
    {
        if (value != PlayerTurnPhase.Play)
            return;
        if (PlayerField.GetValue(__instance) is Player player)
            RoseSaltReplay.TryConsumeForcedEndIfIdle(player);
    }
}

[HarmonyPatch(typeof(CardCmd), nameof(CardCmd.AutoPlay))]
internal static class RoseSaltAutoPlayPrechargeScope
{
    private static void Prefix(CardModel card, out RoseSaltReplay.PrechargeBox? __state)
    {
        __state = RoseSaltReplay.CurrentPrecharge.Value;
        if (card.Owner.Relics.OfType<RoseSalt>().Any() && RoseSaltCombatState.For(card.Owner).Active)
            RoseSaltReplay.CurrentPrecharge.Value = new RoseSaltReplay.PrechargeBox();
    }

    private static void Postfix(RoseSaltReplay.PrechargeBox? __state)
    {
        RoseSaltReplay.CurrentPrecharge.Value = __state;
    }
}

[HarmonyPatch(typeof(CardModel), nameof(CardModel.OnPlayWrapper))]
internal static class RoseSaltOnPlayTracker
{
    private static bool Prefix(
        CardModel __instance,
        PlayerChoiceContext choiceContext,
        bool skipCardPileVisuals,
        out RoseSaltReplay.PlayFrame __state,
        ref Task __result)
    {
        bool precharged = false;
        if (RoseSaltReplay.CurrentPrecharge.Value is { } box && ReferenceEquals(box.PrechargedCard, __instance))
        {
            precharged = true;
            box.PrechargedCard = null;
        }

        var owner = __instance.Owner;
        bool hasRoseSalt = owner.Relics.OfType<RoseSalt>().Any();
        var state = hasRoseSalt ? RoseSaltCombatState.For(owner) : null;
        bool active = state is { Active: true };
        bool fromOmniscience = OmniscienceResolution.IsRepeating(__instance);
        bool counted = active &&
            (precharged ||
             state!.SelectedCards.Contains(__instance) ||
             fromOmniscience ||
             __instance.Pile?.Type == PileType.Draw);

        var frame = new RoseSaltReplay.PlayFrame(
            __instance,
            owner,
            counted,
            precharged,
            active,
            RoseSaltReplay.CurrentFrame.Value);
        RoseSaltReplay.CurrentFrame.Value = frame;
        RoseSaltReplay.EnterPlay(frame);
        __state = frame;

        if (counted && !precharged)
        {
            var combatState = __instance.CombatState ?? owner.Creature.CombatState;
            bool won = RoseSaltReplay.IsCombatWon(combatState);
            if (won)
                RoseSaltReplay.ClearOnVictory(owner);
            if (won || !CombatManager.Instance.IsInProgress || owner.Creature.IsDead || !state!.CanStart)
            {
                __result = RoseSaltReplay.SkipBlockedCard(__instance, choiceContext, fromOmniscience, skipCardPileVisuals);
                return false;
            }
        }

        return true;
    }

    private static void Postfix(RoseSaltReplay.PlayFrame __state, ref Task __result)
    {
        RoseSaltReplay.CurrentFrame.Value = __state.Parent;
        if (__state.TrackDepth)
            __result = RoseSaltReplay.CompletePlay(__result, __state);
    }
}

[HarmonyPatch]
internal static class RoseSaltOnPlayLoopTranspiler
{
    private static MethodBase TargetMethod() =>
        AccessTools.AsyncMoveNext(AccessTools.Method(typeof(CardModel), nameof(CardModel.OnPlayWrapper)))
        ?? throw new MissingMethodException(typeof(CardModel).FullName, "OnPlayWrapper MoveNext");

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator il)
    {
        var code = instructions.ToList();
        var setPlayIndex = AccessTools.PropertySetter(typeof(CardModel), nameof(CardModel.CurrentPlayIndex))
            ?? throw new MissingMethodException(typeof(CardModel).FullName, "set_CurrentPlayIndex");

        // Locate the unique `CurrentPlayIndex = i;` inside the play loop:
        //   ldloc.* (card)
        //   ldarg.0
        //   ldfld <int32 playIndex>
        //   call CardModel::set_CurrentPlayIndex(int32)
        int insertAt = -1;
        CodeInstruction? loadCard = null;
        FieldInfo? indexField = null;
        for (int i = 3; i < code.Count; i++)
        {
            if (!code[i].Calls(setPlayIndex))
                continue;
            if (code[i - 1].opcode != OpCodes.Ldfld || code[i - 1].operand is not FieldInfo field || field.FieldType != typeof(int))
                continue;
            if (code[i - 2].opcode != OpCodes.Ldarg_0)
                continue;
            if (!IsLoadLocal(code[i - 3]))
                continue;
            insertAt = i - 3;
            loadCard = code[i - 3];
            indexField = field;
            break;
        }

        if (insertAt < 0 || loadCard == null || indexField == null)
            throw new InvalidOperationException("Could not locate CardModel.OnPlayWrapper loop entry (CurrentPlayIndex = i).");

        // Locate the loop back-edge `blt` targeting either insertAt (public)
        // or the native IsOverOrEnding check right before insertAt (beta).
        int exitIndex = -1;
        for (int i = insertAt + 4; i < code.Count - 1; i++)
        {
            if ((code[i].opcode == OpCodes.Blt || code[i].opcode == OpCodes.Blt_S) &&
                code[i].operand is Label target &&
                IsLoopHeader(code, insertAt, target))
            {
                exitIndex = i + 1;
                break;
            }
        }

        if (exitIndex < 0)
            throw new InvalidOperationException("Could not locate CardModel.OnPlayWrapper loop exit branch.");

        var breakLabel = il.DefineLabel();
        code[exitIndex].labels.Add(breakLabel);

        var checkMethod = AccessTools.Method(typeof(RoseSaltReplay), nameof(RoseSaltReplay.CanBeginRound))
            ?? throw new MissingMethodException(typeof(RoseSaltReplay).FullName, nameof(RoseSaltReplay.CanBeginRound));

        var check = new List<CodeInstruction>
        {
            new CodeInstruction(loadCard.opcode, loadCard.operand),
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Ldfld, indexField),
            new CodeInstruction(OpCodes.Call, checkMethod),
            new CodeInstruction(OpCodes.Brfalse, breakLabel),
        };

        // Keep labels targeting `CurrentPlayIndex = i;` (public loop header) on the gate itself.
        if (code[insertAt].labels.Count > 0)
        {
            check[0].labels.AddRange(code[insertAt].labels);
            code[insertAt].labels.Clear();
        }

        code.InsertRange(insertAt, check);
        return code;
    }

    private static bool IsLoadLocal(CodeInstruction instruction) =>
        instruction.opcode == OpCodes.Ldloc_0 ||
        instruction.opcode == OpCodes.Ldloc_1 ||
        instruction.opcode == OpCodes.Ldloc_2 ||
        instruction.opcode == OpCodes.Ldloc_3 ||
        instruction.opcode == OpCodes.Ldloc_S ||
        instruction.opcode == OpCodes.Ldloc;

    private static bool IsLoopHeader(List<CodeInstruction> code, int insertAt, Label target)
    {
        int start = Math.Max(0, insertAt - 8);
        for (int i = start; i <= insertAt; i++)
        {
            if (code[i].labels.Contains(target))
                return true;
        }
        return false;
    }
}
