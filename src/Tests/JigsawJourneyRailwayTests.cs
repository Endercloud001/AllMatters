using AllMatters.Jigsaw;

internal static class JigsawJourneyRailwayTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases =>
    [
        ("Journey railway T11 graph boundaries", GraphBoundaries),
        ("Journey railway late merge preserves independent rail segments", LateMerge),
        ("Journey railway native proxy degrades when no session exists", SafeProxy),
        ("Journey railway save field remains optional for legacy saves", OptionalSaveField),
        ("Journey railway stations include every route node", RouteStations),
        ("Journey railway restore preserves topology", RestoreTopology),
        ("Journey railway rejects invalid saved stations", RejectInvalidStations)
    ];

    private static JigsawJourneyRailwayState BuildGraph(IEnumerable<int> ids, IEnumerable<(int A, int B)> edges)
    {
        var nodes = ids.Select(id => new JigsawPieceNode(id, new GridPoint(id, 0), id == 90 ? JigsawRoom.Boss : id == 99 ? JigsawRoom.SecondBoss : id == 0 ? JigsawRoom.Ancient : JigsawRoom.Combat, id == 90 ? JigsawRoom.Boss : id == 99 ? JigsawRoom.SecondBoss : id == 0 ? JigsawRoom.Ancient : JigsawRoom.Combat)).ToArray();
        var bosses = new JigsawBossPlan(nodes, journey: true);
        return JigsawJourneyRailways.Build(nodes.Select(n => new JigsawNode(n.Id, 1, n.Room, n.Offset)).ToArray(), edges.Select(e => new JigsawEdge(e.A, e.B)).ToArray(), bosses);
    }

    private static Task GraphBoundaries()
    {
        var singleLeaf = BuildGraph([0, 1, 2, 3, 4, 99, 90], [(0, 1), (1, 2), (2, 3), (3, 99), (2, 4)]);
        if (singleLeaf.Stations.Contains(0) || singleLeaf.Stations.Contains(90) || singleLeaf.Stations.Contains(99)) throw new InvalidOperationException("Forbidden T11 station.");
        var cut = BuildGraph([0, 1, 2, 3, 99, 90], [(0, 1), (1, 99), (0, 2), (2, 3), (3, 99)]);
        if (cut.Stations.Contains(0) || cut.Junctions.Contains(0)) throw new InvalidOperationException("Ancient cut vertex leaked into railway state.");
        return Task.CompletedTask;
    }

    private static Task LateMerge()
    {
        var late = BuildGraph([0, 1, 2, 3, 4, 5, 6, 99, 90], [(0, 1), (1, 2), (2, 3), (3, 99), (0, 4), (4, 5), (5, 6), (6, 3)]);
        if (late.Branches.Length != 2 || late.Branches.Any(path => path.Length < 3)) throw new InvalidOperationException("Rail branches merged too early.");
        if (!late.Stations.SequenceEqual(late.Branches.SelectMany(path => path).Where(id => id is not (0 or 99)).Distinct().Order())) throw new InvalidOperationException("Late merge stations incomplete.");
        return Task.CompletedTask;
    }

    private static Task SafeProxy()
    {
        if (JigsawJourneyRailwayNative.IsRailStation(null))
            throw new InvalidOperationException("Missing Journey session must not report a station.");
        return Task.CompletedTask;
    }

    private static Task OptionalSaveField()
    {
        var save = JigsawRun.Create(137).CreateSave();
        if (save.JourneyRailways != null)
            throw new InvalidOperationException("Non-Journey saves must not carry railway state.");
        return Task.CompletedTask;
    }

    private static JigsawRun AcceptedJourney()
    {
        var map = JigsawRun.CreateForAct(null, 137, 15, true, firstEncounters: ["Corridor"], secondEncounters: ["SunMoon"], journey: true);
        var witness = JigsawAutomatic.Witness(map) ?? throw new InvalidOperationException("No Journey witness.");
        foreach (var placement in witness.Placements)
        {
            if (!map.Take(1, placement.PieceId).Success) throw new InvalidOperationException("Take failed.");
            for (int i = 0; i < placement.Rotation; i++) if (!map.Rotate(1).Success) throw new InvalidOperationException("Rotate failed.");
            if (!map.Drop(1, placement.Anchor).Success) throw new InvalidOperationException("Drop failed.");
        }
        foreach (var edge in witness.Edges) if (!map.AddEdge(1, edge.First, edge.Second).Success) throw new InvalidOperationException("Edge failed.");
        if (!map.ChooseEnd(1, EndChoice.Manual).Success || !map.Inspect().Success) throw new InvalidOperationException("Inspect failed.");
        return map;
    }

    private static Task RouteStations()
    {
        var map = AcceptedJourney();
        var rails = map.JourneyRailways ?? throw new InvalidOperationException("Missing railway state.");
        var along = rails.Branches.SelectMany(path => path).Where(id => id != map.Bosses.Second.Single() && id != 0).Distinct().Order().ToArray();
        if (!along.SequenceEqual(rails.Stations)) throw new InvalidOperationException("Stations omit route nodes.");
        if (rails.Stations.Any(id => map.Bosses.First.Contains(id) || id == 0)) throw new InvalidOperationException("Forbidden station.");
        return Task.CompletedTask;
    }

    private static Task RestoreTopology()
    {
        var map = AcceptedJourney();
        var restored = JigsawRun.Restore(System.Text.Json.JsonSerializer.Deserialize<JigsawSave>(System.Text.Json.JsonSerializer.Serialize(map.CreateSave()))!);
        if (!System.Linq.Enumerable.SequenceEqual(map.JourneyRailways!.Stations, restored.JourneyRailways!.Stations) ||
            !System.Linq.Enumerable.SequenceEqual(map.JourneyRailways.Junctions, restored.JourneyRailways.Junctions))
            throw new InvalidOperationException("Railway topology changed after restore.");
        return Task.CompletedTask;
    }

    private static Task RejectInvalidStations()
    {
        var map = AcceptedJourney();
        var save = map.CreateSave() with { JourneyRailways = map.JourneyRailways! with { Stations = [map.JourneyRailways!.Stations.FirstOrDefault()] } };
        try
        {
            _ = JigsawRun.Restore(save);
        }
        catch (ArgumentException)
        {
            return Task.CompletedTask;
        }
        throw new InvalidOperationException("Invalid railway stations were accepted.");
    }
}
