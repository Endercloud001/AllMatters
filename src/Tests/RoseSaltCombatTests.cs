using AllMatters.Encounters;
using AllMatters.Relics;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Extensions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.TestSupport;
using static NativeEventTests;

internal static class RoseSaltCombatTests
{
    internal static readonly (string Name, Func<Task> Test)[] Cases =
    [
        ("Rose Salt replay empty budget blocks manual potion enqueue but preserves native resolution", PotionAtZero),
        ("Rose Salt combat six of eight resolve without moving either excess instance", SixOfEight),
        ("Rose Salt combat blocked, ended and empty-budget draws leave piles and RNG untouched", Blocked),
        ("Rose Salt combat mixed discard rejects the predicted Wound before shuffle or random sampling", MixedDiscard),
#if !STS2_PUBLIC
        ("Rose Salt combat beta random modifier consumes the next sample without replacing the selected card", RandomModifier),
        ("Rose Salt combat beta modifies a shuffled candidate once before movement and preserves vetoed discards", ModifyAtShuffle),
#endif
        ("Rose Salt combat one shuffle listener can veto the final candidate before movement", ModifiedShuffle),
        ("Rose Salt combat rejection inside native autoplay keeps the draw slot and exhaust flag", LateRejection),
        ("Rose Salt combat last layer requests one end and the combatWon flag discards it", ForcedEnd),
        ("Rose Salt combat final Havoc finishes without moving the following top card", LastHavoc),
        ("Rose Salt combat nested draw changes the second autoplay candidate", NestedDraw),
        ("Rose Salt combat random selection consumes exactly two native samples", RandomSelection),
        ("Rose Salt combat empty draw shuffles the first resolved discard before the second play", ShortPile),
        ("Rose Salt selection follows native turn callbacks and clears on a new turn or removal", SelectionBoundary),
        ("Rose Salt combat Mayhem spends before one post-auto refill and never resets at end", AutoPhase),
        ("Rose Salt combat enemy and consecutive player turn callbacks, removal and combat end clear identities", Boundaries),
        ("Rose Salt combat twelve starts use the increased budget", Twelve),
    ];

    // Observe the native movement stream, including temporary moves that final pile snapshots miss.
    [HarmonyPatch(typeof(Hook), nameof(Hook.AfterCardChangedPiles))]
    private static class PileObserver
    {
        internal static List<CardModel>? Moved;
        private static void Prefix(CardModel card) => Moved?.Add(card);
    }

    // Inject a keyword after draw preflight, then let both native AutoPlay and its rejection path run.
    [HarmonyPatch(typeof(CardCmd), nameof(CardCmd.AutoPlay))]
    private static class LateBlock
    {
        internal static CardModel? Target;
        private static void Prefix(CardModel card)
        {
            if (card == Target)
                card.AddKeyword(CardKeyword.Unplayable);
        }
    }

    private sealed class Battle : IDisposable
    {
        private readonly HeadlessTestSetup.EncounterCombatScope _scope;
        internal Player Owner => _scope.Run.Players[0];
        internal CombatState State => _scope.Combat;
        internal RoseSaltCombatState Salt => RoseSaltCombatState.For(Owner);
        internal CardPile Draw => PileType.Draw.GetPile(Owner);
        internal CardPile Discard => PileType.Discard.GetPile(Owner);
        internal List<CardModel> Moves { get; } = [];
        internal HookPlayerChoiceContext Context => new(Owner, Owner.NetId, GameActionType.CombatPlayPhaseOnly);

        internal Battle()
        {
            var run = (RunState)HeadlessTestSetup.PlayerWithRun("ROSE_SALT_P0").RunState;
            run.Players[0].AddRelicInternal(ModelDb.Relic<RoseSalt>().ToMutable());
            _scope = new HeadlessTestSetup.EncounterCombatScope(run, ModelDb.Encounter<HolesEncounter>().ToMutable());
            foreach (var card in Draw.Cards.ToArray())
                Draw.RemoveInternal(card);
            PileObserver.Moved = Moves;
        }

        internal CardModel[] Defends(int count, PileType pile = PileType.Draw)
        {
            var cards = Enumerable.Range(0, count).Select(_ => State.CreateCard<DefendIronclad>(Owner)).ToArray();
            foreach (var card in cards)
                pile.GetPile(Owner).AddInternal(card);
            return cards;
        }

        internal Task Begin() => Hook.BeforeSideTurnStart(State, CombatSide.Player, [Owner.Creature]);
        internal Task Play(int count, CardPilePosition position = CardPilePosition.Top, bool exhaust = false) =>
            CardPileCmd.AutoPlayFromDrawPile(new ThrowingPlayerChoiceContext(), Owner, count, position, exhaust);

        public void Dispose()
        {
            PileObserver.Moved = null;
            _scope.Dispose();
        }
    }

    private static async Task PotionAtZero()
    {
        using var b = new Battle();
        await b.Begin();
        await PotionCmd.TryToProcure<MegaCrit.Sts2.Core.Models.Potions.BlockPotion>(b.Owner);
        var potion = b.Owner.Potions.OfType<MegaCrit.Sts2.Core.Models.Potions.BlockPotion>().Single();
        b.Salt.BeginTurn(0);
        bool beforeUse = false;
        potion.BeforeUse += () => beforeUse = true;
        potion.EnqueueManualUse(b.Owner.Creature);
        Check(!beforeUse && !potion.IsQueued && b.Owner.Potions.Contains(potion) && b.Owner.Creature.Block == 0,
            "A manual use request at zero must leave the bottle untouched and enqueue no action.");
        await potion.OnUseWrapper(new ThrowingPlayerChoiceContext(), b.Owner.Creature);
        Check(!b.Owner.Potions.Contains(potion) && b.Owner.Creature.Block > 0,
            "An already resolving potion must finish even at zero.");
    }

    private static async Task SixOfEight()
    {
        using var b = new Battle();
        await b.Begin();
        var cards = b.Defends(8);
        await b.Play(8);
        Check(b.Owner.Creature.Block == 30 && b.Discard.Cards.SequenceEqual(cards.Take(6)) &&
            b.Salt.StartedCards.SequenceEqual(cards.Take(6)) && b.Salt.Remaining == 0,
            "Six separate Defends must finish for 30 block and discard in order.");
        Check(b.Moves.Contains(cards[5]) && !b.Moves.Intersect(cards.Skip(6)).Any() &&
            b.Draw.Cards.SequenceEqual(cards.Skip(6)) && !PileType.Play.GetPile(b.Owner).Cards.Any() &&
            !PileType.Exhaust.GetPile(b.Owner).Cards.Any(), "Neither excess instance may leave draw even temporarily.");
    }

    private static async Task Blocked()
    {
        using var b = new Battle();
        await b.Begin();
        var wound = b.State.CreateCard<Wound>(b.Owner);
        b.Draw.AddInternal(wound);
        var next = b.Defends(1).Single();
        var rng = b.Owner.RunState.Rng;
        var selection = HeadlessTestSetup.RngPosition(rng.CombatCardSelection);
        var shuffle = HeadlessTestSetup.RngPosition(rng.Shuffle);
        await b.Play(2);
        using (HeadlessCombatInProgress.EnterEvent())
            await b.Play(1, CardPilePosition.Random);
#if !STS2_PUBLIC
        await CardPileCmd.AutoPlayFromDrawPile(new ThrowingPlayerChoiceContext(), b.Owner, 1,
            CardPilePosition.Bottom, false, card => card.AddKeyword(CardKeyword.Unplayable));
#endif
        Check(b.Salt.Remaining == 6 && b.Salt.StartedCards.Count == 0, "Failed attempts must not spend a layer.");
        b.Salt.BeginTurn(0);
        await b.Play(2, CardPilePosition.Random);
        Check(b.Draw.Cards.SequenceEqual(new CardModel[] { wound, next }) && b.Moves.Count == 0 &&
            selection == HeadlessTestSetup.RngPosition(rng.CombatCardSelection) &&
            shuffle == HeadlessTestSetup.RngPosition(rng.Shuffle), "Blocked cards must not move or advance either stream.");
    }

    // StableShuffle orders models before shuffling. Use actual instances from the fixed
    // ROSE_SALT_P0 run and choose a mixed pile whose native permutation hits the required type.
    private static CardModel[] PrepareMixedDiscard(Battle b, CardPilePosition position, bool selectWound)
    {
        var rng = b.Owner.RunState.Rng;
        b.Discard.AddInternal(b.State.CreateCard<Wound>(b.Owner));
        b.Discard.AddInternal(b.State.CreateCard<DefendIronclad>(b.Owner));
        for (int count = 2; count <= 16; count++)
        {
            var shuffled = b.Discard.Cards.ToList().StableShuffle(Copy(rng.Shuffle)).ToArray();
            var predicted = position switch
            {
                CardPilePosition.Top => shuffled[0],
                CardPilePosition.Bottom => shuffled[^1],
                _ => Copy(rng.CombatCardSelection).NextItem(shuffled)
            };
            if (selectWound ? predicted is Wound : predicted is DefendIronclad)
                return b.Discard.Cards.ToArray();
            b.Discard.AddInternal(selectWound ? (CardModel)b.State.CreateCard<Wound>(b.Owner) :
                b.State.CreateCard<DefendIronclad>(b.Owner));
        }
        throw new InvalidOperationException($"The fixed seed did not produce the required mixed discard ({position}).");
    }

    [HarmonyPatch(typeof(Hook), nameof(Hook.ModifyShuffleOrder))]
    private static class ShuffleListener
    {
        internal static CardModel? WoundToTop;
        internal static int Changes;
        private static void Prefix(List<CardModel> cards)
        {
            if (WoundToTop is not { } wound || !cards.Remove(wound))
                return;
            Changes++;
            cards.Insert(0, wound);
        }
    }

#if !STS2_PUBLIC
    private static async Task RandomModifier()
    {
        using var b = new Battle();
        await b.Begin();
        var rng = b.Owner.RunState.Rng;
        var candidates = b.Defends(8, PileType.Discard).ToList().StableShuffle(Copy(rng.Shuffle)).ToList();
        var reference = Copy(rng.CombatCardSelection);
        var expected = reference.NextItem(candidates)!;
        var expectedNext = reference.NextItem(candidates);
        var modified = new List<CardModel>();
        CardModel? sampled = null;
        await CardPileCmd.AutoPlayFromDrawPile(new ThrowingPlayerChoiceContext(), b.Owner, 1,
            CardPilePosition.Random, false, card =>
            {
                modified.Add(card);
                sampled = rng.CombatCardSelection.NextItem(candidates);
            });
        Check(expected != expectedNext && modified.SequenceEqual(new[] { expected }) && sampled == expectedNext &&
            b.Discard.Cards.SequenceEqual(new[] { expected }) && b.Draw.Cards.SequenceEqual(candidates.Where(c => c != expected)) &&
            b.Owner.Creature.Block == 5 && b.Salt.Remaining == 5 &&
            HeadlessTestSetup.RngPosition(reference) == HeadlessTestSetup.RngPosition(rng.CombatCardSelection),
            "Take one native sample before the modifier and play that same instance exactly once.");
    }

    private static async Task ModifyAtShuffle()
    {
        foreach (bool reject in new[] { true, false })
        {
            using var b = new Battle();
            await b.Begin();
            var card = b.Defends(1, PileType.Discard).Single();
            var modified = new List<CardModel>();
            await CardPileCmd.AutoPlayFromDrawPile(new ThrowingPlayerChoiceContext(), b.Owner, 1,
                CardPilePosition.Top, false, candidate =>
                {
                    modified.Add(candidate);
                    if (reject)
                        candidate.AddKeyword(CardKeyword.Unplayable);
                });
            Check(modified.SequenceEqual(new[] { card }) && b.Discard.Cards.SequenceEqual(new[] { card }) && b.Draw.Cards.Count == 0,
                "Exactly the chosen instance is modified once and ends in discard.");
            if (reject)
                Check(b.Moves.Count == 0 && b.Salt.Remaining == 6 && b.Owner.Creature.Block == 0,
                    "A vetoed candidate must never leave discard or spend a layer.");
            else
                Check(b.Moves.Contains(card) && b.Salt.Remaining == 5 && b.Owner.Creature.Block == 5,
                    "The accepted candidate must complete one native play.");
        }
    }
#endif

    private static async Task ModifiedShuffle()
    {
        using var b = new Battle();
        await b.Begin();
        var original = PrepareMixedDiscard(b, CardPilePosition.Top, selectWound: false);
        var shuffle = b.Owner.RunState.Rng.Shuffle;
        var expectedShuffle = Copy(shuffle);
        original.ToList().StableShuffle(expectedShuffle);
        ShuffleListener.WoundToTop = original.OfType<Wound>().Single();
        ShuffleListener.Changes = 0;
        try
        {
            await b.Play(1);
        }
        finally
        {
            ShuffleListener.WoundToTop = null;
        }
        Check(HeadlessTestSetup.RngPosition(shuffle) == HeadlessTestSetup.RngPosition(expectedShuffle),
            "The native shuffle advances its stream exactly once before a listener rejects the candidate.");
        Check(ShuffleListener.Changes == 1 && b.Draw.Cards.Count == 0 && b.Discard.Cards.SequenceEqual(original) &&
            b.Moves.Count == 0 && b.Salt.Remaining == 6 && b.Salt.StartedCards.Count == 0,
            "One real shuffle listener changing the top to Wound must stop movement before any card leaves discard.");
        await b.Play(1, CardPilePosition.Top);
        Check(ShuffleListener.Changes == 1 && b.Salt.PendingShuffleCheck == null,
            "The rejected shuffle must not leave a pending guard on a later command.");
    }

    private static async Task MixedDiscard()
    {
        foreach (var position in new[] { CardPilePosition.Top, CardPilePosition.Bottom, CardPilePosition.Random })
        {
            using var b = new Battle();
            await b.Begin();
            var rng = b.Owner.RunState.Rng;
            var shuffle = HeadlessTestSetup.RngPosition(rng.Shuffle);
            var selection = HeadlessTestSetup.RngPosition(rng.CombatCardSelection);
            var original = PrepareMixedDiscard(b, position, selectWound: true);
            await b.Play(1, position);
            Check(b.Draw.Cards.Count == 0 && b.Discard.Cards.SequenceEqual(original) && b.Moves.Count == 0 &&
                b.Salt.Remaining == 6 && b.Salt.StartedCards.Count == 0 && b.Salt.Shuffles == 0 &&
                HeadlessTestSetup.RngPosition(rng.Shuffle) == shuffle &&
                HeadlessTestSetup.RngPosition(rng.CombatCardSelection) == selection,
                $"Rejected {position} must preserve discard order and both random streams.");
        }
    }

    private static async Task LateRejection()
    {
        using var b = new Battle();
        b.Salt.BeginTurn(1);
        var cards = b.Defends(3);
        LateBlock.Target = cards[0];
        try
        {
            await b.Play(2, exhaust: true);
        }
        finally
        {
            LateBlock.Target = null;
        }
        Check(cards[0].Keywords.Contains(CardKeyword.Unplayable) && !cards[0].ExhaustOnNextPlay &&
            b.Draw.Cards.SequenceEqual(cards) && b.Moves.Count == 0 && b.Owner.Creature.Block == 0 &&
            b.Salt.Remaining == 1 && !b.Salt.ForcedEndRequested && b.Salt.StartedCards.Count == 0 &&
            b.Salt.PendingDrawPileAutoPlayCard == null, "A native rejection must leave the attempted instance in place and uncharged.");
    }

    private static async Task ForcedEnd()
    {
        using var b = new Battle();
        b.Salt.BeginTurn(2);
        b.Defends(3);
        await b.Play(1);
        Check(!b.Salt.ForcedEndRequested, "One remaining layer cannot request an end.");
        await b.Play(1);
        Check(b.Owner.Creature.Block == 10 && b.Discard.Cards.Count == 2 && b.Salt.ForcedEndRequested &&
            b.Salt.TryConsumeForcedEndRequest(combatWon: false) && !b.Salt.TryConsumeForcedEndRequest(combatWon: false),
            "The last resolved play leaves exactly one consumable request.");
        b.Salt.BeginTurn(1);
        await b.Play(1);
        Check(b.Salt.ForcedEndRequested && !b.Salt.TryConsumeForcedEndRequest(combatWon: true) &&
            !b.Salt.ForcedEndRequested && !b.Salt.TryConsumeForcedEndRequest(combatWon: false),
            "Victory clears the request without allowing a later end.");
    }

    private static async Task LastHavoc()
    {
        using var b = new Battle();
        b.Salt.BeginTurn(1);
        var havoc = b.State.CreateCard<Havoc>(b.Owner);
        b.Draw.AddInternal(havoc);
        var next = b.Defends(1).Single();
        await b.Play(2);
        Check(b.Discard.Cards.Single() == havoc && b.Salt.Remaining == 0 && b.Salt.ForcedEndRequested && b.Draw.Cards.Single() == next &&
            !b.Moves.Contains(next) && b.Owner.Creature.Block == 0 && !PileType.Exhaust.GetPile(b.Owner).Cards.Any(),
            "Havoc must finish while its nested forced-exhaust request leaves the next Defend untouched.");
    }

    private static async Task NestedDraw()
    {
        using var b = new Battle();
        b.Salt.BeginTurn(2);
        var shrug = b.State.CreateCard<ShrugItOff>(b.Owner);
        b.Draw.AddInternal(shrug);
        var cards = b.Defends(3);
        await b.Play(3);
        Check(PileType.Hand.GetPile(b.Owner).Cards.Single() == cards[0] && b.Draw.Cards.Single() == cards[2] &&
            b.Discard.Cards.SequenceEqual(new CardModel[] { shrug, cards[1] }) && b.Owner.Creature.Block == 13,
            "Shrug It Off draws the original second card before the next top is selected.");
    }

    private static Rng Copy(Rng source)
    {
#if STS2_PUBLIC
        return new Rng(source.Seed, source.Counter);
#else
        return new Rng(source.ToSerializable());
#endif
    }

    private static async Task RandomSelection()
    {
        using var b = new Battle();
        b.Salt.BeginTurn(2);
        var expected = b.Defends(5).ToList();
        var rng = b.Owner.RunState.Rng.CombatCardSelection;
        var reference = Copy(rng);
        var first = reference.NextItem(expected)!;
        expected.Remove(first);
        var second = reference.NextItem(expected)!;
        expected.Remove(second);
        await b.Play(5, CardPilePosition.Random, true);
        Check(PileType.Exhaust.GetPile(b.Owner).Cards.SequenceEqual(new[] { first, second }) &&
            b.Draw.Cards.SequenceEqual(expected) && b.Salt.RandomSamples == 2 &&
            HeadlessTestSetup.RngPosition(reference) == HeadlessTestSetup.RngPosition(rng),
            "Two shrinking-pile samples must match native selection, exhaust order and the next RNG position.");
    }

    private static async Task ShortPile()
    {
        using var b = new Battle();
        b.Salt.BeginTurn(2);
        var first = b.Defends(1).Single();
        var rng = b.Owner.RunState.Rng.Shuffle;
        var reference = Copy(rng);
        var expected = b.Defends(3, PileType.Discard).Append(first).ToList().StableShuffle(reference).ToArray();
        await b.Play(4);
        Check(b.Salt.StartedCards.SequenceEqual(new[] { first, expected[0] }) && b.Discard.Cards.Single() == expected[0] &&
            b.Draw.Cards.SequenceEqual(expected.Skip(1)) && b.Salt.Shuffles == 1 &&
            HeadlessTestSetup.RngPosition(reference) == HeadlessTestSetup.RngPosition(rng),
            "The first resolved Defend joins the three discards in exactly one native shuffle.");
    }

    private static async Task SelectionBoundary()
    {
        using var b = new Battle();
        var hand = PileType.Hand.GetPile(b.Owner);
        var opening = b.Defends(1, PileType.Hand).Single();
        var cards = b.Defends(8);
        await b.Begin();
        using (HeadlessNativeApi.UseSelector(b.Owner.RunState, new NativeEventTests.Select(cards[1], cards[2], cards[0])))
            await Hook.AfterAutoPrePlayPhaseEntered(b.Context, b.State, b.Owner);
        Check(hand.Cards.SequenceEqual(new[] { opening, cards[1], cards[2], cards[0] }) &&
            b.Draw.Cards.SequenceEqual(cards.Skip(3)) && b.Salt.SelectedCards.SetEquals(cards.Take(3)) &&
            b.Salt.LockedCards.SetEquals(new[] { opening }) && b.Salt.Remaining == 6 && b.Salt.SelectionConfirmed,
            "The native turn callback must lock the opening hand and move the three chosen instances in order.");
        await b.Begin();
        Check(!b.Salt.SelectionConfirmed && b.Salt.SelectedCards.Count == 0 && b.Salt.LockedCards.Count == 0,
            "A consecutive player turn starts without the previous turn's permissions.");
        using (HeadlessNativeApi.UseSelector(b.Owner.RunState, new NativeEventTests.Select(cards[4])))
            await Hook.AfterAutoPrePlayPhaseEntered(b.Context, b.State, b.Owner);
        Check(b.Salt.SelectedCards.SetEquals(new[] { cards[4] }) && b.Salt.LockedCards.Count == 4 &&
            cards.Take(3).All(b.Salt.LockedCards.Contains),
            "The next selection relocks all previously chosen hand cards.");
        await RelicCmd.Remove(b.Owner.Relics.OfType<RoseSalt>().Single());
        Check(!b.Salt.Active && !b.Salt.SelectionConfirmed && b.Salt.SelectedCards.Count == 0 &&
            b.Salt.LockedCards.Count == 0 && hand.Cards.Count == 5,
            "Losing the relic clears only its permissions and leaves the hand intact.");
    }

    private static async Task AutoPhase()
    {
        using var b = new Battle();
        var cards = b.Defends(3);
        var discard = b.Defends(2, PileType.Discard);
        await PowerCmd.Apply<MayhemPower>(new ThrowingPlayerChoiceContext(), b.Owner.Creature, 1, b.Owner.Creature, null);
        await b.Begin();
        var rng = b.Owner.RunState.Rng.Shuffle;
        var reference = Copy(rng);
        var expected = discard.Append(cards[0]).Concat(cards.Skip(1)).ToList().StableShuffle(reference).ToArray();
        using (HeadlessNativeApi.UseSelector(b.Owner.RunState, new NativeEventTests.Select()))
            await Hook.AfterAutoPrePlayPhaseEntered(b.Context, b.State, b.Owner);
        Check(b.Salt.SelectionConfirmed && b.Salt.SelectedCards.Count == 0,
            "An empty choice after the refill must complete without moving a candidate.");
        Check(b.Owner.Creature.Block == 5 && b.Salt.Remaining == 5 && b.Salt.StartedCards.Single() == cards[0] &&
            b.Draw.Cards.SequenceEqual(expected) && b.Discard.Cards.Count == 0 && b.Salt.Shuffles == 1 &&
            HeadlessTestSetup.RngPosition(reference) == HeadlessTestSetup.RngPosition(rng),
            "Mayhem resolves before the one active refill, which includes the played card.");
        await Hook.AfterAutoPostPlayPhaseEntered(b.Context, b.State, b.Owner);
        Check(b.Salt.Remaining == 5, "End-of-turn automatic play cannot grant a fresh budget.");
    }

    private static async Task Boundaries()
    {
        using var b = new Battle();
        await b.Begin();
        b.Defends(5);
        async Task SpendLastLayer()
        {
            b.Salt.BeginTurn(1);
            await b.Play(1);
            Check(b.Salt.ForcedEndRequested, "The boundary must start with a pending request.");
        }
        await SpendLastLayer();
        await Hook.BeforeSideTurnStart(b.State, CombatSide.Enemy, b.State.HittableEnemies.ToArray());
        Check(!b.Salt.Active && !b.Salt.ForcedEndRequested && b.Salt.StartedCards.Count == 0 && b.Salt.Remaining == 0, "Enemy turn clears the holder.");
        await b.Begin();
        await SpendLastLayer();
        await b.Begin();
        Check(!b.Salt.ForcedEndRequested && b.Salt.Remaining == 6 && b.Salt.StartedCards.Count == 0, "Consecutive player turns reset instead of accumulating.");
        await SpendLastLayer();
        await RelicCmd.Remove(b.Owner.Relics.OfType<RoseSalt>().Single());
        Check(!b.Salt.Active && !b.Salt.ForcedEndRequested && b.Salt.Remaining == 0 && b.Salt.StartedCards.Count == 0, "Removal clears identity and budget immediately.");
        await b.Play(1);
        Check(b.Owner.Creature.Block == 20 && b.Salt.StartedCards.Count == 0, "The former holder returns to native autoplay.");
        b.Owner.AddRelicInternal(ModelDb.Relic<RoseSalt>().ToMutable());
        await b.Begin();
        await SpendLastLayer();
        await Hook.AfterCombatEnd(b.Owner.RunState, b.State,
            new CombatRoom(ModelDb.Encounter<HolesEncounter>().ToMutable(), (RunState)b.Owner.RunState));
        Check(!b.Salt.Active && !b.Salt.ForcedEndRequested && b.Salt.Remaining == 0, "Combat end drops the pending request.");
    }

    private static async Task Twelve()
    {
        using var b = new Battle();
        b.Salt.BeginTurn(12);
        var cards = b.Defends(13);
        await b.Play(13);
        Check(b.Owner.Creature.Block == 60 && b.Draw.Cards.Single() == cards[12] && b.Salt.Remaining == 0,
            "An external budget increase permits twelve actual plays.");
    }
}
