using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace AllMatters.Jigsaw;

internal static class JigsawShameTvNative
{
    private static Type? installedAct;
    private static Func<IRunState, object?>? getRegionState;
    private static PropertyInfo? tvBossRunProp;
    private static PropertyInfo? tvFixedProp;
    private static PropertyInfo? tvChannelProp;
    private static PropertyInfo? suppressPaperMapProp;
    private static PropertyInfo? enabledProp;
    private static FieldInfo? channelsCurrentField;
    private static FieldInfo? tvStaticAtField;
    private static FieldInfo? tvTimeField;

    internal static void Install(Type act)
    {
        if (installedAct == act || !JigsawShameMachines.IsShameAct(act))
            return;
        var assembly = act.Assembly;
        var tvLook = assembly.GetType("TheShame.Core.ShameTvLook", throwOnError: false);
        var tvChannels = assembly.GetType("TheShame.Core.ShameTvChannels", throwOnError: false);
        var regions = assembly.GetType("TheShame.Core.ShameRegions", throwOnError: false);
        var regionState = assembly.GetType("TheShame.Core.ShameRegionState", throwOnError: false);
        if (tvLook == null || tvChannels == null || regions == null || regionState == null)
            return;

        var harmony = new Harmony(ModEntry.ModId + ".ShameTv");
        try
        {
            const BindingFlags StaticAny = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            const BindingFlags InstancePublic = BindingFlags.Instance | BindingFlags.Public;

            var stateMethod = regions.GetMethod("State", StaticAny, [typeof(IRunState)])
                ?? throw new MissingMethodException(regions.FullName, "State");
            getRegionState = stateMethod.CreateDelegate<Func<IRunState, object?>>();

            tvBossRunProp = regionState.GetProperty("TvBossRun", InstancePublic)
                ?? throw new MissingMethodException(regionState.FullName, "TvBossRun");
            tvFixedProp = regionState.GetProperty("TvFixed", InstancePublic)
                ?? throw new MissingMethodException(regionState.FullName, "TvFixed");
            tvChannelProp = regionState.GetProperty("TvChannel", InstancePublic)
                ?? throw new MissingMethodException(regionState.FullName, "TvChannel");
            suppressPaperMapProp = tvLook.GetProperty("SuppressPaperMap", StaticAny);
            enabledProp = tvLook.GetProperty("Enabled", StaticAny);
            channelsCurrentField = tvChannels.GetField("_current", StaticAny)
                ?? throw new MissingFieldException(tvChannels.FullName, "_current");
            tvStaticAtField = tvLook.GetField("_staticAt", StaticAny);
            tvTimeField = tvLook.GetField("_t", StaticAny);

            Patch(tvLook, "FullTime", [typeof(RunState)], nameof(FullTime));
            Patch(tvLook, "get_MapOpen", Type.EmptyTypes, nameof(MapOpen));
            Patch(tvLook, "Camera", [typeof(RunState)], nameof(Camera));
            Patch(tvLook, "Switched", [typeof(RunState)], nameof(Switched));
            Patch(tvChannels, "CanSwitch", [typeof(RunState)], nameof(CanSwitch));
            Patch(tvChannels, "Ensure", [typeof(RunState)], nameof(Ensure));
            Patch(tvChannels, "Apply", [typeof(RunState), typeof(int)], nameof(Apply));

            installedAct = act;
        }
        catch
        {
            harmony.UnpatchAll(harmony.Id);
            ClearState();
            throw;
        }

        void Patch(Type type, string methodName, Type[] parameters, string prefixName)
        {
            var target = type.GetMethod(methodName, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, parameters)
                ?? throw new MissingMethodException(type.FullName, methodName);
            var prefix = typeof(JigsawShameTvNative).GetMethod(prefixName, BindingFlags.Static | BindingFlags.NonPublic)!;
            harmony.Patch(target, prefix: new HarmonyMethod(prefix));
        }
    }

    private static void ClearState()
    {
        installedAct = null;
        getRegionState = null;
        tvBossRunProp = null;
        tvFixedProp = null;
        tvChannelProp = null;
        suppressPaperMapProp = null;
        enabledProp = null;
        channelsCurrentField = null;
        tvStaticAtField = null;
        tvTimeField = null;
    }

    // Seam for #129 (Shame paper map display respects TV state without direct mod dependency).
    internal static bool IsPaperMapSuppressed(RunState? run) =>
        installedAct != null && run != null &&
        run.Acts.ElementAtOrDefault(run.CurrentActIndex)?.GetType() == installedAct &&
        suppressPaperMapProp?.GetValue(null) is true;

    internal static bool IsTvEnabled(RunState? run) =>
        installedAct != null && run != null &&
        run.Acts.ElementAtOrDefault(run.CurrentActIndex)?.GetType() == installedAct &&
        enabledProp?.GetValue(null) is true;

    private static bool IsSuppressedPhase(JigsawPhase phase) =>
        phase is JigsawPhase.Editing or JigsawPhase.Inspecting or JigsawPhase.Generating;

    private static bool IsTvOpenPhase(JigsawPhase phase) =>
        phase is JigsawPhase.Ancient or JigsawPhase.Exploring;

    private static JigsawNativeSession? Session(RunState? run) =>
        installedAct != null && run != null &&
        JigsawNativeSession.TryGet(run) is { Map: { IsShameAct: true } } session &&
        run.Acts.ElementAtOrDefault(run.CurrentActIndex)?.GetType() == installedAct
            ? session
            : null;

    private static object? ActiveTvState(RunState run)
    {
        var state = getRegionState?.Invoke(run);
        if (state == null || tvBossRunProp?.GetValue(state) is not true || tvFixedProp?.GetValue(state) is true)
            return null;
        return state;
    }

    private static bool CanSwitchJigsaw(RunState run, JigsawRun map) =>
        IsTvOpenPhase(map.Phase) &&
        map.PendingEntry == null &&
        run.CurrentRoom is not CombatRoom &&
        ActiveTvState(run) != null;

    private static void SyncCurrentChannel(RunState run)
    {
        if (ActiveTvState(run) is not { } state || tvChannelProp?.GetValue(state) is not int channel)
            return;
        channelsCurrentField?.SetValue(null, Math.Clamp(channel, 0, 3));
    }

    private static bool FullTime(RunState __0, ref bool __result)
    {
        if (Session(__0)?.Map is not { } map || !IsSuppressedPhase(map.Phase))
            return true;
        __result = false;
        return false;
    }

    private static bool MapOpen(ref bool __result)
    {
        if (JigsawNativeSession.Current is not { Map: { IsShameAct: true } map } session ||
            session.Native.Acts.ElementAtOrDefault(session.Native.CurrentActIndex)?.GetType() != installedAct ||
            !IsTvOpenPhase(map.Phase) || !session.IsScreenOpen)
            return true;
        __result = true;
        return false;
    }

    private static bool Camera(RunState? __0, ref int __result)
    {
        if (Session(__0) is not { Map: { } map } session || !IsTvOpenPhase(map.Phase) || !session.IsScreenOpen)
            return true;
        __result = 1;
        return false;
    }

    private static bool Switched(RunState __0)
    {
        if (Session(__0) is not { Map: { } map } session)
            return true;
        if (tvStaticAtField != null && tvTimeField?.GetValue(null) is float now)
            tvStaticAtField.SetValue(null, now);
        // Calling NMapScreen.Open(true) here would trigger JigsawOpenFormalMap's
        // CloseRoomPreview() path and dismiss JigsawScreen while turning the knob.
        if (!session.IsScreenOpen && IsTvOpenPhase(map.Phase) && __0.CurrentRoom is not CombatRoom)
            session.ShowMap();
        return false;
    }

    private static bool CanSwitch(RunState? __0, ref bool __result)
    {
        if (Session(__0)?.Map is not { } map)
            return true;
        __result = CanSwitchJigsaw(__0!, map);
        return false;
    }

    private static bool Ensure(RunState __0)
    {
        if (Session(__0) == null)
            return true;
        SyncCurrentChannel(__0);
        return false;
    }

    private static bool Apply(RunState __0, int __1, ref bool __result)
    {
        if (Session(__0)?.Map is not { } map)
            return true;
        if (__1 is < 0 or >= 4 || !CanSwitchJigsaw(__0, map) || ActiveTvState(__0) is not { } state)
        {
            __result = false;
            return false;
        }
        // Only update the calamity channel; keep run.Map, RegionNodes, puzzle nodes,
        // edges, machine rooms and industrial region ownership intact.
        tvChannelProp!.SetValue(state, __1);
        channelsCurrentField!.SetValue(null, __1);
        __result = true;
        return false;
    }
}
