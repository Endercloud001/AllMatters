using AllMatters.Jigsaw.Presentation;
using AllMatters.Jigsaw;

internal static class JigsawVaultZoneTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        foreach (var test in new (string Name, Func<Task> Test)[]
        {
            ("Jigsaw Treasure Vault zones join cell outlines and map localization keys", OutlineAndKeys),
            ("Jigsaw Treasure Vault zones use connected roads and 31/32 thresholds", Thresholds),
            ("Jigsaw Treasure Vault zones reject board adjacency without roads", NoRoads),
            ("Jigsaw Treasure Vault zones downgrade by one zone at a time", Downgrade),
            ("Jigsaw Treasure Vault zones prefer bypass branches and remain deterministic", BranchesAndDeterminism),
            ("Jigsaw Treasure Vault zones hit outer rim, internal roads and Chinese fallback", HoverPriority),
            ("Jigsaw Treasure Vault zones save validation rejects malformed assignments", SaveValidation)
        })
            yield return test;
        if (Environment.GetEnvironmentVariable("ALLMATTERS_VAULT_DLL") is { Length: > 0 } path && File.Exists(path))
            yield return ("Jigsaw Treasure Vault zones native DLL Install and MapZones patch", () => NativeInstall(path));
    }
    private static (JigsawNode[] Nodes, JigsawEdge[] Edges) Map(int count, bool roads)
    {
        var nodes = Enumerable.Range(0, count + 1).Select(id => new JigsawNode(id, 1, id == 0 ? JigsawRoom.Ancient : JigsawRoom.Combat, new(id, 0))).ToArray();
        var edges = roads ? Enumerable.Range(1, count).Select(id => new JigsawEdge(id - 1, id)).ToArray() : [];
        return (nodes, edges);
    }

    private static Task OutlineAndKeys()
    {
        var cells = JigsawVaultZoneVisuals.Cells(new() { [1] = new(0, 0), [2] = new(2, 0) }, [new(1, 2)]);
        var outline = JigsawVaultZoneVisuals.Outline(cells).ToHashSet();
        Check(cells.Count == 3 && outline.Count == 8, "Two nodes and their road form one three-cell rectangle.");
        for (int x = 0; x <= 2; x++)
            foreach (int y in new[] { -1, 1 })
                Check(outline.Contains((new(x, 0), new(0, y))), "Both long sides must be continuous.");
        Check(outline.Contains((new(0, 0), new(-1, 0))) && outline.Contains((new(2, 0), new(1, 0))),
            "Both end caps remain and neither shared edge is drawn.");
        Check(Enum.GetValues<JigsawVaultZoneType>().Select(JigsawVaultZoneVisuals.Key).SequenceEqual(
            new[] { "GILDED_GALLERY", "FLOODED_HOLD", "COLD_STORE", "DARK_ARCHIVE", "ALARM_CORRIDOR" }),
            "Zone names must match TreasureVault localization keys.");
        return Task.CompletedTask;
    }

    private static Task Thresholds()
    {
        var thirtyOne = Map(31, true);
        var zones31 = JigsawVaultZones.Generate(thirtyOne.Nodes, thirtyOne.Edges, 17);
        Check(zones31.Values.Distinct().Count() == 2 && JigsawVaultZones.Validate(thirtyOne.Nodes, thirtyOne.Edges, zones31), "31-node map creates two connected zones.");
        var thirtyTwo = Map(32, true);
        var zones32 = JigsawVaultZones.Generate(thirtyTwo.Nodes, thirtyTwo.Edges, 17);
        Check(zones32.Values.Distinct().Count() == 3 && JigsawVaultZones.Validate(thirtyTwo.Nodes, thirtyTwo.Edges, zones32), "32-node map creates three connected zones.");
        return Task.CompletedTask;
    }

    private static Task NoRoads()
    {
        var map = Map(32, false);
        Check(JigsawVaultZones.Generate(map.Nodes, map.Edges, 1).Count == 0, "Adjacent cells without edges create no zones.");
        return Task.CompletedTask;
    }


    private static Task Downgrade()
    {
        var nodes = Map(32, false).Nodes;
        var edges = Enumerable.Range(1, 6).Select(id => new JigsawEdge(id - 1, id)).ToArray();
        var two = JigsawVaultZones.Generate(nodes, edges, 3);
        Check(two.Values.Distinct().Count() == 2, "A 32-node map with room for two zones downgrades to two.");
        var oneEdges = Enumerable.Range(1, 3).Select(id => new JigsawEdge(id - 1, id)).ToArray();
        var one = JigsawVaultZones.Generate(nodes, oneEdges, 3);
        Check(one.Values.Distinct().Count() == 1, "A map with room for one zone downgrades to one.");
        Check(JigsawVaultZones.Generate(Map(2, true).Nodes, Map(2, true).Edges, 3).Count == 0, "A tiny map permits zero zones.");
        return Task.CompletedTask;
    }

    private static Task BranchesAndDeterminism()
    {
        var nodes = Enumerable.Range(0, 16).Select(id => new JigsawNode(id, 1, id == 0 ? JigsawRoom.Ancient : JigsawRoom.Combat, new(id, 0))).Append(new JigsawNode(99, 1, JigsawRoom.Boss, new(99, 0))).ToArray();
        var edges = new List<JigsawEdge>();
        edges.AddRange(new[] { new JigsawEdge(0, 1), new JigsawEdge(1, 2), new JigsawEdge(2, 3), new JigsawEdge(3, 4), new JigsawEdge(4, 5), new JigsawEdge(5, 99) });
        edges.AddRange(new[] { new JigsawEdge(2, 10), new JigsawEdge(10, 11), new JigsawEdge(11, 12), new JigsawEdge(3, 13), new JigsawEdge(13, 14), new JigsawEdge(14, 15) });
        var first = JigsawVaultZones.Generate(nodes, edges, 55);
        var second = JigsawVaultZones.Generate(nodes, edges, 55);
        Check(first.SequenceEqual(second), "The same seed produces the same assignment.");
        Check(first.Keys.Any(id => id is 10 or 11) && first.Keys.Any(id => id is 12 or 13) && !first.Keys.Any(id => id is >= 1 and <= 5), "Two bypass branches are selected before the main route.");
        var types = Enumerable.Range(0, 20).SelectMany(seed => JigsawVaultZones.Generate(Map(32, true).Nodes, Map(32, true).Edges, (ulong)seed).Values).Distinct().Count();
        Check(types == 5, "Seed variation eventually selects all five exhibit types.");
        return Task.CompletedTask;
    }

    private static Task NativeInstall(string path)
    {
        var assembly = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(MegaCrit.Sts2.Core.Runs.RunState).Assembly)!.LoadFromAssemblyPath(Path.GetFullPath(path));
        var act = assembly.GetType("TreasureVault.Core.Acts.TreasureVault", true)!;
        var native = typeof(JigsawRun).Assembly.GetType("AllMatters.Jigsaw.JigsawVaultZoneNative", true)!;
        var install = native.GetMethod("Install", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        install.Invoke(null, [act]);
        var mapZones = assembly.GetType("TreasureVault.Events.MapZones", true)!;
        var current = mapZones.GetMethod("Current", [typeof(MegaCrit.Sts2.Core.Runs.IRunState)])!;
        var patchInfo = HarmonyLib.Harmony.GetPatchInfo(current);
        Check(patchInfo?.Prefixes.Any(prefix => prefix.owner.Contains("VaultZones", StringComparison.Ordinal)) == true, "MapZones.Current has the AllMatters VaultZones prefix.");
        return Task.CompletedTask;
    }
    private static Task HoverPriority()
    {
        var visuals = typeof(JigsawRun).Assembly.GetType("AllMatters.Jigsaw.Presentation.JigsawVaultZoneVisuals", true)!;
        var run = JigsawRun.Create(74);
        Check(run.ChooseEnd(1, EndChoice.Automatic).Success, "Automatic choice accepted.");
        Check(run.FinishAutomatic(run.AutomaticOperation!, JigsawAutomatic.Solve(run, 0)).Success, "Automatic map accepted.");
        var zones = new Dictionary<int, JigsawVaultZoneType>();
        var nodes = run.Nodes.Where(n => n.Room is JigsawRoom.Combat or JigsawRoom.Elite).Take(3).ToArray();
        foreach (var node in nodes)
            zones[node.Id] = JigsawVaultZoneType.FloodedHold;
        typeof(JigsawRun).GetField("vaultZones", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(run, zones);
        var hit = visuals.GetMethod("Hit", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var point = (Func<GridPoint, Godot.Vector2>)(p => new Godot.Vector2(p.X, -p.Y));
        var edge = run.Edges.First(e => zones.ContainsKey(e.First) && zones.ContainsKey(e.Second));
        var a = run.Nodes.Single(n => n.Id == edge.First).Center;
        var b = run.Nodes.Single(n => n.Id == edge.Second).Center;
        var middle = new Godot.Vector2((a.X + b.X) / 2f, -(a.Y + b.Y) / 2f);
        Check((JigsawVaultZoneType?)hit.Invoke(null, [run, point(run.Nodes.Single(n => n.Id == nodes[0].Id).Center) + new Godot.Vector2(.75f, 0), point, 1f]) == JigsawVaultZoneType.FloodedHold, "Zone outer ring hits the zone.");
        Check((JigsawVaultZoneType?)hit.Invoke(null, [run, middle, point, 1f]) == JigsawVaultZoneType.FloodedHold, "Zone road midpoint hits the zone.");
        Check(hit.Invoke(null, [run, new Godot.Vector2(100, 100), point, 1f]) == null, "Non-zone location misses.");
        var describe = visuals.GetMethod("Description", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        foreach (var type in Enum.GetValues<JigsawVaultZoneType>())
            Check(describe.Invoke(null, [type]) is string text && !string.IsNullOrWhiteSpace(text), $"Chinese fallback for {type} is non-empty.");
        return Task.CompletedTask;
    }
    private static Task SaveValidation()
    {
        var run = JigsawRun.Create(74);
        Check(run.ChooseEnd(1, EndChoice.Automatic).Success, "Automatic choice accepted.");
        Check(run.FinishAutomatic(run.AutomaticOperation!, JigsawAutomatic.Solve(run, 0)).Success, "Automatic map accepted.");
        var zones = JigsawVaultZones.Generate(run.Nodes, run.Edges, 7).ToDictionary(pair => pair.Key, pair => pair.Value);
        Check(zones.Count >= 3, "Generated map supplies a legal zone assignment.");
        var save = run.CreateSave() with { VaultZones = zones };
        var restored = JigsawRun.Restore(save);
        Check(restored.VaultZones.OrderBy(pair => pair.Key).SequenceEqual(zones.OrderBy(pair => pair.Key)), "Legal VaultZones survive restore.");
        var legacy = save with { VaultZones = null };
        Check(JigsawRun.Restore(legacy).VaultZones.Count == 0, "Legacy save without zones restores without zones.");
        var invalid = save with { VaultZones = new Dictionary<int, JigsawVaultZoneType> { [0] = JigsawVaultZoneType.GildedGallery } };
        try
        {
            JigsawRun.Restore(invalid);
            throw new Exception("Invalid VaultZones should be rejected.");
        }
        catch (ArgumentException) { }
        return Task.CompletedTask;
    }
    private static void Check(bool value, string message)
    {
        if (!value)
            throw new Exception(message);
    }
}
