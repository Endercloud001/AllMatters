using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace AllMatters.Jigsaw;

// STS2_Things stores crossroads in private ConditionalWeakTables next to the
// run/save objects and reads them through Crossroads.Ledger/Extract/Attach and
// its own patch classes. Patching those seams (instead of the global IsBlitz
// gate) removes the crossroad subsystem from Jigsaw runs while keeping the
// mod's merchant, rebate and music features untouched.
public static class JigsawThingsCrossroads
{
    internal const string CrossroadsTypeName = "STS2_Things.Map.Crossroads";
    internal const string LedgerTypeName = "STS2_Things.Modifiers.ThingsCrossroads";
    private const string LedgerIdCategory = "MODIFIER";
    private const string LedgerIdEntry = "THINGS_CROSSROADS";
    private const string ActionTypeName = "STS2_Things.Map.ThingsUnlockCrossroadAction";
    private const string HarmonyId = ModEntry.ModId + ".ThingsCrossroads";
    private const string PatchTypePrefix = "STS2_Things.Map.";
    private const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly object installLock = new();
    private static readonly FieldInfo? RunStateModifiersField =
        typeof(RunState).GetField("<Modifiers>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly MethodInfo? RunStateModifiersSetter =
        typeof(RunState).GetProperty(nameof(RunState.Modifiers))?.GetSetMethod(true);
    private static readonly FieldInfo? MapPointRunStateField = AccessTools.Field(typeof(NMapPoint), "_runState");

    private static Type? installedCrossroads;

    internal static Type? InstalledCrossroads => installedCrossroads;

    internal static void Install()
    {
        if (!JigsawCompatibility.MapModsEnabled || installedCrossroads != null)
            return;
        var crossroads = FindType(CrossroadsTypeName);
        if (crossroads != null)
            Install(crossroads);
    }

    internal static void Install(Type? crossroadsType)
    {
        if (!JigsawCompatibility.MapModsEnabled || crossroadsType == null || crossroadsType.FullName != CrossroadsTypeName)
            return;
        lock (installLock)
        {
            if (installedCrossroads != null)
                return;
            Harmony? created = null;
            try
            {
                created = new Harmony(HarmonyId);
                InstallPatches(created, crossroadsType);
                installedCrossroads = crossroadsType;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"Jigsaw retaining native Things crossroads: {error}");
                if (created != null)
                {
                    try
                    { created.UnpatchAll(created.Id); }
                    catch (Exception cleanup) { Console.Error.WriteLine($"Jigsaw Things crossroads cleanup failed: {cleanup}"); }
                }
                installedCrossroads = null;
            }
        }
    }

    // JigsawNativeSession calls this from Enable and Restore before any map or
    // save can observe the run. It removes entries created by STS2_Things ahead
    // of the Jigsaw session and installs the optional-mod guard patches.
    internal static void PrepareForJigsaw(RunState native, SerializableRun? save)
    {
        if (!JigsawCompatibility.MapModsEnabled)
            return;
        Install();
        StripNativeLedgerModifiers(native);
        if (save != null)
            SanitizeJigsawSave(save);
        if (installedCrossroads == null)
            return;
        RemoveLedgerEntry(native);
        PurgeJigsawLedgerEntries();
        if (save != null)
            RemoveSerializedLedgerEntry(save);
        PurgeJigsawSerializedLedgerEntries();
    }

    public static bool IsJigsawRun(IRunState? run)
    {
        if (run is not RunState native)
            return false;
        if (JigsawNativeSession.TryGet(native) != null)
            return true;
        var modifiers = native.Modifiers;
        if (modifiers != null && modifiers.Any(modifier => modifier is AllMattersJigsawMode))
            return true;
        if (HasJigsawCheckpoint(native))
            return true;
        if (JigsawNewRunMode.Slot.TryGet(native, out var identity) && identity is { Enabled: true })
            return true;
        return false;
    }

    private static bool HasJigsawCheckpoint(RunState native)
    {
        try
        { return JigsawCheckpoint.Slot.TryGet(native, out _); }
        catch { return false; }
    }

    internal static bool IsJigsawSave(SerializableRun? save)
    {
        if (save == null)
            return false;
        try
        { return JigsawSaveSource.IsJigsaw(save); }
        catch { return false; }
    }

    internal static void StripSerializedLedger(SerializableRun save)
    {
        var modifiers = save.Modifiers;
        if (modifiers == null || modifiers.Count == 0)
            return;
        modifiers.RemoveAll(modifier => IsLedgerId(modifier?.Id));
    }

    internal static void SanitizeJigsawSave(SerializableRun save)
    {
        StripSerializedLedger(save);
        if (installedCrossroads != null)
            RemoveSerializedLedgerEntry(save);
    }

    private static void StripNativeLedgerModifiers(RunState native)
    {
        var modifiers = native.Modifiers;
        if (modifiers == null || !modifiers.Any(IsNativeLedgerModifier))
            return;
        var filtered = modifiers.Where(modifier => !IsNativeLedgerModifier(modifier)).ToArray();
        if (RunStateModifiersSetter != null)
            RunStateModifiersSetter.Invoke(native, [filtered]);
        else
            RunStateModifiersField?.SetValue(native, filtered);
    }

    private static bool IsNativeLedgerModifier(ModifierModel? modifier) =>
        modifier != null && (modifier.GetType().FullName == LedgerTypeName || IsLedgerId(modifier.Id));

    private static bool IsLedgerId(ModelId? id) =>
        id != null && string.Equals(id.Category, LedgerIdCategory, StringComparison.Ordinal) &&
        string.Equals(id.Entry, LedgerIdEntry, StringComparison.Ordinal);

    private static Type? FindType(string fullName)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                var type = assembly.GetType(fullName, false);
                if (type != null)
                    return type;
            }
            catch (Exception) { /* Dynamic or unloaded assemblies cannot block resolution. */ }
        }
        return null;
    }

    private static Type InstallPatches(Harmony targetHarmony, Type crossroadsType)
    {
        var ledgerType = crossroadsType.Assembly.GetType(LedgerTypeName, false)
            ?? throw new MissingMemberException(crossroadsType.Assembly.FullName, LedgerTypeName);

        PatchPrefix(targetHarmony, RequireMethod(crossroadsType, "Ledger", [typeof(IRunState)]), nameof(SkipCrossroadsForJigsaw));
        PatchPrefix(targetHarmony, RequireMethod(crossroadsType, "Attach", [typeof(RunState), ledgerType]), nameof(SkipAttachForJigsaw));
        PatchPrefix(targetHarmony, RequireMethod(crossroadsType, "CanPurchase", [typeof(IRunState)]), nameof(SkipCrossroadsForJigsaw));
        foreach (int arity in new[] { 2, 3 })
        {
            var enqueue = RequireCanEnqueueNow(crossroadsType, arity);
            var reasonType = enqueue.GetParameters()[1].ParameterType.GetElementType()
                ?? throw new MissingMemberException(crossroadsType.FullName, "CanEnqueueNow reason");
            PatchPrefix(targetHarmony, enqueue, CreateCanEnqueueNowPrefix(reasonType, enqueue));
        }
        PatchPrefix(targetHarmony,
            RequireMethod(crossroadsType, "TryGetSerializedLedger", [typeof(SerializableRun), typeof(SerializableModifier).MakeByRefType()]),
            nameof(TryGetSerializedLedgerGuard));
        PatchPrefix(targetHarmony,
            RequireMethod(crossroadsType, "SetSerializedLedger", [typeof(SerializableRun), typeof(SerializableModifier)]),
            nameof(SkipSerializedForJigsaw));
        PatchPrefix(targetHarmony,
            RequireMethod(crossroadsType, "ExtractSerializedLedger", [typeof(SerializableRun)]),
            nameof(ExtractSerializedLedgerGuard));
        PatchPrefix(targetHarmony,
            RequireMethod(crossroadsType, "TryResolveHistoryIndex", [typeof(IRunState), typeof(MapLocation), typeof(int).MakeByRefType()]),
            nameof(TryResolveHistoryIndexGuard));
        PatchPrefix(targetHarmony,
            RequireMethod(crossroadsType, "TryComputeFloorNumber", [typeof(IRunState), typeof(MapLocation), typeof(int).MakeByRefType()]),
            nameof(TryComputeFloorNumberGuard));

        var unknownIcon = RequirePatchType(crossroadsType, "CrossroadUnknownIconPatch");
        PatchPrefix(targetHarmony, RequireMethod(unknownIcon, "Prefix", [typeof(NNormalMapPoint)]), nameof(UnknownIconGuard));

        var historyLookup = RequirePatchType(crossroadsType, "CrossroadHistoryLookupPatch");
        var historyPrefix = historyLookup.GetMethod("Prefix", AnyStatic)
            ?? throw new MissingMemberException(historyLookup.FullName, "Prefix");
        if (historyPrefix.GetParameters() is not { Length: 3 } historyParameters ||
            historyParameters[0].ParameterType != typeof(RunState) ||
            historyParameters[1].ParameterType != typeof(MapLocation) ||
            !historyParameters[2].ParameterType.IsByRef)
            throw new MissingMemberException(historyLookup.FullName, "Prefix(RunState, MapLocation, ref MapPointHistoryEntry)");
        PatchPrefix(targetHarmony, historyPrefix, nameof(HistoryLookupGuard));

        var hoverFloor = RequirePatchType(crossroadsType, "CrossroadMapPointHoverFloorPatch");
        PatchPrefix(targetHarmony, RequireMethod(hoverFloor, "Prefix", [typeof(NMapPoint), typeof(int?).MakeByRefType()]), nameof(HoverFloorGuard));

        var requestGuard = RequirePatchType(crossroadsType, "CrossroadRequestEnqueueGuardPatch");
        PatchPrefix(targetHarmony, RequireMethod(requestGuard, "Prefix", [typeof(ActionQueueSynchronizer), typeof(GameAction)]), nameof(GuardActionEnqueue));

        var stampGuard = RequirePatchType(crossroadsType, "CrossroadActionEnqueueStampPatch");
        PatchPrefix(targetHarmony, RequireMethod(stampGuard, "Prefix", [typeof(ActionQueueSynchronizer), typeof(GameAction), typeof(ulong)]), nameof(GuardActionEnqueue));
        return ledgerType;
    }

    private static Type RequirePatchType(Type crossroadsType, string name) =>
        crossroadsType.Assembly.GetType(PatchTypePrefix + name, false)
        ?? throw new MissingMemberException(crossroadsType.Assembly.FullName, PatchTypePrefix + name);

    private static MethodInfo RequireMethod(Type type, string name, Type[] parameters)
    {
        var method = AccessTools.Method(type, name, parameters);
        if (method == null || method.ContainsGenericParameters)
            throw new MissingMemberException(type.FullName, name);
        return method;
    }

    private static MethodInfo RequireCanEnqueueNow(Type crossroadsType, int arity)
    {
        var matches = crossroadsType
            .GetMethods(AnyStatic)
            .Where(method => method.Name == "CanEnqueueNow" && !method.ContainsGenericParameters &&
                method.GetParameters().Length == arity)
            .Where(method =>
            {
                var parameters = method.GetParameters();
                return parameters[0].ParameterType == typeof(IRunState) && parameters[1].IsOut;
            })
            .ToArray();
        if (matches.Length != 1)
            throw new MissingMemberException(crossroadsType.FullName, $"CanEnqueueNow/{arity}");
        return matches[0];
    }

    private static void PatchPrefix(Harmony targetHarmony, MethodInfo target, string prefixName) =>
        PatchPrefix(targetHarmony, target, typeof(JigsawThingsCrossroads).GetMethod(prefixName, AnyStatic)
            ?? throw new MissingMethodException(typeof(JigsawThingsCrossroads).FullName, prefixName));

    private static void PatchPrefix(Harmony targetHarmony, MethodInfo target, MethodInfo prefix) =>
        targetHarmony.Patch(target, prefix: new HarmonyMethod(prefix));

    // CanEnqueueNow has an out parameter of the mod's enum type, which cannot be
    // named at compile time. Generate an exact-signature prefix that rejects
    // only Jigsaw runs with Stale and otherwise runs the original method.
    private static MethodInfo CreateCanEnqueueNowPrefix(Type reasonType, MethodInfo target)
    {
        var parameters = target.GetParameters().Select(parameter => parameter.ParameterType).ToArray();
        var assembly = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName("AllMatters.JigsawThingsCrossroads.Patches"), AssemblyBuilderAccess.Run);
        var module = assembly.DefineDynamicModule("Main");
        var type = module.DefineType(
            $"CanEnqueueNowGuard_{parameters.Length}",
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
        var method = type.DefineMethod("Prefix", MethodAttributes.Public | MethodAttributes.Static, typeof(bool), parameters);
        for (int index = 0; index < parameters.Length; index++)
            method.DefineParameter(index + 1, ParameterAttributes.None, "__" + index);
        var il = method.GetILGenerator();
        var isJigsaw = typeof(JigsawThingsCrossroads).GetMethod(nameof(IsJigsawRun), AnyStatic)
            ?? throw new MissingMethodException(typeof(JigsawThingsCrossroads).FullName, nameof(IsJigsawRun));
        var stale = Convert.ToInt32(Enum.Parse(reasonType, "Stale"));
        var store = Enum.GetUnderlyingType(reasonType) switch
        {
            var underlying when underlying == typeof(byte) || underlying == typeof(sbyte) => OpCodes.Stind_I1,
            var underlying when underlying == typeof(short) || underlying == typeof(ushort) || underlying == typeof(char) => OpCodes.Stind_I2,
            var underlying when underlying == typeof(int) || underlying == typeof(uint) => OpCodes.Stind_I4,
            _ => throw new NotSupportedException($"Unsupported crossroads reject enum type {reasonType.FullName}.")
        };
        var original = il.DefineLabel();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, isJigsaw);
        il.Emit(OpCodes.Brfalse, original);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldc_I4, stale);
        il.Emit(store);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);
        il.MarkLabel(original);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);
        return type.CreateType()!.GetMethod("Prefix", BindingFlags.Public | BindingFlags.Static)!;
    }

    private static bool SkipCrossroadsForJigsaw(IRunState? __0) => !IsJigsawRun(__0);

    private static bool SkipAttachForJigsaw(RunState __0, object __1) => !IsJigsawRun(__0);

    private static bool SkipSerializedForJigsaw(SerializableRun __0) => !IsJigsawSave(__0);

    private static bool TryGetSerializedLedgerGuard(SerializableRun __0, ref SerializableModifier? __1)
    {
        if (!IsJigsawSave(__0))
            return true;
        __1 = null;
        return false;
    }

    private static bool ExtractSerializedLedgerGuard(SerializableRun? __0)
    {
        if (__0 == null || !IsJigsawSave(__0))
            return true;
        StripSerializedLedger(__0);
        RemoveSerializedLedgerEntry(__0);
        return false;
    }

    private static bool TryResolveHistoryIndexGuard(IRunState __0, MapLocation __1, ref int __2)
    {
        if (!IsJigsawRun(__0))
            return true;
        __2 = -1;
        return false;
    }

    private static bool TryComputeFloorNumberGuard(IRunState __0, MapLocation __1, ref int __2)
    {
        if (!IsJigsawRun(__0))
            return true;
        __2 = 0;
        return false;
    }

    private static bool UnknownIconGuard(NNormalMapPoint __0, ref bool __result)
    {
        if (!IsJigsawNode(__0))
            return true;
        __result = true;
        return false;
    }

    private static bool HistoryLookupGuard(RunState? __0, ref bool __result)
    {
        if (!IsJigsawRun(__0))
            return true;
        __result = true;
        return false;
    }

    private static bool HoverFloorGuard(NMapPoint? __0, ref int? __1)
    {
        if (!IsJigsawNode(__0!))
            return true;
        __1 = null;
        return false;
    }

    private static bool GuardActionEnqueue(ActionQueueSynchronizer? __0, GameAction? __1, ref bool __result)
    {
        if (!IsJigsawAction(__1))
            return true;
        __result = false;
        return false;
    }

    private static bool IsJigsawNode(NMapPoint point) =>
        point != null && IsJigsawRun(MapPointRunStateField?.GetValue(point) as IRunState);

    private static bool IsJigsawAction(GameAction? action)
    {
        if (action?.GetType() is not { } type || type.FullName != ActionTypeName)
            return false;
        var property = type.GetProperty("Player", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        return property?.GetValue(action) is MegaCrit.Sts2.Core.Entities.Players.Player player && IsJigsawRun(player.RunState);
    }

    private static object? LedgerTable()
    {
        if (installedCrossroads == null)
            return null;
        return installedCrossroads
            .GetField("Ledgers", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?
            .GetValue(null);
    }

    private static void RemoveLedgerEntry(RunState run)
    {
        var table = LedgerTable();
        if (table == null)
            return;
        try
        {
            var remove = table.GetType().GetMethod("Remove", BindingFlags.Instance | BindingFlags.Public, null, [typeof(RunState)], null);
            remove?.Invoke(table, [run]);
        }
        catch (Exception error) { Console.Error.WriteLine($"Jigsaw Things ledger cleanup failed: {error}"); }
    }

    private static void PurgeJigsawLedgerEntries()
    {
        var table = LedgerTable();
        if (table is not IEnumerable entries)
            return;
        var keys = new List<RunState>();
        foreach (var entry in entries)
        {
            if (entry?.GetType().GetProperty("Key")?.GetValue(entry) is RunState key && IsJigsawRun(key))
                keys.Add(key);
        }
        foreach (var key in keys)
            RemoveLedgerEntry(key);
    }

    private static ConditionalWeakTable<SerializableRun, SerializableModifier>? SerializedLedgerTable()
    {
        if (installedCrossroads == null)
            return null;
        return installedCrossroads
            .GetField("SerializedLedgers", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?
            .GetValue(null) as ConditionalWeakTable<SerializableRun, SerializableModifier>;
    }

    private static void RemoveSerializedLedgerEntry(SerializableRun save) =>
        SerializedLedgerTable()?.Remove(save);

    private static void PurgeJigsawSerializedLedgerEntries()
    {
        if (SerializedLedgerTable() is not { } table)
            return;
        var keys = ((IEnumerable<KeyValuePair<SerializableRun, SerializableModifier>>)table)
            .Select(pair => pair.Key)
            .Where(IsJigsawSave)
            .ToArray();
        foreach (var key in keys)
            table.Remove(key);
    }
}

#if !STS2_PUBLIC
// Native save seams strip a legacy THINGS_CROSSROADS modifier for Jigsaw saves
// even if the optional mod already extracted or re-injected it. Non-Jigsaw
// saves keep their crossroad ledger untouched.
[HarmonyPatch(typeof(RunManager), nameof(RunManager.ToSave), [typeof(AbstractRoom)])]
internal static class JigsawStripCrossroadsToSave
{
    [HarmonyPriority(Priority.Last)]
    private static void Postfix(SerializableRun __result)
    {
        if (JigsawNativeSession.SaveSession is { Map: not null } || JigsawThingsCrossroads.IsJigsawSave(__result))
            JigsawThingsCrossroads.SanitizeJigsawSave(__result);
    }
}

[HarmonyPatch(typeof(RunSaveManager), nameof(RunSaveManager.SaveRun), [typeof(SerializableRun), typeof(bool)])]
internal static class JigsawStripCrossroadsSaveRun
{
    [HarmonyPriority(Priority.First)]
    private static void Prefix(SerializableRun __0)
    {
        if (JigsawThingsCrossroads.IsJigsawSave(__0))
            JigsawThingsCrossroads.SanitizeJigsawSave(__0);
    }
}

[HarmonyPatch(typeof(SerializableRun), nameof(SerializableRun.Serialize), [typeof(PacketWriter)])]
internal static class JigsawStripCrossroadsSerialize
{
    [HarmonyPriority(Priority.First)]
    private static void Prefix(SerializableRun __instance)
    {
        if (JigsawThingsCrossroads.IsJigsawSave(__instance))
            JigsawThingsCrossroads.SanitizeJigsawSave(__instance);
    }
}

[HarmonyPatch(typeof(RunManager), nameof(RunManager.CanonicalizeSave), [typeof(SerializableRun), typeof(ulong)])]
internal static class JigsawStripCrossroadsCanonical
{
    [HarmonyPriority(Priority.Last)]
    private static void Postfix(SerializableRun __result)
    {
        if (JigsawThingsCrossroads.IsJigsawSave(__result))
            JigsawThingsCrossroads.SanitizeJigsawSave(__result);
    }
}

[HarmonyPatch(typeof(SerializableRun), nameof(SerializableRun.Anonymized))]
internal static class JigsawStripCrossroadsAnonymized
{
    [HarmonyPriority(Priority.Last)]
    private static void Postfix(SerializableRun __instance, SerializableRun __result)
    {
        if (JigsawThingsCrossroads.IsJigsawSave(__instance) || JigsawThingsCrossroads.IsJigsawSave(__result))
            JigsawThingsCrossroads.SanitizeJigsawSave(__result);
    }
}
#endif
