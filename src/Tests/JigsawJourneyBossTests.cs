using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using AllMatters.Jigsaw;
using Godot;

internal static class JigsawJourneyBossTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        yield return ("Jigsaw Journey pool keeps corridor and Sun Moon in separate pieces", Pool);
        yield return ("Jigsaw Journey automatic witness satisfies independent Boss routes", Automatic);
        yield return ("Jigsaw Journey A10 first win exposes only the other Boss", HighAscensionSequence);
        yield return ("Jigsaw Journey restore preserves the first win and second destination", Restore);
        yield return ("Jigsaw Journey A0 both Bosses are terminal first choices", LowAscensionSequence);
        yield return ("Jigsaw Journey independent routes reject a Boss-only bridge", IndependentRouteShape);
        yield return ("Jigsaw Journey workshop signature has one Rng parameter", WorkshopSignature);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    private static void Ok(JigsawResult result) => Check(result.Success, result.Reason);

    private static JigsawRun Create(bool high = false, int budget = 15) =>
        JigsawRun.CreateForAct(null, 127, budget, true, firstEncounters: ["Corridor"], secondEncounters: ["SunMoon"], journey: true, journeyHighAscension: high);

    private static void Place(JigsawRun map, JigsawPlacement placement)
    {
        Ok(map.Take(1, placement.PieceId));
        for (int i = 0; i < placement.Rotation; i++)
            Ok(map.Rotate(1));
        Ok(map.Drop(1, placement.Anchor));
    }

    private static JigsawRun Accepted(bool high = false)
    {
        var map = Create(high);
        FinishLayout(map);
        Ok(map.ChooseEnd(1, EndChoice.Manual));
        Ok(map.Inspect());
        Ok(map.CompleteAncient(1));
        Ok(map.Continue(1));
        return map;
    }

    private static JigsawRun Placed(bool high = false)
    {
        var map = Create(high);
        FinishLayout(map);
        return map;
    }

    private static void FinishLayout(JigsawRun map)
    {
        var witness = JigsawAutomatic.Witness(map) ?? throw new Exception("Journey witness was not generated.");
        foreach (var placement in witness.Placements)
            Place(map, placement);
        foreach (var edge in witness.Edges)
            Ok(map.AddEdge(1, edge.First, edge.Second));
    }

    private static int[] Route(JigsawRun map, int target)
    {
        var blocked = map.Bosses.All.Where(id => id != target).ToHashSet();
        var parent = new Dictionary<int, int> { [0] = -1 };
        var queue = new Queue<int>();
        queue.Enqueue(0);
        while (queue.TryDequeue(out int current))
            foreach (var edge in map.Edges.Where(edge => edge.Touches(current)))
            {
                int next = edge.First == current ? edge.Second : edge.First;
                if (!blocked.Contains(next) && parent.TryAdd(next, current))
                    queue.Enqueue(next);
            }
        if (!parent.ContainsKey(target))
            throw new Exception($"No independent route to Boss {target}.");
        var path = new List<int>();
        for (int node = target; node != 0; node = parent[node]) path.Add(node);
        path.Add(0);
        path.Reverse();
        return path.ToArray();
    }

    private static JigsawEnterAttempt EnterBoss(JigsawRun map, int boss, bool lastStep = false)
    {
        if (map.AvailableDestinations.Contains(boss))
        {
            Ok(map.VoteDestination(1, boss));
            Ok(map.FinalizeDestination(boss));
            var direct = map.PendingEntry ?? throw new Exception($"No pending direct Boss entry {boss}.");
            Ok(map.ConfirmEnter(direct.Id));
            return direct;
        }
        var path = Route(map, boss);
        if (lastStep)
            Ok(map.SetRemainingSteps(path.Length - 1));
        foreach (int node in path.Skip(1).Take(path.Length - 2))
        {
            var ordinary = map.BeginEnter(node) ?? throw new Exception($"Cannot enter ordinary node {node}.");
            Ok(map.ConfirmEnter(ordinary.Id));
            Ok(map.RecordRoomCompletion(1));
            Ok(map.CompleteRoom(ordinary.Id));
        }
        var attempt = map.BeginEnter(boss) ?? throw new Exception($"Cannot enter Boss {boss}.");
        Ok(map.ConfirmEnter(attempt.Id));
        return attempt;
    }

    private static Task Pool()
    {
        var map = Create();
        Check(map.Bosses.First.Count == 1 && map.Bosses.Second.Count == 1, "Journey must contain one corridor and one Sun Moon node.");
        int corridor = map.Bosses.First.Single();
        int sunMoon = map.Bosses.Second.Single();
        Check(map.Pool.Single(p => p.Nodes.Any(n => n.Id == corridor)).Id != map.Pool.Single(p => p.Nodes.Any(n => n.Id == sunMoon)).Id,
            "The two Journey bosses must occupy separate pieces.");
        Check(map.Bosses.Encounters[corridor] == "Corridor" && map.Bosses.Encounters[sunMoon] == "SunMoon",
            "Journey encounter identities must remain attached to their nodes.");
        return Task.CompletedTask;
    }

    private static Task Automatic()
    {
        var map = Accepted();
        Check(map.Bosses.HasIndependentRoutes(map.Edges), "Both Journey bosses require independent routes from Ancient.");
        Check(map.Bosses.First.Concat(map.Bosses.Second).All(id => map.Nodes.Any(node => node.Id == id)), "Both Journey bosses must be placed.");
        return Task.CompletedTask;
    }

    private static Task HighAscensionSequence()
    {
        foreach (bool sunMoonFirst in new[] { false, true })
        {
            var map = Accepted(high: true);
            int first = sunMoonFirst ? map.Bosses.Second.Single() : map.Bosses.First.Single();
            int second = sunMoonFirst ? map.Bosses.First.Single() : map.Bosses.Second.Single();
            var firstEntry = EnterBoss(map, first);
            Check(map.VotingDestinations.Count == 0, "A10 first Boss must hide destinations during combat.");
            Ok(map.RecordRoomCompletion(1));
            Ok(map.CompleteRoom(firstEntry.Id));
            Check(map.ShouldReturnToMapAfterBoss(first) && map.VotingDestinations.SequenceEqual([second]) && map.AvailableDestinations.SequenceEqual([second]), "A10 first win must expose only the other Boss.");
            Check(!map.TransitionToNextAct().Success, "A10 cannot change acts after one Boss.");
            var restored = JigsawRun.Restore(JsonSerializer.Deserialize<JigsawSave>(JsonSerializer.Serialize(map.CreateSave()))!);
            Check(restored.BossReachedOnTime == map.BossReachedOnTime && restored.AvailableDestinations.SequenceEqual([second]), "A10 restore must preserve Boss timing and next destination.");
            var secondEntry = EnterBoss(restored, second);
            Check(restored.IsEndgame, "Second Boss must be endgame before completion.");
            Ok(restored.RecordRoomCompletion(1));
            Ok(restored.CompleteRoom(secondEntry.Id));
            Check(!restored.ShouldReturnToMapAfterBoss(second) && restored.AvailableDestinations.Count == 0, "Second Boss must finish the act.");
        }
        return Task.CompletedTask;
    }

    private static Task Restore()
    {
        var map = Accepted(high: true);
        var restored = JigsawRun.Restore(JsonSerializer.Deserialize<JigsawSave>(JsonSerializer.Serialize(map.CreateSave()))!);
        Check(restored.IsJourneyAct && restored.JourneyHighAscension, "Journey flags must survive restore.");
        Check(restored.Bosses.First.Count == 1 && restored.Bosses.Second.Count == 1, "Restore must retain both boss identities.");
        return Task.CompletedTask;
    }

    private static Task LowAscensionSequence()
    {
        foreach (bool sunMoonFirst in new[] { false, true })
        {
            var map = Accepted();
            int boss = sunMoonFirst ? map.Bosses.Second.Single() : map.Bosses.First.Single();
            var entry = EnterBoss(map, boss, lastStep: sunMoonFirst);
            Ok(map.RecordRoomCompletion(1));
            Check(map.BossReachedOnTime && !map.ShouldReturnToMapAfterBoss(boss) && map.IsEndgame && map.AvailableDestinations.Count == 0,
                "A0-A9 must finish after either first Boss with on-time arrival.");
            Ok(map.CompleteRoom(entry.Id));
        }
        return Task.CompletedTask;
    }

    private static Task IndependentRouteShape()
    {
        var map = Placed();
        Check(map.Bosses.First.Count == 1 && map.Bosses.Second.Count == 1 && map.Bosses.First.Single() != map.Bosses.Second.Single(),
            "Journey routes must terminate at separate Boss nodes.");
        int first = map.Bosses.First.Single();
        var save = map.CreateSave();
        var remaining = save.ExternalEdges.Where(edge => !edge.Connects(0, 5)).ToArray();
        Check(!map.Bosses.HasIndependentRoutes([.. remaining, new JigsawEdge(first, 5)]), "A Boss bridge cannot count as an independent route.");
        var broken = save with { ExternalEdges = remaining };
        var brokenMap = JigsawRun.Restore(broken with { Phase = JigsawPhase.Inspecting });
        Check(!brokenMap.Bosses.HasIndependentRoutes(brokenMap.Edges) && brokenMap.Inspect().Failure == JigsawFailure.BossUnreachable,
            "A layout that reaches a Boss only through the other Boss must be rejected.");
        var overBudget = map.CreateSave() with { Budget = 1, AutomaticWitness = null };
        var overBudgetMap = JigsawRun.Restore(overBudget with { Phase = JigsawPhase.Inspecting });
        Check(overBudgetMap.Inspect().Failure == JigsawFailure.BossOverBudget, "Inspect must reject an over-budget Boss route.");
        try { JigsawRun.Restore(overBudget with { Phase = JigsawPhase.Ancient }); throw new Exception("Over-budget restore was accepted."); }
        catch (ArgumentException) { }
        return Task.CompletedTask;
    }

    private static Task WorkshopSignature()
    {
        const string path = @"E:\SteamLibrary\steamapps\workshop\content\2868840\3747607944\STS2_Things.dll";
        if (!File.Exists(path))
            throw new FileNotFoundException("真实 STS2_Things.dll 缺失。", path);
        var shell = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(assembly =>
            assembly.GetType("STS2_Things.Acts.ThingsJourney", false) != null) ?? Assembly.LoadFrom(path);
        var loaded = shell.GetType("STS2_Things.Acts.ThingsJourney", false);
        if (loaded != null)
        {
            var loadedMethods = loaded.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(method => method.Name == "EnsureDualBossesAssigned").ToArray();
            Check(loadedMethods.Length == 1 && loadedMethods[0].GetParameters() is [{ ParameterType: var loadedParameter }] && loadedParameter.FullName?.EndsWith(".Rng", StringComparison.Ordinal) == true,
                "ThingsJourney.EnsureDualBossesAssigned must be the single Rng overload.");
            return Task.CompletedTask;
        }
        var resource = shell.GetManifestResourceNames().SingleOrDefault(name => name.EndsWith("STS2_Things.Implementations.v115.0.dll", StringComparison.Ordinal));
        Check(resource != null, "STS2_Things.dll must embed the beta implementation assembly.");
        using var stream = shell.GetManifestResourceStream(resource!)!;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        using var implementationStream = new MemoryStream(buffer.ToArray());
        var loadContext = AssemblyLoadContext.GetLoadContext(typeof(Node).Assembly) ?? AssemblyLoadContext.Default;
        var implementation = loadContext.LoadFromStream(implementationStream);
        var type = implementation.GetType("STS2_Things.Acts.ThingsJourney", true)!;
        var methods = type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(method => method.Name == "EnsureDualBossesAssigned").ToArray();
        Check(methods.Length == 1 && methods[0].GetParameters() is [{ ParameterType: var parameter }] && parameter.FullName?.EndsWith(".Rng", StringComparison.Ordinal) == true,
            "ThingsJourney.EnsureDualBossesAssigned must be the single Rng overload.");
        return Task.CompletedTask;
    }
}
