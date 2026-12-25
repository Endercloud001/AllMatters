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

    internal static void Draw(JigsawCanvas target, JigsawRun map, Func<GridPoint, Vector2> point, float cell)
    {
        if (map.VaultZones.Count == 0) return;
        foreach (var group in map.VaultZones.GroupBy(e => e.Value))
        {
            var nodes = group.Select(e => map.Nodes.First(n => n.Id == e.Key)).ToArray();
            float pad = cell * .65f;
            float minX = nodes.Min(n => point(n.Center).X) - pad, maxX = nodes.Max(n => point(n.Center).X) + pad;
            float minY = nodes.Min(n => point(n.Center).Y) - pad, maxY = nodes.Max(n => point(n.Center).Y) + pad;
            var polygon = new Vector2[]
            {
                new(minX, minY), new(maxX, minY), new(maxX, maxY), new(minX, maxY)
            };
            target.DrawPolygon(polygon, [Colors[(int)group.Key % Colors.Length]]);
            target.DrawPolyline(polygon, Colors[(int)group.Key % Colors.Length], 2f, true);
        }
    }
}


