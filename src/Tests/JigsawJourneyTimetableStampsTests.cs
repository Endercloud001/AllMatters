using System.Reflection;
using System.Resources;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using AllMatters.Jigsaw;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.RelicPools;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;
using MegaCrit.Sts2.Core.Unlocks;

internal static class JigsawJourneyTimetableStampsTests
{
    private const string ActType = "STS2_Things.Acts.ThingsJourney";
    private const string EventType = "STS2_Things.Events.ThingsStampBookEvent";
    private const string SundialType = "STS2_Things.Events.ThingsEclipsedSundial";
    private const string GnomonType = "STS2_Things.Relics.ThingsEclipseGnomon";
    private const string BlurType = "STS2_Things.Relics.ThingsBlurSundial";
    private const string DevourerType = "STS2_Things.Encounters.ThingsEclipseDevourerEncounter";
    private const string QuestType = "STS2_Things.Cards.ThingsStampBookQuest";
    private const string TimetableType = "STS2_Things.Relics.ThingsStarRailTimetable";
    private const string GildedPassType = "STS2_Things.Relics.ThingsGildedPass";
    private const string CorridorBossEncounterType = "STS2_Things.Encounters.ThingsImaginationBeastBossEncounter";
    private const string RailBossEncounterType = "STS2_Things.Encounters.ThingsSunAndMoonBossEncounter";
    private const string BossHelperType = "STS2_Things.Map.Journey.JourneyTopBarBossIconHelpers";
    private const string PlanType = "STS2_Things.Map.Journey.JourneyRailwayPlan";
    private const string WinTimePatchType = "STS2_Things.Map.Journey.JourneyBossWinTimePatch";
    private const string DefaultThingsPath = @"E:\SteamLibrary\steamapps\workshop\content\2868840\3747607944\STS2_Things.dll";
    private const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        yield return ("Jigsaw Journey stamp and timetable EnsureInstalled follows optional Things availability, is idempotent under concurrency, and rejects missing or non-Journey maps", Installation);
        yield return ("Jigsaw Journey real DLL stamp reachability, quest rest-shop API, timetable, and top bar signatures are verified inside an isolated collectible load context", RealDllProbe);
        yield return ("Jigsaw Journey all-category stamp reachability requires unvisited rail, corridor, and rest-or-shop nodes through non-Boss Jigsaw edges", Reachability);
        yield return ("Jigsaw Journey real stamp event IsAllowed uses Jigsaw rest and shop reachability", RealEventAllowed);
        yield return ("Jigsaw Journey event options lock only the zero-step stamp book and allow leaving without removable cards", StampOptions);
        yield return ("Jigsaw Journey event options let the sundial force the next railway elite and then resume train encounters", SundialOptions);
        yield return ("Jigsaw Journey event options find an elite on another open branch but exclude both Boss exits and preserve native eligibility", SundialBranches);
        yield return ("Jigsaw Journey stamp quest rest and shop stamps are idempotent and complete with the gilded pass across saves", QuestCompletion);
        yield return ("Jigsaw Journey Ancient room entry stamps neither the quest nor the timetable", AncientEntry);
        yield return ("Jigsaw Journey timetable triggers rail heal gold and corridor draw and restores pending state", Timetable);
        yield return ("Jigsaw Journey Sun Moon boss projection counts as the rail boss station for the timetable", SunMoonBoss);
        yield return ("Jigsaw Journey top bar helpers report the other boss in A10+ first fights and after a first-win restore", TopBarAndRestore);
        yield return ("Jigsaw Journey boss win time patch clears the timer after the first A10+ boss and freezes on the final or A0-A9 win", WinTime);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    private static void Ok(JigsawResult result) => Check(result.Success, result.Reason);

    private static string ThingsPath()
    {
        string path = Environment.GetEnvironmentVariable("ALLMATTERS_THINGS_DLL") is { Length: > 0 } configured
            ? configured : DefaultThingsPath;
        if (!File.Exists(path))
            throw new FileNotFoundException("STS2_Things.dll is required for Journey timetable and stamp tests.", path);
        return Path.GetFullPath(path);
    }

    private static bool ThingsLoaded()
    {
        return AppDomain.CurrentDomain.GetAssemblies().Any(assembly =>
        {
            try { return assembly.GetType(ActType, false) != null; }
            catch { return false; }
        });
    }

    private static Task Installation()
    {
        bool loaded = ThingsLoaded();
        Check(JigsawJourneyTimetableStamps.EnsureInstalled() == loaded,
            "Journey stamp/timetable installation succeeds exactly when STS2_Things is loaded.");
        Check(JigsawJourneyTimetableStamps.EnsureInstalled() == loaded,
            "Repeated Journey stamp/timetable installation is idempotent.");
        var concurrent = Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => JigsawJourneyTimetableStamps.EnsureInstalled()))).GetAwaiter().GetResult();
        Check(concurrent.All(result => result == loaded),
            "Concurrent Journey stamp/timetable installation calls agree without racing.");
        Check(JigsawJourneyTimetableStamps.IsInstalled == loaded,
            "The installed flag agrees with optional mod availability.");
        Check(!JigsawJourneyTimetableStamps.CanReachAllStampCategories(null),
            "A missing map degrades to an unreachable stamp plan.");
        Check(!JigsawJourneyTimetableStamps.CanReachRestAndShop(null),
            "A missing map degrades to unreachable rest and shop stamps.");
        Check(!JigsawJourneyTimetableStamps.CanReachAllStampCategories(JigsawRun.Create(1)),
            "A non-Journey map degrades to an unreachable stamp plan.");
        Check(!JigsawJourneyTimetableStamps.CanReachRestAndShop(JigsawRun.Create(1)),
            "A non-Journey map degrades to unreachable rest and shop stamps.");
        return Task.CompletedTask;
    }

    private static bool HostThingsLoaded()
    {
        var context = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly);
        return context != null && context.Assemblies.Any(assembly =>
        {
            try { return assembly.GetType(ActType, false) != null; }
            catch { return false; }
        });
    }

    private static Task RealDllProbe()
    {
        string path = ThingsPath();
        bool loadedBefore = HostThingsLoaded();
        var weak = ProbeSignatures(path, out bool unloading);
        Check(unloading, "Journey signature probing must trigger collectible load context Unloading.");
        for (int i = 0; i < 10 && weak.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Check(HostThingsLoaded() == loadedBefore, "Journey signature probing must not load STS2_Things into the host load context.");
        return Task.CompletedTask;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ProbeSignatures(string path, out bool unloading)
    {
        var hostAlc = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly) ?? AssemblyLoadContext.Default;
        var probeAlc = new AssemblyLoadContext("JigsawJourneyTimetableStampsProbe", isCollectible: true);
        bool unloaded = false;
        probeAlc.Unloading += _ => unloaded = true;
        unloading = false;
        probeAlc.Resolving += (_, name) => hostAlc.Assemblies.FirstOrDefault(
            assembly => string.Equals(assembly.GetName().Name, name.Name, StringComparison.OrdinalIgnoreCase));
        try
        {
            using var shellStream = File.OpenRead(path);
            var shell = probeAlc.LoadFromStream(shellStream);
            var resource = shell.GetManifestResourceNames().SingleOrDefault(
                name => name.EndsWith("STS2_Things.Implementations.v115.0.dll", StringComparison.Ordinal));
            Check(resource != null, "STS2_Things.dll must embed the v115.0 implementation assembly.");
            using var stream = shell.GetManifestResourceStream(resource!)!;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            using var implementationStream = new MemoryStream(buffer.ToArray());
            var implementation = probeAlc.LoadFromStream(implementationStream);
            var eventType = implementation.GetType(EventType, true)!;
            var restAndShop = eventType.GetMethod("CanReachRestAndShop", AnyStatic, null, [typeof(IRunState)], null);
            var stampCategories = eventType.GetMethod("CanReachAllStampCategories", AnyStatic, null, [typeof(IRunState)], null);
            var reachability = restAndShop ?? stampCategories;
            Check(reachability != null && reachability.IsStatic && reachability.ReturnType == typeof(bool) &&
                reachability.GetParameters() is [{ ParameterType: var state }] && state == typeof(IRunState),
                "ThingsStampBookEvent exposes private static bool CanReachRestAndShop(IRunState) or CanReachAllStampCategories(IRunState).");
            var questType = implementation.GetType(QuestType, true)!;
            foreach (string propertyName in new[] { "HasRestStamp", "HasShopStamp" })
            {
                var property = questType.GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                Check(property?.GetCustomAttributesData().Any(attribute => attribute.AttributeType.Name == "SavedPropertyAttribute") == true,
                    $"ThingsStampBookQuest.{propertyName} is a saved property.");
            }
            foreach (string methodName in new[] { "NeedsRestStamp", "NeedsShopStamp" })
            {
                var method = questType.GetMethod(methodName, AnyStatic, null, [typeof(Player)], null);
                Check(method != null && method.IsStatic && method.ReturnType == typeof(bool) &&
                    method.GetParameters() is [{ ParameterType: var player }] && player == typeof(Player),
                    $"ThingsStampBookQuest exposes static bool {methodName}(Player).");
            }
            var markRest = questType.GetMethod("MarkRestStampAsync", AnyStatic, null, [typeof(Player)], null);
            Check(markRest != null && markRest.IsStatic && markRest.ReturnType == typeof(Task<(bool, bool)>) &&
                markRest.GetParameters() is [{ ParameterType: var restPlayer }] && restPlayer == typeof(Player),
                "ThingsStampBookQuest exposes static Task<(bool, bool)> MarkRestStampAsync(Player).");
            var markShop = questType.GetMethod("MarkShopStampAsync", AnyStatic, null, [typeof(Player)], null);
            Check(markShop != null && markShop.IsStatic && markShop.ReturnType == typeof(Task<bool>) &&
                markShop.GetParameters() is [{ ParameterType: var shopPlayer }] && shopPlayer == typeof(Player),
                "ThingsStampBookQuest exposes static Task<bool> MarkShopStampAsync(Player).");
            var questEntered = questType.GetMethod("AfterRoomEntered",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
                null, [typeof(AbstractRoom)], null);
            Check(questEntered == null || questEntered.ReturnType == typeof(Task),
                "ThingsStampBookQuest optionally declares Task AfterRoomEntered(AbstractRoom).");
            var timetableType = implementation.GetType(TimetableType, true)!;
            var timetableEntered = timetableType.GetMethod("AfterRoomEntered",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
                null, [typeof(AbstractRoom)], null);
            Check(timetableEntered != null && !timetableEntered.IsStatic && timetableEntered.ReturnType == typeof(Task),
                "ThingsStarRailTimetable exposes Task AfterRoomEntered(AbstractRoom).");
            foreach (string propertyName in new[] { "LastTriggeredTotalFloor", "PendingTurnOneDraw" })
            {
                var property = timetableType.GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                Check(property?.GetCustomAttributesData().Any(attribute => attribute.AttributeType.Name == "SavedPropertyAttribute") == true,
                    $"ThingsStarRailTimetable.{propertyName} is a saved property.");
            }
            var helpers = implementation.GetType(BossHelperType, true)!;
            var isInFirst = helpers.GetMethod("IsInFirstBossA10", AnyStatic, null, [typeof(IRunState)], null);
            var remaining = helpers.GetMethod("GetRemainingBossInA10FirstFight", AnyStatic, null, [typeof(IRunState)], null);
            Check(isInFirst != null && isInFirst.ReturnType == typeof(bool) &&
                remaining != null && remaining.ReturnType == typeof(EncounterModel),
                "JourneyTopBarBossIconHelpers exposes the first-boss-A10 and remaining-boss queries.");
            var plan = implementation.GetType(PlanType, true)!;
            Check(plan.GetMethod("GetBossesDefeatedInCurrentAct", AnyStatic, null, [typeof(IRunState)], null)?.ReturnType == typeof(int) &&
                plan.GetMethod("IsDualBossA10Active", AnyStatic, null, [typeof(IRunState)], null)?.ReturnType == typeof(bool),
                "JourneyRailwayPlan exposes the boss-count and A10 dual-boss queries.");
            foreach (string patchType in new[]
            {
                "STS2_Things.Map.Journey.JourneyTopBarRoomEnteredPatch",
                "STS2_Things.Map.Journey.JourneyTopBarRefreshBossIconPatch",
                WinTimePatchType
            })
                Check(implementation.GetType(patchType, true) != null, $"{patchType} exists in the real implementation assembly.");
            return new WeakReference(probeAlc, trackResurrection: true);
        }
        finally
        {
            probeAlc.Unload();
            unloading = unloaded;
        }
    }

    private static Task Reachability()
    {
        var nodes = new[] { (5, JigsawRoom.Unknown), (1, JigsawRoom.Combat), (2, JigsawRoom.Combat), (3, JigsawRoom.Rest) };
        var edges = new[] { (0, 5), (5, 1), (5, 2), (5, 3), (1, 4), (2, 8) };
        JigsawRun FullMap(bool high = false) => SyntheticMap(nodes, edges, [1], [], null, high);
        JigsawRun State(JigsawRun map, int[] visited, int[]? completed = null, int? current = null, int? pending = null) =>
            SetMapState(map, visited, completed, current, pending);

        Check(Reachable(State(FullMap(), [0, 5], current: 5)),
            "Unvisited reachable rail, corridor, and rest-or-shop nodes satisfy all stamp categories from the current node.");
        Check(Reachable(State(FullMap(), [0], pending: 5)),
            "Unvisited reachable rail, corridor, and rest-or-shop nodes satisfy all stamp categories from the pending destination.");
        var sharedJunctionNodes = new[] { (5, JigsawRoom.Unknown), (1, JigsawRoom.Rest), (2, JigsawRoom.Combat) };
        var sharedJunctionEdges = new[] { (0, 5), (5, 1), (5, 2), (2, 8) };
        Check(Reachable(State(SyntheticMap(sharedJunctionNodes, sharedJunctionEdges, [1], [1], null), [0, 5], current: 5)),
            "A shared-track junction station supplies its rail and service categories while a corridor node fills the third.");
        var shopServiceNodes = new[] { (5, JigsawRoom.Unknown), (1, JigsawRoom.Combat), (2, JigsawRoom.Combat), (3, JigsawRoom.Shop) };
        Check(Reachable(State(SyntheticMap(shopServiceNodes, edges, [1], [], null), [0, 5], current: 5)),
            "A reachable Shop node fills the service category as an alternative to a Rest node.");
        Check(!Reachable(State(SyntheticMap(nodes, edges, [], [], null), [0, 5], current: 5)),
            "A missing rail station rejects all-category stamp reachability.");
        Check(!Reachable(State(SyntheticMap(nodes, edges, [1, 2, 3], [], null), [0, 5], current: 5)),
            "A missing corridor node rejects all-category stamp reachability even when every service node is a station.");
        var noServiceNodes = new[] { (5, JigsawRoom.Unknown), (1, JigsawRoom.Combat), (2, JigsawRoom.Combat), (3, JigsawRoom.Combat) };
        Check(!Reachable(State(SyntheticMap(noServiceNodes, edges, [1], [], null), [0, 5], current: 5)),
            "A missing rest and shop service node rejects all-category stamp reachability.");
        Check(!Reachable(State(FullMap(), [0, 5, 1, 2, 3], current: 5)),
            "Visited nodes cannot fill any missing stamp category.");
        var disconnectedEdges = new[] { (0, 5), (5, 1), (5, 2), (1, 4), (2, 8) };
        Check(!Reachable(State(SyntheticMap(nodes, disconnectedEdges, [1], [], null), [0, 5], current: 5)),
            "A disconnected service subgraph cannot fill the missing service category.");
        var behindSecondBossEdges = new[] { (0, 5), (5, 8), (8, 1), (5, 2), (5, 3) };
        Check(!Reachable(State(SyntheticMap(nodes, behindSecondBossEdges, [1], [], null), [0, 5], current: 5)),
            "A rail station reachable only through the Sun Moon Boss cannot fill the rail stamp.");
        var behindCorridorBossEdges = new[] { (0, 5), (5, 4), (4, 2), (5, 1), (5, 3) };
        Check(!Reachable(State(SyntheticMap(nodes, behindCorridorBossEdges, [1, 3], [], null), [0, 5], current: 5)),
            "A corridor node reachable only through the corridor Boss cannot fill the corridor stamp.");
        var ancientOnlyNodes = new[] { (5, JigsawRoom.Unknown), (1, JigsawRoom.Combat), (3, JigsawRoom.Rest) };
        var ancientOnlyEdges = new[] { (5, 0), (0, 1), (0, 3) };
        Check(!Reachable(State(SyntheticMap(ancientOnlyNodes, ancientOnlyEdges, [1, 3], [], null), [5], [0], current: 5)),
            "Ancient is never counted as a corridor station or service fill.");
        var ancientStationNodes = new[] { (5, JigsawRoom.Unknown), (1, JigsawRoom.Combat), (2, JigsawRoom.Rest) };
        var ancientStationEdges = new[] { (0, 5), (5, 1), (5, 2), (1, 8), (2, 4) };
        Check(!Reachable(State(SyntheticMap(ancientStationNodes, ancientStationEdges, [0], [], null), [0, 5], current: 5)),
            "An Ancient station designation never fills the rail stamp category.");
        var ancientTransitEdges = new[] { (0, 5), (0, 1), (5, 2), (5, 3) };
        Check(!Reachable(State(SyntheticMap(nodes, ancientTransitEdges, [1], [], null), [0, 5], current: 5)),
            "Ancient cannot be re-entered as transit to reach a rail station behind it.");
        Check(!Reachable(State(FullMap(), [0, 5, 4], current: 4)),
            "Staying on any Boss node rejects all-category stamp reachability.");
        Check(!Reachable(State(FullMap(), [0], pending: 8)),
            "Pending entry into a Boss node rejects all-category stamp reachability.");
        Check(!Reachable(State(FullMap(high: true), [0, 5, 4], completed: [0, 4], current: 5)),
            "After an A10+ first Boss win only the remaining Boss is reachable, so stamps fail.");
        var preExploration = State(FullMap(), [0, 5], current: 5);
        AccessTools.Field(typeof(JigsawRun), "<Phase>k__BackingField")!.SetValue(preExploration, JigsawPhase.Ancient);
        Check(!Reachable(preExploration), "A non-exploration Journey phase rejects all-category stamp reachability.");
        return Task.CompletedTask;
    }

    private static bool Reachable(JigsawRun map) => JigsawJourneyTimetableStamps.CanReachAllStampCategories(map);

    private static JigsawRun SyntheticMap(
        IEnumerable<(int Id, JigsawRoom Room)> nodes,
        IEnumerable<(int A, int B)> edges,
        int[] stations,
        int[] junctions,
        EncounterModel[]? order,
        bool highAscension = false)
    {
        var nodeList = nodes.ToList();
        if (!nodeList.Any(node => node.Room == JigsawRoom.Boss))
            nodeList.Add((4, JigsawRoom.Boss));
        if (!nodeList.Any(node => node.Room == JigsawRoom.SecondBoss))
            nodeList.Add((8, JigsawRoom.SecondBoss));
        var pieceNodes = nodeList.Select((node, index) => new JigsawPieceNode(node.Id, new GridPoint(index * 2, 0), node.Room, node.Room)
        {
            EncounterEntry = node.Room switch
            {
                JigsawRoom.Boss => order?[0].Id.Entry ?? "Corridor",
                JigsawRoom.SecondBoss => order?[1].Id.Entry ?? "SunMoon",
                _ => null
            }
        }).ToArray();
        var piece = new JigsawPiece(1, JigsawShape.I, pieceNodes, Array.Empty<JigsawEdge>());
        var map = new JigsawRun(new[] { piece }, 15, new ulong[] { 1 }, new ulong[] { 1 },
            journey: true, journeyHighAscension: highAscension);
        var placements = (Dictionary<int, JigsawPlacement>)AccessTools.Field(typeof(JigsawRun), "placements")!.GetValue(map)!;
        placements[1] = new JigsawPlacement(1, new GridPoint(0, 0), 0);
        var external = (List<JigsawEdge>)AccessTools.Field(typeof(JigsawRun), "external")!.GetValue(map)!;
        external.AddRange(edges.Select(edge => new JigsawEdge(edge.A, edge.B)));
        AccessTools.Field(typeof(JigsawRun), "journeyRailways")!.SetValue(map,
            new JigsawJourneyRailwayState(Array.Empty<int[]>(), Array.Empty<JigsawEdge>(), stations, junctions));
        AccessTools.Field(typeof(JigsawRun), "<Phase>k__BackingField")!.SetValue(map, JigsawPhase.Ancient);
        Ok(map.CompleteAncient(1));
        Ok(map.Continue(1));
        return map;
    }

    private static JigsawRun SetMapState(JigsawRun map, int[] visited, int[]? completed = null, int? current = null, int? pending = null)
    {
        var visitedSet = (HashSet<int>)AccessTools.Field(typeof(JigsawRun), "visited")!.GetValue(map)!;
        visitedSet.Clear();
        visitedSet.UnionWith(visited);
        var completedSet = (HashSet<int>)AccessTools.Field(typeof(JigsawRun), "completed")!.GetValue(map)!;
        completedSet.Clear();
        completedSet.UnionWith(completed ?? new[] { 0 });
        AccessTools.Field(typeof(JigsawRun), "<CurrentNode>k__BackingField")!.SetValue(map, current);
        AccessTools.Field(typeof(JigsawRun), "<PendingEntry>k__BackingField")!.SetValue(map,
            pending is int node ? new JigsawEnterAttempt(1, node) : null);
        return map;
    }

    private static RunState NewJourneyNative(Scope scope, int ascension, string seed, out EncounterModel[] order)
    {
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var run = RunState.CreateForTest([player],
            acts: [ModelDb.GetById<ActModel>(ModelDb.GetId(scope.JourneyActType))],
            ascensionLevel: ascension, seed: seed);
        var act = run.Acts[run.CurrentActIndex];
        var rooms = new RoomSet
        {
            Boss = (EncounterModel)scope.Pool("AllCorridorBossEncounters").Single(),
            SecondBoss = (EncounterModel)scope.Pool("AllRailBossEncounters").Single(),
            Ancient = ModelDb.AllAncients.First()
        };
        rooms.events.Add(ModelDb.GetById<EventModel>(ModelDb.GetId(scope.EventModelType)));
        rooms.normalEncounters.Add(ModelDb.AllEncounters.First(model => model.RoomType == RoomType.Monster));
        rooms.eliteEncounters.Add(ModelDb.AllEncounters.First(model => model.RoomType == RoomType.Elite));
        AccessTools.Field(typeof(ActModel), "_rooms")!.SetValue(act, rooms);
        order = JigsawJourneyBosses.Order(run);
        return run;
    }

    private static JourneyHost CreateHost(
        Scope scope,
        IEnumerable<(int Id, JigsawRoom Room)> nodes,
        IEnumerable<(int A, int B)> edges,
        int[] stations,
        int[] junctions,
        int ascension = 0,
        string seed = "JOURNEY_TIMETABLE_HOST")
    {
        var native = NewJourneyNative(scope, ascension, seed, out var order);
        var map = SyntheticMap(nodes, edges, stations, junctions, order, ascension >= 10);
        return new JourneyHost(native, map, order);
    }

    private sealed class JourneyHost : IDisposable
    {
        internal RunState Native { get; }
        internal JigsawRun Map { get; }
        internal EncounterModel[] Order { get; }
        private bool disposed;

        internal JourneyHost(RunState native, JigsawRun map, EncounterModel[] order)
        {
            Native = native;
            Map = map;
            Order = order;
            Native.Map = new StubJourneyMap();
            Native.AppendToMapPointHistory(MapPointType.Ancient, RoomType.Event, null);
            RunManager.Instance.SetUpTest(Native, new NetSingleplayerGameService());
            try
            {
                JigsawJourneyTimetableStamps.EnsureInstalled();
                var session = JigsawNativeSession.Enable(Native);
                AccessTools.Method(typeof(JigsawNativeSession), "SetActMap")!.Invoke(session, [Map, Order]);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal MapPoint Project(JigsawRoom room)
        {
            int row = Math.Max(0, (Native.MapPointHistory.ElementAtOrDefault(Native.CurrentActIndex)?.Count ?? 1) - 1);
            var projection = JigsawEntryProjection.Append(Native.Map, row, room, Map.Bosses.Parallel);
            Native.Map = projection.Map;
            Native.AddVisitedMapCoord(projection.Point.coord);
            return projection.Point;
        }

        internal async Task<JigsawEnterAttempt> EnterRoom(int node)
        {
            var attempt = Map.BeginEnter(node) ?? throw new InvalidOperationException($"Cannot enter Journey node {node}.");
            Ok(Map.ConfirmEnter(attempt.Id));
            var room = Map.ResolvedRoom(node);
            var point = Project(room);
            var roomType = RoomTypeFor(room);
            Native.AppendToMapPointHistory(point.PointType, roomType, null);
            var testRoom = new TestRoom(roomType);
            Native.PushRoom(testRoom);
            try
            {
                await Hook.AfterRoomEntered(Native, testRoom);
            }
            finally
            {
                Native.PopCurrentRoom();
            }
            return attempt;
        }

        internal void LeaveRoom(JigsawEnterAttempt attempt)
        {
            Ok(Map.RecordRoomCompletion(1));
            Ok(Map.CompleteRoom(attempt.Id));
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            JigsawNativeSession.TryGet(Native)?.Close();
            if (ReferenceEquals(RunManager.Instance.DebugOnlyGetState(), Native))
                RunManager.Instance.CleanUp(false);
        }
    }

    private static RoomType RoomTypeFor(JigsawRoom room) => room switch
    {
        JigsawRoom.Combat => RoomType.Monster,
        JigsawRoom.Unknown => RoomType.Event,
        JigsawRoom.Elite => RoomType.Elite,
        JigsawRoom.Shop => RoomType.Shop,
        JigsawRoom.Rest => RoomType.RestSite,
        JigsawRoom.Treasure => RoomType.Treasure,
        JigsawRoom.Boss or JigsawRoom.SecondBoss => RoomType.Boss,
        _ => throw new InvalidOperationException($"Journey room {room} cannot be entered.")
    };

    private static async Task<CardModel> AddQuest(Scope scope, JourneyHost host)
    {
        var player = host.Native.Players[0];
        var canonical = ModelDb.GetById<CardModel>(ModelDb.GetId(scope.QuestModelType));
        var quest = host.Native.CreateCard(canonical, player);
        await CardPileCmd.Add(quest, player.Deck);
        Check(quest.Owner == player && quest.Pile == player.Deck && quest.Pile?.Type == PileType.Deck,
            "The real Things stamp quest card is owned by the player deck.");
        return quest;
    }

    private static async Task<RelicModel> AddTimetable(Scope scope, JourneyHost host)
    {
        var player = host.Native.Players[0];
        var relic = ModelDb.GetById<RelicModel>(ModelDb.GetId(scope.TimetableModelType)).ToMutable();
        await RelicCmd.Obtain(relic, player);
        Check(player.Relics.Contains(relic), "The real Star Rail Timetable relic is owned by the player.");
        return relic;
    }

    private static T Property<T>(object instance, string name)
    {
        var property = instance.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Check(property != null, $"{instance.GetType().FullName} must expose {name}.");
        return (T)property!.GetValue(instance)!;
    }

    private static bool HasFlag(object model, string name) => Property<bool>(model, name);

    private static decimal Stamps(CardModel card) => card.DynamicVars["Stamps"].BaseValue;

    private static void SetResolvedRoom(JigsawRun map, int node, JigsawRoom room)
    {
        var resolved = (Dictionary<int, JigsawRoom>)AccessTools.Field(typeof(JigsawRun), "resolvedRooms")!.GetValue(map)!;
        resolved[node] = room;
    }

    private static bool QuestNeeds(Scope scope, string methodName, Player player)
    {
        var method = scope.QuestModelType.GetMethod(methodName, AnyStatic, null, [typeof(Player)], null);
        Check(method != null && method.IsStatic && method.ReturnType == typeof(bool) &&
            method.GetParameters() is [{ ParameterType: var parameter }] && parameter == typeof(Player),
            $"ThingsStampBookQuest exposes static bool {methodName}(Player).");
        return (bool)method!.Invoke(null, [player])!;
    }

    private static async Task<(bool Stamped, bool CompletedGildedPass)> MarkRestStamp(Scope scope, Player player)
    {
        var method = scope.QuestModelType.GetMethod("MarkRestStampAsync", AnyStatic, null, [typeof(Player)], null);
        Check(method != null && method.IsStatic && method.ReturnType == typeof(Task<(bool, bool)>),
            "ThingsStampBookQuest exposes static Task<(bool, bool)> MarkRestStampAsync(Player).");
        var task = (Task)method!.Invoke(null, [player])!;
        await task;
        var result = task.GetType().GetProperty("Result")!.GetValue(task)!;
        return ((bool)result.GetType().GetField("Item1")!.GetValue(result)!,
            (bool)result.GetType().GetField("Item2")!.GetValue(result)!);
    }

    private static async Task<bool> MarkShopStamp(Scope scope, Player player)
    {
        var method = scope.QuestModelType.GetMethod("MarkShopStampAsync", AnyStatic, null, [typeof(Player)], null);
        Check(method != null && method.IsStatic && method.ReturnType == typeof(Task<bool>),
            "ThingsStampBookQuest exposes static Task<bool> MarkShopStampAsync(Player).");
        return await (Task<bool>)method!.Invoke(null, [player])!;
    }

    private static Player RoundTripPlayer(Player player)
    {
        string json = JsonSerializer.Serialize(player.ToSerializable(), JsonSerializationUtility.GetTypeInfo<SerializablePlayer>());
        return Player.FromSerializable(JsonSerializer.Deserialize(json, JsonSerializationUtility.GetTypeInfo<SerializablePlayer>())!);
    }

    private static EncounterModel MutableEncounter(EncounterModel encounter) =>
        ModelDb.GetById<EncounterModel>(ModelDb.GetId(encounter.GetType())).ToMutable();

    private static async Task RealEventAllowed()
    {
        using var scope = Scope.Load();
        using var eventScope = HeadlessCombatInProgress.EnterEvent();
        var restShopNodes = new[] { (5, JigsawRoom.Unknown), (1, JigsawRoom.Combat), (2, JigsawRoom.Rest), (3, JigsawRoom.Shop) };
        var restShopEdges = new[] { (0, 5), (5, 1), (1, 2), (1, 3), (2, 4), (3, 8) };
        bool Allowed(
            string seed,
            IEnumerable<(int Id, JigsawRoom Room)> nodes,
            IEnumerable<(int A, int B)> edges,
            int[]? stations = null,
            int ascension = 0,
            Action<JigsawRun>? configure = null)
        {
            using var host = CreateHost(scope, nodes, edges, stations ?? Array.Empty<int>(), Array.Empty<int>(),
                ascension: ascension, seed: seed);
            configure?.Invoke(host.Map);
            if (host.Map.PendingEntry == null && host.Map.CurrentNode == null)
                host.Map.BeginEnter(5);
            var model = ModelDb.GetById<EventModel>(ModelDb.GetId(scope.EventModelType)).ToMutable();
            return model.IsAllowed(host.Native);
        }

        using (var host = CreateHost(scope, restShopNodes, restShopEdges, Array.Empty<int>(), Array.Empty<int>(),
            seed: "JOURNEY_STAMP_EVENT"))
        {
            var eventModel = ModelDb.GetById<EventModel>(ModelDb.GetId(scope.EventModelType)).ToMutable();
            var pending = host.Map.BeginEnter(5) ?? throw new InvalidOperationException("Cannot approach the stamp event node.");
            Check(host.Map.PendingEntry?.NodeId == 5 && host.Map.CurrentNode == null,
                "The stamp event selection call reads the pending destination.");
            Check(eventModel.IsAllowed(host.Native),
                "The real stamp event is allowed when unvisited Rest and Shop remain reachable from the pending node.");
            Check(host.Map.PendingEntry?.Id == pending.Id, "Read-only eligibility checks do not mutate the pending entry.");
            Ok(host.Map.ConfirmEnter(pending.Id));
            Check(host.Map.CurrentNode == 5 && host.Map.PendingEntry == null,
                "Confirming the Journey node advances the current node.");
            Check(eventModel.IsAllowed(host.Native),
                "The real stamp event is allowed when unvisited Rest and Shop remain reachable from the current node.");
            var visited = (HashSet<int>)AccessTools.Field(typeof(JigsawRun), "visited")!.GetValue(host.Map)!;
            visited.Add(1);
            Check(!eventModel.IsAllowed(host.Native),
                "A visited non-shop node cannot be crossed to reach the Shop stamp.");
            visited.Remove(1);
            Check(eventModel.IsAllowed(host.Native),
                "Restoring node 1 as unvisited restores reachability to the Shop stamp.");
            await AddQuest(scope, host);
            Check(!eventModel.IsAllowed(host.Native),
                "The real stamp event keeps its native rule that a player holding the quest is ineligible.");
        }

        var visitedShopTransitNodes = new[] { (5, JigsawRoom.Unknown), (1, JigsawRoom.Shop), (2, JigsawRoom.Rest), (3, JigsawRoom.Shop) };
        var visitedShopTransitEdges = new[] { (0, 5), (5, 1), (1, 2), (1, 3), (2, 4), (3, 8) };
        Check(Allowed("JOURNEY_STAMP_EVENT_SHOP_TRANSIT_OK", visitedShopTransitNodes, visitedShopTransitEdges,
                configure: map => SetMapState(map, [0, 5, 1], current: 5)),
            "A visited Shop can be revisited as transit to reach unvisited Rest and Shop stamps.");
        Check(!Allowed("JOURNEY_STAMP_EVENT_SHOP_TRANSIT_NO_NEW_SHOP", visitedShopTransitNodes, visitedShopTransitEdges,
                configure: map => SetMapState(map, [0, 5, 1, 3], current: 5)),
            "A visited transit Shop does not itself fill the Shop stamp when no unvisited Shop remains.");

        Check(!Allowed("JOURNEY_STAMP_EVENT_NO_REST",
                new[] { (5, JigsawRoom.Unknown), (1, JigsawRoom.Combat), (3, JigsawRoom.Shop) },
                new[] { (0, 5), (5, 1), (1, 3), (3, 8) }),
            "The real stamp event is rejected when only a reachable unvisited Shop exists.");
        Check(!Allowed("JOURNEY_STAMP_EVENT_NO_SHOP",
                new[] { (5, JigsawRoom.Unknown), (1, JigsawRoom.Combat), (2, JigsawRoom.Rest) },
                new[] { (0, 5), (5, 1), (1, 2), (2, 4) }),
            "The real stamp event is rejected when only a reachable unvisited Rest exists.");
        Check(!Allowed("JOURNEY_STAMP_EVENT_VISITED", restShopNodes, restShopEdges,
                configure: map => SetMapState(map, [0, 5, 1, 2, 3], current: 5)),
            "The real stamp event is rejected when the reachable Rest and Shop nodes are already visited.");
        Check(!Allowed("JOURNEY_STAMP_EVENT_DISCONNECTED", restShopNodes,
                new[] { (0, 5), (5, 2), (2, 4), (1, 3), (3, 8) }),
            "The real stamp event is rejected when the Shop is in a disconnected subgraph.");
        Check(!Allowed("JOURNEY_STAMP_EVENT_BOSS",
                new[] { (5, JigsawRoom.Unknown), (2, JigsawRoom.Rest), (3, JigsawRoom.Shop) },
                new[] { (0, 5), (5, 4), (4, 2), (4, 3) }),
            "The real stamp event is rejected when Rest and Shop are reachable only through a Boss.");
        Check(!Allowed("JOURNEY_STAMP_EVENT_ANCIENT",
                new[] { (5, JigsawRoom.Unknown), (1, JigsawRoom.Combat), (2, JigsawRoom.Rest) },
                new[] { (0, 5), (5, 1), (5, 2), (2, 4) }, stations: [0],
                configure: map => SetResolvedRoom(map, 0, JigsawRoom.Shop)),
            "An Ancient node is never counted as a reachable Rest or Shop fill for the real stamp event.");
        Check(!Allowed("JOURNEY_STAMP_EVENT_ANCIENT_TRANSIT",
                new[] { (5, JigsawRoom.Unknown), (2, JigsawRoom.Rest), (3, JigsawRoom.Shop) },
                new[] { (0, 5), (0, 2), (0, 3) }),
            "Ancient cannot be re-entered as transit to reach Rest and Shop nodes behind it.");
        Check(!Allowed("JOURNEY_STAMP_EVENT_A10", restShopNodes, restShopEdges, ascension: 10,
                configure: map => SetMapState(map, [0, 5, 4], completed: [0, 4], current: 5)),
            "After an A10+ first Boss win the real stamp event rejects stamp reachability.");
    }

    // ThingsInit normally registers these relics before the host caches its pools.
    private static void IncludeEventRelics(RelicPoolModel __instance, ref HashSet<ModelId> __result)
    {
        if (__instance is EventRelicPool)
            __result = new HashSet<ModelId>(__result)
            {
                new("RELIC", "THINGS_ECLIPSE_GNOMON"),
                new("RELIC", "THINGS_BLUR_SUNDIAL"),
                new("RELIC", "THINGS_GILDED_PASS")
            };
    }

    // The headless host loads the Things assembly without its localization pack.
    private static EventModel EventTemplate(Scope scope, string type, params string[] options)
    {
        var model = ModelDb.GetById<EventModel>(ModelDb.GetId(scope.Assembly.GetType(type, true)!));
        string entry = model.Id.Entry;
        var keys = new Dictionary<string, string> { [entry + ".pages.INITIAL.description"] = entry };
        foreach (string option in options)
        {
            string key = entry + ".pages.INITIAL.options." + option;
            keys[key + ".title"] = option;
            keys[key + ".description"] = option;
            keys[entry + ".pages." + option + ".description"] = option;
        }
        scope.AddMissingEventKeys(keys);
        return model;
    }

    private static async Task<EventModel> Begin(EventModel canonical, Player player)
    {
        var model = canonical.ToMutable();
#if STS2_PUBLIC
        await model.BeginEvent(player, false);
#else
        await model.BeginEvent(player, null, false);
#endif
        return model;
    }

    private static async Task StampOptions()
    {
        using var scope = Scope.Load(eventOptions: true);
        using var atlases = HeadlessTestSetup.LoadAtlases("card_atlas", "relic_atlas", "ui_atlas");
        using var events = HeadlessCombatInProgress.EnterEvent();
        string previousLanguage = LocManager.Instance.Language;
        try
        {
            LocManager.Instance.SetLanguage("zhs");
            var book = EventTemplate(scope, EventType, "TAKE_BOOK", "TEAR_PAGE", "TEAR_PAGE_LOCKED");
            foreach (int steps in new[] { 2, 1, 0 })
            {
                using var host = CreateHost(scope, [(5, JigsawRoom.Unknown), (1, JigsawRoom.Rest), (2, JigsawRoom.Shop)],
                    [(0, 5), (5, 1), (5, 2)], [], [], ascension: 10);
                var player = host.Native.Players[0];
                Ok(host.Map.SetRemainingSteps(steps));
                var entry = host.Map.BeginEnter(5)!;
                await JigsawHuntingNative.SynchronizeMasks(JigsawNativeSession.TryGet(host.Native)!);
                Check(player.Relics.OfType<AllMatters.Relics.ArchitectMask>().Any() == (steps == 0),
                    "The mask is already present on zero-step entry, but not while spending the final step.");
                Check(book.IsAllowed(host.Native), "Reachable Rest and Shop keep the event itself eligible even at zero steps.");
                var pending = await Begin(book, player);
                Ok(host.Map.ConfirmEnter(entry.Id));
                var current = await Begin(book, player);
                foreach (var model in new[] { current, pending })
                {
                    var take = model.CurrentOptions[0];
                    Check(take.TextKey.EndsWith(".TAKE_BOOK") && take.IsLocked == (steps <= 1) &&
                        model.CurrentOptions.Count == 2 && !model.CurrentOptions[1].IsLocked &&
                        model.CurrentOptions[1].TextKey.EndsWith(".TEAR_PAGE"),
                        $"With {steps} steps before entry, take-book lock was {take.IsLocked} and tear-page must remain available.");
                    if (!take.IsLocked)
                        continue;
                    Check(take.Description.GetFormattedText() == "受到建筑师的惩罚" && take.HoverTips.Any(),
                        "The locked book explains the Architect penalty verbatim and retains its preview.");
                    await take.Chosen();
                    Check(!take.WasChosen && !model.IsFinished && player.Deck.Cards.All(c => c.GetType().FullName != QuestType),
                        "Choosing the disabled book cannot grant the quest or finish the event.");
                }
                if (steps != 0)
                    continue;
                foreach (var card in player.Deck.Cards.ToArray())
                    player.Deck.RemoveInternal(card);
                var teammate = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 2);
                host.Native.AddPlayerDebug(teammate, -1);
                var sync = RunManager.Instance.EventSynchronizer;
                sync.BeginEvent(book);
                var noCards = sync.GetEventForPlayer(player);
                var other = sync.GetEventForPlayer(teammate);
                Check(noCards.CurrentOptions[0].IsLocked && noCards.CurrentOptions[1].IsLocked,
                    "No removable cards must keep the native tear-page lock.");
                var leave = noCards.CurrentOptions.Single(option => !option.IsLocked);
                sync.ChooseLocalOption(noCards.CurrentOptions.ToList().IndexOf(leave));
                await sync.AwaitPendingOptionTasks();
                Check(noCards.IsFinished && noCards.Description?.GetFormattedText() == "不收下集章册。" &&
                    noCards.CurrentOptions.Count == 0 && player.Deck.Cards.Count == 0,
                    "Only the empty-handed owner reaches the finish page for native Proceed.");
                Check(!other.IsFinished && other.CurrentOptions.Any(o => !o.IsLocked && o.TextKey.EndsWith(".TEAR_PAGE")),
                    "The other owner can still tear a page after the first owner leaves.");
                JigsawNativeSession.TryGet(host.Native)!.Close();
                Check(!(await Begin(book, player)).CurrentOptions[0].IsLocked,
                    "Without the Jigsaw session, Things still allows taking the book.");
            }
        }
        finally { LocManager.Instance.SetLanguage(previousLanguage); }
    }

    private static async Task SundialOptions()
    {
        using var scope = Scope.Load(eventOptions: true);
        using var atlases = HeadlessTestSetup.LoadAtlases("card_atlas", "relic_atlas", "ui_atlas");
        using var events = HeadlessCombatInProgress.EnterEvent();
        var sundial = EventTemplate(scope, SundialType, "FACE_ECLIPSE", "FACE_ECLIPSE_NO_ELITE", "BLUR_DIAL", "LEAVE");
        using var host = CreateHost(scope, [(5, JigsawRoom.Unknown), (1, JigsawRoom.Elite), (2, JigsawRoom.Elite)],
            [(0, 5), (5, 1), (1, 2)], [1, 2], [], ascension: 10);
        var player = host.Native.Players[0];
        var entry = await host.EnterRoom(5);
        Check(host.Native.CurrentMapPoint!.Children.Count == 0 && host.Map.VotingDestinations.Contains(1),
            "The projected event has no native children while the next puzzle station is an elite.");
        var sync = RunManager.Instance.EventSynchronizer;
        sync.BeginEvent(sundial);
        var model = sync.GetLocalEvent();
        Check(!model.CurrentOptions[0].IsLocked && model.CurrentOptions[0].TextKey.EndsWith(".FACE_ECLIPSE"),
            "The real sundial must offer FACE_ECLIPSE with a reachable Jigsaw elite.");
        sync.ChooseLocalOption(0);
        await sync.AwaitPendingOptionTasks();
        Check(model.IsFinished && player.Relics.Any(r => r.GetType().FullName == GnomonType),
            "The original shared option still grants the Eclipse Gnomon.");
        host.LeaveRoom(entry);
        using var pull = PatchClass(scope.Assembly, "STS2_Things.Map.Journey.JourneyPullNextEncounterPatch");
        using var mark = PatchClass(scope.Assembly, "STS2_Things.Map.Journey.JourneyMarkRoomVisitedPatch");
        foreach (int node in new[] { 1, 2 })
        {
            var attempt = host.Map.BeginEnter(node)!;
            // Native CreateRoom pulls before appending this destination's history row.
            var point = host.Project(JigsawRoom.Elite);
            Check(host.Native.GetHistoryEntryFor(new MapLocation(point.coord, host.Native.CurrentActIndex)) ==
                host.Native.CurrentMapPointHistoryEntry, "The projected row still indexes the previous room during selection.");
            var encounter = host.Native.Act.PullNextEncounter(RoomType.Elite);
            Check(node == 1 ? encounter.GetType().FullName == DevourerType :
                scope.Pool("AllTrainEliteEncounters").Any(e => e.Id == encounter.Id),
                $"Railway elite {node} selected {encounter.Id}. Only the first must be the Eclipse Devourer.");
            host.Native.AppendToMapPointHistory(MapPointType.Elite, RoomType.Elite, encounter.Id);
            host.Native.Act.MarkRoomVisited(RoomType.Elite);
            Ok(host.Map.ConfirmEnter(attempt.Id));
            if (node == 2)
                Check((await Begin(sundial, player)).CurrentOptions[0].IsLocked,
                    "The sundial locks again when both elites have already been visited.");
            host.LeaveRoom(attempt);
        }
    }

    private static Task SundialBranches()
    {
        using var scope = Scope.Load(eventOptions: true);
        var sundial = ModelDb.GetById<EventModel>(ModelDb.GetId(scope.Assembly.GetType(SundialType, true)!));
        using var host = CreateHost(scope,
            [(5, JigsawRoom.Unknown), (1, JigsawRoom.Combat), (2, JigsawRoom.Elite), (3, JigsawRoom.Elite), (6, JigsawRoom.Elite)],
            [(0, 5), (0, 1), (1, 2), (5, 4), (4, 3), (5, 8), (8, 6)], [], [], ascension: 10);
        // Things 3.4.1 only allows the event at 12 max HP if an elite remains.
        host.Native.Players[0].Creature.SetMaxHpInternal(12);
        var attempt = host.Map.BeginEnter(5)!;
        Check(sundial.IsAllowed(host.Native), "A pending event can still reach the other branch through an open destination.");
        Ok(host.Map.ConfirmEnter(attempt.Id));
        Check(sundial.IsAllowed(host.Native), "Confirming the same entry keeps the distant elite available.");
        SetMapState(host.Map, [0, 5, 1, 2], [0, 1, 2], current: 5);
        Check(!sundial.IsAllowed(host.Native), "Neither Boss may be crossed to count an unvisited elite.");
        SetMapState(host.Map, [0, 5, 4], [0, 4], current: 5);
        Check(!sundial.IsAllowed(host.Native), "After the A10 first win only the other Boss is reachable.");
        SetMapState(host.Map, [0, 5], current: 5);
        JigsawNativeSession.TryGet(host.Native)!.Close();
        Check(!sundial.IsAllowed(host.Native), "Outside Jigsaw the native map has no elite children.");
        return Task.CompletedTask;
    }

    private static async Task QuestCompletion()
    {
        using var scope = Scope.Load();
        using var eventScope = HeadlessCombatInProgress.EnterEvent();
        using var host = CreateHost(scope,
            new[] { (5, JigsawRoom.Unknown), (2, JigsawRoom.Rest), (3, JigsawRoom.Shop) },
            new[] { (0, 5), (5, 2), (5, 3), (2, 4), (3, 8) },
            Array.Empty<int>(), Array.Empty<int>(), seed: "JOURNEY_STAMP_QUEST");
        var player = host.Native.Players[0];
        var start = await host.EnterRoom(5);
        var quest = await AddQuest(scope, host);
        host.LeaveRoom(start);
        Check(!HasFlag(quest, "HasRestStamp") && !HasFlag(quest, "HasShopStamp") && Stamps(quest) == 0,
            "A new stamp quest starts without rest or shop stamps.");
        Check(QuestNeeds(scope, "NeedsRestStamp", player) && QuestNeeds(scope, "NeedsShopStamp", player),
            "A new stamp quest needs both rest and shop stamps.");

        var rest = await host.EnterRoom(2);
        var firstRest = await MarkRestStamp(scope, player);
        Check(firstRest.Stamped && !firstRest.CompletedGildedPass,
            "Marking the rest stamp records progress without completing the quest.");
        Check(HasFlag(quest, "HasRestStamp") && !HasFlag(quest, "HasShopStamp") && Stamps(quest) == 1,
            "Marking the rest stamp sets only the rest stamp flag and progress count.");
        Check(!QuestNeeds(scope, "NeedsRestStamp", player) && QuestNeeds(scope, "NeedsShopStamp", player),
            "After the rest stamp only the shop stamp remains needed.");
        var mid = RoundTripPlayer(player);
        var midQuest = mid.Deck.Cards.Single(card => card.GetType().FullName == QuestType);
        Check(HasFlag(midQuest, "HasRestStamp") && !HasFlag(midQuest, "HasShopStamp") && Stamps(midQuest) == 1,
            "Mid-progress rest stamp survives a native player save/load.");
        var repeatedRest = await MarkRestStamp(scope, player);
        Check(!repeatedRest.Stamped && !repeatedRest.CompletedGildedPass &&
            HasFlag(quest, "HasRestStamp") && !HasFlag(quest, "HasShopStamp") && Stamps(quest) == 1,
            "Repeating the rest stamp mark is idempotent.");
        host.LeaveRoom(rest);

        var shop = await host.EnterRoom(3);
        bool completedPass = await MarkShopStamp(scope, player);
        Check(completedPass, "Marking the shop stamp completes the quest and obtains the gilded pass.");
        Check(HasFlag(quest, "HasRestStamp") && HasFlag(quest, "HasShopStamp") && Stamps(quest) == 2,
            "Completing the stamp quest records both rest and shop stamps.");
        Check(player.Deck.Cards.All(card => card.GetType().FullName != QuestType),
            "Completing the stamp book removes the quest card from the deck.");
        Check(player.Relics.Any(relic => relic.GetType().FullName == GildedPassType),
            "Completing the stamp book grants ThingsGildedPass.");
        Check(host.Native.CurrentMapPointHistoryEntry?.GetEntry(player.NetId).CompletedQuests
                .Any(id => id.Equals(quest.Id)) == true,
            "Quest completion is recorded in the native map history.");
        Check(!QuestNeeds(scope, "NeedsRestStamp", player) && !QuestNeeds(scope, "NeedsShopStamp", player),
            "A completed stamp quest no longer needs rest or shop stamps.");
        var finished = RoundTripPlayer(player);
        Check(finished.Deck.Cards.All(card => card.GetType().FullName != QuestType) &&
            finished.Relics.Any(relic => relic.GetType().FullName == GildedPassType),
            "Completed quest removal and the gilded pass survive a native player save/load.");
        var repeatedShop = await MarkShopStamp(scope, player);
        var repeatedRestAfter = await MarkRestStamp(scope, player);
        Check(!repeatedShop && !repeatedRestAfter.Stamped && !repeatedRestAfter.CompletedGildedPass,
            "Repeating stamp marks after completion is idempotent and grants no second gilded pass.");
        host.LeaveRoom(shop);
    }

    private static async Task AncientEntry()
    {
        using var scope = Scope.Load();
        using var eventScope = HeadlessCombatInProgress.EnterEvent();
        foreach (bool phaseAncientHazard in new[] { false, true })
        {
            using var host = CreateHost(scope,
                new[] { (1, JigsawRoom.Combat), (4, JigsawRoom.Boss), (8, JigsawRoom.SecondBoss) },
                new[] { (0, 4), (0, 8) }, Array.Empty<int>(), Array.Empty<int>(),
                seed: "JOURNEY_ANCIENT_" + phaseAncientHazard);
            var player = host.Native.Players[0];
            var quest = await AddQuest(scope, host);
            var relic = await AddTimetable(scope, host);
            player.Creature.SetCurrentHpInternal(Math.Max(1, player.Creature.CurrentHp - 20));
            int hpBefore = player.Creature.CurrentHp;
            int goldBefore = player.Gold;
            int floorBefore = host.Native.TotalFloor;
            if (phaseAncientHazard)
            {
                var projection = JigsawEntryProjection.Append(new StubJourneyMap(), 0, JigsawRoom.Combat, false);
                host.Native.Map = projection.Map;
                host.Native.AddVisitedMapCoord(projection.Point.coord);
                host.Native.AppendToMapPointHistory(projection.Point.PointType, RoomType.Monster, null);
                AccessTools.Field(typeof(JigsawRun), "<Phase>k__BackingField")!.SetValue(host.Map, JigsawPhase.Ancient);
            }
            else
            {
                host.Native.Map = new StubJourneyMap();
                host.Native.AddVisitedMapCoord(host.Native.Map.StartingMapPoint.coord);
                host.Native.AppendToMapPointHistory(MapPointType.Ancient, RoomType.Event, null);
            }
            Check(host.Native.TotalFloor > floorBefore, "The simulated Ancient room is a new floor.");
            var ancient = new TestRoom(RoomType.Event);
            host.Native.PushRoom(ancient);
            try
            {
                await Hook.AfterRoomEntered(host.Native, ancient);
            }
            finally
            {
                host.Native.PopCurrentRoom();
            }
            Check(player.Creature.CurrentHp == hpBefore && player.Gold == goldBefore &&
                !Property<bool>(relic, "PendingTurnOneDraw") &&
                !HasFlag(quest, "HasRestStamp") && !HasFlag(quest, "HasShopStamp") && Stamps(quest) == 0,
                "Ancient entry stamps neither the timetable nor the quest book.");
            var saved = RoundTripPlayer(player);
            var savedRelic = saved.Relics.Single(r => r.GetType().FullName == TimetableType);
            var savedQuest = saved.Deck.Cards.Single(c => c.GetType().FullName == QuestType);
            Check(!Property<bool>(savedRelic, "PendingTurnOneDraw") &&
                !HasFlag(savedQuest, "HasRestStamp") && !HasFlag(savedQuest, "HasShopStamp") && Stamps(savedQuest) == 0,
                "Ancient non-trigger state survives a native player save/load.");
        }
    }

    private static async Task Timetable()
    {
        using var scope = Scope.Load();
        using var eventScope = HeadlessCombatInProgress.EnterEvent();
        using var host = CreateHost(scope,
            new[] { (1, JigsawRoom.Combat), (2, JigsawRoom.Rest), (3, JigsawRoom.Combat) },
            new[] { (0, 1), (1, 2), (2, 3), (3, 4), (3, 8) },
            new[] { 1, 2 }, new[] { 2 }, seed: "JOURNEY_TIMETABLE");
        var player = host.Native.Players[0];
        var relic = await AddTimetable(scope, host);
        Check(Property<int>(relic, "LastTriggeredTotalFloor") == host.Native.TotalFloor &&
            !Property<bool>(relic, "PendingTurnOneDraw"),
            "A newly obtained timetable starts at the current floor with no pending draw.");
        void Damage() => player.Creature.SetCurrentHpInternal(Math.Max(1, player.Creature.CurrentHp - 20));

        Damage();
        int hpBefore = player.Creature.CurrentHp;
        int goldBefore = player.Gold;
        var station = await host.EnterRoom(1);
        int healed = Math.Min(6, player.Creature.MaxHp - hpBefore);
        Check(player.Creature.CurrentHp == hpBefore + healed && player.Gold == goldBefore + 25,
            "Entering a rail station heals 6 and grants 25 gold.");
        int stationFloor = host.Native.TotalFloor;
        Check(Property<int>(relic, "LastTriggeredTotalFloor") == stationFloor &&
            !Property<bool>(relic, "PendingTurnOneDraw"),
            "A rail station updates the triggered floor without queueing the corridor draw.");
        var stationSave = RoundTripPlayer(player);
        var stationRelic = stationSave.Relics.Single(r => r.GetType().FullName == TimetableType);
        Check(Property<int>(stationRelic, "LastTriggeredTotalFloor") == stationFloor &&
            !Property<bool>(stationRelic, "PendingTurnOneDraw"),
            "Station timetable state survives a native player save/load.");
        host.LeaveRoom(station);

        Damage();
        hpBefore = player.Creature.CurrentHp;
        goldBefore = player.Gold;
        var junction = await host.EnterRoom(2);
        healed = Math.Min(6, player.Creature.MaxHp - hpBefore);
        Check(player.Creature.CurrentHp == hpBefore + healed && player.Gold == goldBefore + 25,
            "Entering a shared-track junction station triggers rail healing and gold once.");
        int junctionFloor = host.Native.TotalFloor;
        int hpAfter = player.Creature.CurrentHp;
        int goldAfter = player.Gold;
        await Hook.AfterRoomEntered(host.Native, new TestRoom(RoomType.RestSite));
        Check(player.Creature.CurrentHp == hpAfter && player.Gold == goldAfter &&
            Property<int>(relic, "LastTriggeredTotalFloor") == junctionFloor,
            "Repeating the same floor at a junction cannot double-trigger the timetable.");
        host.LeaveRoom(junction);

        hpBefore = player.Creature.CurrentHp;
        goldBefore = player.Gold;
        var corridor = await host.EnterRoom(3);
        Check(player.Creature.CurrentHp == hpBefore && player.Gold == goldBefore &&
            Property<bool>(relic, "PendingTurnOneDraw") &&
            Property<int>(relic, "LastTriggeredTotalFloor") == host.Native.TotalFloor,
            "Entering a corridor node queues the next combat first-turn draw without healing or gold.");
        var corridorSave = RoundTripPlayer(player);
        var corridorRelic = corridorSave.Relics.Single(r => r.GetType().FullName == TimetableType);
        Check(Property<bool>(corridorRelic, "PendingTurnOneDraw") &&
            Property<int>(corridorRelic, "LastTriggeredTotalFloor") == host.Native.TotalFloor,
            "Pending corridor draw and triggered floor survive a native player save/load.");
        host.LeaveRoom(corridor);
    }

    private static async Task SunMoonBoss()
    {
        using var scope = Scope.Load();
        using var eventScope = HeadlessCombatInProgress.EnterEvent();
        foreach (bool sunMoon in new[] { true, false })
        {
            using var host = CreateHost(scope,
                new[] { (4, JigsawRoom.Boss), (8, JigsawRoom.SecondBoss) },
                new[] { (0, 4), (0, 8) }, Array.Empty<int>(), Array.Empty<int>(),
                seed: "JOURNEY_BOSS_" + sunMoon);
            var player = host.Native.Players[0];
            var relic = await AddTimetable(scope, host);
            player.Creature.SetCurrentHpInternal(Math.Max(1, player.Creature.CurrentHp - 20));
            int hpBefore = player.Creature.CurrentHp;
            int goldBefore = player.Gold;
            int node = sunMoon ? 8 : 4;
            var entry = await host.EnterRoom(node);
            if (sunMoon)
            {
                int healed = Math.Min(6, player.Creature.MaxHp - hpBefore);
                Check(player.Creature.CurrentHp == hpBefore + healed && player.Gold == goldBefore + 25 &&
                    !Property<bool>(relic, "PendingTurnOneDraw") &&
                    Property<int>(relic, "LastTriggeredTotalFloor") == host.Native.TotalFloor,
                    "Entering the Sun Moon boss triggers the rail station heal and gold without queueing the corridor draw.");
            }
            else
            {
                Check(player.Creature.CurrentHp == hpBefore && player.Gold == goldBefore &&
                    Property<bool>(relic, "PendingTurnOneDraw") &&
                    Property<int>(relic, "LastTriggeredTotalFloor") == host.Native.TotalFloor,
                    "Entering the corridor boss follows the non-station timetable branch and queues the next combat draw.");
            }
            var saved = RoundTripPlayer(player);
            var savedRelic = saved.Relics.Single(r => r.GetType().FullName == TimetableType);
            Check(Property<bool>(savedRelic, "PendingTurnOneDraw") == !sunMoon &&
                Property<int>(savedRelic, "LastTriggeredTotalFloor") == host.Native.TotalFloor,
                "Sun Moon and corridor boss timetable state survives a native player save/load.");
            host.LeaveRoom(entry);
        }
    }

    private static async Task TopBarAndRestore()
    {
        using var scope = Scope.Load();
        using var atlases = HeadlessTestSetup.LoadAtlases("card_atlas", "relic_atlas", "ui_atlas", "compressed");
        using var eventScope = HeadlessCombatInProgress.EnterEvent();
        var helpers = scope.Assembly.GetType(BossHelperType, true)!;
        var plan = scope.Assembly.GetType(PlanType, true)!;
        var isInFirst = helpers.GetMethod("IsInFirstBossA10", AnyStatic, null, [typeof(IRunState)], null)!;
        var remaining = helpers.GetMethod("GetRemainingBossInA10FirstFight", AnyStatic, null, [typeof(IRunState)], null)!;
        var defeated = plan.GetMethod("GetBossesDefeatedInCurrentAct", AnyStatic, null, [typeof(IRunState)], null)!;
        var dual10 = plan.GetMethod("IsDualBossA10Active", AnyStatic, null, [typeof(IRunState)], null)!;
        var dualMap = plan.GetMethod("IsJourneyDualBossMap", AnyStatic, null, [typeof(IRunState), typeof(ActMap)], null)!;
        int seed = 137;
        foreach (bool high in new[] { false, true })
        foreach (bool sunMoonFirst in new[] { false, true })
        {
            var native = NewJourneyNative(scope, high ? 10 : 0, $"JOURNEY_TOPBAR_{high}_{sunMoonFirst}", out var order);
            RunManager.Instance.SetUpTest(native, new NetSingleplayerGameService());
            try
            {
                var map = AcceptedJourney(order, high, seed++);
                JigsawJourneyTimetableStamps.EnsureInstalled();
                var session = JigsawNativeSession.Enable(native);
                AccessTools.Method(typeof(JigsawNativeSession), "SetActMap")!.Invoke(session, [map, order]);
                int first = sunMoonFirst ? map.Bosses.Second.Single() : map.Bosses.First.Single();
                int second = sunMoonFirst ? map.Bosses.First.Single() : map.Bosses.Second.Single();
                var firstEntry = EnterBoss(map, first);
                var projection = JigsawEntryProjection.Append(new StubJourneyMap(), 0,
                    sunMoonFirst ? JigsawRoom.SecondBoss : JigsawRoom.Boss, false);
                native.Map = projection.Map;
                native.AddVisitedMapCoord(projection.Point.coord);
                native.AppendToMapPointHistory(projection.Point.PointType, RoomType.Boss, null);
                var bossRoom = new CombatRoom(MutableEncounter(order[0]), native);
                native.PushRoom(bossRoom);
                try
                {
                    Check((bool)dualMap.Invoke(null, [native, native.Map])!,
                        "The Jigsaw Journey proxy marks the act as dual boss.");
                    Check((bool)dual10.Invoke(null, [native])! == high, "A10 dual boss detection matches ascension.");
                    Check((int)defeated.Invoke(null, [native])! == 1, "The first Boss fight counts one defeated Boss.");
                    Check((bool)isInFirst.Invoke(null, [native])! == high,
                        "Only A10+ in-progress first Boss fights are reported as first Boss fights.");
                    var expectedRemaining = sunMoonFirst ? order[0] : order[1];
                    var actualRemaining = (EncounterModel)remaining.Invoke(null, [native])!;
                    Check(actualRemaining.Id == expectedRemaining.Id,
                        "The first fight top bar points at the other Journey Boss.");
                }
                finally
                {
                    native.PopCurrentRoom();
                }
                Ok(map.RecordRoomCompletion(1));
                Ok(map.CompleteRoom(firstEntry.Id));
                if (!high)
                    continue;
                JigsawCheckpoint.Capture(native, map);
                var saved = RunManager.Instance.ToSave(null);
                JigsawSaveSource.CaptureDocument(saved, native);
                var copy = JigsawSaveSource.Copy(saved);
                var restored = RunState.FromSerializable(copy);
                RunManager.Instance.CleanUp(false);
                RunManager.Instance.SetUpSavedSingleplayer(restored, copy);
                if (JigsawNativeSession.TryGet(restored) == null)
                    JigsawNativeSession.Restore(restored);
                var savedMap = saved.Acts[0].SavedMap ??
                    throw new InvalidOperationException("Native Journey save must store the projected map.");
                restored.Map = new SavedActMap(savedMap);
                restored.RemoveStaleVisitedMapCoords(restored.Map);
                var mapScreen = new MapRoom();
                restored.PushRoom(mapScreen);
                try
                {
                    var restoredMap = JigsawNativeSession.TryGet(restored)?.Map ??
                        throw new InvalidOperationException("Restored Journey map is missing.");
                    Check(restoredMap.CurrentNode == null && restoredMap.Completed.Contains(first) &&
                        restoredMap.AvailableDestinations.SequenceEqual([second]),
                        "The A10+ first-win restore keeps only the other Boss destination.");
                    Check((int)defeated.Invoke(null, [restored])! == 1, "The restored first win reports one defeated Boss.");
                    Check((bool)isInFirst.Invoke(null, [restored])!,
                        "After restoring the A10+ first win the top bar keeps pointing at the remaining Boss.");
                    var expectedRemaining = sunMoonFirst ? order[0] : order[1];
                    var actualRemaining = (EncounterModel)remaining.Invoke(null, [restored])!;
                    Check(actualRemaining.Id == expectedRemaining.Id,
                        "After restoring the first win the top bar points at the remaining Journey Boss.");
                }
                finally
                {
                    restored.PopCurrentRoom();
                }
                var restoredJigsaw = JigsawNativeSession.TryGet(restored)!.Map!;
                var secondAttempt = restoredJigsaw.BeginEnter(second) ??
                    throw new InvalidOperationException("Restored state cannot enter the remaining Boss.");
                Ok(restoredJigsaw.ConfirmEnter(secondAttempt.Id));
                var secondProjection = JigsawEntryProjection.Append(restored.Map, 1,
                    sunMoonFirst ? JigsawRoom.Boss : JigsawRoom.SecondBoss, false);
                restored.Map = secondProjection.Map;
                restored.AddVisitedMapCoord(secondProjection.Point.coord);
                restored.AppendToMapPointHistory(secondProjection.Point.PointType, RoomType.Boss, null);
                var secondRoom = new CombatRoom(MutableEncounter(order[1]), restored);
                restored.PushRoom(secondRoom);
                try
                {
                    Check((int)defeated.Invoke(null, [restored])! == 2,
                        "Entering the second Boss counts both defeated Bosses.");
                    Check(!(bool)isInFirst.Invoke(null, [restored])!,
                        "The A10+ second Boss fight is no longer a first Boss fight.");
                }
                finally
                {
                    restored.PopCurrentRoom();
                }
            }
            finally
            {
                if (RunManager.Instance.DebugOnlyGetState() != null)
                    RunManager.Instance.CleanUp(false);
            }
        }
    }

    private static JigsawEnterAttempt EnterBoss(JigsawRun map, int boss)
    {
        var blocked = map.Bosses.All.Where(id => id != boss).ToHashSet();
        var previous = new Dictionary<int, int> { [0] = -1 };
        var queue = new Queue<int>();
        queue.Enqueue(0);
        while (queue.TryDequeue(out int current))
            foreach (var edge in map.Edges.Where(edge => edge.Touches(current)))
            {
                int next = edge.First == current ? edge.Second : edge.First;
                if (!blocked.Contains(next) && previous.TryAdd(next, current))
                    queue.Enqueue(next);
            }
        if (!previous.ContainsKey(boss))
            throw new InvalidOperationException($"No independent route to Journey Boss {boss}.");
        var path = new List<int>();
        for (int node = boss; node != 0; node = previous[node])
            path.Add(node);
        path.Reverse();
        foreach (int node in path.SkipLast(1))
        {
            var entry = map.BeginEnter(node) ?? throw new InvalidOperationException($"Cannot approach Journey node {node}.");
            Ok(map.ConfirmEnter(entry.Id));
            Ok(map.RecordRoomCompletion(1));
            Ok(map.CompleteRoom(entry.Id));
        }
        var attempt = map.BeginEnter(boss) ?? throw new InvalidOperationException($"Cannot enter Journey Boss {boss}.");
        Ok(map.ConfirmEnter(attempt.Id));
        return attempt;
    }

    private static JigsawRun AcceptedJourney(EncounterModel[] bosses, bool highAscension, int seed)
    {
        var map = JigsawRun.CreateForAct(null, seed, 15, true,
            firstEncounters: [bosses[0].Id.Entry], secondEncounters: [bosses[1].Id.Entry],
            journey: true, journeyHighAscension: highAscension);
        var witness = map.AutomaticWitness ?? throw new InvalidOperationException("No Journey automatic witness.");
        foreach (var placement in witness.Placements)
        {
            Ok(map.Take(1, placement.PieceId));
            for (int rotation = 0; rotation < placement.Rotation; rotation++)
                Ok(map.Rotate(1));
            Ok(map.Drop(1, placement.Anchor));
        }
        foreach (var edge in witness.Edges)
            Ok(map.AddEdge(1, edge.First, edge.Second));
        Ok(map.ChooseEnd(1, EndChoice.Manual));
        Ok(map.Inspect());
        Ok(map.CompleteAncient(1));
        Ok(map.Continue(1));
        return map;
    }

    private static async Task WinTime()
    {
        using var scope = Scope.Load();
        using var eventScope = HeadlessCombatInProgress.EnterEvent();
        using var patch = PatchClass(scope.Assembly, WinTimePatchType);
        foreach (bool high in new[] { false, true })
        {
            using var host = CreateHost(scope,
                new[] { (4, JigsawRoom.Boss), (8, JigsawRoom.SecondBoss) },
                new[] { (0, 4), (0, 8) }, Array.Empty<int>(), Array.Empty<int>(),
                ascension: high ? 10 : 0, seed: "JOURNEY_WINTIME_" + high);
            var runStartField = AccessTools.Field(typeof(RunManager), "_startOfCurrentActiveRunTime")
                ?? AccessTools.Field(typeof(RunManager), "_sessionStartTime");
            runStartField?.SetValue(RunManager.Instance, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 100);
            var first = await host.EnterRoom(4);
            var firstRoom = new CombatRoom(MutableEncounter(host.Order[0]), host.Native);
            host.Native.PushRoom(firstRoom);
            try
            {
                if (high)
                {
                    RunManager.Instance.WinTime = 1_234_567;
                    firstRoom.MarkPreFinished();
                    Check(RunManager.Instance.WinTime == 0,
                        "An A10+ first Journey Boss win clears the win timer for the second fight.");
                }
                else
                {
                    RunManager.Instance.WinTime = 0;
                    long expected = RunManager.Instance.RunTime;
                    firstRoom.MarkPreFinished();
                    Check(RunManager.Instance.WinTime > 0 &&
                        RunManager.Instance.WinTime >= expected && RunManager.Instance.WinTime <= expected + 2,
                        "An A0-A9 Journey Boss win freezes the win timer.");
                }
            }
            finally
            {
                host.Native.PopCurrentRoom();
            }
            host.LeaveRoom(first);
            if (!high)
                continue;
            var second = await host.EnterRoom(8);
            var secondRoom = new CombatRoom(MutableEncounter(host.Order[1]), host.Native);
            host.Native.PushRoom(secondRoom);
            try
            {
                RunManager.Instance.WinTime = 0;
                long expected = RunManager.Instance.RunTime;
                secondRoom.MarkPreFinished();
                Check(RunManager.Instance.WinTime > 0 &&
                    RunManager.Instance.WinTime >= expected && RunManager.Instance.WinTime <= expected + 2,
                    "The final A10+ Journey Boss win freezes the win timer.");
            }
            finally
            {
                host.Native.PopCurrentRoom();
            }
            host.LeaveRoom(second);
        }
    }

    private static IDisposable PatchClass(Assembly assembly, string typeName)
    {
        var type = assembly.GetType(typeName, true)!;
        var harmony = new Harmony("AllMatters.Tests.JourneyTimetable." + Guid.NewGuid().ToString("N"));
        try
        {
            harmony.CreateClassProcessor(type).Patch();
            return new PatchHandle(harmony);
        }
        catch
        {
            harmony.UnpatchAll(harmony.Id);
            throw;
        }
    }

    private sealed class PatchHandle(Harmony harmony) : IDisposable
    {
        public void Dispose() => harmony.UnpatchAll(harmony.Id);
    }

    private sealed class TestRoom(RoomType roomType) : AbstractRoom
    {
        public override RoomType RoomType { get; } = roomType;
        public override ModelId? ModelId => null;
        public override Task EnterInternal(IRunState? runState, bool isRestoringRoomStackBase) => Task.CompletedTask;
        public override Task Exit(IRunState? runState) => Task.CompletedTask;
        public override Task Resume(AbstractRoom exitedRoom, IRunState? runState) => Task.CompletedTask;
    }

    private sealed class StubJourneyMap : ActMap
    {
        protected override MapPoint?[,] Grid { get; } = new MapPoint?[5, 2];
        public override MapPoint StartingMapPoint { get; } = new(4, 0) { PointType = MapPointType.Ancient };
        public override MapPoint BossMapPoint { get; } = new(1, 2) { PointType = MapPointType.Boss };
        public override MapPoint? SecondBossMapPoint { get; } = new(2, 2) { PointType = MapPointType.Boss };

        internal StubJourneyMap()
        {
            var point = new MapPoint(1, 1) { PointType = MapPointType.Monster };
            Grid[1, 1] = point;
            startMapPoints.Add(point);
        }
    }

    private sealed class Scope : IDisposable
    {
        private static readonly string[] InjectedTypes =
        [
            JigsawJourneyTimetableStampsTests.ActType,
            JigsawJourneyTimetableStampsTests.EventType,
            JigsawJourneyTimetableStampsTests.QuestType,
            JigsawJourneyTimetableStampsTests.TimetableType,
            JigsawJourneyTimetableStampsTests.GildedPassType,
            JigsawJourneyTimetableStampsTests.CorridorBossEncounterType,
            JigsawJourneyTimetableStampsTests.RailBossEncounterType
        ];

        private readonly List<Type> injected = [];
        private readonly List<(Dictionary<string, string> Table, string Key)> addedEventKeys = [];
        private Harmony? eventPool;
        private readonly List<Type> cachedProperties = [];
        private Dictionary<Type, List<PropertyInfo>>? propertyCache;
        private bool disposed;

        internal Assembly Assembly { get; }
        internal Type JourneyActType => Assembly.GetType(JigsawJourneyTimetableStampsTests.ActType, true)!;
        internal Type EventModelType => Assembly.GetType(JigsawJourneyTimetableStampsTests.EventType, true)!;
        internal Type QuestModelType => Assembly.GetType(JigsawJourneyTimetableStampsTests.QuestType, true)!;
        internal Type TimetableModelType => Assembly.GetType(JigsawJourneyTimetableStampsTests.TimetableType, true)!;

        private Scope(Assembly assembly) => Assembly = assembly;

        internal static Scope Load(bool eventOptions = false)
        {
            string path = ThingsPath();
            var context = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!;
            var assembly = context.Assemblies.FirstOrDefault(
                candidate => candidate.GetType(JigsawJourneyTimetableStampsTests.ActType, false) != null)
                ?? LoadImplementation(context, path);
            var scope = new Scope(assembly);
            try
            {
                string[] eventModels = eventOptions ? [
                    SundialType, GnomonType, BlurType, DevourerType,
                    "STS2_Things.Encounters.ThingsBrakeFiendEncounter",
                    "STS2_Things.Encounters.ThingsCoalbellyFurnaceEncounter",
                    "STS2_Things.Encounters.ThingsCorsairGalleonEncounter"
                ] : [];
                foreach (string name in InjectedTypes.Concat(eventModels))
                {
                    var type = assembly.GetType(name, true)!;
                    if (!ModelDb.Contains(type))
                    {
                        ModelDb.Inject(type);
                        scope.injected.Add(type);
                        scope.CacheSavedProperties(type);
                    }
                }
                if (eventOptions)
                {
                    scope.eventPool = new Harmony("AllMatters.Tests.JourneyEventRelics");
                    scope.eventPool.Patch(AccessTools.PropertyGetter(typeof(RelicPoolModel), nameof(RelicPoolModel.AllRelicIds)),
                        postfix: new HarmonyMethod(typeof(JigsawJourneyTimetableStampsTests), nameof(IncludeEventRelics)) { priority = Priority.Last });
                }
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
            var bootstrap = context.LoadFromAssemblyPath(path);
            using var stream = bootstrap.GetManifestResourceStream("STS2_Things.Implementations.v115.0.dll")
                ?? throw new MissingManifestResourceException("STS2_Things.dll must embed its v115.0 implementation assembly.");
            return context.LoadFromStream(stream);
        }

        internal IReadOnlyList<EncounterModel> Pool(string propertyName) =>
            (IReadOnlyList<EncounterModel>)JourneyActType.GetProperty(propertyName)!.GetValue(null)!;

        internal void AddMissingEventKeys(Dictionary<string, string> keys)
        {
            var table = LocManager.Instance.GetTable("events");
            var translations = (Dictionary<string, string>)AccessTools.Field(typeof(LocTable), "_translations").GetValue(table)!;
            foreach (var (key, text) in keys)
                if (translations.TryAdd(key, text))
                    addedEventKeys.Add((translations, key));
        }

        private void CacheSavedProperties(Type type)
        {
            propertyCache ??= AccessTools.Field(typeof(ModelIdSerializationCache), "_savedPropertyCache")
                ?.GetValue(null) as Dictionary<Type, List<PropertyInfo>>;
            if (propertyCache == null)
                return;
            var properties = type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(property => property.IsDefined(typeof(SavedPropertyAttribute), inherit: true)).ToList();
            if (properties.Count == 0)
                return;
            if (propertyCache.TryAdd(type, properties))
                cachedProperties.Add(type);
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            foreach (var (table, key) in addedEventKeys)
                table.Remove(key);
            eventPool?.UnpatchAll(eventPool.Id);
            if (propertyCache != null)
                foreach (var type in cachedProperties)
                    propertyCache.Remove(type);
            foreach (var type in injected)
                ModelDb.Remove(type);
            injected.Clear();
        }
    }
}
