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
        var candidates = FindCandidates(graph, links, target);
        // Ancient may be a cut vertex. Prefer the component reachable without it,
        // but use it as transit when that component cannot provide two starts.
        if (candidates.Length < 2)
        {
            graph = nodes.Select(n => n.Id).Where(id => !corridor.Contains(id)).ToHashSet();
            links = edges.Where(e => graph.Contains(e.First) && graph.Contains(e.Second)).ToArray();
            candidates = FindCandidates(graph.Where(id => id != 0).ToHashSet(), links, target);
        }
        if (candidates.Length == 0)
            return new([], [], [], []);
        var leaves = candidates.Where(x => x.Degree == 1).ToArray();
        var pool = leaves.Length >= 2 ? leaves : leaves.Concat(candidates.Where(c => c.Degree != 1)
            .OrderByDescending(c => c.Distance).ThenBy(c => c.Id).Take(2 - leaves.Length)).ToArray();
        var best = (Score: ulong.MinValue, A: Array.Empty<int>(), B: Array.Empty<int>());
        foreach (var a in pool)
            foreach (var b in pool)
            {
                if (a.Id >= b.Id)
                    continue;
                var first = Path(a.Id, target, links);
                var second = Path(b.Id, target, links);
                if (first.Length == 0 || second.Length == 0)
                    continue;
                var firstEdges = EdgeKeys(first).ToHashSet();
                var secondEdges = EdgeKeys(second).ToHashSet();
                int independent = firstEdges.Except(secondEdges).Count() + secondEdges.Except(firstEdges).Count();
                int total = firstEdges.Union(secondEdges).Count();
                int minIndependent = Math.Min(firstEdges.Except(secondEdges).Count(), secondEdges.Except(firstEdges).Count());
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

    private static (int Id, int Distance, int Degree)[] FindCandidates(HashSet<int> graph, IReadOnlyList<JigsawEdge> links, int target)
        => graph.Where(id => id != target)
            .Select(id => (Id: id, Distance: Distance(id, target, links), Degree: links.Count(e => e.Touches(id))))
            .Where(x => x.Distance >= 0).ToArray();

    private static int Distance(int start, int target, IReadOnlyList<JigsawEdge> edges)
        => Path(start, target, edges).Length is var length && length == 0 ? -1 : length - 1;

    private static int[] Path(int start, int target, IReadOnlyList<JigsawEdge> edges)
    {
        var previous = new Dictionary<int, int> { [start] = -1 };
        var queue = new Queue<int>();
        queue.Enqueue(start);
        while (queue.TryDequeue(out int node))
        {
            if (node == target)
                break;
            foreach (var edge in edges.Where(e => e.Touches(node)).OrderBy(e => e.First == node ? e.Second : e.First))
            {
                int next = edge.First == node ? edge.Second : edge.First;
                if (previous.TryAdd(next, node))
                    queue.Enqueue(next);
            }
        }
        if (!previous.ContainsKey(target))
            return [];
        var path = new List<int>();
        for (int node = target; node >= 0; node = previous[node])
            path.Add(node);
        path.Reverse();
        return path.ToArray();
    }

    private static IEnumerable<(int A, int B)> EdgeKeys(IReadOnlyList<int> path)
    { for (int i = 1; i < path.Count; i++) yield return (Math.Min(path[i - 1], path[i]), Math.Max(path[i - 1], path[i])); }
    private static int Lexicographic(int[] a, int[] b, int[] c, int[] d)
    {
        int result = a.AsSpan().SequenceCompareTo(c);
        return result != 0 ? result : b.AsSpan().SequenceCompareTo(d);
    }
}
