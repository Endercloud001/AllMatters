using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Gold;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;

namespace AllMatters.Jigsaw;

internal sealed class JigsawVaultGates(RunState run, Func<Player, int> getLedgerHalfPoints,
    Action<Player, int> setLedgerHalfPoints, Func<Player, Task>? charge = null) : IJigsawSoulParty
{
    private const string Act = "TreasureVault.Core.Acts.TreasureVault";
    internal const int TollPrice = 20;
    private static readonly FieldInfo? mapRunStateField = AccessTools.Field(typeof(NMapScreen), "_runState");
    private static Type? installed;
    private static Array? emptyTolls;

    public JigsawGateKind GateKind => JigsawGateKind.VaultToll;

    internal static JigsawVaultGates? Bind(RunState native)
    {
        if (native.Acts.ElementAtOrDefault(native.CurrentActIndex)?.GetType() is not { FullName: Act } act)
            return null;
        Type Resolve(string name) => act.Assembly.GetType("TreasureVault." + name, true)!;
        MethodInfo Method(string type, string name, params Type[] args) =>
            Resolve(type).GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.ExactBinding, args)
            ?? throw new MissingMethodException(type, name);

        var getVaultState = Method("Core.VaultRunState", "Get", typeof(Player));
        var halfPoints = getVaultState.ReturnType.GetProperty("LedgerHalfPoints", BindingFlags.Public | BindingFlags.Instance)
            ?? throw new MissingMemberException("TreasureVault.Core.VaultRunState", "LedgerHalfPoints");
        if (halfPoints.PropertyType != typeof(int) || halfPoints.GetMethod == null || halfPoints.SetMethod == null)
            throw new MissingMemberException("TreasureVault.Core.VaultRunState", "LedgerHalfPoints");

        if (installed != act)
        {
            var tollEdgeType = Resolve("Events.TollEdge");
            var chargePatch = Method("Events.TollChargePatch", "Prefix", typeof(RunManager), typeof(MapCoord), typeof(Task).MakeByRefType());
            var travelablePatch = Method("Events.TollTravelablePatch", "Postfix", typeof(IRunState), typeof(MapPoint), typeof(IEnumerable<MapPoint>).MakeByRefType());
            var historyPatch = Method("Events.TollHistoryLookupPatch", "Postfix", typeof(RunState), typeof(MapLocation), typeof(MapPointHistoryEntry).MakeByRefType());
            var fixTravel = Method("Events.TollMapVisuals", "FixTravelability", typeof(NMapScreen));
            var refreshVisuals = Method("Events.TollMapVisuals", "Refresh", typeof(NMapScreen));
            var getPassages = Method("Events.TollPassages", "Get", typeof(IRunState));
            var getStand = Method("Events.TollPassages", "Stand", typeof(IRunState));

            var harmony = new Harmony(ModEntry.ModId + ".VaultGates");
            try
            {
                emptyTolls = Array.CreateInstance(tollEdgeType, 0);
                harmony.Patch(chargePatch, prefix: new HarmonyMethod(typeof(JigsawVaultGates), nameof(BypassCharge)));
                harmony.Patch(travelablePatch, prefix: new HarmonyMethod(typeof(JigsawVaultGates), nameof(SkipTravelable)));
                harmony.Patch(historyPatch, prefix: new HarmonyMethod(typeof(JigsawVaultGates), nameof(SkipHistory)));
                harmony.Patch(fixTravel, prefix: new HarmonyMethod(typeof(JigsawVaultGates), nameof(SkipMapVisual)));
                harmony.Patch(refreshVisuals, prefix: new HarmonyMethod(typeof(JigsawVaultGates), nameof(SkipMapVisual)));
                harmony.Patch(getPassages, prefix: new HarmonyMethod(typeof(JigsawVaultGates), nameof(SkipPassages)));
                harmony.Patch(getStand, prefix: new HarmonyMethod(typeof(JigsawVaultGates), nameof(SkipStand)));
                installed = act;
            }
            catch
            {
                emptyTolls = null;
                harmony.UnpatchAll(harmony.Id);
                throw;
            }
        }

        JigsawVaultZoneNative.Install(act);

        return new(
            native,
            player => (int)halfPoints.GetValue(getVaultState.Invoke(null, [player])!)!,
            (player, value) => halfPoints.SetValue(getVaultState.Invoke(null, [player])!, value));
    }

    private static bool Owns(IRunState? native) => native is RunState run &&
        run.Acts.ElementAtOrDefault(run.CurrentActIndex)?.GetType() == installed &&
        JigsawNativeSession.TryGet(run)?.Map?.SoulParty is JigsawVaultGates;

    private static RunState? MapRunState(NMapScreen? screen) =>
        screen == null ? null : mapRunStateField?.GetValue(screen) as RunState;

    // Skip TreasureVault's prefix while allowing RunManager.EnterMapCoord itself to proceed.
    private static bool BypassCharge(RunManager __0, ref bool __result)
    {
        if (!Owns(__0.DebugOnlyGetState()))
            return true;
        __result = true;
        return false;
    }

    private static bool SkipTravelable(IRunState __0) => !Owns(__0);
    private static bool SkipHistory(RunState __0) => !Owns(__0);
    private static bool SkipMapVisual(NMapScreen __0) => !Owns(MapRunState(__0));

    private static bool SkipPassages(IRunState __0, ref object __result)
    {
        if (!Owns(__0))
            return true;
        __result = emptyTolls!;
        return false;
    }

    private static bool SkipStand(IRunState __0, ref MapCoord? __result)
    {
        if (!Owns(__0))
            return true;
        __result = null;
        return false;
    }

    public bool CanPay() => run.Players.All(p => p.Gold >= TollPrice);

    internal static Task Charge(Player player) =>
        PlayerCmd.LoseGold(TollPrice, player, GoldLossType.Spent);

    public async Task<Action?> TryPay()
    {
        if (!CanPay())
            return null;
        var history = run.CurrentMapPointHistoryEntry;
        var before = run.Players.Select(p => (
            Player: p,
            Gold: p.Gold,
            Spent: history?.GetEntry(p.NetId).GoldSpent,
            HalfPoints: getLedgerHalfPoints(p))).ToArray();
        try
        {
            foreach (var record in before)
            {
                if (record.Player.Gold < TollPrice)
                    throw new InvalidOperationException("Gold balance changed during entry.");
                await (charge ?? Charge)(record.Player);
                setLedgerHalfPoints(record.Player, record.HalfPoints + 1);
            }
            return Undo;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Jigsaw Vault toll payment reverted: {error}");
            Undo();
            return null;
        }

        // Restore visible gold, history and ledger immediately. Retry/abandon
        // reload the entire pre-entry checkpoint, including RNG and relics.
        void Undo()
        {
            foreach (var (player, gold, spent, halfPoints) in before)
            {
                if (player.Gold != gold)
                    player.Gold = gold;
                if (spent is { } previous)
                    history!.GetEntry(player.NetId).GoldSpent = previous;
                if (getLedgerHalfPoints(player) != halfPoints)
                    setLedgerHalfPoints(player, halfPoints);
            }
        }
    }
}

