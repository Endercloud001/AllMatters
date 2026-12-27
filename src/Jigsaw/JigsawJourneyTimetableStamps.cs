using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using AllMatters.Events;
using HarmonyLib;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace AllMatters.Jigsaw;

// STS2_Things checks upcoming elites and stamps with native ActMap children and reads
// JourneyRailwayPlan directly for timetable/quest stamps. In a Jigsaw Journey
// act the authoritative topology lives in JigsawRun, so these dynamic patches
// replace only the optional mod's seams while leaving its native path intact.
internal static class JigsawJourneyTimetableStamps
{
    private const string EventTypeName = "STS2_Things.Events.ThingsStampBookEvent";
    private const string QuestTypeName = "STS2_Things.Cards.ThingsStampBookQuest";
    private const string TimetableTypeName = "STS2_Things.Relics.ThingsStarRailTimetable";
    private const string BossHelperTypeName = "STS2_Things.Map.Journey.JourneyTopBarBossIconHelpers";
    private const string PlanTypeName = "STS2_Things.Map.Journey.JourneyRailwayPlan";
    private const string StampCategoriesMethodName = "CanReachAllStampCategories";
    private const string RestAndShopMethodName = "CanReachRestAndShop";
    private const string RoomEnteredMethodName = nameof(AbstractModel.AfterRoomEntered);
    private const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags DeclaredInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private sealed record Bindings(
        Harmony HarmonyInstance,
        string HarmonyId,
        MethodInfo? StampCategories,
        MethodInfo? RestAndShop,
        MethodInfo? QuestRoomEntered,
        MethodInfo TimetableRoomEntered,
        MethodInfo IsInFirstBossA10,
        MethodInfo IsDualBossA10Active,
        MethodInfo GetBossesDefeatedInCurrentAct);

    private static readonly object Sync = new();
    private static readonly ConditionalWeakTable<Assembly, Bindings> BindingsByAssembly = new();
    private static readonly List<WeakReference<Assembly>> InstalledAssemblies = [];

    internal static bool IsInstalled
    {
        get
        {
            lock (Sync)
            {
                bool installed = false;
                InstalledAssemblies.RemoveAll(reference =>
                {
                    if (!reference.TryGetTarget(out var assembly) || !BindingsByAssembly.TryGetValue(assembly, out _))
                        return true;
                    installed = true;
                    return false;
                });
                return installed;
            }
        }
    }

    internal static bool EnsureInstalled()
    {
        if (!JigsawCompatibility.MapModsEnabled)
            return false;
        lock (Sync)
        {
            bool installed = false;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    if (assembly.GetType(JigsawJourneyBosses.ActType, false) == null)
                        continue;
                }
                catch (Exception) { continue; }
                if (TryInstall(assembly))
                    installed = true;
            }
            return installed;
        }
    }

    private static bool TryInstall(Assembly assembly)
    {
        if (BindingsByAssembly.TryGetValue(assembly, out _))
            return true;
        Harmony? harmony = null;
        try
        {
            var eventType = assembly.GetType(EventTypeName, false);
            var questType = assembly.GetType(QuestTypeName, false);
            var timetableType = assembly.GetType(TimetableTypeName, false);
            var helperType = assembly.GetType(BossHelperTypeName, false);
            var planType = assembly.GetType(PlanTypeName, false);
            if (eventType == null || questType == null || timetableType == null || helperType == null || planType == null)
                return false;
            var restAndShop = AccessTools.Method(eventType, RestAndShopMethodName, [typeof(IRunState)]);
            if (!IsRunStateQuery(restAndShop, typeof(bool)))
                restAndShop = null;
            var stampCategories = AccessTools.Method(eventType, StampCategoriesMethodName, [typeof(IRunState)]);
            if (!IsRunStateQuery(stampCategories, typeof(bool)))
                stampCategories = null;
            if (restAndShop == null && stampCategories == null)
                return false;
            var questEntered = questType.GetMethod(RoomEnteredMethodName, DeclaredInstance, null, [typeof(AbstractRoom)], null);
            if (questEntered != null && (questEntered.IsStatic || questEntered.ContainsGenericParameters || questEntered.ReturnType != typeof(Task)))
                return false;
            var timetableEntered = timetableType.GetMethod(RoomEnteredMethodName, DeclaredInstance, null, [typeof(AbstractRoom)], null);
            if (timetableEntered == null || timetableEntered.IsStatic || timetableEntered.ContainsGenericParameters || timetableEntered.ReturnType != typeof(Task))
                return false;
            var isInFirst = helperType.GetMethod("IsInFirstBossA10", AnyStatic, null, [typeof(IRunState)], null);
            var isDual10 = planType.GetMethod("IsDualBossA10Active", AnyStatic, null, [typeof(IRunState)], null);
            var defeated = planType.GetMethod("GetBossesDefeatedInCurrentAct", AnyStatic, null, [typeof(IRunState)], null);
            if (!IsRunStateQuery(isInFirst, typeof(bool)) || !IsRunStateQuery(isDual10, typeof(bool)) ||
                !IsRunStateQuery(defeated, typeof(int)))
                return false;
            string harmonyId = $"{ModEntry.ModId}.JourneyTimetableStamps.{assembly.GetName().Name}.{Guid.NewGuid():N}";
            harmony = new Harmony(harmonyId);
            var owner = typeof(JigsawJourneyTimetableStamps);
            var stampOptions = eventType.GetMethod("GenerateInitialOptions", DeclaredInstance, null, Type.EmptyTypes, null);
            if (stampOptions?.ReturnType == typeof(IReadOnlyList<EventOption>))
                harmony.Patch(stampOptions, postfix: new HarmonyMethod(owner, nameof(StampOptionsPostfix)));
            var elite = assembly.GetType("STS2_Things.Events.ThingsAbruptDeck")?
                .GetMethod("HasReachableUpcomingElite", AnyStatic, null, [typeof(IRunState)], null);
            if (IsRunStateQuery(elite, typeof(bool)))
                harmony.Patch(elite!, prefix: new HarmonyMethod(owner, nameof(UpcomingElitePrefix)));
            if (restAndShop != null)
                harmony.Patch(restAndShop, prefix: new HarmonyMethod(owner, nameof(CanReachRestAndShopPrefix)));
            else
                harmony.Patch(stampCategories!, prefix: new HarmonyMethod(owner, nameof(StampCategoriesPrefix)));
            if (questEntered != null)
                harmony.Patch(questEntered, prefix: new HarmonyMethod(owner, nameof(QuestRoomEnteredPrefix)));
            harmony.Patch(timetableEntered, prefix: new HarmonyMethod(owner, nameof(TimetableRoomEnteredPrefix)));
            harmony.Patch(isInFirst!, prefix: new HarmonyMethod(owner, nameof(IsInFirstBossA10Prefix)));
            var api = new Bindings(harmony, harmonyId, stampCategories, restAndShop, questEntered,
                timetableEntered, isInFirst!, isDual10!, defeated!);
            BindingsByAssembly.Add(assembly, api);
            InstallUnloadingCleanup(assembly);
            InstalledAssemblies.Add(new WeakReference<Assembly>(assembly));
            return true;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Jigsaw retaining native Things journey stamp rules: {error}");
            BindingsByAssembly.Remove(assembly);
            if (harmony != null)
            {
                try
                { harmony.UnpatchAll(harmony.Id); }
                catch (Exception cleanup) { Console.Error.WriteLine($"Jigsaw journey stamp cleanup failed: {cleanup}"); }
            }
            return false;
        }
    }

    private static bool IsRunStateQuery(MethodInfo? method, Type returnType)
    {
        if (method == null || !method.IsStatic || method.ContainsGenericParameters || method.ReturnType != returnType)
            return false;
        return method.GetParameters() is [{ ParameterType: var state }] && state == typeof(IRunState);
    }

    private static void InstallUnloadingCleanup(Assembly assembly)
    {
        var context = AssemblyLoadContext.GetLoadContext(assembly);
        if (context == null || !context.IsCollectible)
            return;
        context.Unloading += _ => Uninstall(assembly);
    }

    private static void Uninstall(Assembly assembly)
    {
        lock (Sync)
        {
            if (!BindingsByAssembly.TryGetValue(assembly, out var api))
                return;
            BindingsByAssembly.Remove(assembly);
            InstalledAssemblies.RemoveAll(reference =>
                !reference.TryGetTarget(out var target) || ReferenceEquals(target, assembly));
            try
            { api.HarmonyInstance.UnpatchAll(api.HarmonyId); }
            catch (Exception error) { Console.Error.WriteLine($"Jigsaw journey stamp cleanup failed: {error}"); }
        }
    }

    private static JigsawRun? Active(IRunState? state) =>
        state is RunState native && JigsawNativeSession.TryGet(native)?.Map is { IsJourneyAct: true } map ? map : null;

    private static bool UpcomingElitePrefix(IRunState __0, ref bool __result)
    {
        if (Active(__0) is not { } map)
            return true;
        // Every completed node remains a departure point, including branches opened
        // at Ancient. Both Bosses end ordinary exploration and cannot be crossed.
        int? current = map.PendingEntry?.NodeId ?? map.CurrentNode;
        __result = map.Phase == JigsawPhase.Exploring && !map.HasDeferredAncient &&
            !map.Completed.Any(map.Bosses.IsBoss) && !(current is int node && map.Bosses.IsBoss(node)) &&
            map.Bosses.IndependentApproaches(map.Edges).Keys.Except(map.Visited)
                .Any(id => id != current && map.ResolvedRoom(id) == JigsawRoom.Elite);
        return false;
    }

    private static void StampOptionsPostfix(EventModel __instance, ref IReadOnlyList<EventOption> __result)
    {
        // During room entry Things builds the options before ConfirmEnter spends the step.
        if (Active(__instance.Owner?.RunState) is not { } map ||
            map.RemainingSteps > (map.PendingEntry == null ? 0 : 1) ||
            __result.Count == 0 || !__result[0].TextKey.EndsWith(".TAKE_BOOK", StringComparison.Ordinal))
            return;
        var options = __result.ToList();
        var book = options[0];
        options[0] = new EventOption(__instance, null, book.Title,
            new LocString("events", "AM_JIGSAW_STAMP_PENALTY.description"), book.TextKey, book.HoverTips);
        if (options.All(option => option.IsLocked))
            options.Add(NativeEventActions.Option(__instance, "AM_JIGSAW_STAMP_LEAVE", () =>
            {
                // A remote player's choice also runs locally. Leave map travel to the owner's Proceed button.
                NativeEventActions.Finish(__instance, "AM_JIGSAW_STAMP_LEAVE.description");
                return Task.CompletedTask;
            }));
        __result = options;
    }

    private static bool CanReachRestAndShopPrefix(IRunState? __0, ref bool __result)
    {
        if (Active(__0) is not { } map)
            return true;
        __result = CanReachRestAndShop(map);
        return false;
    }

    private static bool StampCategoriesPrefix(IRunState? __0, ref bool __result)
    {
        if (Active(__0) is not { } map)
            return true;
        __result = CanReachAllStampCategories(map);
        return false;
    }

    private static bool QuestRoomEnteredPrefix(object? __instance, AbstractRoom? __0, ref Task __result)
    {
        if (__instance is not CardModel card || card.Owner?.RunState is not RunState native || Active(native) is not { } map)
            return true;
        if (!IsAncientEntry(native, map))
            return true;
        __result = Task.CompletedTask;
        return false;
    }

    private static bool TimetableRoomEnteredPrefix(object? __instance, AbstractRoom? __0, ref Task __result)
    {
        if (__instance is not RelicModel relic || relic.Owner?.RunState is not RunState native || Active(native) is not { } map)
            return true;
        if (!IsAncientEntry(native, map))
            return true;
        __result = Task.CompletedTask;
        return false;
    }

    // After an A10+ Journey first win the live native room can still be the
    // pre-finished Boss while a restored map uses MapRoom. Both states only have
    // the other Boss remaining, so keep the top bar on that single Boss instead
    // of reverting to the dual-boss artwork after a restore.
    private static bool IsInFirstBossA10Prefix(IRunState? __0, ref bool __result)
    {
        if (__0 == null || Active(__0) is not { JourneyHighAscension: true } || __0.Act is not { } act ||
            !BindingsByAssembly.TryGetValue(act.GetType().Assembly, out var api))
            return true;
        bool dual = (bool)api.IsDualBossA10Active.Invoke(null, [__0])!;
        if (!dual)
        {
            __result = false;
            return false;
        }
        int defeated = (int)api.GetBossesDefeatedInCurrentAct.Invoke(null, [__0])!;
        bool bossRoom = __0 is RunState native && native.BaseRoom?.RoomType == RoomType.Boss;
        __result = defeated <= 1 && (bossRoom || defeated == 1);
        return false;
    }

    private static bool IsAncientEntry(RunState native, JigsawRun map)
    {
        if (native.CurrentMapPoint?.PointType == MapPointType.Ancient)
            return true;
        int? node = map.PendingEntry?.NodeId ?? map.CurrentNode;
        if (node == 0)
            return true;
        return map.Phase == JigsawPhase.Ancient && node == null;
    }

    // Mirrors ThingsStampBookEvent.CanReachAllStampCategories (legacy) and
    // CanReachRestAndShop (3.4.1+) on the actual Jigsaw topology: Boss and Ancient
    // block expansion and never contribute stamps, and visited nodes never fill a
    // category and only expand when they are revisitable Shops.
    internal static bool CanReachAllStampCategories(JigsawRun? map)
    {
        var reach = ReachableStampCategories(map);
        return reach.Rail && reach.Corridor && (reach.Rest || reach.Shop);
    }

    internal static bool CanReachRestAndShop(JigsawRun? map)
    {
        var reach = ReachableStampCategories(map);
        return reach.Rest && reach.Shop;
    }

    private readonly record struct StampReachability(bool Rail, bool Corridor, bool Rest, bool Shop);

    private static StampReachability ReachableStampCategories(JigsawRun? map)
    {
        if (map is not { IsJourneyAct: true, Phase: JigsawPhase.Exploring } || map.HasDeferredAncient || map.JourneyRailways == null)
            return default;
        int? startNode = map.PendingEntry?.NodeId ?? map.CurrentNode;
        if (startNode is not int start || start == 0)
            return default;
        var byId = map.Nodes.ToDictionary(node => node.Id);
        if (!byId.ContainsKey(start))
            return default;
        if (map.Bosses.IsBoss(start) || map.IsEndgame)
            return default;
        if (map.Completed.Any(map.Bosses.IsBoss))
            return default;
        var visited = map.Visited.ToHashSet();
        var seen = new HashSet<int> { start };
        var queue = new Queue<int>();
        void EnqueueNeighbors(int id)
        {
            foreach (var edge in map.Edges)
            {
                if (!edge.Touches(id))
                    continue;
                int next = edge.First == id ? edge.Second : edge.First;
                if (seen.Add(next))
                    queue.Enqueue(next);
            }
        }
        EnqueueNeighbors(start);
        bool rail = false, corridor = false, rest = false, shop = false;
        while (queue.TryDequeue(out int id))
        {
            if (!byId.ContainsKey(id))
                continue;
            // Jigsaw movement forbids entering Ancient (0), Bosses, and visited non-shop rooms.
            if (id == 0 || map.Bosses.IsBoss(id))
                continue;
            if (visited.Contains(id))
            {
                if (map.ResolvedRoom(id) == JigsawRoom.Shop)
                    EnqueueNeighbors(id);
                continue;
            }
            if (map.IsJourneyStation(id))
                rail = true;
            else
                corridor = true;
            if (map.ResolvedRoom(id) == JigsawRoom.Rest)
                rest = true;
            else if (map.ResolvedRoom(id) == JigsawRoom.Shop)
                shop = true;
            EnqueueNeighbors(id);
        }
        return new StampReachability(rail, corridor, rest, shop);
    }
}
