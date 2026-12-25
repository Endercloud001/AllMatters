using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using AllMatters.Jigsaw;
using AllMatters.Jigsaw.Presentation;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

internal static class JigsawShameLowAscensionBossTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        yield return ("Jigsaw Shame low manual independent approaches and either first victory", Manual);
        yield return ("Jigsaw Shame low automatic witness and saved encounter identities", Automatic);
        yield return ("Jigsaw Shame low rejects blocked over-budget and corrupt approaches", Invalid);
        yield return ("Jigsaw Shame low TV off and vanilla single and sequential bosses", Vanilla);
        if (Environment.GetEnvironmentVariable("ALLMATTERS_SHAME_DLL") is { Length: > 0 } path)
            yield return ("Jigsaw Shame low real DLL TV order portrait and coordinate override isolation", () => Native(path));
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    private static void Ok(JigsawResult result) => Check(result.Success, result.Reason);
    private static JigsawRun Pair(int budget = 13) =>
        JigsawRun.CreateForAct(null, 126, budget, false, firstEncounters: ["ANTENNA", "OTHER"]);

    private static void Place(JigsawRun map, int piece, int x, int y, int rotation = 0)
    {
        Ok(map.Take(1, piece));
        for (int i = 0; i < rotation; i++)
            Ok(map.Rotate(1));
        Ok(map.Drop(1, new(x, y)));
    }

    private static void Explore(JigsawRun map)
    {
        Ok(map.CompleteAncient(1));
        Ok(map.Continue(1));
    }

    private static void Visit(JigsawRun map, int id)
    {
        var attempt = map.BeginEnter(id) ?? throw new Exception($"Cannot enter {id}.");
        Ok(map.ConfirmEnter(attempt.Id));
        Ok(map.CompleteRoom(attempt.Id));
    }

    private static JigsawRun Reload(JigsawRun map) =>
        JigsawRun.Restore(JsonSerializer.Deserialize<JigsawSave>(JsonSerializer.Serialize(map.CreateSave()))!);

    private static Task Manual()
    {
        foreach (int target in new[] { 3, 4 })
        {
            var map = Pair();
            // Boss 4 at (0,4) connects to Ancient. The long western arm
            // reaches node 2 beside boss 3 without crossing either boss.
            Place(map, 0, -11, 4);
            Place(map, 1, -3, 0, 2);
            Place(map, 2, -11, 0, 1);
            Ok(map.AddEdge(1, 0, 4));
            Ok(map.AddEdge(1, 0, 5));
            Ok(map.AddEdge(1, 8, 9));
            Ok(map.AddEdge(1, 10, 1));
            Ok(map.ChooseEnd(1, EndChoice.Manual));
            Ok(map.Inspect());
            Explore(map);
            Check(map.AvailableDestinations.Contains(4) && !map.VoteDestination(1, 3).Success &&
                map.BeginEnter(3) == null, "The shared boss edge cannot unlock 3.");
            foreach (int id in new[] { 5, 6, 7, 8, 9, 10, 1, 2 })
                Visit(map, id);
            map = Reload(map);
            Check(map.Bosses.First.IsSubsetOf(map.VotingDestinations), "Both independently connected bosses are open.");
            Ok(map.SetRemainingSteps(1));
            Ok(map.VoteDestination(1, target));
            Ok(map.FinalizeDestination(target));
            long entry = map.PendingEntry!.Id;
            Ok(map.ConfirmEnter(entry));
            map = Reload(map);
            Check(map.IsEndgame && map.BossReachedOnTime && !map.HuntingActive && map.RemainingSteps == 0 &&
                !map.Bosses.ReturnsToMap(target) && map.VotingDestinations.Count == 0, "Either last-step arrival ends the act.");
            Ok(map.CompleteRoom(entry));
            Check(!map.CompleteRoom(entry).Success && map.AvailableDestinations.Count == 0, "No duplicate completion or sibling fight.");
        }
        return Task.CompletedTask;
    }

    private static Task Automatic()
    {
        var map = Pair();
        var witness = JigsawAutomatic.Witness(map) ?? throw new Exception("Missing parallel witness.");
        int[] path = JigsawAutomatic.ExplorationOrder(map, witness);
        Check(path.Length == map.Budget && path[^1] == 3 && !path.Contains(4), "Full exploration must stop at the connected boss.");
        Ok(map.ChooseEnd(1, EndChoice.Automatic));
        Ok(map.FinishAutomatic(map.AutomaticOperation!, JigsawAutomatic.Solve(map, 0)));
        map = Reload(map);
        Explore(map);
        foreach (int id in path[..^1])
            Visit(map, id);
        var saved = map.CreateSave();
        Reject(saved with
        {
            NextEntry = saved.NextEntry + 1,
            PendingEntry = new(saved.NextEntry + 1, 4) { SourceEdge = new(3, 4, true) }
        });
        Check(map.Bosses.Encounters[3] == "ANTENNA" && map.Bosses.Encounters[4] == "OTHER" &&
            map.VotingDestinations.Contains(3) && !map.VoteDestination(1, 4).Success && map.BeginEnter(4) == null,
            "Only the connected encounter is selectable after automatic restore.");
        return Task.CompletedTask;
    }

    private static void Reject(JigsawSave save)
    {
        try { JigsawRun.Restore(save); }
        catch (ArgumentException) { return; }
        throw new Exception("Invalid parallel checkpoint restored.");
    }

    private static Task Invalid()
    {
        var map = Pair();
        Place(map, 0, 3, 0);
        Ok(map.ChooseEnd(1, EndChoice.Manual));
        Check(map.Inspect().Failure == JigsawFailure.BossUnreachable, "No connected first boss.");
        map = Pair(2);
        Place(map, 0, 3, 0);
        Ok(map.AddEdge(1, 0, 1));
        Ok(map.ChooseEnd(1, EndChoice.Manual));
        Check(map.Inspect().Failure == JigsawFailure.BossOverBudget, "Three edges exceed two steps.");
        Reject(map.CreateSave() with { Phase = JigsawPhase.Ancient });
        Check(!map.Bosses.Approaches(map.Edges).ContainsKey(4), "Boss 3 cannot be traversed to reach 4.");
        map = Pair();
        Place(map, 0, -11, 4);
        Ok(map.AddEdge(1, 0, 4));
        Ok(map.ChooseEnd(1, EndChoice.Manual));
        Check(map.Inspect().Failure == JigsawFailure.BossBlocksOrdinaryRooms, "Ordinary rooms cannot hide behind a boss.");
        foreach (string? invalid in new[] { "ANTENNA", "", null })
        {
            var save = Pair().CreateSave();
            var piece = save.Pool[0];
            save.Pool[0] = piece with { Nodes = piece.Nodes.Select(n => n.Id == 4 ? n with { EncounterEntry = invalid } : n).ToArray() };
            Reject(save);
        }
        return Task.CompletedTask;
    }

    private static Task Vanilla()
    {
        var off = Reload(JigsawRun.CreateForAct(null, 126, 13, false, firstEncounters: ["OTHER"]));
        Check(off.Bosses.First.SetEquals([4]) && off.Bosses.IsFinal(4) && off.Bosses.Encounters[4] == "OTHER",
            "TV off preserves the single end slot.");
        foreach (bool dual in new[] { false, true })
        {
            var map = JigsawRun.Create(126, doubleBoss: dual);
            Check(map.AutomaticWitness != null && map.Bosses.ReturnsToMap(dual ? 3 : 4) == dual &&
                map.Bosses.IsFinal(4), "Native progression and witnesses remain valid.");
            Place(map, 0, 3, 0);
            foreach (int boss in map.Bosses.First.Concat(map.Bosses.Second))
                Check(map.AddEdge(1, 0, boss).Failure == JigsawFailure.InvalidExternalEndpoint, "Native bosses reject external edges.");
        }
        return Task.CompletedTask;
    }

    private sealed class PairMap : ActMap
    {
        protected override MapPoint?[,] Grid { get; } = new MapPoint?[2, 3];
        public override MapPoint StartingMapPoint { get; } = new(0, 0);
        public override MapPoint BossMapPoint { get; } = new(0, 2) { PointType = MapPointType.Boss };
        public override MapPoint? SecondBossMapPoint => null;
        internal PairMap() => Grid[1, 2] = new(1, 2) { PointType = MapPointType.Boss };
    }

    internal static Task Native(string path, bool high = false)
    {
        var assembly = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!.LoadFromAssemblyPath(Path.GetFullPath(path));
        var added = new List<Type>();
        Type Load(string name)
        {
            var type = assembly.GetType("TheShame." + name, true)!;
            if (!ModelDb.Contains(type))
            {
                ModelDb.Inject(type);
                added.Add(type);
            }
            return type;
        }
        try
        {
            var act = ModelDb.GetById<ActModel>(ModelDb.GetId(Load("Core.ShameAct")));
            var region = Load("Core.ShameRegionState");
            var bosses = new[] { "MasterGovernor", "CurtainCaller", "LastPageWhale", "ShiftSupervisor", "Ringmaster" }
                .Select(name => ModelDb.GetById<EncounterModel>(ModelDb.GetId(Load("Monsters.Shame" + name + "Boss")))).ToArray();
            var prefix = assembly.GetType("TheShame.Core.ShameEncounterOrderPatch", true)!
                .GetMethod("Prefix", BindingFlags.Static | BindingFlags.NonPublic, [typeof(ActModel), typeof(RoomType), typeof(EncounterModel).MakeByRefType()])!;
            foreach (var mode in new[] { "paper", "tv", "tvboss" })
            {
                var state = ModelDb.GetById<ModifierModel>(ModelDb.GetId(region)).ToMutable();
                region.GetProperty("TvBossRun")!.SetValue(state, mode != "paper");
                region.GetProperty("TvFixed")!.SetValue(state, mode == "tvboss");
                var native = RunState.CreateForTest(acts: [act], modifiers: [state], ascensionLevel: high ? 10 : mode == "tv" ? 0 : 9, seed: "SHAME126");
                native.Act.SetBossEncounter(bosses[0]);
                if (high)
                    native.Act.SetSecondBossEncounter(bosses[1]);
                var manager = RunManager.Instance;
                manager.SetUpTest(native, new NetSingleplayerGameService());
                try
                {
                    if (high)
                    {
                        JigsawShameHighAscensionBossTests.Native(native, mode != "paper", bosses, prefix);
                        continue;
                    }
                    var order = JigsawShameBosses.Order(native);
                    Check(mode == "paper" ? order.SequenceEqual([bosses[0]]) : order.Length == 2 && order.Contains(bosses[^1]),
                        "The real synchronized mode determines the encounter pool.");
                    var map = Reload(JigsawRun.CreateForAct(null, 126, 13, false, firstEncounters: order.Select(e => e.Id.Entry).ToArray()));
                    JigsawShameBosses.Bind(map, JigsawShameBosses.Order(native));
                    if (mode == "paper")
                        continue;
                    bool rejected = false;
                    try { JigsawShameBosses.Bind(map, order.Reverse().ToArray()); }
                    catch (InvalidDataException) { rejected = true; }
                    Check(rejected, "Restoring mismatched node identities must fail.");
                    native.Map = new PairMap();
                    native.AddVisitedMapCoord(native.Map.BossMapPoint.coord);
                    Check(prefix.Invoke(null, [native.Act, RoomType.Boss, null]) is false, "Workshop coordinates override the unprojected choice.");
                    var projection = JigsawEntryProjection.Append(native.Map, 2, JigsawRoom.Boss, map.Bosses.Parallel);
                    native.Map = projection.Map;
                    Check(native.Map.SecondBossMapPoint == null && native.CurrentMapPoint == native.Map.BossMapPoint,
                        "The native terminal reward screen sees one final boss and no follow-up.");
                    foreach (int id in map.Bosses.First)
                    {
                        var portrait = JigsawNativeArt.BossEncounter(native.Act, map, JigsawRoom.Boss, id);
                        map.PrepareBoss(native.Act, id);
                        Check(prefix.Invoke(null, [native.Act, RoomType.Boss, null]) is true &&
                            ReferenceEquals(portrait, order[id - 3]) && ReferenceEquals(native.Act.PullNextEncounter(RoomType.Boss), portrait),
                            "Projected selection, portrait and actual encounter must agree.");
                    }
                }
                finally { manager.CleanUp(false); }
            }
        }
        finally
        {
            foreach (var type in added)
                ModelDb.Remove(type);
        }
        return Task.CompletedTask;
    }
}
