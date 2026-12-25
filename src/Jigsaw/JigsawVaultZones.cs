using System.Collections.ObjectModel;

namespace AllMatters.Jigsaw;

public enum JigsawVaultZoneType
{
    GildedGallery,
    FloodedHold,
    ColdStore,
    DarkArchive,
    AlarmCorridor
}

public sealed record JigsawVaultZone(int Id, JigsawVaultZoneType Type, int[] Nodes);

public static class JigsawVaultZones
{
    private static readonly JigsawVaultZoneType[] Types = Enum.GetValues<JigsawVaultZoneType>();
    public static int TargetCount(int nonAncientNodeCount) => nonAncientNodeCount < 32 ? 2 : 3;

    public static IReadOnlyDictionary<int, JigsawVaultZoneType> Generate(IEnumerable<JigsawNode> nodes, IEnumerable<JigsawEdge> edges, ulong randomState)
    {
        var source = nodes.OrderBy(n => n.Id).ToArray();
        int target = TargetCount(source.Count(n => n.Room != JigsawRoom.Ancient));
        var eligible = source.Where(n => n.Room is not (JigsawRoom.Ancient or JigsawRoom.Boss or JigsawRoom.SecondBoss)).ToArray();
        var ids = eligible.Select(n => n.Id).ToHashSet();
        var adjacency = ids.ToDictionary(id => id, _ => new HashSet<int>());
        foreach (var edge in edges)
            if (ids.Contains(edge.First) && ids.Contains(edge.Second))
            {
                adjacency[edge.First].Add(edge.Second);
                adjacency[edge.Second].Add(edge.First);
            }
        if (eligible.Length < 3)
            return Empty();

        var allEdges = edges.ToArray();
        var essential = EssentialNodes(source, allEdges);
        var candidates = ConnectedCandidates(ids, adjacency);
        ulong state = randomState == 0 ? 1UL : randomState;
        ulong Next()
        {
            state ^= state << 13;
            state ^= state >> 7;
            state ^= state << 17;
            return state;
        }
        var ordered = candidates.Values
            .OrderBy(c => c.Any(essential.Contains))
            .ThenByDescending(c => c.Sum(id => adjacency[id].Count <= 2 ? 3 : 0) + c.Count(id => adjacency[id].Count == 1) * 2)
            .ThenByDescending(c => c.Length)
            .ThenBy(c => c[0])
            .ThenBy(_ => Next())
            .ToArray();
        List<int[]> selected = [];
        for (int desired = target; desired >= 0; desired--)
        {
            selected = [];
            if (FindDisjoint(ordered, desired, 0, selected))
                break;
        }
        if (selected.Count == 0)
            return Empty();

        var types = Types.ToArray();
        for (int i = types.Length - 1; i > 0; i--)
        {
            int j = (int)(Next() % (ulong)(i + 1));
            (types[i], types[j]) = (types[j], types[i]);
        }
        var result = new Dictionary<int, JigsawVaultZoneType>();
        for (int i = 0; i < selected.Count; i++)
            foreach (int id in selected[i])
                result[id] = types[i];
        return new ReadOnlyDictionary<int, JigsawVaultZoneType>(result);

        bool FindDisjoint(IReadOnlyList<int[]> options, int count, int start, List<int[]> output)
        {
            if (output.Count == count)
                return true;
            if (options.Count - start < count - output.Count)
                return false;
            for (int i = start; i < options.Count; i++)
            {
                if (output.Any(previous => previous.Intersect(options[i]).Any()))
                    continue;
                output.Add(options[i]);
                if (FindDisjoint(options, count, i + 1, output))
                    return true;
                output.RemoveAt(output.Count - 1);
            }
            return false;
        }
    }

    private static IReadOnlyDictionary<int, JigsawVaultZoneType> Empty() =>
        new ReadOnlyDictionary<int, JigsawVaultZoneType>(new Dictionary<int, JigsawVaultZoneType>());

    private static Dictionary<string, int[]> ConnectedCandidates(HashSet<int> ids, Dictionary<int, HashSet<int>> adjacency)
    {
        var candidates = new Dictionary<string, int[]>();
        foreach (int start in ids.Order())
        {
            List<HashSet<int>> frontier = [new() { start }];
            for (int depth = 1; depth < 5 && candidates.Count < 20000; depth++)
            {
                List<HashSet<int>> next = [];
                foreach (var set in frontier)
                    foreach (int id in set.SelectMany(value => adjacency[value]).Where(value => !set.Contains(value)).Distinct().Order())
                    {
                        var grown = new HashSet<int>(set) { id };
                        if (grown.Count >= 3)
                        {
                            int[] values = grown.Order().ToArray();
                            candidates.TryAdd(string.Join(',', values), values);
                        }
                        if (grown.Count < 5)
                            next.Add(grown);
                    }
                frontier = next;
            }
        }
        return candidates;
    }

    private static HashSet<int> EssentialNodes(IReadOnlyList<JigsawNode> nodes, IReadOnlyList<JigsawEdge> edges)
    {
        int boss = nodes.FirstOrDefault(n => n.Room == JigsawRoom.Boss)?.Id ?? -1;
        var ordinary = nodes.Select(n => n.Id).Where(id => id != 0 && id != boss).ToHashSet();
        var essential = new HashSet<int>();
        foreach (int removed in ordinary)
        {
            var reachable = Reachable(0, edges, removed);
            if (boss >= 0 && !reachable.Contains(boss))
                essential.Add(removed);
        }
        return essential;
    }

    private static HashSet<int> Reachable(int start, IEnumerable<JigsawEdge> edges, int blocked)
    {
        var seen = new HashSet<int> { start };
        Queue<int> queue = new([start]);
        while (queue.TryDequeue(out int current))
            foreach (var edge in edges.Where(e => e.Touches(current)))
            {
                int next = edge.First == current ? edge.Second : edge.First;
                if (next != blocked && seen.Add(next))
                    queue.Enqueue(next);
            }
        return seen;
    }

    public static bool Validate(IEnumerable<JigsawNode> nodes, IEnumerable<JigsawEdge> edges, IReadOnlyDictionary<int, JigsawVaultZoneType>? zones)
    {
        if (zones == null || zones.Count == 0)
            return true;
        var byId = nodes.ToDictionary(n => n.Id);
        if (zones.Keys.Any(id => !byId.ContainsKey(id) || byId[id].Room is JigsawRoom.Ancient or JigsawRoom.Boss or JigsawRoom.SecondBoss))
            return false;
        var adjacency = zones.Keys.ToDictionary(id => id, _ => new HashSet<int>());
        foreach (var edge in edges)
            if (adjacency.ContainsKey(edge.First) && adjacency.ContainsKey(edge.Second))
            {
                adjacency[edge.First].Add(edge.Second);
                adjacency[edge.Second].Add(edge.First);
            }
        foreach (var group in zones.GroupBy(e => e.Value))
        {
            if (group.Count() is < 3 or > 5)
                return false;
            var seen = new HashSet<int> { group.First().Key };
            Queue<int> queue = new(seen);
            while (queue.TryDequeue(out int id))
                foreach (int next in adjacency[id].Where(n => zones[n] == group.Key))
                    if (seen.Add(next))
                        queue.Enqueue(next);
            if (seen.Count != group.Count())
                return false;
        }
        return true;
    }
}
