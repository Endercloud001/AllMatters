using AllMatters.Events;
using AllMatters.Relics;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport.ENet;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Pooling;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Test;
using MegaCrit.Sts2.Core.TestSupport;
using MegaCrit.Sts2.Core.Unlocks;

internal static class KnowingSkullTests
{
    public static readonly (string Name, Func<Task> Test)[] Cases =
    [
        ("Knowing Skull ordinary pool admits both eligible acts and checks both players", Admission),
        ("Knowing Skull rounds decimal quotes, honors native damage and withholds gold on death", Wealth),
        ("Knowing Skull pays full max HP cost, locks impossible trades and leaves for free", OmniscienceAndLeave),
        ("Knowing Skull saves each owner's choice and keeps the other owner's revenge preview on restore", Restore),
        ("Knowing Skull ENet peers choose different rewards and resolve both owners' costs independently", NetworkChoices),
        ("Knowing Skull Mini Left Hand summons once per combat with native modifiers and stacks on existing Osty", Summon),
        ("Knowing Skull native pile window refreshes exact draw instances and preserves other viewers and piles", DrawOrder),
        ("Knowing Skull bilingual pages, previews, relic descriptions and PCK textures load", Presentation),
    ];

    private static KnowingSkull Canonical => ModelDb.Event<KnowingSkull>();

    private static Task Admission()
    {
        Check(ModelDb.AllEvents.Contains(Canonical) && ModelDb.AllSharedEvents.Contains(Canonical),
            "The game and shared ordinary event pool must contain the registered event.");
        foreach (int act in new[] { 0, 1, 2 })
        foreach (int veto in new[] { -1, 0, 1 })
        {
            var run = TwoOwners();
            run.CurrentActIndex = act;
            for (int owner = 0; owner < run.Players.Count; owner++)
                SetHealth(run.Players[owner], owner == veto ? 12 : 13, 40);
            bool allowed = act < 2 && veto < 0;
            Check(Canonical.IsAllowed(run) == allowed, "Both active players need 13 HP in Acts 1 and 2.");
            var actModel = run.Act;
            actModel.GenerateRooms(run.Rng.UpFront, run.UnlockState, isMultiplayer: true);
            int poolSize = actModel.AllEvents.Count() + ModelDb.AllSharedEvents.Count();
            bool appeared = Enumerable.Range(0, poolSize).Any(_ => actModel.PullNextEvent(run).Id == Canonical.Id);
            Check(appeared == allowed, "Drawing from the native ordinary event pool must honor the act and both HP values.");
        }
        return Task.CompletedTask;
    }

    private static async Task Wealth()
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        foreach (var (hp, max, reward, reduction, lethal, revived) in new[]
        {
            (13, 40, 218, 4, false, false), (13, 80, 273, 0, false, false),
            (40, 40, 0, 0, false, false), (13, 40, 218, 0, true, false),
            (13, 40, 218, 0, true, true),
        })
        {
            var player = HeadlessTestSetup.PlayerWithRun();
            SetHealth(player, hp, max);
            if (reduction > 0)
            {
                var rod = await RelicCmd.Obtain<TungstenRod>(player);
                rod.DynamicVars["HpLossReduction"].BaseValue = reduction;
            }
            if (revived)
                await RelicCmd.Obtain<LizardTail>(player);
            var model = await NativeEventTests.Begin<KnowingSkull>(player);
            var option = Choice(model, "WEALTH");
            int before = player.Gold;
            string description = option.Description.GetFormattedText();
            Check(description.Contains("[red]12[/red]") && description.Contains($"[gold]{reward}") && option.IsLocked == (reward == 0),
                "The red cost and rounded gold quote must be available even when the reward is zero.");
            if (lethal)
                player.Creature.SetCurrentHpInternal(12);
            await option.Chosen();
            int expectedGold = reward == 0 || (lethal && !revived) ? 0 : reward;
            Check(player.Gold == before + expectedGold, "Pay the full original preview only after surviving the native transaction.");
            if (!lethal)
                Check(player.Creature.CurrentHp == (reward == 0 ? hp : hp - 12 + reduction), "Native damage respects Tungsten Rod.");
            else
                Check(player.Creature.IsAlive == revived && Page(model) == (revived ? "WEALTH" : "DEAD"),
                    "Native Lizard Tail resolves before applying the reward or completing the result page.");
            await option.Chosen();
            Check(model.IsFinished == !option.IsLocked && player.Gold == before + expectedGold,
                "Only enabled choices finish and stale options cannot repeat payment.");
        }
    }

    private static async Task OmniscienceAndLeave()
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        var player = HeadlessTestSetup.PlayerWithRun();
        SetHealth(player, 14, 20);
        var model = await NativeEventTests.Begin<KnowingSkull>(player);
        await Choice(model, "OMNISCIENCE").Chosen();
        Check(Page(model) == "OMNISCIENCE" && player.Creature.CurrentHp == 8 && player.Creature.MaxHp == 8 &&
            player.Relics.OfType<KnowingSkullRelic>().Count() == 1, "Native 12 Max HP loss clamps current HP and obtains exactly one skull.");
        var ownsSkull = await NativeEventTests.Begin<KnowingSkull>(player);
        Check(Choice(ownsSkull, "OMNISCIENCE").IsLocked &&
            Choice(ownsSkull, "OMNISCIENCE").Description.LocEntryKey.Contains("_OWNED"), "Owning the skull exposes its own lock reason.");
        var poor = HeadlessTestSetup.PlayerWithRun();
        SetHealth(poor, 14, 20);
        var cannotPay = await NativeEventTests.Begin<KnowingSkull>(poor);
        var staleTrade = Choice(cannotPay, "OMNISCIENCE");
        SetHealth(poor, 1, 12);
        await staleTrade.Chosen();
        Check(Choice(cannotPay, "OMNISCIENCE").IsLocked && Choice(cannotPay, "LONGEVITY").IsLocked, "Both trades must be disabled when the corresponding cost cannot be paid.");
        var inventory = poor.Relics.ToArray();
        int gold = poor.Gold;
        var old = cannotPay.CurrentOptions.ToArray();
        await Choice(cannotPay, "LEAVE").Chosen();
        foreach (var option in old) await option.Chosen();
        Check(Page(cannotPay) == "LEAVE" && poor.Creature.CurrentHp == 1 && poor.Creature.MaxHp == 12 &&
            poor.Gold == gold && poor.Relics.SequenceEqual(inventory), "The door page is free and makes all stale options inert.");
    }

    private static async Task Restore()
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        var manager = RunManager.Instance;
        string saveRoot = ProjectSettings.GlobalizePath("res://../../.local/knowing-skull-profile");
        var saves = new SaveManager(new MockGodotFileIo(saveRoot), forceSynchronous: true);
        var previous = SaveManager.Instance;
        ulong? previousLocal = LocalContext.NetId;
        SaveManager.MockInstanceForTesting(saves);
        var run = TwoOwners();
        run.AppendToMapPointHistory(MapPointType.Unknown, RoomType.Event, Canonical.Id);
        SetHealth(run.Players[0], 24, 80);
        SetHealth(run.Players[1], 27, 70);
        try
        {
            saves.InitProfileId(1);
            saves.InitSettingsDataForTest();
            saves.InitPrefsDataForTest();
            saves.InitProgressData();
            foreach (var reward in new RelicModel[]
            {
                ModelDb.Relic<BoneFlute>(), ModelDb.Relic<BookRepairKnife>(), ModelDb.Relic<FuneraryMask>(),
                ModelDb.Relic<BigHat>(), ModelDb.Relic<IvoryTile>(), ModelDb.Relic<UndyingSigil>(),
            })
                await RelicCmd.Obtain(reward.ToMutable(), run.Players[1]);
            Start(run);
            manager.GenerateRooms();
            await manager.EnterRoom(new EventRoom(Canonical));
            var first = manager.EventSynchronizer.GetEventForPlayer(run.Players[0]);
            var second = manager.EventSynchronizer.GetEventForPlayer(run.Players[1]);
            Check(!first.IsShared && !second.IsShared && first.CurrentOptions.Any(o => o.TextKey.EndsWith(".LONGEVITY")) &&
                second.CurrentOptions.All(o => !o.TextKey.EndsWith(".LONGEVITY")), "Each owner sees only their own character's branch.");
            var preview = Choice(second, "REVENGE");
            string name = ModelDb.Relic<Bookmark>().Title.GetFormattedText();
            Check(preview.Relic?.Id == ModelDb.Relic<Bookmark>().Id && preview.Description.GetFormattedText().Contains(name) &&
                preview.HoverTips.Any() && preview.HoverTips.SequenceEqual(Choice(second, "REVENGE").HoverTips), "Preview and repeated hover keep the sole missing reward.");
            manager.EventSynchronizer.ChooseLocalOption(first.CurrentOptions.ToList().IndexOf(Choice(first, "LONGEVITY")));
            await manager.EventSynchronizer.AwaitPendingOptionTasks();
            Check(Page(first) == "LONGEVITY" && !second.IsFinished && run.Players[0].Creature.CurrentHp == 1 &&
                run.Players[1].Creature.CurrentHp == 27 && run.Players[0].Relics.OfType<MiniLeftHand>().Single().SummonBase == 23,
                "First owner pays 23 and gets a 23-point relic while the second still chooses.");

            var checkpoint = saves.LoadRunSave();
            Check(checkpoint.Success && checkpoint.SaveData?.PreFinishedRoom?.EventId == Canonical.Id, "Settlement writes the actual native run with this event as its room.");
            manager.CleanUp(false);
            var restored = RunState.FromSerializable(checkpoint.SaveData!);
            await manager.SetUpSavedSingleplayer(restored, checkpoint.SaveData!);
            await manager.EnterRoom(new EventRoom(checkpoint.SaveData!.PreFinishedRoom!));
            first = manager.EventSynchronizer.GetEventForPlayer(restored.Players[0]);
            second = manager.EventSynchronizer.GetEventForPlayer(restored.Players[1]);
            Check(Page(first) == "LONGEVITY" && first.CurrentOptions.Count == 0 &&
                restored.Players[0].Creature.CurrentHp == 1 && restored.Players[0].Relics.OfType<MiniLeftHand>().Single().SummonBase == 23,
                "The restored result and saved relic have no second payment or grant.");
            var restoredChoice = Choice(second, "REVENGE");
            Check(!second.IsFinished && restoredChoice.Relic?.Id == preview.Relic!.Id, "Reload must reproduce the preselected reward for the undecided owner.");
            await restoredChoice.Chosen();
            await restoredChoice.Chosen();
            Check(Page(second) == "REVENGE" && restored.Players[1].Creature.CurrentHp == 27 &&
                restored.Players[1].Relics.OfType<Bookmark>().Count() == 1 && Page(first) == "LONGEVITY",
                "Revenge is free, gives exactly the shown relic, and leaves the other result untouched.");
            var completed = saves.LoadRunSave();
            manager.CleanUp(false);
            var loaded = RunState.FromSerializable(completed.SaveData!);
            await manager.SetUpSavedSingleplayer(loaded, completed.SaveData!);
            await manager.EnterRoom(new EventRoom(completed.SaveData!.PreFinishedRoom!));
            Check(Page(manager.EventSynchronizer.GetEventForPlayer(loaded.Players[1])) == "REVENGE" &&
                loaded.Players[1].Relics.OfType<Bookmark>().Count() == 1, "The revenge result also persists alongside the one actual reward.");

            var full = Player.FromSerializable(loaded.Players[1].ToSerializable());
            RunState.CreateForTest([full], acts: [], seed: "SKULL_FULL");
            var locked = Choice(await NativeEventTests.Begin<KnowingSkull>(full), "REVENGE");
            Check(locked.IsLocked && locked.Description.LocEntryKey.EndsWith("REVENGE_ALL_OWNED.description"), "All seven owned locks revenge with a reason.");
        }
        finally
        {
            manager.CleanUp(false);
            LocalContext.NetId = previousLocal;
            SaveManager.MockInstanceForTesting(previous);
        }
    }

    private static void Start(RunState run) => RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService(), shouldSave: true);

    private static async Task NetworkChoices()
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        MessageTypes.Initialize();
#if STS2_PUBLIC
        var host = new NetHostGameService();
        var client = new NetClientGameService();
#else
        var host = new NetHostGameService(PeerVersionInfo.LocalDefault());
        var client = new NetClientGameService(PeerVersionInfo.LocalDefault());
#endif
        using var socket = new System.Net.Sockets.UdpClient(0);
        ushort port = (ushort)((System.Net.IPEndPoint)socket.Client.LocalEndPoint!).Port;
        socket.Close();
        Check(!host.StartENetHost(port, 1).HasValue, "Native ENet host must bind loopback.");
        host.ClientConnected += id => host.SetPeerReadyForBroadcasting(id);
        var transport = new ENetClient(client);
        client.Initialize(transport, PlatformType.None);
        client.RegisterMessageHandler<InitialGameInfoMessage>((_, _) => { });
        ulong? priorLocal = LocalContext.NetId;
        var tree = (SceneTree)Engine.GetMainLoop();

        async Task Until(Func<bool> condition, string stage)
        {
            ulong deadline = Time.GetTicksMsec() + 10000;
            while (!condition() && Time.GetTicksMsec() < deadline)
            {
                LocalContext.NetId = host.NetId;
                host.Update();
                LocalContext.NetId = 2;
                client.Update();
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            }
            Check(condition(), "Timed out waiting for " + stage);
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var connect = transport.ConnectToHost(2, "127.0.0.1", port, timeout.Token);
            await Until(() => connect.IsCompleted && client.IsConnected && host.ConnectedPeers.Count == 1, "the two authenticated peers");
            Check(!(await connect).HasValue && host.NetId == 1 && client.NetId == 2, "The endpoints have distinct native player IDs.");

            var hostRun = TwoOwners();
            var clientRun = TwoOwners();
            foreach (var run in new[] { hostRun, clientRun })
            {
                SetHealth(run.Players[0], 24, 80);
                SetHealth(run.Players[1], 27, 70);
                run.AppendToMapPointHistory(MapPointType.Unknown, RoomType.Event, Canonical.Id);
            }
            using var hostEvents = OpenPeerEvent(host, hostRun);
            using var clientEvents = OpenPeerEvent(client, clientRun);
            var clientRevenge = Choice(clientEvents.GetLocalEvent(), "REVENGE");
            var reward = clientRevenge.Relic!.Id;
            Check(Choice(hostEvents.GetEventForPlayer(hostRun.Players[1]), "REVENGE").Relic?.Id == reward,
                "Both endpoints see the same preselected Necrobinder relic.");

            LocalContext.NetId = 2;
            clientEvents.ChooseLocalOption(ChoiceIndex(clientEvents.GetLocalEvent(), clientRevenge));
            await Until(() => hostEvents.GetEventForPlayer(hostRun.Players[1]).IsFinished, "the remote revenge result");
            foreach (var (events, run) in new[] { (hostEvents, hostRun), (clientEvents, clientRun) })
            {
                Check(Page(events.GetEventForPlayer(run.Players[1])) == "REVENGE" &&
                    run.Players[1].Creature.CurrentHp == 27 && run.Players[1].Relics.Count(r => r.Id == reward) == 1,
                    "On each endpoint, the client keeps 27 HP and receives exactly the relic shown before the choice.");
                Check(!events.GetEventForPlayer(run.Players[0]).IsFinished && run.Players[0].Creature.CurrentHp == 24 &&
                    run.Players[0].Relics.All(r => r.Id != reward), "Client selection leaves the host's choices, HP and inventory open.");
            }

            LocalContext.NetId = 1;
            var hostChoice = hostEvents.GetLocalEvent();
            hostEvents.ChooseLocalOption(ChoiceIndex(hostChoice, Choice(hostChoice, "LONGEVITY")));
            await Until(() => clientEvents.GetEventForPlayer(clientRun.Players[0]).IsFinished, "the remote longevity result");
            foreach (var (events, run) in new[] { (hostEvents, hostRun), (clientEvents, clientRun) })
            {
                Check(Page(events.GetEventForPlayer(run.Players[0])) == "LONGEVITY" && run.Players[0].Creature.CurrentHp == 1 &&
                    run.Players[0].Relics.OfType<MiniLeftHand>().Single().SummonBase == 23, "Host spends 23 HP and gains the 23-point relic on each endpoint.");
                Check(Page(events.GetEventForPlayer(run.Players[1])) == "REVENGE" && run.Players[1].Creature.CurrentHp == 27 &&
                    run.Players[1].Relics.All(r => r is not MiniLeftHand) && run.Players[1].Relics.Count(r => r.Id == reward) == 1,
                    "The host's packet leaves the completed client result and inventory intact.");
            }
        }
        finally
        {
            LocalContext.NetId = priorLocal;
            if (client.IsConnected) client.Disconnect(NetError.Quit);
            if (host.IsConnected) host.Disconnect(NetError.Quit);
        }
    }

    private static EventSynchronizer OpenPeerEvent(INetGameService net, RunState run)
    {
        var buffer = new RunLocationTargetedMessageBuffer(net);
        buffer.OnLocationChanged(run.RunLocation);
#if STS2_PUBLIC
        var events = new EventSynchronizer(buffer, net, run, net.NetId, run.Rng.Seed);
#else
        var events = new EventSynchronizer(buffer, net, run, run, net.NetId, run.Rng.Seed);
#endif
        events.BeginEvent(Canonical);
        return events;
    }

    private static int ChoiceIndex(EventModel model, EventOption option) => model.CurrentOptions.ToList().IndexOf(option);

    private static async Task Summon()
    {
        var owner = HeadlessTestSetup.PlayerWithRun();
        SetHealth(owner, 24, 80);
        using (HeadlessCombatInProgress.EnterEvent())
            await Choice(await NativeEventTests.Begin<KnowingSkull>(owner), "LONGEVITY").Chosen();
        var loaded = Player.FromSerializable(owner.ToSerializable());
        var second = Player.CreateForNewRun<Silent>(UnlockState.all, 2);
        var run = RunState.CreateForTest([loaded, second], acts: [], seed: "SKULL_SUMMON");
        var hand = loaded.Relics.OfType<MiniLeftHand>().Single();
        Check(hand.SummonBase == 23 && hand.DynamicDescription.GetFormattedText().Contains("23"), "The reloaded inventory description uses 23.");
        var locked = Choice(await NativeEventTests.Begin<KnowingSkull>(loaded), "LONGEVITY");
        Check(locked.IsLocked && locked.Description.LocEntryKey.Contains("_OWNED"), "An existing hand prevents a second trade.");

        var harmony = new Harmony("AllMatters.Tests.KnowingSkullSummon");
        var modify = AccessTools.Method(typeof(Hook), nameof(Hook.ModifySummonAmount),
            [typeof(ICombatState), typeof(Player), typeof(decimal), typeof(AbstractModel)]);
        harmony.Patch(modify, postfix: new HarmonyMethod(typeof(KnowingSkullTests), nameof(AddSummonBonus)));
        var manager = CombatManager.Instance;
        ulong? previousLocal = LocalContext.NetId;
        try
        {
            RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService());
            foreach (bool alreadyHasOsty in new[] { true, false })
            {
                manager.Reset(true);
                var combat = HeadlessTestSetup.Combat(run);
                manager.SetUpCombat(combat);
                var context = new ThrowingPlayerChoiceContext();
                if (alreadyHasOsty)
                    await OstyCmd.Summon(context, loaded, 7, null);
                var existing = loaded.Osty;
                await Hook.BeforeCombatStart(run, combat);
                int expected = alreadyHasOsty ? 33 : 26;
                Check(loaded.Osty!.MaxHp == expected && loaded.Osty.CurrentHp == expected && second.Osty == null &&
                    (!alreadyHasOsty || ReferenceEquals(existing, loaded.Osty)),
                    "One native start trigger adds base 23 plus 3 to existing or new Osty and does not summon for a teammate.");
            }
        }
        finally
        {
            manager.Reset(true);
            RunManager.Instance.CleanUp(false);
            LocalContext.NetId = previousLocal;
            harmony.Unpatch(modify, HarmonyPatchType.Postfix, harmony.Id);
        }
    }

    private static void AddSummonBonus(AbstractModel? source, ref decimal __result)
    {
        if (source is MiniLeftHand)
            __result += 3;
    }

    private static async Task DrawOrder()
    {
        JigsawHuntingNativeTests.RegisterScripts();
        HeadlessUiHost.EnsureInputActions();
        using var atlases = HeadlessTestSetup.LoadAtlases("card_atlas");
        var run = TwoOwners();
        var owner = run.Players[0];
        var other = run.Players[1];
        var combat = HeadlessTestSetup.Combat(run);
        var draw = owner.PlayerCombatState!.DrawPile;
        var discard = owner.PlayerCombatState.DiscardPile;
        var teammateDraw = other.PlayerCombatState!.DrawPile;
        var first = combat.CreateCard<StrikeIronclad>(owner);
        var second = combat.CreateCard<DefendIronclad>(owner);
        var duplicate = combat.CreateCard<StrikeIronclad>(owner);
        await RelicCmd.Obtain<KnowingSkullRelic>(owner);
        foreach (var card in new CardModel[] { first, second, duplicate }) draw.AddInternal(card);
        var otherFirst = combat.CreateCard<StrikeNecrobinder>(other);
        var otherSecond = combat.CreateCard<DefendNecrobinder>(other);
        teammateDraw.AddInternal(otherFirst);
        teammateDraw.AddInternal(otherSecond);
        var discardFirst = combat.CreateCard<StrikeIronclad>(owner);
        var discardSecond = combat.CreateCard<DefendIronclad>(owner);
        discard.AddInternal(discardFirst);
        discard.AddInternal(discardSecond);
        var previousGame = NGame.Instance;
        var game = new NGame();
        var input = new NInputManager();
        var controller = new NControllerManager();
        var hotkeys = new NHotkeyManager();
        var scenes = new NSceneContainer();
        var tree = (SceneTree)Engine.GetMainLoop();
        var previousSize = tree.Root.Size;
        var cards = NodePool.Init<NCard>("res://scenes/cards/card.tscn", 0);
        var holders = NodePool.Init<NGridCardHolder>(NGridCardHolder.AssetPaths.Single(), 0);
        var factories = new Harmony("AllMatters.Tests.KnowingSkullUiFactories");
        foreach (var factory in new[] { AccessTools.Method(typeof(NCard), nameof(NCard.Create)),
                     AccessTools.Method(typeof(NGridCardHolder), nameof(NGridCardHolder.Create)) })
            factories.Patch(factory, prefix: new HarmonyMethod(typeof(KnowingSkullTests), nameof(EnterNativeUi)),
                finalizer: new HarmonyMethod(typeof(KnowingSkullTests), nameof(RestoreTestMode)));
        tree.Root.Size = new Vector2I(1920, 1080);
        ulong? previous = LocalContext.NetId;
        AccessTools.Property(typeof(NGame), nameof(NGame.Instance)).SetValue(null, game);
        AccessTools.Property(typeof(NGame), nameof(NGame.InputManager)).SetValue(game, input);
        AccessTools.Property(typeof(NGame), nameof(NGame.RootSceneContainer)).SetValue(game, scenes);
        AccessTools.Property(typeof(NInputManager), "ControllerManager").SetValue(input, controller);
        AccessTools.Property(typeof(NGame), "HotkeyManager").SetValue(game, hotkeys);
        RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService());
        LocalContext.NetId = owner.NetId;
        try
        {
            await HeadlessUiHost.Mount(hotkeys);
            var window = await Open(draw);
            try
            {
                await CheckShown(window, [first, second, duplicate], "Actual first row preserves order, including two distinct copies of the same Strike.");
                var drawn = await CardPileCmd.Draw(new ThrowingPlayerChoiceContext(), owner);
                Check(ReferenceEquals(drawn, first), "Native draw consumes precisely the first shown instance.");
                await CheckShown(window, [second, duplicate], "Native draw refreshes the open grid.");
                await CardPileCmd.Shuffle(new ThrowingPlayerChoiceContext(), owner);
                Check(draw.Cards.Contains(discardFirst), "Native shuffle moved a known discard instance into draw.");
                await CheckShown(window, draw.Cards.ToArray(), "Native shuffle updates the open display with its actual resulting instances.");
            }
            finally { await Close(window); }

            await CheckWindow(draw, draw.Cards.ToArray(), "Reopen keeps the actual shuffle order.");
            await CheckWindow(teammateDraw, [otherSecond, otherFirst], "A teammate's draw remains sorted by the game.");
            LocalContext.NetId = other.NetId;
            await CheckWindow(draw, draw.Cards.OrderBy(card => card.Id.Entry, StringComparer.Ordinal).ToArray(),
                "Viewing the skull holder's pile from a different local identity retains native sorting.");
            LocalContext.NetId = owner.NetId;
            discard.AddInternal(combat.CreateCard<StrikeIronclad>(owner));
            discard.AddInternal(combat.CreateCard<DefendIronclad>(owner));
            await CheckWindow(discard, discard.Cards.ToArray(), "Discard retains its native order.");
        }
        finally
        {
            foreach (var holder in holders.DebugFreeObjects.ToArray())
                if (GodotObject.IsInstanceValid(holder)) holder.Free();
            foreach (var card in cards.DebugFreeObjects.ToArray())
                if (GodotObject.IsInstanceValid(card)) card.Free();
            var pools = (System.Collections.IDictionary)AccessTools.Field(typeof(NodePool), "_pools").GetValue(null)!;
            pools.Remove(typeof(NGridCardHolder));
            pools.Remove(typeof(NCard));
            factories.UnpatchAll(factories.Id);
            hotkeys.Free();
            AccessTools.Property(typeof(NGame), nameof(NGame.Instance)).SetValue(null, previousGame);
            RunManager.Instance.CleanUp(false);
            LocalContext.NetId = previous;
            scenes.Free();
            tree.Root.Size = previousSize;
            controller.Free();
            input.Free();
            game.Free();
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }
    }

    // Build the native display nodes while keeping backend commands in headless mode.
    private static void EnterNativeUi(out bool __state)
    {
        __state = TestMode.IsOn;
        TestMode.IsOn = false;
    }

    private static void RestoreTestMode(bool __state) => TestMode.IsOn = __state;

    private static async Task<NCardPileScreen> Open(CardPile pile)
    {
        var screen = GD.Load<PackedScene>(NCardPileScreen.AssetPaths.Single()).Instantiate<NCardPileScreen>();
        AccessTools.Property(typeof(NCardPileScreen), nameof(NCardPileScreen.Pile)).SetValue(screen, pile);
        await HeadlessUiHost.Mount(screen);
        return screen;
    }

    private static CardModel[] Shown(NCardPileScreen screen) =>
        screen.GetNode<NCardGrid>("CardGrid").GetTopRowOfCardNodes()?.Select(holder => holder.CardModel).ToArray() ?? [];

    private static async Task CheckWindow(CardPile pile, CardModel[] expected, string message)
    {
        var screen = await Open(pile);
        try { await CheckShown(screen, expected, message); }
        finally { await Close(screen); }
    }

    private static async Task Close(NCardPileScreen screen)
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        // Let the original screen and grid tweens release their Godot references.
        var settle = tree.CreateTimer(1.05);
        await tree.ToSignal(settle, SceneTreeTimer.SignalName.Timeout);
        screen.AfterCapstoneClosed();
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }

    private static async Task CheckShown(NCardPileScreen screen, CardModel[] expected, string message)
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        ulong deadline = Time.GetTicksMsec() + 2000;
        while (!Shown(screen).SequenceEqual(expected) && Time.GetTicksMsec() < deadline)
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        Check(Shown(screen).SequenceEqual(expected), message + $" Shown: {string.Join(", ", Shown(screen).Select(card => card.Id.Entry))}.");
    }

    private static async Task Presentation()
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        var portrait = Canonical.CreateInitialPortrait();
        Check(portrait.GetWidth() == 1672 && portrait.GetHeight() == 941 &&
            !Godot.FileAccess.FileExists("res://AllMatters/images/events/knowing_skull.png"), "The PCK loads the full-size import without a duplicate raw event PNG.");
        foreach (string name in new[] { "mini_left_hand", "knowing_skull" })
        foreach (var (folder, size) in new[] { ("", 94), ("outlines/", 94), ("big/", 256) })
        {
            var icon = GD.Load<Texture2D>($"res://AllMatters/images/relics/{folder}{name}.png");
            Check(icon.GetWidth() == size && icon.GetHeight() == size, "Each declared inventory, outline and compendium texture loads from the PCK.");
        }
        try
        {
            foreach (string language in new[] { "eng", "zhs" })
            {
                LocManager.Instance.SetLanguage(language);
                string summon = language == "zhs" ? "[gold]召唤[/gold]" : "[gold]Summon[/gold]";
                foreach (var (page, spans) in new (string, string[])[]
                {
                    ("INITIAL", ["[green]", "[jitter]", "[orange]"]), ("WEALTH", ["[gold]", "[jitter]"]),
                    ("LONGEVITY", ["[red]", "[purple]"]), ("REVENGE", ["[gold]", "[purple]"]),
                    ("OMNISCIENCE", ["[green]", "[jitter]", "[color=#59D8DD]"]), ("LEAVE", []),
                })
                {
                    var run = TwoOwners();
                    var player = run.Players[page == "REVENGE" ? 1 : 0];
                    SetHealth(player, 24, 40);
                    var model = await NativeEventTests.Begin<KnowingSkull>(player);
                    if (page != "INITIAL")
                    {
                        var option = Choice(model, page);
                        Check(option.Title.GetFormattedText().Length > 0 && !option.Description.GetFormattedText().Contains('{') &&
                            (page is "WEALTH" or "LEAVE" || option.HoverTips.Any()), "Options format variables and provide relic hover tips.");
                        await option.Chosen();
                        if (page == "LONGEVITY")
                        {
                            string held = player.Relics.OfType<MiniLeftHand>().Single().DynamicDescription.GetFormattedText();
                            Check(held.Contains(summon) && held.Contains("[blue]23[/blue]"), $"The held hand highlights Summon and its stored amount: {held}");
                        }
                    }
                    string description = model.Description!.GetFormattedText();
                    Check(description.Length > 20 && spans.All(span => description.Contains(span)), $"Load the {language} {page} text and its exact markup.");
                }
                var hand = ModelDb.Relic<MiniLeftHand>();
                string generic = hand.DynamicDescription.GetFormattedText();
                Check(generic.Contains(summon + (language == "zhs" ? "一定数值" : " a certain amount")) &&
                    ModelDb.Relic<KnowingSkullRelic>().DynamicDescription.GetFormattedText().Contains("[gold]"),
                    "The compendium has the generic hand text and the skull highlights its draw pile.");
            }
        }
        finally { LocManager.Instance.SetLanguage("eng"); }
    }

    private static RunState TwoOwners() => RunState.CreateForTest(
        [Player.CreateForNewRun<Ironclad>(UnlockState.all, 1), Player.CreateForNewRun<Necrobinder>(UnlockState.all, 2)],
        acts: ActModel.GetDefaultList(), seed: "KNOWING_SKULL");

    private static void SetHealth(Player player, int hp, int max)
    {
        player.Creature.SetMaxHpInternal(max);
        player.Creature.SetCurrentHpInternal(hp);
    }

    private static EventOption Choice(EventModel model, string key) =>
        model.CurrentOptions.Single(option => option.TextKey.EndsWith("." + key, StringComparison.Ordinal));
    private static string Page(EventModel model) => model.Description!.LocEntryKey.Split('.')[^2];
    private static void Check(bool condition, string message) => NativeEventTests.Check(condition, message);
}
