using System.Reflection;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;

namespace AllMatters.Jigsaw;

/// <summary>Pure staff-channel rules. TreasureVault is optional at load time.</summary>
public static class JigsawVaultStaff
{
    private static readonly JigsawRoom[] Outcomes =
        [JigsawRoom.Treasure, JigsawRoom.Shop, JigsawRoom.Combat, JigsawRoom.Unknown];

    public static bool HasStaffTicket(Player player)
    {
        // Resolve by name so a run without TreasureVault can still load AllMatters.
        foreach (var relic in player.Relics)
        {
            if (relic.GetType().FullName != "TreasureVault.Core.VaultAdmissionTicket")
                continue;
            var flags = relic.GetType().GetProperty("VaultTicketFlags", BindingFlags.Instance | BindingFlags.Public)?.GetValue(relic);
            if (flags is int value)
                return (value & 4) != 0; // VaultTicket.Staff
            if (flags is Enum e)
                return Convert.ToInt32(e) is var bits && (bits & 4) != 0;
        }
        return false;
    }

    public static Dictionary<int, JigsawRoom> BuildPreviews(
        IEnumerable<JigsawNode> nodes, bool staff, ulong seed)
    {
        if (!staff)
            return [];
        var result = new Dictionary<int, JigsawRoom>();
        foreach (var node in nodes.Where(n => n.Room == JigsawRoom.Unknown).OrderBy(n => n.Id))
            result[node.Id] = Outcomes[StableIndex(node.Id, seed)];
        return result;
    }

    public static Dictionary<int, JigsawRoom> BuildPreviews(
        IEnumerable<JigsawNode> nodes, bool staff, int revealUntil, ulong seed)
    {
        var nodeList = nodes.ToArray();
        var all = BuildPreviews(nodeList, staff || revealUntil > 0, seed);
        if (staff || revealUntil <= 0)
            return all;
        return all.Where(pair => nodeList.First(n => n.Id == pair.Key).Center.Y <= revealUntil)
            .ToDictionary(pair => pair.Key, pair => pair.Value);
    }

    public static Dictionary<int, JigsawRoom> BuildPreviews(
        IEnumerable<JigsawNode> nodes, IEnumerable<JigsawEdge> edges, bool staff, int revealUntil, ulong seed)
    {
        var nodeList = nodes.ToArray();
        var all = BuildPreviews(nodeList, staff || revealUntil > 0, seed);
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

    private static int StableIndex(int nodeId, ulong seed)
    {
        ulong x = seed ^ (uint)nodeId * 0x9E3779B9u;
        x ^= x >> 30;
        x *= 0xBF58476D1CE4E5B9UL;
        x ^= x >> 27;
        x *= 0x94D049BB133111EBUL;
        x ^= x >> 31;
        return (int)(x % (ulong)Outcomes.Length);
    }
}
