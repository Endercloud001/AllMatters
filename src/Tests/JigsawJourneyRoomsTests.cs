using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using AllMatters.Jigsaw;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

internal static class JigsawJourneyRoomsTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases =>
    [
        ("Journey room proxy declines installation without Things", MissingThings),
        ("Journey Things routes pending events and checks rest, merchant, chest and music before and after entry on one row", Rooms),
        ("Journey ice cellar and corridor shop revisits preserve distinct removal states and stock across checkpoint restore", Shops)
    ];

    private static void Check(bool condition, string reason) => NativeEventTests.Check(condition, reason);
    private static void Ok(JigsawResult result) => Check(result.Success, result.Reason);

    private static Task MissingThings()
    {
        Check(!JigsawJourneyRailwayNative.TryInstall([typeof(RunState).Assembly, typeof(AllMatters.ModEntry).Assembly]),
            "The host and AllMatters alone must not supply a railway plan.");
        return Task.CompletedTask;
    }

    private static Task Rooms() => WithJourney((native, session, api, _, _) =>
    {
        var remaining = (from room in new[] { JigsawRoom.Unknown, JigsawRoom.Rest, JigsawRoom.Shop, JigsawRoom.Treasure }
                         from station in new[] { true, false }
                         select (room, station)).ToHashSet();
        bool junction = false;
        foreach (int seed in Enumerable.Range(138, 64))
        {
            var map = Explore(native, session, seed);
            foreach (int node in Walk(map))
            {
                var room = map.ResolvedRoom(node);
                bool station = map.IsJourneyStation(node);
                bool sample = remaining.Remove((room, station));
                bool transfer = !junction && map.IsJourneyJunction(node);
                if (sample || transfer)
                {
                    Project(native, room);
                    api.CheckRoom(native, station);
                    if (sample && room == JigsawRoom.Unknown)
                        api.CheckEvent(native, station);
                }
                Ok(map.ConfirmEnter(map.PendingEntry!.Id));
                if (sample || transfer)
                    api.CheckRoom(native, station);
                junction |= transfer;
                if (remaining.Count == 0 && junction)
                    return;
            }
        }
        throw new InvalidOperationException($"Missing room samples {string.Join(", ", remaining)}, junction seen {junction}.");
    });

    private static Task Shops() => WithJourney((native, session, api, ice, corridor) =>
    {
        var player = native.Players.Single();
        var rng = HeadlessTestSetup.RngPosition(player.PlayerRng.Shops);
        var map = Enumerable.Range(138, 64).Select(seed => Explore(native, session, seed))
            .First(m => m.Nodes.Where(n => n.Room == JigsawRoom.Shop).Select(n => m.IsJourneyStation(n.Id)).Distinct().Count() == 2);
        var shops = new Dictionary<bool, int>();
        foreach (int node in Walk(map))
        {
            Ok(map.ConfirmEnter(map.PendingEntry!.Id));
            if (map.ResolvedRoom(node) == JigsawRoom.Shop)
            {
                bool station = map.IsJourneyStation(node);
                shops[station] = node;
                map.RecordShopInventory(node, player.NetId, station ? ice : corridor);
            }
        }
        Project(native, JigsawRoom.Shop);
        foreach (bool station in new[] { true, false, true })
        {
            int id = shops[station];
            var revisit = map.BeginEnter(id) ?? throw new InvalidOperationException("Shop is no longer reachable.");
            api.CheckRoom(native, station);
            Ok(map.ConfirmEnter(revisit.Id));
            var saved = JsonSerializer.Deserialize<JigsawSave>(JsonSerializer.Serialize(map.CreateSave()))!;
            JigsawCheckpoint.Capture(native, JigsawRun.Restore(saved));
            JigsawNativeSession.Restore(native);
            map = session.Map!;
            Check(map.CurrentNode == id, "Checkpoint restored a different shop.");
            api.CheckRoom(native, station);
            var inventory = session.SavedShopFor(player) ?? throw new InvalidOperationException("Restored inventory missing.");
            Check(inventory.CardRemovalEntry!.Used == station &&
                JsonSerializer.Serialize(JigsawNativeShopPersistence.Capture(inventory).NativeStock) ==
                JsonSerializer.Serialize((station ? ice : corridor).NativeStock) &&
                HeadlessTestSetup.RngPosition(player.PlayerRng.Shops) == rng, "Shop changed stock, removal state or RNG.");
            Ok(map.RecordRoomCompletion(1));
            Ok(map.CompleteRoom(revisit.Id));
        }
    });

    private static IEnumerable<int> Walk(JigsawRun map)
    {
        while (true)
        {
            int node = map.AvailableDestinations.FirstOrDefault(id => !map.Bosses.IsBoss(id) && !map.Visited.Contains(id));
            if (node == 0)
                yield break;
            var entry = map.BeginEnter(node) ?? throw new InvalidOperationException($"Cannot enter {node}.");
            yield return node;
            Ok(map.RecordRoomCompletion(1));
            Ok(map.CompleteRoom(entry.Id));
        }
    }

    private static JigsawRun Explore(RunState native, JigsawNativeSession session, int seed)
    {
        var order = JigsawJourneyBosses.Order(native);
        var map = JigsawRun.CreateForAct(null, seed, 15, true, firstEncounters: [order[0].Id.Entry],
            secondEncounters: [order[1].Id.Entry], journey: true);
        var witness = map.AutomaticWitness ?? throw new InvalidOperationException("No Journey witness.");
        foreach (var placement in witness.Placements)
        {
            Ok(map.Take(1, placement.PieceId));
            for (int i = 0; i < placement.Rotation; i++)
                Ok(map.Rotate(1));
            Ok(map.Drop(1, placement.Anchor));
        }
        foreach (var edge in witness.Edges)
            Ok(map.AddEdge(1, edge.First, edge.Second));
        Ok(map.ChooseEnd(1, EndChoice.Manual));
        Ok(map.Inspect());
        Ok(map.CompleteAncient(1));
        Ok(map.Continue(1));
        AccessTools.Method(typeof(JigsawNativeSession), "SetActMap").Invoke(session, [map, order]);
        return map;
    }

    private sealed class Projection : ActMap
    {
        protected override MapPoint?[,] Grid { get; } = new MapPoint?[1, 3];
        public override MapPoint StartingMapPoint { get; } = new(0, 0) { PointType = MapPointType.Ancient };
        public override MapPoint BossMapPoint { get; } = new(0, 2) { PointType = MapPointType.Boss };
        public override MapPoint? SecondBossMapPoint => null;
    }

    private static void Project(RunState native, JigsawRoom room) =>
        native.Map = JigsawEntryProjection.Append(new Projection(), 1, room).Map;

    private static async Task WithJourney(Action<RunState, JigsawNativeSession, Things, JigsawShopInventory, JigsawShopInventory> test)
    {
        using var api = Things.Load();
        using var atlases = HeadlessTestSetup.LoadAtlases("card_atlas", "relic_atlas");
        using var scope = HeadlessCombatInProgress.EnterEvent();
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var native = RunState.CreateForTest([player], [ModelDb.Act<Hive>()], seed: "JOURNEY_ROOMS");
        var manager = RunManager.Instance;
        manager.SetUpTest(native, new NetSingleplayerGameService());
        MegaCrit.Sts2.Core.Context.LocalContext.NetId = player.NetId;
        try
        {
            await manager.EnterRoom(new MerchantRoom());
            var inventory = JigsawNativeShopPersistence.Inventories((MerchantRoom)native.CurrentRoom!).Single();
            var corridor = JigsawNativeShopPersistence.Capture(inventory);
            inventory.CardRemovalEntry!.SetUsed();
            var ice = JigsawNativeShopPersistence.Capture(inventory);
            var act = ModelDb.GetById<ActModel>(ModelDb.GetId(api.Act)).ToMutable();
            ((IList<ActModel>)native.Acts)[0] = act;
            AccessTools.Field(typeof(ActModel), "_rooms").SetValue(act, new RoomSet
            {
                Boss = api.Boss("AllCorridorBossEncounters"),
                SecondBoss = api.Boss("AllRailBossEncounters")
            });
            Project(native, JigsawRoom.Shop);
            native.AddVisitedMapCoord(native.Map.StartingMapPoint.coord);
            native.AddVisitedMapCoord(new MapCoord(0, 1));
            test(native, JigsawNativeSession.Enable(native), api, ice, corridor);
        }
        finally
        {
            JigsawNativeSession.TryGet(native)?.Close();
            manager.CleanUp(false);
        }
    }

    private sealed class Things(Assembly assembly) : IDisposable
    {
        private readonly List<Type> injected = [];
        private readonly FieldInfo trainEvents = assembly.GetType(JigsawJourneyBosses.ActType, true)!
            .GetField("_trainEvents", BindingFlags.Static | BindingFlags.NonPublic)!;
        private object? previousEvents;
        internal Type Act => assembly.GetType(JigsawJourneyBosses.ActType, true)!;
        internal EncounterModel Boss(string name) =>
            ((IReadOnlyList<EncounterModel>)Act.GetProperty(name)!.GetValue(null)!).Single();

        internal static Things Load()
        {
            string path = Environment.GetEnvironmentVariable("ALLMATTERS_THINGS_DLL") is { Length: > 0 } configured
                ? configured : @"E:\SteamLibrary\steamapps\workshop\content\2868840\3747607944\STS2_Things.dll";
            if (!File.Exists(path))
                throw new FileNotFoundException("Journey room tests require STS2_Things.dll.", path);
            // Harmony and ModelDb must share the game host's type identities. Only the bootstrap
            // is private to this probe. The implementation belongs to the collectible Godot host.
            var host = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!;
            var probe = new AssemblyLoadContext("JourneyRoomsBootstrap", isCollectible: true);
            Assembly implementation;
            try
            {
                using var file = File.OpenRead(path);
                var shell = probe.LoadFromStream(file);
                using var stream = shell.GetManifestResourceStream("STS2_Things.Implementations.v115.0.dll")
                    ?? throw new FileNotFoundException("Missing embedded Things v115.0 implementation.", path);
                implementation = host.Assemblies.FirstOrDefault(a => a.GetType(JigsawJourneyBosses.ActType) != null)
                    ?? (host.IsCollectible ? host.LoadFromStream(stream)
                        : throw new InvalidOperationException("Journey tests require a collectible game host."));
            }
            finally { probe.Unload(); }

            var things = new Things(implementation);
            things.previousEvents = things.trainEvents.GetValue(null);
            try
            {
                things.Inject("Encounters.ThingsImaginationBeastBossEncounter");
                things.Inject("Encounters.ThingsSunAndMoonBossEncounter");
                foreach (string name in new[]
                {
                    "ThingsLuggageRack", "ThingsAfterHoursGalley", "ThingsCoalTender", "ThingsOpenSeaWindow",
                    "ThingsUnclaimedFreight", "ThingsRegisteredMail", "ThingsStarlightBarCar",
                    "ThingsSeaSignalSwitchbox", "ThingsSunkenPostbox", "ThingsTrainAuction"
                })
                    things.Inject("Events." + name);
                things.Inject("Acts.ThingsJourney");
                return things;
            }
            catch
            {
                things.Dispose();
                throw;
            }
        }

        private void Inject(string name)
        {
            var type = assembly.GetType("STS2_Things." + name, true)!;
            if (ModelDb.Contains(type))
                return;
            ModelDb.Inject(type);
            injected.Add(type);
        }

        internal void CheckRoom(RunState native, bool station)
        {
            object Call(string type, string method, Type[] signature, params object?[] args) =>
                assembly.GetType("STS2_Things." + type, true)!.GetMethod(method,
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, signature, null)!.Invoke(null, args)!;

            Check(native.CurrentMapCoord == new MapCoord(0, 1), "Native projection changed rows.");
            Check((bool)Call("Hooks.JourneyCorridorRestSitePatch", "ShouldUseCorridorRestSite", [typeof(IRunState)], native) == !station,
                "Wrong rest site background.");
            Check(Call("Hooks.JourneyRailIceCellarMerchantPatch", "ResolveMerchantSkin", [typeof(IRunState)], native).ToString()
                == (station ? "RailwayIceCellar" : "CorridorSkybridge"), "Wrong merchant skin.");
            Check(Call("Hooks.JourneyRailTreasureChestPatch", "ResolveChestTheme", [typeof(IRunState), typeof(ActModel)], native, null).ToString()
                == (station ? "Railway" : "Corridor"), "Wrong treasure chest.");
            Check(Call("Audio.JourneyActMusicController", "ResolveRoute", [typeof(IRunState), typeof(AbstractRoom)], native, native.CurrentRoom).ToString()
                == (station ? "Train" : "Corridor"), "Wrong music route on a projection with no second boss point.");
        }

        internal void CheckEvent(RunState native, bool station)
        {
            var router = assembly.GetType("STS2_Things.Map.Journey.JourneyEncounterRouter", true)!;
            object?[] args = [native.Act, native, null];
            bool routed = (bool)router.GetMethod("TrySelectTrainEvent", [Act, typeof(RunState), typeof(EventModel).MakeByRefType()])!
                .Invoke(null, args)!;
            var pool = (IReadOnlyList<EventModel>)Act.GetProperty("AllTrainEvents")!.GetValue(null)!;
            Check(station ? routed && args[2] is EventModel ev && pool.Any(e => e.Id == ev.Id) && native.VisitedEventIds.Contains(ev.Id)
                : !routed && args[2] == null, "Wrong train event selection.");
            var skip = router.GetMethod("ShouldSkipCursorAdvance", [Act, typeof(RoomType)])!;
            Check((bool)skip.Invoke(null, [native.Act, RoomType.Event])! == station, "Wrong event cursor decision.");
            // After the one-shot flag is consumed the router must check both the node and actual content.
            // A previous train event can still be on the room stack when a corridor entry starts.
            native.PushRoom(new EventRoom((EventModel?)args[2] ?? pool[0]));
            try
            {
                Check((bool)skip.Invoke(null, [native.Act, RoomType.Event])! == station, "Wrong train content fallback.");
                CheckRoom(native, station);
            }
            finally { native.PopCurrentRoom(); }
        }

        public void Dispose()
        {
            trainEvents.SetValue(null, previousEvents);
            foreach (var type in injected)
                ModelDb.Remove(type);
        }
    }
}
