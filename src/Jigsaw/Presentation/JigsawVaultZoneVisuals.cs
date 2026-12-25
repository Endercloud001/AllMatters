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
    }}

