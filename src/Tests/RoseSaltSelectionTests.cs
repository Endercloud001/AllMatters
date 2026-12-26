using System.Reflection;
using AllMatters.Encounters;
using AllMatters.Relics;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Debug;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Game.PeerInput;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport.ENet;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Pooling;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Capstones;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.TestSupport;
using MegaCrit.Sts2.Core.Unlocks;
using MegaCrit.Sts2.addons.mega_text;

internal static class RoseSaltSelectionTests
{
    internal static readonly (string Name, Func<Task> Test)[] Cases =
    [
        ("Rose Salt selection click order moves B C A, respects layer limit, and zero confirm cannot reopen", OrderAndZero),
        ("Rose Salt selection full hand overflow keeps identities, locks hand and extra draws, and allows selected recycle and copies", IdentityAndHandLock),
        ("Rose Salt selection real UI click order, candidate invalidation, zero confirm and full hand overflow", NativeUi),
        ("Rose Salt selection real UI Knowing Skull true order requires local owner authorization", KnowingSkullOrder),
        ("Rose Salt selection replay and remote ordered choices move the same instances in order", ReplayAndRemote),
        ("Rose Salt selection real ENet choice transport preserves ordered combat card instances", NetworkOrder),
        ("Rose Salt selection bilingual prompt matches the fixed wording", Localization),
    ];

    private static void Check(bool condition, string message) => NativeEventTests.Check(condition, message);

    private sealed class TestChoiceContext : PlayerChoiceContext
    {
#if !STS2_PUBLIC
        public override ulong? OwnerId => null;
        public override MegaCrit.Sts2.Core.Entities.Multiplayer.GameActionType? GameActionType =>
            MegaCrit.Sts2.Core.Entities.Multiplayer.GameActionType.CombatPlayPhaseOnly;
        public override Task SignalPlayerChoiceBegun(Player chooser, PlayerChoiceOptions options) => Task.CompletedTask;
#else
        public override Task SignalPlayerChoiceBegun(PlayerChoiceOptions options) => Task.CompletedTask;
#endif
        public override Task SignalPlayerChoiceEnded() => Task.CompletedTask;
    }

    private sealed class OrderedSelector : MegaCrit.Sts2.Core.TestSupport.ICardSelector
    {
        internal CardModel[] Cards = [];
        internal bool Untrusted;
        internal int Calls;
        internal int Min = -1;
        internal int Max = -1;

        public Task<IEnumerable<CardModel>> GetSelectedCards(IEnumerable<CardModel> options, int minSelect, int maxSelect)
        {
            var offered = options.ToArray();
            Calls++;
            Min = minSelect;
            Max = maxSelect;
            if (!Untrusted)
            {
                Check(Cards.Length >= minSelect && Cards.Length <= maxSelect,
                    $"Selector must return a legal count ({Cards.Length} in {minSelect}..{maxSelect}).");
                Check(Cards.All(card => offered.Any(option => ReferenceEquals(option, card))),
                    "Selector may return only offered instances.");
            }
            return Task.FromResult<IEnumerable<CardModel>>(Cards);
        }

        public CardRewardSelection GetSelectedCardReward(IReadOnlyList<CardCreationResult> options,
            IReadOnlyList<CardRewardAlternative> alternatives) => throw new InvalidOperationException();
    }

    private sealed class Battle : IDisposable
    {
        private readonly HeadlessTestSetup.EncounterCombatScope _scope;
        private readonly ulong? _previousNetId;
        internal RunState Run => _scope.Run;
        internal Player Owner => _scope.Run.Players[0];
        internal CombatState State => _scope.Combat;
        internal RoseSaltCombatState Salt => RoseSaltCombatState.For(Owner);
        internal CardPile Hand => PileType.Hand.GetPile(Owner);
        internal CardPile Draw => PileType.Draw.GetPile(Owner);
        internal CardPile Discard => PileType.Discard.GetPile(Owner);

        internal Battle(string seed, bool withTeammate = false)
        {
            _previousNetId = LocalContext.NetId;
            var run = withTeammate
                ? HeadlessTestSetup.Run(seed, ModelDb.Character<Ironclad>(), ModelDb.Character<Silent>())
                : (RunState)HeadlessTestSetup.PlayerWithRun(seed).RunState;
            run.Players[0].AddRelicInternal(ModelDb.Relic<RoseSalt>().ToMutable());
            _scope = new HeadlessTestSetup.EncounterCombatScope(run, ModelDb.Encounter<HolesEncounter>().ToMutable());
            ClearPiles();
            Owner.PlayerCombatState!.Energy = 99;
        }

        internal void ClearPiles()
        {
            foreach (var pile in new[]
                     {
                         Hand, Draw, Discard,
                         PileType.Exhaust.GetPile(Owner), PileType.Play.GetPile(Owner),
                     })
                while (pile.Cards.Count > 0)
                    pile.RemoveInternal(pile.Cards[0]);
        }

        internal CardModel Card<T>(PileType pile) where T : CardModel
        {
            var card = State.CreateCard<T>(Owner);
            pile.GetPile(Owner).AddInternal(card);
            return card;
        }

        internal CardModel[] Cards<T>(int count, PileType pile) where T : CardModel
        {
            var cards = new CardModel[count];
            for (int i = 0; i < count; i++)
                cards[i] = Card<T>(pile);
            return cards;
        }

        internal void ResetState(int remaining)
        {
            RoseSaltSelection.ResetHandLock(Owner);
            Salt.BeginTurn(remaining);
        }

        public void Dispose()
        {
            _scope.Dispose();
            LocalContext.NetId = _previousNetId;
        }
    }

    private static async Task OrderAndZero()
    {
        using var b = new Battle("ROSE_SALT_SELECT_P2_ORDER");
        var hand = b.Cards<DefendIronclad>(5, PileType.Hand);
        var draw = b.Cards<DefendIronclad>(3, PileType.Draw); // A, C, B
        b.ResetState(3);
        var selector = new OrderedSelector { Cards = [draw[2], draw[1], draw[0]] }; // B, C, A
        using (HeadlessNativeApi.UseSelector(b.Run, selector))
            await RoseSaltSelection.ChooseAsync(new TestChoiceContext(), b.Owner);
        Check(selector.Calls == 1 && selector.Min == 0 && selector.Max == 3,
            "Rose Salt selection requests zero minimum and current layers as maximum.");
        Check(b.Hand.Cards.SequenceEqual(hand.Concat(new[] { draw[2], draw[1], draw[0] })),
            "Selected cards B, C, A must enter the hand in click order.");
        Check(b.Draw.Cards.Count == 0 && draw.All(card => b.Salt.SelectedCards.Contains(card)) &&
            b.Salt.SelectedCards.Count == 3 && b.Salt.SelectionConfirmed &&
            b.Salt.Remaining == 3 && !b.Salt.ForcedEndRequested,
            "Confirmed selection preserves identities without spending layers or requesting a forced end.");

        // Layer limit: three candidates exist but only two layers remain.
        b.ClearPiles();
        var limitHand = b.Cards<DefendIronclad>(5, PileType.Hand);
        var limitDraw = b.Cards<DefendIronclad>(3, PileType.Draw); // A, C, B
        b.ResetState(2);
        var limitSelector = new OrderedSelector { Cards = [limitDraw[2], limitDraw[1]] }; // B, C
        using (HeadlessNativeApi.UseSelector(b.Run, limitSelector))
            await RoseSaltSelection.ChooseAsync(new TestChoiceContext(), b.Owner);
        Check(limitSelector.Calls == 1 && limitSelector.Min == 0 && limitSelector.Max == 2 &&
            b.Hand.Cards.SequenceEqual(limitHand.Concat(new[] { limitDraw[2], limitDraw[1] })) &&
            b.Draw.Cards.SequenceEqual(new[] { limitDraw[0] }),
            "Selection offers at most the remaining layers and moves only the chosen instances.");

        // Untrusted result: skip invalid/duplicate instances and enforce the layer cap.
        b.ClearPiles();
        var untrustedHand = b.Cards<DefendIronclad>(5, PileType.Hand);
        var untrustedDraw = b.Cards<DefendIronclad>(4, PileType.Draw); // A, C, B, D
        var notInPile = b.State.CreateCard<DefendIronclad>(b.Owner);
        b.ResetState(3);
        var untrusted = new OrderedSelector
        {
            Untrusted = true,
            Cards = [notInPile, untrustedDraw[2], untrustedDraw[2], untrustedDraw[1],
                untrustedDraw[0], untrustedDraw[3]],
        };
        using (HeadlessNativeApi.UseSelector(b.Run, untrusted))
            await RoseSaltSelection.ChooseAsync(new TestChoiceContext(), b.Owner);
        Check(b.Hand.Cards.SequenceEqual(untrustedHand.Concat(new[]
                { untrustedDraw[2], untrustedDraw[1], untrustedDraw[0] })) &&
            b.Draw.Cards.SequenceEqual(new[] { untrustedDraw[3] }) &&
            b.Salt.SelectedCards.Count == 3 && !b.Salt.SelectedCards.Contains(notInPile) &&
            !b.Salt.SelectedCards.Contains(untrustedDraw[3]) && b.Salt.SelectionConfirmed,
            "Untrusted selection results skip invalid and duplicate instances and enforce the layer cap.");

        // Zero cards: confirm consumes the only selection and never reopens or ends the turn.
        b.ClearPiles();
        var zeroHand = b.Cards<DefendIronclad>(5, PileType.Hand);
        var zeroDraw = b.Cards<DefendIronclad>(3, PileType.Draw);
        b.ResetState(3);
        var zeroSelector = new OrderedSelector();
        using (HeadlessNativeApi.UseSelector(b.Run, zeroSelector))
            await RoseSaltSelection.ChooseAsync(new TestChoiceContext(), b.Owner);
        Check(zeroSelector.Calls == 1 && b.Salt.SelectionConfirmed && b.Salt.SelectedCards.Count == 0 &&
            b.Salt.LockedCards.Count == zeroHand.Length &&
            b.Hand.Cards.SequenceEqual(zeroHand) && b.Draw.Cards.SequenceEqual(zeroDraw) &&
            b.Salt.Remaining == 3 && !b.Salt.ForcedEndRequested,
            "Confirming zero cards uses the selection once without moving cards or ending the turn.");
        var reopenSelector = new OrderedSelector { Cards = [zeroDraw[0]] };
        using (HeadlessNativeApi.UseSelector(b.Run, reopenSelector))
            await RoseSaltSelection.ChooseAsync(new TestChoiceContext(), b.Owner);
        Check(reopenSelector.Calls == 0 && b.Salt.SelectedCards.Count == 0 &&
            b.Hand.Cards.SequenceEqual(zeroHand) && b.Draw.Cards.SequenceEqual(zeroDraw) &&
            !b.Salt.ForcedEndRequested,
            "After a zero-card confirmation, a repeated open cannot select or move any card.");
    }

    private static async Task IdentityAndHandLock()
    {
        using var b = new Battle("ROSE_SALT_SELECT_P2_IDENTITY");
        var discardCard = b.Card<DefendIronclad>(PileType.Discard);
        var initialHand = b.Cards<DefendIronclad>(9, PileType.Hand);
        var draw = b.Cards<DefendIronclad>(3, PileType.Draw); // A, C, B
        b.ResetState(3);
        var selector = new OrderedSelector { Cards = [draw[2], draw[1], draw[0]] }; // B, C, A
        using (HeadlessNativeApi.UseSelector(b.Run, selector))
            await RoseSaltSelection.ChooseAsync(new TestChoiceContext(), b.Owner);

        Check(ReferenceEquals(b.Hand.Cards.Last(), draw[2]) &&
            b.Discard.Cards.SequenceEqual(new[] { discardCard, draw[1], draw[0] }),
            "With one hand slot, B enters the hand and C then A enter discard in click order.");
        Check(initialHand.All(card => b.Salt.LockedCards.Contains(card)) &&
            draw.All(card => b.Salt.SelectedCards.Contains(card) && !b.Salt.LockedCards.Contains(card)),
            "Locked opening hand stays locked; all three selected instances keep selected identity even in discard.");

        var lockedInHand = initialHand[0];
        Check(!lockedInHand.CanPlay(out var lockedReason, out var lockedPreventer) &&
            !lockedInHand.CanPlay() &&
            (lockedReason & UnplayableReason.BlockedByHook) != 0 && lockedPreventer is RoseSalt &&
            !lockedInHand.TryManualPlay(null),
            "A locked hand card cannot be manually played and attributes the block to Rose Salt.");
        Check(draw[2].CanPlay(out var selectedReason, out _) && selectedReason == UnplayableReason.None,
            "A selected card moved into the hand remains manually playable.");

        // Recycle the selected overflow instance from discard without drawing it.
        await CardPileCmd.Add(initialHand[0], PileType.Discard);
        await CardPileCmd.Add(draw[1], PileType.Hand);
        Check(b.Hand.Cards.Contains(draw[1]) && b.Salt.SelectedCards.Contains(draw[1]) &&
            !b.Salt.LockedCards.Contains(draw[1]) && draw[1].CanPlay(),
            "Recycling a selected instance from discard to hand keeps its selected identity and playability.");

        // A freshly generated card entering hand is not locked.
        await CardPileCmd.Add(initialHand[1], PileType.Discard);
        var generated = b.State.CreateCard<DefendIronclad>(b.Owner);
        await CardPileCmd.AddGeneratedCardToCombat(generated, PileType.Hand, b.Owner);
        Check(b.Hand.Cards.Contains(generated) && !b.Salt.LockedCards.Contains(generated) &&
            !b.Salt.SelectedCards.Contains(generated) && generated.CanPlay(),
            "A temporary generated card entering hand does not inherit the locked identity.");

        // A never-locked card moved from discard to hand without a draw is not locked.
        await CardPileCmd.Add(initialHand[2], PileType.Discard);
        await CardPileCmd.Add(discardCard, PileType.Hand);
        Check(b.Hand.Cards.Contains(discardCard) && !b.Salt.LockedCards.Contains(discardCard) &&
            !b.Salt.SelectedCards.Contains(discardCard) && discardCard.CanPlay(),
            "Moving a non-selected, never-locked card from discard to hand does not lock it.");

        // Copy of a selected instance inherits selected identity.
        await CardPileCmd.Add(initialHand[3], PileType.Discard);
        var selectedCopy = draw[1].CreateClone();
        Check(b.Salt.SelectedCards.Contains(selectedCopy) && !b.Salt.LockedCards.Contains(selectedCopy),
            "A copy of a selected instance inherits selected identity.");
        await CardPileCmd.Add(selectedCopy, PileType.Hand);
        Check(selectedCopy.CanPlay(), "A selected copy in hand remains manually playable.");

        // Copy of a locked hand card inherits locked identity.
        await CardPileCmd.Add(initialHand[4], PileType.Discard);
        var lockedCopy = initialHand[5].CreateClone();
        Check(b.Salt.LockedCards.Contains(lockedCopy) && !b.Salt.SelectedCards.Contains(lockedCopy),
            "A copy of a locked hand card inherits locked identity.");
        await CardPileCmd.Add(lockedCopy, PileType.Hand);
        Check(!lockedCopy.CanPlay(out var copyReason, out var copyPreventer) &&
            (copyReason & UnplayableReason.BlockedByHook) != 0 && copyPreventer is RoseSalt,
            "A locked copy in hand cannot be manually played.");

        // Cards drawn during this turn are locked too.
        await CardPileCmd.Add(initialHand[6], PileType.Discard);
        var drawn = b.State.CreateCard<DefendIronclad>(b.Owner);
        b.Draw.AddInternal(drawn);
        var drawnCard = await CardPileCmd.Draw(new ThrowingPlayerChoiceContext(), b.Owner);
        Check(ReferenceEquals(drawnCard, drawn) && b.Hand.Cards.Contains(drawn) &&
            b.Salt.LockedCards.Contains(drawn) && !b.Salt.SelectedCards.Contains(drawn) &&
            !drawn.CanPlay(out var drawnReason, out var drawnPreventer) &&
            (drawnReason & UnplayableReason.BlockedByHook) != 0 && drawnPreventer is RoseSalt,
            "An extra card drawn during the turn is locked and cannot be manually played.");

        // Zero layers blocks every manual hand play (including selected/free cards) but
        // leaves CanPlay for cards outside the hand untouched for automatic effects.
        while (b.Salt.Remaining > 0)
            Check(b.Salt.TryStart(), "Preparation consumes the remaining layers.");
        Check(!draw[2].CanPlay() &&
            !draw[2].CanPlay(out var zeroSelectedReason, out var zeroSelectedPreventer) &&
            (zeroSelectedReason & UnplayableReason.BlockedByHook) != 0 && zeroSelectedPreventer is RoseSalt &&
            !generated.CanPlay() &&
            !generated.CanPlay(out var zeroFreeReason, out var zeroFreePreventer) &&
            (zeroFreeReason & UnplayableReason.BlockedByHook) != 0 && zeroFreePreventer is RoseSalt,
            "At zero layers, manual hand play is blocked even for selected or free hand cards.");
        await CardPileCmd.Add(draw[2], PileType.Play);
        Check(draw[2].Pile?.Type == PileType.Play &&
            draw[2].CanPlay(out var playReason, out _) && playReason == UnplayableReason.None,
            "A card outside the hand keeps its native CanPlay result for Play-pile automatic checks.");

        // Enemy turn clears both identity sets.
        await Hook.BeforeSideTurnStart(b.State, CombatSide.Enemy, b.State.HittableEnemies.ToArray());
        Check(!b.Salt.Active && !b.Salt.SelectionConfirmed &&
            b.Salt.SelectedCards.Count == 0 && b.Salt.LockedCards.Count == 0 &&
            initialHand[7].CanPlay() && initialHand[8].CanPlay(),
            "Entering the enemy turn clears selected and locked identities and restores manual play.");
    }

    private static async Task NativeUi()
    {
        using var battle = new SelectionBattle("ROSE_SALT_SELECT_UI");
        var host = await SelectionUiHost.Open(battle);
        var choices = new List<NetPlayerChoiceResult>();
        Action<Player, uint, NetPlayerChoiceResult> observe = (_, _, result) => choices.Add(result);
        var choiceSync = RunManager.Instance.PlayerChoiceSynchronizer;
        choiceSync.PlayerChoiceReceived += observe;
        try
        {
            // Click order A, B, cancel A, C, reselect A -> B, C, A; one hand slot.
            var draw = battle.ResetDefault(9, 3, out var handCount);
            Check(handCount == 9, "Preparation places nine locked hand cards.");
            var choosing = RoseSaltSelection.ChooseAsync(new TestChoiceContext(), battle.Owner);
            var screen = await WaitScreen(host, 3);
            var prompt = new CardSelectorPrefs(new LocString("card_selection", "ALL_MATTERS_ROSE_SALT"), 0, 3);
            var label = screen.GetNode<MegaRichTextLabel>("%BottomLabel");
            Check(label.Text == prompt.Prompt.GetFormattedText(),
                $"Rose Salt selection screen must show the fixed prompt (actual='{label.Text}', expected='{prompt.Prompt.GetFormattedText()}').");
            choices.Clear();
            await ClickCard(screen, draw[0]);
            await ClickCard(screen, draw[2]);
            await ClickCard(screen, draw[0]);
            await ClickCard(screen, draw[1]);
            await ClickCard(screen, draw[0]);
            await ClickConfirm(screen);
            await choosing.WaitAsync(TimeSpan.FromSeconds(10));
            await Frames(2);
            Check(choices.Count == 1 &&
                PlayerChoiceResult.FromNetData(battle.Owner, battle.Run, choices[0]).AsCombatCards()
                    .SequenceEqual(new[] { draw[2], draw[1], draw[0] }),
                "The real screen sync emits the ordered selected instance list B, C, A.");
            Check(ReferenceEquals(battle.Hand.Cards.Last(), draw[2]) &&
                battle.Discard.Cards.SequenceEqual(new[] { draw[1], draw[0] }) &&
                draw.All(card => battle.Salt.SelectedCards.Contains(card) && !battle.Salt.LockedCards.Contains(card)) &&
                battle.Salt.SelectionConfirmed,
                "The local endpoint moves B into the last hand slot then C and A to discard with preserved identities.");
            Check(NOverlayStack.Instance!.ScreenCount == 0, "Confirming removes the real selection overlay.");

            // Candidate invalidation removes only the invalid instance and keeps the remaining click order.
            draw = battle.ResetDefault(5, 3, out _);
            choosing = RoseSaltSelection.ChooseAsync(new TestChoiceContext(), battle.Owner);
            screen = await WaitScreen(host, 3);
            await ClickCard(screen, draw[0]); // A
            await ClickCard(screen, draw[1]); // C
            battle.Draw.RemoveInternal(draw[1]);
            await Frames(3);
            var grid = screen.GetNode<NCardGrid>("%CardGrid");
            await Until(() => grid.CurrentlyDisplayedCards.Count() == 2 &&
                !grid.CurrentlyDisplayedCards.Any(card => ReferenceEquals(card, draw[1])) &&
                grid.CurrentlyDisplayedCards.Any(card => ReferenceEquals(card, draw[0])) &&
                grid.CurrentlyDisplayedCards.Any(card => ReferenceEquals(card, draw[2])),
                "candidate C removal refreshes the real grid");
            await ClickCard(screen, draw[2]); // B
            await ClickConfirm(screen);
            await choosing.WaitAsync(TimeSpan.FromSeconds(10));
            await Frames(2);
            var invalidationHand = new[] { draw[0], draw[2] };
            Check(battle.Hand.Cards.Skip(5).SequenceEqual(invalidationHand) &&
                battle.Salt.SelectedCards.Contains(draw[0]) && battle.Salt.SelectedCards.Contains(draw[2]) &&
                !battle.Salt.SelectedCards.Contains(draw[1]) && battle.Salt.SelectionConfirmed,
                "Removing candidate C keeps A then B in click order and excludes the invalid instance from identity.");

            // When candidate invalidation leaves exactly the selected cards, native auto-completion runs once.
            draw = battle.ResetDefault(5, 3, out _);
            choosing = RoseSaltSelection.ChooseAsync(new TestChoiceContext(), battle.Owner);
            screen = await WaitScreen(host, 3);
            await ClickCard(screen, draw[0]); // A
            await ClickCard(screen, draw[1]); // C
            await ClickCard(screen, draw[2]); // B
            battle.Draw.RemoveInternal(draw[1]); // valid A,B == selected A,B
            await choosing.WaitAsync(TimeSpan.FromSeconds(10));
            await Frames(2);
            Check(NOverlayStack.Instance!.ScreenCount == 0 &&
                battle.Hand.Cards.Skip(5).SequenceEqual(new[] { draw[0], draw[2] }) &&
                battle.Salt.SelectedCards.Contains(draw[0]) && battle.Salt.SelectedCards.Contains(draw[2]) &&
                !battle.Salt.SelectedCards.Contains(draw[1]) && battle.Salt.SelectionConfirmed,
                "Candidate refresh that leaves all remaining cards selected auto-completes once in preserved order.");

            // Zero-card confirmation, repeated confirmation, and reopen are all ineffective after the first confirm.
            draw = battle.ResetDefault(5, 3, out _);
            choices.Clear();
            choosing = RoseSaltSelection.ChooseAsync(new TestChoiceContext(), battle.Owner);
            screen = await WaitScreen(host, 3);
            var complete = AccessTools.Method(typeof(NCombatPileCardSelectScreen), "CompleteSelection")!;
            complete.Invoke(screen, null);
            complete.Invoke(screen, null);
            await choosing.WaitAsync(TimeSpan.FromSeconds(10));
            await Frames(2);
            Check(NOverlayStack.Instance!.ScreenCount == 0 && battle.Hand.Cards.Count == 5 &&
                battle.Draw.Cards.SequenceEqual(draw) && battle.Salt.SelectedCards.Count == 0 &&
                battle.Salt.SelectionConfirmed && battle.Salt.Remaining == 3 && !battle.Salt.ForcedEndRequested &&
                choices.Count == 1 &&
                !PlayerChoiceResult.FromNetData(battle.Owner, battle.Run, choices[0]).AsCombatCards().Any(),
                "Zero-card confirmation receives empty ordered result, ignores duplicate confirmation, and does not end the turn.");
            var reopened = RoseSaltSelection.ChooseAsync(new TestChoiceContext(), battle.Owner);
            await reopened.WaitAsync(TimeSpan.FromSeconds(2));
            await Frames(2);
            Check(NOverlayStack.Instance!.ScreenCount == 0 && battle.Hand.Cards.Count == 5 &&
                battle.Draw.Cards.SequenceEqual(draw) && battle.Salt.SelectedCards.Count == 0,
                "A confirmed zero-card selection cannot be reopened or move cards.");

            // Full hand: every selected card goes to discard in order and keeps selected identity.
            draw = battle.ResetDefault(10, 3, out _);
            choosing = RoseSaltSelection.ChooseAsync(new TestChoiceContext(), battle.Owner);
            screen = await WaitScreen(host, 3);
            await ClickCard(screen, draw[2]);
            await ClickCard(screen, draw[1]);
            await ClickCard(screen, draw[0]);
            await ClickConfirm(screen);
            await choosing.WaitAsync(TimeSpan.FromSeconds(10));
            await Frames(2);
            Check(battle.Hand.Cards.Count == 10 &&
                battle.Discard.Cards.SequenceEqual(new[] { draw[2], draw[1], draw[0] }) &&
                draw.All(card => battle.Salt.SelectedCards.Contains(card) && !battle.Salt.LockedCards.Contains(card)) &&
                battle.Salt.SelectionConfirmed,
                "With a full hand, three selected cards enter discard in click order and retain selected identity.");
        }
        finally
        {
            choiceSync.PlayerChoiceReceived -= observe;
            await Frames(3);
            CombatManager.Instance.StateTracker.SetState(null);
            host.Dispose();
            await Frames(3);
            host.RestorePools();
        }
    }

    private static async Task KnowingSkullOrder()
    {
        using var battle = new SelectionBattle("ROSE_SALT_SELECT_UI_SKULL", knowingSkull: true);
        var host = await SelectionUiHost.Open(battle);
        try
        {
            battle.ClearPiles();
            for (int i = 0; i < 5; i++)
                battle.Card<DefendIronclad>(PileType.Hand);
            var wound = battle.Card<Wound>(PileType.Draw);
            var defendB = battle.Card<DefendIronclad>(PileType.Draw);
            var defendA = battle.Card<DefendIronclad>(PileType.Draw);
            var rawOrder = new[] { wound, defendB, defendA };
            battle.Owner.PlayerCombatState!.Energy = 99;
            RoseSaltCombatState.For(battle.Owner).BeginTurn(3);
            var choosing = RoseSaltSelection.ChooseAsync(new TestChoiceContext(), battle.Owner);
            var screen = await WaitScreen(host, 3);
            var grid = screen.GetNode<NCardGrid>("%CardGrid");
            await Until(() => grid.CurrentlyDisplayedCards.SequenceEqual(rawOrder),
                "authorized owner true draw order");
            Check(grid.CurrentlyDisplayedCards.SequenceEqual(rawOrder),
                "Local owner with Knowing Skull sees the true draw order, including a status card first.");

            await ClickCard(screen, wound);
            await ClickCard(screen, defendB);
            await WaitTimer(0.6);
            var selectedBefore = RoseSaltSelectionScreen.SelectedSet(screen).ToArray();
            var orderedBefore = RoseSaltSelectionScreen.OrderedFor(screen).ToArray();
            Check(selectedBefore.Length == 2 && selectedBefore.Contains(wound) &&
                selectedBefore.Contains(defendB) && orderedBefore.SequenceEqual(new[] { wound, defendB }),
                "Real UI clicks record the selected set and ordered instances before refresh.");
            var selectedHighlightsBefore = new[] { HighlightState(grid, wound), HighlightState(grid, defendB) };
            var unselectedHighlightBefore = HighlightState(grid, defendA);

            battle.Draw.InvokeContentsChanged();
            await Frames(3);
            await Until(() => grid.CurrentlyDisplayedCards.SequenceEqual(rawOrder),
                "authorized refresh preserves candidate order");
            await WaitTimer(0.6);
            var selectedAfter = RoseSaltSelectionScreen.SelectedSet(screen).ToArray();
            var orderedAfter = RoseSaltSelectionScreen.OrderedFor(screen).ToArray();
            var selectedHighlightsAfter = new[] { HighlightState(grid, wound), HighlightState(grid, defendB) };
            var unselectedHighlightAfter = HighlightState(grid, defendA);
            Check(grid.CurrentlyDisplayedCards.SequenceEqual(rawOrder) &&
                selectedAfter.Length == 2 && selectedAfter.Contains(wound) && selectedAfter.Contains(defendB) &&
                orderedAfter.SequenceEqual(new[] { wound, defendB }),
                "Knowing Skull refresh keeps the selected set and ordered instances without changing candidate order.");
            Check(selectedHighlightsAfter.SequenceEqual(selectedHighlightsBefore) &&
                unselectedHighlightAfter == unselectedHighlightBefore,
                "Knowing Skull refresh restores the real HighlightCard state of selected Ordered/selected cards and does not falsely mark the unselected card.");

            LocalContext.NetId = 2;
            AccessTools.Method(typeof(NCombatPileCardSelectScreen), "UpdatePileContents")!.Invoke(screen, null);
            LocalContext.NetId = battle.Owner.NetId;
            await Frames(3);
            await Until(() => grid.CurrentlyDisplayedCards.Count() == 3 &&
                ReferenceEquals(grid.CurrentlyDisplayedCards.Last(), wound) &&
                !grid.CurrentlyDisplayedCards.SequenceEqual(rawOrder),
                "non-local viewer default order");
            Check(ReferenceEquals(grid.CurrentlyDisplayedCards.Last(), wound) &&
                !grid.CurrentlyDisplayedCards.SequenceEqual(rawOrder),
                "A non-local viewer gets native default sorting and never sees the true draw order.");

            battle.Draw.InvokeContentsChanged();
            await Frames(3);
            await Until(() => grid.CurrentlyDisplayedCards.SequenceEqual(rawOrder),
                "owner true draw order restored");
            Check(grid.CurrentlyDisplayedCards.SequenceEqual(rawOrder),
                "Restoring the local owner with Knowing Skull shows the true draw order again.");

            await RelicCmd.Remove(battle.Owner.Relics.OfType<KnowingSkullRelic>().Single());
            battle.Draw.InvokeContentsChanged();
            await Frames(3);
            await Until(() => grid.CurrentlyDisplayedCards.Count() == 3 &&
                ReferenceEquals(grid.CurrentlyDisplayedCards.Last(), wound) &&
                !grid.CurrentlyDisplayedCards.SequenceEqual(rawOrder),
                "default order without Knowing Skull");
            Check(ReferenceEquals(grid.CurrentlyDisplayedCards.Last(), wound) &&
                !grid.CurrentlyDisplayedCards.SequenceEqual(rawOrder),
                "Without Knowing Skull, the owner's own selection view uses default sorting.");

            await ClickCard(screen, wound);
            await ClickCard(screen, defendB);
            Check(RoseSaltSelectionScreen.SelectedSet(screen).Count == 0 &&
                RoseSaltSelectionScreen.OrderedFor(screen).Count == 0,
                "Canceling selected cards clears both the selected set and ordered list before zero confirm.");
            await ClickConfirm(screen);
            await choosing.WaitAsync(TimeSpan.FromSeconds(10));
            await Frames(2);
            Check(battle.Salt.SelectionConfirmed && battle.Salt.SelectedCards.Count == 0,
                "The authorization probe closes by confirming zero cards.");
        }
        finally
        {
            await Frames(3);
            CombatManager.Instance.StateTracker.SetState(null);
            host.Dispose();
            await Frames(3);
            host.RestorePools();
        }
    }

    private static async Task ReplayAndRemote()
    {
        // Replay: CardSelectCmd waits for the recorded ordered combat instances instead of opening UI.
        using (var replayBattle = new Battle("ROSE_SALT_SELECT_P2_REPLAY"))
        {
            var replayHand = replayBattle.Cards<DefendIronclad>(9, PileType.Hand);
            var replayDraw = replayBattle.Cards<DefendIronclad>(3, PileType.Draw); // A, C, B
            replayBattle.ResetState(3);
            var previousNet = RunManager.Instance.NetService;
            var previousChoice = RunManager.Instance.PlayerChoiceSynchronizer;
            var replayNet = DispatchProxy.Create<INetGameService, FakeNetService>();
            var replayProxy = (FakeNetService)(object)replayNet;
            replayProxy.GameType = NetGameType.Replay;
            replayProxy.Id = 1;
            var replaySync = new PlayerChoiceSynchronizer(replayNet, replayBattle.Run);
            SwapRunNetwork(replayNet, replaySync);
            try
            {
                var choosing = RoseSaltSelection.ChooseAsync(new TestChoiceContext(), replayBattle.Owner);
                await Until(() => replaySync.ChoiceIds.Count == 1 && replaySync.ChoiceIds[0] == 1,
                    "replay reserved choice id");
                var ordered = new[] { replayDraw[2], replayDraw[1], replayDraw[0] };
                replaySync.ReceiveReplayChoice(replayBattle.Owner, 0,
                    PlayerChoiceResult.FromMutableCombatCards(ordered).ToNetData());
                await choosing.WaitAsync(TimeSpan.FromSeconds(10));
                await Frames(2);
                Check(replayBattle.Hand.Cards.Skip(9).SequenceEqual(new[] { replayDraw[2] }) &&
                    replayBattle.Discard.Cards.SequenceEqual(new[] { replayDraw[1], replayDraw[0] }) &&
                    ordered.All(card => replayBattle.Salt.SelectedCards.Contains(card)) &&
                    replayBattle.Salt.SelectionConfirmed,
                    "Replay resolves ordered combat instances and moves B, C, A in that order.");
                Check(replayBattle.Hand.Cards.Take(9).SequenceEqual(replayHand),
                    "Replay movement does not reorder existing locked hand cards.");
            }
            finally
            {
                SwapRunNetwork(previousNet, previousChoice);
                replaySync.Dispose();
            }
        }

        // Remote peer: WaitForRemoteChoice receives the ordered wire message and moves the same instances.
        using (var remoteBattle = new Battle("ROSE_SALT_SELECT_P2_REMOTE", withTeammate: true))
        {
            var remoteHand = remoteBattle.Cards<DefendIronclad>(9, PileType.Hand);
            var remoteDraw = remoteBattle.Cards<DefendIronclad>(3, PileType.Draw); // A, C, B
            remoteBattle.ResetState(3);
            var previousNet = RunManager.Instance.NetService;
            var previousChoice = RunManager.Instance.PlayerChoiceSynchronizer;
            var localNet = DispatchProxy.Create<INetGameService, FakeNetService>();
            var remoteNet = DispatchProxy.Create<INetGameService, FakeNetService>();
            var localProxy = (FakeNetService)(object)localNet;
            var remoteProxy = (FakeNetService)(object)remoteNet;
            localProxy.GameType = NetGameType.Host;
            localProxy.Id = 1;
            remoteProxy.GameType = NetGameType.Client;
            remoteProxy.Id = 2;
            localProxy.Peer = remoteProxy;
            remoteProxy.Peer = localProxy;
            var localSync = new PlayerChoiceSynchronizer(localNet, remoteBattle.Run);
            var remoteSync = new PlayerChoiceSynchronizer(remoteNet, remoteBattle.Run);
            SwapRunNetwork(remoteNet, remoteSync);
            LocalContext.NetId = 2;
            try
            {
                var choosing = RoseSaltSelection.ChooseAsync(new TestChoiceContext(), remoteBattle.Owner);
                await Until(() => remoteSync.ChoiceIds.Count == 1 && remoteSync.ChoiceIds[0] == 1,
                    "remote reserved choice id");
                uint localId = localSync.ReserveChoiceId(remoteBattle.Owner);
                var ordered = new[] { remoteDraw[2], remoteDraw[1], remoteDraw[0] };
                localSync.SyncLocalChoice(remoteBattle.Owner, localId,
                    PlayerChoiceResult.FromMutableCombatCards(ordered));
                await choosing.WaitAsync(TimeSpan.FromSeconds(10));
                await Frames(2);
                Check(remoteBattle.Hand.Cards.Skip(9).SequenceEqual(new[] { remoteDraw[2] }) &&
                    remoteBattle.Hand.Cards.Take(9).SequenceEqual(remoteHand) &&
                    remoteBattle.Discard.Cards.SequenceEqual(new[] { remoteDraw[1], remoteDraw[0] }) &&
                    ordered.All(card => remoteBattle.Salt.SelectedCards.Contains(card)) &&
                    remoteBattle.Salt.SelectionConfirmed,
                    "The remote endpoint resolves the ordered message and moves B, C, A in that order.");
            }
            finally
            {
                LocalContext.NetId = remoteBattle.Owner.NetId;
                SwapRunNetwork(previousNet, previousChoice);
                localSync.Dispose();
                remoteSync.Dispose();
            }
        }
    }

    private static async Task NetworkOrder()
    {
        using var b = new Battle("ROSE_SALT_SELECT_P2_ENET");
        var draw = b.Cards<DefendIronclad>(3, PileType.Draw);
        var (host, client) = await ConnectOwners();
        var localSync = new PlayerChoiceSynchronizer(host, b.Run);
        var remoteSync = new PlayerChoiceSynchronizer(client, b.Run);
        try
        {
            var localId = localSync.ReserveChoiceId(b.Owner);
            var remoteId = remoteSync.ReserveChoiceId(b.Owner);
            Check(localId == 0 && remoteId == 0, "Both ENet peers reserve the same ordered choice id.");
            var waiting = remoteSync.WaitForRemoteChoice(b.Owner, remoteId);
            var ordered = new[] { draw[2], draw[1], draw[0] };
            localSync.SyncLocalChoice(b.Owner, localId, PlayerChoiceResult.FromMutableCombatCards(ordered));
            var tree = (SceneTree)Engine.GetMainLoop();
            ulong deadline = Time.GetTicksMsec() + 10000;
            while (!waiting.IsCompleted && Time.GetTicksMsec() < deadline)
            {
                host.Update();
                client.Update();
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            }
            Check(waiting.IsCompleted, "The real ENet transport delivered the ordered player choice.");
            var received = await waiting.WaitAsync(TimeSpan.FromSeconds(2));
            var resolved = received.AsCombatCards().ToArray();
            Check(resolved.Length == 3 && resolved.SequenceEqual(ordered) &&
                resolved[0] == draw[2] && resolved[1] == draw[1] && resolved[2] == draw[0],
                "The real ENet choice preserves ordered instance ids B, C, A without set or name substitution.");
        }
        finally
        {
            localSync.Dispose();
            remoteSync.Dispose();
            if (client.IsConnected) client.Disconnect(NetError.Quit);
            if (host.IsConnected) host.Disconnect(NetError.Quit);
        }
    }

    private static async Task<(NetHostGameService Host, NetClientGameService Client)> ConnectOwners()
    {
        NetHostGameService? host = null;
        NetClientGameService? client = null;
        try
        {
            MessageTypes.Initialize();
#if STS2_PUBLIC
            host = new NetHostGameService();
            client = new NetClientGameService();
#else
            host = new NetHostGameService(PeerVersionInfo.LocalDefault());
            client = new NetClientGameService(PeerVersionInfo.LocalDefault());
#endif
            using var socket = new System.Net.Sockets.UdpClient(0);
            ushort port = (ushort)((System.Net.IPEndPoint)socket.Client.LocalEndPoint!).Port;
            socket.Close();
            Check(!host.StartENetHost(port, 1).HasValue, "The two native peers authenticate on a loopback host.");
            host.ClientConnected += id => host.SetPeerReadyForBroadcasting(id);
            var transport = new ENetClient(client);
            client.Initialize(transport, PlatformType.None);
            client.RegisterMessageHandler<InitialGameInfoMessage>((_, _) => { });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var connect = transport.ConnectToHost(2, "127.0.0.1", port, timeout.Token);
            var tree = (SceneTree)Engine.GetMainLoop();
            while (!timeout.IsCancellationRequested &&
                (!connect.IsCompleted || host.ConnectedPeers.Count != 1 || !client.IsConnected))
            {
                host.Update();
                client.Update();
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            }
            Check(!timeout.IsCancellationRequested && !(await connect).HasValue &&
                host.NetId == 1 && host.ConnectedPeers.Single().peerId == 2,
                "Both native peers are connected for the real network choice.");
            return (host, client);
        }
        catch
        {
            if (client?.IsConnected == true) client.Disconnect(NetError.Quit);
            if (host?.IsConnected == true) host.Disconnect(NetError.Quit);
            throw;
        }
    }

    private static Task Localization()
    {
        const string English = "Choose up to {Amount} cards to add to your hand. They enter your hand in selection order; if your hand is full, they enter your discard pile.";
        const string Chinese = "选择至多{Amount}张牌加入手牌。按照选择顺序加入，手牌已满时进入弃牌堆。";
        try
        {
            foreach (var (language, expected) in new[] { ("eng", English), ("zhs", Chinese) })
            {
                LocManager.Instance.SetLanguage(language);
                var prompt = new LocString("card_selection", "ALL_MATTERS_ROSE_SALT");
                Check(prompt.GetRawText() == expected, $"Rose Salt prompt raw text missing for {language}.");
                var prefs = new CardSelectorPrefs(prompt, 0, 4);
                Check(prefs.Prompt.GetFormattedText() == expected.Replace("{Amount}", "4") &&
                    prefs.MinSelect == 0 && prefs.MaxSelect == 4 && prefs.RequireManualConfirmation,
                    $"Rose Salt prompt must format Amount from the selector preferences for {language}.");
            }
        }
        finally
        {
            LocManager.Instance.SetLanguage("eng");
        }
        return Task.CompletedTask;
    }

    private static void SwapRunNetwork(INetGameService net, PlayerChoiceSynchronizer sync)
    {
        AccessTools.Property(typeof(RunManager), nameof(RunManager.NetService))!.SetValue(RunManager.Instance, net);
        AccessTools.Property(typeof(RunManager), nameof(RunManager.PlayerChoiceSynchronizer))!.SetValue(RunManager.Instance, sync);
    }

    private class FakeNetService : DispatchProxy
    {
        internal NetGameType GameType { get; set; } = NetGameType.Host;
        internal ulong Id { get; set; } = 1;
        internal FakeNetService? Peer { get; set; }
        private readonly Dictionary<Type, Delegate> handlers = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod == null)
                return null;
            switch (targetMethod.Name)
            {
                case "get_Type": return GameType;
                case "get_NetId": return Id;
                case "get_Platform": return PlatformType.None;
                case "get_IsConnected": return true;
                case "get_IsGameLoading": return false;
                case "RegisterMessageHandler":
                    if (args is [Delegate handler])
                        handlers[targetMethod.GetGenericArguments()[0]] = handler;
                    return null;
                case "UnregisterMessageHandler":
                    var messageType = targetMethod.GetGenericArguments()[0];
                    if (args is [Delegate existing] && handlers.TryGetValue(messageType, out var current) &&
                        ReferenceEquals(current, existing))
                        handlers.Remove(messageType);
                    return null;
                case "SendMessage":
                    if (args is { Length: > 0 } && args[0] is { } message)
                        Peer?.Receive(message, Id);
                    return null;
                default:
                    return targetMethod.ReturnType != typeof(void) && targetMethod.ReturnType.IsValueType
                        ? Activator.CreateInstance(targetMethod.ReturnType)
                        : null;
            }
        }

        internal void Receive(object message, ulong senderId)
        {
            if (handlers.TryGetValue(message.GetType(), out var handler))
                handler.DynamicInvoke(message, senderId);
        }
    }

    // Minimal native UI host without a map/session: NGame/NRun/GlobalUi,
    // the real overlay stack and a real combat room for native selection screens.
    private sealed class SelectionBattle : IDisposable
    {
        private readonly ulong? previousNetId = LocalContext.NetId;
        private readonly HeadlessTestSetup.EncounterCombatScope scope;
        internal RunState Run { get; }
        internal CombatState Combat { get; }
        internal CombatRoom Room { get; }
        internal Player Owner { get; }
        internal CardPile Hand => PileType.Hand.GetPile(Owner);
        internal CardPile Draw => PileType.Draw.GetPile(Owner);
        internal CardPile Discard => PileType.Discard.GetPile(Owner);
        internal RoseSaltCombatState Salt => RoseSaltCombatState.For(Owner);

        internal SelectionBattle(string seed, bool knowingSkull = false)
        {
            var player = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
            Run = RunState.CreateForTest([player],
                acts: [ModelDb.Act<Overgrowth>(), ModelDb.Act<Hive>()], seed: seed);
            Run.CurrentActIndex = 1;
            scope = new HeadlessTestSetup.EncounterCombatScope(Run,
                ModelDb.Encounter<KnowledgeDemonBoss>().ToMutable(), setUpMonster: false);
            Owner = scope.Run.Players[0];
            Combat = scope.Combat;
            Owner.AddRelicInternal(ModelDb.Relic<RoseSalt>().ToMutable());
            if (knowingSkull)
                Owner.AddRelicInternal(ModelDb.Relic<KnowingSkullRelic>().ToMutable());
            Room = new CombatRoom(Combat);
            Run.PushRoom(Room);
            scope.Monster.SetUpForCombat();
            ClearPiles();
        }

        internal void ClearPiles()
        {
            foreach (var pile in new[]
                     {
                         Hand, Draw, Discard,
                         PileType.Exhaust.GetPile(Owner), PileType.Play.GetPile(Owner),
                     })
                while (pile.Cards.Count > 0)
                    pile.RemoveInternal(pile.Cards[0]);
        }

        internal CardModel Card<T>(PileType pile) where T : CardModel
        {
            var card = Combat.CreateCard<T>(Owner);
            pile.GetPile(Owner).AddInternal(card);
            return card;
        }

        internal CardModel[] ResetDefault(int handCount, int remaining, out int actualHand)
        {
            ClearPiles();
            RoseSaltSelection.ResetHandLock(Owner);
            for (int i = 0; i < handCount; i++)
                Card<DefendIronclad>(PileType.Hand);
            actualHand = handCount;
            var first = Card<DefendIronclad>(PileType.Draw);
            var second = Card<DefendIronclad>(PileType.Draw);
            var third = Card<DefendIronclad>(PileType.Draw);
            Owner.PlayerCombatState!.Energy = 99;
            Salt.BeginTurn(remaining);
            return [first, second, third];
        }

        public void Dispose()
        {
            CombatManager.Instance.StateTracker.SetState(null);
            scope.Dispose();
            LocalContext.NetId = previousNetId;
        }
    }

    private sealed class SelectionUiHost : IDisposable
    {
        private static SelectionUiHost? active;
        private static bool scriptsRegistered;
        private readonly SceneTree tree = (SceneTree)Engine.GetMainLoop();
        private readonly Window viewport;
        private readonly Vector2I size;
        private readonly Vector2I content;
        private readonly Window.ContentScaleModeEnum mode;
        private readonly Window.ContentScaleAspectEnum aspect;
        private readonly bool testing = TestMode.IsOn;
        private readonly Func<bool> autoSlayer = NonInteractiveMode.AutoSlayerCheck;
        private readonly FieldInfo consoleField =
            AccessTools.Field(typeof(MegaCrit.Sts2.Core.Nodes.Debug.NDevConsole), "_instance")!;
        private readonly object? previousConsole;
        private readonly NGame? previousGame;
        private readonly System.Collections.IDictionary pools;
        private readonly object? previousCards;
        private readonly object? previousHolders;
        private readonly Harmony patches = new("AllMatters.Tests.RoseSaltSelectionUi");
        private readonly List<StringName> addedActions = [];
        private bool replacedPools;
        private IDisposable? atlases;
        private NodePool<NCard>? cardsPool;
        private NodePool<NGridCardHolder>? holdersPool;
        private NGame game = null!;
        private NInputManager input = null!;
        private NControllerManager controller = null!;
        private NHotkeyManager hotkeys = null!;
        private NCursorManager cursor = null!;
        private NTargetManager target = null!;
        private NMultiplayerPlayerStateContainer players = null!;
        private NSceneContainer scenes = null!;
        private NSceneContainer rooms = null!;
        private NRun run = null!;
        private NGlobalUi global = null!;
        private NOverlayStack overlays = null!;
        private NMapScreen map = null!;
        private NCapstoneContainer capstone = null!;
        private NCapstoneSubmenuStack submenu = null!;
        private Node? hoverTips;
        private MegaCrit.Sts2.Core.Nodes.Debug.NDevConsole? console;
        private MegaCrit.Sts2.Core.Nodes.Vfx.Utilities.NScreenShake? shake;
        private NCombatRoom? combatNode;
        private bool disposed;

        internal NOverlayStack Overlays => overlays;

        private static bool SkipNativeLifecycle() => false;
        private static bool SkipAudio() => false;
        private static bool CreatureNode(MegaCrit.Sts2.Core.Entities.Creatures.Creature __instance,
            ref NCreature? __result)
        {
            __result = active?.combatNode?.GetCreatureNode(__instance);
            return false;
        }

        private SelectionUiHost()
        {
            viewport = tree.Root;
            size = viewport.Size;
            content = viewport.ContentScaleSize;
            mode = viewport.ContentScaleMode;
            aspect = viewport.ContentScaleAspect;
            previousConsole = consoleField.GetValue(null);
            previousGame = NGame.Instance;
            pools = (System.Collections.IDictionary)AccessTools.Field(typeof(NodePool), "_pools")!.GetValue(null)!;
            previousCards = pools[typeof(NCard)];
            previousHolders = pools[typeof(NGridCardHolder)];
        }

        internal static async Task<SelectionUiHost> Open(SelectionBattle battle)
        {
            var host = new SelectionUiHost();
            try
            {
                await host.Mount(battle);
                return host;
            }
            catch
            {
                host.Dispose();
                await Frames(3);
                host.RestorePools();
                throw;
            }
        }

        private async Task Mount(SelectionBattle battle)
        {
            active = this;
            viewport.ContentScaleSize = new Vector2I(1920, 1080);
            viewport.ContentScaleMode = Window.ContentScaleModeEnum.CanvasItems;
            viewport.ContentScaleAspect = Window.ContentScaleAspectEnum.Expand;
            viewport.Size = new Vector2I(1920, 1080);
            HeadlessUiHost.EnsureInputActions();
            foreach (string name in new[]
                     {
                         "debug_hide_intents", "debug_hide_combat_ui", "debug_hide_play_container",
                         "debug_hide_hand", "debug_hide_hp_bars", "debug_hide_text_vfx",
                         "debug_hide_targeting_ui", "debug_slow_rewards", "debug_hide_mp_targeting",
                         "debug_hide_mp_intents",
                     }
                     .Concat(Enumerable.Range(1, 10).Select(index => "mega_select_card_" + index))
                     .Concat(new[]
                     {
                         DebugHotkey.speedUp.ToString(), DebugHotkey.speedDown.ToString(),
                         DebugHotkey.hideProceedButton.ToString(), DebugHotkey.hideHoverTips.ToString(),
                     }))
            {
                StringName action = name;
                if (InputMap.HasAction(action))
                    continue;
                InputMap.AddAction(action);
                addedActions.Add(action);
            }
            atlases = HeadlessTestSetup.LoadAtlases("card_atlas", "relic_atlas", "ui_atlas", "compressed");
            if (!scriptsRegistered)
            {
                AccessTools.Method(typeof(Node).Assembly.GetType("Godot.Bridge.ScriptManagerBridge")!,
                    "LookupScriptsInAssembly")!.Invoke(null, [typeof(NCombatRoom).Assembly]);
                scriptsRegistered = true;
            }
            foreach (var type in new[] { typeof(NRun), typeof(NGlobalUi), typeof(NCapstoneSubmenuStack) })
                patches.Patch(AccessTools.Method(type, "_Ready"),
                    prefix: new HarmonyMethod(typeof(SelectionUiHost), nameof(SkipNativeLifecycle)));
            game = new NGame();
            input = new NInputManager();
            scenes = new NSceneContainer();
            run = new NRun();
            global = new NGlobalUi();
            capstone = new NCapstoneContainer();
            submenu = new NCapstoneSubmenuStack();
            run.ProcessMode = Node.ProcessModeEnum.Disabled;
            global.ProcessMode = Node.ProcessModeEnum.Always;
            AccessTools.Property(typeof(NGame), nameof(NGame.Instance))!.SetValue(null, game);
            AccessTools.Property(typeof(NGame), nameof(NGame.RootSceneContainer))!.SetValue(game, scenes);
            AccessTools.Property(typeof(NGame), nameof(NGame.InputManager))!.SetValue(game, input);
            AccessTools.Property(typeof(NSceneContainer), nameof(NSceneContainer.CurrentScene))!.SetValue(scenes, run);
            AccessTools.Property(typeof(NRun), nameof(NRun.GlobalUi))!.SetValue(run, global);
            AccessTools.Property(typeof(NGlobalUi), nameof(NGlobalUi.CapstoneContainer))!.SetValue(global, capstone);
            AccessTools.Property(typeof(NGlobalUi), nameof(NGlobalUi.SubmenuStack))!.SetValue(global, submenu);
            run.AddChild(global);
            global.AddChild(submenu);
            await HeadlessUiHost.Mount(run);
            run.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            global.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            var nativeRun = run;
            nativeRun.GlobalUi.MouseFilter = Control.MouseFilterEnum.Ignore;
            hotkeys = new NHotkeyManager();
            AccessTools.Property(typeof(NGame), nameof(NGame.HotkeyManager))!.SetValue(game, hotkeys);
            await HeadlessUiHost.Mount(hotkeys);
            controller = new NControllerManager();
            AccessTools.Property(typeof(NInputManager), "ControllerManager")!.SetValue(input, controller);
            cursor = new NCursorManager();
            AccessTools.Property(typeof(NGame), nameof(NGame.CursorManager))!.SetValue(game, cursor);
            target = new NTargetManager();
            players = new NMultiplayerPlayerStateContainer();
            players.Initialize(battle.Run);
            AccessTools.Property(typeof(NGlobalUi), nameof(NGlobalUi.TargetManager))!.SetValue(nativeRun.GlobalUi, target);
            AccessTools.Property(typeof(NGlobalUi), nameof(NGlobalUi.MultiplayerPlayerContainer))!
                .SetValue(nativeRun.GlobalUi, players);
            console = new MegaCrit.Sts2.Core.Nodes.Debug.NDevConsole { Visible = false };
            consoleField.SetValue(null, console);
            shake = new MegaCrit.Sts2.Core.Nodes.Vfx.Utilities.NScreenShake();
            AccessTools.Field(typeof(NGame), "_screenShake")!.SetValue(game, shake);
            foreach (string method in new[] { "_EnterTree", "_Ready", "_ExitTree" })
                patches.Patch(AccessTools.Method(typeof(NGame), method),
                    prefix: new HarmonyMethod(typeof(SelectionUiHost), nameof(SkipNativeLifecycle)));
            game.MouseFilter = Control.MouseFilterEnum.Ignore;
            hoverTips = new Node { Name = "HoverTipsContainer" };
            game.AddChild(hoverTips);
            AccessTools.Property(typeof(NGame), nameof(NGame.HoverTipsContainer))!.SetValue(game, hoverTips);
            patches.Patch(AccessTools.Method(typeof(SfxCmd), nameof(SfxCmd.Play), [typeof(string), typeof(float)]),
                prefix: new HarmonyMethod(typeof(SelectionUiHost), nameof(SkipAudio)));
            patches.Patch(AccessTools.Method(typeof(NMapScreen), "_Ready"),
                prefix: new HarmonyMethod(typeof(SelectionUiHost), nameof(SkipNativeLifecycle)));
            patches.Patch(AccessTools.Method(typeof(NMapScreen), "_Process"),
                prefix: new HarmonyMethod(typeof(SelectionUiHost), nameof(SkipNativeLifecycle)));
            map = new NMapScreen();
            AccessTools.Property(typeof(NGlobalUi), nameof(NGlobalUi.MapScreen))!.SetValue(nativeRun.GlobalUi, map);
            overlays = new NOverlayStack { ProcessMode = Node.ProcessModeEnum.Always, MouseFilter = Control.MouseFilterEnum.Ignore };
            var backstop = new Control { Name = "OverlayBackstop" };
            overlays.AddChild(backstop);
            AccessTools.Property(typeof(NGlobalUi), nameof(NGlobalUi.Overlays))!.SetValue(nativeRun.GlobalUi, overlays);
            AccessTools.Property(typeof(NRun), nameof(NRun.ScreenStateTracker))!
                .SetValue(nativeRun, new ScreenStateTracker(map, capstone, overlays));
            nativeRun.GlobalUi.AddChild(map);
            map.Hide();
            map.SetProcess(false);
            nativeRun.GlobalUi.AddChild(overlays);
            overlays.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            backstop.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            rooms = new NSceneContainer { ProcessMode = Node.ProcessModeEnum.Always };
            AccessTools.Field(typeof(NRun), "_roomContainer")!.SetValue(nativeRun, rooms);
            nativeRun.AddChild(rooms);
            rooms.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            await HeadlessUiHost.Mount(game);
            game.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            nativeRun.MoveChild(nativeRun.GlobalUi, nativeRun.GetChildCount() - 1);
            replacedPools = true;
            pools.Remove(typeof(NCard));
            pools.Remove(typeof(NGridCardHolder));
            cardsPool = NodePool.Init<NCard>(NCard.AssetPaths.First(), 0);
            holdersPool = NodePool.Init<NGridCardHolder>(NGridCardHolder.AssetPaths.Single(), 0);
            TestMode.IsOn = false;
            NonInteractiveMode.AutoSlayerCheck = () => false;
            combatNode = NCombatRoom.Create(battle.Room, CombatRoomMode.ActiveCombat)!;
            AccessTools.Property(typeof(NSceneContainer), nameof(NSceneContainer.CurrentScene))!
                .SetValue(rooms, combatNode);
            rooms.AddChild(combatNode);
            combatNode.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            combatNode.Ui.Activate(battle.Combat);
            patches.Patch(AccessTools.Method(typeof(MegaCrit.Sts2.Core.Entities.Creatures.Creature), "GetCreatureNode"),
                prefix: new HarmonyMethod(typeof(SelectionUiHost), nameof(CreatureNode)));
            ActiveScreenContext.Instance.Update();
            await Frames(3);
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            try
            {
                if (overlays != null && GodotObject.IsInstanceValid(overlays)) overlays.Free();
                if (combatNode != null && GodotObject.IsInstanceValid(combatNode)) combatNode.Free();
                if (hoverTips != null && GodotObject.IsInstanceValid(hoverTips)) hoverTips.Free();
                FreePool(holdersPool);
                FreePool(cardsPool);
                foreach (Node? node in new Node?[]
                         {
                             map, capstone, rooms, hotkeys, controller, cursor, target, players, console, shake,
                             global, submenu, run, scenes, input, game,
                         })
                    if (node != null && GodotObject.IsInstanceValid(node))
                        node.Free();
            }
            finally
            {
                active = null;
                consoleField.SetValue(null, previousConsole);
                AccessTools.Property(typeof(NGame), nameof(NGame.Instance))!.SetValue(null, previousGame);
                try
                {
                    patches.UnpatchAll(patches.Id);
                }
                finally
                {
                    atlases?.Dispose();
                    foreach (var action in addedActions)
                        InputMap.EraseAction(action);
                    TestMode.IsOn = testing;
                    NonInteractiveMode.AutoSlayerCheck = autoSlayer;
                    viewport.ContentScaleSize = content;
                    viewport.ContentScaleMode = mode;
                    viewport.ContentScaleAspect = aspect;
                    viewport.Size = size;
                }
            }
        }

        internal void RestorePools()
        {
            if (!replacedPools)
                return;
            replacedPools = false;
            pools.Remove(typeof(NCard));
            pools.Remove(typeof(NGridCardHolder));
            if (previousCards != null) pools[typeof(NCard)] = previousCards;
            if (previousHolders != null) pools[typeof(NGridCardHolder)] = previousHolders;
        }
    }

    private static void FreePool<T>(NodePool<T>? pool) where T : Node, IPoolable
    {
        if (pool == null)
            return;
        var used = (IEnumerable<T>)AccessTools.Field(typeof(NodePool<T>), "_usedObjects")!.GetValue(pool)!;
        foreach (var node in used.Concat(pool.DebugFreeObjects).Distinct().ToArray())
            if (GodotObject.IsInstanceValid(node))
                node.Free();
    }

    private static async Task<NCombatPileCardSelectScreen> WaitScreen(SelectionUiHost host, int expectedCount)
    {
        var overlays = host.Overlays;
        await Until(() => overlays.Peek() is NCombatPileCardSelectScreen, "Rose Salt selection screen");
        var screen = (NCombatPileCardSelectScreen)overlays.Peek()!;
        var grid = screen.GetNode<NCardGrid>("%CardGrid");
        await Until(() => grid.CurrentlyDisplayedCards.Count() == expectedCount &&
            grid.CurrentlyDisplayedCardHolders.All(holder =>
                holder.IsInsideTree() && holder.Hitbox.GetGlobalRect().Size.X > 0),
            "Rose Salt selection grid");
        return screen;
    }

    private static async Task ClickCard(NCombatPileCardSelectScreen screen, CardModel card)
    {
        var grid = screen.GetNode<NCardGrid>("%CardGrid");
        await Until(() => grid.CurrentlyDisplayedCardHolders.Any(holder => ReferenceEquals(holder.CardModel, card)),
            "selected card holder");
        var holder = grid.CurrentlyDisplayedCardHolders
            .Single(item => ReferenceEquals(item.CardModel, card));
        await Click(holder.Hitbox.GetGlobalRect().GetCenter());
    }

    private static async Task ClickConfirm(NCombatPileCardSelectScreen screen)
    {
        var confirm = screen.GetNode<Control>("%Confirm");
        await Until(() => confirm.IsInsideTree() && confirm.GetGlobalRect().Size.X > 0, "confirm button");
        await Click(confirm.GetGlobalRect().GetCenter());
    }

    private static async Task Click(Vector2 point)
    {
        var viewport = ((SceneTree)Engine.GetMainLoop()).Root;
        viewport.PushInput(new InputEventMouseMotion { Position = point, GlobalPosition = point }, true);
        await Frames(1);
        viewport.PushInput(new InputEventMouseButton
        {
            ButtonIndex = MouseButton.Left, Pressed = true, Position = point, GlobalPosition = point,
        }, true);
        await Frames(1);
        viewport.PushInput(new InputEventMouseButton
        {
            ButtonIndex = MouseButton.Left, Pressed = false, Position = point, GlobalPosition = point,
        }, true);
        await Frames(2);
    }

    private static async Task Frames(int count = 1)
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        for (int frame = 0; frame < count; frame++)
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }

    private static async Task WaitTimer(double seconds)
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        await tree.ToSignal(tree.CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);
    }

    // Compare the readable visual state of the real CardHighlight node and its
    // children (visibility, modulate and material).
    private static string HighlightState(NCardGrid grid, CardModel card)
    {
        var node = grid.GetCardNode(card) ?? throw new InvalidOperationException($"Missing holder for {card}.");
        var parts = new List<string>();
        void AddNode(Node target, string label)
        {
            var type = target.GetType();
            parts.Add($"node:{label}:{type.Name}");
            foreach (string propertyName in new[] { "Visible", "Modulate", "SelfModulate", "Color", "Material" })
            {
                var property = type.GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
                if (property == null || property.GetIndexParameters().Length != 0)
                    continue;
                object? value;
                try
                {
                    value = property.GetValue(target);
                }
                catch
                {
                    continue;
                }
                parts.Add($"{propertyName}={(propertyName == "Material" ? DescribeMaterial(value) : value)}");
            }
            int index = 0;
            foreach (Node child in target.GetChildren())
                AddNode(child, $"{label}/{index++}:{child.GetType().Name}");
        }
        AddNode(node.CardHighlight, "highlight");
        return string.Join(";", parts);
    }

    private static string DescribeMaterial(object? value) =>
        value is Resource resource
            ? $"{resource.GetType().Name}:{resource.ResourcePath}"
            : value?.ToString() ?? "null";

    private static async Task Until(Func<bool> condition, string stage)
    {
        ulong deadline = Time.GetTicksMsec() + 10000;
        while (!condition() && Time.GetTicksMsec() < deadline)
            await Frames(1);
        Check(condition(), $"Rose Salt selection did not reach {stage}.");
    }

}
