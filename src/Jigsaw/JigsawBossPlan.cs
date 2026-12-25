namespace AllMatters.Jigsaw;

// The fixed pool owns stage membership, including pieces still in the tray.
internal sealed class JigsawBossPlan
{
    internal bool Journey { get; }
    internal bool JourneyHighAscension { get; }
    internal IReadOnlySet<int> First { get; }
    internal IReadOnlySet<int> Second { get; }
    internal IReadOnlyDictionary<int, string> Encounters { get; }
    internal bool Parallel => First.Count > 1;
    internal bool Cross => Parallel && Second.Count != 0;
    internal bool IsBoss(int node) => First.Contains(node) || Second.Contains(node);
    internal IEnumerable<int> All => First.Concat(Second);
    internal bool ReturnsToMap(int node) => Journey ? JourneyHighAscension && First.Concat(Second).Contains(node) : First.Contains(node) && Second.Count != 0;
    internal bool IsFinal(int node) => Journey && !JourneyHighAscension ? First.Concat(Second).Contains(node) : (Second.Count == 0 ? First : Second).Contains(node);

    internal JigsawBossPlan(IEnumerable<JigsawPieceNode> nodes, bool journey = false, bool journeyHighAscension = false)
    {
        Journey = journey;
        JourneyHighAscension = journeyHighAscension;
        First = nodes.Where(n => n.Room == JigsawRoom.Boss).Select(n => n.Id).ToHashSet();
        Second = nodes.Where(n => n.Room == JigsawRoom.SecondBoss).Select(n => n.Id).ToHashSet();
        Encounters = nodes.Where(n => n.EncounterEntry != null).ToDictionary(n => n.Id, n => n.EncounterEntry!);
    }

    internal Dictionary<int, int> IndependentApproaches(IEnumerable<JigsawEdge> edges)
    {
        var blocked = First.Concat(Second).ToHashSet();
        var parent = new Dictionary<int, int> { [0] = -1 };
        var queue = new Queue<int>();
        queue.Enqueue(0);
        foreach (var edge in edges)
        {
            if (edge.First == 0 && !blocked.Contains(edge.Second) && parent.TryAdd(edge.Second, 0))
                queue.Enqueue(edge.Second);
            if (edge.Second == 0 && !blocked.Contains(edge.First) && parent.TryAdd(edge.First, 0))
                queue.Enqueue(edge.First);
        }
        while (queue.TryDequeue(out int id))
            foreach (var edge in edges.Where(e => e.Touches(id)))
            {
                int next = edge.First == id ? edge.Second : edge.First;
                if (!blocked.Contains(next) && parent.TryAdd(next, id))
                    queue.Enqueue(next);
            }
        return parent;
    }

    internal bool HasIndependentRoutes(IEnumerable<JigsawEdge> edges) =>
        Journey && First.Count == 1 && Second.Count == 1 &&
        IndependentApproaches(edges).Count > 0 &&
        First.Concat(Second).All(boss => HasRouteTo(boss, edges));

    internal bool IndependentRoutesWithin(IEnumerable<JigsawEdge> edges, int budget) =>
        Journey && First.Concat(Second).All(boss => DistanceTo(boss, edges) <= budget);

    private int DistanceTo(int boss, IEnumerable<JigsawEdge> edges)
    {
        var blocked = First.Concat(Second).Where(id => id != boss).ToHashSet();
        var seen = new HashSet<int> { 0 };
        var queue = new Queue<(int Id, int Distance)>();
        queue.Enqueue((0, 0));
        var links = edges.ToArray();
        while (queue.TryDequeue(out var current))
            foreach (var edge in links.Where(e => e.Touches(current.Id)))
            {
                int next = edge.First == current.Id ? edge.Second : edge.First;
                if (next == boss)
                    return current.Distance + 1;
                if (!blocked.Contains(next) && seen.Add(next))
                    queue.Enqueue((next, current.Distance + 1));
            }
        return int.MaxValue;
    }

    private bool HasRouteTo(int boss, IEnumerable<JigsawEdge> edges)
    {
        var blocked = First.Concat(Second).Where(id => id != boss).ToHashSet();
        var seen = new HashSet<int> { 0 };
        var queue = new Queue<int>();
        queue.Enqueue(0);
        var links = edges.ToArray();
        while (queue.TryDequeue(out int id))
            foreach (var edge in links.Where(e => e.Touches(id)))
            {
                int next = edge.First == id ? edge.Second : edge.First;
                if (next == boss)
                    return true;
                if (!blocked.Contains(next) && seen.Add(next))
                    queue.Enqueue(next);
            }
        return false;
    }

    // Each boss is a sink. Keep the BFS parents so automatic exploration follows
    // the same shortest route that inspection accepted, even with a shared piece.
    internal Dictionary<int, int> Approaches(IEnumerable<JigsawEdge> edges)
    {
        var links = edges.ToArray();
        var parent = new Dictionary<int, int> { [0] = -1 };
        var queue = new Queue<int>();
        queue.Enqueue(0);
        while (queue.TryDequeue(out int id))
            foreach (int next in links.Where(e => e.Touches(id)).Select(e => e.First == id ? e.Second : e.First).Order())
                if (!Second.Contains(next) && parent.TryAdd(next, id) && !First.Contains(next))
                    queue.Enqueue(next);
        return parent;
    }

    internal int[] ShortestRoute(IEnumerable<JigsawEdge> edges)
    {
        var parent = Approaches(edges);
        int[] Route(int node)
        {
            var path = new List<int>();
            for (int id = node; id != 0; id = parent[id])
                path.Add(id);
            path.Reverse();
            return path.ToArray();
        }
        return First.Where(parent.ContainsKey).Order().Select(Route).MinBy(path => path.Length) ?? [];
    }
}
