using AllMatters.Jigsaw;
using AllMatters.Jigsaw.Presentation;
using HarmonyLib;

internal static class JigsawVaultVipTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        yield return ("Jigsaw held pieces use their own room before placement", HeldPreview);
        yield return ("Vault VIP conversion counts, determinism and false-before-true", ConversionMatrix);
        yield return ("Vault VIP conversion persists and projects as treasure", PersistenceAndProjection);
        yield return ("Vault VIP conversion preserves zones and toll gates", PreserveMapState);
        yield return ("Vault VIP invalid saves are rejected", InvalidSaves);
        if (Environment.GetEnvironmentVariable("ALLMATTERS_VAULT_DLL") is { Length: > 0 } path && File.Exists(path))
            yield return ("Vault VIP native patches and encounter weight", () => NativeWorkshop(path));
    }

    private static Task HeldPreview()
    {
        var run = new JigsawRun([new JigsawPiece(1, JigsawShape.I, [new JigsawPieceNode(7, default, JigsawRoom.Shop)], [])]);
        Check(run.Take(1, 1).Success && run.Nodes.All(n => n.Id != 7), "Held piece must be absent from placed nodes.");
        var node = new JigsawNode(7, 1, JigsawRoom.Shop, default);
        Check(run.EffectiveRoom(7) == JigsawRoom.Shop && run.VaultPreviewRoom(7) == JigsawRoom.Shop,
            "Unplaced rooms must resolve safely from the pool.");
        foreach (bool preview in new[] { true, false })
        {
            var icon = JigsawScreen.IconRooms(run, node, preview);
            Check(icon.Room == node.Room && icon.Resolved == null, "Editing must skip exploration icon resolution.");
        }
        return Task.CompletedTask;
    }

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
        external.Add(new(2, 100));
        for (int id = 4; id <= count; id++)
            external.Add(new(id - 1, id));
        return run;
    }

    private static Task ConversionMatrix()
    {
        foreach (var (eligible, expected) in new[] { (0, 0), (1, 1), (2, 2), (3, 3), (4, 3) })
        {
            var run = Make(eligible + 2);
            run.ApplyVipTreasure(false);
            Check(run.VipTreasureNodes.Count == 0 && !run.VipTreasureApplied, "A non-VIP sync must not lock conversion.");
            run.ApplyVipTreasure(true);
            Check(run.VipTreasureNodes.Count == expected, $"Expected {expected} VIP conversions for {eligible} eligible nodes.");
            Check(!run.IsVipTreasure(1) && !run.IsVipTreasure(2), "Zone and treasure neighbors are excluded independently.");
            var again = run.VipTreasureNodes.ToHashSet();
            run.ApplyVipTreasure(true);
            Check(again.SetEquals(run.VipTreasureNodes), "VIP conversion is idempotent.");
            var second = Make(eligible + 2);
            second.ApplyVipTreasure(true);
            Check(second.VipTreasureNodes.SetEquals(run.VipTreasureNodes), "VIP conversion is deterministic.");
        }
        return Task.CompletedTask;
    }

    private static Task PersistenceAndProjection()
    {
        var run = RealRun();
        run.ApplyVipTreasure(true);
        var save = run.CreateSave();
        var restored = JigsawRun.Restore(save);
        Check(restored.VipTreasureApplied && restored.VipTreasureNodes.SetEquals(run.VipTreasureNodes), "VIP nodes survive save restore.");
        Check(restored.ApplyVipTreasure(true).SetEquals(run.VipTreasureNodes), "Reapplying preserves saved picks.");
        int node = restored.VipTreasureNodes.First();
        Check(restored.EffectiveRoom(node) == JigsawRoom.Treasure && restored.ResolvedRoom(node) == JigsawRoom.Treasure, "Effective and resolved rooms are treasure.");
        var projection = JigsawEntryProjection.Append(new TestMap(), 0, restored.EffectiveRoom(node));
        Check(projection.Point.PointType == MegaCrit.Sts2.Core.Map.MapPointType.Treasure, "Entry projection uses treasure map point.");
        var zero = JigsawRun.Restore(save with { VipTreasureNodes = [] });
        Check(zero.VipTreasureApplied && zero.ApplyVipTreasure(true).Count == 0 && zero.CreateSave().VipTreasureNodes is [],
            "Even on a map with candidates, an applied empty result cannot reroll.");
        Check(!JigsawRun.Restore(save with { VipTreasureNodes = null }).VipTreasureApplied, "Legacy null conversion remains unapplied.");
        return Task.CompletedTask;
    }

    internal static JigsawRun RealRun(bool forValidation = false, bool fullLayout = false)
    {
        for (int seed = 1; seed <= 64; seed++)
        {
            var run = JigsawRun.CreateForAct(JigsawSettlement.Vault, seed, 15, false);
            run.SoulParty = new VaultParty();
            Check(run.ChooseEnd(1, EndChoice.Automatic).Success, "Automatic choice accepted.");
            Check(run.FinishAutomatic(run.AutomaticOperation!, JigsawAutomatic.Solve(run, fullLayout ? 10000 : 0)).Success, "Automatic vault map accepted.");
            if (fullLayout && run.Placements.Count != 14)
                continue;
            var nodes = run.Nodes;
            var edges = run.Edges;
            var treasures = nodes.Where(n => n.Room == JigsawRoom.Treasure).Select(n => n.Id).ToArray();
            var fights = nodes.Where(n => n.Room == JigsawRoom.Combat).Select(n => n.Id).ToArray();
            bool NearChest(int id) => treasures.Any(t => edges.Any(e => e.Connects(id, t)));
            bool InZone(int id) => run.VaultZones.ContainsKey(id);
            if (forValidation && (!fights.Any(id => InZone(id) && !NearChest(id)) || !fights.Any(id => !InZone(id) && NearChest(id))))
                continue;
            if (run.SoulGates.Count > 0 && run.VaultZones.Count > 0 &&
                fights.Count(id => !InZone(id) && !NearChest(id)) >= (forValidation ? 4 : 1))
                return run;
        }
        throw new Exception("No deterministic vault seed produced gates and VIP candidates.");
    }

    private sealed class VaultParty : IJigsawSoulParty
    {
        public JigsawGateKind GateKind => JigsawGateKind.VaultToll;
        public bool CanPay() => true;
        public Task<Action?> TryPay() => Task.FromResult<Action?>(null);
    }

    private static Task PreserveMapState()
    {
        var run = RealRun();
        var gateList = (List<JigsawSoulGate>)typeof(JigsawRun).GetField("soulGates", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(run)!;
        gateList[0] = gateList[0] with { Used = true };
        var gates = run.SoulGates.ToArray();
        var prices = gates.Select(g => JigsawScreen.DescribeGate(g).Description).ToArray();
        Check(gates.All(g => g.Kind == JigsawGateKind.VaultToll) && gates[0].Used &&
            JigsawScreen.DescribeGate(gates[0] with { Used = false }).Lines[0] == "20", "The opened gate had a 20 gold toll.");
        var zones = run.VaultZones.OrderBy(p => p.Key).ToArray();
        run.ApplyVipTreasure(true);
        Check(run.VipTreasureNodes.Count > 0, "Real vault map must convert at least one VIP candidate.");
        Check(run.SoulGates.SequenceEqual(gates) && run.SoulGates.Select(g => JigsawScreen.DescribeGate(g).Description).SequenceEqual(prices), "VIP conversion must preserve toll gates.");
        Check(run.VaultZones.OrderBy(p => p.Key).SequenceEqual(zones), "VIP conversion must preserve exhibit zones.");
        return Task.CompletedTask;
    }

    private static Task InvalidSaves()
    {
        var run = RealRun(forValidation: true);
        var save = run.CreateSave();
        _ = JigsawRun.Restore(save);
        var combat = run.Nodes.Where(n => n.Room == JigsawRoom.Combat).Select(n => n.Id).ToArray();
        var treasures = run.Nodes.Where(n => n.Room == JigsawRoom.Treasure).Select(n => n.Id).ToArray();
        bool NearChest(int id) => treasures.Any(t => run.Edges.Any(e => e.Connects(id, t)));
        var zone = combat.First(id => run.VaultZones.ContainsKey(id) && !NearChest(id));
        var outside = combat.Where(id => !run.VaultZones.ContainsKey(id)).ToArray();
        var adjacent = outside.First(NearChest);
        var eligible = outside.Where(id => !NearChest(id)).Take(4).ToArray();
        int[][] samples = [[zone], [adjacent], eligible, [0], [eligible[0], eligible[0]], [-1]];
        foreach (var values in samples)
        {
            try
            { JigsawRun.Restore(save with { VipTreasureNodes = values }); throw new Exception("Invalid VIP save was accepted."); }
            catch (ArgumentException) { }
        }
        return Task.CompletedTask;
    }

    private static Task NativeWorkshop(string path)
    {
        var assembly = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(MegaCrit.Sts2.Core.Runs.RunState).Assembly)!.LoadFromAssemblyPath(Path.GetFullPath(path));
        var act = assembly.GetType("TreasureVault.Core.Acts.TreasureVault", true)!;
        JigsawVaultZoneNative.Install(act);
        var effects = assembly.GetType("TreasureVault.Events.VaultMapEffects", true)!;
        foreach (var method in new[] { "RegenerateMap", "AddVipTreasure" })
        {
            var target = effects.GetMethods().First(m => m.Name == method);
            Check(Harmony.GetPatchInfo(target)?.Prefixes.Any(p => p.owner == "AllMatters.VaultZones") == true, $"{method} has VaultZones prefix.");
        }
        var selector = assembly.GetType("TreasureVault.Monsters.Encounters.VaultEncounterSelector", true)!;
        var weight = selector.GetMethod("Weight")!;
        var parameters = weight.GetParameters();
        var encounterType = parameters[0].ParameterType;
        var wingType = parameters[1].ParameterType;
        var ticketType = parameters[2].ParameterType;
        var elite = assembly.GetType("TreasureVault.Monsters.Encounters.RaiderCrewElite", true)!;
        Check(!elite.IsAbstract && encounterType.IsAssignableFrom(elite), "Raider crew is a concrete vault encounter.");
        var encounter = Activator.CreateInstance(elite)!;
        var traits = (Enum)encounterType.GetProperty("Traits")!.GetValue(encounter)!;
        Check(traits.HasFlag((Enum)Enum.Parse(traits.GetType(), "Vip")), "Raider crew has the VIP trait.");
        var nature = Enum.Parse(wingType, "Nature");
        var none = Enum.Parse(ticketType, "None");
        var vip = Enum.Parse(ticketType, "Vip");
        float baseWeight = (float)weight.Invoke(null, [encounter, nature, none])!;
        float vipWeight = (float)weight.Invoke(null, [encounter, nature, vip])!;
        Check(baseWeight > 0f && MathF.Abs(vipWeight - baseWeight * 1.5f) < 1e-4f, "VIP encounter weight must be multiplied by 1.5.");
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
