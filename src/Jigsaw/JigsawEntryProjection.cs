using HarmonyLib;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace AllMatters.Jigsaw;

/// <summary>A chronological native history projection, with no cyclic logical Children graph.</summary>
internal sealed class JigsawEntryProjection : ActMap
{
    private readonly MapPoint?[,] grid;
    public override MapPoint StartingMapPoint { get; }
    public override MapPoint BossMapPoint { get; }
    public override MapPoint? SecondBossMapPoint { get; }
    protected override MapPoint?[,] Grid => grid;

    private JigsawEntryProjection(ActMap original, int row, MapPoint point, JigsawRoom room, bool parallel = false)
    {
        var start = original.StartingMapPoint;
        var boss = room == JigsawRoom.Boss ? point : original.BossMapPoint;
        var secondBoss = room == JigsawRoom.SecondBoss ? point : original.SecondBossMapPoint;
        grid = new MapPoint?[Math.Max(original.GetColumnCount(), 1), Math.Max(original.GetRowCount(), row + 1)];
        // ShameEncounterOrderPatch only replaces an encounter when Slot sees
        // an extra grid boss. Parallel choices live exclusively in our pool.
        foreach (var old in original.GetAllMapPoints())
            if ((!parallel || old.PointType != MapPointType.Boss) && old.coord.col >= 0 && old.coord.col < grid.GetLength(0) && old.coord.row >= 0 && old.coord.row < grid.GetLength(1))
                grid[old.coord.col, old.coord.row] = old;
        // Native map UI treats every grid entry as a normal point; bosses have dedicated controls.
        grid[point.coord.col, point.coord.row] = point.PointType == MapPointType.Boss ? null : point;

        var present = new Dictionary<MapCoord, MapPoint>
        {
            [start.coord] = start,
            [boss.coord] = boss
        };
        if (secondBoss != null)
            present[secondBoss.coord] = secondBoss;
        for (int col = 0; col < grid.GetLength(0); col++)
            for (int r = 0; r < grid.GetLength(1); r++)
                if (grid[col, r] is { } cell)
                    present[cell.coord] = cell;

        StartingMapPoint = PruneDanglingChildren(start, present);
        BossMapPoint = PruneDanglingChildren(boss, present);
        SecondBossMapPoint = secondBoss == null ? null : PruneDanglingChildren(secondBoss, present);
        for (int col = 0; col < grid.GetLength(0); col++)
            for (int r = 0; r < grid.GetLength(1); r++)
                if (grid[col, r] is { } cell)
                    grid[col, r] = PruneDanglingChildren(cell, present);
        startMapPoints.UnionWith(original.startMapPoints.Where(p => present.ContainsKey(p.coord)));
    }

    private static MapPoint PruneDanglingChildren(MapPoint point, Dictionary<MapCoord, MapPoint> present)
    {
        if (point.Children.All(child => present.ContainsKey(child.coord)))
            return point;
#if STS2_PUBLIC
        // Public 0.107.1 has no MapPoint.FromSerializable.
        var copy = new MapPoint(point.coord.col, point.coord.row)
        {
            PointType = point.PointType,
            CanBeModified = point.CanBeModified
        };
        foreach (var quest in point.Quests)
            copy.AddQuest(quest);
#else
        var copy = MapPoint.FromSerializable(SerializableMapPoint.FromMapPoint(point));
#endif
        foreach (var child in point.Children)
            if (present.TryGetValue(child.coord, out var target))
                copy.AddChildPoint(target);
        return copy;
    }

    internal static ActMap RepairLegacyBossPoints(ActMap original)
    {
        // Only repair disconnected legacy Jigsaw projections placed at col == 0;
        // native cross/pair maps (such as TheShame's ShameActMap) legitimately
        // keep connected Boss points in the grid alongside BossMapPoint.
        var referenced = new HashSet<MapCoord>();
        foreach (var point in original.GetAllMapPoints().Append(original.StartingMapPoint).Append(original.BossMapPoint))
            foreach (var child in point.Children)
                referenced.Add(child.coord);
        if (original.SecondBossMapPoint is { } second)
            foreach (var child in second.Children)
                referenced.Add(child.coord);

        var bosses = original.GetAllMapPoints()
            .Where(point => point.PointType == MapPointType.Boss &&
                point.coord.col == 0 &&
                point.Children.Count == 0 &&
                !referenced.Contains(point.coord))
            .OrderBy(point => point.coord.row).ToArray();
        ActMap repaired = original;
        for (int index = 0; index < bosses.Length; index++)
            repaired = new JigsawEntryProjection(repaired, bosses[index].coord.row, bosses[index],
                index == 0 ? JigsawRoom.Boss : JigsawRoom.SecondBoss);
        return repaired;
    }
    public static (ActMap Map, MapPoint Point) Append(ActMap original, int row, JigsawRoom room, bool parallel = false)
    {
        var point = new MapPoint(0, row)
        {
            PointType = room switch
            {
                JigsawRoom.Combat => MapPointType.Monster,
                JigsawRoom.Unknown => MapPointType.Unknown,
                JigsawRoom.Elite => MapPointType.Elite,
                JigsawRoom.Shop => MapPointType.Shop,
                JigsawRoom.Rest => MapPointType.RestSite,
                JigsawRoom.Treasure => MapPointType.Treasure,
                JigsawRoom.Boss or JigsawRoom.SecondBoss => MapPointType.Boss,
                _ => throw new InvalidOperationException("This is not an exploration destination.")
            }
        };
        return (new JigsawEntryProjection(original, row, point, room, parallel), point);
    }
}

// Saved legacy projections placed Boss points among normal map controls. Repair
// before MapChanged subscribers mount their controls, including while continuing a run.
#if !STS2_PUBLIC
[HarmonyPatch(typeof(RunManager), nameof(RunManager.InvokeMapChanged))]
internal static class JigsawRepairLegacyNativeMap
{
    private static void Prefix()
    {
        if (JigsawNativeSession.Current is { Map: not null } session)
            session.Native.Map = JigsawEntryProjection.RepairLegacyBossPoints(session.Native.Map);
    }
}
#else
[HarmonyPatch(typeof(RunManager), nameof(RunManager.GenerateMap))]
internal static class JigsawRepairLegacyNativeMap
{
    private static void Postfix(ref Task __result) => __result = Repair(__result);
    private static async Task Repair(Task original)
    {
        await original;
        if (JigsawNativeSession.Current is { Map: not null } session)
            session.Native.Map = JigsawEntryProjection.RepairLegacyBossPoints(session.Native.Map);
    }
}

[HarmonyPatch(typeof(MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen), "SetMap")]
internal static class JigsawRepairLegacyPublicMapControls
{
    private static void Prefix(ref ActMap map)
    {
        if (JigsawNativeSession.Current is not { Map: not null } session || !ReferenceEquals(session.Native.Map, map))
            return;
        map = JigsawEntryProjection.RepairLegacyBossPoints(map);
        session.Native.Map = map;
    }
}
#endif
