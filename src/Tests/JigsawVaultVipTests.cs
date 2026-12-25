using AllMatters.Jigsaw;

internal static class JigsawVaultVipTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases() =>
    [
        ("Vault VIP conversion counts, determinism and false-before-true", ConversionMatrix),
        ("Vault VIP conversion persists and projects as treasure", PersistenceAndProjection)
    ];

    private static JigsawRun Make(int count)
    {
        var nodes = Enumerable.Range(1, count).Select(id => new JigsawPieceNode(id, new(id, 0), JigsawRoom.Combat)).ToList();
        nodes.Add(new JigsawPieceNode(100, new(100, 0), JigsawRoom.Treasure));
        var pieces = nodes.Select(node => new JigsawPiece(node.Id, JigsawShape.I, [node], [])).ToArray();
        var run = new JigsawRun(pieces);
        var placements = (Dictionary<int, JigsawPlacement>)typeof(JigsawRun).GetField("placements", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(run)!;
        foreach (var piece in pieces)
            placements[piece.Id] = new(piece.Id, new(0, 0), 0);
        var zones = (Dictionary<int, JigsawVaultZoneType>)typeof(JigsawRun).GetField("vaultZones", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(run)!;
        if (count > 0)
            zones[1] = JigsawVaultZoneType.GildedGallery;
        var external = (List<JigsawEdge>)typeof(JigsawRun).GetField("external", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(run)!;
        external.Add(new(1, 100));
        return run;
    }

    private static Task ConversionMatrix()
    {
        foreach (var (eligible, expected) in new[] { (0, 0), (1, 1), (2, 2), (3, 3), (4, 3) })
        {
            var run = Make(eligible + 1);
            run.ApplyVipTreasure(false);
            Check(run.VipTreasureNodes.Count == 0 && !run.VipTreasureApplied, "A non-VIP sync must not lock conversion.");
            run.ApplyVipTreasure(true);
            Check(run.VipTreasureNodes.Count == expected, $"Expected {expected} VIP conversions for {eligible} eligible nodes.");
            var again = run.ApplyVipTreasure(true);
            Check(again.SetEquals(run.VipTreasureNodes), "VIP conversion is idempotent.");
            var second = Make(eligible + 1);
            second.ApplyVipTreasure(true);
            Check(second.VipTreasureNodes.SetEquals(run.VipTreasureNodes), "VIP conversion is deterministic.");
        }
        return Task.CompletedTask;
    }

    private static Task PersistenceAndProjection()
    {
        var run = Make(4);
        run.ApplyVipTreasure(true);
        var save = run.CreateSave();
        var restored = JigsawRun.Restore(save);
        Check(restored.VipTreasureApplied && restored.VipTreasureNodes.SetEquals(run.VipTreasureNodes), "VIP nodes survive save restore.");
        int node = restored.VipTreasureNodes.First();
        Check(restored.EffectiveRoom(node) == JigsawRoom.Treasure && restored.ResolvedRoom(node) == JigsawRoom.Treasure, "Effective and resolved rooms are treasure.");
        var projection = JigsawEntryProjection.Append(new TestMap(), 0, restored.EffectiveRoom(node));
        Check(projection.Point.PointType == MegaCrit.Sts2.Core.Map.MapPointType.Treasure, "Entry projection uses treasure map point.");
        var zero = Make(0);
        zero.ApplyVipTreasure(true);
        Check(JigsawRun.Restore(zero.CreateSave()).VipTreasureApplied, "Applied zero conversion survives restore.");
        Check(!JigsawRun.Restore(zero.CreateSave() with { VipTreasureNodes = null }).VipTreasureApplied, "Legacy null conversion remains unapplied.");
        return Task.CompletedTask;
    }

    private sealed class TestMap : MegaCrit.Sts2.Core.Map.ActMap
    {
        protected override MegaCrit.Sts2.Core.Map.MapPoint?[,] Grid => new MegaCrit.Sts2.Core.Map.MapPoint?[1, 1];
        public override MegaCrit.Sts2.Core.Map.MapPoint StartingMapPoint => new(0, 0);
        public override MegaCrit.Sts2.Core.Map.MapPoint BossMapPoint => new(0, 0);
        public override MegaCrit.Sts2.Core.Map.MapPoint? SecondBossMapPoint => null;
    }

    private static void Check(bool value, string message)
    { if (!value) throw new Exception(message); }
}
