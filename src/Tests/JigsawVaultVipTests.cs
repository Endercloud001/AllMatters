using AllMatters.Jigsaw;
using HarmonyLib;

internal static class JigsawVaultVipTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        yield return ("Vault VIP conversion counts, determinism and false-before-true", ConversionMatrix);
        yield return ("Vault VIP conversion persists and projects as treasure", PersistenceAndProjection);
        yield return ("Vault VIP conversion preserves zones and toll gates", PreserveMapState);
        yield return ("Vault VIP invalid saves are rejected", InvalidSaves);
        if (Environment.GetEnvironmentVariable("ALLMATTERS_VAULT_DLL") is { Length: > 0 } path && File.Exists(path))
            yield return ("Vault VIP native patches and encounter weight", NativeWorkshop);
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
        var run = RealRun();
        run.ApplyVipTreasure(true);
        var save = run.CreateSave();
        var restored = JigsawRun.Restore(save);
        Check(restored.VipTreasureApplied && restored.VipTreasureNodes.SetEquals(run.VipTreasureNodes), "VIP nodes survive save restore.");
        int node = restored.VipTreasureNodes.FirstOrDefault();
        if (node == 0)
        {
            node = restored.Nodes.First(n => n.Room == JigsawRoom.Combat && !restored.VaultZones.ContainsKey(n.Id)).Id;
            restored.ApplyVipTreasure(true);
            node = restored.VipTreasureNodes.First();
        }
        Check(restored.EffectiveRoom(node) == JigsawRoom.Treasure && restored.ResolvedRoom(node) == JigsawRoom.Treasure, "Effective and resolved rooms are treasure.");
        var projection = JigsawEntryProjection.Append(new TestMap(), 0, restored.EffectiveRoom(node));
        Check(projection.Point.PointType == MegaCrit.Sts2.Core.Map.MapPointType.Treasure, "Entry projection uses treasure map point.");
        var zero = RealRun();
        // An applied empty set is persisted explicitly, independent of candidate count.
        zero.ApplyVipTreasure(true);
        Check(JigsawRun.Restore(zero.CreateSave() with { VipTreasureNodes = [] }).VipTreasureApplied, "Applied zero conversion survives restore.");
        Check(!JigsawRun.Restore(zero.CreateSave() with { VipTreasureNodes = null }).VipTreasureApplied, "Legacy null conversion remains unapplied.");
        return Task.CompletedTask;
    }

    private static JigsawRun RealRun()
    {
        for (int seed = 1; seed <= 20; seed++)
        {
            var run = JigsawRun.CreateForAct(JigsawSettlement.Vault, seed, 15, false);
            run.SoulParty = new VaultParty();
            Check(run.ChooseEnd(1, EndChoice.Automatic).Success, "Automatic choice accepted.");
            Check(run.FinishAutomatic(run.AutomaticOperation!, JigsawAutomatic.Solve(run, 0)).Success, "Automatic vault map accepted.");
            if (run.SoulGates.Count > 0 && run.Nodes.Any(n => n.Room == JigsawRoom.Combat && !run.VaultZones.ContainsKey(n.Id)))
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
        var gates = run.SoulGates.Select(g => (g.First, g.Second, g.Used, g.Kind)).ToArray();
        var zones = run.VaultZones.OrderBy(p => p.Key).ToArray();
        run.ApplyVipTreasure(true);
        Check(run.VipTreasureNodes.Count > 0, "Real vault map must convert at least one VIP candidate.");
        Check(run.SoulGates.Select(g => (g.First, g.Second, g.Used, g.Kind)).SequenceEqual(gates), "VIP conversion must preserve toll gates.");
        Check(run.VaultZones.OrderBy(p => p.Key).SequenceEqual(zones), "VIP conversion must preserve exhibit zones.");
        return Task.CompletedTask;
    }

    private static Task InvalidSaves()
    {
        var run = RealRun();
        var combat = run.Nodes.Where(n => n.Room == JigsawRoom.Combat).Select(n => n.Id).ToArray();
        var zone = run.VaultZones.Keys.FirstOrDefault();
        var treasure = run.Nodes.FirstOrDefault(n => n.Room == JigsawRoom.Treasure)?.Id ?? -1;
        var adjacent = combat.FirstOrDefault(id => run.Edges.Any(e => e.Touches(id) && (e.First == id ? e.Second : e.First) == treasure));
        Check(zone != 0 && treasure != -1 && adjacent != 0 && combat.Length >= 4, "Generated vault map must provide VIP validation fixtures.");
        var samples = new[] { new[] { zone }, new[] { adjacent }, combat.Take(4).ToArray(), new[] { 0 }, new[] { combat[0], combat[0] } };
        foreach (var values in samples)
        {
            try
            { JigsawRun.Restore(run.CreateSave() with { VipTreasureNodes = values }); throw new Exception("Invalid VIP save was accepted."); }
            catch (ArgumentException) { }
        }
        return Task.CompletedTask;
    }

    private static Task NativeWorkshop()
    {
        var path = Environment.GetEnvironmentVariable("ALLMATTERS_VAULT_DLL");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return Task.CompletedTask;
        var assembly = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(MegaCrit.Sts2.Core.Runs.RunState).Assembly)!.LoadFromAssemblyPath(Path.GetFullPath(path));
        var act = assembly.GetType("TreasureVault.Core.Acts.TreasureVault", true)!;
        var native = typeof(JigsawRun).Assembly.GetType("AllMatters.Jigsaw.JigsawVaultZoneNative", true)!;
        native.GetMethod("Install", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, [act]);
        var effects = assembly.GetType("TreasureVault.Events.VaultMapEffects", true)!;
        foreach (var method in new[] { "RegenerateMap", "AddVipTreasure" })
        {
            var target = effects.GetMethods().First(m => m.Name == method);
            Check(Harmony.GetPatchInfo(target)?.Prefixes.Any(p => p.owner.Contains("VaultZones", StringComparison.Ordinal)) == true, $"{method} has VaultZones prefix.");
        }
        var selector = assembly.GetType("TreasureVault.Monsters.Encounters.VaultEncounterSelector", true);
        var encounterType = assembly.GetType("TreasureVault.Monsters.Encounters.VaultEncounter", true)!;
        var traitsType = assembly.GetType("TreasureVault.Monsters.Encounters.VaultEncounterTraits", true)!;
        var vipTrait = Enum.Parse(traitsType, "Vip");
        object? encounter = null;
        foreach (var type in assembly.GetTypes().Where(t => !t.IsAbstract && encounterType.IsAssignableFrom(t)))
        {
            try
            {
                var candidate = Activator.CreateInstance(type);
                var traits = candidate?.GetType().GetProperty("Traits")?.GetValue(candidate);
                if (traits is Enum flags && flags.HasFlag((Enum)vipTrait))
                { encounter = candidate; break; }
            }
            catch { }
        }
        Check(selector != null && encounter != null, "A concrete VIP encounter must be available.");
        var wingType = assembly.GetType("TreasureVault.Monsters.Encounters.VaultWing", true)!;
        var ticketType = assembly.GetType("TreasureVault.Core.VaultTicket", true)!;
        var weight = selector!.GetMethod("Weight", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)!;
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
