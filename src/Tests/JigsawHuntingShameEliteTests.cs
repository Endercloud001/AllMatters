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
                yield return ("Jigsaw hunted Shame elite formations are classified and reinforced by encounter", RealEliteFormations);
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
}

