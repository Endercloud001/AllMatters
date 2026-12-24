using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;

namespace AllMatters.Jigsaw;

// Resolve the optional mod from the actual act, after mod loading, on new runs and restores.
internal static class JigsawGraveyardTime
{
    private const string Graveyard = "Graveyard.Core.Acts.Graveyard";
    private static Type? installedAct;
    private static Func<IRunState, string> forMap = null!;
    private static Func<MapPointHistoryEntry, bool> rested = null!;

    private static Type? ActType(RunState native) => native.Acts.ElementAtOrDefault(native.CurrentActIndex)?.GetType();

    internal static void Install(RunState native)
    {
        if (ActType(native) is not { FullName: Graveyard } act || installedAct == act)
            return;

        var harmony = new Harmony(ModEntry.ModId + ".GraveyardTime");
        try
        {
            var clock = act.Assembly.GetType("Graveyard.Core.GraveyardTimeOfDay", throwOnError: true)!;
            MethodInfo Find(string name, Type result, params Type[] parameters)
            {
                var method = clock.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.ExactBinding, parameters);
                return method?.ReturnType == result && !method.ContainsGenericParameters
                    ? method : throw new MissingMethodException(clock.FullName, name);
            }
            var entered = Find("RoomsEntered", typeof(int), typeof(IRunState));
            var room = Find("ForRoom", typeof(string), typeof(IRunState));
            var rests = Find("RestsUpTo", typeof(int), typeof(IRunState), typeof(int));
            forMap = Find("ForMap", typeof(string), typeof(IRunState)).CreateDelegate<Func<IRunState, string>>();
            rested = Find("Rested", typeof(bool), typeof(MapPointHistoryEntry)).CreateDelegate<Func<MapPointHistoryEntry, bool>>();
            harmony.Patch(entered, prefix: new HarmonyMethod(typeof(JigsawGraveyardTime), nameof(RoomsEntered)));
            harmony.Patch(room, prefix: new HarmonyMethod(typeof(JigsawGraveyardTime), nameof(ForRoom)));
            harmony.Patch(rests, prefix: new HarmonyMethod(typeof(JigsawGraveyardTime), nameof(RestsUpTo)));
            installedAct = act;
            Presentation.JigsawGraveyardTimeSlip.Install(act, clock, forMap);
        }
        catch (Exception error)
        {
            // Prefixes stay inert until the entire set is installed, even if cleanup fails.
            Console.Error.WriteLine($"Jigsaw retaining native Graveyard time: {error}");
            try
            { harmony.UnpatchAll(harmony.Id); }
            catch (Exception cleanup) { Console.Error.WriteLine($"Jigsaw Graveyard time cleanup failed: {cleanup}"); }
        }
    }

    private static JigsawRun? Read(IRunState? run) =>
        installedAct != null && run is RunState native && ActType(native) == installedAct &&
        JigsawNativeSession.TryGet(native)?.Map is { Phase: JigsawPhase.Exploring } map ? map : null;

    private static bool RoomsEntered(IRunState? __0, ref int __result)
    {
        if (Read(__0) is not { } time)
            return true;
        __result = time.Steps;
        return false;
    }

    // Combat and lighting can ask before RoomEntered. The incoming room uses the
    // map's promised period. After confirmation Graveyard itself subtracts one.
    private static bool ForRoom(IRunState? __0, ref string __result)
    {
        if (__0 == null || Read(__0) is not { PendingEntry: not null })
            return true;
        __result = forMap(__0);
        return false;
    }

    // Graveyard normally aligns history from the end. A failed native entry can
    // leave one unconfirmed tail there, shifting the first real HEAL out of range.
    private static bool RestsUpTo(IRunState? __0, int __1, ref int __result)
    {
        if (__0 is not RunState native || Read(native) is not { PendingEntry: not null } time)
            return true;
        var history = native.MapPointHistory.ElementAtOrDefault(native.CurrentActIndex);
        __result = history is not { Count: > 0 } ? 0 : history.Skip(history[0].MapPointType == MapPointType.Ancient ? 1 : 0)
            .Take(Math.Min(time.Steps, __1)).Count(rested);
        return false;
    }
}
