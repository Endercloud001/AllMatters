using System.Linq.Expressions;
using System.Reflection;
using System.Resources;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using AllMatters;
using AllMatters.Jigsaw;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;
using MegaCrit.Sts2.Core.Saves.Migrations;
using MegaCrit.Sts2.Core.Saves.Runs;
using MegaCrit.Sts2.Core.Saves.Test;
using MegaCrit.Sts2.Core.Unlocks;

internal static class JigsawThingsCrossroadsTests
{
    private const string CrossroadsTypeName = "STS2_Things.Map.Crossroads";
    private const string LedgerId = "THINGS_CROSSROADS";

    private static readonly string[] ModPatchClasses =
    [
        "CrossroadMapGeneratedHookPatch",
        "CrossroadUnknownIconPatch",
        "CrossroadMapPointHoverFloorPatch",
        "CrossroadHistoryLookupPatch",
        "CrossroadHistoryRecordPatch",
        "CrossroadHistoryHoverTipCreatePatch",
        "CrossroadFreeTravelPatch",
        "CrossroadRequestEnqueueGuardPatch",
        "CrossroadActionEnqueueStampPatch",
        "CrossroadSaveLoadPatches",
        "CrossroadFromSerializablePatch",
    ];

    internal static (string Name, Func<Task> Test) MissingModCase =>
        ("Jigsaw Things crossroads missing optional mod skips installation safely", MissingModSafe);

    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        yield return ("Jigsaw Things crossroads Enable and Restore purge pre-existing ledgers across acts",
            () => PurgePreExisting(EnsureThingsLoaded()));
        yield return ("Jigsaw Things crossroads blocks generation purchase enqueue history icon floor and travel",
            () => BlocksEveryEntry(EnsureThingsLoaded()));
        yield return ("Jigsaw Things crossroads legacy save record never revives or rewrites THINGS_CROSSROADS",
            () => LegacySave(EnsureThingsLoaded()));
        yield return ("Jigsaw Things crossroads non-Jigsaw control keeps ledger plan purchase and save IO",
            () => NonJigsawControl(EnsureThingsLoaded()));
        yield return ("Jigsaw Things crossroads keeps IsBlitz bargain rebate prices and unpatched audio handlers",
            () => PreservesOtherFeatures(EnsureThingsLoaded()));
    }

    private static string EnsureThingsLoaded()
    {
        string? configured = Environment.GetEnvironmentVariable("ALLMATTERS_THINGS_DLL");
        string path = string.IsNullOrWhiteSpace(configured)
            ? @"E:\SteamLibrary\steamapps\workshop\content\2868840\3747607944\STS2_Things.dll"
            : configured;
        if (!File.Exists(path))
            throw new FileNotFoundException(
                "STS2_Things.dll is required for Things crossroads tests; set ALLMATTERS_THINGS_DLL or install the Workshop mod.", path);
        return Path.GetFullPath(path);
    }

    private static Task MissingModSafe()
    {
        Check(JigsawHuntingJourney.FindType(CrossroadsTypeName) == null,
            "Without STS2_Things loaded the crossroads type resolves to null without throwing.");
        JigsawThingsCrossroads.Install();
        JigsawThingsCrossroads.Install(null);
        JigsawThingsCrossroads.Install(typeof(RunState));
        Check(JigsawThingsCrossroads.InstalledCrossroads == null,
            "Missing or unrelated crossroads types leave the optional-mod guard uninstalled.");
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var native = RunState.CreateForTest([player], acts: [ModelDb.Act<Overgrowth>()], seed: "THINGS_MISSING_135");
        var save = new SerializableRun();
        save.Modifiers.Add(new SerializableModifier { Id = new ModelId("MODIFIER", LedgerId) });
        JigsawThingsCrossroads.PrepareForJigsaw(native, save);
        Check(save.Modifiers.All(modifier => modifier.Id?.Entry != LedgerId),
            "A legacy serialized ledger id is stripped safely even when STS2_Things is absent.");
        Check(!JigsawThingsCrossroads.IsJigsawRun(native) && JigsawThingsCrossroads.InstalledCrossroads == null,
            "Preparing an ordinary run without STS2_Things never resolves or installs optional mod types.");
        return Task.CompletedTask;
    }

    private static Task PurgePreExisting(string path)
    {
        using var scope = ThingsScope.Load(path);
        foreach (int actIndex in new[] { 0, 1 })
        {
            var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
            var ledger = scope.NewLedger();
            var native = RunState.CreateForTest([player], acts: [ModelDb.Act<Overgrowth>(), ModelDb.Act<Hive>()],
                modifiers: [ledger], seed: "THINGS_PURGE_" + actIndex);
            native.CurrentActIndex = actIndex;
            RunManager.Instance.SetUpTest(native, new NetSingleplayerGameService());
            try
            {
                JigsawCheckpoint.Capture(native, JigsawRun.Create(135 + actIndex));
                scope.SeedLedger(native, ledger);
                Check(scope.LedgerTableHas(native), "The pre-session fixture holds a ledger in Crossroads.Ledgers.");
                JigsawNativeSession.Enable(native);
                Check(JigsawNativeSession.TryGet(native) != null, "The Jigsaw session enables.");
                Check(!scope.LedgerTableHas(native), "Enable removes a ledger created before the Jigsaw session.");
                Check(scope.Ledger(native) == null, "Jigsaw runs never expose a crossroads ledger.");
                Check(native.Modifiers.All(modifier => !scope.IsLedgerModel(modifier)),
                    "Enable removes ThingsCrossroads from RunState.Modifiers.");
                scope.Attach(native, scope.NewLedger());
                Check(!scope.LedgerTableHas(native) && scope.Ledger(native) == null,
                    "Attach cannot recreate a ledger for a Jigsaw run.");
                Check(!scope.CanPurchase(native), "Crossroad purchases are disabled in Jigsaw.");
                Check(!scope.CanEnqueueNow(native, out var reason) && reason == "Stale",
                    $"Crossroad enqueue is rejected with Stale in Jigsaw; actual reason={reason}.");
                Check(!scope.TryComputeFloorNumber(native, new MapLocation(new MapCoord(0, 0), actIndex), out _),
                    "Jigsaw floor number resolution is disabled for every act.");
            }
            finally
            {
                JigsawNativeSession.TryGet(native)?.Close();
                RunManager.Instance.CleanUp(false);
            }
        }

        var restorePlayer = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var restoreLedger = scope.NewLedger();
        var restoredNative = RunState.CreateForTest([restorePlayer], acts: [ModelDb.Act<Overgrowth>(), ModelDb.Act<Hive>()],
            modifiers: [restoreLedger], seed: "THINGS_RESTORE_PURGE_135");
        RunManager.Instance.SetUpTest(restoredNative, new NetSingleplayerGameService());
        try
        {
            JigsawCheckpoint.Capture(restoredNative, JigsawRun.Create(138));
            scope.SeedLedger(restoredNative, restoreLedger);
            var serialized = scope.ToSerialized(restoreLedger);
            var save = new SerializableRun();
            save.Modifiers.Add(serialized);
            scope.SeedSerialized(save, serialized);
            Check(scope.SerializedTableHas(save), "The fixture holds a Crossroads.SerializedLedgers entry.");
            JigsawNativeSession.Restore(restoredNative, marked: true, checkpoint: save);
            Check(JigsawNativeSession.TryGet(restoredNative) != null, "Restore activates the Jigsaw session.");
            Check(!scope.LedgerTableHas(restoredNative) && scope.Ledger(restoredNative) == null,
                "Restore removes the pre-existing ledger and ledger table entry.");
            Check(restoredNative.Modifiers.All(modifier => !scope.IsLedgerModel(modifier)),
                "Restore removes ThingsCrossroads from native modifiers.");
            Check(!scope.SerializedTableHas(save) && save.Modifiers.All(modifier => !scope.IsLedgerSerialized(modifier)),
                "Restore removes Crossroads.SerializedLedgers residue and THINGS_CROSSROADS from the checkpoint.");
        }
        finally
        {
            JigsawNativeSession.TryGet(restoredNative)?.Close();
            RunManager.Instance.CleanUp(false);
        }
        return Task.CompletedTask;
    }

    private static async Task BlocksEveryEntry(string path)
    {
        using var scope = ThingsScope.Load(path);
        using var patches = new ModPatchScope(scope);
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var ledger = scope.NewLedger();
        var native = RunState.CreateForTest([player], acts: [ModelDb.Act<Overgrowth>(), ModelDb.Act<Hive>()],
            modifiers: [ledger], seed: "THINGS_BLOCKS_135");
        native.CurrentActIndex = 0;
        RunManager.Instance.SetUpTest(native, new NetSingleplayerGameService());
        try
        {
            RunManager.Instance.GenerateRooms();
            await RunManager.Instance.GenerateMap();
            JigsawCheckpoint.Capture(native, JigsawRun.Create(139));
            scope.SeedLedger(native, ledger);
            JigsawNativeSession.Enable(native);
            Check(JigsawThingsCrossroads.InstalledCrossroads != null,
                "Loading STS2_Things installs the crossroads guard patches.");
            CheckPatched(scope, "CrossroadUnknownIconPatch", "Prefix", typeof(NNormalMapPoint));
            CheckPatched(scope, "CrossroadHistoryLookupPatch", "Prefix");
            CheckPatched(scope, "CrossroadMapPointHoverFloorPatch", "Prefix");
            CheckPatched(scope, "CrossroadRequestEnqueueGuardPatch", "Prefix", typeof(ActionQueueSynchronizer), typeof(GameAction));
            CheckPatched(scope, "CrossroadActionEnqueueStampPatch", "Prefix", typeof(ActionQueueSynchronizer), typeof(GameAction), typeof(ulong));

            Check(scope.Ledger(native) == null && !scope.CanPurchase(native) &&
                !scope.CanEnqueueNow(native, out var reject) && reject == "Stale",
                "Jigsaw blocks the Ledger, CanPurchase and CanEnqueueNow seams.");

            // Map generation cannot create a plan or crossroad edges, even if a
            // stale ledger is still available in the ledger table.
            string beforeData = scope.LedgerData(ledger);
            int edgesBefore = CountEdges(native.Map);
            scope.SeedLedger(native, ledger);
            await Hook.AfterMapGenerated(native, native.Map, native.CurrentActIndex);
            Check(CountEdges(native.Map) == edgesBefore,
                "Map generation hooks cannot add crossroad edges in Jigsaw.");
            Check(scope.LedgerData(ledger) == beforeData,
                "Map generation hooks cannot write a crossroad plan in Jigsaw.");
            Check(scope.Ledger(native) == null, "The seeded ledger remains hidden from Jigsaw.");

            // Free travel never includes crossroad destinations.
            var point = native.Map.StartingMapPoint;
            var expectedTravel = point.Children.ToArray();
            var actualTravel = MapTravel.GetTravelablePointsFrom(native, point).ToArray();
            Check(actualTravel.Length == expectedTravel.Length && expectedTravel.All(actualTravel.Contains),
                "Opened crossroad edges never extend native travel in Jigsaw.");

            // History lookup/record and hover/icon takeovers stay native.
            native.AppendToMapPointHistory(MapPointType.Monster, RoomType.Monster, null);
            var historyEntry = native.MapPointHistory[0][0];
            var lookup = native.GetHistoryEntryFor(new MapLocation(new MapCoord(99, 0), 0));
            Check(ReferenceEquals(lookup, historyEntry),
                "Jigsaw history lookup keeps the native entry instead of the Things override.");
            native.AddVisitedMapCoord(new MapCoord(0, 0));
            Check(scope.LedgerData(ledger) == beforeData,
                "Recording a visited coordinate cannot mutate a crossroad plan in Jigsaw.");
            var icon = InvokeUnknownIconGuard(native);
            Check(!icon.RunOriginal && icon.ModPrefixResult,
                "Jigsaw skips the unknown-icon takeover prefix and lets UpdateIcon run.");
            var hover = InvokeHoverFloorGuard(native);
            Check(!hover.RunOriginal && hover.State == null,
                "Jigsaw skips the hover-floor takeover prefix without setting an override.");

            // Purchase stays stale without charging or adding a road.
            player.Gold = 500;
            var fingerprint = scope.Fingerprint(native.Map);
            var from = native.Map.StartingMapPoint.coord;
            native.AddVisitedMapCoord(from);
            int goldBefore = player.Gold;
            int edgesBeforePurchase = CountEdges(native.Map);
            string purchase = await scope.PurchaseAsync(native, player, native.CurrentActIndex, fingerprint, from,
                new MapCoord(from.col + 1, from.row + 1), scope.PriceForAct(native.CurrentActIndex));
            Check(purchase == "Stale", $"Jigsaw crossroad purchase must be stale; actual={purchase}.");
            Check(player.Gold == goldBefore && CountEdges(native.Map) == edgesBeforePurchase,
                "A rejected Jigsaw purchase cannot spend gold or add map edges.");

            // Unlock actions cannot pass the enqueue guards.
            var action = InvokeActionEnqueueGuard(scope, player);
            Check(!action.RunOriginal && !action.ModPrefixResult,
                "ThingsUnlockCrossroadAction is blocked before enqueue in Jigsaw.");
        }
        finally
        {
            JigsawNativeSession.TryGet(native)?.Close();
            RunManager.Instance.CleanUp(false);
        }
    }

    private static async Task LegacySave(string path)
    {
        using var scope = ThingsScope.Load(path);
        using var patches = new ModPatchScope(scope);
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var native = RunState.CreateForTest([player], acts: [ModelDb.Act<Overgrowth>(), ModelDb.Act<Hive>()],
            seed: "THINGS_LEGACY_135");
        RunManager.Instance.SetUpTest(native, new NetSingleplayerGameService());
        var io = new MockGodotFileIo("things-crossroads-legacy-135");
        var saves = new RunSaveManager(135, io, new MigrationManager(io), forceSynchronous: true);
        RunState? restored = null;
        try
        {
            RunManager.Instance.GenerateRooms();
            await RunManager.Instance.GenerateMap();
            JigsawCheckpoint.Capture(native, JigsawRun.Create(135));
            var legacy = RunManager.Instance.ToSave(null);
            var identity = ModelDb.Modifier<AllMattersJigsawMode>();
            if (!legacy.Modifiers.Any(modifier => modifier.Id == identity.Id))
                legacy.Modifiers.Add(identity.ToMutable().ToSerializable());
            JigsawSaveSource.CaptureDocument(legacy, native);
            var ledger = scope.NewLedger();
            legacy.Modifiers.Add(scope.ToSerialized(ledger));
            string legacyJson = SaveJson(legacy);
            Check(legacyJson.Contains(LedgerId, StringComparison.Ordinal),
                "The legacy fixture contains an old THINGS_CROSSROADS record.");
            string savePath = RunSaveManager.GetRunSavePath(135, "current_run.save");
            io.WriteFile(savePath, legacyJson);

            var loaded = saves.LoadRunSave();
            Check(loaded.Success && loaded.SaveData != null, "The legacy Jigsaw save loads through the native reader.");
            var legacySave = loaded.SaveData!;
            restored = RunState.FromSerializable(legacySave);
            Check(scope.Ledger(restored) == null && !scope.LedgerTableHas(restored),
                "Restoring a legacy Jigsaw save does not revive a crossroads ledger.");
            Check(restored.Modifiers.All(modifier => !scope.IsLedgerModel(modifier)),
                "Restored Jigsaw modifiers never contain ThingsCrossroads.");
            Check(legacySave.Modifiers.All(modifier => !scope.IsLedgerSerialized(modifier)) &&
                !scope.SerializedTableHas(legacySave),
                "Loading/restoring clears the legacy serialized record and its table residue.");

            // Even if an attached ledger and serialized record existed before
            // the restored session activates (e.g. created before our install),
            // Restore cleans them again.
            scope.SeedLedger(restored, scope.NewLedger());
            scope.SetNativeModifiers(restored, [scope.NewLedger()]);
            var staleSerialized = scope.ToSerialized(scope.NewLedger());
            legacySave.Modifiers.Add(staleSerialized);
            scope.SeedSerialized(legacySave, staleSerialized);
            JigsawNativeSession.Restore(restored, marked: true, checkpoint: legacySave);
            Check(!scope.LedgerTableHas(restored) && scope.Ledger(restored) == null,
                "Restore removes a ledger attached before the restored session is activated.");
            Check(restored.Modifiers.All(modifier => !scope.IsLedgerModel(modifier)) &&
                legacySave.Modifiers.All(modifier => !scope.IsLedgerSerialized(modifier)) &&
                !scope.SerializedTableHas(legacySave),
                "Restore clears the native modifier, checkpoint modifier and serialized table together.");

            RunManager.Instance.CleanUp(false);
            await RunManager.Instance.SetUpSavedSingleplayer(restored, legacySave);
            LocalContext.NetId = restored.Players[0].NetId;
            await RunManager.Instance.GenerateMap();
            await RunManager.Instance.LoadIntoLatestMapCoord(null);
            Check(JigsawNativeSession.TryGet(restored) != null, "The restored Jigsaw session activates.");

            var resaved = RunManager.Instance.ToSave(null);
            Check(resaved.Modifiers.All(modifier => !scope.IsLedgerSerialized(modifier)),
                "Re-saving a restored legacy Jigsaw run never contains THINGS_CROSSROADS.");
            Check(!scope.TryGetSerialized(resaved, out _),
                "Re-saving never registers a serialized crossroads ledger.");
            // Re-save is verified through the native save writer below.
            await saves.SaveRun(resaved, false);
            Check(io.ReadFile(savePath)?.Contains(LedgerId, StringComparison.Ordinal) != true,
                "The re-saved Jigsaw save file never writes THINGS_CROSSROADS.");
        }
        finally
        {
            JigsawNativeSession.TryGet(native)?.Close();
            if (restored != null)
                JigsawNativeSession.TryGet(restored)?.Close();
            RunManager.Instance.CleanUp(false);
        }
    }

    private static async Task NonJigsawControl(string path)
    {
        using var scope = ThingsScope.Load(path);
        using var patches = new ModPatchScope(scope);
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var ledger = scope.NewLedger();
        var native = RunState.CreateForTest([player], acts: [ModelDb.Act<Overgrowth>(), ModelDb.Act<Hive>()],
            seed: "THINGS_CONTROL_135");
        RunManager.Instance.SetUpTest(native, new NetSingleplayerGameService());
        var io = new MockGodotFileIo("things-crossroads-control-135");
        var saves = new RunSaveManager(136, io, new MigrationManager(io), forceSynchronous: true);
        try
        {
            RunManager.Instance.GenerateRooms();
            await RunManager.Instance.GenerateMap();
            CombatManager.Instance.Reset(true);
            scope.Attach(native, ledger);
            Check(scope.Ledger(native) != null && scope.LedgerTableHas(native),
                "Non-Jigsaw Attach and Ledger work normally.");
            Check(scope.CanPurchase(native), "Non-Jigsaw CanPurchase remains true.");
            scope.AllowCanEnqueueNow();
            Check(scope.CanEnqueueNow(native, out var enqueueReason) && enqueueReason == "None",
                $"Non-Jigsaw CanEnqueueNow remains allowed; actual reason={enqueueReason}.");

            native.AppendToMapPointHistory(MapPointType.Monster, RoomType.Monster, null);
            Check(native.GetHistoryEntryFor(new MapLocation(new MapCoord(99, 0), 0)) == null,
                "The Things history lookup override stays active outside Jigsaw.");
            var icon = InvokeUnknownIconGuard(native);
            Check(icon.RunOriginal, "The Things unknown-icon prefix stays active outside Jigsaw.");
            var hover = InvokeHoverFloorGuard(native);
            Check(hover.RunOriginal, "The Things hover-floor prefix stays active outside Jigsaw.");
            var actionGuard = InvokeActionEnqueueGuard(scope, player);
            Check(actionGuard.RunOriginal, "The Things enqueue guards stay active for ordinary runs.");

            string beforePlan = scope.LedgerData(ledger);
            await Hook.AfterMapGenerated(native, native.Map, native.CurrentActIndex);
            Check(scope.LedgerData(ledger) != beforePlan,
                "Non-Jigsaw map generation still creates and commits a crossroads plan.");
            var roads = scope.PlanRoads(native, ledger);
            Check(roads.Count > 0, "The non-Jigsaw generated plan contains at least one crossroad.");
            var road = roads.First(candidate => !candidate.IsOpen &&
                native.Map.GetPoint(candidate.A) != null && native.Map.GetPoint(candidate.B) != null &&
                !native.Map.GetPoint(candidate.A)!.Children.Contains(native.Map.GetPoint(candidate.B)) &&
                !native.Map.GetPoint(candidate.B)!.Children.Contains(native.Map.GetPoint(candidate.A)));
            player.Gold = 500;
            int price = scope.PriceForAct(native.CurrentActIndex);
            int goldBefore = player.Gold;
            int edgesBefore = CountEdges(native.Map);
            native.AddVisitedMapCoord(road.A);
            string purchase = await scope.PurchaseAsync(native, player, native.CurrentActIndex,
                scope.Fingerprint(native.Map), road.A, road.B, price);
            Check(purchase == "Purchased", $"Non-Jigsaw crossroad purchase still succeeds; actual={purchase}.");
            Check(player.Gold == goldBefore - price && CountEdges(native.Map) == edgesBefore + 1,
                "Non-Jigsaw purchase charges the price and opens the crossroad edge.");
            Check(scope.TryComputeFloorNumber(native, new MapLocation(road.A, native.CurrentActIndex), out var floor) && floor > 0,
                "Non-Jigsaw floor number resolution still works.");

            var save = RunManager.Instance.ToSave(null);
            Check(scope.TryGetSerialized(save, out var stored) && stored != null,
                "Non-Jigsaw ToSave still stores the serialized crossroad ledger.");
            await saves.SaveRun(save, false);
            string savePath = RunSaveManager.GetRunSavePath(136, "current_run.save");
            Check(io.ReadFile(savePath)?.Contains(LedgerId, StringComparison.Ordinal) == true,
                "Non-Jigsaw save files still contain THINGS_CROSSROADS.");
            var loaded = saves.LoadRunSave();
            Check(loaded.Success && loaded.SaveData != null, "The non-Jigsaw save loads normally.");
            var restored = RunState.FromSerializable(loaded.SaveData!);
            Check(scope.Ledger(restored) != null,
                "Non-Jigsaw restore attaches the saved crossroads ledger again.");
        }
        finally
        {
            scope.ResetOverrides();
            RunManager.Instance.CleanUp(false);
        }
    }

    private static Task PreservesOtherFeatures(string path)
    {
        using var scope = ThingsScope.Load(path);
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var native = RunState.CreateForTest([player], acts: [ModelDb.Act<Overgrowth>()], seed: "THINGS_MERCHANT_135");
        RunManager.Instance.SetUpTest(native, new NetSingleplayerGameService());
        try
        {
            JigsawCheckpoint.Capture(native, JigsawRun.Create(140));
            JigsawNativeSession.Restore(native);
            Check(JigsawNativeSession.TryGet(native) != null, "The Jigsaw session activates.");
            Check(JigsawThingsCrossroads.InstalledCrossroads != null, "The optional-mod guard is installed.");
            Check(!scope.IsBlitz(native),
                "Sts2VersionSeam.IsBlitz stays false for a Jigsaw Standard run so mod features are not disabled.");
#if !STS2_PUBLIC
            var blitzPlayer = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 2);
            var blitz = RunState.CreateForTest([blitzPlayer], acts: [ModelDb.Act<Overgrowth>()], gameMode: GameMode.Blitz,
                seed: "THINGS_BLITZ_135");
            Check(scope.IsBlitz(blitz),
                "Sts2VersionSeam.IsBlitz still recognizes a real Blitz run without global changes.");
#endif
            var isBlitz = AccessTools.Method(scope.SeamType, "IsBlitz", [typeof(IRunState)])!;
            var seamPatches = Harmony.GetPatchInfo(isBlitz);
            Check(seamPatches == null ||
                seamPatches.Owners.All(owner => owner != ModEntry.ModId && owner != ModEntry.ModId + ".ThingsCrossroads"),
                "AllMatters never patches Sts2VersionSeam.IsBlitz.");

            var entry = new MerchantCardRemovalEntry(player);
            Check(scope.ModifyMerchantPrice("STS2_Things.Modifiers.ThingsMerchantBargainPricePolicy", player, entry, 100m) == 100m,
                "Merchant bargain pricing keeps the base price without a negotiated override in Jigsaw.");
            scope.SetBargainPrice(entry, 60);
            try
            {
                Check(scope.ModifyMerchantPrice("STS2_Things.Modifiers.ThingsMerchantBargainPricePolicy", player, entry, 100m) == 60m,
                    "Merchant bargain pricing applies a real negotiated price in Jigsaw.");
            }
            finally
            {
                scope.ClearBargainPrice(entry);
            }
            var rebateEntry = new MerchantCardRemovalEntry(player);
            Check(scope.ModifyMerchantPrice("STS2_Things.Modifiers.ThingsMerchantRebatePricePolicy", player, rebateEntry, 100m) == 100m,
                "Merchant rebate pricing keeps the base price without an active discount in Jigsaw.");
            var room = new MerchantRoom();
            native.PushRoom(room);
            scope.ActivateRebateDiscount(native, room, player);
            Check(scope.ModifyMerchantPrice("STS2_Things.Modifiers.ThingsMerchantRebatePricePolicy", player, rebateEntry, 100m) == 50m,
                "Merchant rebate pricing halves a real active discount in Jigsaw.");
            Check(scope.ModMusicEnabled(), "Mod custom BGM policy stays enabled under Jigsaw.");

            var productionPatchedTypes = scope.AllMattersPatchedTypeNames();
            var patchedThingsTypes = productionPatchedTypes
                .Where(name => name.StartsWith("STS2_Things.", StringComparison.Ordinal))
                .ToArray();
            Check(patchedThingsTypes.Length > 0 &&
                patchedThingsTypes.All(name =>
                    name.StartsWith("STS2_Things.Map.Crossroads", StringComparison.Ordinal) ||
                    name.StartsWith("STS2_Things.Map.Crossroad", StringComparison.Ordinal)),
                "Crossroads guard patches stay on crossroads types and never touch merchant or music types: " +
                string.Join(",", patchedThingsTypes));
            foreach (string typeName in new[]
            {
                "STS2_Things.Modifiers.ThingsMerchantBargainPricePolicy",
                "STS2_Things.Modifiers.ThingsMerchantRebatePricePolicy",
                "STS2_Things.Features.MerchantBargain.MerchantBargainManager",
                "STS2_Things.Potions.ThingsMerchantsRebate",
                "STS2_Things.Audio.ModMusicPolicy",
                "STS2_Things.Audio.DepthsActMusicController",
                "STS2_Things.Audio.JourneyActMusicController",
            })
            {
                Check(scope.TypeExists(typeName), $"{typeName} exists in the loaded STS2_Things assembly.");
                Check(!productionPatchedTypes.Contains(typeName),
                    $"AllMatters never patches {typeName} for Jigsaw crossroads isolation.");
            }
        }
        finally
        {
            JigsawNativeSession.TryGet(native)?.Close();
            RunManager.Instance.CleanUp(false);
        }
        return Task.CompletedTask;
    }

    private static void CheckPatched(ThingsScope scope, string patchClass, string methodName, params Type[] parameters)
    {
        var type = scope.PatchType(patchClass);
        var method = parameters.Length == 0
            ? type.GetMethod(methodName, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            : AccessTools.Method(type, methodName, parameters);
        Check(method != null, $"{patchClass}.{methodName} exists on the loaded STS2_Things assembly.");
        var info = Harmony.GetPatchInfo(method!);
        Check(info != null && info.Owners.Contains(ModEntry.ModId + ".ThingsCrossroads"),
            $"AllMatters guards {patchClass}.{methodName}.");
    }

    private static int CountEdges(ActMap map) =>
        map.GetAllMapPoints().Sum(point => point.Children.Count);

    private static string SaveJson(SerializableRun save) =>
        (string)AccessTools.Method(typeof(JigsawSaveSource), "ToJson")!.Invoke(null, [save])!;

    private static (bool RunOriginal, bool ModPrefixResult) InvokeUnknownIconGuard(IRunState run)
    {
        var node = (NNormalMapPoint)RuntimeHelpers.GetUninitializedObject(typeof(NNormalMapPoint));
        AccessTools.Field(typeof(NMapPoint), "_runState")!.SetValue(node, run);
        object?[] arguments = [node, false];
        bool runOriginal = (bool)AccessTools.Method(typeof(JigsawThingsCrossroads), "UnknownIconGuard")!
            .Invoke(null, arguments)!;
        return (runOriginal, (bool)arguments[1]!);
    }

    private static (bool RunOriginal, int? State) InvokeHoverFloorGuard(IRunState run)
    {
        var node = (NNormalMapPoint)RuntimeHelpers.GetUninitializedObject(typeof(NNormalMapPoint));
        AccessTools.Field(typeof(NMapPoint), "_runState")!.SetValue(node, run);
        object?[] arguments = [node, null];
        bool runOriginal = (bool)AccessTools.Method(typeof(JigsawThingsCrossroads), "HoverFloorGuard")!
            .Invoke(null, arguments)!;
        int? state = arguments[1] is null ? null : Convert.ToInt32(arguments[1]);
        return (runOriginal, state);
    }

    private static (bool RunOriginal, bool ModPrefixResult) InvokeActionEnqueueGuard(ThingsScope scope, Player player)
    {
        var action = (GameAction)Activator.CreateInstance(scope.ActionType,
            [player, 0, 0UL, new MapCoord(0, 2), new MapCoord(1, 2), 50])!;
        object?[] arguments = [null!, action, true];
        bool runOriginal = (bool)AccessTools.Method(typeof(JigsawThingsCrossroads), "GuardActionEnqueue")!
            .Invoke(null, arguments)!;
        return (runOriginal, (bool)arguments[2]!);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    private readonly record struct RoadInfo(int Row, int Left, int Right, int FromColumn, bool IsOpen)
    {
        internal MapCoord A => new(Left, Row);
        internal MapCoord B => new(Right, Row);
    }

    private sealed class ModPatchScope : IDisposable
    {
        private readonly Harmony harmony = new("AllMatters.Tests.ThingsCrossroadsMod." + Guid.NewGuid().ToString("N"));

        internal ModPatchScope(ThingsScope scope)
        {
            foreach (string name in ModPatchClasses)
            {
                var type = scope.PatchType(name);
                harmony.CreateClassProcessor(type).Patch();
            }
        }

        public void Dispose() => harmony.UnpatchAll(harmony.Id);
    }

    private sealed class ThingsScope : IDisposable
    {
        private static readonly string[] InjectedTypes =
        [
            "STS2_Things.Modifiers.ThingsCrossroads",
        ];

        private readonly List<Type> injected = [];
        private bool disposed;

        internal Assembly Assembly { get; }
        internal Type Crossroads => Assembly.GetType(CrossroadsTypeName, true)!;
        internal Type CrossroadPlan => Assembly.GetType("STS2_Things.Map.CrossroadPlan", true)!;
        internal Type LedgerType => Assembly.GetType("STS2_Things.Modifiers.ThingsCrossroads", true)!;
        internal Type ActionType => Assembly.GetType("STS2_Things.Map.ThingsUnlockCrossroadAction", true)!;
        internal Type SeamType => Assembly.GetType("STS2_Things.Platform.Sts2VersionSeam", true)!;

        private ThingsScope(Assembly assembly) => Assembly = assembly;

        internal static ThingsScope Load(string path)
        {
            var context = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!;
            var assembly = context.Assemblies.FirstOrDefault(candidate => candidate.GetName().Name == "STS2_Things")
                ?? LoadImplementation(context, path);
            var scope = new ThingsScope(assembly);
            try
            {
                foreach (string name in InjectedTypes)
                {
                    var type = assembly.GetType(name, true)!;
                    if (!ModelDb.Contains(type))
                    {
                        ModelDb.Inject(type);
                        scope.injected.Add(type);
                    }
                }
                return scope;
            }
            catch
            {
                scope.Dispose();
                throw;
            }
        }

        private static Assembly LoadImplementation(AssemblyLoadContext context, string path)
        {
            var bootstrap = context.LoadFromAssemblyPath(Path.GetFullPath(path));
            using var stream = bootstrap.GetManifestResourceStream("STS2_Things.Implementations.v115.0.dll")
                ?? throw new MissingManifestResourceException(
                    "STS2_Things.dll must embed its v115.0 implementation assembly.");
            return context.LoadFromStream(stream);
        }

        internal Type PatchType(string name) => Assembly.GetType("STS2_Things.Map." + name, true)!;

        internal ModifierModel NewLedger()
        {
            var canonical = ModelDb.GetById<ModifierModel>(ModelDb.GetId(LedgerType));
            return canonical.ToMutable();
        }

        internal SerializableModifier ToSerialized(ModifierModel ledger) => ledger.ToSerializable();

        internal bool IsLedgerModel(ModifierModel modifier) =>
            modifier.GetType().FullName == "STS2_Things.Modifiers.ThingsCrossroads" ||
            IsLedgerSerializedId(modifier.Id);

        internal bool IsLedgerSerialized(SerializableModifier modifier) =>
            modifier?.Id != null && IsLedgerSerializedId(modifier.Id);

        private static bool IsLedgerSerializedId(ModelId? id) =>
            id != null && id.Category == "MODIFIER" && id.Entry == LedgerId;

        internal object? Ledger(RunState run) =>
            AccessTools.Method(Crossroads, "Ledger", [typeof(IRunState)])!.Invoke(null, [run]);

        internal void Attach(RunState run, ModifierModel ledger) =>
            AccessTools.Method(Crossroads, "Attach", [typeof(RunState), LedgerType])!.Invoke(null, [run, ledger]);

        internal void SetNativeModifiers(RunState run, ModifierModel[] modifiers) =>
            AccessTools.PropertySetter(typeof(RunState), nameof(RunState.Modifiers))!.Invoke(run, [modifiers]);

        internal void SeedLedger(RunState run, ModifierModel ledger)
        {
            var table = LedgerTable();
            var add = table.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .First(method => method.Name == "AddOrUpdate" && method.GetParameters().Length == 2 &&
                    method.GetParameters()[0].ParameterType == typeof(RunState));
            add.Invoke(table, [run, ledger]);
        }

        internal bool LedgerTableHas(RunState run)
        {
            var table = LedgerTable();
            var tryGet = table.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .First(method => method.Name == "TryGetValue" && method.GetParameters().Length == 2 &&
                    method.GetParameters()[0].ParameterType == typeof(RunState));
            object?[] arguments = [run, null];
            return (bool)tryGet.Invoke(table, arguments)!;
        }

        private object LedgerTable() =>
            AccessTools.Field(Crossroads, "Ledgers")!.GetValue(null)!;

        private ConditionalWeakTable<SerializableRun, SerializableModifier> SerializedTable() =>
            (ConditionalWeakTable<SerializableRun, SerializableModifier>)
            AccessTools.Field(Crossroads, "SerializedLedgers")!.GetValue(null)!;

        internal bool SerializedTableHas(SerializableRun save) =>
            SerializedTable().TryGetValue(save, out _);

        internal void SeedSerialized(SerializableRun save, SerializableModifier modifier) =>
            SerializedTable().AddOrUpdate(save, modifier);

        internal bool TryGetSerialized(SerializableRun save, out SerializableModifier? modifier)
        {
            var method = Crossroads.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .First(candidate => candidate.Name == "TryGetSerializedLedger" && candidate.GetParameters().Length == 2);
            object?[] arguments = [save, null];
            bool found = (bool)method.Invoke(null, arguments)!;
            modifier = arguments[1] as SerializableModifier;
            return found;
        }

        internal bool CanPurchase(RunState run) =>
            (bool)AccessTools.Method(Crossroads, "CanPurchase", [typeof(IRunState)])!.Invoke(null, [run])!;

        internal bool CanEnqueueNow(RunState run, out string reason)
        {
            var method = Crossroads.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .First(candidate => candidate.Name == "CanEnqueueNow" && candidate.GetParameters().Length == 2);
            var reasonType = method.GetParameters()[1].ParameterType.GetElementType()!;
            object?[] arguments = [run, Activator.CreateInstance(reasonType)];
            bool allowed = (bool)method.Invoke(null, arguments)!;
            reason = arguments[1]?.ToString() ?? string.Empty;
            return allowed;
        }

        internal void AllowCanEnqueueNow()
        {
            var reasonType = Assembly.GetType("STS2_Things.Map.CrossroadRejectReason", true)!;
            var nullable = typeof(Nullable<>).MakeGenericType(reasonType);
            var callbackType = typeof(Func<,>).MakeGenericType(typeof(IRunState), nullable);
            var parameter = Expression.Parameter(typeof(IRunState), "run");
            var none = Expression.Constant(Enum.Parse(reasonType, "None"), reasonType);
            var body = Expression.New(nullable.GetConstructor([reasonType])!, none);
            var callback = Expression.Lambda(callbackType, body, parameter).Compile();
            AccessTools.PropertySetter(Crossroads, "CanEnqueueNowOverride")!.Invoke(null, [callback]);
        }

        internal void ResetOverrides() =>
            AccessTools.Method(Crossroads, "ResetTestOverrides")!.Invoke(null, null);

        internal bool TryComputeFloorNumber(RunState run, MapLocation location, out int floor)
        {
            object?[] arguments = [run, location, 0];
            bool computed = (bool)AccessTools.Method(Crossroads, "TryComputeFloorNumber",
                [typeof(IRunState), typeof(MapLocation), typeof(int).MakeByRefType()])!.Invoke(null, arguments)!;
            floor = (int)arguments[2]!;
            return computed;
        }

        internal int PriceForAct(int act) =>
            (int)AccessTools.Method(CrossroadPlan, "PriceForAct", [typeof(int)])!.Invoke(null, [act])!;

        internal ulong Fingerprint(ActMap map) =>
            (ulong)AccessTools.Method(CrossroadPlan, "Fingerprint", [typeof(ActMap)])!.Invoke(null, [map])!;

        internal async Task<string> PurchaseAsync(RunState run, Player payer, int act, ulong fingerprint,
            MapCoord from, MapCoord to, int price)
        {
            var method = Crossroads.GetMethods(BindingFlags.Static | BindingFlags.Public)
                .First(candidate => candidate.Name == "Purchase" && candidate.GetParameters().Length == 6);
            var task = (Task)method.Invoke(null, [payer, act, fingerprint, from, to, price])!;
            await task;
            return task.GetType().GetProperty("Result")!.GetValue(task)!.ToString()!;
        }

        internal string LedgerData(ModifierModel ledger) =>
            ledger.GetType().GetProperty("Data")!.GetValue(ledger) as string ?? string.Empty;

        internal List<RoadInfo> PlanRoads(RunState run, ModifierModel ledger)
        {
            var ensure = ledger.GetType().GetMethod("EnsurePlan", [typeof(RunState), typeof(ActMap), typeof(int)])!;
            var plan = ensure.Invoke(ledger, [run, run.Map, run.CurrentActIndex]);
            var roads = new List<RoadInfo>();
            if (plan == null)
                return roads;
            var list = (System.Collections.IEnumerable)plan.GetType().GetProperty("Roads")!.GetValue(plan)!;
            foreach (var road in list)
            {
                int Property(string name) => (int)road.GetType().GetProperty(name)!.GetValue(road)!;
                bool IsOpen()
                {
                    if (Property("FromColumn") != -1)
                        return true;
                    var flag = road.GetType().GetProperty("IsOpen")!.GetValue(road);
                    return flag is bool value && value;
                }
                roads.Add(new RoadInfo(Property("Row"), Property("Left"), Property("Right"), Property("FromColumn"), IsOpen()));
            }
            return roads;
        }

        internal bool IsBlitz(RunState run) =>
            (bool)AccessTools.Method(SeamType, "IsBlitz", [typeof(IRunState)])!.Invoke(null, [run])!;

        internal decimal ModifyMerchantPrice(string typeName, Player player, MerchantEntry entry, decimal cost)
        {
            var type = Assembly.GetType(typeName, true)!;
            var instance = RuntimeHelpers.GetUninitializedObject(type);
            var method = type.GetMethod("ModifyMerchantPrice", [typeof(Player), typeof(MerchantEntry), typeof(decimal)])!;
            return (decimal)method.Invoke(instance, [player, entry, cost])!;
        }

        internal (object Table, Type OverrideType) BargainPriceTable()
        {
            var manager = Assembly.GetType("STS2_Things.Features.MerchantBargain.MerchantBargainManager", true)!;
            var field = manager.GetField("PriceOverrides", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new MissingFieldException(manager.FullName, "PriceOverrides");
            var table = field.GetValue(null)
                ?? throw new MissingFieldException(manager.FullName, "PriceOverrides");
            var overrideType = manager.GetNestedType("PriceOverride", BindingFlags.NonPublic)
                ?? throw new MissingMemberException(manager.FullName, "PriceOverride");
            return (table, overrideType);
        }

        internal void SetBargainPrice(MerchantEntry entry, int price)
        {
            var (table, overrideType) = BargainPriceTable();
            var value = RuntimeHelpers.GetUninitializedObject(overrideType);
            overrideType.GetField("<Price>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(value, price);
            overrideType.GetField("<NegotiatedUnderRebate>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(value, false);
            var add = table.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .First(method => method.Name == "AddOrUpdate" && method.GetParameters().Length == 2);
            add.Invoke(table, [entry, value]);
        }

        internal void ClearBargainPrice(MerchantEntry entry)
        {
            var (table, _) = BargainPriceTable();
            var remove = table.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .First(method => method.Name == "Remove" && method.GetParameters().Length == 1);
            remove.Invoke(table, [entry]);
        }

        internal void ActivateRebateDiscount(RunState run, MerchantRoom room, Player player)
        {
            var type = Assembly.GetType("STS2_Things.Modifiers.ThingsMerchantRebatePricePolicy", true)!;
            var method = type.GetMethod("ActivateDiscount", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new MissingMemberException(type.FullName, "ActivateDiscount");
            method.Invoke(null, [run, room, player]);
        }

        internal bool ModMusicEnabled()
        {
            var type = Assembly.GetType("STS2_Things.Audio.ModMusicPolicy", true)!;
            var getter = type.GetProperty("Enabled", BindingFlags.Static | BindingFlags.Public)?.GetGetMethod()
                ?? throw new MissingMemberException(type.FullName, "Enabled");
            return (bool)getter.Invoke(null, null)!;
        }

        internal bool TypeExists(string typeName) => Assembly.GetType(typeName, false) != null;

        internal string[] AllMattersPatchedTypeNames()
        {
            var productionOwners = new[] { ModEntry.ModId, ModEntry.ModId + ".ThingsCrossroads" };
            return Harmony.GetAllPatchedMethods()
                .Select(method => (method, info: Harmony.GetPatchInfo(method)))
                .Where(pair => pair.info != null && pair.info.Owners.Any(owner => productionOwners.Contains(owner)))
                .Select(pair => pair.method.DeclaringType?.FullName ?? string.Empty)
                .Distinct()
                .ToArray();
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            foreach (var type in injected)
                ModelDb.Remove(type);
            injected.Clear();
        }
    }
}
