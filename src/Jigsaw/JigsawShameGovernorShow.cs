using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Runs;

namespace AllMatters.Jigsaw;

// TheShame's map show is optional. Patch it after the Workshop act identifies
// itself, and only skip it for an active Jigsaw run on a Shame act.
internal static class JigsawShameGovernorShow
{
    private const string OwnerName = "TheShame.Core.ShameGovernorMapShow";
    private static Type? installedAct;
    private static ConstructorInfo? showCtor;

    internal static void Install(Type? act)
    {
        if (act == null || act == installedAct || !JigsawShameMachines.IsShameAct(act))
            return;
        var owner = act.Assembly.GetType(OwnerName, false);
        var show = owner?.GetNestedType("Show", BindingFlags.Public | BindingFlags.NonPublic);
        var play = owner?.GetMethod("Play", BindingFlags.Public | BindingFlags.Static, [typeof(Creature)]);
        var ctor = show?.GetConstructor([typeof(Task), typeof(float)]);
        if (owner == null || show == null || play == null || ctor == null ||
            play.ReturnType != show || play.ContainsGenericParameters)
        {
            Console.Error.WriteLine($"Jigsaw retaining native {OwnerName}.Play: expected Workshop API is missing.");
            return;
        }
        var prefix = typeof(JigsawShameGovernorShow)
            .GetMethod(nameof(Play), BindingFlags.Static | BindingFlags.NonPublic)!;
        var harmony = new Harmony(ModEntry.ModId + ".ShameGovernorShow");
        try
        {
            harmony.Patch(play, prefix: new HarmonyMethod(prefix));
            showCtor = ctor;
            installedAct = act;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Jigsaw retaining native {OwnerName}.Play: {error}");
            showCtor = null;
            try
            { harmony.UnpatchAll(harmony.Id); }
            catch (Exception cleanup) { Console.Error.WriteLine($"Jigsaw Shame Governor cleanup failed: {cleanup}"); }
        }
    }

    private static JigsawRun? Map(IRunState? state) =>
        state is RunState run && installedAct != null &&
        run.Acts.ElementAtOrDefault(run.CurrentActIndex)?.GetType() == installedAct &&
        JigsawNativeSession.TryGet(run)?.Map is { IsShameAct: true } map ? map : null;

    // GovernorConverge awaits Done in singleplayer and waits Seconds in
    // multiplayer; both become immediate while charge and stage effects stay.
    // Harmony boxes value-type returns through object; a generic prefix cannot
    // survive HarmonySharedState patch-info round trips.
    private static bool Play(Creature __0, ref object __result)
    {
        if (showCtor == null || Map(__0?.CombatState?.RunState) is null)
            return true;
        __result = showCtor.Invoke(new object[] { Task.CompletedTask, 0f });
        return false;
    }
}
