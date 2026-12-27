using AllMatters.Cards;
using AllMatters.Encounters;
using AllMatters.Relics;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.TestSupport;
using static NativeEventTests;

internal static class RoseSaltReplayTests
{
    internal static readonly (string Name, Func<Task> Test)[] Cases =
    [
        ("Rose Salt replay six layers spend three for selected Omniscience and two target plays", SixLayersSelectedOmniscience),
        ("Rose Salt replay one layer blocks second round effects and history", OneLayerReplayBlocksSecondRound),
        ("Rose Salt replay one layer selected Omniscience keeps target selection and exhausts without target history", OneLayerSelectedOmniscience),
        ("Rose Salt replay two layers selected Omniscience plays Power once and removes it from combat", TwoLayersSelectedOmnisciencePower),
        ("Rose Salt replay one layer selected Omniscience blocks Power and preserves combat removal", OneLayerSelectedOmnisciencePower),
        ("Rose Salt replay selected AutoPlayFromDrawPile charges round zero once and gates replay", SelectedAutoPlayFromDrawPile),
        ("Rose Salt replay nested autoplay inside BeforeCardAutoPlayed charges round zero once", NestedAutoPlayInBeforeCardAutoPlayed),
        ("Rose Salt replay blocked round zero skips modifiers play count cleanup and Played event", BlockedRoundZeroSkipsSideEffects),
        ("Rose Salt replay mutual kill and IsAboutToLose are not treated as victory", MutualKillAndAboutToLoseNotVictory),
        ("Rose Salt replay non-counted outer card nesting last layer waits before ending turn", NonCountedOuterWaitsBeforeEnd),
        ("Rose Salt replay nested ordinary draw does not spend outer layer", OrdinaryDrawDoesNotSpendOuterLayer),
        ("Rose Salt replay nested draw autoplay consumes budget and blocks outer second round", NestedDrawBlocksOuterReplay),
        ("Rose Salt replay non-counted hand card neither spends budget nor gets blocked at zero", NonCountedCardIgnored),
        ("Rose Salt replay lethal victory skips second round cancels forced end and clears selection", LethalVictoryCancelsForcedEnd),
        ("Rose Salt replay early victory with spare layers skips second round and clears state", EarlyVictorySkipsSecondRound),
        ("Rose Salt replay two-player forced end ends only holder turn", TwoPlayerForcedEndEndsHolderOnly),
        ("Rose Salt power removal during play ends only the holder turn once", ExternalPowerEnd),
        ("Rose Salt replay no real turn host leaves forced end unconsumed", NoRealTurnLeavesForcedEnd),
        ("Rose Salt replay auto pre-play exhaustion ends holder turn when entering play phase", AutoPrePlayExhaustionEndsOnPlay),
        ("Rose Salt replay separate holders account power and attack rounds independently", SeparateHoldersAccountIndependently),
#if !STS2_PUBLIC
        ("Rose Salt replay beta foreign-owner BranchingPlayerChoiceContext waits without clearing pending selection", BetaForeignOwnerBranchingOmniscience),
#endif
    ];

    [HarmonyPatch(typeof(Hook), nameof(Hook.BeforeCardPlayed))]
    private static class BeforeCardPlayedObserver
    {
        internal static List<CardModel>? Seen;
        private static void Prefix(CardPlay cardPlay) => Seen?.Add(cardPlay.Card);
    }

    [HarmonyPatch(typeof(Hook), nameof(Hook.AfterCardPlayed))]
    private static class AfterCardPlayedObserver
    {
        internal static List<CardModel>? Seen;
        private static void Prefix(CardPlay cardPlay) => Seen?.Add(cardPlay.Card);
    }

    [HarmonyPatch(typeof(Hook), nameof(Hook.ModifyCardPlayCount))]
    private static class ForcedReplayObserver
    {
        internal static CardModel? Target;
        internal static int ExtraPlays;
        internal static List<CardModel>? Seen;
        private static void Postfix(CardModel card, ref int __result)
        {
            Seen?.Add(card);
            if (Target != null && ReferenceEquals(card, Target))
                __result += ExtraPlays;
        }
    }

    [HarmonyPatch(typeof(Hook), nameof(Hook.AfterModifyingCardPlayCount))]
    private static class AfterModifyingPlayCountObserver
    {
        internal static List<CardModel>? Seen;
        private static void Prefix(CardModel card) => Seen?.Add(card);
    }

    [HarmonyPatch(typeof(Hook), nameof(Hook.BeforeCardAutoPlayed))]
    private static class NestedBeforeAutoPlayObserver
    {
        internal static CardModel? Trigger;
        internal static Func<Task>? Action;
        private static void Postfix(CardModel card, ref Task __result)
        {
            if (Trigger != null && ReferenceEquals(card, Trigger) && Action != null)
            {
                var action = Action;
                Action = null;
                __result = Chain(__result, action);
            }
        }

        private static async Task Chain(Task original, Func<Task> action)
        {
            await original;
            await action();
        }
    }

    private sealed class OneShotSelector(CardModel[] choices) : ICardSelector
    {
        internal int Calls;
        public Task<IEnumerable<CardModel>> GetSelectedCards(IEnumerable<CardModel> options, int minSelect, int maxSelect)
        {
            var chosen = choices[Calls++];
            Check(options.Contains(chosen), "Omniscience selector must offer the target draw card.");
            return Task.FromResult<IEnumerable<CardModel>>([chosen]);
        }

        public CardRewardSelection GetSelectedCardReward(IReadOnlyList<CardCreationResult> options, IReadOnlyList<CardRewardAlternative> alternatives)
            => throw new InvalidOperationException();
    }

    private sealed class DeferredSelector(
        TaskCompletionSource<CardModel> choice,
        TaskCompletionSource entered) : ICardSelector
    {
        internal int Calls;
        public async Task<IEnumerable<CardModel>> GetSelectedCards(IEnumerable<CardModel> options, int minSelect, int maxSelect)
        {
            Calls++;
            entered.TrySetResult();
            var chosen = await choice.Task;
            Check(options.Contains(chosen), "Deferred foreign selector must offer the target draw card.");
            return [chosen];
        }

        public CardRewardSelection GetSelectedCardReward(IReadOnlyList<CardCreationResult> options, IReadOnlyList<CardRewardAlternative> alternatives)
            => throw new InvalidOperationException();
    }

    private sealed class Battle : IDisposable
    {
        private readonly HeadlessTestSetup.EncounterCombatScope? _scope;
        private readonly NetHostGameService? _host;
        private readonly ulong? _previousNetId = LocalContext.NetId;
        internal RunState Run { get; }
        internal CombatState State { get; }
        internal Creature Enemy { get; }
        internal Player Holder => Run.Players[0];
        internal RoseSaltCombatState Salt => RoseSaltCombatState.For(Holder);
        internal List<CardModel> BeforeSeen { get; } = [];
        internal List<CardModel> AfterSeen { get; } = [];

        internal Battle(int players = 1, bool holderAtSecondSlot = false, int holderBudget = 6)
        {
            var chars = Enumerable.Range(0, players).Select(_ => (CharacterModel)ModelDb.Character<Ironclad>()).ToArray();
            Run = HeadlessTestSetup.Run("ROSE_SALT_P1", chars);
            int holderIndex = holderAtSecondSlot ? 1 : 0;
            Run.Players[holderIndex].AddRelicInternal(ModelDb.Relic<RoseSalt>().ToMutable());
            var encounter = ModelDb.Encounter<HolesEncounter>().ToMutable();
            try
            {
                if (players == 1)
                {
                    _scope = new HeadlessTestSetup.EncounterCombatScope(Run, encounter);
                    State = _scope.Combat;
                }
                else
                {
                    // Use a real Host net service so public CombatManager.AllPlayersReadyToEndTurn()
                    // does not treat a 2-player combat as singleplayer and trigger enemy-turn teardown.
                    MegaCrit.Sts2.Core.Multiplayer.Serialization.MessageTypes.Initialize();
                    ActionTypes.Initialize();
#if STS2_PUBLIC
                    _host = new NetHostGameService();
#else
                    _host = new NetHostGameService(PeerVersionInfo.LocalDefault());
#endif
                    using var socket = new System.Net.Sockets.UdpClient(0);
                    ushort port = (ushort)((System.Net.IPEndPoint)socket.Client.LocalEndPoint!).Port;
                    socket.Close();
                    Check(!_host.StartENetHost(port, players).HasValue, "Start native ENet host for multiplayer test.");
                    State = new CombatState(encounter, Run) { RoundNumber = 1 };
                    foreach (var player in Run.Players)
                    {
                        State.AddPlayer(player);
                        player.ResetCombatState();
                    }
                    RunManager.Instance.SetUpTest(Run, _host);
                    LocalContext.NetId = Run.Players[0].NetId;
                    CombatManager.Instance.Reset(true);
                    CombatManager.Instance.SetUpCombat(State);
                    encounter.GenerateMonstersWithSlots(Run);
                    var (monster, slot) = encounter.MonstersWithSlots.Single();
                    State.AddCreature(State.CreateCreature(monster, CombatSide.Enemy, slot));
                    monster.SetUpForCombat();
                }
#if !STS2_PUBLIC
                // SetUpCombat leaves CombatTurnState.IsInProgress false until StartCombatInternal runs.
                // Beta guards History.CardPlayStarted/Finished with IsCurrentLiveCombat(effectCombatId).
                var turnState = AccessTools.Field(typeof(CombatManager), "_turnState")?.GetValue(CombatManager.Instance);
                if (turnState != null)
                    AccessTools.Property(turnState.GetType(), "IsInProgress")?.SetValue(turnState, true);
#endif
                Enemy = State.Enemies[0];
                Enemy.SetMaxHpInternal(200);
                Enemy.SetCurrentHpInternal(200);
                foreach (var player in Run.Players)
                {
                    var draw = PileType.Draw.GetPile(player);
                    foreach (var card in draw.Cards.ToArray())
                        draw.RemoveInternal(card);
                }
                if (players > 1)
                {
                    foreach (var player in Run.Players)
                        Check(!CombatManager.Instance.IsPlayerReadyToEndTurn(player),
                              "Multiplayer battle must start with no player ready to end turn.");
                }
                RoseSaltCombatState.For(Run.Players[holderIndex]).BeginTurn(holderBudget);
                BeforeCardPlayedObserver.Seen = BeforeSeen;
                AfterCardPlayedObserver.Seen = AfterSeen;
                ForcedReplayObserver.Target = null;
                ForcedReplayObserver.ExtraPlays = 0;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void EnterRealPlayPhase()
        {
            State.CurrentSide = CombatSide.Player;
            foreach (var player in Run.Players)
                player.PlayerCombatState!.Phase = PlayerTurnPhase.Play;
        }

        internal Task Play(CardModel card, Creature? target = null, PlayerChoiceContext? context = null, bool isAutoPlay = false) =>
            card.OnPlayWrapper(context ?? new ThrowingPlayerChoiceContext(), target, isAutoPlay, default, skipCardPileVisuals: true);

        public void Dispose()
        {
            BeforeCardPlayedObserver.Seen = null;
            AfterCardPlayedObserver.Seen = null;
            ForcedReplayObserver.Target = null;
            ForcedReplayObserver.ExtraPlays = 0;
            ForcedReplayObserver.Seen = null;
            AfterModifyingPlayCountObserver.Seen = null;
            NestedBeforeAutoPlayObserver.Trigger = null;
            NestedBeforeAutoPlayObserver.Action = null;
            NestedDrawCard.Trigger = null;
            NestedDrawCard.Action = null;
            if (_scope != null)
            {
                _scope.Dispose();
            }
            else
            {
#if STS2_PUBLIC
                // Public CombatManager.Reset does not clear _playersReadyToEndTurn.
                foreach (var player in Run.Players)
                    CombatManager.Instance.UndoReadyToEndTurn(player);
#endif
                CombatManager.Instance.Reset(true);
                RunManager.Instance.CleanUp(false);
                if (_host is { IsConnected: true })
                    _host.Disconnect(NetError.Quit);
                LocalContext.NetId = _previousNetId;
            }
        }
    }

    private static async Task SixLayersSelectedOmniscience()
    {
        using var b = new Battle(holderBudget: 6);
        var omni = b.State.CreateCard<Omniscience>(b.Holder);
        var strike = b.State.CreateCard<StrikeIronclad>(b.Holder);
        var decoy = b.State.CreateCard<DefendIronclad>(b.Holder);
        PileType.Hand.GetPile(b.Holder).AddInternal(omni);
        PileType.Draw.GetPile(b.Holder).AddInternal(strike);
        PileType.Draw.GetPile(b.Holder).AddInternal(decoy);
        b.Salt.SelectedCards.Add(omni);

        var selector = new OneShotSelector([strike]);
        int hpBefore = b.Enemy.CurrentHp;
        using (HeadlessNativeApi.UseSelector(b.Run, selector))
            await b.Play(omni);

        Check(selector.Calls == 1, "Omniscience opens one draw-pile selection.");
        Check(PileType.Draw.GetPile(b.Holder).Cards.SequenceEqual(new CardModel[] { decoy }),
              "Unselected draw-pile decoy stays in Draw.");
        Check(b.Salt.Remaining == 3 && !b.Salt.ForcedEndRequested, "Selected Omniscience plus two target plays spend 3 layers.");
        Check(b.Salt.StartedCards.SequenceEqual(new CardModel[] { omni, strike, strike }), "StartedCards records Omniscience and both Strike plays.");
        Check(hpBefore - b.Enemy.CurrentHp == 12, "Strike resolves twice for 12 damage.");
        Check(CombatManager.Instance.History.CardPlaysStarted.Count() == 3 &&
              CombatManager.Instance.History.CardPlaysFinished.Count() == 3,
              "History records exactly 1 Omniscience and 2 Strike rounds.");
        Check(PileType.Exhaust.GetPile(b.Holder).Cards.Contains(omni) &&
              PileType.Exhaust.GetPile(b.Holder).Cards.Contains(strike),
              "Both Omniscience and target Strike end in Exhaust.");
    }

    private static async Task OneLayerReplayBlocksSecondRound()
    {
        using var b = new Battle(holderBudget: 1);
        await PowerCmd.Apply<EchoFormPower>(new ThrowingPlayerChoiceContext(), b.Holder.Creature, 1, b.Holder.Creature, null);
        var shrug = b.State.CreateCard<ShrugItOff>(b.Holder);
        var nextDraw = b.State.CreateCard<DefendIronclad>(b.Holder);
        var untouched = b.State.CreateCard<StrikeIronclad>(b.Holder);
        PileType.Hand.GetPile(b.Holder).AddInternal(shrug);
        PileType.Draw.GetPile(b.Holder).AddInternal(nextDraw);
        PileType.Draw.GetPile(b.Holder).AddInternal(untouched);
        b.Salt.SelectedCards.Add(shrug);

        await b.Play(shrug);

        Check(b.Holder.Creature.Block == 8, "Only the first Shrug It Off round grants 8 block.");
        Check(PileType.Hand.GetPile(b.Holder).Cards.SequenceEqual(new CardModel[] { nextDraw }) &&
              PileType.Draw.GetPile(b.Holder).Cards.SequenceEqual(new CardModel[] { untouched }),
              "Only the first round draws a card; the second card stays in Draw.");
        Check(b.BeforeSeen.Count == 1 && b.AfterSeen.Count == 1, "Blocked second round fires neither BeforeCardPlayed nor AfterCardPlayed.");
        Check(CombatManager.Instance.History.CardPlaysStarted.Count() == 1 &&
              CombatManager.Instance.History.CardPlaysFinished.Count() == 1,
              "Blocked second round writes no history.");
        Check(b.Salt.Remaining == 0 && b.Salt.ForcedEndRequested, "First round spends the last layer and requests forced end.");
    }

    private static async Task OneLayerSelectedOmniscience()
    {
        using var b = new Battle(holderBudget: 1);
        var omni = b.State.CreateCard<Omniscience>(b.Holder);
        var strike = b.State.CreateCard<StrikeIronclad>(b.Holder);
        var decoy = b.State.CreateCard<DefendIronclad>(b.Holder);
        PileType.Hand.GetPile(b.Holder).AddInternal(omni);
        PileType.Draw.GetPile(b.Holder).AddInternal(strike);
        PileType.Draw.GetPile(b.Holder).AddInternal(decoy);
        b.Salt.SelectedCards.Add(omni);

        var selector = new OneShotSelector([strike]);
        int hpBefore = b.Enemy.CurrentHp;
        using (HeadlessNativeApi.UseSelector(b.Run, selector))
            await b.Play(omni);

        Check(selector.Calls == 1, "One layer still completes Omniscience target selection.");
        Check(PileType.Draw.GetPile(b.Holder).Cards.SequenceEqual(new CardModel[] { decoy }),
              "Unselected draw-pile decoy stays in Draw.");
        Check(b.Enemy.CurrentHp == hpBefore, "Blocked target Strike deals zero damage.");
        Check(b.BeforeSeen.SequenceEqual(new CardModel[] { omni }) && b.AfterSeen.SequenceEqual(new CardModel[] { omni }),
              "Blocked target Strike runs neither BeforeCardPlayed nor AfterCardPlayed.");
        Check(CombatManager.Instance.History.CardPlaysStarted.Select(e => e.CardPlay.Card).SequenceEqual(new CardModel[] { omni }) &&
              CombatManager.Instance.History.CardPlaysFinished.Select(e => e.CardPlay.Card).SequenceEqual(new CardModel[] { omni }),
              "History contains only Omniscience and no blocked target rounds.");
        Check(PileType.Exhaust.GetPile(b.Holder).Cards.Contains(omni) &&
              PileType.Exhaust.GetPile(b.Holder).Cards.Contains(strike),
              "Blocked target Strike still finishes in Exhaust per Omniscience semantics.");
        Check(b.Salt.Remaining == 0 && b.Salt.ForcedEndRequested, "Omniscience spent the last layer.");
    }

    private static async Task TwoLayersSelectedOmnisciencePower()
    {
        using var b = new Battle(holderBudget: 2);
        var omni = b.State.CreateCard<Omniscience>(b.Holder);
        var inflame = b.State.CreateCard<Inflame>(b.Holder);
        var decoy = b.State.CreateCard<DefendIronclad>(b.Holder);
        PileType.Hand.GetPile(b.Holder).AddInternal(omni);
        PileType.Draw.GetPile(b.Holder).AddInternal(inflame);
        PileType.Draw.GetPile(b.Holder).AddInternal(decoy);
        b.Salt.SelectedCards.Add(omni);

        var selector = new OneShotSelector([inflame]);
        using (HeadlessNativeApi.UseSelector(b.Run, selector))
            await b.Play(omni);

        Check(selector.Calls == 1 && PileType.Draw.GetPile(b.Holder).Cards.SequenceEqual(new CardModel[] { decoy }),
              "Omniscience opens one selection and leaves decoy in Draw.");
        Check(b.Holder.Creature.GetPower<StrengthPower>()?.Amount == 2, "Only the first Inflame round grants Strength.");
        Check(inflame.Pile == null, "Power card preserves native combat removal.");
        Check(PileType.Exhaust.GetPile(b.Holder).Cards.Contains(omni), "Omniscience ends in Exhaust.");
        Check(CombatManager.Instance.History.CardPlaysStarted.Select(e => e.CardPlay.Card).SequenceEqual(new CardModel[] { omni, inflame }) &&
              CombatManager.Instance.History.CardPlaysFinished.Select(e => e.CardPlay.Card).SequenceEqual(new CardModel[] { omni, inflame }),
              "History records Omniscience and the single allowed Inflame round.");
        Check(b.Salt.Remaining == 0 && b.Salt.ForcedEndRequested, "Two layers cover Omniscience plus one Power round.");
    }

    private static async Task OneLayerSelectedOmnisciencePower()
    {
        using var b = new Battle(holderBudget: 1);
        var omni = b.State.CreateCard<Omniscience>(b.Holder);
        var inflame = b.State.CreateCard<Inflame>(b.Holder);
        var decoy = b.State.CreateCard<DefendIronclad>(b.Holder);
        PileType.Hand.GetPile(b.Holder).AddInternal(omni);
        PileType.Draw.GetPile(b.Holder).AddInternal(inflame);
        PileType.Draw.GetPile(b.Holder).AddInternal(decoy);
        b.Salt.SelectedCards.Add(omni);

        var selector = new OneShotSelector([inflame]);
        using (HeadlessNativeApi.UseSelector(b.Run, selector))
            await b.Play(omni);

        Check(selector.Calls == 1, "One layer still completes Power target selection.");
        Check(PileType.Draw.GetPile(b.Holder).Cards.SequenceEqual(new CardModel[] { decoy }),
              "Unselected draw-pile decoy stays in Draw.");
        Check((b.Holder.Creature.GetPower<StrengthPower>()?.Amount ?? 0) == 0, "Blocked Power grants no Strength.");
        Check(inflame.Pile == null, "Blocked Power still follows native Power removal (not Exhaust).");
        Check(PileType.Exhaust.GetPile(b.Holder).Cards.Contains(omni), "Omniscience ends in Exhaust.");
        Check(CombatManager.Instance.History.CardPlaysStarted.Count() == 1 &&
              CombatManager.Instance.History.CardPlaysFinished.Count() == 1,
              "Blocked Power writes no history.");
    }

    private static async Task SelectedAutoPlayFromDrawPile()
    {
        using (var b = new Battle(holderBudget: 2))
        {
            var defend = b.State.CreateCard<DefendIronclad>(b.Holder);
            PileType.Draw.GetPile(b.Holder).AddInternal(defend);
            b.Salt.SelectedCards.Add(defend);
            ForcedReplayObserver.Target = defend;
            ForcedReplayObserver.ExtraPlays = 1;

            await CardPileCmd.AutoPlayFromDrawPile(new ThrowingPlayerChoiceContext(), b.Holder, 1, CardPilePosition.Top, false);

            Check(b.Holder.Creature.Block == 10, "Both rounds run when two layers are available.");
            Check(b.Salt.Remaining == 0 && b.Salt.StartedCards.SequenceEqual(new CardModel[] { defend, defend }),
                  "Round 0 is charged once by P0 BeforeCardAutoPlayed and round 1 once by RoseSaltReplay.");
            Check(CombatManager.Instance.History.CardPlaysStarted.Count() == 2 &&
                  CombatManager.Instance.History.CardPlaysFinished.Count() == 2,
                  "History records both rounds.");
        }

        using (var single = new Battle(holderBudget: 1))
        {
            var defendOne = single.State.CreateCard<DefendIronclad>(single.Holder);
            PileType.Draw.GetPile(single.Holder).AddInternal(defendOne);
            single.Salt.SelectedCards.Add(defendOne);
            ForcedReplayObserver.Target = defendOne;
            ForcedReplayObserver.ExtraPlays = 1;

            await CardPileCmd.AutoPlayFromDrawPile(new ThrowingPlayerChoiceContext(), single.Holder, 1, CardPilePosition.Top, false);

            Check(single.Holder.Creature.Block == 5 && single.Salt.Remaining == 0 &&
                  single.Salt.StartedCards.SequenceEqual(new CardModel[] { defendOne }) &&
                  CombatManager.Instance.History.CardPlaysStarted.Count() == 1,
                  "With one layer, round 0 is not double-charged and round 1 is blocked.");
        }
    }

    private static class NestedDrawCard
    {
        internal static Func<PlayerChoiceContext, Task>? Action;
        internal static CardModel? Trigger;
    }

    [HarmonyPatch(typeof(Hook), nameof(Hook.AfterCardPlayed))]
    private static class NestedDrawTrigger
    {
        private static void Postfix(CardPlay cardPlay, PlayerChoiceContext choiceContext, ref Task __result)
        {
            if (NestedDrawCard.Trigger != null && ReferenceEquals(cardPlay.Card, NestedDrawCard.Trigger) && NestedDrawCard.Action != null)
            {
                var action = NestedDrawCard.Action;
                NestedDrawCard.Action = null;
                __result = Chain(__result, action, choiceContext);
            }
        }

        private static async Task Chain(Task original, Func<PlayerChoiceContext, Task> action, PlayerChoiceContext context)
        {
            await original;
            await action(context);
        }
    }

    private static async Task NestedAutoPlayInBeforeCardAutoPlayed()
    {
        static string Names(IEnumerable<CardModel> cards) => string.Join(",", cards.Select(c => c.Id.Entry));

        using (var b = new Battle(holderBudget: 2))
        {
            var cardA = b.State.CreateCard<StrikeIronclad>(b.Holder);
            var cardB = b.State.CreateCard<DefendIronclad>(b.Holder);
            PileType.Draw.GetPile(b.Holder).AddInternal(cardA);
            PileType.Draw.GetPile(b.Holder).AddInternal(cardB);
            NestedBeforeAutoPlayObserver.Trigger = cardA;
            // cardA is still at Top of Draw during BeforeCardAutoPlayed; pick Bottom so the nested play targets cardB.
            NestedBeforeAutoPlayObserver.Action = () =>
                CardPileCmd.AutoPlayFromDrawPile(new ThrowingPlayerChoiceContext(), b.Holder, 1, CardPilePosition.Bottom, false);
            int hpBefore = b.Enemy.CurrentHp;
            await CardPileCmd.AutoPlayFromDrawPile(new ThrowingPlayerChoiceContext(), b.Holder, 1, CardPilePosition.Top, false);

            int dmg = hpBefore - b.Enemy.CurrentHp;
            var started = b.Salt.StartedCards;
            var history = CombatManager.Instance.History.CardPlaysStarted.Select(e => e.CardPlay.Card).ToList();
            Check(dmg == 6 && b.Holder.Creature.Block == 5,
                  $"With two layers, both cardA and nested cardB resolve once without double-charging cardA (dmg={dmg}, block={b.Holder.Creature.Block}, rem={b.Salt.Remaining}, started=[{Names(started)}], history=[{Names(history)}]).");
            Check(b.Salt.Remaining == 0 && started.SequenceEqual(new CardModel[] { cardA, cardB }),
                  $"StartedCards records cardA and cardB once each (rem={b.Salt.Remaining}, started=[{Names(started)}]).");
            Check(history.SequenceEqual(new CardModel[] { cardB, cardA }),
                  $"History records nested cardB and outer cardA once each (history=[{Names(history)}]).");
        }

        using (var single = new Battle(holderBudget: 1))
        {
            var cardA = single.State.CreateCard<StrikeIronclad>(single.Holder);
            var cardB = single.State.CreateCard<DefendIronclad>(single.Holder);
            PileType.Draw.GetPile(single.Holder).AddInternal(cardA);
            PileType.Draw.GetPile(single.Holder).AddInternal(cardB);
            NestedBeforeAutoPlayObserver.Trigger = cardA;
            NestedBeforeAutoPlayObserver.Action = () =>
                CardPileCmd.AutoPlayFromDrawPile(new ThrowingPlayerChoiceContext(), single.Holder, 1, CardPilePosition.Bottom, false);
            int hpBefore = single.Enemy.CurrentHp;
            await CardPileCmd.AutoPlayFromDrawPile(new ThrowingPlayerChoiceContext(), single.Holder, 1, CardPilePosition.Top, false);

            int dmg = hpBefore - single.Enemy.CurrentHp;
            var started = single.Salt.StartedCards;
            var draw = PileType.Draw.GetPile(single.Holder).Cards;
            Check(dmg == 6 && single.Holder.Creature.Block == 0,
                  $"With one layer, nested cardB is blocked while already-charged cardA still completes round 0 (dmg={dmg}, block={single.Holder.Creature.Block}, rem={single.Salt.Remaining}, started=[{Names(started)}], draw=[{Names(draw)}]).");
            Check(draw.SequenceEqual(new CardModel[] { cardB }),
                  $"Blocked nested cardB stays in Draw (draw=[{Names(draw)}]).");
            Check(single.Salt.Remaining == 0 && started.SequenceEqual(new CardModel[] { cardA }),
                  $"Only cardA is charged (rem={single.Salt.Remaining}, started=[{Names(started)}]).");
        }
    }

    private static async Task BlockedRoundZeroSkipsSideEffects()
    {
        foreach (bool isPower in new[] { false, true })
        {
            using var b = new Battle(holderBudget: 1);
            var omni = b.State.CreateCard<Omniscience>(b.Holder);
            CardModel target = isPower
                ? b.State.CreateCard<Inflame>(b.Holder)
                : b.State.CreateCard<StrikeIronclad>(b.Holder);
            var decoy = b.State.CreateCard<DefendIronclad>(b.Holder);
            PileType.Hand.GetPile(b.Holder).AddInternal(omni);
            PileType.Draw.GetPile(b.Holder).AddInternal(target);
            PileType.Draw.GetPile(b.Holder).AddInternal(decoy);
            b.Salt.SelectedCards.Add(omni);

            int playedEvents = 0;
            target.Played += () => playedEvents++;
            var modifyCountSeen = new List<CardModel>();
            var afterModifySeen = new List<CardModel>();
            ForcedReplayObserver.Seen = modifyCountSeen;
            AfterModifyingPlayCountObserver.Seen = afterModifySeen;

            var selector = new OneShotSelector([target]);
            using (HeadlessNativeApi.UseSelector(b.Run, selector))
                await b.Play(omni);

            Check(selector.Calls == 1 && PileType.Draw.GetPile(b.Holder).Cards.SequenceEqual(new CardModel[] { decoy }),
                  "Target selection still completes and decoy stays in Draw.");
            Check(isPower ? target.Pile == null : PileType.Exhaust.GetPile(b.Holder).Cards.Contains(target),
                  "Blocked target preserves Power removal or Omniscience Exhaust destination.");
            Check(playedEvents == 0, "Blocked round 0 must not invoke CardModel.Played.");
            Check(!modifyCountSeen.Contains(target) && !afterModifySeen.Contains(target),
                  "Blocked round 0 must not run ModifyCardPlayCount or AfterModifyingCardPlayCount.");
            Check(!b.BeforeSeen.Contains(target) && !b.AfterSeen.Contains(target) &&
                  CombatManager.Instance.History.CardPlaysStarted.Select(e => e.CardPlay.Card).SequenceEqual(new CardModel[] { omni }) &&
                  CombatManager.Instance.History.CardPlaysFinished.Select(e => e.CardPlay.Card).SequenceEqual(new CardModel[] { omni }),
                  "Blocked round 0 fires no round hooks or history.");
        }
    }

    private static async Task MutualKillAndAboutToLoseNotVictory()
    {
        using (var b = new Battle(holderBudget: 1))
        {
            b.EnterRealPlayPhase();
            b.Enemy.SetCurrentHpInternal(1);
            var strike = b.State.CreateCard<StrikeIronclad>(b.Holder);
            PileType.Hand.GetPile(b.Holder).AddInternal(strike);
            b.Salt.SelectedCards.Add(strike);
            NestedDrawCard.Trigger = strike;
            NestedDrawCard.Action = _ =>
            {
                b.Holder.Creature.SetCurrentHpInternal(0);
                return Task.CompletedTask;
            };

            await b.Play(strike, b.Enemy);

            Check(!b.Enemy.IsAlive && b.Holder.Creature.IsDead, "Both enemy and holder are dead.");
            Check(!RoseSaltReplay.IsCombatWon(b.State), "Mutual kill must not be classified as victory.");
            Check(b.Salt.Active && b.Salt.SelectedCards.Contains(strike) && !CombatManager.Instance.IsPlayerReadyToEndTurn(b.Holder),
                  "Mutual kill must neither clear state as victory nor trigger forced end.");
        }

        using (var b = new Battle(holderBudget: 1))
        {
            b.EnterRealPlayPhase();
            b.Enemy.SetCurrentHpInternal(1);
            var strike = b.State.CreateCard<StrikeIronclad>(b.Holder);
            PileType.Hand.GetPile(b.Holder).AddInternal(strike);
            b.Salt.SelectedCards.Add(strike);
            CombatManager.Instance.LoseCombat();
            Check(CombatManager.Instance.IsAboutToLose, "Fixture must set IsAboutToLose.");

            await b.Play(strike, b.Enemy);

            Check(!RoseSaltReplay.IsCombatWon(b.State), "IsAboutToLose must prevent victory classification.");
            Check(b.Salt.Active && b.Salt.SelectedCards.Contains(strike) && !CombatManager.Instance.IsPlayerReadyToEndTurn(b.Holder),
                  "IsAboutToLose must not call ClearOnVictory or force end turn.");
        }
    }

    private static async Task NonCountedOuterWaitsBeforeEnd()
    {
        using var b = new Battle(players: 2, holderAtSecondSlot: true, holderBudget: 1);
        b.EnterRealPlayPhase();
        var teammate = b.Run.Players[0];
        var holder = b.Run.Players[1];
        var salt = RoseSaltCombatState.For(holder);
        var outer = b.State.CreateCard<DefendIronclad>(holder);
        var inner = b.State.CreateCard<DefendIronclad>(holder);
        PileType.Hand.GetPile(holder).AddInternal(outer);
        PileType.Draw.GetPile(holder).AddInternal(inner);

        bool? readyRightAfterNested = null;
        bool? requestedRightAfterNested = null;
        bool? readyAtOuterPlayed = null;
        outer.Played += () => readyAtOuterPlayed = CombatManager.Instance.IsPlayerReadyToEndTurn(holder);
        NestedDrawCard.Trigger = outer;
        NestedDrawCard.Action = async ctx =>
        {
            await CardPileCmd.AutoPlayFromDrawPile(ctx, holder, 1, CardPilePosition.Top, false);
            readyRightAfterNested = CombatManager.Instance.IsPlayerReadyToEndTurn(holder);
            requestedRightAfterNested = salt.ForcedEndRequested;
        };

        await b.Play(outer);

        Check(readyRightAfterNested == false && requestedRightAfterNested == true,
              "Non-counted outer card must hold forced end pending after nested last-layer play finishes.");
        Check(readyAtOuterPlayed == false, "Forced end must not fire before the outer card completes.");
        Check(salt.Remaining == 0 && !salt.ForcedEndRequested &&
              CombatManager.Instance.IsPlayerReadyToEndTurn(holder) &&
              !CombatManager.Instance.IsPlayerReadyToEndTurn(teammate) &&
              !CombatManager.Instance.AllPlayersReadyToEndTurn(),
              "After the outer non-counted card finishes, only the holder turn ends.");
    }

    private static async Task OrdinaryDrawDoesNotSpendOuterLayer()
    {
        using var b = new Battle(holderBudget: 2);
        var outer = b.State.CreateCard<ShrugItOff>(b.Holder);
        var draw1 = b.State.CreateCard<DefendIronclad>(b.Holder);
        var draw2 = b.State.CreateCard<StrikeIronclad>(b.Holder);
        PileType.Hand.GetPile(b.Holder).AddInternal(outer);
        PileType.Draw.GetPile(b.Holder).AddInternal(draw1);
        PileType.Draw.GetPile(b.Holder).AddInternal(draw2);
        b.Salt.SelectedCards.Add(outer);
        ForcedReplayObserver.Target = outer;
        ForcedReplayObserver.ExtraPlays = 1;

        await b.Play(outer);

        Check(b.Holder.Creature.Block == 16 &&
              PileType.Hand.GetPile(b.Holder).Cards.SequenceEqual(new CardModel[] { draw1, draw2 }) &&
              b.Salt.Remaining == 0 &&
              CombatManager.Instance.History.CardPlaysStarted.Count() == 2,
              "Nested ordinary draws do not consume extra layers; both replay rounds complete.");
    }

    private static async Task NestedDrawBlocksOuterReplay()
    {
        using var b = new Battle(holderBudget: 2);
        var outer = b.State.CreateCard<StrikeIronclad>(b.Holder);
        var nested1 = b.State.CreateCard<DefendIronclad>(b.Holder);
        var nested2 = b.State.CreateCard<DefendIronclad>(b.Holder);
        PileType.Hand.GetPile(b.Holder).AddInternal(outer);
        PileType.Draw.GetPile(b.Holder).AddInternal(nested1);
        PileType.Draw.GetPile(b.Holder).AddInternal(nested2);
        b.Salt.SelectedCards.Add(outer);
        ForcedReplayObserver.Target = outer;
        ForcedReplayObserver.ExtraPlays = 1;

        NestedDrawCard.Trigger = outer;
        NestedDrawCard.Action = ctx => CardPileCmd.AutoPlayFromDrawPile(ctx, b.Holder, 1, CardPilePosition.Top, false);
        int hpBefore = b.Enemy.CurrentHp;
        try
        {
            await b.Play(outer, b.Enemy);
        }
        finally
        {
            NestedDrawCard.Trigger = null;
            NestedDrawCard.Action = null;
        }

        Check(hpBefore - b.Enemy.CurrentHp == 6, "Outer round 0 runs once; round 1 is blocked after nested draw spends layer 2.");
        Check(b.Holder.Creature.Block == 5, "Nested draw card finishes completely.");
        Check(PileType.Draw.GetPile(b.Holder).Cards.SequenceEqual(new CardModel[] { nested2 }), "Second draw card stays untouched.");
        Check(b.Salt.Remaining == 0 && b.Salt.ForcedEndRequested, "Budget hits zero and requests forced end after outer finishes.");
        Check(CombatManager.Instance.History.CardPlaysStarted.Select(e => e.CardPlay.Card).SequenceEqual(new CardModel[] { outer, nested1 }),
              "History contains outer round 0 and nested1 only.");
    }

    private static async Task NonCountedCardIgnored()
    {
        using var b = new Battle(holderBudget: 1);
        var defend = b.State.CreateCard<DefendIronclad>(b.Holder);
        PileType.Hand.GetPile(b.Holder).AddInternal(defend);
        await b.Play(defend);
        Check(b.Holder.Creature.Block == 5 && b.Salt.Remaining == 1 && !b.Salt.ForcedEndRequested,
              "Non-selected hand card does not spend a layer.");

        b.Salt.BeginTurn(0);
        var second = b.State.CreateCard<DefendIronclad>(b.Holder);
        PileType.Hand.GetPile(b.Holder).AddInternal(second);
        await b.Play(second);
        Check(b.Holder.Creature.Block == 10 && b.Salt.Remaining == 0,
              "Non-counted auto/hand play still resolves at zero budget.");
    }

    private static async Task LethalVictoryCancelsForcedEnd()
    {
        using var b = new Battle(holderBudget: 1);
        b.EnterRealPlayPhase();
        b.Enemy.SetCurrentHpInternal(1);
        var strike = b.State.CreateCard<StrikeIronclad>(b.Holder);
        var locked = b.State.CreateCard<DefendIronclad>(b.Holder);
        PileType.Hand.GetPile(b.Holder).AddInternal(strike);
        b.Salt.SelectedCards.Add(strike);
        b.Salt.LockedCards.Add(locked);
        b.Salt.SelectionConfirmed = false;
        ForcedReplayObserver.Target = strike;
        ForcedReplayObserver.ExtraPlays = 1;

        await b.Play(strike, b.Enemy);

        Check(!b.Enemy.IsAlive, "First round kills the enemy.");
        Check(b.BeforeSeen.Count == 1 && b.AfterSeen.Count == 1 &&
              CombatManager.Instance.History.CardPlaysStarted.Count() == 1 &&
              CombatManager.Instance.History.CardPlaysFinished.Count() == 1,
              "Second round does not run after lethal victory.");
        Check(!CombatManager.Instance.IsPlayerReadyToEndTurn(b.Holder), "Victory cancels Rose Salt forced end.");
        Check(!b.Salt.ForcedEndRequested && !b.Salt.Active && b.Salt.Remaining == 0 &&
              b.Salt.SelectedCards.Count == 0 && b.Salt.LockedCards.Count == 0 && !b.Salt.SelectionConfirmed,
              "Victory clears pending selection and forced-end state.");
    }

    private static async Task EarlyVictorySkipsSecondRound()
    {
        using var b = new Battle(holderBudget: 6);
        b.EnterRealPlayPhase();
        b.Enemy.SetCurrentHpInternal(1);
        var strike = b.State.CreateCard<StrikeIronclad>(b.Holder);
        PileType.Hand.GetPile(b.Holder).AddInternal(strike);
        b.Salt.SelectedCards.Add(strike);
        ForcedReplayObserver.Target = strike;
        ForcedReplayObserver.ExtraPlays = 1;

        await b.Play(strike, b.Enemy);

        Check(!b.Enemy.IsAlive, "First round kills the enemy.");
        Check(b.BeforeSeen.Count == 1 &&
              CombatManager.Instance.History.CardPlaysStarted.Count() == 1 &&
              CombatManager.Instance.History.CardPlaysFinished.Count() == 1,
              "Both public and beta skip the second round after victory.");
        Check(!b.Salt.Active && b.Salt.SelectedCards.Count == 0 && !CombatManager.Instance.IsPlayerReadyToEndTurn(b.Holder),
              "Victory clears Rose Salt state without ending turn.");
    }

    private static async Task ExternalPowerEnd()
    {
        using var b = new Battle(players: 2, holderAtSecondSlot: true);
        var holder = b.Run.Players[1];
        var teammate = b.Run.Players[0];
        await Hook.BeforeSideTurnStart(b.State, CombatSide.Player, [holder.Creature, teammate.Creature]);
        b.EnterRealPlayPhase();
        var power = holder.Creature.GetPower<AllMatters.Powers.RoseSaltPower>();
        Check(power?.Amount == 6 && teammate.Creature.GetPower<AllMatters.Powers.RoseSaltPower>() == null,
            "Only the second-slot holder receives the native power.");
        var ended = new List<(Player, bool)>();
        void OnEnded(Player player, bool canBackOut) => ended.Add((player, canBackOut));
        CombatManager.Instance.PlayerEndedTurn += OnEnded;
        try
        {
            await PowerCmd.Remove(power);
            Check(ended.Count == 1, "Power removal during idle play must dispatch the end immediately.");
            RoseSaltReplay.TryConsumeForcedEndIfIdle(holder);
            Check(ended.SequenceEqual([(holder, false)]) && CombatManager.Instance.IsPlayerReadyToEndTurn(holder) &&
                !CombatManager.Instance.IsPlayerReadyToEndTurn(teammate),
                "Removing the buff during play must end the holder once and leave the teammate active.");
        }
        finally
        {
            CombatManager.Instance.PlayerEndedTurn -= OnEnded;
        }
    }

    private static async Task TwoPlayerForcedEndEndsHolderOnly()
    {
        using var b = new Battle(players: 2, holderAtSecondSlot: true, holderBudget: 1);
        b.EnterRealPlayPhase();
        var teammate = b.Run.Players[0];
        var holder = b.Run.Players[1];
        var salt = RoseSaltCombatState.For(holder);
        var strike = b.State.CreateCard<StrikeIronclad>(holder);
        PileType.Hand.GetPile(holder).AddInternal(strike);
        salt.SelectedCards.Add(strike);
        ForcedReplayObserver.Target = strike;
        ForcedReplayObserver.ExtraPlays = 1;

        var ended = new List<(Player Player, bool CanBackOut)>();
        void OnEnded(Player player, bool canBackOut) => ended.Add((player, canBackOut));
        CombatManager.Instance.PlayerEndedTurn += OnEnded;
        try
        {
            var teammateContext = new HookPlayerChoiceContext(teammate, teammate.NetId, GameActionType.CombatPlayPhaseOnly);
            await b.Play(strike, b.Enemy, teammateContext);
        }
        finally
        {
            CombatManager.Instance.PlayerEndedTurn -= OnEnded;
        }

        Check(salt.Remaining == 0 && !salt.ForcedEndRequested, "Outermost completion consumes holder forced-end request.");
        Check(CombatManager.Instance.IsPlayerReadyToEndTurn(holder) && !CombatManager.Instance.IsPlayerReadyToEndTurn(teammate) &&
              !CombatManager.Instance.AllPlayersReadyToEndTurn(),
              "Only the Rose Salt holder turn ends and the teammate remains active.");
        Check(ended.SequenceEqual([(holder, false)]), "Forced end is non-undoable and fires only for the holder.");
#if !STS2_PUBLIC
        Check(!CombatManager.Instance.CanUnEndTurn(holder), "Beta disallows backing out of Rose Salt forced end.");
#endif
    }

    private static async Task NoRealTurnLeavesForcedEnd()
    {
        using var b = new Battle(holderBudget: 1);
        var strike = b.State.CreateCard<StrikeIronclad>(b.Holder);
        PileType.Hand.GetPile(b.Holder).AddInternal(strike);
        b.Salt.SelectedCards.Add(strike);
        ForcedReplayObserver.Target = strike;
        ForcedReplayObserver.ExtraPlays = 1;

        var ended = new List<Player>();
        void OnEnded(Player player, bool _) => ended.Add(player);
        CombatManager.Instance.PlayerEndedTurn += OnEnded;
        try
        {
            await b.Play(strike, b.Enemy);
        }
        finally
        {
            CombatManager.Instance.PlayerEndedTurn -= OnEnded;
        }

        Check(b.Salt.Remaining == 0 && b.Salt.ForcedEndRequested, "No-real-turn host keeps ForcedEndRequested unconsumed.");
        Check(!CombatManager.Instance.IsPlayerReadyToEndTurn(b.Holder) && ended.Count == 0,
              "No-real-turn host does not schedule EndTurn.");
    }

    private static async Task AutoPrePlayExhaustionEndsOnPlay()
    {
        using var b = new Battle(players: 2, holderAtSecondSlot: true, holderBudget: 1);
        var teammate = b.Run.Players[0];
        var holder = b.Run.Players[1];
        var salt = RoseSaltCombatState.For(holder);
        var defend = b.State.CreateCard<DefendIronclad>(holder);
        PileType.Draw.GetPile(holder).AddInternal(defend);

        b.State.CurrentSide = CombatSide.Player;
        teammate.PlayerCombatState!.Phase = PlayerTurnPhase.Play;
        holder.PlayerCombatState!.Phase = PlayerTurnPhase.AutoPrePlay;

        await CardPileCmd.AutoPlayFromDrawPile(new ThrowingPlayerChoiceContext(), holder, 1, CardPilePosition.Top, false);

        Check(holder.Creature.Block == 5 && salt.Remaining == 0 && salt.ForcedEndRequested &&
              !CombatManager.Instance.IsPlayerReadyToEndTurn(holder),
              "During AutoPrePlay, forced end stays pending until Play phase begins.");

        holder.PlayerCombatState!.Phase = PlayerTurnPhase.Play;

        Check(!salt.ForcedEndRequested &&
              CombatManager.Instance.IsPlayerReadyToEndTurn(holder) &&
              !CombatManager.Instance.IsPlayerReadyToEndTurn(teammate) &&
              !CombatManager.Instance.AllPlayersReadyToEndTurn(),
              "Entering Play phase consumes the pending forced end for only the holder.");
#if !STS2_PUBLIC
        Check(!CombatManager.Instance.CanUnEndTurn(holder), "Beta disallows backing out of AutoPrePlay forced end.");
#endif
    }

    private static async Task SeparateHoldersAccountIndependently()
    {
        using var b = new Battle(players: 2, holderAtSecondSlot: true, holderBudget: 1);
        var p0 = b.Run.Players[0];
        var p1 = b.Run.Players[1];
        p0.AddRelicInternal(ModelDb.Relic<RoseSalt>().ToMutable());
        var salt0 = RoseSaltCombatState.For(p0);
        var salt1 = RoseSaltCombatState.For(p1);
        salt0.BeginTurn(2);
        salt1.BeginTurn(1);

        var inflame = b.State.CreateCard<Inflame>(p0);
        PileType.Hand.GetPile(p0).AddInternal(inflame);
        salt0.SelectedCards.Add(inflame);
        ForcedReplayObserver.Target = inflame;
        ForcedReplayObserver.ExtraPlays = 1;

        var strike = b.State.CreateCard<StrikeIronclad>(p1);
        PileType.Hand.GetPile(p1).AddInternal(strike);
        salt1.SelectedCards.Add(strike);

        await b.Play(inflame);
        Check(p0.Creature.GetPower<StrengthPower>()?.Amount == 4 && salt0.Remaining == 0 && inflame.Pile == null &&
              salt1.Remaining == 1 && (p1.Creature.GetPower<StrengthPower>()?.Amount ?? 0) == 0,
              "Power replay spends only p0 budget.");

        ForcedReplayObserver.Target = strike;
        int hpBefore = b.Enemy.CurrentHp;
        await b.Play(strike, b.Enemy);
        Check(hpBefore - b.Enemy.CurrentHp == 6 && salt1.Remaining == 0 && salt1.ForcedEndRequested,
              "Attack replay spends only p1 budget and blocks round 1.");
    }

#if !STS2_PUBLIC
    private static async Task BetaForeignOwnerBranchingOmniscience()
    {
        var previousNetId = LocalContext.NetId;
        using var b = new Battle(players: 2, holderAtSecondSlot: true, holderBudget: 2);
        b.EnterRealPlayPhase();
        var teammate = b.Run.Players[0];
        var holder = b.Run.Players[1];
        var salt = RoseSaltCombatState.For(holder);
        var omni = b.State.CreateCard<Omniscience>(holder);
        var strike = b.State.CreateCard<StrikeIronclad>(holder);
        var decoy = b.State.CreateCard<DefendIronclad>(holder);
        PileType.Hand.GetPile(holder).AddInternal(omni);
        PileType.Draw.GetPile(holder).AddInternal(strike);
        PileType.Draw.GetPile(holder).AddInternal(decoy);
        salt.SelectedCards.Add(omni);

        var choiceTcs = new TaskCompletionSource<CardModel>(TaskCreationOptions.RunContinuationsAsynchronously);
        var enteredTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var selector = new DeferredSelector(choiceTcs, enteredTcs);
        LocalContext.NetId = holder.NetId;
        RunManager.Instance.ActionQueueSynchronizer.SetCombatState(ActionSynchronizerCombatState.PlayPhase);
        RunManager.Instance.ActionExecutor.Unpause();
        int hpBefore = b.Enemy.CurrentHp;
        try
        {
            using var localSelector = RunManager.Instance.CardSelectorStack.UseLocalSelector(selector);
            var foreignContext = new HookPlayerChoiceContext(teammate, holder.NetId, GameActionType.CombatPlayPhaseOnly);
            await b.Play(omni, null, foreignContext, isAutoPlay: true);

            Check(omni.Pile?.Type == PileType.Exhaust, "Outer OnPlayWrapper finished exhausting Omniscience upon foreign-owner pause.");
            Check(OmniscienceResolution.HasPendingWork(holder), "Pending foreign-owner selection state must stay intact after wrapper pause.");
            Check(salt.Remaining == 1 && strike.Pile?.Type == PileType.Draw && decoy.Pile?.Type == PileType.Draw &&
                  !CombatManager.Instance.IsPlayerReadyToEndTurn(holder),
                  "Target play and forced end must wait until the foreign owner completes selection.");

            await enteredTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            choiceTcs.SetResult(strike);
            await OmniscienceResolution.WaitUntilIdle(holder).WaitAsync(TimeSpan.FromSeconds(5));
            await RunManager.Instance.ActionExecutor.FinishedExecutingActions().WaitAsync(TimeSpan.FromSeconds(5));

            Check(selector.Calls == 1 && !OmniscienceResolution.HasPendingWork(holder), "Deferred selection drained cleanly once completed.");
            Check(strike.Pile?.Type == PileType.Exhaust && PileType.Draw.GetPile(holder).Cards.SequenceEqual(new CardModel[] { decoy }),
                  "Selected target Strike ended in Exhaust and decoy stayed in Draw.");
            Check(hpBefore - b.Enemy.CurrentHp == 6, "Remaining layer allowed round 0 of Strike and blocked round 1.");
            Check(CombatManager.Instance.History.CardPlaysStarted.Select(e => e.CardPlay.Card).SequenceEqual(new CardModel[] { omni, strike }) &&
                  CombatManager.Instance.History.CardPlaysFinished.Select(e => e.CardPlay.Card).SequenceEqual(new CardModel[] { omni, strike }),
                  "History records Omniscience and the single allowed Strike round.");
            Check(salt.Remaining == 0 && !salt.ForcedEndRequested &&
                  CombatManager.Instance.IsPlayerReadyToEndTurn(holder) &&
                  !CombatManager.Instance.IsPlayerReadyToEndTurn(teammate) &&
                  !CombatManager.Instance.CanUnEndTurn(holder),
                  "After deferred drain completes, only the holder turn ends and cannot be undone.");
        }
        finally
        {
            choiceTcs.TrySetCanceled();
            LocalContext.NetId = previousNetId;
        }
    }
#endif
}
