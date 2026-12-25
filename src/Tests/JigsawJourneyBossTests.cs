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
        var witness = JigsawAutomatic.Witness(map) ?? throw new Exception("Journey witness was not generated.");
        foreach (var placement in witness.Placements)
            Place(map, placement);
        foreach (var edge in witness.Edges)
            Ok(map.AddEdge(1, edge.First, edge.Second));
        Ok(map.ChooseEnd(1, EndChoice.Manual));
        Ok(map.Inspect());
        Ok(map.CompleteAncient(1));
        Ok(map.Continue(1));
        return map;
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
        var map = Accepted(high: true);
        int first = map.Bosses.First.Single();
        int second = map.Bosses.Second.Single();
        Check(map.Bosses.ReturnsToMap(first) && map.Bosses.ReturnsToMap(second), "Either A10 Boss may be the first fight.");
        var save = map.CreateSave();
        Check(save.IsJourneyAct && save.JourneyHighAscension, "Journey stage flags must be persisted.");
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
        var map = Accepted();
        Check(!map.Bosses.ReturnsToMap(map.Bosses.First.Single()) && !map.Bosses.ReturnsToMap(map.Bosses.Second.Single()),
            "A0-A9 must finish after either first Boss.");
        return Task.CompletedTask;
    }

    private static Task IndependentRouteShape()
    {
        var map = Create();
        Check(map.Bosses.First.Count == 1 && map.Bosses.Second.Count == 1 && map.Bosses.First.Single() != map.Bosses.Second.Single(),
            "Journey routes must terminate at separate Boss nodes.");
        Check(!map.Bosses.HasIndependentRoutes(map.Edges), "An unconnected layout cannot borrow a Boss route.");
        return Task.CompletedTask;
    }

    private static Task WorkshopSignature()
    {
        const string path = @"E:\SteamLibrary\steamapps\workshop\content\2868840\3747607944\STS2_Things.dll";
        if (!File.Exists(path))
            return Task.CompletedTask;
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
