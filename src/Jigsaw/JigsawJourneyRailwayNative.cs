namespace AllMatters.Jigsaw;

using System.Collections;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Runs;

/// <summary>Small native-facing proxy shared by Journey patches and presentation.</summary>
internal static class JigsawJourneyRailwayNative
{
    private static bool installed;
    internal static void Install(Harmony harmony)
    {
        if (installed)
            return;
        var plan = AccessTools.TypeByName("STS2_Things.Map.Journey.JourneyRailwayPlan");
        if (plan == null)
            return;
        var dual = AccessTools.Method(plan, "IsJourneyDualBossMap", [typeof(MegaCrit.Sts2.Core.Runs.IRunState), typeof(ActMap)]);
        if (dual != null)
            harmony.Patch(dual, prefix: new HarmonyMethod(typeof(JigsawJourneyRailwayNative), nameof(DualPrefix)));
        var resolve = AccessTools.Method(plan, "Resolve", [typeof(MegaCrit.Sts2.Core.Runs.IRunState), typeof(ActMap)]);
        if (resolve != null)
            harmony.Patch(resolve, postfix: new HarmonyMethod(typeof(JigsawJourneyRailwayNative), nameof(ResolvePostfix)));
        var rewards = AccessTools.TypeByName("STS2_Things.Map.Journey.JourneyRewardsProceedPatch");
        var proceed = rewards == null ? null : AccessTools.Method(rewards, "Prefix");
        if (proceed != null)
            harmony.Patch(proceed, prefix: new HarmonyMethod(typeof(JigsawJourneyRailwayNative), nameof(RewardsPrefix)));
        installed = true;
    }

    private static bool DualPrefix(object? __0, object? __1, ref bool __result)
    {
        if (__0 is RunState state && TryMap(state, out var map) && IsJourneyDualBossMap(state) && ReferenceEquals(__1, map))
        { __result = true; return false; }
        return true;
    }

    private static void ResolvePostfix(object? __0, object? __1, ref object? __result)
    {
        if (__0 is not RunState state || !TryMap(state, out var map) || !IsJourneyDualBossMap(state) || !ReferenceEquals(__1, map))
            return;
        var session = JigsawNativeSession.TryGet(state);
        if (session?.Map is not { IsJourneyAct: true } logical)
            return;
        var coord = state.CurrentMapCoord;
        if (!coord.HasValue)
            return;
        int? node = logical.PendingEntry?.NodeId ?? logical.CurrentNode;
        bool station = node is int id && logical.IsJourneyStation(id);
        __result = CreateProxyPlan(coord.Value, map, station);
    }

    private static bool RewardsPrefix(ref bool __result)
    {
        if (JigsawNativeSession.Current?.Map?.IsJourneyAct == true)
        { __result = true; return false; }
        return true;
    }

    private static bool TryMap(RunState state, out ActMap map) { map = state.Map!; return map != null; }
    private static bool IsJourneyDualBossMap(RunState state) => JigsawNativeSession.TryGet(state)?.Map?.IsJourneyAct == true;

    private static object? CreateProxyPlan(MapCoord current, ActMap map, bool station)
    {
        var type = AccessTools.TypeByName("STS2_Things.Map.Journey.JourneyRailwayPlan");
        if (type == null)
            return null;
        try
        {
            var setType = typeof(HashSet<>).MakeGenericType(typeof(ValueTuple<MapCoord, MapCoord>));
            var set = Activator.CreateInstance(setType)!;
            var branchType = AccessTools.TypeByName("STS2_Things.Map.Journey.JourneyRailBranch");
            if (branchType == null)
                return null;
            var branchCtor = branchType.GetConstructor([typeof(IReadOnlyList<MapCoord>), typeof(int), typeof(bool)]);
            if (branchCtor == null)
                return null;
            var branch = branchCtor.Invoke([new[] { current }, 1, true]);
            var branches = station ? Array.CreateInstance(branchType, 1) : Array.CreateInstance(branchType, 0);
            if (station)
                branches.SetValue(branch, 0);
            var ctor = type.GetConstructors().FirstOrDefault(c =>
                c.GetParameters().Length == 7 &&
                c.GetParameters()[0].ParameterType.IsAssignableFrom(branches.GetType()) &&
                c.GetParameters()[1].ParameterType.IsAssignableFrom(setType));
            if (ctor == null)
                return null;
            var railBoss = map.SecondBossMapPoint?.coord ?? current;
            var corridor = map.BossMapPoint?.coord ?? current;
            return ctor.Invoke([branches, set, railBoss, corridor, 1, 0, false]);
        }
        catch { return null; }
    }

    internal static bool IsJourneyDualBossMap(JigsawRun? map) => map?.IsJourneyAct == true;

    internal static bool IsRailStation(JigsawRun? map, int? pendingEntry = null)
    {
        if (map is null || !map.IsJourneyAct)
            return false;
        int? node = pendingEntry ?? map.PendingEntry?.NodeId ?? map.CurrentNode;
        return node is int id && map.IsJourneyStation(id);
    }

    internal static bool IsJunction(JigsawRun? map, int nodeId) => map?.IsJourneyJunction(nodeId) == true;

    internal static bool IsCurrentNodeStation(RunState state) =>
        JigsawNativeSession.TryGet(state)?.Map is { } map &&
        (map.PendingEntry?.NodeId ?? map.CurrentNode) is int node && map.IsJourneyStation(node);
}
