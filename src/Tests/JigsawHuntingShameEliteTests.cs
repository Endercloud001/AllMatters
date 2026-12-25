using System.Reflection;
using System.Runtime.Loader;
using AllMatters.Jigsaw;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

internal static class JigsawHuntingShameEliteTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ALLMATTERS_SHAME_DLL")))
            {
                yield return ("Jigsaw hunting Shame elite formations are classified and reinforced by encounter", RealEliteFormations);
                yield return ("Jigsaw hunting Shame elite native formations contain the required members", RealFormationMembers);
            }
            yield return ("Jigsaw hunting Shame elite missing mod returns safely", MissingModReturnsSafely);
        }
    }

    private static async Task RealEliteFormations()
    {
        var path = Environment.GetEnvironmentVariable("ALLMATTERS_SHAME_DLL");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        var assembly = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!.LoadFromAssemblyPath(Path.GetFullPath(path));
        var types = new[]
        {
            "TheShame.Core.ShameAct",
            "TheShame.Monsters.ShameFuneralFrameElite",
            "TheShame.Monsters.ShameQualifiedDimensionsElite",
            "TheShame.Monsters.ShameUnsignedOverseerElite",
            "TheShame.Monsters.ShameLiftingHand",
            "TheShame.Monsters.ShameMeasuringKnight",
            "TheShame.Monsters.ShameCounterweightAttendant",
            "TheShame.Monsters.ShameUnsignedOverseer"
        }.Select(name => assembly.GetType(name, true)!).ToArray();
        var added = types.Where(type => !ModelDb.Contains(type)).ToArray();
        foreach (var type in added) ModelDb.Inject(type);
        try
        {
            foreach (var name in new[] { "TheShame.Monsters.ShameFuneralFrameElite", "TheShame.Monsters.ShameQualifiedDimensionsElite", "TheShame.Monsters.ShameUnsignedOverseerElite" })
            {
                var encounter = ModelDb.GetById<EncounterModel>(ModelDb.GetId(assembly.GetType(name, true)!)).ToMutable();
                NativeEventTests.Check(JigsawHuntingShameElites.IsEliteEncounter(encounter), $"{name} is recognized as a Shame elite encounter.");
                encounter.GenerateMonstersWithSlots(RunState.CreateForTest([], [ModelDb.Act<MegaCrit.Sts2.Core.Models.Acts.Hive>()], seed: "SHAME_ELITE_FORMATIONS"));
                NativeEventTests.Check(encounter.MonstersWithSlots.Count > 0, $"{name} has a native formation.");
            }
            await Task.CompletedTask;
        }
        finally
        {
            foreach (var type in added) ModelDb.Remove(type);
        }
    }

    private static async Task RealFormationMembers()
    {
        var path = Environment.GetEnvironmentVariable("ALLMATTERS_SHAME_DLL");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        var assembly = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!.LoadFromAssemblyPath(Path.GetFullPath(path));
        var actType = assembly.GetType("TheShame.Core.ShameAct", true)!;
        var names = new[]
        {
            "TheShame.Monsters.ShameFuneralFrameElite", "TheShame.Monsters.ShameQualifiedDimensionsElite",
            "TheShame.Monsters.ShameUnsignedOverseerElite", "TheShame.Monsters.ShameBlankCast"
        };
        var types = names.Select(name => assembly.GetType(name, true)!).ToArray();
        var added = types.Where(type => !ModelDb.Contains(type)).ToArray();
        foreach (var type in added) ModelDb.Inject(type);
        try
        {
            var run = RunState.CreateForTest([], [ModelDb.Act<MegaCrit.Sts2.Core.Models.Acts.Hive>()], seed: "SHAME_ELITE_MEMBERS");
            ((IList<ActModel>)run.Acts)[0] = ModelDb.GetById<ActModel>(ModelDb.GetId(actType)).ToMutable();
            var funeral = ModelDb.GetById<EncounterModel>(ModelDb.GetId(types[0])).ToMutable();
            funeral.GenerateMonstersWithSlots(run);
            NativeEventTests.Check(funeral.MonstersWithSlots.Count(pair => pair.Item1.GetType().FullName == "TheShame.Monsters.ShameLiftingHand") == 4,
                "Funeral frame has four lifting hands.");
            var dimensions = ModelDb.GetById<EncounterModel>(ModelDb.GetId(types[1])).ToMutable();
            dimensions.GenerateMonstersWithSlots(run);
            NativeEventTests.Check(dimensions.MonstersWithSlots.Count == 2, "Qualified dimensions has two members.");
            var overseer = ModelDb.GetById<EncounterModel>(ModelDb.GetId(types[2])).ToMutable();
            overseer.GenerateMonstersWithSlots(run);
            NativeEventTests.Check(!overseer.HasScene && overseer.MonstersWithSlots[0].Item1.GetType().FullName == "TheShame.Monsters.ShameUnsignedOverseer",
                "Unsigned overseer uses the native no-scene formation.");
            NativeEventTests.Check(JigsawHuntingShameElites.CreateBlankCast(overseer)?.GetType().FullName == "TheShame.Monsters.ShameBlankCast",
                "Blank cast resolves from TheShame at runtime.");
            await Task.CompletedTask;
        }
        finally { foreach (var type in added) ModelDb.Remove(type); }
    }

    private static Task MissingModReturnsSafely()
    {
        var encounter = ModelDb.AllEncounters.First(e => e.RoomType == MegaCrit.Sts2.Core.Rooms.RoomType.Monster).ToMutable();
        NativeEventTests.Check(JigsawHuntingShameElites.CreateBlankCast(encounter) == null,
            "A non-Shame encounter safely has no Blank Cast reinforcement.");
        return Task.CompletedTask;
    }
}

