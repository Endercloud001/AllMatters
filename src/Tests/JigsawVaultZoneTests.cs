using AllMatters.Jigsaw;

internal static class JigsawVaultZoneTests
{
    internal static readonly (string Name, Func<Task> Test)[] Cases =
    [
        ("Jigsaw Treasure Vault zones use connected roads and 31/32 thresholds", Thresholds),
        ("Jigsaw Treasure Vault zones reject board adjacency without roads", NoRoads)
    ];

    private static (JigsawNode[] Nodes, JigsawEdge[] Edges) Map(int count, bool roads)
    {
        var nodes = Enumerable.Range(0, count + 1).Select(id => new JigsawNode(id, 1, id == 0 ? JigsawRoom.Ancient : JigsawRoom.Combat, new(id, 0))).ToArray();
        var edges = roads ? Enumerable.Range(1, count).Select(id => new JigsawEdge(id - 1, id)).ToArray() : [];
        return (nodes, edges);
    }

    private static Task Thresholds()
    {
        var thirtyOne = Map(31, true);
        var zones31 = JigsawVaultZones.Generate(thirtyOne.Nodes, thirtyOne.Edges, 17);
        Check(zones31.Values.Distinct().Count() == 2 && JigsawVaultZones.Validate(thirtyOne.Nodes, thirtyOne.Edges, zones31), "31-node map creates two connected zones.");
        var thirtyTwo = Map(32, true);
        var zones32 = JigsawVaultZones.Generate(thirtyTwo.Nodes, thirtyTwo.Edges, 17);
        Check(zones32.Values.Distinct().Count() == 3 && JigsawVaultZones.Validate(thirtyTwo.Nodes, thirtyTwo.Edges, zones32), "32-node map creates three connected zones.");
        return Task.CompletedTask;
    }

    private static Task NoRoads()
    {
        var map = Map(32, false);
        Check(JigsawVaultZones.Generate(map.Nodes, map.Edges, 1).Count == 0, "Adjacent cells without edges create no zones.");
        return Task.CompletedTask;
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }
}
