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
            foreach (var name in new[] { "RevealedMapIconPatch", "RevealedMapHoverPatch", "RevealedMapSetMapPatch" })
            {
                var owner = act.Assembly.GetType("TreasureVault.Events." + name, false);
                var postfix = owner?.GetMethod("Postfix", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (postfix != null)
                    harmony.Patch(postfix, prefix: new HarmonyMethod(typeof(JigsawVaultZoneNative), nameof(SkipRevealedMapPatch)));
            }
            var effects = act.Assembly.GetType("TreasureVault.Events.VaultMapEffects", true)!;
            var revealed = effects.GetMethod("RevealedContent", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, [typeof(MegaCrit.Sts2.Core.Runs.IRunState), typeof(MapPoint)]);
            if (revealed != null)
                harmony.Patch(revealed, prefix: new HarmonyMethod(typeof(JigsawVaultZoneNative), nameof(RevealedContentPrefix)));
            var regenerate = effects.GetMethod("RegenerateMap", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, Type.EmptyTypes);
            if (regenerate != null)
                harmony.Patch(regenerate, prefix: new HarmonyMethod(typeof(JigsawVaultZoneNative), nameof(RegenerateMapPrefix)));
            var addVip = effects.GetMethod("AddVipTreasure", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                [typeof(IRunState), typeof(ActMap), typeof(int)]);
            if (addVip != null)
                harmony.Patch(addVip, prefix: new HarmonyMethod(typeof(JigsawVaultZoneNative), nameof(AddVipTreasurePrefix)));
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

    private static bool SkipRevealedMapPatch() => !Owns(JigsawNativeSession.Current?.Native);

    private static bool RevealedContentPrefix(MegaCrit.Sts2.Core.Runs.IRunState runState, MapPoint point, ref MegaCrit.Sts2.Core.Rooms.RoomType? __result)
    {
        if (!Owns(runState) || JigsawNativeSession.TryGet((RunState)runState)?.Map is not { } map)
            return true;
        var node = map.PendingEntry?.NodeId ?? map.CurrentNode;
        if (node is not int id)
            return false;
        if (!map.StaffPreviews.TryGetValue(id, out var room))
        {
            __result = null;
            return false;
        }
        if (room == JigsawRoom.Unknown)
        {
            __result = MegaCrit.Sts2.Core.Rooms.RoomType.Event;
            return false;
        }
        __result = room switch
        {
            JigsawRoom.Treasure => MegaCrit.Sts2.Core.Rooms.RoomType.Treasure,
            JigsawRoom.Shop => MegaCrit.Sts2.Core.Rooms.RoomType.Shop,
            JigsawRoom.Combat => MegaCrit.Sts2.Core.Rooms.RoomType.Monster,
            _ => MegaCrit.Sts2.Core.Rooms.RoomType.Event
        };
        return false;
    }

    private static bool RegenerateMapPrefix(ref Task __result)
    {
        var session = JigsawNativeSession.Current;
        if (session?.Native is not { } native || !Owns(native) || session.Map is not { } map)
            return true;
        bool vip = native.Players.Any(p => p.Relics.Any(r => r.GetType().FullName == "TreasureVault.Core.VaultAdmissionTicket" && HasVipFlag(r)));
        map.ApplyVipTreasure(vip);
        map.EnsureVaultPreviews(native.Players.Any(JigsawVaultStaff.HasStaffTicket));
        __result = Task.CompletedTask;
        return false;
    }

    private static bool HasVipFlag(object relic)
    {
        var value = relic.GetType().GetProperty("VaultTicketFlags", BindingFlags.Instance | BindingFlags.Public)?.GetValue(relic);
        var bits = value is Enum e ? Convert.ToInt32(e) : value is IConvertible c ? c.ToInt32(null) : 0;
        return (bits & 1) != 0;
    }

    private static bool AddVipTreasurePrefix(IRunState runState, ActMap map, int actIndex)
        => !Owns(runState);

    private static RunState? GetRunState(MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen screen)
    {
        var field = AccessTools.Field(typeof(MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen), "_runState");
        return field?.GetValue(screen) as RunState;
    }
}
