using System.Reflection;
using System.Runtime.Loader;
using HarmonyLib;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Runs;

namespace AllMatters.Jigsaw;

internal static class JigsawJourneyRailwayNative
{
    private const string Journey = "STS2_Things.Map.Journey.";
    private sealed record Bindings(Type Branch, ConstructorInfo BranchCtor, ConstructorInfo PlanCtor,
        MethodInfo Dual, MethodInfo Resolve, MethodInfo Proceed);

    private static readonly object Sync = new();
    private static Bindings? bindings;

    internal static bool EnsureInstalled()
    {
        lock (Sync)
        {
            if (bindings != null)
                return true;
            var host = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly);
            var plan = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => !a.IsCollectible || AssemblyLoadContext.GetLoadContext(a) == host)
                .Select(a => a.GetType(Journey + "JourneyRailwayPlan")).FirstOrDefault(t => t != null);
            if (plan == null)
                return false;
            var branch = plan.Assembly.GetType(Journey + "JourneyRailBranch");
            var rewards = plan.Assembly.GetType(Journey + "JourneyRewardsProceedPatch");
            if (branch == null || rewards == null)
                return false;
            var branchCtor = branch.GetConstructor([typeof(IReadOnlyList<MapCoord>), typeof(int), typeof(bool)]);
            var planCtor = plan.GetConstructor([typeof(IReadOnlyList<>).MakeGenericType(branch),
                typeof(IReadOnlySet<(MapCoord, MapCoord)>), typeof(MapCoord), typeof(MapCoord), typeof(int), typeof(int), typeof(bool)]);
            Type[] signature = [typeof(IRunState), typeof(ActMap)];
            var dual = plan.GetMethod("IsJourneyDualBossMap", signature);
            var resolve = plan.GetMethod("Resolve", signature);
            var proceed = rewards.GetMethod("Prefix", BindingFlags.NonPublic | BindingFlags.Static, null, [typeof(NRewardsScreen)], null);
            if (branchCtor == null || planCtor == null || dual == null || resolve == null || proceed == null)
                return false;

            var api = new Bindings(branch, branchCtor, planCtor, dual, resolve, proceed);
            var harmony = new Harmony("AllMatters.JourneyRailway");
            var owner = typeof(JigsawJourneyRailwayNative);
            harmony.Patch(api.Proceed, prefix: new HarmonyMethod(owner, nameof(RewardsPrefix)));
            harmony.Patch(api.Resolve, prefix: new HarmonyMethod(AccessTools.Method(owner, nameof(ResolvePrefix)).MakeGenericMethod(plan)));
            harmony.Patch(api.Dual, prefix: new HarmonyMethod(owner, nameof(DualPrefix)));
            bindings = api;
            return true;
        }
    }

    private static JigsawRun? Active(IRunState? state) =>
        state is RunState native && JigsawNativeSession.TryGet(native)?.Map is { IsJourneyAct: true } map ? map : null;

    private static bool DualPrefix(IRunState? __0, ref bool __result)
    {
        if (Active(__0) == null)
            return true;
        __result = true;
        return false;
    }

    // Skip native reconstruction and its ActMap cache. The same projection can represent a different destination.
    private static bool ResolvePrefix<T>(IRunState? __0, ActMap? __1, ref T? __result) where T : class
    {
        if (__0 is not RunState state || Active(state) is not { } map || bindings is not { } api)
            return true;
        __result = null;
        if (__1 == null || state.CurrentMapCoord is not { } coord)
            return false;
        int? node = map.PendingEntry?.NodeId ?? map.CurrentNode;
        int count = node is not int id || !map.IsJourneyStation(id) ? 0 : map.IsJourneyJunction(id) ? 2 : 1;
        var branches = Array.CreateInstance(api.Branch, count);
        for (int i = 0; i < count; i++)
            branches.SetValue(api.BranchCtor.Invoke([new[] { coord }, i == 0 ? 1 : -1, true]), i);
        __result = (T)api.PlanCtor.Invoke([branches, new HashSet<(MapCoord, MapCoord)>(),
            __1.SecondBossMapPoint?.coord ?? coord, __1.BossMapPoint.coord, 1, 0, false]);
        return false;
    }

    private static bool RewardsPrefix(ref bool __result)
    {
        if (JigsawNativeSession.Current?.Map?.IsJourneyAct != true)
            return true;
        __result = true;
        return false;
    }

    internal static bool IsJourneyDualBossMap(JigsawRun? map) => map?.IsJourneyAct == true;

    internal static bool IsRailStation(JigsawRun? map, int? pendingEntry = null) =>
        map is { IsJourneyAct: true } && (pendingEntry ?? map.PendingEntry?.NodeId ?? map.CurrentNode) is int id &&
        map.IsJourneyStation(id);

    internal static bool IsJunction(JigsawRun? map, int nodeId) => map?.IsJourneyJunction(nodeId) == true;

    internal static bool IsCurrentNodeStation(RunState state) => IsRailStation(Active(state));
}
