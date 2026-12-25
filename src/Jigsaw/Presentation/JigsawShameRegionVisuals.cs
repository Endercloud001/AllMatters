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
        var patches = new List<Patch>();
        foreach (var kind in JigsawShameMachines.Kinds)
        {
            var members = nodes.Where(n => regions.GetValueOrDefault(n.Id) == kind).OrderBy(n => n.Id).ToArray();
            var centers = members.ToDictionary(n => n.Id, n => n.Center);
            var cells = JigsawVaultZoneVisuals.Cells(centers, edges);
            var blocked = new HashSet<GridPoint>();
            foreach (var node in nodes.Where(n => !centers.ContainsKey(n.Id)))
                for (int x = -node.Radius; x <= node.Radius; x++)
                    for (int y = -node.Radius; y <= node.Radius; y++)
                        blocked.Add(node.Center + new GridPoint(x, y));

            // Connect islands by shortest grid paths around foreign rooms, including chests.
            // These cells belong exclusively to the overlay and never enter the road graph.
            var connected = new HashSet<GridPoint> { members.Single(n => n.ShameMachine == kind).Center };
            while (members.Any(n => !connected.Contains(n.Center)))
            {
                var queue = new Queue<GridPoint>(connected);
                var previous = connected.ToDictionary(p => p);
                while (queue.TryDequeue(out var point))
                {
                    if (centers.ContainsValue(point) && !connected.Contains(point))
                    {
                        for (var cursor = point; connected.Add(cursor); cursor = previous[cursor])
                            cells.Add(cursor);
                        break;
                    }
                    foreach (var direction in Directions)
                    {
                        var next = point + direction;
                        if (!blocked.Contains(next) && previous.TryAdd(next, point))
                            queue.Enqueue(next);
                    }
                }
            }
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
                patch.Cells, patch.Outline);
    }
}
