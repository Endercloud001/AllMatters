using System.Text.Json;
using AllMatters.Events;
using AllMatters.Relics;
using Godot;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using MegaCrit.Sts2.Core.TestSupport;
using MegaCrit.Sts2.Core.Unlocks;
using BiteCard = AllMatters.Cards.Bite;

internal static class VampiresTests
{
    public static readonly (string Name, Func<Task> Test)[] Cases =
    [
        ("Vampires admission needs Act 2 or 3 and one native basic Strike on every player", Admission),
        ("Vampires accept costs rounded max HP, preserves Eternal or non-Strike cards and grants five Bites", AcceptExchange),
        ("Vampires bottled Strike changes into a Bite and migrates its binding, with or without Molten Egg", BottleMigration),
        ("Vampires true vial keeps both vials and costs no life; the fake vial is hidden", TrueVial),
        ("Vampires fake vial charges capped current HP, removes up to six distinct cards and resumes at the attacked page", FakeVial),
        ("Vampires Paels Blood locks one absent reward at entry and the rose hides it", PaelsReward),
        ("Vampires Blood-Soaked Rose converts every Eternal Enthralled in deck, combat copies and save restore", RoseConversion),
        ("Vampires refuse preserves every resource and finishes", Refuse),
        ("Vampires real Bite combat resolves 7/2 and 9/3 with one energy", BiteCombat),
        ("Vampires PCK loads the event and Bite artwork plus bilingual text and previews", Presentation),
    ];

    private static EventModel Canonical => ModelDb.AllEvents
        .SingleOrDefault(model => model.Id.Entry == "ALL_MATTERS_EVENT_VAMPIRES")
        ?? throw new Exception("Vampires is missing from registered events.");

    private static Task Admission()
    {
        var first = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
        var second = Player.CreateForNewRun<Silent>(UnlockState.all, 2);
        var run = RunState.CreateForTest([first, second], acts: [], seed: "VAMPIRES_ADMISSION");
        foreach (int act in new[] { 0, 1, 2 })
        {
            run.CurrentActIndex = act;
            Check(Canonical.IsAllowed(run) == (act is 1 or 2), "Only Acts 2 and 3 are eligible.");
        }

        run.CurrentActIndex = 1;
        ClearDeck(first);
        ClearDeck(second);
        Add<StrikeIronclad>(run, first);
        Add<StrikeIronclad>(run, second);
        Check(Canonical.IsAllowed(run), "A cross-character Strike Ironclad satisfies each owner's admission.");
        ClearDeck(second);
        Add<PommelStrike>(run, second);
        Check(!Canonical.IsAllowed(run), "Pommel Strike must not count as a basic Strike.");
        Add<StrikeSilent>(run, second);
        Check(Canonical.IsAllowed(run), "A Silent Strike satisfies the Silent owner.");
        var eternal = Add<StrikeIronclad>(run, first);
        eternal.AddKeyword(CardKeyword.Eternal);
        Check(Canonical.IsAllowed(run), "An Eternal basic Strike still qualifies for admission.");
#if !STS2_PUBLIC
        ClearDeck(second);
        Add<StrikeFool>(run, second);
        Check(Canonical.IsAllowed(run), "Beta Strike Fool is a native basic Strike.");
#endif
        return Task.CompletedTask;
    }

    private static async Task AcceptExchange()
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        var player = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
        var run = RunState.CreateForTest([player], acts: [], seed: "VAMPIRES_ACCEPT");
        run.CurrentActIndex = 1;
        ClearDeck(player);
        player.Creature.SetMaxHpInternal(71);
        player.Creature.SetCurrentHpInternal(71);

        var upgraded = Add<StrikeIronclad>(run, player);
        upgraded.UpgradeInternal();
        upgraded.FinalizeUpgradeInternal();
        var copy = Add<StrikeIronclad>(run, player);
        var eternal = Add<StrikeSilent>(run, player);
        eternal.AddKeyword(CardKeyword.Eternal);
        var pommel = Add<PommelStrike>(run, player);
        var defend = Add<DefendIronclad>(run, player);

        var model = await Begin(player);
        var accept = model.CurrentOptions.Single(option => option.TextKey.EndsWith(".ACCEPT"));
        model.DynamicVars.AddTo(accept.Description);
        Check(accept.Description.GetFormattedText().Contains("22"), "71 max HP must preview ceil(30%) = 22.");
        await accept.Chosen();

        Check(player.Creature.MaxHp == 49 && player.Creature.CurrentHp == 49,
            "Accept must lose 22 max HP and clamp current HP to the new maximum.");
        Check(!player.Deck.Cards.Contains(upgraded) && !player.Deck.Cards.Contains(copy),
            "All non-Eternal native Strikes, including upgraded copies, must leave the deck.");
        Check(player.Deck.Cards.Contains(eternal) && player.Deck.Cards.Contains(pommel) && player.Deck.Cards.Contains(defend),
            "Eternal Strikes, Pommel Strike and non-Strikes must remain.");
        var bites = player.Deck.Cards.Where(card => card is BiteCard).ToArray();
        Check(model.IsFinished && bites.Length == Vampires.BiteCount,
            $"Accept must finish (finished={model.IsFinished}, page={model.Description?.LocEntryKey}) and add five Bites " +
            $"(actual={bites.Length}, deck={player.Deck.Cards.Count}, strikes={player.Deck.Cards.Count(VampireRules.IsNativeBasicStrike)}, " +
            $"biteIds={string.Join(",", player.Deck.Cards.Where(card => card is BiteCard).Select(card => card.Id.Entry))}).");
        Check(bites.All(card => !card.IsUpgraded && card.EnergyCost.Canonical == 1),
            "Without Molten Egg the Bites are ordinary one-cost attacks.");
        int max = player.Creature.MaxHp, hp = player.Creature.CurrentHp, count = player.Deck.Cards.Count;
        await accept.Chosen();
        Check(player.Creature.MaxHp == max && player.Creature.CurrentHp == hp && player.Deck.Cards.Count == count,
            "Repeating a chosen option must not pay or reward twice.");
    }

    private static async Task BottleMigration()
    {
        foreach (bool egg in new[] { false, true })
        {
            using var scope = HeadlessCombatInProgress.EnterEvent();
            var player = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
            var run = RunState.CreateForTest([player], acts: [], seed: "VAMPIRES_BOTTLE" + egg);
            run.CurrentActIndex = 1;
            ClearDeck(player);
            player.Creature.SetMaxHpInternal(71);
            player.Creature.SetCurrentHpInternal(71);

            var bottled = Add<StrikeIronclad>(run, player);
            bottled.UpgradeInternal();
            bottled.FinalizeUpgradeInternal();
            using (HeadlessNativeApi.UseSelector(player.RunState, new ChooseOne(_ => bottled)))
                await RelicCmd.Obtain<BottledFlame>(player);
            Check(bottled.Keywords.Contains(CardKeyword.Innate) && !bottled.IsRemovable,
                "The bottle must bind the selected deck instance before the event.");
            for (int i = 0; i < 5; i++)
                Add<StrikeSilent>(run, player);
            if (egg)
                await RelicCmd.Obtain<MoltenEgg>(player);

            var model = await Begin(player);
            await Choose(model, "ACCEPT");

            var bites = player.Deck.Cards.Where(card => card is BiteCard).ToArray();
            Check(player.Deck.Cards.All(card => card is not (StrikeIronclad or StrikeSilent)),
                "All six qualifying Strikes must leave the deck.");
            Check(bites.Length == Vampires.BiteCount, "The bottled Strike still counts toward the fixed five Bites.");
            var bound = bites.Single(card => BottledCard.Binding.GetValueOrDefault(card) == ModelDb.Relic<BottledFlame>().Id.Entry);
            Check(bound.Keywords.Contains(CardKeyword.Innate) && !bound.IsRemovable,
                "The bottle binding must move to the actual Bite instance.");
            Check(bound.IsUpgraded == egg, "Only Molten Egg upgrades the new bound Bite.");
            Check(bites.Count(card => card.IsUpgraded) == (egg ? 5 : 0),
                "Molten Egg must upgrade all five Bites, or none without it.");
            Check(bites.All(card => card.EnergyCost.Canonical == 1), "Every Bite is a one-cost event attack.");
        }
    }

    private static async Task TrueVial()
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        var player = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
        var run = RunState.CreateForTest([player], acts: [], seed: "VAMPIRES_TRUE");
        run.CurrentActIndex = 1;
        ClearDeck(player);
        player.Creature.SetMaxHpInternal(71);
        player.Creature.SetCurrentHpInternal(40);
        Add<StrikeIronclad>(run, player);
        AddRelic<BloodVial>(player);
        AddRelic<FakeBloodVial>(player);

        var model = await Begin(player);
        var options = model.CurrentOptions.ToArray();
        var trueVial = options.Single(option => option.TextKey.EndsWith(".TRUE"));
        Check(options.All(option => !option.TextKey.EndsWith(".FAKE")),
            "Holding both vials must show only the true vial display.");
        Check(trueVial.HoverTips.OfType<HoverTip>().Any(tip => tip.CanonicalModel?.Id == ModelDb.Relic<BloodVial>().Id),
            "The true vial option must preview the vial.");
        await trueVial.Chosen();

        Check(player.Creature.MaxHp == 71 && player.Creature.CurrentHp == 40,
            "The true vial must not cost max or current HP.");
        Check(player.Relics.OfType<BloodVial>().Count() == 1 && player.Relics.OfType<FakeBloodVial>().Count() == 1,
            "Both vials must remain after the true vial display.");
        Check(player.Deck.Cards.Count(card => card is BiteCard) == Vampires.BiteCount,
            "The true vial branch still swaps Strikes for five Bites.");
        Check(model.IsFinished, "The true vial page finishes.");
    }

    private static async Task FakeVial()
    {
        foreach (var (hp, expectedCost, removable, protectedCards) in new[]
        {
            (7, 3, 6, 0),
            (1, 0, 6, 0),
            (20, 6, 4, 2),
        })
        {
            using var scope = HeadlessCombatInProgress.EnterEvent();
            var player = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
            var run = RunState.CreateForTest([player], acts: [], seed: $"VAMPIRES_FAKE_{hp}_{removable}_{protectedCards}");
            run.CurrentActIndex = 1;
            ClearDeck(player);
            player.Creature.SetMaxHpInternal(71);
            player.Creature.SetCurrentHpInternal(hp);
            for (int i = 0; i < removable; i++)
                Add<DefendIronclad>(run, player);
            for (int i = 0; i < protectedCards; i++)
                Add<StrikeSilent>(run, player).AddKeyword(CardKeyword.Eternal);
            // Admission needs one native Strike; the fake branch itself does not.
            if (removable == 0 && protectedCards == 0)
                Add<StrikeIronclad>(run, player);
            AddRelic<FakeBloodVial>(player);

            var model = await Begin(player);
            var fake = model.CurrentOptions.Single(option => option.TextKey.EndsWith(".FAKE"));
            model.DynamicVars.AddTo(fake.Description);
            Check(fake.Description.GetFormattedText().Contains(expectedCost.ToString()),
                $"Fake vial must preview capped current HP cost {expectedCost}.");
            int before = player.Deck.Cards.Count;
            await fake.Chosen();

            Check(player.Relics.OfType<FakeBloodVial>().Count() == 0, "The fake vial must be removed.");
            Check(player.Creature.CurrentHp == hp - expectedCost, "The fake vial must lose the capped current HP.");
            int expectedRemoved = Math.Min(Vampires.MaxFakeRemovals, Math.Min(removable, before - 1));
            Check(player.Deck.Cards.Count == before - expectedRemoved,
                $"A {before}-card deck with {removable} removable cards must remove {expectedRemoved}.");
            Check(player.Deck.Cards.Any(card => card.Keywords.Contains(CardKeyword.Eternal)) == (protectedCards > 0),
                "Eternal cards must survive the random removal.");
            Check(model.CurrentOptions.Count == 1 && model.CurrentOptions[0].TextKey.EndsWith(".WAKE"),
                "The fake vial must stop at the attacked page with only Wake.");
            int afterHp = player.Creature.CurrentHp, afterDeck = player.Deck.Cards.Count;
            await fake.Chosen();
            Check(player.Creature.CurrentHp == afterHp && player.Deck.Cards.Count == afterDeck,
                "Repeating the fake vial option must not charge or remove again.");
            await Choose(model, "WAKE");
            Check(model.IsFinished, "Wake must finish the attacked page.");
        }

        // A recorded fake-vial choice restores the attacked page without repeating
        // the charge or removal when the event model is rebuilt.
        using (var scope = HeadlessCombatInProgress.EnterEvent())
        {
            var player = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
            var run = RunState.CreateForTest([player], acts: [], seed: "VAMPIRES_FAKE_RECONNECT");
            run.CurrentActIndex = 1;
            run.AppendToMapPointHistory(MapPointType.Unknown, RoomType.Event, Canonical.Id);
            ClearDeck(player);
            player.Creature.SetMaxHpInternal(71);
            player.Creature.SetCurrentHpInternal(7);
            Add<DefendIronclad>(run, player);
            Add<StrikeIronclad>(run, player);
            AddRelic<FakeBloodVial>(player);
            var model = await Begin(player);
            await Choose(model, "FAKE");
            int hp = player.Creature.CurrentHp, deck = player.Deck.Cards.Count;
            var history = run.CurrentMapPointHistoryEntry!.GetEntry(player.NetId);
            history.EventChoices.Add(new EventOptionHistoryEntry
            {
                Title = new LocString("events", "ALL_MATTERS_EVENT_VAMPIRES.pages.INITIAL.options.FAKE.title"),
            });
            var restored = await Begin(player);
            Check(restored.CurrentOptions.Count == 1 && restored.CurrentOptions[0].TextKey.EndsWith(".WAKE"),
                "Reloading a recorded fake-vial choice must restore the attacked page.");
            Check(player.Creature.CurrentHp == hp && player.Deck.Cards.Count == deck,
                "Restoring the attacked page must not repeat HP or deck changes.");
            await restored.CurrentOptions[0].Chosen();
            Check(restored.IsFinished, "Wake after reconnect must finish the event.");
        }
    }

    private static async Task PaelsReward()
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        var player = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
        var run = RunState.CreateForTest([player], acts: [], seed: "VAMPIRES_PAELS");
        run.CurrentActIndex = 1;
        ClearDeck(player);
        Add<StrikeIronclad>(run, player);
        AddRelic<PaelsBlood>(player);

        var model = await Begin(player);
        var paels = model.CurrentOptions.Single(option => option.TextKey.EndsWith(".PAELS"));
        var preview = paels.HoverTips.OfType<HoverTip>().First(tip => tip.CanonicalModel is RelicModel).CanonicalModel as RelicModel;
        Check(preview != null, "Pael's Blood must preview the actual locked relic.");
        Check(paels.Description.GetFormattedText().Contains(preview!.Title.GetFormattedText()),
            "The option must name the same locked relic as its hover.");
        await paels.Chosen();
        Check(player.Relics.Any(relic => relic.Id == preview!.Id) && player.Relics.OfType<PaelsBlood>().Count() == 1,
            "The actual previewed relic must be obtained while Pael's Blood stays held.");

        using (var allScope = HeadlessCombatInProgress.EnterEvent())
        {
            var all = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
            var allRun = RunState.CreateForTest([all], acts: [], seed: "VAMPIRES_PAELS_ALL");
            allRun.CurrentActIndex = 1;
            ClearDeck(all);
            Add<StrikeIronclad>(allRun, all);
            AddRelic<PaelsBlood>(all);
            foreach (var relic in VampireRules.PaelsRewards())
                all.AddRelicInternal(relic.ToMutable());
            var locked = await Begin(all);
            var lockedOption = locked.CurrentOptions.Single(option => option.TextKey.EndsWith(".PAELS_LOCKED"));
            Check(lockedOption.IsLocked, "Holding all seven candidate relics must lock the Pael reward.");
            await lockedOption.Chosen();
            Check(all.Relics.Count(relic => VampireRules.PaelsRewards().Any(candidate => candidate.Id == relic.Id)) == 7
                && all.Relics.OfType<PaelsBlood>().Count() == 1,
                "A locked Pael option must not grant an eighth candidate relic.");
        }

        using (var roseScope = HeadlessCombatInProgress.EnterEvent())
        {
            var rosePlayer = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
            var roseRun = RunState.CreateForTest([rosePlayer], acts: [], seed: "VAMPIRES_PAELS_ROSE");
            roseRun.CurrentActIndex = 1;
            ClearDeck(rosePlayer);
            Add<StrikeIronclad>(roseRun, rosePlayer);
            AddRelic<PaelsBlood>(rosePlayer);
            AddRelic<BloodSoakedRose>(rosePlayer);
            var hidden = await Begin(rosePlayer);
            Check(hidden.CurrentOptions.All(option => !option.TextKey.Contains(".PAELS")),
                "Holding the rose must hide Pael's Blood even though it is still held.");
            Check(hidden.CurrentOptions.All(option => !option.TextKey.EndsWith(".ROSE")),
                "No Eternal Enthralled means the rose trade is hidden too.");
        }
    }

    private static async Task RoseConversion()
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        var player = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
        var run = RunState.CreateForTest([player], acts: [], seed: "VAMPIRES_ROSE");
        run.CurrentActIndex = 1;
        ClearDeck(player);
        Add<StrikeIronclad>(run, player);
        await RelicCmd.Obtain<BloodSoakedRose>(player);
        var enthralled = player.Deck.Cards.OfType<Enthralled>().Single();
        Check(enthralled.Keywords.Contains(CardKeyword.Eternal), "The rose must add an Eternal Enthralled.");

        var model = await Begin(player);
        var rose = model.CurrentOptions.Single(option => option.TextKey.EndsWith(".ROSE"));
        Check(rose.HoverTips.OfType<CardHoverTip>().Any(tip => tip.Card.Id == ModelDb.Card<Enthralled>().Id),
            "The rose option must preview Enthralled.");
        await rose.Chosen();
        var converted = player.Deck.Cards.OfType<Enthralled>().Single();
        Check(!converted.Keywords.Contains(CardKeyword.Eternal) && converted.Keywords.Contains(CardKeyword.Exhaust),
            "The existing Eternal Enthralled must lose Eternal and gain Exhaust.");
        Check(player.Relics.OfType<BloodSoakedRose>().Count() == 1, "The rose itself is not consumed.");

        var loaded = Player.FromSerializable(player.ToSerializable());
        var loadedRun = RunState.CreateForTest([loaded], acts: [], seed: "VAMPIRES_ROSE");
        var restored = loaded.Deck.Cards.OfType<Enthralled>().Single();
        Check(!restored.Keywords.Contains(CardKeyword.Eternal) && restored.Keywords.Contains(CardKeyword.Exhaust),
            "The saved deck must restore the converted keywords.");

        var combat = new CombatState(runState: loadedRun);
        combat.AddPlayer(loaded);
        loaded.ResetCombatState();
        loaded.PopulateCombatState(new Rng(42), combat);
        var copy = loaded.PlayerCombatState!.DrawPile.Cards.Single(card => ReferenceEquals(card.DeckVersion, restored));
        Check(!copy.Keywords.Contains(CardKeyword.Eternal) && copy.Keywords.Contains(CardKeyword.Exhaust),
            "The combat copy must inherit the conversion.");

        await RelicCmd.Remove(loaded.Relics.OfType<BloodSoakedRose>().Single());
        Check(!restored.Keywords.Contains(CardKeyword.Eternal) && restored.Keywords.Contains(CardKeyword.Exhaust),
            "Losing the rose must not revert the conversion.");
        var later = await CardPileCmd.AddCurseToDeck<Enthralled>(loaded);
        Check(later != null && later.Keywords.Contains(CardKeyword.Eternal) && !later.Keywords.Contains(CardKeyword.Exhaust),
            "A newly obtained Enthralled still has Eternal and is not retroactively converted.");

        using var hiddenScope = HeadlessCombatInProgress.EnterEvent();
        var hiddenPlayer = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
        var hiddenRun = RunState.CreateForTest([hiddenPlayer], acts: [], seed: "VAMPIRES_ROSE_HIDDEN");
        hiddenRun.CurrentActIndex = 1;
        ClearDeck(hiddenPlayer);
        Add<StrikeIronclad>(hiddenRun, hiddenPlayer);
        AddRelic<PaelsBlood>(hiddenPlayer);
        AddRelic<BloodSoakedRose>(hiddenPlayer);
        await CardPileCmd.AddCurseToDeck<Enthralled>(hiddenPlayer);
        var visible = await Begin(hiddenPlayer);
        Check(visible.CurrentOptions.Any(option => option.TextKey.EndsWith(".ROSE")),
            "The rose must appear when an Eternal Enthralled exists.");
        Check(visible.CurrentOptions.All(option => !option.TextKey.Contains(".PAELS")),
            "The rose still hides Pael's Blood.");
    }

    private static async Task Refuse()
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        var player = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
        var run = RunState.CreateForTest([player], acts: [], seed: "VAMPIRES_REFUSE");
        run.CurrentActIndex = 2;
        ClearDeck(player);
        Add<StrikeIronclad>(run, player);
        var max = player.Creature.MaxHp;
        var deck = player.Deck.Cards.ToArray();
        var relics = player.Relics.ToArray();
        var model = await Begin(player);
        await Choose(model, "REFUSE");
        Check(model.IsFinished && player.Creature.MaxHp == max && player.Deck.Cards.SequenceEqual(deck)
            && player.Relics.SequenceEqual(relics), "Refusing must finish without changing any resource.");
    }

    private static async Task BiteCombat()
    {
        var (player, combat) = NativeEventTests.Combat();
        var target = TrashHeapDefectTests.Enemy(combat);
        player.Creature.SetCurrentHpInternal(40);
        foreach (bool upgraded in new[] { false, true })
        {
            var card = combat.CreateCard<BiteCard>(player);
            if (upgraded)
                CardCmd.Upgrade(card);
            int targetHp = target.CurrentHp, playerHp = player.Creature.CurrentHp;
            await card.OnPlayWrapper(new ThrowingPlayerChoiceContext(), target, true, default, skipCardPileVisuals: true);
            int damage = upgraded ? 9 : 7, heal = upgraded ? 3 : 2;
            Check(target.CurrentHp == targetHp - damage && player.Creature.CurrentHp == playerHp + heal,
                $"{damage}/{heal} Bite combat must match its displayed values.");
            Check(card.EnergyCost.Canonical == 1 && card.Rarity == CardRarity.Event && card.Type == CardType.Attack,
                "Bite is a one-cost event attack.");
        }
    }

    private static async Task Presentation()
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        var portrait = Canonical.CreateInitialPortrait();
        Check(portrait.GetWidth() == 1672 && portrait.GetHeight() == 941,
            "The shipped event portrait must load at its imported size.");
        var bite = ModelDb.Card<BiteCard>().Portrait;
        Check(bite.GetWidth() == 500 && bite.GetHeight() == 380,
            "The Bite portrait must load at the imported STS1 size.");
        try
        {
            foreach (string language in new[] { "eng", "zhs" })
            {
                LocManager.Instance.SetLanguage(language);
                foreach (var (table, marker) in new[]
                {
                    ("events", "ALL_MATTERS_EVENT_VAMPIRES"),
                    ("cards", "ALL_MATTERS_BITE"),
                })
                {
                    var entries = JsonSerializer.Deserialize<Dictionary<string, string>>(
                        Godot.FileAccess.GetFileAsString($"res://AllMatters/localization/{language}/{table}.json"))!;
                    foreach (var entry in entries.Where(entry => entry.Key.Contains(marker)))
                        Check(new LocString(table, entry.Key).GetRawText() == entry.Value,
                            $"Missing localized {entry.Key}.");
                }

                var player = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
                var run = RunState.CreateForTest([player], acts: [], seed: "VAMPIRES_TEXT");
                run.CurrentActIndex = 1;
                ClearDeck(player);
                Add<StrikeIronclad>(run, player);
                player.Creature.SetMaxHpInternal(71);
                player.Creature.SetCurrentHpInternal(7);
                AddRelic<BloodVial>(player);
                AddRelic<PaelsBlood>(player);
                var model = await Begin(player);
                Check(model.Title.GetFormattedText() == (language == "zhs" ? "吸血鬼（？）" : "Vampires(?)"),
                    "The event title must follow the selected language.");
                Check(model.InitialDescription.GetRawText().Contains("[red]") && model.InitialDescription.GetRawText().Contains("[orange]"),
                    "The opening page must keep its specified highlights.");
                var accept = model.CurrentOptions.Single(option => option.TextKey.EndsWith(".ACCEPT"));
                model.DynamicVars.AddTo(accept.Description);
                string acceptText = accept.Description.GetFormattedText();
                Check(acceptText.Contains("22") && !acceptText.Contains('{'), "Accept must resolve the max HP cost.");
                var trueVial = model.CurrentOptions.Single(option => option.TextKey.EndsWith(".TRUE"));
                Check(trueVial.HoverTips.OfType<CardHoverTip>().Any(tip => tip.Card.Id == ModelDb.Card<BiteCard>().Id),
                    "The true vial option must preview Bite.");
                var paels = model.CurrentOptions.Single(option => option.TextKey.EndsWith(".PAELS"));
                Check(!paels.Description.GetFormattedText().Contains('{'), "Pael's Blood must resolve its relic name.");

                var plain = ModelDb.Card<BiteCard>().ToMutable();
                string ordinary = plain.GetDescriptionForPile(PileType.None);
                plain.UpgradeInternal();
                plain.FinalizeUpgradeInternal();
                string upgraded = plain.GetDescriptionForPile(PileType.None);
                Check(ordinary.Contains("7") && ordinary.Contains("2") && upgraded.Contains("9") && upgraded.Contains("3"),
                    "Bite must resolve 7/2 and 9/3 in both languages.");
            }
        }
        finally
        {
            LocManager.Instance.SetLanguage("eng");
        }

        // The real game adds event variables before formatting; a Molten Egg is
        // reflected in both the preview card and the eventual reward.
        using var eggScope = HeadlessCombatInProgress.EnterEvent();
        var eggPlayer = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
        var eggRun = RunState.CreateForTest([eggPlayer], acts: [], seed: "VAMPIRES_EGG_PREVIEW");
        eggRun.CurrentActIndex = 1;
        ClearDeck(eggPlayer);
        Add<StrikeIronclad>(eggRun, eggPlayer);
        AddRelic<BloodVial>(eggPlayer);
        await RelicCmd.Obtain<MoltenEgg>(eggPlayer);
        var eggModel = await Begin(eggPlayer);
        var eggTrue = eggModel.CurrentOptions.Single(option => option.TextKey.EndsWith(".TRUE"));
        var previewCard = eggTrue.HoverTips.OfType<CardHoverTip>()
            .First(tip => tip.Card.Id == ModelDb.Card<BiteCard>().Id).Card;
        Check(previewCard.IsUpgraded && previewCard.GetDescriptionForPile(PileType.None).Contains("9"),
            "Molten Egg must make the hover show the upgraded Bite.");
    }

    private sealed class ChooseOne(Func<CardModel[], CardModel> choose) : ICardSelector
    {
        public Task<IEnumerable<CardModel>> GetSelectedCards(IEnumerable<CardModel> options, int minSelect, int maxSelect)
        {
            Check(minSelect == 1 && maxSelect == 1, "Selection must require exactly one card.");
            return Task.FromResult<IEnumerable<CardModel>>([choose(options.ToArray())]);
        }

        public CardRewardSelection GetSelectedCardReward(IReadOnlyList<CardCreationResult> options,
            IReadOnlyList<CardRewardAlternative> alternatives) => throw new InvalidOperationException("Not a reward.");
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

    private static Task Choose(EventModel model, string key) => model.CurrentOptions
        .Single(option => option.TextKey.EndsWith("." + key)).Chosen();

    private static void ClearDeck(Player player)
    {
        foreach (var card in player.Deck.Cards.ToArray())
            player.Deck.RemoveInternal(card);
    }

    private static CardModel Add<T>(RunState run, Player player) where T : CardModel, new()
    {
        var card = run.CreateCard(ModelDb.Card<T>(), player);
        player.Deck.AddInternal(card);
        return card;
    }

    private static void AddRelic<T>(Player player) where T : RelicModel, new() =>
        player.AddRelicInternal(ModelDb.Relic<T>().ToMutable());

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }
}
