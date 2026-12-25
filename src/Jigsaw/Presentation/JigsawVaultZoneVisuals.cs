using Godot;

using AllMatters.Jigsaw;

namespace AllMatters.Jigsaw.Presentation;

internal static class JigsawVaultZoneVisuals
{
    private static readonly Color[] Colors =
    [
        new Color("d9a441", .20f), new Color("4aa7b8", .20f), new Color("9ab7c8", .20f),
        new Color("7556a8", .20f), new Color("c44c45", .20f)
    ];

    internal static JigsawVaultZoneType? Hit(JigsawRun map, Vector2 mouse, Func<GridPoint, Vector2> point, float cell)
    {
        foreach (var group in map.VaultZones.GroupBy(e => e.Value))
        {
            var positions = group.Select(e => point(map.Nodes.First(n => n.Id == e.Key).Center)).ToArray();
            if (positions.Any(at => new Rect2(at - Vector2.One * cell * .85f, Vector2.One * cell * 1.7f).HasPoint(mouse)))
                return group.Key;
            foreach (var edge in map.Edges.Where(e => group.Any(n => n.Key == e.First) && group.Any(n => n.Key == e.Second)))
            {
                var a = point(map.Nodes.First(n => n.Id == edge.First).Center);
                var b = point(map.Nodes.First(n => n.Id == edge.Second).Center);
                var delta = b - a;
                var lengthSquared = delta.LengthSquared();
                var t = lengthSquared == 0 ? 0f : Math.Clamp((mouse - a).Dot(delta) / lengthSquared, 0f, 1f);
                if (mouse.DistanceSquaredTo(a + delta * t) <= cell * cell * .22f)
                    return group.Key;
            }
        }
        return null;
    }

    internal static string Description(JigsawVaultZoneType type) => type switch
    {
        JigsawVaultZoneType.GildedGallery => "镀金画廊：敌我双方获得镀金标记，金币上限提高。",
        JigsawVaultZoneType.FloodedHold => "浸水货舱：所有角色开战获得 2 层虚弱。",
        JigsawVaultZoneType.ColdStore => "冷藏库：敌人会被封箱，首回合获得额外能量。",
        JigsawVaultZoneType.DarkArchive => "暗影档案室：敌我双方易受伤，战斗胜利获得额外金币。",
        _ => "警报走廊：敌人获得力量，玩家首回合额外抽牌。"
    };
    internal static void Draw(JigsawCanvas target, JigsawRun map, Func<GridPoint, Vector2> point, float cell)
    {
        foreach (var group in map.VaultZones.GroupBy(e => e.Value))
        {
            var color = Colors[(int)group.Key % Colors.Length];
            var positions = group.Select(e => point(map.Nodes.First(n => n.Id == e.Key).Center)).ToArray();
            foreach (var at in positions)
                target.DrawRect(new Rect2(at - Vector2.One * cell * .42f, Vector2.One * cell * .84f), color, true);
            foreach (var edge in map.Edges.Where(e => group.Any(n => n.Key == e.First) && group.Any(n => n.Key == e.Second)))
            {
                var a = point(map.Nodes.First(n => n.Id == edge.First).Center);
                var b = point(map.Nodes.First(n => n.Id == edge.Second).Center);
                target.DrawLine(a, b, color, cell * .16f, true);
            }
        }
    }
}
