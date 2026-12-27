using System.Runtime.CompilerServices;
using Godot;

namespace AllMatters.Jigsaw.Presentation;

internal static class JigsawShameRegionVisuals
{
    internal sealed record Patch(JigsawShameMachine Kind, HashSet<GridPoint> Cells,
        (GridPoint Center, GridPoint Normal)[] Outline);

    private static readonly ConditionalWeakTable<JigsawRun, Patch[]> Cache = new();
    private static readonly GridPoint[] Directions = [new(1, 0), new(0, 1), new(-1, 0), new(0, -1)];

    internal static Patch[] Patches(JigsawRun map) => map.ShameRegions.Count == 0 ? [] :
        Cache.GetValue(map, static run => Build(run.Nodes, run.Edges, run.ShameRegions));

    internal static Patch[] Build(IReadOnlyList<JigsawNode> nodes, IReadOnlyList<JigsawEdge> edges,
        IReadOnlyDictionary<int, JigsawShameMachine> regions)
    {
        if (nodes.Count == 0)
            return [];
        var patches = new List<Patch>();
        // Pre-reserve every region's own member node centers and track claimed cells
        // across all three regions so industrial zones never overlap on the grid.
        var memberCellsByKind = new Dictionary<JigsawShameMachine, HashSet<GridPoint>>();
        foreach (var kind in JigsawShameMachines.Kinds)
            memberCellsByKind[kind] = nodes
                .Where(n => regions.GetValueOrDefault(n.Id) == kind)
                .Select(n => n.Center)
                .ToHashSet();

        int minX = nodes.Min(n => n.Center.X - n.Radius) - 6;
        int maxX = nodes.Max(n => n.Center.X + n.Radius) + 6;
        int minY = nodes.Min(n => n.Center.Y - n.Radius) - 6;
        int maxY = nodes.Max(n => n.Center.Y + n.Radius) + 6;

        var claimed = new HashSet<GridPoint>();
        foreach (var kind in JigsawShameMachines.Kinds)
        {
            var members = nodes.Where(n => regions.GetValueOrDefault(n.Id) == kind).OrderBy(n => n.Id).ToArray();
            if (members.Length == 0)
                continue;
            var centers = members.ToDictionary(n => n.Id, n => n.Center);
            var blocked = new HashSet<GridPoint>(claimed);
            foreach (var node in nodes.Where(n => !centers.ContainsKey(n.Id)))
                for (int x = -node.Radius; x <= node.Radius; x++)
                    for (int y = -node.Radius; y <= node.Radius; y++)
                        blocked.Add(node.Center + new GridPoint(x, y));
            foreach (var other in memberCellsByKind)
                if (other.Key != kind)
                    blocked.UnionWith(other.Value);

            var cells = new HashSet<GridPoint>(centers.Values);
            foreach (var cell in JigsawVaultZoneVisuals.Cells(centers, edges))
                if (!blocked.Contains(cell))
                    cells.Add(cell);

            // Connect islands by shortest grid paths around foreign rooms, chests, and other regions.
            // Bound search to the map envelope so enclosed islands terminate immediately and stay disjoint.
            var connected = new HashSet<GridPoint> { members.Single(n => n.ShameMachine == kind).Center };
            while (members.Any(n => !connected.Contains(n.Center)))
            {
                var queue = new Queue<GridPoint>(connected);
                var previous = connected.ToDictionary(p => p);
                bool found = false;
                while (queue.TryDequeue(out var point))
                {
                    if (centers.ContainsValue(point) && !connected.Contains(point))
                    {
                        for (var cursor = point; connected.Add(cursor); cursor = previous[cursor])
                            cells.Add(cursor);
                        found = true;
                        break;
                    }
                    foreach (var direction in Directions)
                    {
                        var next = point + direction;
                        if (next.X < minX || next.X > maxX || next.Y < minY || next.Y > maxY)
                            continue;
                        if (!blocked.Contains(next) && previous.TryAdd(next, point))
                            queue.Enqueue(next);
                    }
                }
                if (!found)
                    break;
            }
            claimed.UnionWith(cells);
            patches.Add(new(kind, cells, JigsawVaultZoneVisuals.Outline(cells).ToArray()));
        }
        return patches.ToArray();
    }

    internal static JigsawShameMachine? Hit(JigsawRun map, GridPoint point, bool enabled, JigsawNode? node)
    {
        if (!enabled || map.Phase != JigsawPhase.Exploring)
            return null;
        if (node != null)
            return node.ShameMachine;
        return Patches(map).LastOrDefault(p => p.Cells.Contains(point))?.Kind;
    }

    internal static void Draw(JigsawCanvas target, JigsawRun map, Func<GridPoint, Vector2> point, float cell)
    {
        foreach (var patch in Patches(map))
            JigsawVaultZoneVisuals.DrawCells(target, point, cell, JigsawShameMachineVisuals.Tint(patch.Kind),
                patch.Cells, patch.Outline, alphaScale: 0.8f);
    }
}
