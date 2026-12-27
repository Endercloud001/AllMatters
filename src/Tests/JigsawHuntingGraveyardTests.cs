using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using AllMatters.Monsters;
using AllMatters.Jigsaw;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.RelicPools;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Game.PeerInput;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Transport.ENet;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;
using MegaCrit.Sts2.Core.Saves.Migrations;
using MegaCrit.Sts2.Core.Saves.Test;
using MegaCrit.Sts2.Core.Unlocks;
using MegaCrit.Sts2.Core.ValueProps;

internal static class JigsawHuntingGraveyardTests
{
    internal const string GraveyardAct = "Graveyard.Core.Acts.Graveyard";
    internal const string LightLantern = "Graveyard.Core.Monsters.GyLanternGhost";
    internal const string StoneMuncher = "Graveyard.Core.Events.GyStoneMuncher";
    internal const string ZombiesEncounter = "Graveyard.Core.Monsters.GyZombiesEvent";
    private const string NamelessCoffin = "Graveyard.Core.Events.GyNamelessCoffin";
    private const string CoffinEncounter = "Graveyard.Core.Monsters.GyCoffinGhostNormal";
    internal static readonly string[] CandidateTypes =
    [
        "Graveyard.Core.Monsters.GyGraveMistSmall",
        LightLantern,
        "Graveyard.Core.Monsters.GyBoneCrow",
        "Graveyard.Core.Monsters.GyPaperDoll",
        "Graveyard.Core.Monsters.GyTwinDark",
        "Graveyard.Core.Monsters.GyTwinMourner",
        "Graveyard.Core.Monsters.GyPallbearer",
    ];
    private static readonly string[] InjectedTypes =
    [
        GraveyardAct,
        .. CandidateTypes,
        "Graveyard.Core.Monsters.GyPossessedPower",
        "Graveyard.Core.Monsters.GyFuneralBondPower",
        CoffinEncounter,
        "Graveyard.Core.Monsters.GyCoffinGhost",
        "Graveyard.Core.Monsters.GyRoseWidowElite",
        "Graveyard.Core.Monsters.GyRoseWidow",
        "Graveyard.Core.Monsters.GyKeeningPower",
        "Graveyard.Core.Monsters.GyLanternWispsNormal",
        "Graveyard.Core.Monsters.GyLanternWisp",
        "Graveyard.Core.Monsters.GyVigilWardPower",
        StoneMuncher,
        NamelessCoffin,
#if !STS2_PUBLIC
        "Graveyard.Core.Items.GyDormant",
#endif
        ZombiesEncounter,
        "Graveyard.Core.Monsters.GyBucketZombie",
        "Graveyard.Core.Monsters.GyConeZombie",
        "Graveyard.Core.Souls.GraveyardSoulState",
        "Graveyard.Core.Souls.GyRequiemLedger",
        "Graveyard.Core.Souls.GySoulJar",
    ];
    private static readonly HashSet<string> mountedPacks = new(StringComparer.OrdinalIgnoreCase);

    // GraveyardMod registers both relics in EventRelicPool before normal game startup.
    // The headless host has already cached its membership when this optional DLL loads.
    private static void IncludeGraveyardRelics(RelicPoolModel __instance, ref HashSet<ModelId> __result)
    {
        if (__instance is EventRelicPool)
            __result = new HashSet<ModelId>(__result)
            {
                new ModelId("RELIC", "GY_REQUIEM_LEDGER"),
                new ModelId("RELIC", "GY_SOUL_JAR")
            };
    }

    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        yield return ("Jigsaw hunting Graveyard mist reinforcement keeps split clearance", MistReinforcementGap);
        if (System.Environment.GetEnvironmentVariable("ALLMATTERS_GRAVEYARD_DLL") is { Length: > 0 } path)
        {
            yield return ("Jigsaw hunting Graveyard ordinary combat appends one synchronized pool monster and counts its kill",
                () => Ordinary(path));
            yield return ("Jigsaw hunting Graveyard pool covers all seven synchronized monsters and lightweight lantern health",
                () => PoolCoverage(path));
#if !STS2_PUBLIC
            yield return ("Jigsaw hunting Graveyard lightweight lantern ghost opens with eight shell at base and ascension health",
                () => LightLanternOpening(path));
#endif
            yield return ("Jigsaw hunting Graveyard elite and scene encounters use the matching addition slot",
                () => EliteAndSceneSlots(path));
            yield return ("Jigsaw hunting Graveyard boundaries preserve Boss safe non-Jigsaw and vanilla battles",
                () => Boundaries(path));
            yield return ("Jigsaw hunting Graveyard event recovery rejects wrong model categories and crossed encounters",
                () => EventIdentity(path));
#if !STS2_PUBLIC
            yield return ("Jigsaw hunting Graveyard Stone Muncher event recovery and terminal victory rewards",
                () => EventBattle(path, coffin: false));
            yield return ("Jigsaw hunting Graveyard Nameless Coffin loot event recovery and terminal victory rewards",
                () => EventBattle(path, coffin: true));
#endif
            yield return ("Jigsaw hunting Graveyard two same-seed single-player runs derive the same single addition",
                () => SameSeedRuns(path));
        }
    }

    private static Task MistReinforcementGap()
    {
        Check(JigsawHuntingCombat.GraveMistGap(new Vector2(400, 0), new Vector2(80, 0)) >= 320f,
            "A reinforcement 320 pixels from Grave Mist clears both split children.");
        Check(JigsawHuntingCombat.GraveMistGap(new Vector2(400, 0), new Vector2(100, 0)) < 320f,
            "A closer reinforcement remains detectable for corrective placement.");
        var encounter = ModelDb.AllEncounters.First().ToMutable();
        var recorded = ModelDb.Monster<FungusBeast>().ToMutable();
        var native = ModelDb.Monster<FungusBeast>().ToMutable();
        JigsawHuntingCombat.RecordGraveyardAddition(encounter, recorded);
        Check(JigsawHuntingCombat.IsRecordedGraveyardAddition(encounter, recorded) &&
            !JigsawHuntingCombat.IsRecordedGraveyardAddition(encounter, native),
            "Only the exact recorded Grave Mist reinforcement instance is eligible for movement.");
        return Task.CompletedTask;
    }

    private static Task PoolCoverage(string path)
    {
        using var graveyard = GraveyardScope.Load(path);
        using var eventScope = HeadlessCombatInProgress.EnterEvent();
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var native = RunState.CreateForTest([player], acts: [ModelDb.Act<Overgrowth>()], seed: "HUNTING140_POOL");
        var manager = RunManager.Instance;
        manager.SetUpTest(native, new NetSingleplayerGameService());
        manager.CombatReplayWriter.IsEnabled = false;
        LocalContext.NetId = 1;
        var acts = (IList<ActModel>)native.Acts;
        var original = acts[0];
        try
        {
            acts[0] = graveyard.NewAct();
            var map = Root(true, JigsawRoom.Combat);
            JigsawCheckpoint.Capture(native, map);
            JigsawNativeSession.Restore(native);
            var encounterType = graveyard.Type("Graveyard.Core.Monsters.GyCoffinGhostNormal");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int floor = 0; floor < 200 && seen.Count < CandidateTypes.Length; floor++)
            {
                native.AppendToMapPointHistory(MapPointType.Monster, RoomType.Monster, null);
                var encounter = ((EncounterModel)ModelDb.GetByIdOrNull<EncounterModel>(
                    ModelDb.GetId(encounterType))!).ToMutable();
                encounter.GenerateMonstersWithSlots(native);
                var added = encounter.MonstersWithSlots.Select(pair => pair.Item1)
                    .Where(monster => CandidateTypes.Contains(monster.GetType().FullName)).ToArray();
                Check(encounter.MonstersWithSlots.Count == 2 && added.Length == 1,
                    $"Floor {floor} must append exactly one pool monster to the base encounter.");
                string name = added[0].GetType().FullName!;
                seen.Add(name);
                Check(encounter.MonstersWithSlots[^1].Item2 == null && !encounter.HasScene && JigsawHuntingCombat.HasLayout(encounter),
                    "A scene-less Graveyard encounter marks the added model for layout without inventing a slot.");
                if (name == LightLantern)
                {
                    Check(WithCrow(added[0]), "The pooled lightweight lantern ghost must enable WithCrow.");
                    Check(added[0].MinInitialHp == 21 && added[0].MaxInitialHp == 22,
                        "Base ascension lightweight lantern ghost keeps Tough 21-22 HP.");
                }
            }
            Check(seen.SetEquals(CandidateTypes),
                $"The synchronized encounter RNG must reach all seven monsters; seen={string.Join(",", seen)}.");
            var heavyLantern = (MonsterModel)ModelDb.GetByIdOrNull<MonsterModel>(
                ModelDb.GetId(graveyard.Type(LightLantern)))!;
            Check(!WithCrow(heavyLantern) && heavyLantern.MinInitialHp == 34 && heavyLantern.MaxInitialHp == 38,
                "The canonical heavy lantern ghost keeps its original Tough 34-38 HP.");
        }
        finally
        {
            acts[0] = original;
            CombatManager.Instance.Reset(true);
            manager.CleanUp(false);
        }
        return Task.CompletedTask;
    }

    internal static async Task<(NetHostGameService Host, NetClientGameService Client)> ConnectOwners()
    {
        NetHostGameService? host = null;
        NetClientGameService? client = null;
        try
        {
            MegaCrit.Sts2.Core.Multiplayer.Serialization.MessageTypes.Initialize();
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
            Check(!host.StartENetHost(port, 1).HasValue, "The two native owners authenticate on a loopback host.");
            host.ClientConnected += id => host.SetPeerReadyForBroadcasting(id);
            var transport = new ENetClient(client);
            client.Initialize(transport, PlatformType.None);
            client.RegisterMessageHandler<InitialGameInfoMessage>((_, _) => { });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var connect = transport.ConnectToHost(2, "127.0.0.1", port, timeout.Token);
            var tree = (SceneTree)Engine.GetMainLoop();
            while (!timeout.IsCancellationRequested && (!connect.IsCompleted || host.ConnectedPeers.Count != 1 || !client.IsConnected))
            {
                host.Update();
                client.Update();
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            }
            Check(!timeout.IsCancellationRequested && !(await connect).HasValue &&
                host.NetId == 1 && host.ConnectedPeers.Single().peerId == 2, "Both original native owners are connected.");
            return (host, client);
        }
        catch
        {
            if (client?.IsConnected == true) client.Disconnect(NetError.Quit);
            if (host?.IsConnected == true) host.Disconnect(NetError.Quit);
            throw;
        }
    }

    private static async Task LightLanternOpening(string path)
    {
        using var graveyard = GraveyardScope.Load(path);
        using var atlases = HeadlessTestSetup.LoadAtlases("card_atlas", "relic_atlas", "ui_atlas", "compressed");
        foreach (var (ascension, count) in new[] { (0, 1), (8, 1), (0, 2) })
        {
            using var eventScope = HeadlessCombatInProgress.EnterEvent();
            var players = Enumerable.Range(1, count).Select(id =>
                Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, (ulong)id)).ToArray();
            var native = RunState.CreateForTest(players, acts: [ModelDb.Act<Overgrowth>()],
                ascensionLevel: ascension, seed: "HUNTING140_LIGHT_LANTERN_" + ascension);
            var manager = RunManager.Instance;
            NetHostGameService? host = null;
            NetClientGameService? client = null;
            var acts = (IList<ActModel>)native.Acts;
            var original = acts[0];
            try
            {
                if (count > 1) (host, client) = await ConnectOwners();
                manager.SetUpTest(native, host is null ? new NetSingleplayerGameService() : host);
                manager.CombatReplayWriter.IsEnabled = false;
                LocalContext.NetId = 1;
                acts[0] = graveyard.NewAct();
                var map = Root(true, JigsawRoom.Combat, count);
                JigsawCheckpoint.Capture(native, map);
                JigsawNativeSession.Restore(native);
                var encounterType = graveyard.Type("Graveyard.Core.Monsters.GyCoffinGhostNormal");
                var encounter = ((EncounterModel)ModelDb.GetByIdOrNull<EncounterModel>(
                    ModelDb.GetId(encounterType))!).ToMutable();
                SetEncounterRng(encounter, new Rng(SeedForFirstRoll(
                    Array.IndexOf(CandidateTypes, LightLantern), CandidateTypes.Length)));
                native.AppendToMapPointHistory(MapPointType.Monster, RoomType.Monster, encounter.Id);
                using var hooks = graveyard.SubscribeSoulHooks();
                await manager.EnterRoom(new CombatRoom(encounter, native));
                var room = (CombatRoom)native.CurrentRoom!;
                var enemy = room.CombatState.Enemies.Single(creature =>
                    creature.Monster?.GetType().FullName == LightLantern);
                await Until(() => enemy.Powers.Any(power =>
                    power.GetType().FullName == "Graveyard.Core.Monsters.GyPossessedPower"),
                    "The lightweight lantern ghost applies its opening shell power.");
                var shell = enemy.Powers.Single(power =>
                    power.GetType().FullName == "Graveyard.Core.Monsters.GyPossessedPower");
                int min = ascension >= 8 ? 23 : 21;
                int max = ascension >= 8 ? 25 : 22;
                decimal Scaled(int amount) => MegaCrit.Sts2.Core.Entities.Creatures.Creature.ScaleHpForMultiplayer(amount, encounter, count, native.CurrentActIndex);
                Check(WithCrow(enemy.Monster!) && enemy.Monster!.MinInitialHp == min &&
                    enemy.Monster.MaxInitialHp == max && enemy.MaxHp >= (int)Scaled(min) && enemy.MaxHp <= (int)Scaled(max) &&
                    enemy.CurrentHp == enemy.MaxHp && shell.Amount == Math.Round(Scaled(8)),
                    $"Ascension {ascension}, players {count}: expected native scaling of Tough HP and base shell 8; " +
                    $"hp={enemy.CurrentHp}/{enemy.MaxHp}, shell={shell.Amount}.");
                var heavy = (MonsterModel)ModelDb.GetByIdOrNull<MonsterModel>(
                    ModelDb.GetId(graveyard.Type(LightLantern)))!;
                int heavyMin = ascension >= 8 ? 37 : 34;
                int heavyMax = ascension >= 8 ? 41 : 38;
                Check(!WithCrow(heavy) && heavy.MinInitialHp == heavyMin && heavy.MaxInitialHp == heavyMax,
                    $"Ascension {ascension}: the canonical heavy lantern ghost keeps native Tough {heavyMin}-{heavyMax} HP.");
                await CreatureCmd.Kill(enemy, force: true);
                VerifyKill(graveyard, native, "GY_LANTERN_GHOST");
            }
            finally
            {
                acts[0] = original;
                CombatManager.Instance.Reset(true);
                manager.CleanUp(false);
                if (client?.IsConnected == true) client.Disconnect(NetError.Quit);
                if (host?.IsConnected == true) host.Disconnect(NetError.Quit);
            }
        }
    }

    private static async Task Ordinary(string path)
    {
        using var graveyard = GraveyardScope.Load(path);
        using var eventScope = HeadlessCombatInProgress.EnterEvent();
        await WithNative(graveyard, JigsawRoom.Combat, true, async native =>
        {
            var encounter = MutableEncounter(graveyard, "Graveyard.Core.Monsters.GyCoffinGhostNormal");
            SetEncounterRng(encounter, new Rng(SeedForFirstRoll(0, CandidateTypes.Length)));
            encounter.GenerateMonstersWithSlots(native);
            var added = Additions(encounter);
            Check(encounter.MonstersWithSlots.Count == 2 && added.Length == 1 &&
                added[0].GetType().FullName == CandidateTypes[0],
                $"Hunted Graveyard ordinary combat must append exactly one expected pool monster; count={encounter.MonstersWithSlots.Count}, added={added.Length}.");
            Check(encounter.MonstersWithSlots[^1].Item2 == null && !encounter.HasScene &&
                JigsawHuntingCombat.HasLayout(encounter),
                "A scene-less Graveyard encounter keeps its added monster unslotted without synthetic markers.");
            var combat = new CombatState(encounter, native) { RoundNumber = 1 };
            foreach (var player in native.Players)
            {
                combat.AddPlayer(player);
                player.ResetCombatState();
            }
            var creature = combat.CreateCreature(added[0], CombatSide.Enemy, null);
            combat.AddCreature(creature);
            Check(creature.SlotName == null, "The native scene-less addition keeps a null slot.");
            using var soulHooks = graveyard.SubscribeSoulHooks();
            await Hook.BeforeDeath(native, combat, creature);
            await Hook.BeforeDeath(native, combat, creature);
            VerifyKill(graveyard, native, "GY_GRAVE_MIST_SMALL");
        }, seed: "HUNTING140_ORDINARY");
    }

    private static void VerifyKill(GraveyardScope graveyard, RunState native, string entry)
    {
        var state = native.Modifiers.Single(modifier => modifier.GetType().FullName == "Graveyard.Core.Souls.GraveyardSoulState");
        foreach (var owner in native.Players)
        {
            int count = (int)AccessTools.Method(state.GetType(), "Count").Invoke(state, [owner.NetId])!;
            var register = (IReadOnlyList<string>)graveyard.Type("Graveyard.Core.Events.GyRunState")
                .GetMethod("Register")!.Invoke(null, [owner])!;
            Check(count == 1 && register.Count(item => item == entry) == 1,
                $"Owner {owner.NetId} must get one soul and one {entry} entry, got {count} and {string.Join(",", register)}.");
        }
    }

    private static async Task WithNative(GraveyardScope? graveyard, JigsawRoom? kind, bool hunted,
        Func<RunState, Task> test, int ascension = 0, string seed = "HUNTING140_NATIVE")
    {
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var native = RunState.CreateForTest([player], acts: [ModelDb.Act<Overgrowth>()],
            ascensionLevel: ascension, seed: seed);
        var manager = RunManager.Instance;
        manager.SetUpTest(native, new NetSingleplayerGameService());
        manager.CombatReplayWriter.IsEnabled = false;
        LocalContext.NetId = 1;
        var acts = (IList<ActModel>)native.Acts;
        var original = acts[0];
        try
        {
            if (graveyard != null)
                acts[0] = graveyard.NewAct();
            if (kind != null)
            {
                var map = Root(hunted, kind.Value);
                JigsawCheckpoint.Capture(native, map);
                JigsawNativeSession.Restore(native);
            }
            await test(native);
        }
        finally
        {
            acts[0] = original;
            CombatManager.Instance.Reset(true);
            manager.CleanUp(false);
        }
    }

    private static EncounterModel MutableEncounter(GraveyardScope graveyard, string name) =>
        ((EncounterModel)ModelDb.GetByIdOrNull<EncounterModel>(ModelDb.GetId(graveyard.Type(name)))!).ToMutable();

    private static MonsterModel[] Additions(EncounterModel encounter) =>
        encounter.MonstersWithSlots.Select(pair => pair.Item1)
            .Where(monster => CandidateTypes.Contains(monster.GetType().FullName)).ToArray();

    private static async Task EliteAndSceneSlots(string path)
    {
        using var graveyard = GraveyardScope.Load(path);
        using var eventScope = HeadlessCombatInProgress.EnterEvent();
        await WithNative(graveyard, JigsawRoom.Elite, true, native =>
        {
            var elite = MutableEncounter(graveyard, "Graveyard.Core.Monsters.GyRoseWidowElite");
            SetEncounterRng(elite, new Rng(SeedForFirstRoll(2, CandidateTypes.Length)));
            elite.GenerateMonstersWithSlots(native);
            var added = Additions(elite);
            Check(elite.MonstersWithSlots.Count == 2 && added.Length == 1 &&
                added[0].GetType().FullName == CandidateTypes[2] &&
                elite.MonstersWithSlots[^1].Item2 == null && !elite.HasScene && JigsawHuntingCombat.HasLayout(elite),
                "Hunted Graveyard elite battle appends one pool monster on the scene-less null slot.");
            var sceneEncounter = ModelDb.Encounter<AllMatters.Encounters.ColosseumFirstEncounter>().ToMutable();
            sceneEncounter.GenerateMonstersWithSlots(native);
            var sceneAdded = Additions(sceneEncounter);
            Check(sceneAdded.Length == 1 && sceneEncounter.HasScene &&
                sceneEncounter.MonstersWithSlots.Any(pair => pair.Item2 == JigsawHuntingCombat.AdditionSlot &&
                    CandidateTypes.Contains(pair.Item1.GetType().FullName)),
                "A scene-bearing encounter gives the added Graveyard monster the dedicated slot.");
            var scene = sceneEncounter.CreateScene();
            try
            {
                Check(scene.GetNodeOrNull<Marker2D>(JigsawHuntingCombat.AdditionSlot) is Marker2D &&
                    sceneEncounter.Slots.All(slot => scene.HasNode(slot)),
                    "Scene creation adds the real addition marker and keeps every original authored slot.");
            }
            finally
            {
                scene.Free();
            }
            return Task.CompletedTask;
        }, seed: "HUNTING140_ELITE");
    }

    private static async Task Boundaries(string path)
    {
        using var graveyard = GraveyardScope.Load(path);
        using var eventScope = HeadlessCombatInProgress.EnterEvent();
        await WithNative(graveyard, JigsawRoom.Boss, true, native =>
        {
            var boss = ModelDb.AllEncounters.First(model => model.RoomType == RoomType.Boss).ToMutable();
            boss.GenerateMonstersWithSlots(native);
            Check(boss.MonstersWithSlots.Count > 0 && Additions(boss).Length == 0 &&
                !JigsawHuntingCombat.HasLayout(boss),
                "A hunted Graveyard Boss node keeps its original roster without a reinforcement.");
            return Task.CompletedTask;
        }, seed: "HUNTING140_BOSS");
        await WithNative(graveyard, JigsawRoom.Combat, false, native =>
        {
            var encounter = MutableEncounter(graveyard, "Graveyard.Core.Monsters.GyCoffinGhostNormal");
            encounter.GenerateMonstersWithSlots(native);
            Check(encounter.MonstersWithSlots.Count == 1 && Additions(encounter).Length == 0 &&
                !JigsawHuntingCombat.HasLayout(encounter),
                "A safe Graveyard room adds nothing.");
            return Task.CompletedTask;
        }, seed: "HUNTING140_SAFE");
        await WithNative(graveyard, null, false, native =>
        {
            var encounter = MutableEncounter(graveyard, "Graveyard.Core.Monsters.GyCoffinGhostNormal");
            encounter.GenerateMonstersWithSlots(native);
            Check(encounter.MonstersWithSlots.Count == 1 && Additions(encounter).Length == 0 &&
                !JigsawHuntingCombat.HasLayout(encounter),
                "A non-Jigsaw Graveyard battle adds nothing.");
            return Task.CompletedTask;
        }, seed: "HUNTING140_NONJIGSAW");
        await WithNative(null, JigsawRoom.Combat, true, native =>
        {
            var encounter = ModelDb.AllEncounters.First(model => model.RoomType == RoomType.Monster).ToMutable();
            encounter.GenerateMonstersWithSlots(native);
            Check(encounter.MonstersWithSlots.Count(pair => pair.Item1 is AllMatters.Monsters.FungusBeast) == 1 &&
                Additions(encounter).Length == 0 && JigsawHuntingCombat.HasLayout(encounter),
                "A hunted vanilla act keeps only its original FungusBeast addition.");
            return Task.CompletedTask;
        }, seed: "HUNTING140_VANILLA");
    }

    private static Task EventIdentity(string path)
    {
        using var graveyard = GraveyardScope.Load(path);
        var stone = ModelDb.GetId(graveyard.Type(StoneMuncher));
        var zombies = ModelDb.GetId(graveyard.Type(ZombiesEncounter));
        var coffin = ModelDb.GetId(graveyard.Type(NamelessCoffin));
        var ghost = ModelDb.GetId(graveyard.Type(CoffinEncounter));
        Check(JigsawHuntingGraveyard.ResolveEventCombat(stone, zombies, false)?.Id == stone &&
            JigsawHuntingGraveyard.ResolveEventCombat(coffin, ghost, false)?.Id == coffin,
            "Both Graveyard events resolve only their terminal encounter.");
        Check(JigsawHuntingGraveyard.ResolveEventCombat(stone, ghost, false) == null &&
            JigsawHuntingGraveyard.ResolveEventCombat(coffin, zombies, false) == null &&
            JigsawHuntingGraveyard.ResolveEventCombat(ghost, coffin, false) == null &&
            JigsawHuntingGraveyard.ResolveEventCombat(coffin, stone, false) == null &&
            JigsawHuntingGraveyard.ResolveEventCombat(coffin, ghost, true) == null,
            "Crossed encounters, IDs with the wrong model category and resumable children are rejected.");
        return Task.CompletedTask;
    }

#if !STS2_PUBLIC
    private static readonly JsonSerializerOptions CompleteStateJson = new() { IncludeFields = true };

    private static async Task EventBattle(string path, bool coffin)
    {
        // Reproduce the broad suite's prior native relic lookup before installing the fixture.
        _ = EnergyIconHelper.GetPrefix(ModelDb.Relic<BurningBlood>());
        using var graveyard = GraveyardScope.Load(path);
        using var atlases = HeadlessTestSetup.LoadAtlases("card_atlas", "relic_atlas", "ui_atlas", "compressed");
        using var events = HeadlessCombatInProgress.EnterEvent();
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var native = RunState.CreateForTest([player], acts: [ModelDb.Act<Overgrowth>()],
            seed: coffin ? "HUNTING140_COFFIN" : "HUNTING140_EVENT");
        var manager = RunManager.Instance;
        manager.SetUpTest(native, new NetSingleplayerGameService());
        manager.CombatReplayWriter.IsEnabled = false;
        LocalContext.NetId = 1;
        var io = new MockGodotFileIo("hunting140-event-memory-only");
        var saves = new RunSaveManager(84, io, new MigrationManager(io), forceSynchronous: true);
        var previousSave = JigsawNativeSaveHost.Save;
        var profile = new Harmony("AllMatters.Tests.Hunting140EventProfile");
        var acts = (IList<ActModel>)native.Acts;
        var original = acts[0];
        try
        {
            JigsawNativeSaveHost.Save = room => saves.SaveRun(manager.ToSave(room), false);
            foreach (var method in new[] { AccessTools.Method(typeof(RunManager), nameof(RunManager.WriteReplay)),
                AccessTools.Method(typeof(SaveManager), nameof(SaveManager.SaveProgressFile)),
                AccessTools.Method(typeof(SaveManager), nameof(SaveManager.UpdateProgressAfterCombatWon)) })
                profile.Patch(method, prefix: new HarmonyMethod(typeof(JigsawHuntingGraveyardTests), nameof(SkipProfile)));
            acts[0] = graveyard.NewAct();
            var ledgerModel = ModelDb.GetById<RelicModel>(ModelDb.GetId(graveyard.Type("Graveyard.Core.Souls.GyRequiemLedger")));
            Check(ReferenceEquals(ledgerModel.Pool, ModelDb.RelicPool<EventRelicPool>()),
                "The late-loaded ledger resolves through the native event relic pool before event options are built.");
            string parentType = coffin ? NamelessCoffin : StoneMuncher;
            string encounterType = coffin ? CoffinEncounter : ZombiesEncounter;
            var parent = ModelDb.GetById<EventModel>(ModelDb.GetId(graveyard.Type(parentType)));
            var encounter = ModelDb.GetById<EncounterModel>(ModelDb.GetId(graveyard.Type(encounterType)));
            var rooms = new RoomSet();
            rooms.events.Add(parent);
            rooms.normalEncounters.Add(encounter);
            rooms.eliteEncounters.Add(ModelDb.AllEncounters.First(model => model.RoomType == RoomType.Elite));
            rooms.Boss = ModelDb.AllEncounters.First(model => model.RoomType == RoomType.Boss);
            AccessTools.Field(typeof(ActModel), "_rooms").SetValue(acts[0], rooms);
            await manager.GenerateMap();
            native.AddVisitedMapCoord(native.Map.StartingMapPoint.coord);
            native.AppendToMapPointHistory(MapPointType.Unknown, RoomType.Event, parent.Id);
            var map = Root(true, JigsawRoom.Unknown);
            JigsawCheckpoint.Capture(native, map);
            JigsawNativeSession.Restore(native);
            await manager.EnterRoom(new EventRoom(parent));
            var model = manager.EventSynchronizer.GetLocalEvent();
            string initialChoice = coffin ? ".LOOT" : ".LEAVE";
            Check(native.CurrentRoom is EventRoom && model.GetType().FullName == parentType,
                "The Graveyard parent opens before its encounter.");
            var runStateType = graveyard.Type("Graveyard.Core.Events.GyRunState");
            int LedgerHalves(Player owner) =>
                (int)runStateType.GetMethod("LedgerHalves")!.Invoke(null, [owner])!;
            if (coffin)
            {
                player.PopulateRelicGrabBagIfNecessary(native.Rng.UpFront);
                runStateType.GetMethod("AddLedger")!.Invoke(null, [player, 8]);
            }
            int ledgerStart = LedgerHalves(player);
            int relicCount = player.Relics.Count;
            string bagStart = JsonSerializer.Serialize(player.RelicGrabBag.ToSerializable(), CompleteStateJson);
            if (coffin)
            {
                uint seed = 0;
                while (new Rng(seed).NextFloat(1f) >= 0.35f)
                    seed++;
                AccessTools.Property(typeof(EventModel), nameof(EventModel.Rng)).SetValue(model, new Rng(seed));
            }
            string rngStart = EventRng(model);
            int optionIndex = model.CurrentOptions.ToList().FindIndex(option => option.TextKey.EndsWith(initialChoice));
            Check(optionIndex >= 0, $"The real Graveyard event offers {initialChoice}.");
            manager.EventSynchronizer.ChooseLocalOption(optionIndex);
            await manager.EventSynchronizer.AwaitPendingOptionTasks();
            Check(native.CurrentRoom is EventRoom && model.CurrentOptions.Single().TextKey.EndsWith(".FIGHT") &&
                !JigsawEventCombatCheckpoint.HasPoint(native),
                "Accepting the first event option reaches the fight page before creating any battle point.");
            if (coffin)
                Check(player.Relics.Count == relicCount + 1 && LedgerHalves(player) == ledgerStart - 2 &&
                    JsonSerializer.Serialize(player.RelicGrabBag.ToSerializable(), CompleteStateJson) != bagStart &&
                    EventRng(model) != rngStart,
                    "The 35% LOOT branch draws one relic, deducts two ledger halves and consumes event RNG.");
            int ledgerBefore = LedgerHalves(player);
            manager.EventSynchronizer.ChooseLocalOption(0);
            await Until(() => native.CurrentRoom is CombatRoom,
                "The Graveyard event fight enters its accepted encounter.");
            var battle = (CombatRoom)native.CurrentRoom!;
            var added = battle.CombatState.Enemies.Where(creature =>
                CandidateTypes.Contains(creature.Monster?.GetType().FullName)).ToArray();
            Check(battle.Encounter.GetType().FullName == encounterType &&
                battle.ParentEventId == parent.Id && !battle.ShouldResumeParentEventAfterCombat &&
                battle.CombatState.Enemies.Count == (coffin ? 2 : 3) && added.Length == 1 &&
                JigsawEventCombatCheckpoint.HasPoint(native),
                "The hunted Graveyard event battle appends one pool monster and captures its own checkpoint.");
            var session = JigsawNativeSession.Current!;
            var liveMap = session.Map!;
            int steps = liveMap.Steps;
            int remaining = liveMap.RemainingSteps;
            long entry = liveMap.CreateSave().NextEntry;
            int history = native.CurrentMapPointHistoryEntry!.Rooms.Count;
            string opening = JigsawHuntingCombatTests.Opening(battle);
            string playerBefore = JsonSerializer.Serialize(player.ToSerializable(), CompleteStateJson);
            string rngBefore = JsonSerializer.Serialize(native.Rng.ToSerializable(), CompleteStateJson);
            string sharedBagBefore = JsonSerializer.Serialize(native.SharedRelicGrabBag.ToSerializable(), CompleteStateJson);
            string eventRngBefore = EventRng(model);
            await CreatureCmd.Damage(new ThrowingPlayerChoiceContext(), native.Players[0].Creature,
                5, ValueProp.Unpowered, battle.CombatState.Enemies[0]);
            await PlayerCmd.GainGold(17, native.Players[0]);
            native.Rng.Niche.NextInt(100);
            await JigsawNativeSaveHost.Save(null);
            var saved = saves.LoadRunSave();
            Check(saved.Success && saved.SaveData != null, "The active Graveyard event battle save parses.");
            CombatManager.Instance.Reset(true);
            manager.CleanUp(false);
            var restored = RunState.FromSerializable(saved.SaveData!);
            await manager.SetUpSavedSingleplayer(restored, saved.SaveData!);
            LocalContext.NetId = 1;
            await manager.GenerateMap();
            await manager.LoadIntoLatestMapCoord(null);
            Check(restored.CurrentRoomCount == 2 && restored.BaseRoom is EventRoom baseEvent &&
                baseEvent.CanonicalEvent.GetType().FullName == parentType &&
                restored.CurrentRoom is CombatRoom restoredBattle &&
                restoredBattle.Encounter.GetType().FullName == encounterType,
                "Native reload rebuilds the Graveyard parent event and its accepted child battle stack.");
            Check(JsonSerializer.Serialize(restored.Players[0].ToSerializable(), CompleteStateJson) == playerBefore &&
                JsonSerializer.Serialize(restored.Rng.ToSerializable(), CompleteStateJson) == rngBefore &&
                JsonSerializer.Serialize(restored.SharedRelicGrabBag.ToSerializable(), CompleteStateJson) == sharedBagBefore &&
                LedgerHalves(restored.Players[0]) == ledgerBefore,
                $"Restore must retain the paid ledger and drawn relic. Ledger {ledgerBefore} -> {LedgerHalves(restored.Players[0])}, " +
                $"player equal={JsonSerializer.Serialize(restored.Players[0].ToSerializable(), CompleteStateJson) == playerBefore}, " +
                $"RNG equal={JsonSerializer.Serialize(restored.Rng.ToSerializable(), CompleteStateJson) == rngBefore}, " +
                $"shared bag equal={JsonSerializer.Serialize(restored.SharedRelicGrabBag.ToSerializable(), CompleteStateJson) == sharedBagBefore}.");
            Check(restored.CurrentMapPointHistoryEntry!.Rooms.Count == history &&
                JigsawNativeSession.Current!.Map!.Steps == steps &&
                JigsawNativeSession.Current.Map.RemainingSteps == remaining &&
                JigsawNativeSession.Current.Map.CreateSave().NextEntry == entry,
                "Restoring the event battle keeps exploration steps, budget, entry and history unchanged.");
            Check(JigsawHuntingCombatTests.Opening((CombatRoom)restored.CurrentRoom!) == opening &&
                EventRng(manager.EventSynchronizer.GetLocalEvent()) == eventRngBefore,
                "The same enemy opening and event RNG rebuild once without a second addition.");
            var resumedParent = manager.EventSynchronizer.GetLocalEvent();
            Check(resumedParent.GetType().FullName == parentType && !resumedParent.IsFinished &&
                resumedParent.CurrentOptions.Count == 1 && resumedParent.CurrentOptions.All(option => option.IsLocked) &&
                resumedParent.CurrentOptions[0].TextKey.EndsWith(coffin ? ".LOOT_FIGHT.options.FIGHT" : ".LEAVE.options.FIGHT"),
                "The restored parent event exposes only an inert fight page behind its accepted child battle.");
            await CheckVictoryRewards(manager, restored, saves, parent, encounter, history, steps, LedgerHalves);
        }
        finally
        {
            profile.UnpatchAll(profile.Id);
            JigsawNativeSaveHost.Save = previousSave;
            acts[0] = original;
            CombatManager.Instance.Reset(true);
            manager.CleanUp(false);
        }
    }

    private static async Task CheckVictoryRewards(RunManager manager, RunState restored, RunSaveManager saves,
        EventModel parent, EncounterModel encounter, int history, int steps, Func<Player, int> ledgerHalves)
    {
        using var cards = HeadlessNativeApi.UseSelector(new JigsawHuntingCombatTests.TakeCardReward());
        var offered = new List<RewardsSet>();
        var previousSelector = RewardsSet.testSelector;
        RewardsSet.testSelector = set =>
        {
            set.ThrowInTestIfRewardsNotTaken = false;
            offered.Add(set);
            return Task.CompletedTask;
        };
        try
        {
            var room = (CombatRoom)restored.CurrentRoom!;
            var combat = CombatManager.Instance;
            await CreatureCmd.Kill(room.CombatState.Enemies.ToArray(), force: true);
            if (!room.IsPreFinished)
                await (Task)AccessTools.Method(typeof(CombatManager), "EndCombatInternal", Type.EmptyTypes)
                    .Invoke(combat, null)!;
            var won = saves.LoadRunSave();
            Check(won.Success && won.SaveData?.PreFinishedRoom is { IsPreFinished: true } checkpoint &&
                checkpoint.ParentEventId == parent.Id && checkpoint.EncounterId == encounter.Id &&
                !checkpoint.ShouldResumeParentEvent && !JigsawEventCombatCheckpoint.HasPoint(restored),
                "Native victory saves the terminal child and clears the active battle point.");
            int ledger = ledgerHalves(restored.Players[0]);
            await room.OfferRoomEndRewards();
            await Until(() => offered.Count == 1, "The original native victory offers one reward set.");
            var originalReward = offered.Single();
            int expectedGold = originalReward.Rewards.OfType<GoldReward>().Single().Amount;
            manager.RewardsSetSynchronizer.SkipLocalRewardsSet();
            Check(originalReward.Rewards.All(reward => !reward.SuccessfullySelected),
                "The original reward offer is left unclaimed before reload.");

            combat.Reset(true);
            manager.CleanUp(false);
            var rewardRun = RunState.FromSerializable(won.SaveData!);
            await manager.SetUpSavedSingleplayer(rewardRun, won.SaveData!);
            manager.CombatReplayWriter.IsEnabled = false;
            LocalContext.NetId = 1;
            await manager.GenerateMap();
            await manager.LoadIntoLatestMapCoord(CombatRoom.FromSerializable(won.SaveData!.PreFinishedRoom!, rewardRun));
            await Until(() => offered.Count == 2, "Native victory reload offers one restored reward set.");
            var rewardRoom = (CombatRoom)rewardRun.CurrentRoom!;
            var rewardParent = manager.EventSynchronizer.GetLocalEvent();
            var owner = rewardRun.Players[0];
            var rewardMap = JigsawNativeSession.Current!.Map!;
            Check(rewardRun.CurrentRoomCount == 2 && rewardRoom.IsPreFinished &&
                rewardRoom.ParentEventId == parent.Id && rewardRoom.Encounter.Id == encounter.Id &&
                rewardParent.Id == parent.Id && rewardParent.IsFinished && rewardParent.CurrentOptions.Count == 0 &&
                ledgerHalves(owner) == ledger &&
                rewardRun.CurrentMapPointHistoryEntry!.Rooms.Count == history &&
                rewardMap.Steps == steps,
                "The restored rewards keep the accepted battle and leave the parent without executable choices.");

            int goldBefore = owner.Gold;
            var rewardSet = offered[1];
            var goldReward = rewardSet.Rewards.OfType<GoldReward>().Single();
            Check(goldReward.Amount == expectedGold && await manager.RewardsSetSynchronizer.SelectLocalReward(goldReward),
                "The restored native offer delivers the same gold reward.");
            manager.RewardsSetSynchronizer.SkipLocalRewardsSet();
            await HeadlessNativeApi.Proceed(manager);
            Check(goldReward.SuccessfullySelected && owner.Gold == goldBefore + expectedGold &&
                ledgerHalves(owner) == ledger && offered.Count == 2,
                "Claiming gold and leaving the terminal reward room credit the owner once.");
            await Until(() => rewardMap.CurrentNode == null, "Native Proceed completes the accepted Jigsaw root.");
            await JigsawNativeSaveHost.Save(null);
            var completed = saves.LoadRunSave();
            Check(completed.Success && completed.SaveData != null, "The completed root can be loaded after claiming.");
            combat.Reset(true);
            manager.CleanUp(false);
            var completedRun = RunState.FromSerializable(completed.SaveData!);
            await manager.SetUpSavedSingleplayer(completedRun, completed.SaveData!);
            LocalContext.NetId = 1;
            await manager.GenerateMap();
            await manager.LoadIntoLatestMapCoord(null);
            Check(completedRun.CurrentRoom is MapRoom && completedRun.Players[0].Gold == goldBefore + expectedGold &&
                ledgerHalves(completedRun.Players[0]) == ledger && offered.Count == 2 &&
                JigsawNativeSession.Current!.Map!.Steps == steps,
                "Reloading the completed root retains the claimed gold and opens the map without another reward set.");
        }
        finally
        {
            RewardsSet.testSelector = previousSelector;
        }
    }

    private static bool SkipProfile() => false;

    private static string EventRng(EventModel model) =>
        JsonSerializer.Serialize(model.Rng.ToSerializable(), CompleteStateJson);
#endif

    private static async Task SameSeedRuns(string path)
    {
        using var graveyard = GraveyardScope.Load(path);
        using var eventScope = HeadlessCombatInProgress.EnterEvent();
        string? expected = null;
        foreach (int attempt in new[] { 1, 2 })
            await WithNative(graveyard, JigsawRoom.Combat, true, native =>
            {
                var encounter = MutableEncounter(graveyard, "Graveyard.Core.Monsters.GyCoffinGhostNormal");
                encounter.GenerateMonstersWithSlots(native);
                var added = Additions(encounter);
                Check(encounter.MonstersWithSlots.Count == 2 && added.Length == 1,
                    $"Run {attempt} must append exactly one Graveyard pool monster.");
                string actual = added[0].GetType().FullName!;
                expected ??= actual;
                Check(actual == expected,
                    $"Same-seed runs must agree; run={attempt}, expected={expected}, actual={actual}.");
                return Task.CompletedTask;
            }, seed: "HUNTING140_PEERS");
    }

    internal static void SetEncounterRng(EncounterModel encounter, Rng rng) =>
        typeof(EncounterModel).GetField("_rng", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(encounter, rng);

    internal static bool WithCrow(MonsterModel monster) =>
        (bool)monster.GetType().GetProperty("WithCrow", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .GetValue(monster)!;

    private static async Task Until(Func<bool> condition, string message)
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        for (int frame = 0; frame < 120 && !condition(); frame++)
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        Check(condition(), message);
    }

    internal static uint SeedForFirstRoll(int wanted, int count)
    {
        for (uint seed = 0; seed < 100000; seed++)
            if (new Rng(seed).NextInt(count) == wanted)
                return seed;
        throw new InvalidOperationException($"No Rng seed produces first roll {wanted} of {count}.");
    }

    internal static JigsawRun Root(bool hunted, JigsawRoom kind, int count = 1)
    {
        ulong[] owners = count == 2 ? [1UL, 2UL] : [1UL];
        var map = JigsawRun.Create(75, players: owners);
        foreach (ulong id in owners) Ok(map.ChooseEnd(id, EndChoice.Automatic));
        Ok(map.FinishAutomatic(map.AutomaticOperation!, JigsawAutomatic.Solve(map, 0)));
        foreach (ulong id in owners) Ok(map.CompleteAncient(id));
        foreach (ulong id in owners) Ok(map.Continue(id));
        var previous = new Dictionary<int, int> { [0] = -1 };
        var pending = new Queue<int>();
        pending.Enqueue(0);
        while (pending.TryDequeue(out int current))
            foreach (var edge in map.Edges.Where(edge => edge.Touches(current)))
            {
                int next = edge.First == current ? edge.Second : edge.First;
                if ((map.Nodes.Single(node => node.Id == next).Room == kind ||
                     map.Nodes.Single(node => node.Id == next).Room is not (JigsawRoom.Boss or JigsawRoom.SecondBoss)) &&
                    previous.TryAdd(next, current)) pending.Enqueue(next);
            }
        int target = map.Nodes.First(node => node.Room == kind && previous.ContainsKey(node.Id)).Id;
        var path = new List<int>();
        for (int node = target; node != 0; node = previous[node]) path.Add(node);
        path.Reverse();
        Ok(map.SetRemainingSteps(hunted ? 0 : 100));
        foreach (int node in path)
        {
            var entry = map.BeginEnter(node)!;
            Ok(map.ConfirmEnter(entry.Id));
            if (node != target) Ok(map.CompleteRoom(entry.Id));
        }
        Check(map.CurrentRoomHunted == hunted, "Legal domain entry establishes the safe or hunted root snapshot.");
        return map;
    }

    internal sealed class GraveyardScope : IDisposable
    {
        private readonly List<Type> injected = [];
        private readonly Harmony poolPatch = new("AllMatters.Tests.Hunting140GraveyardPool");
        private readonly List<Action> restoreTables = [];
        private bool disposed;
        internal Assembly Assembly { get; }
        internal ActModel Act { get; private set; } = null!;

        private GraveyardScope(Assembly assembly) => Assembly = assembly;

        internal static GraveyardScope Load(string path)
        {
            var assembly = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!
                .Assemblies.FirstOrDefault(candidate => candidate.GetName().Name == "Graveyard")
                ?? AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!.LoadFromAssemblyPath(Path.GetFullPath(path));
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.ChangeExtension(path, ".json")));
            Console.WriteLine($"Graveyard {manifest.RootElement.GetProperty("version").GetString()} loaded from {assembly.Location}");
            if (mountedPacks.Add(Path.GetFullPath(path)))
            {
                string pack = Path.ChangeExtension(Path.GetFullPath(path), ".pck");
                if (File.Exists(pack) && !ProjectSettings.LoadResourcePack(pack, false) &&
                    !Godot.FileAccess.FileExists("res://Graveyard/creatures/lantern_ghost/lantern_ghost.tscn"))
                    Check(false, "Mount the real Graveyard resource pack.");
            }
            var scope = new GraveyardScope(assembly);
            try
            {
                scope.MergeLocalization();
#if !STS2_PUBLIC
                // The optional DLL loads after the headless host has scanned model properties.
                // Register its attributed JSON fields only for this scope. Network IDs stay untouched.
                var soulType = scope.Type("Graveyard.Core.Souls.GraveyardSoulState");
                var cache = (Dictionary<Type, List<PropertyInfo>>)AccessTools.Field(
                    typeof(MegaCrit.Sts2.Core.Multiplayer.Serialization.ModelIdSerializationCache), "_savedPropertyCache").GetValue(null)!;
                if (cache.TryAdd(soulType, soulType.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Where(property => property.IsDefined(typeof(MegaCrit.Sts2.Core.Saves.Runs.SavedPropertyAttribute))).ToList()))
                    scope.restoreTables.Add(() => cache.Remove(soulType));
#endif
                scope.poolPatch.Patch(AccessTools.PropertyGetter(typeof(RelicPoolModel), nameof(RelicPoolModel.AllRelicIds)),
                    postfix: new HarmonyMethod(typeof(JigsawHuntingGraveyardTests), nameof(IncludeGraveyardRelics)) { priority = Priority.Last });
                foreach (string name in InjectedTypes)
                {
                    var type = assembly.GetType(name, throwOnError: false);
                    Check(type != null, $"Graveyard 1.1.7 must contain {name}.");
                    if (!ModelDb.Contains(type!))
                    {
                        ModelDb.Inject(type!);
                        scope.injected.Add(type!);
                    }
                }
                scope.Act = (ActModel?)ModelDb.GetByIdOrNull<ActModel>(ModelDb.GetId(scope.Type(GraveyardAct)))
                    ?? throw new Exception("Injected Graveyard act must be resolvable through ModelDb.");
                return scope;
            }
            catch
            {
                scope.Dispose();
                throw;
            }
        }

        private void MergeLocalization()
        {
            string language = LocManager.Instance.Language;
            foreach (string table in new[]
                     {
                         "cards", "card_selection", "encounters", "enchantments", "events", "monsters", "powers", "relics",
                         "static_hover_tips", "map", "gameplay_ui", "potions", "ascension",
                     })
            {
                string path = $"res://Graveyard/localization/{language}/{table}.json";
                if (!Godot.FileAccess.FileExists(path))
                    continue;
                string json = Godot.FileAccess.GetFileAsString(path);
                var target = LocManager.Instance.GetTable(table);
                var translations = (Dictionary<string, string>)AccessTools.Field(typeof(LocTable), "_translations").GetValue(target)!;
                var additions = JsonSerializer.Deserialize<Dictionary<string, string>>(json)!;
                var previous = additions.Keys.ToDictionary(key => key, key => translations.GetValueOrDefault(key));
                restoreTables.Add(() =>
                {
                    foreach (var (key, value) in previous)
                        if (value == null) translations.Remove(key);
                        else translations[key] = value;
                });
                target.MergeWith(additions);
            }
        }

        internal Type Type(string name) => Assembly.GetType(name, true)!;
        internal ActModel NewAct() => Act.ToMutable();

        internal SoulHookScope SubscribeSoulHooks() => new(Type("Graveyard.Core.Souls.GraveyardSoulHooks"), Type("Graveyard.Core.Souls.GraveyardSoulAddWatcher"));

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            poolPatch.UnpatchAll(poolPatch.Id);
            foreach (var type in injected) ModelDb.Remove(type);
            injected.Clear();
            foreach (var restore in restoreTables) restore();
        }
    }

    internal sealed class SoulHookScope : IDisposable
    {
        private readonly Dictionary<FieldInfo, object?> previous;
        private readonly IList subscribers = (IList)AccessTools.Field(typeof(ModHelper), "_runHookSubscribers").GetValue(null)!;
        private readonly object[] original;

        private readonly IList combatSubscribers = (IList)AccessTools.Field(typeof(ModHelper), "_combatHookSubscribers").GetValue(null)!;
        private readonly object[] originalCombat;

        internal SoulHookScope(Type type, Type watcher)
        {
            original = subscribers.Cast<object>().ToArray();
            originalCombat = combatSubscribers.Cast<object>().ToArray();
            previous = new[] { "_run", "_self", "<Instance>k__BackingField", "SoulsFromKills" }
                .Select(name => AccessTools.Field(type, name)).ToDictionary(field => field, field => field.GetValue(null));
            var self = AccessTools.Field(watcher, "_self");
            previous.Add(self, self.GetValue(null));
            try
            {
                _ = Activator.CreateInstance(watcher);
                var combatSubscribe = AccessTools.Method(watcher, "Subscribe");
                ModHelper.SubscribeForCombatStateHooks("AllMatters.Tests.GraveyardAdds",
                    combat => (IEnumerable<AbstractModel>)combatSubscribe.Invoke(null, [combat])!);
                _ = Activator.CreateInstance(type);
                var subscribe = AccessTools.Method(type, "Subscribe");
                ModHelper.SubscribeForRunStateHooks("AllMatters.Tests.GraveyardSouls",
                    run => (IEnumerable<AbstractModel>)subscribe.Invoke(null, [run])!);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            combatSubscribers.Clear();
            foreach (var subscriber in originalCombat) combatSubscribers.Add(subscriber);
            subscribers.Clear();
            foreach (var subscriber in original) subscribers.Add(subscriber);
            foreach (var (field, value) in previous) field.SetValue(null, value);
        }
    }

    internal static void Ok(JigsawResult result) => Check(result.Success, result.Reason);
    internal static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
