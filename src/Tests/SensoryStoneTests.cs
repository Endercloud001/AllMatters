using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.TestSupport;
using MegaCrit.Sts2.Core.Unlocks;
using AllMatters.Events;

internal static class SensoryStoneTests
{
    public static readonly (string Name, Func<Task> Test)[] Cases =
    [
        ("Sensory Stone admits only Act 1 and every player above 10 HP", Admission),
        ("Sensory Stone two players choose different memories without sharing rewards or pages", IndependentChoices),
        ("Sensory Stone memory adds one legal Colorless reward and locks an empty pool", Memory),
        ("Sensory Stone memory passes the reward through the native deck-add upgrade hook", MemoryHook),
        ("Sensory Stone cross-class memory transforms exactly two legal instances and allows repeated templates", Recall),
        ("Sensory Stone target-version native pools include Fool only where the version has it", VersionPools),
        ("Sensory Stone madness option adds the mod Madness and native Writhe", MadnessReward),
        ("Sensory Stone Madness prioritizes positive energy cost over temporary zero at 0 energy", PositivePriority),
        ("Sensory Stone Madness falls back to temporary zero only and ignores natural zero, X and unplayable", TemporaryZeroFallback),
        ("Sensory Stone Madness keeps a dual-resource card's star cost and restores next combat energy", StarAndNextCombat),
        ("Sensory Stone Madness does nothing when the hand has only a this-combat zero card", AlreadyFree),
        ("Sensory Stone bilingual pages, five memories, Madness and Writhe artwork load from the PCK", Presentation),
    ];

    private static EventModel Canonical => ModelDb.AllEvents.Single(model => model.Id.Entry == "ALL_MATTERS_EVENT_SENSORY_STONE");

    private static async Task Admission()
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        var first = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
        var second = Player.CreateForNewRun<Silent>(UnlockState.all, 2);
        var run = RunState.CreateForTest([first, second], acts: [], seed: "SENSORY_STONE");
        foreach (int act in new[] { 0, 1, 2 })
        {
            run.CurrentActIndex = act;
            Check(Canonical.IsAllowed(run) == (act == 0), "Only Act 1 is eligible.");
        }
        run.CurrentActIndex = 0;
        first.Creature.SetCurrentHpInternal(11);
        second.Creature.SetCurrentHpInternal(11);
        Check(Canonical.IsAllowed(run), "Both players at 11 HP satisfy the shared condition.");
        second.Creature.SetCurrentHpInternal(10);
        Check(!Canonical.IsAllowed(run), "A teammate at exactly 10 HP blocks admission.");
        first.Creature.SetCurrentHpInternal(10);
        second.Creature.SetCurrentHpInternal(11);
        Check(!Canonical.IsAllowed(run), "The owner at exactly 10 HP blocks admission too.");
        Check(!Canonical.IsShared, "Each player makes an independent choice.");
    }

    private static async Task IndependentChoices()
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        var first = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
        var second = Player.CreateForNewRun<Silent>(UnlockState.all, 2);
        RunState.CreateForTest([first, second], acts: [], seed: "SENSORY_INDEPENDENT");
        int firstBefore = first.Deck.Cards.Count;
        int secondBefore = second.Deck.Cards.Count;
        var firstModel = await Begin(first);
        var secondModel = await Begin(second);
        var firstPool = SensoryStone.ColorlessRewards(first).Select(card => card.Id).ToHashSet();
        await firstModel.CurrentOptions.Single(option => option.TextKey.EndsWith(".MEMORY")).Chosen();
        await secondModel.CurrentOptions.Single(option => option.TextKey.EndsWith(".MADNESS")).Chosen();
        Check(firstModel.IsFinished && secondModel.IsFinished, "Both personal events finish independently.");
        Check(first.Deck.Cards.Count == firstBefore + 1 && firstPool.Contains(first.Deck.Cards.Last().Id),
            "The first player receives one Colorless reward.");
        Check(second.Deck.Cards.Count == secondBefore + 2
            && second.Deck.Cards.Any(card => card.Id.Entry == "ALL_MATTERS_MADNESS")
            && second.Deck.Cards.Any(card => card.Id == ModelDb.Card<Writhe>().Id),
            "The second player receives Madness and Writhe.");
        Check(first.Deck.Cards.All(card => card.Id.Entry != "ALL_MATTERS_MADNESS"),
            "The first player does not receive the second player's reward.");
        Check(MemoryTexts(first.Character).Contains(firstModel.Description!.GetFormattedText()),
            "The first page belongs to the first player's eligible memories.");
        Check(MemoryTexts(second.Character).Contains(secondModel.Description!.GetFormattedText()),
            "The second page belongs to the second player's eligible memories.");
    }

    private static async Task Memory()
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        foreach (bool multiplayer in new[] { false, true })
        {
            var player = Player.CreateForNewRun<Ironclad>(UnlockState.none, 1);
            var other = Player.CreateForNewRun<Silent>(UnlockState.all, 2);
            RunState.CreateForTest(multiplayer ? [player, other] : [player], acts: [], seed: "SENSORY_MEMORY");
            var model = await Begin(player);
            var pool = SensoryStone.ColorlessRewards(player);
            Check(pool.Count > 0, "The regular Colorless reward pool must not be empty in this fixture.");
            Check(pool.All(card => card.Rarity is CardRarity.Common or CardRarity.Uncommon or CardRarity.Rare),
                "Only regular Colorless rewards are offered.");
            Check(pool.All(card => ModelDb.CardPool<ColorlessCardPool>().GetUnlockedCards(player.UnlockState, player.RunState.CardMultiplayerConstraint)
                .Any(legal => legal.Id == card.Id)), "Unlocks and multiplayer constraints apply.");
#if STS2_PUBLIC
            var reference = new Rng(player.PlayerRng.Rewards.Seed, player.PlayerRng.Rewards.Counter);
#else
            var reference = new Rng(player.PlayerRng.Rewards.ToSerializable());
#endif
            var expected = pool[reference.NextInt(pool.Count)];
            int before = player.Deck.Cards.Count;
            var option = model.CurrentOptions.Single(candidate => candidate.TextKey.EndsWith(".MEMORY"));
            Check(!option.IsLocked, "A non-empty pool unlocks remembering.");
            await option.Chosen();
            var added = player.Deck.Cards.Last();
            Check(model.IsFinished && player.Deck.Cards.Count == before + 1, "Remember adds exactly one card and finishes.");
            Check(added.Id == expected.Id && !added.IsUpgraded && added.Owner == player,
                "The sampled template is created in its base form for the owner.");
            Check(added.Pool == ModelDb.CardPool<ColorlessCardPool>(), "The reward keeps its Colorless pool.");
            Check(MemoryTexts(player.Character).Contains(model.Description!.GetFormattedText()),
                "The result page is one eligible character memory.");
            await option.Chosen();
            Check(player.Deck.Cards.Count == before + 1, "A stale second choice cannot add another reward.");
        }

        try
        {
            SensoryPoolPreparation.Allowed = new HashSet<ModelId>();
            var player = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
            RunState.CreateForTest([player], acts: [], seed: "SENSORY_MEMORY_EMPTY");
            var model = await Begin(player);
            int before = player.Deck.Cards.Count;
            var locked = model.CurrentOptions.Single(candidate => candidate.TextKey.EndsWith(".MEMORY_LOCKED"));
            Check(locked.IsLocked, "An empty Colorless reward pool locks remembering.");
            await locked.Chosen();
            Check(player.Deck.Cards.Count == before, "A locked memory adds nothing.");
        }
        finally { SensoryPoolPreparation.Allowed = null; }
    }

    private static async Task MemoryHook()
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        var player = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
        RunState.CreateForTest([player], acts: [], seed: "SENSORY_MEMORY_HOOK");
        await RelicCmd.Obtain<MoltenEgg>(player);
        var attack = ModelDb.CardPool<ColorlessCardPool>()
            .GetUnlockedCards(player.UnlockState, player.RunState.CardMultiplayerConstraint)
            .First(card => card.Type == CardType.Attack && card.IsUpgradable
                && card.Rarity is CardRarity.Common or CardRarity.Uncommon or CardRarity.Rare);
        try
        {
            SensoryPoolPreparation.Allowed = new HashSet<ModelId> { attack.Id };
            var model = await Begin(player);
            int before = player.Deck.Cards.Count;
            await model.CurrentOptions.Single(option => option.TextKey.EndsWith(".MEMORY")).Chosen();
            var added = player.Deck.Cards.Last();
            Check(player.Deck.Cards.Count == before + 1 && added.Id == attack.Id && added.IsUpgraded,
                "The native Molten Egg deck-add hook must upgrade the sampled attack.");
            Check(!ModelDb.GetById<CardModel>(attack.Id).IsUpgraded, "The canonical template stays ordinary.");
        }
        finally { SensoryPoolPreparation.Allowed = null; }
    }

    private static async Task Recall()
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        var player = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
        var other = Player.CreateForNewRun<Silent>(UnlockState.all, 2);
        var run = RunState.CreateForTest([player, other], acts: [], seed: "SENSORY_RECALL");
        var eternal = run.CreateCard(ModelDb.Card<Greed>(), player);
        player.Deck.AddInternal(eternal);
        var model = await Begin(player);
        var targets = player.Deck.Cards.Where(card => card != eternal).Take(2).ToArray();
        var keep = player.Deck.Cards.Except(targets).ToArray();
        Check(targets.Length == 2 && targets.All(card => card.IsTransformable), "Prepare two transformable deck cards.");
        int before = player.Deck.Cards.Count;
        var option = model.CurrentOptions.Single(candidate => candidate.TextKey.EndsWith(".MEMORY_OTHER"));
        Check(!option.IsLocked, "Two legal sources and a non-empty cross-class pool unlock recall.");
        using (HeadlessNativeApi.UseSelector(player.RunState, new SelectTwo(targets, eternal))) await option.Chosen();
        Check(model.IsFinished && player.Deck.Cards.Count == before, "Recall transforms two existing cards without changing the deck size.");
        Check(targets.All(card => !player.Deck.Cards.Contains(card)), "Both selected instances leave the deck.");
        var results = player.Deck.Cards.Except(keep).ToArray();
        Check(results.Length == 2 && results.All(card => card.Owner == player && !card.IsUpgraded),
            "The two replacement instances belong to the owner and use the base form.");
        Check(results.All(card => card.Rarity is CardRarity.Common or CardRarity.Uncommon or CardRarity.Rare
            && card.Pool != player.Character.CardPool
            && ModelDb.AllCharacters.Any(character => character.Id != player.Character.Id && character.CardPool == card.Pool)),
            "Results come only from other native characters' regular reward pools.");
        Check(results.All(card => SensoryStone.CrossClassRewards(player).Any(legal => legal.Id == card.Id)),
            "Every result belongs to the merged cross-class reward template pool.");
        Check(MemoryTexts(player.Character).Contains(model.Description!.GetFormattedText()),
            "Recall ends on one eligible memory page.");
        await option.Chosen();
        Check(player.Deck.Cards.Count == before, "A stale second choice cannot transform again.");

        // One legal template still permits two independent draws of that model.
        var silentCommon = ModelDb.Character<Silent>().CardPool.GetUnlockedCards(player.UnlockState, player.RunState.CardMultiplayerConstraint)
            .First(card => card.Rarity is CardRarity.Common or CardRarity.Uncommon or CardRarity.Rare);
        try
        {
            SensoryPoolPreparation.Allowed = new HashSet<ModelId> { silentCommon.Id };
            var single = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
            RunState.CreateForTest([single], acts: [], seed: "SENSORY_RECALL_SINGLE");
            var singleModel = await Begin(single);
            var singleTargets = single.Deck.Cards.Take(2).ToArray();
            var singleKeep = single.Deck.Cards.Except(singleTargets).ToArray();
            var singleOption = singleModel.CurrentOptions.Single(candidate => candidate.TextKey.EndsWith(".MEMORY_OTHER"));
            Check(!singleOption.IsLocked, "One legal template is still a non-empty product pool.");
            using (HeadlessNativeApi.UseSelector(single.RunState, new SelectTwo(singleTargets))) await singleOption.Chosen();
            var duplicates = single.Deck.Cards.Except(singleKeep).ToArray();
            Check(duplicates.Length == 2 && duplicates.All(card => card.Id == silentCommon.Id && !ReferenceEquals(duplicates[0], duplicates[1])),
                "Two independent draws may create two separate instances of the same model.");
        }
        finally { SensoryPoolPreparation.Allowed = null; }

        // Fewer than two legal sources locks recall.
        foreach (var card in player.Deck.Cards.ToArray()) player.Deck.RemoveInternal(card);
        player.Deck.AddInternal(run.CreateCard(ModelDb.Card<StrikeIronclad>(), player));
        player.Deck.AddInternal(run.CreateCard(ModelDb.Card<Greed>(), player));
        var lockedModel = await Begin(player);
        Check(lockedModel.CurrentOptions.Single(candidate => candidate.TextKey.EndsWith(".MEMORY_OTHER_LOCKED")).IsLocked,
            "Eternal-only or single-source decks lock recall.");

        // An empty cross-class product pool locks recall even with two legal sources.
        player.Deck.AddInternal(run.CreateCard(ModelDb.Card<StrikeIronclad>(), player));
        try
        {
            SensoryPoolPreparation.Allowed = new HashSet<ModelId>();
            var emptyModel = await Begin(player);
            Check(emptyModel.CurrentOptions.Single(candidate => candidate.TextKey.EndsWith(".MEMORY_OTHER_LOCKED")).IsLocked,
                "An empty cross-class product pool locks recall.");
        }
        finally { SensoryPoolPreparation.Allowed = null; }
    }

    private static Task VersionPools()
    {
        var ironclad = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
        RunState.CreateForTest([ironclad], acts: [], seed: "SENSORY_POOLS");
        var rewards = SensoryStone.CrossClassRewards(ironclad);
        Check(rewards.Count > 0 && rewards.All(card => card.Rarity is CardRarity.Common or CardRarity.Uncommon or CardRarity.Rare),
            "Cross-class rewards are regular character cards.");
        Check(rewards.All(card => card.Pool != ModelDb.CardPool<ColorlessCardPool>() && card.Pool != ironclad.Character.CardPool),
            "Colorless and the current character pool are excluded.");
        Check(rewards.All(card => ModelDb.AllCharacters.Any(character => character.CardPool == card.Pool)),
            "All character candidates come from the target version's native character list.");
        Check(!SensoryStone.EligibleMemories(ironclad.Character).Contains("MEMORY_IRONCLAD"),
            "The owner's own memory is excluded.");
        Check(SensoryStone.EligibleMemories(ModelDb.Character<Regent>()).SequenceEqual(
            new[] { "MEMORY_IRONCLAD", "MEMORY_SILENT", "MEMORY_NECROBINDER", "MEMORY_DEFECT", "MEMORY_FOOL" }),
            "Regent has no own page, so all five memories remain, including the Fool.");
#if STS2_PUBLIC
        Check(ModelDb.AllCharacters.Count() == 5, "Public has five native characters.");
        Check(rewards.All(card => card.Pool != ModelDb.CardPool<ColorlessCardPool>()), "Public cross-class pools never include Colorless.");
        Check(SensoryStone.EligibleMemories(ironclad.Character).Contains("MEMORY_FOOL"),
            "Public still keeps the Fool memory for other characters.");
#else
        Check(ModelDb.AllCharacters.Count() == 6, "Beta has six native characters.");
        var fool = ModelDb.Character<Fool>();
        Check(rewards.Any(card => card.Pool == fool.CardPool), "Beta Ironclad may receive Fool cards.");
        var foolPlayer = Player.CreateForNewRun<Fool>(UnlockState.all, 1);
        RunState.CreateForTest([foolPlayer], acts: [], seed: "SENSORY_POOLS_FOOL");
        Check(SensoryStone.CrossClassRewards(foolPlayer).All(card => card.Pool != fool.CardPool),
            "Beta Fool excludes its own card pool.");
        Check(!SensoryStone.EligibleMemories(foolPlayer.Character).Contains("MEMORY_FOOL"),
            "Beta Fool excludes its own memory page.");
#endif
        return Task.CompletedTask;
    }

    private static async Task MadnessReward()
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        var player = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
        var other = Player.CreateForNewRun<Silent>(UnlockState.all, 2);
        RunState.CreateForTest([player, other], acts: [], seed: "SENSORY_MADNESS");
        var model = await Begin(player);
        int before = player.Deck.Cards.Count;
        int otherBefore = other.Deck.Cards.Count;
        var option = model.CurrentOptions.Single(candidate => candidate.TextKey.EndsWith(".MADNESS"));
        Check(!option.IsLocked, "The Madness memory is always available.");
        var hoverCards = option.HoverTips.OfType<CardHoverTip>().Select(tip => tip.Card.Id).ToArray();
        Check(hoverCards.Contains(ModelDb.Card<AllMatters.Cards.Madness>().Id),
            "The option previews the mod Madness card.");
        Check(hoverCards.Contains(ModelDb.Card<Writhe>().Id),
            "The option previews the native Writhe.");
        await option.Chosen();
        Check(model.IsFinished && player.Deck.Cards.Count == before + 2, "The third memory adds exactly two cards.");
        var madness = player.Deck.Cards.Single(card => card.Id.Entry == "ALL_MATTERS_MADNESS");
        var writhe = player.Deck.Cards.Single(card => card.Id == ModelDb.Card<Writhe>().Id);
        Check(madness is AllMatters.Cards.Madness && madness.Owner == player && !madness.IsUpgraded,
            "The Madness instance belongs to the owner and is ordinary.");
        Check(madness.Type == CardType.Skill && madness.Rarity == CardRarity.Event && madness.EnergyCost.Canonical == 1,
            "Madness is a one-energy event skill.");
        Check(madness.Keywords.Contains(CardKeyword.Exhaust) && madness.VisualCardPool == ModelDb.CardPool<ColorlessCardPool>(),
            "Madness exhausts and displays as Colorless.");
        Check(writhe is Writhe && writhe.Keywords.Contains(CardKeyword.Unplayable), "The curse remains the native Writhe.");
        Check(other.Deck.Cards.Count == otherBefore, "The teammate's deck is untouched.");
        await option.Chosen();
        Check(player.Deck.Cards.Count == before + 2, "A stale second choice cannot add another pair.");
    }

    private static async Task PositivePriority()
    {
        var (player, combat) = Combat("SENSORY_MADNESS_POSITIVE");
        var positive = combat.CreateCard<Bludgeon>(player);
        var temporary = combat.CreateCard<DefendIronclad>(player);
        temporary.EnergyCost.SetThisTurnOrUntilPlayed(0);
        var natural = combat.CreateCard<AllMatters.Cards.Jax>(player);
        player.PlayerCombatState!.Hand.AddInternal(positive);
        player.PlayerCombatState.Hand.AddInternal(temporary);
        player.PlayerCombatState.Hand.AddInternal(natural);
        player.PlayerCombatState.Energy = 0;
        Check(positive.EnergyCost.Canonical == 3 && temporary.EnergyCost.Canonical == 1,
            "Prepare a 3-cost attack and a 1-cost temporary zero.");
        await PlayMadness(player, combat);
        Check(positive.EnergyCost.GetWithModifiers(CostModifiers.All) == 0,
            "At zero energy the positive 3-cost card is still selected.");
        Check(positive.EnergyCost.Canonical == 3, "Only the combat instance cost changes.");
        temporary.EndOfTurnCleanup();
        Check(temporary.EnergyCost.GetWithModifiers(CostModifiers.All) == temporary.EnergyCost.Canonical,
            "The temporary zero card was not changed for this combat.");
        Check(positive.EnergyCost.GetWithModifiers(CostModifiers.All) == 0,
            "The selected positive card remains free after turn cleanup.");

        var next = new CombatState(runState: player.RunState);
        next.AddPlayer(player);
        player.ResetCombatState();
        var nextBludgeon = next.CreateCard<Bludgeon>(player);
        Check(nextBludgeon.EnergyCost.GetWithModifiers(CostModifiers.All) == 3,
            "The next combat restores the original energy cost.");
    }

    private static async Task TemporaryZeroFallback()
    {
        var (player, combat) = Combat("SENSORY_MADNESS_FALLBACK");
        var temporary = combat.CreateCard<DefendIronclad>(player);
        temporary.EnergyCost.SetThisTurnOrUntilPlayed(0);
        var natural = combat.CreateCard<AllMatters.Cards.Jax>(player);
        var xCost = combat.CreateCard<Whirlwind>(player);
        var unplayable = combat.CreateCard<Writhe>(player);
        foreach (var card in new CardModel[] { temporary, natural, xCost, unplayable })
            player.PlayerCombatState!.Hand.AddInternal(card);
        player.PlayerCombatState.Energy = 0;
        Check(xCost.EnergyCost.CostsX && unplayable.Keywords.Contains(CardKeyword.Unplayable),
            "The fixture includes X-cost and unplayable cards.");
        await PlayMadness(player, combat);
        temporary.EndOfTurnCleanup();
        Check(temporary.EnergyCost.GetWithModifiers(CostModifiers.All) == 0,
            "The temporary zero card becomes zero for the rest of this combat.");
        Check(natural.EnergyCost.Canonical == 0 && natural.EnergyCost.GetWithModifiers(CostModifiers.All) == 0,
            "Natural zero-cost cards stay natural.");
        Check(xCost.EnergyCost.CostsX, "X-cost cards remain X-cost.");
        Check(unplayable.Keywords.Contains(CardKeyword.Unplayable), "Unplayable cards remain untouched.");
    }

    private static async Task StarAndNextCombat()
    {
        var (player, combat) = Combat("SENSORY_MADNESS_STARS");
        var dual = ModelDb.AllCards.FirstOrDefault(card => card.CanonicalStarCost > 0
            && card.EnergyCost.Canonical > 0 && card.Type != CardType.Quest
            && !card.Keywords.Contains(CardKeyword.Unplayable));
        Check(dual != null, "A native dual-resource card must exist for this regression.");
        var card = combat.CreateCard(dual!, player);
        var temporary = combat.CreateCard<DefendIronclad>(player);
        temporary.EnergyCost.SetThisTurnOrUntilPlayed(0);
        player.PlayerCombatState!.Hand.AddInternal(card);
        player.PlayerCombatState.Hand.AddInternal(temporary);
        player.PlayerCombatState.Energy = 0;
        int starsBefore = card.GetStarCostWithModifiers();
        Check(starsBefore > 0, "The dual-resource card starts with a real star cost.");
        await PlayMadness(player, combat);
        Check(card.EnergyCost.GetWithModifiers(CostModifiers.All) == 0, "The energy cost is removed despite star shortage.");
        Check(card.GetStarCostWithModifiers() == starsBefore, "The star cost keeps its original value.");
        card.EndOfTurnCleanup();
        Check(card.EnergyCost.GetWithModifiers(CostModifiers.All) == 0, "The energy reduction lasts for this combat.");
        temporary.EndOfTurnCleanup();
        Check(temporary.EnergyCost.GetWithModifiers(CostModifiers.All) == temporary.EnergyCost.Canonical,
            "Star shortage still prioritizes the positive-energy card over a temporary zero.");

        var next = new CombatState(runState: player.RunState);
        next.AddPlayer(player);
        player.ResetCombatState();
        var nextCard = next.CreateCard(dual!, player);
        Check(nextCard.EnergyCost.GetWithModifiers(CostModifiers.All) == dual!.EnergyCost.Canonical,
            "The next combat restores the card's original energy cost.");
    }

    private static async Task AlreadyFree()
    {
        var (player, combat) = Combat("SENSORY_MADNESS_ALREADY_FREE");
        var card = combat.CreateCard<DefendIronclad>(player);
        card.SetToFreeThisCombat();
        player.PlayerCombatState!.Hand.AddInternal(card);
        player.PlayerCombatState.Energy = 0;
        await PlayMadness(player, combat);
        card.EndOfTurnCleanup();
        Check(card.EnergyCost.GetWithModifiers(CostModifiers.All) == 0
            && card.EnergyCost.Canonical == 1, "An already this-combat zero card is not a new effect.");
    }

    private static async Task Presentation()
    {
        Check(Canonical.CreateInitialPortrait().GetWidth() > 0, "The event portrait must load from the exported PCK.");
        var madness = ModelDb.Card<AllMatters.Cards.Madness>();
        Check(madness.Portrait.GetWidth() > 0, "The Madness portrait must load through its model path.");
        Check(Godot.ResourceLoader.Load<Godot.Texture2D>("res://AllMatters/images/events/sensory_stone.png").GetWidth() > 0,
            "The formal event portrait path must load as a Texture2D.");
        try
        {
            foreach (string language in new[] { "eng", "zhs" })
            {
                LocManager.Instance.SetLanguage(language);
                var player = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
                RunState.CreateForTest([player], acts: [], seed: "SENSORY_TEXT");
                var model = await Begin(player);
                Check(model.Title.GetFormattedText() == (language == "zhs" ? "感知石" : "Sensory Stone"),
                    "The event title must follow the language.");
                string initial = model.Description!.GetFormattedText();
                Check(initial.Contains(language == "zhs" ? "[blue]发光超立方体[/blue]" : "[blue]glowing hypercube[/blue]"),
                    "The hypercube highlight must load.");
                Check(initial.Contains(language == "zhs" ? "[orange]遥远的回忆[/orange]" : "[orange]distant memory[/orange]"),
                    "The distant memory highlight must load.");
                Check(model.CurrentOptions.Count == 3, "All three memories must be visible.");
                Check(model.CurrentOptions[0].TextKey.EndsWith(".MEMORY")
                    && model.CurrentOptions[1].TextKey.EndsWith(".MEMORY_OTHER")
                    && model.CurrentOptions[2].TextKey.EndsWith(".MADNESS"),
                    "The options must be Remember, Remember? and Remember...... in order.");
                string madnessText = model.CurrentOptions[2].Description.GetFormattedText();
                Check(madnessText.Contains(language == "zhs" ? "[gold]疯狂[/gold]" : "[gold]Madness[/gold]")
                    && madnessText.Contains(language == "zhs" ? "[red]苦恼[/red]" : "[red]Writhe[/red]"),
                    "The Madness option must color Madness gold and Writhe red.");
                Check(model.CurrentOptions[2].HoverTips.OfType<CardHoverTip>().Any(tip => tip.Card.Id == madness.Id),
                    "The Madness hover must load.");
                Check(model.CurrentOptions[2].HoverTips.OfType<CardHoverTip>().Any(tip => tip.Card.Id == ModelDb.Card<Writhe>().Id),
                    "The Writhe hover must load.");
                Check(!new LocString("events", Canonical.Id.Entry + ".pages.MEMORY_OTHER.selectionScreenPrompt")
                    .GetFormattedText().Contains("selectionScreenPrompt"), "The transformation prompt must be translated.");
                var defectText = new LocString("events", Canonical.Id.Entry + ".pages.MEMORY_DEFECT.description").GetFormattedText();
                Check(defectText.Contains("[目标]"), "The Defect memory keeps both literal target markers.");
                Check(defectText.Split("[目标]").Length == 3, "The Defect memory has exactly two target markers.");
                foreach (string page in SensoryStone.EligibleMemories(player.Character))
                    Check(!new LocString("events", Canonical.Id.Entry + ".pages." + page + ".description")
                        .GetFormattedText().Contains(page), "Every memory page must be translated.");

                var ordinary = ModelDb.Card<AllMatters.Cards.Madness>().ToMutable();
                string rawText = new LocString("cards", "ALL_MATTERS_MADNESS.description").GetFormattedText();
                string keyword = language == "zhs" ? "消耗" : "Exhaust";
                Check(!rawText.Contains(keyword),
                    "The description must not repeat the native Exhaust keyword.");
                string ordinaryText = ordinary.GetDescriptionForPile(PileType.None);
                Check(ordinaryText.StartsWith(rawText) && !ordinaryText.Contains('{'),
                    "The ordinary Madness text must resolve without placeholders.");
                Check(CountOccurrences(ordinaryText, keyword) == 1,
                    "The ordinary card must render the native Exhaust keyword exactly once.");
                ordinary.UpgradeInternal();
                ordinary.FinalizeUpgradeInternal();
                Check(ordinary.EnergyCost.GetWithModifiers(CostModifiers.All) == 0, "Upgraded Madness costs zero.");
                string upgradedText = ordinary.GetDescriptionForPile(PileType.None);
                Check(upgradedText == ordinaryText, "Upgraded Madness keeps the same description text.");
                Check(CountOccurrences(upgradedText, keyword) == 1,
                    "The upgraded card must render the native Exhaust keyword exactly once.");
            }
        }
        finally { LocManager.Instance.SetLanguage("eng"); }
    }

    private static async Task PlayMadness(Player player, CombatState combat)
    {
        var madness = combat.CreateCard<AllMatters.Cards.Madness>(player);
        await madness.OnPlayWrapper(new ThrowingPlayerChoiceContext(), null, true, default, skipCardPileVisuals: true);
        Check(player.PlayerCombatState!.ExhaustPile.Cards.Contains(madness), "Madness must exhaust after play.");
    }

    private static (Player Player, CombatState Combat) Combat(string seed)
    {
        var player = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
        var run = RunState.CreateForTest([player], acts: [], seed: seed);
        var combat = new CombatState(runState: run) { RoundNumber = 1 };
        combat.AddPlayer(player);
        player.ResetCombatState();
        return (player, combat);
    }

    private static async Task<EventModel> Begin(Player player)
    {
        var model = Canonical.ToMutable();
#if STS2_PUBLIC
        await model.BeginEvent(player, false);
#else
        await model.BeginEvent(player, null, false);
#endif
        return model;
    }

    private static IEnumerable<string> MemoryTexts(CharacterModel character) =>
        SensoryStone.EligibleMemories(character)
            .Select(page => new LocString("events", Canonical.Id.Entry + ".pages." + page + ".description").GetFormattedText());

    private sealed class SelectTwo(CardModel[] selected, CardModel? forbidden = null) : ICardSelector
    {
        public Task<IEnumerable<CardModel>> GetSelectedCards(IEnumerable<CardModel> options, int minSelect, int maxSelect)
        {
            var offered = options.ToArray();
            Check(minSelect == 2 && maxSelect == 2 && selected.All(offered.Contains),
                "The selection must require exactly two legal deck instances.");
            Check(forbidden == null || !offered.Contains(forbidden),
                "Untransformable Eternal cards must never be offered.");
            return Task.FromResult<IEnumerable<CardModel>>(selected);
        }

        public CardRewardSelection GetSelectedCardReward(IReadOnlyList<CardCreationResult> options, IReadOnlyList<CardRewardAlternative> alternatives)
            => throw new InvalidOperationException("Sensory Stone recall is not a reward grid.");
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        for (int index = 0; (index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0; index += value.Length)
            count++;
        return count;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}

// A deliberately reduced legal pool reaches empty and single-template cases
// through the real event and native card commands.
[HarmonyLib.HarmonyPatch(typeof(CardPoolModel), nameof(CardPoolModel.GetUnlockedCards))]
internal static class SensoryPoolPreparation
{
    internal static HashSet<ModelId>? Allowed;
    private static void Postfix(ref IEnumerable<CardModel> __result)
    {
        if (Allowed != null) __result = __result.Where(card => Allowed.Contains(card.Id)).ToArray();
    }
}
