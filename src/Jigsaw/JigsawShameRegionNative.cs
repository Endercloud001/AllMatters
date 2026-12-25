using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Runs;

namespace AllMatters.Jigsaw;

internal static class JigsawShameRegionNative
{
    private static Type? installedAct;
    private static MethodInfo? tips;
    private static Type? nativeKind;

    internal static void Install(Type act)
    {
        if (installedAct == act || !JigsawShameMachines.IsShameAct(act))
            return;
        var regions = act.Assembly.GetType("TheShame.Core.ShameRegions", true)!;
        var kind = act.Assembly.GetType("TheShame.Core.ShameRegionKind", true)!;
        var harmony = new Harmony(ModEntry.ModId + ".ShameRegions");
        try
        {
            // NextNormal, UsesCoreBackground and ShameMachineBagPatch all ask these
            // queries while the projected Monster entry is still pending.
            Patch(nameof(ActiveRegion));
            Patch(nameof(IsMachineRoom));
            Patch(nameof(Present));
            tips = act.Assembly.GetType("TheShame.Core.ShameRegionUi")?.GetMethod("Tips",
                BindingFlags.Static | BindingFlags.NonPublic, [typeof(IRunState), kind]);
            nativeKind = kind;
            installedAct = act;
        }
        catch
        {
            harmony.UnpatchAll(harmony.Id);
            throw;
        }

        void Patch(string name)
        {
            var target = regions.GetMethod(name, [typeof(IRunState)]) ?? throw new MissingMethodException(regions.FullName, name);
            var prefix = typeof(JigsawShameRegionNative).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!;
            // Harmony needs the exact by-ref enum (or IEnumerable<enum>) from the optional DLL.
            harmony.Patch(target, prefix: new HarmonyMethod(prefix.IsGenericMethod ? prefix.MakeGenericMethod(kind) : prefix));
        }
    }

    private static JigsawRun? Map(IRunState state) =>
        state is RunState run && JigsawNativeSession.TryGet(run)?.Map is { IsShameAct: true } map &&
        run.Acts.ElementAtOrDefault(run.CurrentActIndex)?.GetType() == installedAct ? map : null;

    private static bool ActiveRegion<T>(IRunState __0, ref T __result) where T : struct, Enum
    {
        if (Map(__0) is not { } map)
            return true;
        int node = map.PendingEntry?.NodeId ?? map.CurrentNode ?? 0;
        __result = (T)Enum.ToObject(typeof(T), (int)map.ShameRegions.GetValueOrDefault(node));
        return false;
    }

    private static bool IsMachineRoom(IRunState __0, ref bool __result)
    {
        if (Map(__0) is not { } map)
            return true;
        int? node = map.PendingEntry?.NodeId ?? map.CurrentNode;
        __result = node.HasValue && map.ShameRegions.ContainsKey(node.Value) &&
            map.Nodes.Any(n => n.Id == node && n.ShameMachine.HasValue);
        return false;
    }

    private static bool Present<T>(IRunState __0, ref IEnumerable<T> __result) where T : struct, Enum
    {
        if (Map(__0) is not { } map)
            return true;
        __result = map.ShameRegions.Values.Distinct().Order().Select(kind => (T)Enum.ToObject(typeof(T), (int)kind));
        return false;
    }

    internal static List<IHoverTip>? Tips(JigsawRun map, JigsawShameMachine kind)
    {
        if (tips == null || nativeKind == null || JigsawNativeSession.Current is not { } session ||
            session.Map != map || Map(session.Native) != map)
            return null;
        try
        {
            return tips.Invoke(null, [session.Native, Enum.ToObject(nativeKind, (int)kind)]) as List<IHoverTip>;
        }
        catch (TargetInvocationException)
        {
            return null;
        }
    }
}
