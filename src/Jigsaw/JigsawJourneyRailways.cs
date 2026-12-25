namespace AllMatters.Jigsaw;

/// <summary>Deterministic railway layout for the Journey act.</summary>
public sealed record JigsawJourneyRailwayState(
    int[][] Branches,
    JigsawEdge[] RailEdges,
    int[] Stations,
    int[] Junctions)
{
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlySet<int> StationSet => Stations.ToHashSet();
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlySet<int> JunctionSet => Junctions.ToHashSet();
}

internal static class JigsawJourneyRailways
{
    internal static JigsawJourneyRailwayState Build(IReadOnlyList<JigsawNode> nodes, IReadOnlyList<JigsawEdge> edges, JigsawBossPlan bosses)
    {
        if (!bosses.Journey || bosses.Second.Count != 1)
            return new([], [], [], []);
        int target = bosses.Second.Single();
        var corridor = bosses.First.ToHashSet();
        var forbidden = corridor.Append(0).ToHashSet();
        var graph = nodes.Select(n => n.Id).Where(id => !forbidden.Contains(id)).ToHashSet();
        var links = edges.Where(e => graph.Contains(e.First) && graph.Contains(e.Second)).ToArray();
        var distance = Distances(target, links);
        // Ancient may be a cut vertex. Only open it for transit if the local component lacks two starts.
        if (distance.Count < 3)
        {
            graph = nodes.Select(n => n.Id).Where(id => !corridor.Contains(id)).ToHashSet();
            links = edges.Where(e => graph.Contains(e.First) && graph.Contains(e.Second)).ToArray();
            distance = Distances(target, links);
        }
        var candidates = distance.Keys.Where(id => id != target && id != 0)
            .Select(id => (Id: id, Distance: distance[id], Degree: links.Count(e => e.Touches(id)))).ToArray();
        var next = distance.Keys.ToDictionary(id => id, id => Neighbors(id, links)
            .Where(n => distance[n] == distance[id] - 1).Order().ToArray());
        var memo = new Dictionary<(int, int), Routes>();

        // Every shared edge must occur at the same distance from the boss. Align the two
        // distances, then consider both arms' choices together, including either arm yielding.
        Routes ShortestPair(int a, int b)
        {
            if (a == target && b == target)
                return new([target], [target], 0, 0);
            if (memo.TryGetValue((a, b), out var cached))
                return cached;
            bool moveA = distance[a] >= distance[b];
            bool moveB = distance[b] >= distance[a];
            Routes? bestPair = null;
            foreach (int x in moveA ? next[a] : new[] { a })
                foreach (int y in moveB ? next[b] : new[] { b })
                {
                    var tail = ShortestPair(x, y);
                    var pair = new Routes(moveA ? [a, .. tail.A] : tail.A, moveB ? [b, .. tail.B] : tail.B,
                        tail.SharedEdges + (a == b && x == y ? 1 : 0), tail.SharedNodes + (a == b ? 1 : 0));
                    if (bestPair == null || pair.SharedEdges < bestPair.SharedEdges ||
                        pair.SharedEdges == bestPair.SharedEdges && (pair.SharedNodes < bestPair.SharedNodes ||
                        pair.SharedNodes == bestPair.SharedNodes && Lexicographic(pair.A, pair.B, bestPair.A, bestPair.B) < 0))
                        bestPair = pair;
                }
            return memo[(a, b)] = bestPair ?? throw new InvalidOperationException("No shortest route to the rail boss.");
        }

        var leaves = candidates.Where(x => x.Degree == 1).ToArray();
        var pool = leaves.Length >= 2 ? leaves : leaves.Concat(candidates.Where(c => c.Degree != 1)
            .OrderByDescending(c => c.Distance).ThenBy(c => c.Id).Take(2 - leaves.Length)).ToArray();
        var best = (Score: ulong.MinValue, A: Array.Empty<int>(), B: Array.Empty<int>());
        foreach (var a in pool)
            foreach (var b in pool)
            {
                if (a.Id >= b.Id)
                    continue;
                var pair = ShortestPair(a.Id, b.Id);
                var first = pair.A;
                var second = pair.B;
                int independent = a.Distance + b.Distance - 2 * pair.SharedEdges;
                int total = independent + pair.SharedEdges;
                int minIndependent = Math.Min(a.Distance, b.Distance) - pair.SharedEdges;
                ulong score = ((ulong)(uint)independent << 32) | ((ulong)(uint)minIndependent << 24) |
                    ((ulong)(uint)total << 12) | (uint)Math.Min(a.Distance + b.Distance, 0xfff);
                if (score > best.Score || score == best.Score && Lexicographic(first, second, best.A, best.B) < 0)
                    best = (score, first, second);
            }
        if (best.A.Length == 0)
            return new([], [], [], []);
        return Describe(best.A, best.B);
    }

    // Restore checks the saved paths against their metadata without searching for new routes.
    internal static JigsawJourneyRailwayState Describe(int[] first, int[] second)
    {
        int target = first[^1];
        var rail = EdgeKeys(first).Concat(EdgeKeys(second)).Distinct()
            .Select(k => new JigsawEdge(k.A, k.B)).ToArray();
        var stations = first.Concat(second).Where(id => id != target && id != 0).Distinct().Order().ToArray();
        var common = first.Intersect(second).ToHashSet();
        var junctions = stations.Where(id => common.Contains(id) || rail.Count(e => e.Touches(id)) > 2).ToArray();
        return new([first, second], rail, stations, junctions);
    }

    private sealed record Routes(int[] A, int[] B, int SharedEdges, int SharedNodes);

    private static IEnumerable<int> Neighbors(int id, IReadOnlyList<JigsawEdge> edges) =>
        edges.Where(e => e.Touches(id)).Select(e => e.First == id ? e.Second : e.First);

    private static Dictionary<int, int> Distances(int target, IReadOnlyList<JigsawEdge> edges)
    {
        var distance = new Dictionary<int, int> { [target] = 0 };
        var queue = new Queue<int>();
        queue.Enqueue(target);
        while (queue.TryDequeue(out int node))
            foreach (int neighbor in Neighbors(node, edges))
                if (distance.TryAdd(neighbor, distance[node] + 1))
                    queue.Enqueue(neighbor);
        return distance;
    }

    private static IEnumerable<(int A, int B)> EdgeKeys(IReadOnlyList<int> path)
    { for (int i = 1; i < path.Count; i++) yield return (Math.Min(path[i - 1], path[i]), Math.Max(path[i - 1], path[i])); }
    private static int Lexicographic(int[] a, int[] b, int[] c, int[] d)
    {
        int result = a.AsSpan().SequenceCompareTo(c);
        return result != 0 ? result : b.AsSpan().SequenceCompareTo(d);
    }
}
