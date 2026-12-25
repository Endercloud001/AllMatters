using Godot;

namespace AllMatters.Jigsaw.Presentation;

internal static class JigsawJourneyRailwayDraw
{
    internal static void Draw(CanvasItem target, JigsawRun map, Func<GridPoint, Vector2> point, float cell)
    {
        var rails = map.JourneyRailways;
        if (!map.IsJourneyAct || rails == null || rails.RailEdges.Length == 0)
            return;
        var nodes = map.Nodes.ToDictionary(n => n.Id);
        foreach (var edge in rails.RailEdges)
        {
            if (!nodes.TryGetValue(edge.First, out var a) || !nodes.TryGetValue(edge.Second, out var b))
                continue;
            var start = point(a.Center);
            var end = point(b.Center);
            target.DrawLine(start, end, new Color("d2a84b"), Math.Max(3, cell * .11f), true);
            var delta = end - start;
            int ties = Math.Max(2, (int)(delta.Length() / Math.Max(1, cell * .48f)));
            for (int i = 1; i < ties; i++)
            {
                var at = start.Lerp(end, (float)i / ties);
                target.DrawSetTransform(at, delta.Angle());
                target.DrawLine(new Vector2(-cell * .17f, 0), new Vector2(cell * .17f, 0), new Color("6b4930"), Math.Max(2, cell * .08f), true);
            }
            target.DrawSetTransform(Vector2.Zero);
        }
        foreach (var id in rails.Stations)
            if (nodes.TryGetValue(id, out var node))
                target.DrawCircle(point(node.Center), cell * .26f, new Color("f4d79a"));
        foreach (var id in rails.Junctions)
            if (nodes.TryGetValue(id, out var node))
                target.DrawCircle(point(node.Center), cell * .34f, new Color("83d4e8"));
    }
}
