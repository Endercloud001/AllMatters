namespace AllMatters.Jigsaw;

/// Deterministic, in-place VIP conversion for Treasure Vault puzzle maps.
public sealed partial class JigsawRun
{
    private HashSet<int>? vipTreasureNodes;
    public bool VipTreasureApplied => vipTreasureNodes != null;
    public IReadOnlySet<int> VipTreasureNodes => vipTreasureNodes ?? (IReadOnlySet<int>)new HashSet<int>();
    public bool IsVipTreasure(int nodeId) => vipTreasureNodes?.Contains(nodeId) == true;
    public JigsawRoom EffectiveRoom(int nodeId)
    {
        var node = Nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node == null)
            return Pool.SelectMany(piece => piece.Nodes).FirstOrDefault(n => n.Id == nodeId)?.Room ?? JigsawRoom.Unknown;
        return IsVipTreasure(nodeId) ? JigsawRoom.Treasure : node.Room;
    }

    /// Applies once. The original node room, edges, zones and toll gates remain untouched.
    public IReadOnlySet<int> ApplyVipTreasure(bool vip)
    {
        if (!vip)
            return VipTreasureNodes;
        if (vipTreasureNodes != null)
            return VipTreasureNodes;
        var nodes = Nodes;
        var originalTreasures = nodes.Where(n => n.Room == JigsawRoom.Treasure).Select(n => n.Id).ToHashSet();
        var eligible = nodes.Where(n => n.Room == JigsawRoom.Combat && !vaultZones.ContainsKey(n.Id) &&
            !Edges.Any(e => e.Touches(n.Id) && originalTreasures.Contains(e.First == n.Id ? e.Second : e.First)))
            .Select(n => n.Id).Order().ToArray();
        int count = Math.Min(3, eligible.Length);
        if (count == 0)
        {
            vipTreasureNodes = [];
            return VipTreasureNodes;
        }
        ulong state = generationRandomState ^ 0xD1B54A32D192ED03UL;
        if (state == 0)
            state = 0x9E3779B97F4A7C15UL;
        ulong Next()
        {
            state ^= state << 13;
            state ^= state >> 7;
            state ^= state << 17;
            return state;
        }
        var ranked = eligible.OrderBy(_ => Next()).ThenBy(id => id).ToArray();
        var selected = new List<int>(count);
        foreach (var id in ranked)
        {
            if (selected.Count == count)
                break;
            bool adjacent = selected.Any(chosen => Edges.Any(e => e.Connects(chosen, id)));
            if (!adjacent)
                selected.Add(id);
        }
        foreach (var id in ranked)
            if (selected.Count < count && !selected.Contains(id))
                selected.Add(id);
        vipTreasureNodes = selected.Order().ToHashSet();
        return VipTreasureNodes;
    }

    public IReadOnlySet<int> ApplyVipTreasure() => ApplyVipTreasure(true);

    internal void RestoreVipTreasure(int[]? values)
    {
        if (values == null)
            return;
        var ids = values.ToHashSet();
        if (values.Length > 3 || ids.Count != values.Length)
            throw new ArgumentException("Saved VIP treasure nodes are duplicated or exceed three nodes.");
        var nodes = Nodes.ToDictionary(n => n.Id);
        var treasures = nodes.Values.Where(n => n.Room == JigsawRoom.Treasure).Select(n => n.Id).ToHashSet();
        foreach (var id in values)
        {
            if (!nodes.TryGetValue(id, out var node) || node.Room != JigsawRoom.Combat || vaultZones.ContainsKey(id) ||
                Edges.Any(e => e.Touches(id) && treasures.Contains(e.First == id ? e.Second : e.First)))
                throw new ArgumentException("Saved VIP treasure node is not an eligible combat node.");
        }
        vipTreasureNodes = ids;
    }
}
