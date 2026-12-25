using Godot;

namespace AllMatters.Jigsaw.Presentation;

internal static class JigsawJourneyRailwayDraw
{
    private static readonly Color Ink = new("241d2a");
    private static readonly Color Brass = new("c18e48");
    private static readonly Color Paper = new("decfb2");

    internal static void Draw(CanvasItem target, JigsawRun map, Func<GridPoint, Vector2> point, float cell)
    {
        if (!map.IsJourneyAct || map.JourneyRailways is not { } rails)
            return;
        var centers = map.Nodes.ToDictionary(n => n.Id, n => point(n.Center));
        int boss = map.Bosses.Second.Single();
        foreach (var edge in rails.RailEdges)
        {
            var start = centers[edge.First];
            var end = centers[edge.Second];
            var delta = end - start;
            var dir = delta.Normalized();
            var perp = new Vector2(-dir.Y, dir.X);
            bool bridge = edge.Touches(boss);
            if (bridge)
            {
                target.DrawLine(start, end, new Color("78e4ff55"), cell * .55f, true);
                target.DrawLine(start, end, new Color("ccfaffbb"), cell * .32f, true);
                target.DrawLine(start, end, Colors.White, cell * .06f, true);
            }
            else
            {
                int ties = Math.Max(2, (int)Math.Round(delta.Length() / (cell * .24f)));
                var half = perp * cell * .21f;
                for (int i = 1; i < ties; i++)
                {
                    var at = start.Lerp(end, (float)i / ties);
                    target.DrawLine(at - half, at + half, new Color("6d5e52"), cell * .085f, true);
                }
            }
            var offset = perp * cell * .125f;
            Rail(target, start + offset, end + offset, cell, bridge);
            Rail(target, start - offset, end - offset, cell, bridge);
        }

        foreach (int id in rails.Stations)
        {
            var center = centers[id];
            bool junction = map.IsJourneyJunction(id);
            float radius = cell * (junction ? .79f : .65f);
            target.DrawCircle(center, radius, Ink);
            target.DrawCircle(center, radius - cell * .045f, junction ? new Color("78d5de") : Brass);
            target.DrawCircle(center, cell * .55f, Paper);
            if (junction)
            {
                target.DrawArc(center, cell * .63f, 0, Mathf.Tau, 48, Ink, cell * .04f, true);
                foreach (var direction in new[] { Vector2.Up, Vector2.Down, Vector2.Left, Vector2.Right })
                    target.DrawCircle(center + direction * cell * .69f, cell * .065f, Ink);
            }
        }
    }

    private static void Rail(CanvasItem target, Vector2 start, Vector2 end, float cell, bool bridge)
    {
        target.DrawLine(start, end, bridge ? new Color("478fa7") : Ink, cell * .075f, true);
        target.DrawLine(start, end, bridge ? Colors.White : Brass, cell * .032f, true);
    }
}
