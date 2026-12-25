using System.Reflection;
using System.Resources;
using System.Runtime.Loader;
using AllMatters.Jigsaw;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;
using MegaCrit.Sts2.Core.Saves.Migrations;
using MegaCrit.Sts2.Core.Saves.Test;
using MegaCrit.Sts2.Core.Unlocks;

internal static class JigsawHuntingJourneyTests
{
    private const string ActType = "STS2_Things.Acts.ThingsJourney";
    private const string DepthsType = "STS2_Things.Acts.ThingsDepths";
    private const string BlindnessType = "STS2_Things.Powers.ThingsLanternBlindnessPower";
    private const string SilkType = "STS2_Things.Powers.ThingsSilkThreadPower";
    private const string EventType = "STS2_Things.Events.ThingsMisfiledCatalog";
    private const string EventEncounterType = "STS2_Things.Encounters.ThingsGreedyTomeElite";
    private const string GreedyTomeType = "STS2_Things.Monsters.ThingsGreedyTome";
    private const string GreedyTomePowerType = "STS2_Things.Powers.ThingsGreedyTomePower";
    private const string GreedyCountPowerType = "STS2_Things.Powers.ThingsGreedyCountPower";
    private const string TetraEncounterType = "STS2_Things.Encounters.ThingsTetraConstructWeak";
    private const string TetraMonsterType = "STS2_Things.Monsters.ThingsTetraConstruct";
    private const string NoCombatEventType = "STS2_Things.Events.ThingsCorridorLantern";

    private static readonly string[] InjectedTypes =
    [
        ActType, DepthsType, BlindnessType, SilkType, EventType, EventEncounterType,
        "STS2_Things.Encounters.ThingsImaginationBeastBossEncounter",
        "STS2_Things.Encounters.ThingsSunAndMoonBossEncounter",
        GreedyTomeType, GreedyTomePowerType, GreedyCountPowerType,
        TetraEncounterType, TetraMonsterType, NoCombatEventType,
    ];

    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        yield return ("Jigsaw hunting Journey missing Things types resolve safely without loading the mod",
            MissingThingsTypesAreSafe);
        yield return ("Jigsaw hunting Journey real models resolve event identity and recovery pages",
            () => RealModelsEventIdentityAndPhaseRecovery(EnsureThingsLoaded()));
        yield return ("Jigsaw hunting Journey ordinary combat gives each player two blindness without silk or fungus",
            () => OrdinaryOpening(EnsureThingsLoaded()));
        yield return ("Jigsaw hunting Journey elite combat gives each player one silk thread without blindness or fungus",
            () => EliteOpening(EnsureThingsLoaded()));
        yield return ("Jigsaw hunting Journey event combat identity and opening give each player two blindness",
            () => EventCombatIdentityAndOpening(EnsureThingsLoaded()));
        yield return ("Jigsaw hunting Journey two-player event battle checkpoint restore applies blindness once behind restored events",
            () => EventBattleCheckpointRestore(EnsureThingsLoaded()));
        yield return ("Jigsaw hunting Journey boundaries preserve non-hunted boss no-combat event ThingsDepths and vanilla acts",
            () => Boundaries(EnsureThingsLoaded()));
    }

    private static string EnsureThingsLoaded()
    {
        string? configured = Environment.GetEnvironmentVariable("ALLMATTERS_THINGS_DLL");
        string path = string.IsNullOrWhiteSpace(configured)
            ? @"E:\SteamLibrary\steamapps\workshop\content\2868840\3747607944\STS2_Things.dll"
            : configured;
        if (!File.Exists(path))
            throw new FileNotFoundException(
                "STS2_Things.dll is required for Journey hunting tests; set ALLMATTERS_THINGS_DLL or install the Workshop mod.", path);
        return Path.GetFullPath(path);
    }

    private static Task MissingThingsTypesAreSafe()
    {
        Check(JigsawHuntingJourney.FindType("STS2_Things.DoesNotExist.JourneyMissingType") == null,
            "Resolving a missing optional-mod type returns null without throwing.");
        Check(!JigsawHuntingJourney.IsJourneyEvent(
                ModelDb.Event<MegaCrit.Sts2.Core.Models.Events.DenseVegetation>()),
            "A native event is never classified as the Journey battle event without STS2_Things.");
        return Task.CompletedTask;
    }

    private static Task RealModelsEventIdentityAndPhaseRecovery(string path)
    {
        using var scope = JourneyScope.Load(path);
        var blindness = scope.Type(BlindnessType);
        var silk = scope.Type(SilkType);
        var eventType = scope.Type(EventType);
        var encounterType = scope.Type(EventEncounterType);
        Check(ModelDb.Contains(blindness) && ModelDb.Contains(silk) &&
            ModelDb.Contains(eventType) && ModelDb.Contains(encounterType),
            "The real STS2_Things act, powers, event and elite event encounter are registered in ModelDb.");
        Check(JigsawHuntingJourney.FindType(BlindnessType) == blindness &&
            JigsawHuntingJourney.FindType(SilkType) == silk,
            "Journey resolves the lantern blindness and silk thread power types from the loaded mod assembly.");
        var parent = ModelDb.GetById<EventModel>(ModelDb.GetId(eventType));
        var encounter = ModelDb.GetById<EncounterModel>(ModelDb.GetId(encounterType));
        string entry = parent.Id.Entry;
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var run = RunState.CreateForTest([player], [ModelDb.Act<Hive>()], seed: "JOURNEY_EVENT_FLAGS");
        EncounterModel NewEncounter() =>
            ModelDb.GetById<EncounterModel>(ModelDb.GetId(encounterType)).ToMutable();
        var matching = new CombatRoom(NewEncounter(), run)
        {
            ParentEventId = parent.Id,
            ShouldResumeParentEventAfterCombat = true
        };
        var nonResuming = new CombatRoom(NewEncounter(), run)
        {
            ParentEventId = parent.Id,
            ShouldResumeParentEventAfterCombat = false
        };
        var wrongEncounter = new CombatRoom(ModelDb.Encounter<EntomancerElite>().ToMutable(), run)
        {
            ParentEventId = parent.Id,
            ShouldResumeParentEventAfterCombat = true
        };
        Check(JigsawHuntingJourney.IsEventCombat(parent, matching) &&
            JigsawHuntingJourney.IsJourneyEvent(parent) &&
            JigsawHuntingJourney.ResolveEventCombat(parent.Id, encounter.Id, true)?.Id == parent.Id &&
            ReferenceEquals(JigsawHuntingJourney.ResolveEventCombat(parent.Id, encounter.Id, true), parent),
            "ThingsMisfiledCatalog resolves only its resuming ThingsGreedyTomeElite battle.");
        Check(!JigsawHuntingJourney.IsEventCombat(parent, nonResuming) &&
            !JigsawHuntingJourney.IsEventCombat(parent, wrongEncounter) &&
            JigsawHuntingJourney.ResolveEventCombat(parent.Id, encounter.Id, false) == null &&
            JigsawHuntingJourney.ResolveEventCombat(parent.Id,
                ModelDb.Encounter<EntomancerElite>().Id, true) == null &&
            JigsawHuntingJourney.ResolveEventCombat(encounter.Id, parent.Id, true) == null,
            "Non-resuming, wrong-encounter and category-crossed event combats are rejected.");

        var fightState = parent.ToMutable();
        JigsawHuntingJourney.RestoreEventPhase(fightState, victory: false);
        Check(!fightState.IsFinished && fightState.CurrentOptions.Count == 1 &&
            fightState.CurrentOptions[0].IsLocked &&
            fightState.CurrentOptions[0].TextKey == entry + ".pages.INITIAL.options.RAID_SHELF",
            "Non-victory recovery restores only an inert RAID_SHELF option so SIGN_DEBT cannot replay.");
        var victoryState = parent.ToMutable();
        JigsawHuntingJourney.RestoreEventPhase(victoryState, victory: true);
        Check(!victoryState.IsFinished && victoryState.CurrentOptions.Count == 2 &&
            victoryState.CurrentOptions.All(option => !option.IsLocked) &&
            victoryState.CurrentOptions.Select(option => option.TextKey).SequenceEqual([
                entry + ".pages.VICTORY.options.TEAR_OUT_PAGE",
                entry + ".pages.VICTORY.options.LEAVE_AFTER"]),
            "Victory recovery restores the native VICTORY page and both settlement options.");
        return Task.CompletedTask;
    }

    private static async Task OrdinaryOpening(string path)
    {
        using var scope = JourneyScope.Load(path);
        using var fixture = new BattleFixture(scope.NewAct(), true, JigsawRoom.Combat,
            ModelDb.Encounter<SpinyToadNormal>().ToMutable(), 2, seed: "JOURNEY_ORDINARY");
        Check(fixture.Players.Length == 2 && JigsawHuntingNative.RootIsHunted(fixture.Players[0]) &&
            fixture.Room is { ParentEventId: null, RoomType: RoomType.Monster } &&
            !JigsawHuntingCombat.IsNativeActThreeReinforcement(fixture.Run),
            "A hunted Journey ordinary combat is active and is excluded from native Act III FungusBeast reinforcement.");
        await Hook.BeforeCombatStart(fixture.Run, fixture.Battle.Combat);
        foreach (var player in fixture.Players)
        {
            Check(Blindness(player) == 2 && Silk(player) == 0,
                $"Journey ordinary opening gives each player exactly two blindness and zero silk; " +
                $"player={player.NetId}, blindness={Blindness(player)}, silk={Silk(player)}.");
            var received = JourneyPowers(player);
            Check(received.Length == 1 && received[0].Power.GetType().FullName == BlindnessType && received[0].Amount == 2,
                "Native power history records exactly one lantern blindness two per player.");
        }
        await Hook.BeforeCombatStart(fixture.Run, fixture.Battle.Combat);
        foreach (var player in fixture.Players)
            Check(Blindness(player) == 2 && Silk(player) == 0,
                "Repeated ordinary combat opening does not stack blindness or add silk.");
        Check(fixture.Battle.Combat.Enemies.All(creature => creature.Monster is not AllMatters.Monsters.FungusBeast),
            "A hunted Journey ordinary combat never appends the native FungusBeast reinforcement.");

        var weak = ModelDb.GetById<EncounterModel>(ModelDb.GetId(scope.Type(TetraEncounterType))).ToMutable();
        weak.GenerateMonstersWithSlots(fixture.Run);
        Check(weak.MonstersWithSlots.Count == 1 &&
            weak.MonstersWithSlots.All(pair => pair.Item1.GetType().FullName == TetraMonsterType) &&
            !JigsawHuntingCombat.HasLayout(weak),
            "A real Journey weak encounter keeps its native roster under a hunted Journey root.");
    }

    private static async Task EliteOpening(string path)
    {
        using var scope = JourneyScope.Load(path);
        using var fixture = new BattleFixture(scope.NewAct(), true, JigsawRoom.Elite,
            ModelDb.Encounter<EntomancerElite>().ToMutable(), 2, seed: "JOURNEY_ELITE");
        Check(fixture.Players.Length == 2 && JigsawHuntingNative.RootIsHunted(fixture.Players[0]) &&
            fixture.Room is { ParentEventId: null, RoomType: RoomType.Elite } &&
            !JigsawHuntingCombat.IsNativeActThreeReinforcement(fixture.Run),
            "A hunted Journey elite combat is active and is excluded from native Act III FungusBeast reinforcement.");
        await Hook.BeforeCombatStart(fixture.Run, fixture.Battle.Combat);
        foreach (var player in fixture.Players)
        {
            Check(Silk(player) == 1 && Blindness(player) == 0,
                $"Journey elite opening gives each player exactly one silk thread and no ordinary blindness; " +
                $"player={player.NetId}, silk={Silk(player)}, blindness={Blindness(player)}.");
            var received = JourneyPowers(player);
            Check(received.Length == 1 && received[0].Power.GetType().FullName == SilkType && received[0].Amount == 1,
                "Native power history records exactly one silk thread layer per player.");
        }
        await Hook.BeforeCombatStart(fixture.Run, fixture.Battle.Combat);
        foreach (var player in fixture.Players)
            Check(Silk(player) == 1 && Blindness(player) == 0,
                "Repeated elite combat opening does not stack silk or add the ordinary blindness row.");
        Check(fixture.Battle.Combat.Enemies.All(creature => creature.Monster is not AllMatters.Monsters.FungusBeast),
            "A hunted Journey elite combat never appends the native FungusBeast reinforcement.");
    }

    private static async Task EventCombatIdentityAndOpening(string path)
    {
        using var scope = JourneyScope.Load(path);
        var parent = ModelDb.GetById<EventModel>(ModelDb.GetId(scope.Type(EventType)));
        var encounter = ModelDb.GetById<EncounterModel>(ModelDb.GetId(scope.Type(EventEncounterType))).ToMutable();
        using var fixture = new BattleFixture(scope.NewAct(), true, JigsawRoom.Unknown, encounter, 2,
            eventParent: parent, seed: "JOURNEY_EVENT_OPENING");
        var room = fixture.Room;
        Check(room.ParentEventId == parent.Id && room.ShouldResumeParentEventAfterCombat &&
            fixture.Run.BaseRoom is EventRoom eventRoom && eventRoom.CanonicalEvent.Id == parent.Id &&
            JigsawHuntingJourney.IsEventCombat(parent, room) &&
            !JigsawHuntingJourney.IsEventCombat(parent, new CombatRoom(
                ModelDb.GetById<EncounterModel>(ModelDb.GetId(scope.Type(EventEncounterType))).ToMutable(), fixture.Run)
            {
                ParentEventId = parent.Id,
                ShouldResumeParentEventAfterCombat = false
            }) &&
            JigsawEventCombatCheckpoint.CanCapture(room, out var session) &&
            ReferenceEquals(session, JigsawNativeSession.Current),
            "The hunted Journey event battle is recognized and captured through the embedded event checkpoint.");
        await Hook.BeforeCombatStart(fixture.Run, fixture.Battle.Combat);
        foreach (var player in fixture.Players)
        {
            Check(Blindness(player) == 2 && Silk(player) == 0,
                $"Journey event battle gives each player exactly two blindness and zero silk even though its " +
                $"encounter is Elite; player={player.NetId}, blindness={Blindness(player)}, silk={Silk(player)}.");
            var received = JourneyPowers(player);
            Check(received.Length == 1 && received[0].Power.GetType().FullName == BlindnessType && received[0].Amount == 2,
                "Native power history records one lantern blindness two per player in the event battle.");
        }
        await Hook.BeforeCombatStart(fixture.Run, fixture.Battle.Combat);
        foreach (var player in fixture.Players)
            Check(Blindness(player) == 2 && Silk(player) == 0,
                "Repeated event combat opening does not duplicate blindness or apply elite silk.");
        Check(fixture.Battle.Combat.Enemies.Count == 1 &&
            fixture.Battle.Combat.Enemies.All(creature => creature.Monster?.GetType().FullName == GreedyTomeType) &&
            fixture.Battle.Combat.Enemies.All(creature => creature.Monster is not AllMatters.Monsters.FungusBeast),
            "The Journey event battle contains only its native Greedy Tome without any FungusBeast reinforcement.");
    }

    private static async Task EventBattleCheckpointRestore(string path)
    {
        using var scope = JourneyScope.Load(path);
        using var atlases = HeadlessTestSetup.LoadAtlases("card_atlas", "relic_atlas", "ui_atlas", "compressed");
        using var events = HeadlessCombatInProgress.EnterEvent();
        var players = Enumerable.Range(1, 2).Select(id =>
            Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, (ulong)id)).ToArray();
        var native = RunState.CreateForTest(players, [ModelDb.Act<Hive>()], seed: "JOURNEY_EVENT_RESTORE");
        var manager = RunManager.Instance;
        var io = new MockGodotFileIo("journey-event-restore-memory-only");
        var saves = new RunSaveManager(84, io, new MigrationManager(io), forceSynchronous: true);
        var previousSave = JigsawNativeSaveHost.Save;
        var profile = new Harmony("AllMatters.Tests.JourneyEventProfile");
        var acts = (IList<ActModel>)native.Acts;
        var original = acts[0];
        NetHostGameService? host = null;
        NetClientGameService? client = null;
        NetHostGameService? restoreHost = null;
        LoadRunLobby? restoreLobby = null;
        try
        {
            JigsawNativeSaveHost.Save = room => saves.SaveRun(manager.ToSave(room), true);
            foreach (var method in new[] { AccessTools.Method(typeof(RunManager), nameof(RunManager.WriteReplay)),
                AccessTools.Method(typeof(SaveManager), nameof(SaveManager.SaveProgressFile)),
                AccessTools.Method(typeof(SaveManager), nameof(SaveManager.UpdateProgressAfterCombatWon)) })
                profile.Patch(method, prefix: new HarmonyMethod(typeof(JigsawHuntingJourneyTests), nameof(SkipProfile)));
            profile.Patch(AccessTools.Method(typeof(CombatManager), nameof(CombatManager.AfterCombatRoomLoaded)),
                prefix: new HarmonyMethod(typeof(JigsawHuntingJourneyTests), nameof(SkipAfterCombatLoaded)));

            var owners = await JigsawHuntingGraveyardTests.ConnectOwners();
            var connectedHost = owners.Host;
            var connectedClient = owners.Client;
            host = connectedHost;
            client = connectedClient;
            manager.SetUpTest(native, connectedHost);
            manager.CombatReplayWriter.IsEnabled = false;
            LocalContext.NetId = connectedHost.NetId;
            acts[0] = scope.NewAct();
            var parent = ModelDb.GetById<EventModel>(ModelDb.GetId(scope.Type(EventType)));
            var encounter = ModelDb.GetById<EncounterModel>(ModelDb.GetId(scope.Type(EventEncounterType)));
            var rooms = new RoomSet();
            rooms.events.Add(parent);
            rooms.normalEncounters.Add(encounter);
            rooms.eliteEncounters.Add(ModelDb.AllEncounters.First(model => model.RoomType == RoomType.Elite));
            rooms.Boss = ModelDb.AllEncounters.First(model => model.RoomType == RoomType.Boss);
            AccessTools.Field(typeof(ActModel), "_rooms").SetValue(acts[0], rooms);
            await manager.GenerateMap();
            native.AddVisitedMapCoord(native.Map.StartingMapPoint.coord);
            native.AppendToMapPointHistory(MapPointType.Unknown, RoomType.Event, parent.Id);
            var map = JourneyRoot(native, true, players.Select(player => player.NetId), JigsawRoom.Unknown);
            JigsawCheckpoint.Capture(native, map);
            JigsawNativeSession.Restore(native);
            await manager.EnterRoom(new EventRoom(parent));
            var synchronizer = manager.EventSynchronizer;
            Check(native.CurrentRoom is EventRoom && synchronizer.Events.Count() == 2 &&
                synchronizer.Events.All(model => model.GetType().FullName == EventType),
                "The two-owner ThingsMisfiledCatalog event opens one shared event model per player.");
            var localEvent = synchronizer.GetLocalEvent();
            int optionIndex = localEvent.CurrentOptions.ToList().FindIndex(option => option.TextKey.EndsWith(".RAID_SHELF"));
            Check(optionIndex >= 0, "The real ThingsMisfiledCatalog event offers the raid shelf fight option.");
            var chooseShared = AccessTools.Method(typeof(EventSynchronizer), "ChooseOptionForSharedEvent", [typeof(uint)]);
            Check(chooseShared != null, "Native EventSynchronizer exposes its shared option execution entry.");
            chooseShared!.Invoke(synchronizer, [(uint)optionIndex]);
            await synchronizer.AwaitPendingOptionTasks();
            await Until(() => native.CurrentRoom is CombatRoom && JigsawEventCombatCheckpoint.HasPoint(native),
                "Both owners' shared raid option enters the embedded Greedy Tome battle and captures its checkpoint.");
            var battle = (CombatRoom)native.CurrentRoom!;
            Check(battle.Encounter.GetType().FullName == EventEncounterType &&
                battle.ParentEventId == parent.Id && battle.ShouldResumeParentEventAfterCombat &&
                battle.CombatState.Players.Select(player => player.NetId).Order()
                    .SequenceEqual(players.Select(player => player.NetId).Order()) &&
                battle.CombatState.Enemies.Count == 1 &&
                battle.CombatState.Enemies.All(creature => creature.Monster?.GetType().FullName == GreedyTomeType) &&
                battle.CombatState.Enemies.All(creature => creature.Monster is not AllMatters.Monsters.FungusBeast),
                "The accepted two-player event battle is the resuming Greedy Tome encounter with no FungusBeast.");
            await Hook.BeforeCombatStart(native, battle.CombatState);
            await Hook.BeforeCombatStart(native, battle.CombatState);
            foreach (var player in players)
                CheckJourneyEventBlindness(player, "The live two-player Journey event battle");
            CheckJourneyEventBattleEnemies(battle, "The live two-player Journey event battle");

            await JigsawNativeSaveHost.Save(null);
            var saved = saves.LoadMultiplayerRunSave();
            Check(saved.Success && saved.SaveData != null,
                "The active two-player Journey event battle save parses through native IO.");
            CombatManager.Instance.Reset(true);
            manager.CleanUp(false);
            if (connectedClient.IsConnected) connectedClient.Disconnect(NetError.Quit);
            if (connectedHost.IsConnected) connectedHost.Disconnect(NetError.Quit);
            host = null;
            client = null;

#if STS2_PUBLIC
            var nextHost = new NetHostGameService();
#else
            var nextHost = new NetHostGameService(PeerVersionInfo.LocalDefault());
#endif
            restoreHost = nextHost;
            using var socket = new System.Net.Sockets.UdpClient(0);
            ushort port = (ushort)((System.Net.IPEndPoint)socket.Client.LocalEndPoint!).Port;
            socket.Close();
            Check(!nextHost.StartENetHost(port, 2).HasValue, "The restore host starts its native ENet service.");
            var nextLobby = new LoadRunLobby(nextHost, new JourneyLoadListener(), saved.SaveData!);
            restoreLobby = nextLobby;
            nextLobby.AddLocalHostPlayer();
            var restored = RunState.FromSerializable(nextLobby.Run);
            await manager.SetUpSavedMultiplayer(restored, nextLobby);
            manager.CombatReplayWriter.IsEnabled = false;
            LocalContext.NetId = nextHost.NetId;
            await manager.GenerateMap();
            await manager.LoadIntoLatestMapCoord(null);
            Check(restored.CurrentRoomCount == 2 && restored.BaseRoom is EventRoom restoredParentRoom &&
                restoredParentRoom.CanonicalEvent.GetType().FullName == EventType &&
                restored.CurrentRoom is CombatRoom,
                "Native load rebuilds the two-owner Journey parent event and its accepted resuming child battle.");
            var restoredBattle = (CombatRoom)restored.CurrentRoom!;
            Check(restoredBattle.Encounter.GetType().FullName == EventEncounterType &&
                restoredBattle.ParentEventId == parent.Id && restoredBattle.ShouldResumeParentEventAfterCombat &&
                restoredBattle.CombatState.Players.Count == 2 &&
                restoredBattle.CombatState.Players.Select(player => player.NetId).Order()
                    .SequenceEqual(players.Select(player => player.NetId).Order()) &&
                restoredBattle.CombatState.Enemies.Count == 1 &&
                restoredBattle.CombatState.Enemies.All(creature => creature.Monster?.GetType().FullName == GreedyTomeType) &&
                restoredBattle.CombatState.Enemies.All(creature => creature.Monster is not AllMatters.Monsters.FungusBeast),
                "The restored two-player Journey event battle keeps its resuming Greedy Tome encounter without FungusBeast.");
            var restoredEvents = manager.EventSynchronizer.Events.ToArray();
            Check(restoredEvents.Length == 2 &&
                restoredEvents.All(model => model.GetType().FullName == EventType && !model.IsFinished &&
                    model.CurrentOptions.Count == 1 && model.CurrentOptions.All(option => option.IsLocked) &&
                    model.CurrentOptions[0].TextKey.EndsWith(".pages.INITIAL.options.RAID_SHELF")),
                "Both restored Journey parent events expose only an inert raid option behind the accepted child battle.");
            foreach (var player in restored.Players)
                Check(Blindness(player) == 0 && Silk(player) == 0 && JourneyPowers(player).Length == 0,
                    "The checkpoint restores both players' pre-combat snapshot before the opening powers are delayed.");
            await Hook.BeforeCombatStart(restored, restoredBattle.CombatState);
            await Hook.BeforeCombatStart(restored, restoredBattle.CombatState);
            foreach (var player in restored.Players)
                CheckJourneyEventBlindness(player, "The restored two-player Journey event battle");
            CheckJourneyEventBattleEnemies(restoredBattle, "The restored two-player Journey event battle");
        }
        finally
        {
            profile.UnpatchAll(profile.Id);
            JigsawNativeSaveHost.Save = previousSave;
            acts[0] = original;
            if (restoreLobby != null) restoreLobby.CleanUp(disconnectSession: false);
            if (manager.DebugOnlyGetState() != null) manager.CleanUp(false);
            JigsawNativeSession.Current?.Close();
            CombatManager.Instance.Reset(true);
            if (restoreHost?.IsConnected == true) restoreHost.Disconnect(NetError.Quit);
            if (client?.IsConnected == true) client.Disconnect(NetError.Quit);
            if (host?.IsConnected == true) host.Disconnect(NetError.Quit);
        }
    }

    private static async Task Boundaries(string path)
    {
        using var scope = JourneyScope.Load(path);
        using (var fixture = new BattleFixture(scope.NewAct(), true, JigsawRoom.Boss,
            ModelDb.AllEncounters.First(model => model.RoomType == RoomType.Boss).ToMutable(), 2,
            seed: "JOURNEY_BOUNDARY_BOSS"))
        {
            await Hook.BeforeCombatStart(fixture.Run, fixture.Battle.Combat);
            foreach (var player in fixture.Players)
                Check(Blindness(player) == 0 && Silk(player) == 0,
                    "A hunted Journey Boss battle receives neither blindness nor silk thread.");
        }
        using (var fixture = new BattleFixture(scope.NewAct(), false, JigsawRoom.Combat,
            ModelDb.Encounter<SpinyToadNormal>().ToMutable(), 2, seed: "JOURNEY_BOUNDARY_UNHUNTED"))
        {
            Check(!JigsawHuntingNative.RootIsHunted(fixture.Players[0]),
                "An unhunted Journey root is not hunted.");
            await Hook.BeforeCombatStart(fixture.Run, fixture.Battle.Combat);
            foreach (var player in fixture.Players)
                Check(Blindness(player) == 0 && Silk(player) == 0,
                    "A non-hunted Journey combat receives neither blindness nor silk thread.");
        }
        foreach (var node in new[] { JigsawRoom.Combat, JigsawRoom.Elite })
        using (var fixture = new BattleFixture(MutableAct(scope, DepthsType), true, node,
            node == JigsawRoom.Elite ? ModelDb.Encounter<EntomancerElite>().ToMutable()
                : ModelDb.Encounter<SpinyToadNormal>().ToMutable(), 2, seed: "JOURNEY_BOUNDARY_DEPTHS_" + node))
        {
            Check(!JigsawHuntingCombat.IsNativeActThreeReinforcement(fixture.Run),
                "ThingsDepths stays outside the native Act III FungusBeast reinforcement source.");
            await Hook.BeforeCombatStart(fixture.Run, fixture.Battle.Combat);
            foreach (var player in fixture.Players)
                Check(Blindness(player) == 0 && Silk(player) == 0,
                    $"ThingsDepths {node} receives neither Journey blindness nor silk thread.");
        }
        foreach (var act in new[] { ModelDb.Act<Hive>().ToMutable(), ModelDb.Act<Overgrowth>().ToMutable() })
        using (var fixture = new BattleFixture(act, true, JigsawRoom.Combat,
            ModelDb.Encounter<SpinyToadNormal>().ToMutable(), 2, seed: "JOURNEY_BOUNDARY_NATIVE_" + act.Id.Entry))
        {
            await Hook.BeforeCombatStart(fixture.Run, fixture.Battle.Combat);
            foreach (var player in fixture.Players)
                Check(Blindness(player) == 0 && Silk(player) == 0,
                    $"Vanilla act {act.Id.Entry} receives neither Journey blindness nor silk thread.");
        }
        var noCombat = ModelDb.GetById<EventModel>(ModelDb.GetId(scope.Type(NoCombatEventType)));
        using (var fixture = new BattleFixture(scope.NewAct(), true, JigsawRoom.Unknown,
            ModelDb.Encounter<SpinyToadNormal>().ToMutable(), 2, eventParent: noCombat,
            seed: "JOURNEY_BOUNDARY_NO_COMBAT_EVENT"))
        {
            Check(!JigsawHuntingJourney.IsEventCombat(noCombat, fixture.Room) &&
                !JigsawHuntingJourney.IsJourneyEvent(noCombat) &&
                !JigsawEventCombatCheckpoint.CanCapture(fixture.Room, out _),
                "A Journey event without combat is not an accepted event battle checkpoint.");
            await Hook.BeforeCombatStart(fixture.Run, fixture.Battle.Combat);
            foreach (var player in fixture.Players)
                Check(Blindness(player) == 0 && Silk(player) == 0,
                    "A Journey event without combat receives no combat opening powers.");
        }
        var plainPlayer = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var plainRun = RunState.CreateForTest([plainPlayer], [ModelDb.Act<Hive>()], seed: "JOURNEY_BOUNDARY_PLAIN");
        ((IList<ActModel>)plainRun.Acts)[0] = scope.NewAct();
        using (var battle = new HeadlessTestSetup.EncounterCombatScope(plainRun,
            ModelDb.Encounter<SpinyToadNormal>().ToMutable()))
        {
            plainRun.PushRoom(new CombatRoom(battle.Combat));
            await Hook.BeforeCombatStart(plainRun, battle.Combat);
            Check(Blindness(plainPlayer) == 0 && Silk(plainPlayer) == 0,
                "A Journey act outside Jigsaw mode receives neither blindness nor silk thread.");
        }
        var overgrowth = plainRunForAct(ModelDb.Act<Overgrowth>().ToMutable(), "JOURNEY_BOUNDARY_OVERGROWTH");
        Check(JigsawHuntingCombat.IsNativeActThreeReinforcement(overgrowth),
            "Overgrowth remains part of the native Act III reinforcement source.");
        var underdocks = plainRunForAct(ModelDb.Act<Underdocks>().ToMutable(), "JOURNEY_BOUNDARY_UNDERDOCKS");
        Check(JigsawHuntingCombat.IsNativeActThreeReinforcement(underdocks),
            "Underdocks remains part of the native Act III reinforcement source.");
        var glory = plainRunForAct(ModelDb.Act<Glory>().ToMutable(), "JOURNEY_BOUNDARY_GLORY");
        Check(JigsawHuntingCombat.IsNativeActThreeReinforcement(glory),
            "Glory remains part of the native Act III reinforcement source.");
    }

    private static RunState plainRunForAct(ActModel act, string seed)
    {
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var run = RunState.CreateForTest([player], [ModelDb.Act<Hive>()], seed: seed);
        ((IList<ActModel>)run.Acts)[0] = act;
        return run;
    }

    private static ActModel MutableAct(JourneyScope scope, string typeName) =>
        ModelDb.GetById<ActModel>(ModelDb.GetId(scope.Type(typeName))).ToMutable();

    private static int Blindness(Player player) => PowerAmount(player, BlindnessType);

    private static int Silk(Player player) => PowerAmount(player, SilkType);

    private static int PowerAmount(Player player, string typeName) =>
        player.Creature.Powers.Where(power => power.GetType().FullName == typeName).Sum(power => power.Amount);

    private static PowerReceivedEntry[] JourneyPowers(Player player) => CombatManager.Instance.History.Entries
        .OfType<PowerReceivedEntry>()
        .Where(entry => ReferenceEquals(entry.Actor, player.Creature) &&
            entry.Power.GetType().FullName is BlindnessType or SilkType)
        .ToArray();

    private static void CheckJourneyEventBlindness(Player player, string stage)
    {
        var received = JourneyPowers(player);
        Check(Blindness(player) == 2 && Silk(player) == 0,
            $"{stage} gives player {player.NetId} exactly two blindness and zero silk; " +
            $"actual blindness={Blindness(player)}, silk={Silk(player)}.");
        Check(received is [{ Power: var applied, Amount: 2m }] &&
            applied.GetType().FullName == BlindnessType,
            $"{stage} records exactly one blindness two power application for player {player.NetId}; " +
            $"actual entries={string.Join(",", received.Select(entry => $"{entry.Power.GetType().FullName}:{entry.Amount}"))}.");
    }

    private static void CheckJourneyEventBattleEnemies(CombatRoom battle, string stage)
    {
        Check(battle.CombatState.Enemies.Count == 1 &&
            battle.CombatState.Enemies.All(creature => creature.Monster?.GetType().FullName == GreedyTomeType) &&
            battle.CombatState.Enemies.All(creature => creature.Monster is not AllMatters.Monsters.FungusBeast),
            $"{stage} keeps only the native Greedy Tome and never adds a FungusBeast.");
    }

    private static bool SkipProfile() => false;

    private static bool SkipAfterCombatLoaded() => false;

    private static async Task Until(Func<bool> condition, string message)
    {
        var tree = (Godot.SceneTree)Godot.Engine.GetMainLoop();
        for (int frame = 0; frame < 120 && !condition(); frame++)
            await tree.ToSignal(tree, Godot.SceneTree.SignalName.ProcessFrame);
        Check(condition(), message);
    }

    private static JigsawRun JourneyRoot(RunState run, bool hunted, IEnumerable<ulong> players, JigsawRoom targetRoom)
    {
        JigsawRun map;
        if (JigsawJourneyBosses.IsJourney(run))
        {
            var act = run.Acts[run.CurrentActIndex];
            if (AccessTools.Field(typeof(ActModel), "_rooms").GetValue(act) == null)
                AccessTools.Field(typeof(ActModel), "_rooms").SetValue(act, new RoomSet());
            var rooms = (RoomSet)AccessTools.Field(typeof(ActModel), "_rooms").GetValue(act)!;
            var bosses = ModelDb.AllEncounters.Where(model => model.RoomType == RoomType.Boss).Take(2).ToArray();
            if (AccessTools.Field(typeof(RoomSet), "_boss").GetValue(rooms) == null)
                rooms.Boss = bosses[0];
            rooms.SecondBoss ??= bosses.Length > 1 ? bosses[1] : bosses[0];
            var order = JigsawJourneyBosses.Order(run);
            map = JigsawRun.CreateForAct(null, 75, 15, doubleBoss: true, players: players,
                firstEncounters: [order[0].Id.Entry], secondEncounters: [order[1].Id.Entry],
                journey: true, journeyHighAscension: run.AscensionLevel >= 10);
        }
        else
        {
            map = JigsawRun.Create(75, players: players);
        }
        foreach (ulong player in map.ActivePlayers)
            Ok(map.ChooseEnd(player, EndChoice.Automatic));
        Ok(map.FinishAutomatic(map.AutomaticOperation!, JigsawAutomatic.Solve(map, 0)));
        foreach (ulong player in map.ActivePlayers)
            Ok(map.CompleteAncient(player));
        foreach (ulong player in map.ActivePlayers)
            Ok(map.Continue(player));
        Ok(map.SetRemainingSteps(hunted ? 0 : 100));
        var previous = new Dictionary<int, int> { [0] = -1 };
        var queue = new Queue<int>();
        queue.Enqueue(0);
        while (queue.TryDequeue(out int current))
            foreach (var edge in map.Edges.Where(edge => edge.Touches(current)))
            {
                int next = edge.First == current ? edge.Second : edge.First;
                if ((map.Nodes.Single(node => node.Id == next).Room == targetRoom ||
                     map.Nodes.Single(node => node.Id == next).Room is not (JigsawRoom.Boss or JigsawRoom.SecondBoss)) &&
                    previous.TryAdd(next, current))
                    queue.Enqueue(next);
            }
        int target = map.Nodes.First(node => node.Room == targetRoom && previous.ContainsKey(node.Id)).Id;
        var path = new List<int>();
        for (int node = target; node != 0; node = previous[node])
            path.Add(node);
        path.Reverse();
        foreach (int node in path)
        {
            var entry = map.BeginEnter(node)!;
            Ok(map.ConfirmEnter(entry.Id));
            if (node != target)
                Ok(map.CompleteRoom(entry.Id));
        }
        Check(map.CurrentRoomHunted == hunted,
            $"The accepted Journey root establishes hunted={hunted} for {targetRoom}.");
        return map;
    }

    private static void Ok(JigsawResult result) => Check(result.Success, result.Reason);

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    private sealed class JourneyLoadListener : ILoadRunLobbyListener
    {
#if STS2_PUBLIC
        public void PlayerConnected(ulong playerId) { }
#else
        public void PlayerConnected(LoadRunLobbyPlayer player) { }
#endif
        public void PlayerReadyChanged(ulong playerId) { }
        public void RemotePlayerDisconnected(ulong playerId) { }
        public void LocalPlayerDisconnected(NetErrorInfo info) { }
        public Task<bool> ShouldAllowRunToBegin() => Task.FromResult(true);
        public void BeginRun() => throw new InvalidOperationException("The test invokes saved multiplayer setup directly.");
    }

    private sealed class BattleFixture : IDisposable
    {
        internal Player[] Players { get; }
        internal RunState Run { get; }
        internal HeadlessTestSetup.EncounterCombatScope Battle { get; }
        internal CombatRoom Room => (CombatRoom)Run.CurrentRoom!;

        internal BattleFixture(ActModel act, bool hunted, JigsawRoom? rootRoom, EncounterModel encounter,
            int playerCount = 1, EventModel? eventParent = null, string seed = "JOURNEY_BATTLE")
        {
            Players = Enumerable.Range(1, playerCount).Select(id =>
                Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, (ulong)id)).ToArray();
            Run = RunState.CreateForTest([Players[0]], [ModelDb.Act<Hive>()], seed: seed);
            ((IList<ActModel>)Run.Acts)[0] = act;
            Battle = new HeadlessTestSetup.EncounterCombatScope(Run, encounter);
            try
            {
                foreach (var player in Players.Skip(1))
                {
                    player.RunState = Run;
                    Battle.Combat.AddPlayer(player);
                    player.ResetCombatState();
                }
                if (eventParent != null)
                {
                    Run.PushRoom(new EventRoom(eventParent));
                    Run.PushRoom(new CombatRoom(Battle.Combat)
                    {
                        ParentEventId = eventParent.Id,
                        ShouldResumeParentEventAfterCombat = true
                    });
                }
                else
                {
                    Run.PushRoom(new CombatRoom(Battle.Combat));
                }
                if (rootRoom != null)
                {
                    JigsawCheckpoint.Capture(Run, JourneyRoot(Run, hunted, [Players[0].NetId], rootRoom.Value));
                    JigsawNativeSession.Restore(Run);
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            JigsawNativeSession.TryGet(Run)?.Close();
            Battle.Dispose();
        }
    }

    private sealed class JourneyScope : IDisposable
    {
        private readonly List<Type> injected = [];
        private bool disposed;
        internal Assembly Assembly { get; }

        private JourneyScope(Assembly assembly) => Assembly = assembly;

        internal static JourneyScope Load(string path)
        {
            var context = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!;
            var assembly = context.Assemblies.FirstOrDefault(candidate => candidate.GetName().Name == "STS2_Things")
                ?? LoadImplementation(context, path);
            var scope = new JourneyScope(assembly);
            try
            {
                foreach (string name in InjectedTypes)
                {
                    var type = assembly.GetType(name, true)!;
                    if (!ModelDb.Contains(type))
                    {
                        ModelDb.Inject(type);
                        scope.injected.Add(type);
                    }
                }
                scope.AddEventKeys();
                return scope;
            }
            catch
            {
                scope.Dispose();
                throw;
            }
        }

        private static Assembly LoadImplementation(AssemblyLoadContext context, string path)
        {
            var bootstrap = context.LoadFromAssemblyPath(Path.GetFullPath(path));
            using var stream = bootstrap.GetManifestResourceStream("STS2_Things.Implementations.v115.0.dll")
                ?? throw new MissingManifestResourceException(
                    "STS2_Things.dll must embed its v115.0 implementation assembly.");
            return context.LoadFromStream(stream);
        }

        private void AddEventKeys()
        {
            string entry = ModelDb.GetId(Type(EventType)).Entry;
            var table = LocManager.Instance.GetTable("events");
            var translations = (Dictionary<string, string>)typeof(LocTable)
                .GetField("_translations", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(table)!;
            foreach (string key in new[]
            {
                entry + ".pages.INITIAL.description",
                entry + ".pages.INITIAL.options.RAID_SHELF.title",
                entry + ".pages.INITIAL.options.RAID_SHELF.description",
                entry + ".pages.INITIAL.options.SIGN_DEBT.title",
                entry + ".pages.INITIAL.options.SIGN_DEBT.description",
                entry + ".pages.VICTORY.description",
                entry + ".pages.VICTORY.options.TEAR_OUT_PAGE.title",
                entry + ".pages.VICTORY.options.TEAR_OUT_PAGE.description",
                entry + ".pages.VICTORY.options.LEAVE_AFTER.title",
                entry + ".pages.VICTORY.options.LEAVE_AFTER.description",
            })
                translations.TryAdd(key, key);
        }

        internal ActModel NewAct() => MutableAct(this, ActType);

        internal Type Type(string name) => Assembly.GetType(name, true)!;

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            foreach (var type in injected)
                ModelDb.Remove(type);
            injected.Clear();
        }
    }
}
