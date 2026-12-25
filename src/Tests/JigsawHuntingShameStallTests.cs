using System.Reflection;
using System.Runtime.Loader;
using AllMatters.Jigsaw;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

internal static class JigsawHuntingShameStallTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ALLMATTERS_SHAME_DLL")))
                yield return ("Jigsaw hunting Shame identifies ShameStall and toolbox event combat", RealModelsAndEventCombat);
        }
    }

    private static Assembly? LoadShame()
    {
        var path = Environment.GetEnvironmentVariable("ALLMATTERS_SHAME_DLL");
        return string.IsNullOrWhiteSpace(path) || !File.Exists(path)
            ? null
            : AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!.LoadFromAssemblyPath(Path.GetFullPath(path));
    }

    private static Task RealModelsAndEventCombat()
    {
        var assembly = LoadShame();
        if (assembly == null)
            return Task.CompletedTask;
        var actType = assembly.GetType(JigsawHuntingShame.ActType, true)!;
        var stallType = assembly.GetType(JigsawHuntingShame.StallType, true)!;
        var eventType = assembly.GetType(JigsawHuntingShame.EventType, true)!;
        var encounterType = assembly.GetType(JigsawHuntingShame.EventEncounterType, true)!;
        var added = new[] { actType, stallType, eventType, encounterType }.Where(type => !ModelDb.Contains(type)).ToArray();
        foreach (var type in added)
            ModelDb.Inject(type);
        try
        {
            NativeEventTests.Check(ModelDb.Contains(stallType), "TheShame ShameStall is available when the Workshop DLL is loaded.");
            var parent = ModelDb.GetById<EventModel>(ModelDb.GetId(eventType)).ToMutable();
            var run = RunState.CreateForTest([Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1)], [ModelDb.Act<Hive>()], seed: "SHAME_STALL_EVENT");
            var encounter = ModelDb.GetById<EncounterModel>(ModelDb.GetId(encounterType)).ToMutable();
            var combat = new CombatRoom(encounter, run) { ParentEventId = parent.Id, ShouldResumeParentEventAfterCombat = true };
            NativeEventTests.Check(JigsawHuntingShame.IsEventCombat(parent, combat), "The Shame toolbox event combat is recognized only with its native encounter and resume flag.");
            var nonResuming = new CombatRoom(encounter, run) { ParentEventId = parent.Id, ShouldResumeParentEventAfterCombat = false };
            NativeEventTests.Check(!JigsawHuntingShame.IsEventCombat(parent, nonResuming), "A non-resuming Shame event combat is excluded.");
            return Task.CompletedTask;
        }
        finally
        {
            foreach (var type in added)
                ModelDb.Remove(type);
        }
    }
}
