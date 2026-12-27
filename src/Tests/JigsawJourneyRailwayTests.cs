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

internal static class JigsawJourneyRailwayTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases =>
    [
        ("Journey railway T11 graph boundaries", GraphBoundaries),
        ("Journey railway equal shortest paths on a cycle defer the junction", EqualShortestPaths),
        ("Journey railway late merge preserves independent rail segments", LateMerge),
        ("Journey railway native proxy degrades when no session exists", SafeProxy),
        ("Journey railway save field remains optional for legacy saves", OptionalSaveField),
        ("Journey railway stations include every route node", RouteStations),
        ("Journey railway restore preserves topology", RestoreTopology),
        ("Journey railway rejects invalid saved stations", RejectInvalidStations),
        ("Journey railway real Things router distinguishes stations at the same coordinate after restore", NativeRouting)
    ];

    private static void Check(bool value, string reason) => NativeEventTests.Check(value, reason);
    private static void Ok(JigsawResult result) => Check(result.Success, result.Reason);
    private static JigsawRun RoundTrip(JigsawSave save) =>
        JigsawRun.Restore(JsonSerializer.Deserialize<JigsawSave>(JsonSerializer.Serialize(save))!);

    private static JigsawJourneyRailwayState BuildGraph(params (int A, int B)[] links)
    {
        var nodes = links.SelectMany(e => new[] { e.A, e.B }).Append(90).Distinct()
            .Select(id => new JigsawPieceNode(id, default, id switch
            {
                0 => JigsawRoom.Ancient,
                90 => JigsawRoom.Boss,
                99 => JigsawRoom.SecondBoss,
                _ => JigsawRoom.Combat
            })).ToArray();
        return JigsawJourneyRailways.Build(nodes.Select(n => new JigsawNode(n.Id, 1, n.Room, default)).ToArray(),
            links.Select(e => new JigsawEdge(e.A, e.B)).ToArray(), new JigsawBossPlan(nodes, journey: true));
    }

    private static Task GraphBoundaries()
    {
        var single = BuildGraph((1, 2), (2, 3), (3, 99), (1, 90));
        Check(single.Branches.Select(p => p[0]).SequenceEqual([1, 2]), "Keep the sole leaf and the farthest remaining node.");
        var ring = BuildGraph((1, 2), (2, 3), (3, 4), (4, 1), (1, 99));
        Check(ring.Branches.Select(p => p[0]).SequenceEqual([2, 3]), "Leafless ring uses distance then numeric ID.");
        var local = BuildGraph((99, 1), (1, 2), (2, 0), (0, 3), (3, 4), (4, 5), (5, 90));
        Check(local.Stations.SequenceEqual([1, 2]) && local.Branches.All(p => !p.Contains(0)),
            "Two local starts exclude the longer arm across Ancient.");
        var cut = BuildGraph((99, 1), (1, 0), (0, 2), (0, 3), (0, 90));
        Check(cut.Branches[0].SequenceEqual([2, 0, 1, 99]) && cut.Branches[1].SequenceEqual([3, 0, 1, 99]) &&
            cut.Stations.SequenceEqual([1, 2, 3]) && cut.Junctions.SequenceEqual([1]), "Ancient is transit only.");

        // The real four-cell boss piece always has three local rooms. Use the witness's actual
        // cut vertex to exercise saved transit paths independently of the planner's preference.
        var save = AcceptedJourney().CreateSave();
        var transit = JigsawJourneyRailways.Describe([1, 0, 5, 6, 7, 8], [16, 5, 6, 7, 8]);
        var restored = RoundTrip(save with { JourneyRailways = transit }).JourneyRailways!;
        Check(restored.Branches[0].SequenceEqual(transit.Branches[0]) && !restored.Stations.Contains(0) &&
            !restored.Junctions.Contains(0), "Restore must retain the saved Ancient crossing.");
        return Task.CompletedTask;
    }

    private static Task EqualShortestPaths()
    {
        // The flexible leaf can go via 2 or 3 in four steps. Fixed BFS picks 2 for both leaves.
        foreach (bool flexibleFirst in new[] { true, false })
        {
            int flexible = flexibleFirst ? 10 : 11;
            int fixedLeaf = flexibleFirst ? 11 : 10;
            var rails = BuildGraph((flexible, 1), (1, 2), (1, 3), (2, 4), (3, 4), (fixedLeaf, 2), (4, 99));
            Check(rails.Branches.Single(p => p[0] == flexible).SequenceEqual([flexible, 1, 3, 4, 99]) &&
                rails.Branches.Single(p => p[0] == fixedLeaf).SequenceEqual([fixedLeaf, 2, 4, 99]) &&
                rails.Junctions.SequenceEqual([4]), "Only the final edge may be shared, regardless of leaf ID order.");
        }
        return Task.CompletedTask;
    }

    private static Task LateMerge()
    {
        // Leaves 10 and 11 share four edges immediately. Leaf 12 is closer but stays separate until 4.
        var late = BuildGraph((10, 1), (11, 1), (1, 2), (2, 3), (3, 4), (4, 99), (12, 5), (5, 4));
        Check(late.Branches[0].SequenceEqual([10, 1, 2, 3, 4, 99]) && late.Branches[1].SequenceEqual([12, 5, 4, 99]),
            "Prefer four and two independent edges over one and one.");
        Check(late.Junctions.SequenceEqual([4]) && late.RailEdges.Count(e => e.Connects(4, 99)) == 1,
            "The shared tail has one junction and one copy of the final edge.");
        var shared = BuildGraph((1, 3), (2, 3), (3, 4), (4, 99));
        Check(shared.Junctions.SequenceEqual([3, 4]), "Both shared stations are junctions.");
        return Task.CompletedTask;
    }

    private static RunState NativeRun() => RunState.CreateForTest(
        [Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1)], [ModelDb.Act<Hive>()], seed: "JOURNEY_RAIL");

    private static Task SafeProxy()
    {
        bool loaded = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!.Assemblies
            .Any(a => a.GetType(JigsawJourneyBosses.ActType) != null);
        Check(JigsawJourneyRailwayNative.EnsureInstalled() == loaded, "Missing Things must leave installation retryable.");
        Check(!JigsawJourneyRailwayNative.IsJourneyDualBossMap(null) && !JigsawJourneyRailwayNative.IsRailStation(null) &&
            !JigsawJourneyRailwayNative.IsJunction(null, 1) && !JigsawJourneyRailwayNative.IsCurrentNodeStation(NativeRun()),
            "No station or dual boss without a Journey session.");
        return Task.CompletedTask;
    }

    private static Task OptionalSaveField()
    {
        string json = JsonSerializer.Serialize(JigsawRun.Create(137).CreateSave());
        Check(!json.Contains(nameof(JigsawSave.JourneyRailways), StringComparison.Ordinal) &&
            JigsawRun.Restore(JsonSerializer.Deserialize<JigsawSave>(json)!).JourneyRailways == null,
            "Legacy non-Journey JSON omits railway state.");
        return Task.CompletedTask;
    }

    private static JigsawRun AcceptedJourney(int seed = 137, EncounterModel[]? bosses = null)
    {
        var map = JigsawRun.CreateForAct(null, seed, 15, true, firstEncounters: [bosses?[0].Id.Entry ?? "Corridor"],
            secondEncounters: [bosses?[1].Id.Entry ?? "SunMoon"], journey: true);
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
        return map;
    }

    private static Task RouteStations()
    {
        var map = AcceptedJourney();
        var rails = map.JourneyRailways!;
        var along = rails.Branches.SelectMany(path => path).Where(id => !map.Bosses.IsBoss(id) && id != 0).Distinct().Order();
        Check(rails.Stations.Length > 2 && along.SequenceEqual(rails.Stations), "Include every intermediate station.");
        return Task.CompletedTask;
    }

    private static Task RestoreTopology()
    {
        var map = AcceptedJourney();
        Ok(map.CompleteAncient(1));
        Ok(map.Continue(1));
        var save = map.CreateSave();
        var before = map.JourneyRailways!;
        var after = RoundTrip(save).JourneyRailways!;
        Check(before.Branches.Length == after.Branches.Length && before.Branches.Zip(after.Branches).All(p => p.First.SequenceEqual(p.Second)) &&
            before.RailEdges.SequenceEqual(after.RailEdges) && before.Stations.SequenceEqual(after.Stations) &&
            before.Junctions.SequenceEqual(after.Junctions), "All railway data must survive JSON restore.");
        Reject(save with { JourneyRailways = null });
        return Task.CompletedTask;
    }

    private static void Reject(JigsawSave save)
    {
        try { JigsawRun.Restore(save); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("Invalid railway save accepted.");
    }

    private static Task RejectInvalidStations()
    {
        var save = AcceptedJourney().CreateSave();
        var rails = save.JourneyRailways!;
        Reject(save with { JourneyRailways = null });
        Reject(save with { JourneyRailways = rails with { Stations = [0, .. rails.Stations] } });
        Reject(save with { JourneyRailways = rails with { Junctions = [0] } });
        Reject(save with { JourneyRailways = rails with { RailEdges = rails.RailEdges[1..] } });
        Reject(save with { JourneyRailways = rails with { Branches = [[0, 5, 6, 7, 8], rails.Branches[1]] } });
        return Task.CompletedTask;
    }

    private sealed class Projection : ActMap
    {
        protected override MapPoint?[,] Grid { get; } = new MapPoint?[1, 3];
        public override MapPoint StartingMapPoint { get; } = new(0, 0) { PointType = MapPointType.Ancient };
        public override MapPoint BossMapPoint { get; } = new(0, 2) { PointType = MapPointType.Boss };
        public override MapPoint? SecondBossMapPoint => null;
        internal Projection() => Grid[0, 1] = new(0, 1) { PointType = MapPointType.Monster };
    }

    private static Task NativeRouting()
    {
        using var scope = JourneyScope.Load();
        var native = NativeRun();
        var manager = RunManager.Instance;
        manager.SetUpTest(native, new NetSingleplayerGameService());
        try
        {
            var act = ModelDb.GetById<ActModel>(ModelDb.GetId(scope.Act)).ToMutable();
            ((IList<ActModel>)native.Acts)[0] = act;
            AccessTools.Field(typeof(ActModel), "_rooms").SetValue(act, new RoomSet
            {
                Boss = scope.Pool("AllCorridorBossEncounters").Single(),
                SecondBoss = scope.Pool("AllRailBossEncounters").Single()
            });
            var order = JigsawJourneyBosses.Order(native);
            native.Map = new Projection();
            var coord = new MapCoord(0, 1);
            native.AddVisitedMapCoord(native.Map.StartingMapPoint.coord);
            native.AddVisitedMapCoord(coord);
            Check(JigsawJourneyRailwayNative.EnsureInstalled(), "Things railway patches did not install.");
            var plan = scope.Assembly.GetType("STS2_Things.Map.Journey.JourneyRailwayPlan", true)!;
            var router = scope.Assembly.GetType("STS2_Things.Map.Journey.JourneyEncounterRouter", true)!;
            var select = router.GetMethod("TrySelectEncounter", [scope.Act, typeof(RoomType), typeof(EncounterModel).MakeByRefType()])!;
            var session = JigsawNativeSession.Enable(native);
            var bind = AccessTools.Method(typeof(JigsawNativeSession), "SetActMap");
            foreach (var (room, type, pool) in new[]
            {
                (JigsawRoom.Combat, RoomType.Monster, "AllTrainRegularEncounters"),
                (JigsawRoom.Elite, RoomType.Elite, "AllTrainEliteEncounters")
            })
            {
                var map = Enumerable.Range(137, 64).Select(seed => AcceptedJourney(seed, order))
                    .First(m => m.Nodes.Any(n => n.Room == room && m.IsJourneyStation(n.Id)) &&
                        m.Nodes.Any(n => n.Room == room && !m.IsJourneyStation(n.Id)));
                Ok(map.CompleteAncient(1));
                Ok(map.Continue(1));
                foreach (bool station in new[] { true, false })
                {
                    int id = map.Nodes.First(n => n.Room == room && map.IsJourneyStation(n.Id) == station).Id;
                    var pending = Approach(map, id);
                    bind.Invoke(session, [pending, order]);
                    var selected = Select();
                    Ok(pending.ConfirmEnter(pending.PendingEntry!.Id));
                    JigsawCheckpoint.Capture(native, RoundTrip(pending.CreateSave()));
                    JigsawNativeSession.Restore(native);
                    Check(Select() == selected, "Restored current node must route like the pending entry.");

                    string? Select()
                    {
                        Check(native.CurrentMapCoord == coord && JigsawJourneyRailwayNative.IsCurrentNodeStation(native) == station,
                            "The same native coordinate must follow the active logical node.");
                        Check((bool)plan.GetMethod("IsJourneyDualBossMap")!.Invoke(null, [native, native.Map])!, "Missing dual boss proxy.");
                        var proxy = plan.GetMethod("Resolve")!.Invoke(null, [native, native.Map])!;
                        Check((bool)plan.GetMethod("IsRailStation")!.Invoke(proxy, [coord])! == station &&
                            (bool)plan.GetMethod("IsJunctionStation")!.Invoke(proxy, [coord])! == map.IsJourneyJunction(id) &&
                            (int)plan.GetProperty("StartRow")!.GetValue(proxy)! == 0, "Invalid projected railway plan.");
                        object?[] args = [act, type, null];
                        bool routed = (bool)select.Invoke(null, args)!;
                        var encounter = args[2] as EncounterModel;
                        Check(station ? routed && encounter != null && scope.Pool(pool).Any(e => e.Id == encounter.Id)
                            : !routed && encounter == null, $"Wrong {type} routing at node {id}.");
                        return encounter?.Id.Entry;
                    }
                }
            }
        }
        finally
        {
            JigsawNativeSession.TryGet(native)?.Close();
            manager.CleanUp(false);
        }
        return Task.CompletedTask;
    }

    private static JigsawRun Approach(JigsawRun source, int id)
    {
        var map = RoundTrip(source.CreateSave());
        var parent = map.Bosses.IndependentApproaches(map.Edges);
        var path = new Stack<int>();
        for (int node = id; node != 0; node = parent[node])
            path.Push(node);
        while (path.TryPop(out int node))
        {
            var entry = map.BeginEnter(node) ?? throw new InvalidOperationException($"Cannot approach {node}.");
            if (node == id)
                return map;
            Ok(map.ConfirmEnter(entry.Id));
            Ok(map.RecordRoomCompletion(1));
            Ok(map.CompleteRoom(entry.Id));
        }
        throw new InvalidOperationException("No destination.");
    }

    internal sealed class JourneyScope(Assembly assembly) : IDisposable
    {
        private readonly List<Type> injected = [];
        internal Assembly Assembly => assembly;
        internal Type Act => assembly.GetType(JigsawJourneyBosses.ActType, true)!;
        internal IReadOnlyList<EncounterModel> Pool(string name) =>
            (IReadOnlyList<EncounterModel>)Act.GetProperty(name)!.GetValue(null)!;

        internal static JourneyScope Load()
        {
            string path = Environment.GetEnvironmentVariable("ALLMATTERS_THINGS_DLL") is { Length: > 0 } configured
                ? configured : @"E:\SteamLibrary\steamapps\workshop\content\2868840\3747607944\STS2_Things.dll";
            if (!File.Exists(path))
                throw new FileNotFoundException("Railway routing requires STS2_Things.dll.", path);
            var context = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!;
            var implementation = context.Assemblies.FirstOrDefault(a => a.GetType(JigsawJourneyBosses.ActType) != null);
            if (implementation == null)
            {
                var bootstrap = context.LoadFromAssemblyPath(Path.GetFullPath(path));
                using var stream = bootstrap.GetManifestResourceStream("STS2_Things.Implementations.v115.0.dll")
                    ?? throw new FileNotFoundException("Missing embedded Things v115.0 implementation.", path);
                implementation = context.LoadFromStream(stream);
            }
            var scope = new JourneyScope(implementation);
            try
            {
                foreach (var name in new[]
                {
                    "ThingsImaginationBeastBossEncounter", "ThingsSunAndMoonBossEncounter",
                    "ThingsTicketInspectorEncounter", "ThingsDiningCarWaiterEncounter", "ThingsTeapotCrabSeagullEncounter",
                    "ThingsFoghornSignalmanEncounter", "ThingsBrakeFiendEncounter", "ThingsCoalbellyFurnaceEncounter",
                    "ThingsCorsairGalleonEncounter"
                })
                    scope.Inject(implementation.GetType("STS2_Things.Encounters." + name, true)!);
                scope.Inject(scope.Act);
                return scope;
            }
            catch
            {
                scope.Dispose();
                throw;
            }
        }

        private void Inject(Type type)
        {
            if (ModelDb.Contains(type))
                return;
            ModelDb.Inject(type);
            injected.Add(type);
        }

        public void Dispose()
        {
            foreach (var type in injected)
                ModelDb.Remove(type);
        }
    }
}
