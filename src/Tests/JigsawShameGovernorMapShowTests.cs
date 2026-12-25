using System.Reflection;
using System.Runtime.Loader;
using AllMatters.Jigsaw;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

internal static class JigsawShameGovernorMapShowTests
{
    private static bool originalRan;

    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        yield return ("Jigsaw Shame governor patch ignores missing and unrelated acts without throwing", AbsentMod);
        if (Environment.GetEnvironmentVariable("ALLMATTERS_SHAME_DLL") is { Length: > 0 } path && File.Exists(path))
            yield return ("Jigsaw Shame governor real DLL play completes with zero seconds only in Jigsaw Shame",
                () => Workshop(path));
    }

    private static Task AbsentMod()
    {
        JigsawShameGovernorShow.Install(null);
        JigsawShameGovernorShow.Install(typeof(ActModel));
        JigsawShameGovernorShow.Install(typeof(Overgrowth));
        Check(!JigsawShameMachines.IsShameAct(typeof(Overgrowth)) && !JigsawShameMachines.IsShameAct(null),
            "A missing or unrelated act cannot install the Shame governor patch.");
        return Task.CompletedTask;
    }

    private static Task Workshop(string path)
    {
        var assembly = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!.LoadFromAssemblyPath(Path.GetFullPath(path));
        Type Core(string name) => assembly.GetType("TheShame.Core.Shame" + name, true)!;
        var state = Core("RegionState");
        var encounters = new[] { "Workshop", "Hospital", "Archive" }
            .Select(name => assembly.GetType($"TheShame.Monsters.Shame{name}MachineRoom", true)!)
            .Concat(new[] { "MasterGovernor", "CurtainCaller", "LastPageWhale", "ShiftSupervisor", "Ringmaster" }
                .Select(name => assembly.GetType($"TheShame.Monsters.Shame{name}Boss", true)!))
            .ToArray();
        var injected = encounters.Append(Core("Act")).Append(state).Where(type => !ModelDb.Contains(type)).ToArray();
        var harmony = new Harmony("AllMatters.Tests.ShameGovernorShow");
        try
        {
            foreach (var type in injected)
                ModelDb.Inject(type);
            var modifier = ModelDb.GetById<ModifierModel>(ModelDb.GetId(state)).ToMutable();
            var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
            var native = RunState.CreateForTest([player], [ModelDb.Act<Overgrowth>()], [modifier], seed: "SHAME_GOVERNOR");
            var manager = RunManager.Instance;
            manager.SetUpTest(native, new NetSingleplayerGameService());
            var acts = (IList<ActModel>)native.Acts;
            var vanilla = acts[0];
            try
            {
                var shameAct = ModelDb.GetById<ActModel>(ModelDb.GetId(Core("Act"))).ToMutable();
                acts[0] = shameAct;
                native.Act.SetBossEncounter(ModelDb.GetById<EncounterModel>(
                    ModelDb.GetId(assembly.GetType("TheShame.Monsters.ShameMasterGovernorBoss", true)!)));
                var owner = assembly.GetType("TheShame.Core.ShameGovernorMapShow", true)!;
                var play = owner.GetMethod("Play", BindingFlags.Public | BindingFlags.Static, [typeof(Creature)])!;
                var showType = play.ReturnType;
                var running = owner.GetProperty("Running", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                    ?? throw new MissingMemberException(owner.FullName, "Running");
                harmony.Patch(play, postfix: new HarmonyMethod(typeof(JigsawShameGovernorMapShowTests), nameof(Observe)));

                var boss = Boss(native);
                originalRan = false;
                var control = Measure(play.Invoke(null, [boss])!);
                Check(originalRan && control.Type == showType && !(bool)running.GetValue(null)!,
                    "A Shame act outside Jigsaw must use the original map show.");

                var map = JigsawRun.CreateForAct(null, 74, 24, false, isShameAct: true);
                Check(map.ChooseEnd(1, EndChoice.Automatic).Success, "Authorize automatic generation.");
                Check(map.FinishAutomatic(map.AutomaticOperation!, JigsawAutomatic.Solve(map, 0)).Success,
                    "Finalize the real Shame map.");
                Check(map.CompleteAncient(1).Success && map.Continue(1).Success, "Finish the Ancient and start exploring.");
                JigsawCheckpoint.Capture(native, map);
                JigsawNativeSession.Restore(native);
                Check(JigsawNativeSession.TryGet(native)?.Map is { IsShameAct: true },
                    "The active Shame map must be a Jigsaw session.");

                originalRan = false;
                var skipped = Measure(play.Invoke(null, [boss])!);
                Check(!originalRan && skipped.Type == showType && skipped.Done.IsCompleted &&
                    ReferenceEquals(skipped.Done, Task.CompletedTask) && skipped.Seconds == 0f,
                    "Jigsaw Shame must skip the map show and return a completed task with zero wait seconds.");
                Check(!(bool)running.GetValue(null)! && NMapScreen.Instance == null,
                    "Skipped play must not start the map runner or open the map screen.");

                acts[0] = vanilla;
                originalRan = false;
                _ = Measure(play.Invoke(null, [boss])!);
                Check(originalRan, "A Jigsaw session on a non-Shame act must keep the original map show.");
                acts[0] = shameAct;

                JigsawNativeSession.TryGet(native)?.Close();
                originalRan = false;
                _ = Measure(play.Invoke(null, [boss])!);
                Check(originalRan, "The installed patch must leave Shame outside an active Jigsaw session on the original path.");
            }
            finally
            {
                acts[0] = vanilla;
                manager.CleanUp(false);
            }
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            foreach (var type in injected)
                ModelDb.Remove(type);
        }
        return Task.CompletedTask;
    }

    private static Creature Boss(RunState run)
    {
        var combat = new CombatState(runState: run) { RoundNumber = 1 };
        foreach (var player in run.Players)
        {
            combat.AddPlayer(player);
            player.ResetCombatState();
        }
        var boss = combat.CreateCreature(ModelDb.Monster<LivingFog>().ToMutable(), CombatSide.Enemy, null);
        combat.AddCreature(boss);
        return boss;
    }

    private static (Type Type, Task Done, float Seconds) Measure(object show)
    {
        var type = show.GetType();
        return (type,
            (Task)type.GetProperty("Done")!.GetValue(show)!,
            (float)type.GetProperty("Seconds")!.GetValue(show)!);
    }

    private static void Observe(bool __runOriginal) => originalRan = __runOriginal;

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }
}
