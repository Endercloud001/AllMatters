using Godot;

namespace AllMatters.Jigsaw.Presentation;

// Mirrors STS2_Things.Map.Journey.NJourneyRailwayLayer's ink/bronze/celestial styling scaled to Jigsaw's grid cell.
internal static class JigsawJourneyRailwayDraw
{
    private static readonly Color BgColor = new("CEBFA0");
    private static readonly Color TraveledInk = new("241D2A");
    private static readonly Color UntraveledInk = new("6D5E52");
    private static readonly Color GildedBronzeGlint = new("A8864D");
    private static readonly Color CelestialGoldHalo = new("C89F55");
    private static readonly Color CelestialGoldDash = new("B48942");
    private static readonly Color CelestialMoonHighlight = new("EADBB8");

    internal static void Draw(CanvasItem target, JigsawRun map, Func<GridPoint, Vector2> point, float cell)
    {
        if (!map.IsJourneyAct || map.JourneyRailways is not { } rails)
            return;
        var centers = map.Nodes.ToDictionary(n => n.Id, n => point(n.Center));
        var visited = map.Visited;
        var liftFill = BgColor.Lightened(.08f);

        foreach (var edge in rails.RailEdges)
        {
            var start = centers[edge.First];
            var end = centers[edge.Second];
            var delta = end - start;
            if (delta.LengthSquared() < 1e-4f)
                continue;
            bool traveled = visited.Contains(edge.First) && visited.Contains(edge.Second);
            DrawTrackSegment(target, start, end, cell, traveled);
        }

        foreach (int id in rails.Stations)
        {
            var center = centers[id];
            bool traveled = visited.Contains(id);
            bool active = traveled || map.CurrentNode == id || map.AvailableDestinations.Contains(id);
            if (map.IsJourneyJunction(id))
                DrawGrandJunctionMedallion(target, center, liftFill, cell, traveled, active);
            else
                DrawStandardStationMedallion(target, center, liftFill, cell, traveled, active);
        }

        if (map.JourneyHighAscension)
        {
            int first = map.Bosses.First.Single();
            int second = map.Bosses.Second.Single();
            var completed = map.Completed;
            bool firstWon = completed.Contains(first);
            if (firstWon != completed.Contains(second))
            {
                var boardCenter = centers.Values.Aggregate(Vector2.Zero, (sum, v) => sum + v) / Math.Max(1, centers.Count);
                DrawA10TwinBossBridge(target, centers[firstWon ? first : second], centers[firstWon ? second : first], boardCenter, cell);
            }
        }
    }

    private static void DrawTrackSegment(CanvasItem target, Vector2 start, Vector2 end, float cell, bool traveled)
    {
        var delta = end - start;
        float length = delta.Length();
        var dir = delta / length;
        var perp = new Vector2(-dir.Y, dir.X);
        var ink = traveled ? TraveledInk : UntraveledInk;

        target.DrawLine(start, end, new Color(BgColor, .56f), cell * .26f, true);

        int sleepers = Math.Max(2, (int)Math.Round(length / Math.Max(4f, cell * .18f)));
        var sleeperHalf = perp * cell * .14f;
        var sleeperColor = new Color(ink, traveled ? .82f : .58f);
        float sleeperWidth = Math.Max(1.1f, cell * .028f);
        for (int i = 1; i < sleepers; i++)
        {
            var at = start.Lerp(end, (float)i / sleepers);
            target.DrawLine(at - sleeperHalf, at + sleeperHalf, sleeperColor, sleeperWidth, true);
        }

        var railOffset = perp * cell * .078f;
        var railColor = new Color(ink, traveled ? .92f : .68f);
        float railWidth = Math.Max(1.35f, cell * .036f);
        target.DrawLine(start + railOffset, end + railOffset, railColor, railWidth, true);
        target.DrawLine(start - railOffset, end - railOffset, railColor, railWidth, true);

        if (traveled)
        {
            var glintOffset = perp * cell * .052f;
            var glintColor = new Color(GildedBronzeGlint, .62f);
            float glintWidth = Math.Max(.9f, cell * .018f);
            target.DrawLine(start + glintOffset, end + glintOffset, glintColor, glintWidth, true);
            target.DrawLine(start - glintOffset, end - glintOffset, glintColor, glintWidth, true);
        }
    }

    private static void DrawStandardStationMedallion(CanvasItem target, Vector2 pos, Color liftFill, float cell, bool traveled, bool active)
    {
        float innerR = cell * .54f;
        float outerR = cell * .61f;
        target.DrawCircle(pos, innerR - cell * .01f, new Color(liftFill, active ? .76f : .66f));
        var ink = active ? TraveledInk : UntraveledInk;
        target.DrawArc(pos, innerR, 0f, Mathf.Tau, 36, new Color(ink, active ? .85f : .62f), Math.Max(1.4f, cell * (active ? .034f : .029f)), true);
        target.DrawArc(pos, outerR, 0f, Mathf.Tau, 36, new Color(ink, active ? .68f : .48f), Math.Max(1f, cell * (active ? .023f : .021f)), true);
        if (traveled)
            target.DrawArc(pos, (innerR + outerR) * .5f, 0f, Mathf.Tau, 36, new Color(GildedBronzeGlint, .52f), Math.Max(.9f, cell * .018f), true);

        float dotR = Math.Max(1.6f, cell * (active ? .042f : .036f));
        var dotColor = new Color(ink, active ? .9f : .7f);
        for (int i = 0; i < 4; i++)
        {
            float angle = i * (Mathf.Pi * .5f);
            var at = pos + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * outerR;
            target.DrawCircle(at, dotR, dotColor);
            if (traveled)
                target.DrawCircle(at, dotR * .42f, new Color(GildedBronzeGlint, .92f));
        }
    }

    private static void DrawGrandJunctionMedallion(CanvasItem target, Vector2 pos, Color liftFill, float cell, bool traveled, bool active)
    {
        float innerR = cell * .57f;
        float outerR = cell * .66f;
        target.DrawCircle(pos, innerR - cell * .01f, new Color(liftFill, active ? .84f : .74f));
        var ink = active ? TraveledInk : UntraveledInk;
        target.DrawArc(pos, innerR, 0f, Mathf.Tau, 40, new Color(ink, active ? .92f : .72f), Math.Max(1.6f, cell * (active ? .04f : .034f)), true);
        target.DrawArc(pos, outerR, 0f, Mathf.Tau, 40, new Color(ink, active ? .76f : .58f), Math.Max(1.1f, cell * (active ? .028f : .024f)), true);
        float glintAlpha = traveled ? .74f : active ? .58f : .44f;
        target.DrawArc(pos, (innerR + outerR) * .5f, 0f, Mathf.Tau, 40, new Color(GildedBronzeGlint, glintAlpha), Math.Max(1f, cell * .023f), true);

        var tickColor = new Color(ink, active ? .92f : .76f);
        var jewelColor = new Color(traveled ? GildedBronzeGlint : BgColor.Lightened(.06f), .94f);
        for (int i = 0; i < 8; i++)
        {
            float angle = i * (Mathf.Pi * .25f);
            bool cardinal = (i & 1) == 0;
            var radial = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            float tickLen = cell * (cardinal ? .095f : .062f);
            target.DrawLine(pos + radial * outerR, pos + radial * (outerR + tickLen), tickColor, Math.Max(1f, cell * (cardinal ? .029f : .021f)), true);
            var at = pos + radial * outerR;
            float dotR = Math.Max(1.5f, cell * (cardinal ? (active ? .049f : .043f) : (active ? .037f : .032f)));
            target.DrawCircle(at, dotR, tickColor);
            if (cardinal)
                target.DrawCircle(at, dotR * .44f, jewelColor);
        }
    }

    private static void DrawA10TwinBossBridge(CanvasItem target, Vector2 from, Vector2 to, Vector2 boardCenter, float cell)
    {
        var delta = to - from;
        float dist = delta.Length();
        if (dist < 1e-2f)
            return;
        var direction = delta / dist;
        var perp = new Vector2(-direction.Y, direction.X);
        var mid = (from + to) * .5f;
        // Bow away from the board center so the celestial arc frames the map rather than cutting through the Ancient.
        if (perp.Dot(mid - boardCenter) < 0f)
            perp = -perp;
        float bow = Math.Clamp(dist * .22f, cell * 1.1f, cell * 3.2f);
        float clearance = Math.Min(cell * 1.55f, dist * .34f);
        var start = from + direction * clearance;
        var end = to - direction * clearance;
        var control = mid + perp * bow;

        Vector2 Eval(float t) => start.Lerp(control, t).Lerp(control.Lerp(end, t), t);
        Vector2 Tangent(float t) => ((1f - t) * (control - start) + t * (end - control)).Normalized();

        float pulse = MathF.Sin(Time.GetTicksMsec() / 1000f * 2.4f);
        float intensity = .85f + .15f * pulse;

        const int steps = 40;
        var curve = new Vector2[steps + 1];
        var upper = new Vector2[steps + 1];
        var lower = new Vector2[steps + 1];
        float guideOffset = cell * .095f;
        for (int i = 0; i <= steps; i++)
        {
            float t = (float)i / steps;
            var p = Eval(t);
            var tan = Tangent(t);
            var norm = new Vector2(-tan.Y, tan.X);
            curve[i] = p;
            upper[i] = p + norm * guideOffset;
            lower[i] = p - norm * guideOffset;
        }

        target.DrawPolyline(curve, new Color(BgColor, .52f), Math.Max(6f, cell * .26f), true);
        target.DrawPolyline(curve, new Color(CelestialGoldHalo, .30f * intensity), Math.Max(4f, cell * .17f), true);
        var guideColor = new Color(TraveledInk, .44f * intensity);
        float guideWidth = Math.Max(1f, cell * .022f);
        target.DrawPolyline(upper, guideColor, guideWidth, true);
        target.DrawPolyline(lower, guideColor, guideWidth, true);

        var dashColor = new Color(CelestialGoldDash, .94f * intensity);
        var moonColor = new Color(CelestialMoonHighlight, .55f * intensity);
        var pipColor = new Color(CelestialGoldDash, .90f * intensity);
        float dashWidth = Math.Max(1.8f, cell * .046f);
        float moonWidth = Math.Max(.9f, cell * .019f);
        float arcLen = start.DistanceTo(control) + control.DistanceTo(end);
        int dashes = Math.Max(3, (int)Math.Round(arcLen / Math.Max(12f, cell * .52f)));
        for (int i = 0; i < dashes; i++)
        {
            float t0 = (float)i / dashes;
            float t1 = Math.Min(1f, (i + .58f) / dashes);
            var a = Eval(t0);
            var b = Eval(t1);
            target.DrawLine(a, b, dashColor, dashWidth, true);
            target.DrawLine(a, b, moonColor, moonWidth, true);
            if (i + 1 < dashes)
            {
                float tp = (i + .79f) / dashes;
                var tan = Tangent(tp);
                var norm = new Vector2(-tan.Y, tan.X);
                DrawDiamond(target, Eval(tp), tan, norm, Math.Max(2.2f, cell * .058f), Math.Max(1.7f, cell * .044f), pipColor);
            }
        }

        float fromR = cell * 1.42f;
        float toR = cell * (1.48f + .05f * pulse);
        target.DrawArc(from, fromR, 0f, Mathf.Tau, 40, new Color(TraveledInk, .24f), Math.Max(1.5f, cell * .036f), true);
        target.DrawArc(to, toR, 0f, Mathf.Tau, 48, new Color(CelestialGoldHalo, .34f * intensity), Math.Max(4.5f, cell * .13f), true);
        target.DrawArc(to, toR, 0f, Mathf.Tau, 48, new Color(CelestialGoldDash, .82f * intensity), Math.Max(1.8f, cell * .04f), true);
        target.DrawArc(to, toR - cell * .08f, 0f, Mathf.Tau, 48, new Color(CelestialMoonHighlight, .42f * intensity), Math.Max(.9f, cell * .019f), true);

        var endTan = Tangent(1f);
        var endNorm = new Vector2(-endTan.Y, endTan.X);
        var wingL = end - endTan * cell * .26f + endNorm * cell * .18f;
        var wingR = end - endTan * cell * .26f - endNorm * cell * .18f;
        var tipOuter = new Color(TraveledInk, .92f);
        var tipInner = new Color(CelestialGoldDash, .96f * intensity);
        target.DrawLine(wingL, end, tipOuter, Math.Max(2.6f, cell * .066f), true);
        target.DrawLine(wingR, end, tipOuter, Math.Max(2.6f, cell * .066f), true);
        target.DrawLine(wingL, end, tipInner, Math.Max(1.5f, cell * .036f), true);
        target.DrawLine(wingR, end, tipInner, Math.Max(1.5f, cell * .036f), true);
    }

    private static void DrawDiamond(CanvasItem target, Vector2 center, Vector2 axisA, Vector2 axisB, float halfA, float halfB, Color color)
    {
        Vector2[] pts =
        [
            center + axisA * halfA,
            center + axisB * halfB,
            center - axisA * halfA,
            center - axisB * halfB
        ];
        target.DrawColoredPolygon(pts, color);
    }
}
