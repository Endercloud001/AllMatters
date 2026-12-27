using MegaCrit.Sts2.Core.Models.Modifiers;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;
using HarmonyLib;
using System.Reflection.Emit;

namespace AllMatters.Jigsaw;

internal static class JigsawCompatibility
{
    // Only the four optional map integrations are beta-only. Standard Jigsaw runs stay available.
    internal static bool MapModsEnabled =>
#if STS2_PUBLIC
        false;
#else
        true;
#endif

    internal static Type? MapModAct(IRunState run) =>
        MapModsEnabled ? run.Acts.ElementAtOrDefault(run.CurrentActIndex)?.GetType() : null;

    internal const string BetaMapMessage = "此拼图检查点包含仅 public-beta 支持的地图数据，请切回 public-beta 继续。";

    internal static bool RequiresBeta(JigsawSave map) =>
        map.IsJourneyAct || map.IsShameAct || map.SoulGates is { Length: > 0 } ||
        map.VaultZones is { Count: > 0 } || map.VipTreasureNodes != null || map.StaffPreviews is { Count: > 0 };

    internal static void RequireSupportedNewRun(RunState native)
    {
        if (native.Modifiers.Any(modifier => modifier is Flight))
            throw new InvalidOperationException("拼图模式不能与 Flight 组合。");
    }

    internal static void RequireSupportedCheckpoint(RunState native)
    {
        if (native.Modifiers.Any(modifier => modifier is Flight))
            throw new InvalidDataException("拼图检查点包含不支持的 Flight 组合，原存档未改写。");
    }
}

// Native canonicalization treats every exception as corrupt and renames both
// files. An unsupported combination is readable data: report it before that
// destructive catch, retaining native recovery for genuinely unreadable saves.
[HarmonyPatch(typeof(RunSaveManager), nameof(RunSaveManager.LoadAndCanonicalizeMultiplayerRunSave))]
internal static class JigsawLobbyCompatibility
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var nativeLoad = AccessTools.Method(typeof(RunSaveManager), nameof(RunSaveManager.LoadMultiplayerRunSave));
        var calls = code.Where(instruction => instruction.Calls(nativeLoad)).ToArray();
        if (calls.Length != 1)
            throw new InvalidOperationException($"RunSaveManager.LoadAndCanonicalizeMultiplayerRunSave: expected one native load, found {calls.Length}.");
        calls[0].opcode = OpCodes.Call;
        calls[0].operand = AccessTools.Method(typeof(JigsawLobbyCompatibility), nameof(LoadSupported));
        return code;
    }

    private static ReadSaveResult<SerializableRun> LoadSupported(RunSaveManager manager)
    {
        var loaded = manager.LoadMultiplayerRunSave();
        if (loaded is not { Success: true, SaveData: { } save } || !JigsawSaveSource.IsJigsaw(save))
            return loaded!;
        if (save.Modifiers.Any(modifier => modifier.Id == ModelDb.Modifier<Flight>().Id))
            return new(ReadSaveStatus.ValidationFailed, "拼图检查点包含不支持的 Flight 组合，原存档未改写。");
        if (!JigsawCompatibility.MapModsEnabled)
        {
            try
            {
                if (JigsawSaveSource.ReadMap(save) is { } map && JigsawCompatibility.RequiresBeta(map))
                    return new(ReadSaveStatus.ValidationFailed, JigsawCompatibility.BetaMapMessage);
            }
            // Leave unreadable documents to the native recovery path.
            catch (Exception error) when (error is System.Text.Json.JsonException or InvalidDataException) { return loaded; }
        }
        return loaded;
    }
}
