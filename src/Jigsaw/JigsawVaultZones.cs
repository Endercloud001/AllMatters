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

/// <summary>Deterministic Treasure Vault exhibit assignment over the finalized road graph.</summary>
public static class JigsawVaultZones
{
    private static readonly JigsawVaultZoneType[] Types = Enum.GetValues<JigsawVaultZoneType>();

    public static int TargetCount(int nonAncientNodeCount) => nonAncientNodeCount < 32 ? 2 : 3;

    public static IReadOnlyDictionary<int, JigsawVaultZoneType> Generate(
        IEnumerable<JigsawNode> nodes, IEnumerable<JigsawEdge> edges, ulong randomState)
    {
        var all = nodes.Where(n => n.Room is not (JigsawRoom.Ancient or JigsawRoom.Boss or JigsawRoom.SecondBoss))
            .OrderBy(n => n.Id).ToArray();
        int target = TargetCount(nodes.Count(n => n.Room != JigsawRoom.Ancient));
        if (all.Length < target * 3)
            return new ReadOnlyDictionary<int, JigsawVaultZoneType>(new Dictionary<int, JigsawVaultZoneType>());

        var ids = all.Select(n => n.Id).ToHashSet();
        var adjacency = ids.ToDictionary(id => id, _ => new HashSet<int>());
        foreach (var edge in edges)
            if (ids.Contains(edge.First) && ids.Contains(edge.Second))
            { adjacency[edge.First].Add(edge.Second); adjacency[edge.Second].Add(edge.First); }

        var candidates = new Dictionary<string, int[]>();
        foreach (int start in ids.Order())
        {
            var frontier = new List<HashSet<int>> { new() { start } };
            for (int depth = 1; depth < 5; depth++)
            {
                var next = new List<HashSet<int>>();
                foreach (var set in frontier)
                {
                    var neighbors = set.SelectMany(id => adjacency[id]).Where(id => !set.Contains(id)).Distinct().Order();
                    foreach (int id in neighbors)
                    {
                        var grown = new HashSet<int>(set) { id };
                        if (grown.Count >= 3 && grown.Count <= 5)
                        {
                            var key = string.Join(',', grown.Order());
                            candidates.TryAdd(key, grown.Order().ToArray());
                        }
                        if (grown.Count < 5) next.Add(grown);
                    }
                }
                frontier = next;
            }
        }

        ulong state = randomState == 0 ? 1UL : randomState;
        ulong Next()
        {
            state ^= state << 13; state ^= state >> 7; state ^= state << 17;
            return state;
        }
        int BranchScore(int[] candidate) => candidate.Sum(id => adjacency[id].Count <= 2 ? 3 : 0)
            + candidate.Count(id => adjacency[id].Count == 1) * 2;
        var ordered = candidates.Values
            .OrderByDescending(c => BranchScore(c))
            .ThenByDescending(c => c.Length)
            .ThenBy(c => c[0])
            .ThenBy(c => Next())
            .ToArray();
        var selected = new List<int[]>();
        bool Search(int index)
        {
            if (selected.Count == target) return true;
            if (ordered.Length - index < target - selected.Count) return false;
            for (int i = index; i < ordered.Length; i++)
            {
                var candidate = ordered[i];
                if (selected.Any(previous => previous.Intersect(candidate).Any())) continue;
                selected.Add(candidate);
                if (Search(i + 1)) return true;
                selected.RemoveAt(selected.Count - 1);
            }
            return false;
        }
        Search(0);
        var result = new Dictionary<int, JigsawVaultZoneType>();
        for (int i = 0; i < selected.Count; i++)
            foreach (int id in selected[i]) result[id] = Types[i % Types.Length];
        return new ReadOnlyDictionary<int, JigsawVaultZoneType>(result);
    }

    public static bool Validate(IEnumerable<JigsawNode> nodes, IEnumerable<JigsawEdge> edges,
        IReadOnlyDictionary<int, JigsawVaultZoneType>? zones)
    {
        if (zones == null || zones.Count == 0) return true;
        var byId = nodes.ToDictionary(n => n.Id);
        if (zones.Keys.Any(id => !byId.ContainsKey(id) || byId[id].Room is JigsawRoom.Ancient or JigsawRoom.Boss or JigsawRoom.SecondBoss)) return false;
        var adjacency = zones.Keys.ToDictionary(id => id, _ => new HashSet<int>());
        foreach (var edge in edges)
            if (adjacency.ContainsKey(edge.First) && adjacency.ContainsKey(edge.Second))
            { adjacency[edge.First].Add(edge.Second); adjacency[edge.Second].Add(edge.First); }
        foreach (var group in zones.GroupBy(e => e.Value))
        {
            if (group.Count() is < 3 or > 5) return false;
            var seen = new HashSet<int> { group.First().Key };
            var queue = new Queue<int>(seen);
            while (queue.TryDequeue(out int id))
                foreach (int next in adjacency[id].Where(n => zones[n] == group.Key))
                    if (seen.Add(next)) queue.Enqueue(next);
            if (seen.Count != group.Count()) return false;
        }
        return true;
    }
}


