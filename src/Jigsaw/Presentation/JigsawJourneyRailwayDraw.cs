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
        foreach (var edge in rails.RailEdges)
        {
            var start = centers[edge.First];
            var end = centers[edge.Second];
            var delta = end - start;
            if (delta.LengthSquared() < 1e-4f)
                continue;
            var dir = delta.Normalized();
            var perp = new Vector2(-dir.Y, dir.X);
            int ties = Math.Max(2, (int)Math.Round(delta.Length() / (cell * .24f)));
            var half = perp * cell * .21f;
            for (int i = 1; i < ties; i++)
            {
                var at = start.Lerp(end, (float)i / ties);
                target.DrawLine(at - half, at + half, new Color("6d5e52"), cell * .085f, true);
            }
            var offset = perp * cell * .125f;
            Rail(target, start + offset, end + offset, cell);
            Rail(target, start - offset, end - offset, cell);
        }

        if (map.JourneyHighAscension)
        {
            int first = map.Bosses.First.Single();
            int second = map.Bosses.Second.Single();
            var completed = map.Completed;
            bool firstWon = completed.Contains(first);
            if (firstWon != completed.Contains(second))
                DrawBridge(target, centers[firstWon ? first : second], centers[firstWon ? second : first], cell);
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

    private static void Rail(CanvasItem target, Vector2 start, Vector2 end, float cell)
    {
        target.DrawLine(start, end, Ink, cell * .075f, true);
        target.DrawLine(start, end, Brass, cell * .032f, true);
    }

    private static void DrawBridge(CanvasItem target, Vector2 from, Vector2 to, float cell)
    {
        var delta = to - from;
        if (delta.LengthSquared() < 1e-4f)
            return;
        var direction = delta.Normalized();
        float clearance = Math.Min(cell * 1.4f, delta.Length() * .38f);
        var start = from + direction * clearance;
        var end = to - direction * clearance;
        var control = (start + end) * .5f + Vector2.Down * cell * .6f;
        Vector2 Point(float t) => start.Lerp(control, t).Lerp(control.Lerp(end, t), t);

        var curve = new Vector2[33];
        for (int i = 0; i < curve.Length; i++)
            curve[i] = Point(i / 32f);
        target.DrawPolyline(curve, new Color("fff2bd88"), cell * .28f, true);
        target.DrawPolyline(curve, new Color("ffbc43cc"), cell * .16f, true);
        int count = Math.Max(1, (int)Math.Round(start.DistanceTo(end) / (cell * .42f)));
        for (int i = 0; i < count; i++)
        {
            target.DrawLine(Point((float)i / count), Point((i + .55f) / count), Ink, cell * .05f, true);
            target.DrawCircle(Point((i + .78f) / count), cell * .04f, Colors.White);
        }
        var tangent = (end - control).Normalized();
        var wing = new Vector2(-tangent.Y, tangent.X) * cell * .16f;
        var tail = end - tangent * cell * .24f;
        target.DrawLine(tail + wing, end, Ink, cell * .075f, true);
        target.DrawLine(tail - wing, end, Ink, cell * .075f, true);
    }
}
