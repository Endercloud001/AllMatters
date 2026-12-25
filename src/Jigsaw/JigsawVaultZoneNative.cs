using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Runs;

namespace AllMatters.Jigsaw;

internal static class JigsawVaultZoneNative
{
    private const string ActName = "TreasureVault.Core.Acts.TreasureVault";
    private static Type? installedAct;
    private static Type? zoneType;
    private static ConstructorInfo? zoneCtor;

    internal static void Install(Type act)
    {
        if (installedAct == act)
            return;
        if (act.FullName != ActName)
            return;
        Type mapZones = act.Assembly.GetType("TreasureVault.Events.MapZones", true)!;
        Type mapZone = act.Assembly.GetType("TreasureVault.Events.MapZone", true)!;
        zoneType = act.Assembly.GetType("TreasureVault.Events.ZoneType", true)!;
        zoneCtor = mapZone.GetConstructor([zoneType, typeof(IReadOnlyList<>).MakeGenericType(typeof(MapCoord))])
            ?? mapZone.GetConstructors(BindingFlags.Public | BindingFlags.Instance).FirstOrDefault();
        if (zoneCtor == null)
            throw new MissingMethodException(mapZone.FullName, ".ctor");
        var harmony = new Harmony(ModEntry.ModId + ".VaultZones");
        try
        {
            Patch(harmony, mapZones, "Current", nameof(Current));
            Patch(harmony, mapZones, "At", nameof(At));
            Patch(harmony, mapZones, "Get", nameof(Get));
            var visuals = act.Assembly.GetType("TreasureVault.Events.ZoneMapVisuals", false);
            var refresh = visuals?.GetMethod("Refresh", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, [typeof(MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen)]);
            if (refresh != null)
                harmony.Patch(refresh, prefix: new HarmonyMethod(typeof(JigsawVaultZoneNative), nameof(SkipVisuals)));
            var normalPoint = typeof(MegaCrit.Sts2.Core.Nodes.Screens.Map.NNormalMapPoint);
            var mapScreen = typeof(MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen);
            foreach (var method in new[] { normalPoint.GetMethod("OnFocus", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance), normalPoint.GetMethod("RefreshState", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance), mapScreen.GetMethod("SetMap", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance) })
                if (method != null)
                    harmony.Patch(method, prefix: new HarmonyMethod(typeof(JigsawVaultZoneNative), nameof(SkipRevealedMapPatch)));
            installedAct = act;
        }
        catch
        {
            harmony.UnpatchAll(harmony.Id);
            zoneCtor = null;
            zoneType = null;
            throw;
        }
    }

    private static void Patch(Harmony harmony, Type owner, string name, string prefix)
    {
        var method = owner.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .FirstOrDefault(m => m.Name == name && m.GetParameters().Length >= 1);
        if (method != null)
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(JigsawVaultZoneNative), prefix));
    }

    private static bool Owns(IRunState state) => state is RunState run &&
        run.Acts.ElementAtOrDefault(run.CurrentActIndex)?.GetType() == installedAct &&
        JigsawNativeSession.TryGet(run)?.Map is { Settlement: not null } map && map.Settlement == JigsawSettlement.Vault;

    private static bool TryZone(IRunState state, out object? result)
    {
        result = null;
        if (!Owns(state) || zoneCtor == null || zoneType == null)
            return false;
        var map = JigsawNativeSession.TryGet((RunState)state)?.Map;
        if (map == null)
            return false;
        int? node = map.PendingEntry?.NodeId ?? map.CurrentNode;
        if (node is not int id || map.VaultZoneFor(id) is not { } type)
            return true;
        var nativeType = Enum.Parse(zoneType, type.ToString());
        var emptyRooms = Array.CreateInstance(typeof(MapCoord), 0);
        result = zoneCtor.Invoke([nativeType, emptyRooms]);
        return true;
    }

    private static bool Current(IRunState __0, ref object __result)
    {
        if (!Owns(__0))
            return true;
        TryZone(__0, out __result);
        return false;
    }

    private static bool At(IRunState __0, ref object __result)
    {
        if (!Owns(__0))
            return true;
        TryZone(__0, out __result);
        return false;
    }

    private static bool Get(IRunState __0, ref object __result)
    {
        if (!Owns(__0))
            return true;
        __result = Array.CreateInstance(zoneCtor?.DeclaringType ?? typeof(object), 0);
        return false;
    }

    private static bool SkipVisuals(object __0)
    {
        if (__0 is not MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen screen || GetRunState(screen) is not { } run)
            return true;
        return JigsawNativeSession.TryGet(run)?.Map?.Settlement != JigsawSettlement.Vault;
    }

    private static bool SkipRevealedMapPatch(object? __0 = null, object? __instance = null)
    {
        var candidate = __0 ?? __instance;
        RunState? run = candidate switch
        {
            RunState state => state,
            MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen screen => GetRunState(screen),
            MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapPoint point => AccessTools.Field(typeof(MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapPoint), "_runState")?.GetValue(point) as RunState,
            _ => null
        };
        return run == null || !Owns(run);
    }

    private static RunState? GetRunState(MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen screen)
    {
        var field = AccessTools.Field(typeof(MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen), "_runState");
        return field?.GetValue(screen) as RunState;
    }
}
