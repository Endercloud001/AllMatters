using Godot;

using AllMatters.Jigsaw;

namespace AllMatters.Jigsaw.Presentation;

internal static class JigsawVaultZoneVisuals
{
    internal static string Key(JigsawVaultZoneType type) => type switch
    {
        JigsawVaultZoneType.GildedGallery => "GILDED_GALLERY",
        JigsawVaultZoneType.FloodedHold => "FLOODED_HOLD",
        JigsawVaultZoneType.ColdStore => "COLD_STORE",
        JigsawVaultZoneType.DarkArchive => "DARK_ARCHIVE",
        JigsawVaultZoneType.AlarmCorridor => "ALARM_CORRIDOR",
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    private static Color Tint(JigsawVaultZoneType type) => type switch
    {
        JigsawVaultZoneType.GildedGallery => new(.90f, .70f, .26f),
        JigsawVaultZoneType.FloodedHold => new(.30f, .56f, .66f),
        JigsawVaultZoneType.ColdStore => new(.56f, .76f, .84f),
        JigsawVaultZoneType.DarkArchive => new(.36f, .34f, .46f),
        _ => new(.78f, .28f, .22f)
    };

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
    // Roads are axis-aligned. Include every intervening grid cell in the same outline.
    internal static HashSet<GridPoint> Cells(Dictionary<int, GridPoint> centers, IEnumerable<JigsawEdge> edges)
    {
        var cells = centers.Values.ToHashSet();
        foreach (var edge in edges)
        {
            if (!centers.TryGetValue(edge.First, out var a) || !centers.TryGetValue(edge.Second, out var b))
                continue;
            var step = new GridPoint(Math.Sign(b.X - a.X), Math.Sign(b.Y - a.Y));
            int length = Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
            for (int i = 1; i < length; i++)
            {
                a += step;
                cells.Add(a);
            }
        }
        return cells;
    }

    internal static IEnumerable<(GridPoint Center, GridPoint Normal)> Outline(HashSet<GridPoint> cells)
    {
        foreach (var center in cells)
        {
            var normal = new GridPoint(1, 0);
            for (int i = 0; i < 4; i++, normal = normal.Rotate())
                if (!cells.Contains(center + normal))
                    yield return (center, normal);
        }
    }

    internal static void Draw(JigsawCanvas target, JigsawRun map, Func<GridPoint, Vector2> point, float cell)
    {
        if (map.VaultZones.Count == 0)
            return;
        var nodes = map.Nodes.ToDictionary(n => n.Id, n => n.Center);
        foreach (var group in map.VaultZones.GroupBy(e => e.Value))
        {
            var color = Tint(group.Key);
            var cells = Cells(group.ToDictionary(e => e.Key, e => nodes[e.Key]), map.Edges);
            DrawCells(target, point, cell, color, cells, Outline(cells));
        }
    }

    internal static void DrawCells(JigsawCanvas target, Func<GridPoint, Vector2> point, float cell, Color color,
        HashSet<GridPoint> cells, IEnumerable<(GridPoint Center, GridPoint Normal)> outline,
        float alphaScale = 1f)
    {
        alphaScale = Math.Clamp(alphaScale, 0f, 1f);
        float half = cell * .5f;
        foreach (var center in cells)
        {
            var fill = color;
            fill.A *= .22f * alphaScale;
            target.DrawRect(new Rect2(point(center) - Vector2.One * half, Vector2.One * cell), fill);
        }
        foreach (var (center, normal) in outline)
        {
            var outward = new Vector2(normal.X, -normal.Y);
            var middle = point(center) + outward * half;
            var along = outward.Orthogonal() * half;
            var edge = color;
            edge.A *= alphaScale;
            target.DrawLine(middle - along, middle + along, edge, Math.Max(1.5f, cell * .04f), true);
        }
    }
}
