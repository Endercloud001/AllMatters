using AllMatters.Jigsaw;
using AllMatters.Jigsaw.Presentation;
using Godot;
using MegaCrit.Sts2.Core.Models;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

internal static class JigsawShameMachineRoomTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        yield return ("Jigsaw Shame manual inspection names missing machines and rejects duplicates", MissingMachines);
        yield return ("Jigsaw Shame manual inspection rejects eight neighbors and accepts nine", NeighborThreshold);
        yield return ("Jigsaw Shame fixed witness preserves combat quota and finalizes automatically", AutomaticWitness);
        yield return ("Jigsaw Shame checkpoint round-trip enforces machine pool and finalized layout", SaveAndRestore);
        yield return ("Jigsaw Shame constraints leave ordinary and missing-mod maps alone", OrdinaryMap);
        yield return ("Jigsaw Shame presentation uses the native gear asset and distinct region tints", PresentationContracts);
        if (System.Environment.GetEnvironmentVariable("ALLMATTERS_SHAME_DLL") is { Length: > 0 } path && File.Exists(path))
            yield return ("Jigsaw Shame Workshop DLL identifies the act and the three localized regions", () => WorkshopIdentity(path));
    }

    private static Task MissingMachines()
    {
        foreach (var (kind, name) in new[]
        {
            (JigsawShameMachine.Furnace, "熔炉"), (JigsawShameMachine.Traction, "牵引"), (JigsawShameMachine.Archive, "档案")
        })
        {
            var run = ThresholdMap(2, node => node.ShameMachine == kind ? node with { ShameMachine = null } : node);
            var result = Inspect(run);
            Check(!result.Success && result.Reason == $"缺少机房：{name}。" && run.Phase == JigsawPhase.Editing, $"Missing {name} must return the layout to editing.");
            CheckManualHint(run, result);
        }

        var duplicate = ThresholdMap(2, node => node.ShameMachine is JigsawShameMachine.Traction or JigsawShameMachine.Archive
            ? node with { ShameMachine = JigsawShameMachine.Furnace } : node);
        Check(Inspect(duplicate).Reason == "缺少机房：牵引、档案。", "Three Furnace tags cannot satisfy the three machine identities.");
        return Task.CompletedTask;
    }

    private static Task NeighborThreshold()
    {
        // Four connected pieces: 16 cells minus two Bosses, three machines and three chests = eight.
        var shortMap = ThresholdMap(3);
        var result = Inspect(shortMap);
        Check(!result.Success && result.Reason == "机房邻居还差 1 个。" && shortMap.Phase == JigsawPhase.Editing,
            "Ancient, both Bosses, Treasure and machines cannot make up the ninth neighbor.");
        CheckManualHint(shortMap, result);
        var exact = ThresholdMap(2);
        Check(Inspect(exact).Success && exact.Phase == JigsawPhase.Ancient, "Replacing one chest with an ordinary room yields exactly nine neighbors.");
        return Task.CompletedTask;
    }

    private static Task AutomaticWitness()
    {
        foreach (bool doubleBoss in new[] { false, true })
        {
            for (int seed = 0; seed < 64; seed++)
            {
                var run = JigsawRun.CreateForAct(null, seed, 13, doubleBoss, isShameAct: true);
                var marked = run.Pool.SelectMany(piece => piece.Nodes.Where(node => node.ShameMachine != null)
                    .Select(node => (PieceId: piece.Id, Node: node))).ToArray();
                Check(marked.Select(entry => entry.Node.ShameMachine!.Value).Order().SequenceEqual(JigsawShameMachines.Kinds) &&
                    marked.All(entry => entry.PieceId is >= 1 and <= 5 && entry.Node.OriginalRoom == JigsawRoom.Combat && entry.Node.Room == JigsawRoom.Combat),
                    $"The machines must occupy distinct witness combat nodes at seed {seed}.");
                Check(run.Pool.Sum(piece => piece.Nodes.Count(node => node.OriginalRoom == JigsawRoom.Combat)) == 20, "The ordinary combat quota includes all three machines.");
                Check(JigsawAutomatic.Witness(run) is { } layout && JigsawAutomatic.Validate(run, layout).Success, $"The fixed witness must pass at seed {seed}.");
            }
        }

        var automatic = JigsawRun.CreateForAct(null, 74, 13, true, isShameAct: true);
        var witness = automatic.AutomaticWitness!;
        var unmarked = new JigsawRun(ChangePool(automatic.Pool, node => node with { ShameMachine = null }), automatic.Budget) { IsShameAct = true };
        Check(JigsawAutomatic.Validate(unmarked, witness).Reason == "缺少机房：熔炉、牵引、档案。", "Automatic validation enforces the same machine check as manual finalization.");
        Check(automatic.ChooseEnd(1, EndChoice.Automatic).Success, "The automatic vote authorizes the layout.");
        var solved = JigsawAutomatic.Solve(automatic, 0);
        Check(automatic.FinishAutomatic(automatic.AutomaticOperation!, solved).Success && automatic.Phase == JigsawPhase.Ancient, "The fixed fallback is accepted by automatic finalization.");
        return Task.CompletedTask;
    }

    private static Task SaveAndRestore()
    {
        var run = JigsawRun.CreateForAct(null, 74, 13, false, isShameAct: true);
        Place(run, run.AutomaticWitness!);
        Check(Inspect(run).Success, "The real pool can be finalized manually.");
        var save = run.CreateSave();
        var restored = JigsawRun.Restore(JsonSerializer.Deserialize<JigsawSave>(JsonSerializer.Serialize(save))!);
        Check(restored.IsShameAct && restored.Phase == JigsawPhase.Ancient &&
            restored.Nodes.Select(node => node.ShameMachine).SequenceEqual(run.Nodes.Select(node => node.ShameMachine)), "JSON restore keeps the finalized layout and its machine identities.");

        var invalidPools = new[]
        {
            save with { IsShameAct = false },
            save with { Pool = ChangePool(save.Pool, node => node with { ShameMachine = null }) },
            save with { Pool = ChangePool(save.Pool, node => node.ShameMachine == JigsawShameMachine.Archive ? node with { ShameMachine = JigsawShameMachine.Furnace } : node) },
            save with { Pool = ChangePool(save.Pool, node => node.ShameMachine == JigsawShameMachine.Archive ? node with { ShameMachine = (JigsawShameMachine)99 } : node) }
        };
        foreach (var invalid in invalidPools)
            RejectSave(invalid, "Invalid Shame machine rooms.");

        int rest = save.Pool[1].Nodes.Single(node => node.OriginalRoom == JigsawRoom.Rest).Id;
        RejectSave(save with
        {
            Pool = ChangePool(save.Pool, node => node.Id == rest ? node with { ShameMachine = JigsawShameMachine.Archive }
                : node.ShameMachine == JigsawShameMachine.Archive ? node with { ShameMachine = null } : node)
        }, "Invalid Shame machine rooms.");

        // A valid marked pool cannot rescue a finalized save with only the connected Boss piece placed.
        var bossPieceOnly = save with { Placements = [save.Placements.Single(p => p.PieceId == 0)], ExternalEdges = [new(0, 1)] };
        Check(JigsawRun.Restore(bossPieceOnly with { Phase = JigsawPhase.Editing, ShameRegions = null }).Phase == JigsawPhase.Editing,
            "Incomplete editing checkpoints may keep machines in the pool.");
        RejectSave(bossPieceOnly, "缺少机房：熔炉、牵引、档案。");
        return Task.CompletedTask;
    }

    private static Task OrdinaryMap()
    {
        Check(!JigsawShameMachines.IsShameAct(null) && !JigsawShameMachines.IsShameAct(typeof(ActModel)), "Missing and other acts cannot enable the machines.");
        var run = JigsawRun.Create(74);
        Place(run, new([new(0, new(3, 0), 0)], [new(0, 1)]));
        Check(Inspect(run).Success && run.Pool.SelectMany(piece => piece.Nodes).All(node => node.ShameMachine == null), "An ordinary map can finalize with only its connected Boss piece.");
        Check(!JigsawRun.Restore(run.CreateSave()).IsShameAct, "An ordinary checkpoint restores without machine metadata.");
        return Task.CompletedTask;
    }

    private static Task PresentationContracts()
    {
        Check(JigsawShameMachineVisuals.GearTexturePath == "res://TheShame/images/stage/clock/gear_0.png",
            "Machine nodes use the original Workshop gear asset when the PCK is mounted.");
        var tints = JigsawShameMachines.Kinds.Select(JigsawShameMachineVisuals.Tint).ToArray();
        Check(tints.Distinct().Count() == JigsawShameMachines.Kinds.Count,
            "The three machine nodes retain distinct Furnace, Traction and Archive colors.");
        return Task.CompletedTask;
    }

    private static Task WorkshopIdentity(string path)
    {
        var context = AssemblyLoadContext.GetLoadContext(typeof(ActModel).Assembly)!;
        var assembly = context.LoadFromAssemblyPath(Path.GetFullPath(path));
        var act = assembly.GetType("TheShame.Core.ShameAct", throwOnError: true)!;
        Check(typeof(ActModel).IsAssignableFrom(act) && JigsawShameMachines.IsShameAct(act), "The real Workshop act selects the machine rules.");
        var kindType = assembly.GetType("TheShame.Core.ShameRegionKind", throwOnError: true)!;
        var keyMethod = assembly.GetType("TheShame.Core.ShameRegionUi", throwOnError: true)!
            .GetMethod("Key", BindingFlags.Static | BindingFlags.NonPublic, [kindType])!;
        string pack = Path.ChangeExtension(Path.GetFullPath(path), ".pck");
        Check(ProjectSettings.LoadResourcePack(pack, replaceFiles: false), $"Can mount the paired Workshop localization pack: {pack}.");
        using var text = JsonDocument.Parse(Godot.FileAccess.GetFileAsString("res://TheShame/localization/zhs/modifiers.json"));
        var regions = new[]
        {
            (JigsawShameMachine.Furnace, "无名工厂", new Color(.82f, .46f, .20f)),
            (JigsawShameMachine.Traction, "伤兵院", new Color(.26f, .58f, .52f)),
            (JigsawShameMachine.Archive, "判卷井", new Color(.44f, .36f, .66f))
        };
        foreach (var (kind, title, tint) in regions)
        {
            var workshopKind = Enum.Parse(kindType, kind.ToString());
            string key = $"{keyMethod.Invoke(null, [workshopKind])}.title";
            Check(Convert.ToInt32(workshopKind) == (int)kind && key == JigsawShameMachines.TitleKey(kind) &&
                text.RootElement.GetProperty(key).GetString() == title && JigsawShameMachineVisuals.Tint(kind) == tint,
                $"Machine {kind} maps to native region {title} and its tint.");
        }
        return Task.CompletedTask;
    }

    private static JigsawRun ThresholdMap(int treasures, Func<JigsawPieceNode, JigsawPieceNode>? change = null)
    {
        var original = JigsawRun.Create(74, doubleBoss: true);
        var pool = ChangePool(original.Pool, node =>
        {
            if (node.Room is JigsawRoom.Boss or JigsawRoom.SecondBoss)
                return node;
            var machine = node.Id switch
            {
                5 => JigsawShameMachine.Furnace,
                9 => JigsawShameMachine.Traction,
                13 => JigsawShameMachine.Archive,
                _ => (JigsawShameMachine?)null
            };
            var room = node.Id >= 14 && node.Id < 14 + treasures ? JigsawRoom.Treasure : JigsawRoom.Combat;
            var marked = node with { Room = room, OriginalRoom = room, ShameMachine = machine };
            return change?.Invoke(marked) ?? marked;
        });
        var run = new JigsawRun(pool) { IsShameAct = true };
        var witness = original.AutomaticWitness!;
        Place(run, new(witness.Placements.Take(4).ToArray(), witness.Edges.Take(4).ToArray()));
        return run;
    }

    private static JigsawPiece[] ChangePool(IEnumerable<JigsawPiece> pool, Func<JigsawPieceNode, JigsawPieceNode> change) =>
        pool.Select(piece => piece with { Nodes = piece.Nodes.Select(change).ToArray() }).ToArray();

    private static void Place(JigsawRun run, JigsawLayout layout)
    {
        foreach (var placement in layout.Placements)
        {
            Check(run.Take(1, placement.PieceId).Success, "The worker can take the fixture piece.");
            for (int rotation = 0; rotation < placement.Rotation; rotation++)
                Check(run.Rotate(1).Success, "The fixture piece rotates.");
            var result = run.Drop(1, placement.Anchor);
            Check(result.Success, result.Reason);
        }
        foreach (var edge in layout.Edges)
        {
            var result = run.AddEdge(1, edge.First, edge.Second);
            Check(result.Success, result.Reason);
        }
    }

    private static JigsawResult Inspect(JigsawRun run)
    {
        Check(run.ChooseEnd(1, EndChoice.Manual).Success, "The manual vote authorizes inspection.");
        return run.Inspect();
    }

    private static void CheckManualHint(JigsawRun run, JigsawResult result)
    {
        var view = JigsawScreen.Create(run, 1, () => { }, () => Task.CompletedTask, () => Task.CompletedTask,
            _ => Task.CompletedTask, () => { }, new MemoryJigsawTutorialProfile { Sentence = 6 });
        try
        {
            view.ShowResult(result, manual: true);
            view.AdvanceTime(5);
            Check(view.DialogText.Contains(result.Reason, StringComparison.Ordinal), "The actual editor hint shows the machine failure detail.");
        }
        finally
        {
            view.Free();
        }
    }

    private static void RejectSave(JigsawSave save, string reason)
    {
        try
        {
            JigsawRun.Restore(save);
        }
        catch (ArgumentException ex) when (ex.Message.Contains(reason, StringComparison.Ordinal))
        {
            return;
        }
        throw new Exception($"Expected checkpoint rejection containing {reason}");
    }

    private static void Check(bool value, string message)
    {
        if (!value)
            throw new Exception(message);
    }
}
