using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using HarmonyLib;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace AllMatters.Jigsaw;

internal static class JigsawJourneyRailwayNative
{
    private const string Journey = "STS2_Things.Map.Journey.";
    private sealed record Bindings(Type Branch, ConstructorInfo BranchCtor, ConstructorInfo PlanCtor,
        MethodInfo Dual, MethodInfo Resolve, MethodInfo Proceed);

    private static readonly object Sync = new();
    // Bindings belong to the collectible assembly that owns the journey plan. Weak keys let an old
    // Things implementation unload instead of keeping its patches alive for a later assembly.
    private static readonly ConditionalWeakTable<Assembly, Bindings> bindings = new();

    internal static bool EnsureInstalled()
    {
        if (!JigsawCompatibility.MapModsEnabled)
            return false;
        var host = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly);
        return TryInstall(AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsCollectible || AssemblyLoadContext.GetLoadContext(a) == host));
    }

    internal static bool TryInstall(IEnumerable<Assembly> assemblies)
    {
        if (!JigsawCompatibility.MapModsEnabled)
            return false;
        var plans = assemblies.Select(a => a.GetType(Journey + "JourneyRailwayPlan")).OfType<Type>().ToArray();
        if (plans.Length == 0)
            return false;
        lock (Sync)
        {
            bool installed = false;
            foreach (var plan in plans)
            {
                if (bindings.TryGetValue(plan.Assembly, out _))
                {
                    installed = true;
                    continue;
                }
                if (Install(plan) is { } api)
                {
                    bindings.Add(plan.Assembly, api);
                    installed = true;
                }
            }
            return installed;
        }
    }

    private static Bindings? Install(Type plan)
    {
        var branch = plan.Assembly.GetType(Journey + "JourneyRailBranch");
        var rewards = plan.Assembly.GetType(Journey + "JourneyRewardsProceedPatch");
        if (branch == null || rewards == null)
            return null;
        var branchCtor = branch.GetConstructor([typeof(IReadOnlyList<MapCoord>), typeof(int), typeof(bool)]);
        var planCtor = plan.GetConstructor([typeof(IReadOnlyList<>).MakeGenericType(branch),
            typeof(IReadOnlySet<(MapCoord, MapCoord)>), typeof(MapCoord), typeof(MapCoord), typeof(int), typeof(int), typeof(bool)]);
        Type[] signature = [typeof(IRunState), typeof(ActMap)];
        var dual = plan.GetMethod("IsJourneyDualBossMap", signature);
        var resolve = plan.GetMethod("Resolve", signature);
        var proceed = rewards.GetMethod("Prefix", BindingFlags.NonPublic | BindingFlags.Static, null, [typeof(NRewardsScreen)], null);
        if (branchCtor == null || planCtor == null || dual == null || resolve == null || proceed == null)
            return null;

        var api = new Bindings(branch, branchCtor, planCtor, dual, resolve, proceed);
        var harmony = new Harmony($"AllMatters.JourneyRailway.{plan.Assembly.ManifestModule.ModuleVersionId:N}.{Guid.NewGuid():N}");
        var owner = typeof(JigsawJourneyRailwayNative);
        try
        {
            harmony.Patch(api.Proceed, prefix: new HarmonyMethod(owner, nameof(RewardsPrefix)));
            harmony.Patch(api.Resolve, prefix: new HarmonyMethod(AccessTools.Method(owner, nameof(ResolvePrefix)).MakeGenericMethod(plan)));
            harmony.Patch(api.Dual, prefix: new HarmonyMethod(owner, nameof(DualPrefix)));
            var forcedElite = plan.Assembly.GetType(Journey + "JourneyEncounterRouter")?
                .GetMethod("HasPendingForcedEliteChoice", BindingFlags.NonPublic | BindingFlags.Static,
                    null, [typeof(RunState), typeof(MapCoord)], null);
            if (forcedElite?.ReturnType == typeof(bool))
                harmony.Patch(forcedElite, prefix: new HarmonyMethod(owner, nameof(ForcedEliteHistoryPrefix)));
            var route = plan.Assembly.GetType("STS2_Things.Audio.JourneyActMusicController")?
                .GetMethod("ResolveRoute", BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.ExactBinding,
                    null, [typeof(IRunState), typeof(AbstractRoom)], null);
            if (route?.ReturnType is { IsEnum: true, Name: "RouteKind" } kind &&
                Enum.IsDefined(kind, "Train") && Enum.IsDefined(kind, "Corridor"))
                harmony.Patch(route, prefix: new HarmonyMethod(AccessTools.Method(owner, nameof(RoutePrefix)).MakeGenericMethod(kind)));
            if (AssemblyLoadContext.GetLoadContext(plan.Assembly) is { IsCollectible: true } context)
            {
                var assembly = plan.Assembly;
                context.Unloading += _ =>
                {
                    // Harmony keeps patch metadata keyed by the patched methods; release it so the
                    // collectible context and its assembly can be collected.
                    try
                    { harmony.UnpatchAll(harmony.Id); }
                    catch (Exception) { }
                    lock (Sync)
                        bindings.Remove(assembly);
                };
            }
            return api;
        }
        catch
        {
            harmony.UnpatchAll(harmony.Id);
            throw;
        }
    }

    // Things checks the previous room's content IDs before Resolve, then treats RailBossCoord
    // as a station even on projections without a second boss point. Neither identifies a puzzle node.
    private static bool RoutePrefix<T>(IRunState __0, ref T __result) where T : struct, Enum
    {
        if (Active(__0) is not { } map || (map.PendingEntry?.NodeId ?? map.CurrentNode) is not int id)
            return true;
        __result = Enum.Parse<T>(map.IsJourneyStation(id) || map.Bosses.Second.Contains(id) ? "Train" : "Corridor");
        return false;
    }

    private static JigsawRun? Active(IRunState? state) =>
        state is RunState native && JigsawNativeSession.TryGet(native)?.Map is { IsJourneyAct: true } map ? map : null;

    // Things skips the history entry for the destination. Before CreateRoom appends
    // it, the projection's row still indexes the previous choice or elite. Only
    // adjust the lookup argument so the router reads all completed history.
    private static void ForcedEliteHistoryPrefix(RunState __0, ref MapCoord __1)
    {
        if (__0.CurrentMapCoord == __1 && JigsawNativeSession.TryGet(__0) is
            { HasNativeEntryCoordinate: true, Map: { IsJourneyAct: true, PendingEntry: not null } })
            __1 = new MapCoord(__1.col, __1.row + 1);
    }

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
        if (__0 is not RunState state || Active(state) is not { } map ||
            !bindings.TryGetValue(typeof(T).Assembly, out var api))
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
