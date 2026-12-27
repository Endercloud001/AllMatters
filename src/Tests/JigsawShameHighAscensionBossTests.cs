using System.Reflection;
using System.Text.Json;
using AllMatters.Jigsaw;
using AllMatters.Jigsaw.Presentation;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

internal static class JigsawShameHighAscensionBossTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        yield return ("Jigsaw Shame high manual independent approaches and restored second choice", Manual);
        yield return ("Jigsaw Shame high automatic witness with all three machines and six rests", Automatic);
        if (Environment.GetEnvironmentVariable("ALLMATTERS_SHAME_DLL") is { Length: > 0 } path)
            yield return ("Jigsaw Shame high real DLL square and funnel portraits and encounters",
                () => JigsawShameLowAscensionBossTests.Native(path, high: true));
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    private static void Ok(JigsawResult result) => Check(result.Success, result.Reason);
    private static JigsawRun Reload(JigsawRun map) =>
        JigsawRun.Restore(JsonSerializer.Deserialize<JigsawSave>(JsonSerializer.Serialize(map.CreateSave()))!);

    private static JigsawRun Create(bool tv, bool machines = false, int seed = 127) =>
        JigsawRun.CreateForAct(null, seed, 13, true, isShameAct: machines,
            firstEncounters: tv ? ["A", "B", "C"] : ["A", "B"], secondEncounters: tv ? ["TV"] : ["C", "D"]);

    private static void Reject(JigsawSave save)
    {
        try { JigsawRun.Restore(save); }
        catch (ArgumentException) { return; }
        throw new Exception("Invalid four-boss progress restored.");
    }

    private static void Place(JigsawRun map, JigsawPlacement p)
    {
        Ok(map.Take(1, p.PieceId));
        for (int i = 0; i < p.Rotation; i++)
            Ok(map.Rotate(1));
        Ok(map.Drop(1, p.Anchor));
    }

    private static void Explore(JigsawRun map)
    {
        Ok(map.CompleteAncient(1));
        Ok(map.Continue(1));
    }

    private static Task Manual()
    {
        foreach (bool tv in new[] { false, true })
        {
            var empty = Create(tv);
            Place(empty, new(0, new(0, 4), 0));
            foreach (int second in empty.Bosses.Second)
            {
                var blocked = Create(tv);
                var cell = blocked.Pool[0].Nodes[second - 1].Offset;
                Place(blocked, new(0, new(-cell.X, (tv ? 4 : -4) - cell.Y), 0));
                Check(blocked.AddEdge(1, 0, second).Failure == JigsawFailure.InvalidExternalEndpoint, "No second boss port.");
            }
            Ok(empty.ChooseEnd(1, EndChoice.Manual));
            Check(empty.Inspect().Failure == JigsawFailure.BossUnreachable, "A shape alone cannot unlock a first boss.");

            foreach (int first in empty.Bosses.First)
            {
                var map = Create(tv);
                var offset = map.Pool[0].Nodes[first - 1].Offset;
                bool middle = tv && first == 2;
                Place(map, middle ? new(0, new(4, 8), 2) : new(0, new(-offset.X, 4), 0));
                Ok(map.AddEdge(1, 0, first));
                Ok(map.ChooseEnd(1, EndChoice.Manual));
                Ok(map.Inspect());
                Explore(map);
                Check(map.VotingDestinations.SequenceEqual([first]), "Only the wired leaf may receive a vote.");
                foreach (int other in map.Bosses.Encounters.Keys.Where(id => id != first))
                    Check(!map.VoteDestination(1, other).Success && map.BeginEnter(other) == null, "Blocked boss accepted.");
                Ok(map.SetRemainingSteps(1));
                Ok(map.VoteDestination(1, first));
                Ok(map.FinalizeDestination(first));
                long entry = map.PendingEntry!.Id;
                Ok(map.ConfirmEnter(entry));
                Check(!map.IsEndgame && map.Bosses.ReturnsToMap(first) && map.VotingDestinations.Count == 0 &&
                    !map.TransitionToNextAct().Success, "No second vote or act advance during combat.");
                Ok(map.RecordRoomCompletion(1));
                Check(map.Bosses.Second.SetEquals(map.VotingDestinations), "All follow-ups open after rewards.");
                Ok(map.CompleteRoom(entry));
                map = Reload(map);
                Check(!map.CompleteRoom(entry).Success && !map.TransitionToNextAct().Success &&
                    map.Bosses.Second.SetEquals(map.AvailableDestinations) && map.BossReachedOnTime,
                    "Restoring the first win cannot repeat rewards or advance the act.");
                var won = map.CreateSave();
                Reject(won with { Hunting = won.Hunting! with { BossChecked = false, BossOnTime = false } });
                foreach (int second in map.Bosses.Second)
                {
                    var next = Reload(map);
                    Ok(next.VoteDestination(1, second));
                    Ok(next.FinalizeDestination(second));
                    next = Reload(next);
                    long attempt = next.PendingEntry!.Id;
                    Ok(next.ConfirmEnter(attempt));
                    next = Reload(next);
                    Check(next.IsEndgame && !next.HuntingActive && next.BossReachedOnTime &&
                        next.VotingDestinations.Count == 0, "Final encounter must preserve last-step arrival.");
                    var save = next.CreateSave();
                    Reject(save with { Completed = [0] });
                    Ok(next.CompleteRoom(attempt));
                    next = Reload(next);
                    Check(next.AvailableDestinations.Count == 0 && !next.CompleteRoom(attempt).Success, "No third fight.");
                    Ok(next.TransitionToNextAct());
                    Check(!next.TransitionToNextAct().Success, "The second win may advance only once.");
                }
            }
        }
        return Task.CompletedTask;
    }

    private static Task Automatic()
    {
        foreach (bool tv in new[] { false, true })
            foreach (int seed in new[] { 0, 127, 999 })
            {
                var map = Create(tv, true, seed);
                var witness = JigsawAutomatic.Witness(map) ?? throw new Exception("Missing four-boss witness.");
                Check(map.Pool[0].Shape == (tv ? JigsawShape.T : JigsawShape.O) &&
                    map.Pool.Where(p => p.Nodes.Any(n => n.Room == JigsawRoom.Rest)).Select(p => p.Id).SequenceEqual([1, 2, 3, 4, 5, 6]),
                    "Keep all six rest pieces and the correct boss shape.");
                var manual = Create(tv, true, seed);
                foreach (var p in witness.Placements)
                    Place(manual, p);
                foreach (var e in witness.Edges)
                    Ok(manual.AddEdge(1, e.First, e.Second));
                Ok(manual.ChooseEnd(1, EndChoice.Manual));
                Ok(manual.Inspect());
                Check(JigsawShameMachines.Inspect(Reload(manual).Nodes).Success, "Manual layout lost a machine.");
                int[] path = JigsawAutomatic.ExplorationOrder(map, witness);
                Check(path.Length == map.Budget && path[^1] == 1, "Full-budget automatic route to the only approach.");
                Ok(map.ChooseEnd(1, EndChoice.Automatic));
                Ok(map.FinishAutomatic(map.AutomaticOperation!, JigsawAutomatic.Solve(map, 0)));
                map = Reload(map);
                Explore(map);
                foreach (int id in path[..^1])
                {
                    var attempt = map.BeginEnter(id) ?? throw new Exception($"Cannot enter {id}.");
                    Ok(map.ConfirmEnter(attempt.Id));
                    Ok(map.CompleteRoom(attempt.Id));
                }
                Check(map.VotingDestinations.Intersect(map.Bosses.Encounters.Keys).SequenceEqual([1]), "Boss traversal leaked.");
                var save = map.CreateSave();
                Reject(save with { ExternalEdges = save.ExternalEdges.Where(e => !e.Touches(1)).ToArray() });
                Reject(save with { NextEntry = save.NextEntry + 1, PendingEntry = new(save.NextEntry + 1, 4) });
            }
        return Task.CompletedTask;
    }

    private sealed class CrossMap : ActMap
    {
        protected override MapPoint?[,] Grid { get; } = new MapPoint?[3, 4];
        public override MapPoint StartingMapPoint { get; } = new(0, 0);
        public override MapPoint BossMapPoint { get; } = new(0, 2) { PointType = MapPointType.Boss };
        public override MapPoint SecondBossMapPoint { get; } = new(0, 3) { PointType = MapPointType.Boss };
        internal CrossMap(bool tv)
        {
            Grid[1, 2] = new(1, 2) { PointType = MapPointType.Boss };
            int row = tv ? 2 : 3;
            Grid[2, row] = new(2, row) { PointType = MapPointType.Boss };
        }
    }

    internal static void Native(RunState native, bool tv, EncounterModel[] bosses, MethodInfo prefix)
    {
        var order = JigsawShameBosses.Order(native);
        int count = tv ? 3 : 2;
        Check(order.Length == 4 && order.Distinct().Count() == 4 &&
            (tv ? order[3] == bosses[^1] : !order.Contains(bosses[^1])), "Incorrect synchronized TV order.");
        string[] entries = order.Select(e => e.Id.Entry).ToArray();
        var map = Reload(JigsawRun.CreateForAct(null, 127, 13, true, isShameAct: true,
            firstEncounters: entries[..count], secondEncounters: entries[count..]));
        JigsawShameBosses.Bind(map, JigsawShameBosses.Order(native));
        native.Map = new CrossMap(tv);
        var encounterAt = native.Act.GetType().Assembly.GetType("TheShame.Core.ShameActMap", true)!
            .GetMethod("EncounterAt", BindingFlags.Static | BindingFlags.NonPublic, [typeof(IRunState), typeof(MapCoord)])!;
        var coords = new[] { new MapCoord(0, 2), new MapCoord(1, 2), tv ? new MapCoord(2, 2) : new MapCoord(0, 3),
            tv ? new MapCoord(0, 3) : new MapCoord(2, 3) };
        for (int i = 0; i < 4; i++)
            Check(ReferenceEquals(encounterAt.Invoke(null, [native, coords[i]]), order[i]), "Workshop slot mismatch.");
        foreach (var room in new[] { JigsawRoom.Boss, JigsawRoom.SecondBoss })
        {
            if (room == JigsawRoom.SecondBoss)
                native.Act.MarkRoomVisited(RoomType.Boss);
            var projection = JigsawEntryProjection.Append(native.Map, room == JigsawRoom.Boss ? 4 : 5, room, true);
            native.Map = projection.Map;
            native.AddVisitedMapCoord(projection.Point.coord);
            foreach (int id in room == JigsawRoom.Boss ? map.Bosses.First : map.Bosses.Second)
            {
                var portrait = JigsawNativeArt.BossEncounter(native.Act, map, room, id);
                map.PrepareBoss(native.Act, id);
                Check(prefix.Invoke(null, [native.Act, RoomType.Boss, null]) is true &&
                    ReferenceEquals(portrait, order[id - 1]) && ReferenceEquals(native.Act.PullNextEncounter(RoomType.Boss), portrait),
                    "Projected portrait and entered encounter must match the workshop slot.");
            }
        }
    }
}
