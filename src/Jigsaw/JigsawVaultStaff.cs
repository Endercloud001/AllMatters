using MegaCrit.Sts2.Core.Entities.Players;

namespace AllMatters.Jigsaw;

/// <summary>Pure staff-channel rules. TreasureVault is optional at load time.</summary>
public static class JigsawVaultStaff
{
    private const ulong NightStream = 0x9E3779B97F4A7C15UL;
    private static readonly JigsawRoom[] Outcomes =
        [JigsawRoom.Treasure, JigsawRoom.Shop, JigsawRoom.Combat, JigsawRoom.Unknown];

    public static bool HasStaffTicket(Player player) =>
        JigsawVaultTickets.HasTicket(player, JigsawVaultTicketFlags.Staff);

    public static JigsawNativeShopStock FilterStock(JigsawNativeShopStock stock, JigsawVaultTicketFlags flags) =>
        flags.HasFlag(JigsawVaultTicketFlags.Staff) ? RestrictStaffStock(stock) : stock;

    public static Dictionary<int, JigsawRoom> BuildPreviews(
        IEnumerable<JigsawNode> nodes, bool staff, ulong seed, bool night = false)
    {
        if (!staff)
            return [];
        var result = new Dictionary<int, JigsawRoom>();
        foreach (var node in nodes.Where(n => n.Room == JigsawRoom.Unknown).OrderBy(n => n.Id))
        {
            // Separate the night roll from the original four-way draw without advancing run RNG.
            result[node.Id] = night && (StableRoll(node.Id, seed ^ NightStream) >> 40) / (float)(1 << 24) < 0.15f
                ? JigsawRoom.Unknown
                : Outcomes[(int)(StableRoll(node.Id, seed) % (ulong)Outcomes.Length)];
        }
        return result;
    }

    public static Dictionary<int, JigsawRoom> BuildPreviews(
        IEnumerable<JigsawNode> nodes, IEnumerable<JigsawEdge> edges, bool staff, int revealUntil, ulong seed, bool night = false)
    {
        var nodeList = nodes.ToArray();
        var all = BuildPreviews(nodeList, staff || revealUntil > 0, seed, night);
        if (staff || revealUntil <= 0)
            return all;
        var distance = new Dictionary<int, int> { [0] = 0 };
        var queue = new Queue<int>([0]);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var next in edges.Where(e => e.Touches(current)).Select(e => e.First == current ? e.Second : e.First))
                if (!distance.ContainsKey(next))
                { distance[next] = distance[current] + 1; queue.Enqueue(next); }
        }
        return all.Where(pair => distance.GetValueOrDefault(pair.Key, int.MaxValue) <= revealUntil)
            .ToDictionary(pair => pair.Key, pair => pair.Value);
    }

    public static JigsawRoom PreviewRoom(JigsawRoom declared, IReadOnlyDictionary<int, JigsawRoom>? previews, int nodeId) =>
        declared == JigsawRoom.Unknown && previews?.TryGetValue(nodeId, out var room) == true ? room : declared;

    public static JigsawNativeShopStock RestrictStaffStock(JigsawNativeShopStock stock)
    {
        // Preserve potion and removal slots, while making every card and relic
        // slot unavailable. The original slot layout remains stable on restore.
        static JigsawNativeShopCard EmptyCard(JigsawNativeShopCard value) =>
            value with { Original = null, Modified = null, ModifyingRelics = [] };
        static JigsawNativeShopRelic EmptyRelic(JigsawNativeShopRelic value) => value with { Model = null };
        return stock with
        {
            CharacterCards = stock.CharacterCards.Select(EmptyCard).ToArray(),
            ColorlessCards = stock.ColorlessCards.Select(EmptyCard).ToArray(),
            Relics = stock.Relics.Select(EmptyRelic).ToArray()
        };
    }

    private static ulong StableRoll(int nodeId, ulong seed)
    {
        ulong x = seed ^ (uint)nodeId * 0x9E3779B9u;
        x ^= x >> 30;
        x *= 0xBF58476D1CE4E5B9UL;
        x ^= x >> 27;
        x *= 0x94D049BB133111EBUL;
        x ^= x >> 31;
        return x;
    }
}
