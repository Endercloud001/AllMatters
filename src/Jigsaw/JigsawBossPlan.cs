namespace AllMatters.Jigsaw;

// The fixed pool owns stage membership, including pieces still in the tray.
internal sealed class JigsawBossPlan
{
    internal IReadOnlySet<int> First { get; }
    internal IReadOnlySet<int> Second { get; }
    internal IReadOnlyDictionary<int, string> Encounters { get; }
    internal bool Parallel => First.Count > 1;
    internal bool Cross => Parallel && Second.Count != 0;
    internal bool ReturnsToMap(int node) => First.Contains(node) && Second.Count != 0;
    internal bool IsFinal(int node) => (Second.Count == 0 ? First : Second).Contains(node);

    internal JigsawBossPlan(IEnumerable<JigsawPieceNode> nodes)
    {
        First = nodes.Where(n => n.Room == JigsawRoom.Boss).Select(n => n.Id).ToHashSet();
        Second = nodes.Where(n => n.Room == JigsawRoom.SecondBoss).Select(n => n.Id).ToHashSet();
        Encounters = nodes.Where(n => n.EncounterEntry != null).ToDictionary(n => n.Id, n => n.EncounterEntry!);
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
