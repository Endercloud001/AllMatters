using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using AllMatters.Jigsaw;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.RelicPools;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Random;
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
        "Graveyard.Core.Monsters.GyCoffinGhostNormal",
        "Graveyard.Core.Monsters.GyCoffinGhost",
        "Graveyard.Core.Monsters.GyRoseWidowElite",
        "Graveyard.Core.Monsters.GyRoseWidow",
        "Graveyard.Core.Monsters.GyKeeningPower",
        "Graveyard.Core.Monsters.GyLanternWispsNormal",
        "Graveyard.Core.Monsters.GyLanternWisp",
        "Graveyard.Core.Monsters.GyVigilWardPower",
        StoneMuncher,
        ZombiesEncounter,
        "Graveyard.Core.Monsters.GyBucketZombie",
        "Graveyard.Core.Monsters.GyConeZombie",
        "Graveyard.Core.Souls.GraveyardSoulState",
        "Graveyard.Core.Souls.GyRequiemLedger",
    ];
    private static readonly HashSet<string> mountedPacks = new(StringComparer.OrdinalIgnoreCase);

    private static bool GraveyardRelicPool(RelicModel __instance, ref RelicPoolModel __result)
    {
        if (__instance.GetType().FullName is not ("Graveyard.Core.Souls.GyRequiemLedger" or "Graveyard.Core.Souls.GySoulJar"))
            return true;
        __result = ModelDb.RelicPool<EventRelicPool>();
        return false;
    }

    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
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
#if !STS2_PUBLIC
            yield return ("Jigsaw hunting Graveyard event battle restores its own source with one addition",
                () => EventBattle(path));
#endif
            yield return ("Jigsaw hunting Graveyard two peers derive the same single addition",
                () => TwoPeers(path));
        }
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

    private static async Task LightLanternOpening(string path)
    {
        using var graveyard = GraveyardScope.Load(path);
        using var atlases = HeadlessTestSetup.LoadAtlases("card_atlas", "relic_atlas", "ui_atlas", "compressed");
        foreach (int ascension in new[] { 0, 8 })
        {
            using var eventScope = HeadlessCombatInProgress.EnterEvent();
            var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
            var native = RunState.CreateForTest([player], acts: [ModelDb.Act<Overgrowth>()],
                ascensionLevel: ascension, seed: "HUNTING140_LIGHT_LANTERN_" + ascension);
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
                var encounter = ((EncounterModel)ModelDb.GetByIdOrNull<EncounterModel>(
                    ModelDb.GetId(encounterType))!).ToMutable();
                SetEncounterRng(encounter, new Rng(SeedForFirstRoll(
                    Array.IndexOf(CandidateTypes, LightLantern), CandidateTypes.Length)));
                native.AppendToMapPointHistory(MapPointType.Monster, RoomType.Monster, encounter.Id);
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
                Check(WithCrow(enemy.Monster!) && enemy.Monster!.MinInitialHp == min &&
                    enemy.Monster.MaxInitialHp == max && enemy.MaxHp >= min && enemy.MaxHp <= max &&
                    enemy.CurrentHp == enemy.MaxHp && shell.Amount == 8,
                    $"Ascension {ascension}: lightweight lantern ghost must keep its Tough HP range and eight shell; " +
                    $"hp={enemy.CurrentHp}/{enemy.MaxHp}, shell={shell.Amount}.");
                var heavy = (MonsterModel)ModelDb.GetByIdOrNull<MonsterModel>(
                    ModelDb.GetId(graveyard.Type(LightLantern)))!;
                int heavyMin = ascension >= 8 ? 37 : 34;
                int heavyMax = ascension >= 8 ? 41 : 38;
                Check(!WithCrow(heavy) && heavy.MinInitialHp == heavyMin && heavy.MaxInitialHp == heavyMax,
                    $"Ascension {ascension}: the canonical heavy lantern ghost keeps native Tough {heavyMin}-{heavyMax} HP.");
            }
            finally
            {
                acts[0] = original;
                CombatManager.Instance.Reset(true);
                manager.CleanUp(false);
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
            using var soulHooks = graveyard.SubscribeSoulHooks(native);
            await soulHooks.Model.BeforeDeath(creature);
            var state = native.Modifiers.Single(modifier => modifier.GetType().FullName == "Graveyard.Core.Souls.GraveyardSoulState");
            var counts = (string)state.GetType().GetProperty("GraveyardSoulCounts")!.GetValue(state)!;
            var owner = native.Players[0];
            var register = (IReadOnlyList<string>)graveyard.Type("Graveyard.Core.Events.GyRunState")
                .GetMethod("Register")!.Invoke(null, [owner])!;
            Check(counts.Contains("1=1", StringComparison.Ordinal) &&
                added[0].Id.Entry == "GY_GRAVE_MIST_SMALL" && register.Contains("GY_GRAVE_MIST_SMALL"),
                $"Killing the added Graveyard monster must add one soul and record it in the Requiem register; counts={counts}, register={string.Join(",", register)}.");
        }, seed: "HUNTING140_ORDINARY");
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

    private static async Task EventBattle(string path)
    {
        using var graveyard = GraveyardScope.Load(path);
        using var atlases = HeadlessTestSetup.LoadAtlases("card_atlas", "relic_atlas", "ui_atlas", "compressed");
        using var events = HeadlessCombatInProgress.EnterEvent();
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var native = RunState.CreateForTest([player], acts: [ModelDb.Act<Overgrowth>()], seed: "HUNTING140_EVENT");
        var manager = RunManager.Instance;
        manager.SetUpTest(native, new NetSingleplayerGameService());
        manager.CombatReplayWriter.IsEnabled = false;
        LocalContext.NetId = 1;
        var io = new MockGodotFileIo("hunting140-event-memory-only");
        var saves = new RunSaveManager(84, io, new MigrationManager(io), forceSynchronous: true);
        var previousSave = JigsawNativeSaveHost.Save;
        JigsawNativeSaveHost.Save = room => saves.SaveRun(manager.ToSave(room), false);
        var profile = new Harmony("AllMatters.Tests.Hunting140EventProfile");
        foreach (var method in new[] { AccessTools.Method(typeof(RunManager), nameof(RunManager.WriteReplay)),
            AccessTools.Method(typeof(SaveManager), nameof(SaveManager.SaveProgressFile)),
            AccessTools.Method(typeof(SaveManager), nameof(SaveManager.UpdateProgressAfterCombatWon)) })
            profile.Patch(method, prefix: new HarmonyMethod(typeof(JigsawHuntingGraveyardTests), nameof(SkipProfile)));
        var acts = (IList<ActModel>)native.Acts;
        var original = acts[0];
        try
        {
            acts[0] = graveyard.NewAct();
            var parent = (EventModel)ModelDb.GetByIdOrNull<EventModel>(ModelDb.GetId(graveyard.Type(StoneMuncher)))!;
            var zombies = ModelDb.GetByIdOrNull<EncounterModel>(ModelDb.GetId(graveyard.Type(ZombiesEncounter)))!;
            var rooms = new RoomSet();
            rooms.events.Add(parent);
            rooms.normalEncounters.Add(zombies);
            rooms.eliteEncounters.Add(ModelDb.AllEncounters.First(model => model.RoomType == RoomType.Elite));
            rooms.Boss = ModelDb.AllEncounters.First(model => model.RoomType == RoomType.Boss);
            AccessTools.Field(typeof(ActModel), "_rooms").SetValue(acts[0], rooms);
            native.AppendToMapPointHistory(MapPointType.Unknown, RoomType.Event, parent.Id);
            var map = Root(true, JigsawRoom.Unknown);
            JigsawCheckpoint.Capture(native, map);
            JigsawNativeSession.Restore(native);
            await manager.EnterRoom(new EventRoom(parent));
            var model = manager.EventSynchronizer.GetLocalEvent();
            Check(native.CurrentRoom is EventRoom && model.GetType().FullName == StoneMuncher &&
                model.CurrentOptions.Any(option => option.TextKey.EndsWith(".WAIT")) &&
                model.CurrentOptions.Any(option => option.TextKey.EndsWith(".LEAVE")),
                "The Graveyard event opens its initial page without entering combat.");
            await model.CurrentOptions.Single(option => option.TextKey.EndsWith(".LEAVE")).Chosen();
            Check(native.CurrentRoom is EventRoom && model.CurrentOptions.Single().TextKey.EndsWith(".FIGHT") &&
                !JigsawEventCombatCheckpoint.HasPoint(native),
                "The no-combat event page stays outside any battle checkpoint or reinforcement.");
            await model.CurrentOptions.Single().Chosen();
            await Until(() => native.CurrentRoom is CombatRoom,
                "The Graveyard event fight enters its zombie encounter.");
            var battle = (CombatRoom)native.CurrentRoom!;
            var added = battle.CombatState.Enemies.Where(creature =>
                CandidateTypes.Contains(creature.Monster?.GetType().FullName)).ToArray();
            Check(battle.Encounter.GetType().FullName == ZombiesEncounter &&
                battle.ParentEventId == parent.Id && !battle.ShouldResumeParentEventAfterCombat &&
                battle.CombatState.Enemies.Count == 3 && added.Length == 1 &&
                JigsawEventCombatCheckpoint.HasPoint(native),
                "The hunted Graveyard event battle appends one pool monster and captures its own checkpoint.");
            var session = JigsawNativeSession.Current!;
            var liveMap = session.Map!;
            int steps = liveMap.Steps;
            int remaining = liveMap.RemainingSteps;
            long entry = liveMap.CreateSave().NextEntry;
            int history = native.CurrentMapPointHistoryEntry!.Rooms.Count;
            string opening = JigsawHuntingCombatTests.Opening(battle);
            string playerBefore = JsonSerializer.Serialize(native.Players[0].ToSerializable());
            string rngBefore = JsonSerializer.Serialize(native.Rng.ToSerializable());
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
                baseEvent.CanonicalEvent.GetType().FullName == StoneMuncher &&
                restored.CurrentRoom is CombatRoom restoredBattle &&
                restoredBattle.Encounter.GetType().FullName == ZombiesEncounter,
                "Native reload rebuilds the Graveyard parent event and its accepted child battle stack.");
            Check(JsonSerializer.Serialize(restored.Players[0].ToSerializable()) == playerBefore &&
                JsonSerializer.Serialize(restored.Rng.ToSerializable()) == rngBefore,
                "The whole event battle before point rolls back battle effects and run RNG together.");
            Check(restored.CurrentMapPointHistoryEntry!.Rooms.Count == history &&
                JigsawNativeSession.Current!.Map!.Steps == steps &&
                JigsawNativeSession.Current.Map.RemainingSteps == remaining &&
                JigsawNativeSession.Current.Map.CreateSave().NextEntry == entry,
                "Restoring the event battle keeps exploration steps, budget, entry and history unchanged.");
            Check(JigsawHuntingCombatTests.Opening((CombatRoom)restored.CurrentRoom!) == opening &&
                EventRng(manager.EventSynchronizer.GetLocalEvent()) == eventRngBefore,
                "The same enemy opening and event RNG rebuild once without a second addition.");
            var resumedParent = manager.EventSynchronizer.GetLocalEvent();
            Check(resumedParent.GetType().FullName == StoneMuncher && !resumedParent.IsFinished &&
                resumedParent.CurrentOptions.Count == 1 && resumedParent.CurrentOptions.All(option => option.IsLocked) &&
                resumedParent.CurrentOptions[0].TextKey.EndsWith(".FIGHT") &&
                !resumedParent.CurrentOptions.Any(option =>
                    option.TextKey.EndsWith(".WAIT") || option.TextKey.EndsWith(".LEAVE")),
                "The restored parent event exposes only an inert fight page behind its accepted child battle.");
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

    private static async Task TwoPeers(string path)
    {
        using var graveyard = GraveyardScope.Load(path);
        using var eventScope = HeadlessCombatInProgress.EnterEvent();
        string? expected = null;
        foreach (string peer in new[] { "host", "client" })
            await WithNative(graveyard, JigsawRoom.Combat, true, native =>
            {
                var encounter = MutableEncounter(graveyard, "Graveyard.Core.Monsters.GyCoffinGhostNormal");
                encounter.GenerateMonstersWithSlots(native);
                var added = Additions(encounter);
                Check(encounter.MonstersWithSlots.Count == 2 && added.Length == 1,
                    $"Peer {peer} must append exactly one Graveyard pool monster.");
                string actual = added[0].GetType().FullName!;
                expected ??= actual;
                Check(actual == expected,
                    $"Both peers must derive the same Graveyard addition; peer={peer}, expected={expected}, actual={actual}.");
                return Task.CompletedTask;
            }, seed: "HUNTING140_PEERS");
    }

    private static bool SkipProfile() => false;

    private static string EventRng(EventModel model) =>
#if STS2_PUBLIC
        JsonSerializer.Serialize(new { model.Rng.Seed, model.Rng.Counter });
#else
        JsonSerializer.Serialize(model.Rng.ToSerializable());
#endif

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

    internal static JigsawRun Root(bool hunted, JigsawRoom kind)
    {
        var map = JigsawRun.Create(75, players: [1UL]);
        Ok(map.ChooseEnd(1, EndChoice.Automatic));
        Ok(map.FinishAutomatic(map.AutomaticOperation!, JigsawAutomatic.Solve(map, 0)));
        Ok(map.CompleteAncient(1));
        Ok(map.Continue(1));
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
            MergeLocalization();
            var scope = new GraveyardScope(assembly);
            scope.poolPatch.Patch(AccessTools.PropertyGetter(typeof(RelicModel), nameof(RelicModel.Pool)),
                prefix: new HarmonyMethod(typeof(JigsawHuntingGraveyardTests), nameof(GraveyardRelicPool)));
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

        private static void MergeLocalization()
        {
            string language = LocManager.Instance.Language;
            foreach (string table in new[]
                     {
                         "cards", "card_selection", "encounters", "events", "monsters", "powers", "relics",
                         "static_hover_tips", "map", "gameplay_ui", "potions", "ascension",
                     })
            {
                string path = $"res://Graveyard/localization/{language}/{table}.json";
                if (!Godot.FileAccess.FileExists(path))
                    continue;
                string json = Godot.FileAccess.GetFileAsString(path);
                LocManager.Instance.GetTable(table).MergeWith(
                    JsonSerializer.Deserialize<Dictionary<string, string>>(json)!);
            }
        }

        internal Type Type(string name) => Assembly.GetType(name, true)!;
        internal ActModel NewAct() => Act.ToMutable();

        internal SoulHookScope SubscribeSoulHooks(RunState run)
        {
            var type = Type("Graveyard.Core.Souls.GraveyardSoulHooks");
            var model = (AbstractModel)Activator.CreateInstance(type)!;
            var field = type.GetField("_run", BindingFlags.Static | BindingFlags.NonPublic)!;
            object? previous = field.GetValue(null);
            type.GetMethod("Subscribe", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [run]);
            return new SoulHookScope(model, field, previous);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            poolPatch.UnpatchAll(poolPatch.Id);
            foreach (var type in injected) ModelDb.Remove(type);
            injected.Clear();
        }
    }

    internal sealed class SoulHookScope(AbstractModel model, FieldInfo runField, object? previous) : IDisposable
    {
        internal AbstractModel Model { get; } = model;
        public void Dispose() => runField.SetValue(null, previous);
    }

    internal static void Ok(JigsawResult result) => Check(result.Success, result.Reason);
    internal static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
