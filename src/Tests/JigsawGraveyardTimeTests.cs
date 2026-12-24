using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using AllMatters.Jigsaw;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

internal static class JigsawGraveyardTimeTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        if (Environment.GetEnvironmentVariable("ALLMATTERS_GRAVEYARD_DLL") is { Length: > 0 } path)
            yield return ("Jigsaw Graveyard clock pending shop, failed tail, shared confirmation and rest history", () => Run(path));
    }

    private static void Check(bool condition, string message) => NativeEventTests.Check(condition, message);
    private static void Ok(JigsawResult result) => Check(result.Success, result.Reason);

    private static Task Run(string path)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.ChangeExtension(path, ".json")));
        var assembly = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!.LoadFromAssemblyPath(Path.GetFullPath(path));
        Console.WriteLine($"Graveyard {manifest.RootElement.GetProperty("version").GetString()} loaded from {assembly.Location}");
        var clock = assembly.GetType("Graveyard.Core.GraveyardTimeOfDay", true)!;
        var start = AccessTools.Field(clock, "StartOverride");
        var before = start.GetValue(null);
        // Supply only the actual act identity. The host has no Workshop model registry or scene assets.
        var act = (ActModel)RuntimeHelpers.GetUninitializedObject(assembly.GetType("Graveyard.Core.Acts.Graveyard", true)!);
        int Count(RunState native, string method) => (int)AccessTools.Method(clock, method).Invoke(null, [native])!;
        string Period(RunState native, string method) => (string)AccessTools.Method(clock, method).Invoke(null, [native])!;
        void Expect(RunState native, int rooms, string room, string map, int left)
        {
            var actual = (Count(native, "RoomsEntered"), Period(native, "ForRoom"), Period(native, "ForMap"), Count(native, "RoomsLeft"));
            Check(actual == (rooms, room, map, left), $"Expected {(rooms, room, map, left)}, observed {actual}.");
        }

        try
        {
            start.SetValue(null, "dusk");
            var map = JigsawRun.Create(75);
            Ok(map.ChooseEnd(1, EndChoice.Automatic));
            Ok(map.FinishAutomatic(map.AutomaticOperation!, JigsawAutomatic.Solve(map, 0)));
            Ok(map.CompleteAncient(1));
            Ok(map.Continue(1));
            foreach (var room in new[] { JigsawRoom.Rest, JigsawRoom.Shop })
            {
                var visit = map.BeginEnter(map.AvailableDestinations.First())!;
                Ok(map.ConfirmEnter(visit.Id));
                Ok(map.RecordResolvedRoom(visit.NodeId, room));
                Ok(map.CompleteRoom(visit.Id));
            }
            int shop = map.AvailableDestinations.Single(id => map.Visited.Contains(id));

            var native = Native();
            RunManager.Instance.SetUpTest(native, new NetSingleplayerGameService());
            JigsawSave retry;
            try
            {
                var acts = (IList<ActModel>)native.Acts;
                var vanilla = acts[0];
                acts[0] = act;
                JigsawCheckpoint.Capture(native, map);
                JigsawNativeSession.Restore(native);
                var session = JigsawNativeSession.Current!;
                map = session.Map!;
                Expect(native, 2, "dusk", "dusk", 1);
                var cancelled = map.BeginEnter(shop)!;
                Ok(map.AbandonEntry(cancelled.Id));
                Check(!map.ConfirmEnter(cancelled.Id).Success, "Cancelled callbacks must be stale.");
                Expect(native, 2, "dusk", "dusk", 1);
                var pending = map.BeginEnter(shop)!;
                retry = map.CreateSave();
                AppendShop(native);
                Expect(native, 2, "dusk", "dusk", 1);
                Ok(session.AcceptEntryFailure(1));
                Check(!session.ConfirmSharedEntry().Success && map.PendingEntry == pending, "Failed entry remains retryable.");
                Expect(native, 2, "dusk", "dusk", 1);
                acts[0] = vanilla;
                Expect(native, 3, "dusk", "night", 3);
                acts[0] = act;
                session.Close();
                Expect(native, 3, "dusk", "night", 3);
                acts[0] = vanilla;
            }
            finally { RunManager.Instance.CleanUp(false); }

            MegaCrit.Sts2.Core.Multiplayer.Serialization.MessageTypes.Initialize();
#if STS2_PUBLIC
            var host = new NetHostGameService();
#else
            var host = new NetHostGameService(PeerVersionInfo.LocalDefault());
#endif
            using var socket = new System.Net.Sockets.UdpClient(0);
            ushort port = (ushort)((System.Net.IPEndPoint)socket.Client.LocalEndPoint!).Port;
            socket.Close();
            Check(!host.StartENetHost(port, 1).HasValue, "Start the native ENet host.");
            try
            {
                native = Native();
                RunManager.Instance.SetUpTest(native, host);
                var acts = (IList<ActModel>)native.Acts;
                var vanilla = acts[0];
                acts[0] = act;
                JigsawCheckpoint.Capture(native, JigsawRun.Restore(retry));
                JigsawNativeSession.Restore(native);
                var session = JigsawNativeSession.Current!;
                map = session.Map!;
                AppendShop(native);
                native.PushRoom(new MerchantRoom());
                session.ConfirmRestoredEntry();
                Check(session.NativeEntryWasReady, "The restored native shop reports readiness before shared confirmation.");
                Expect(native, 2, "dusk", "dusk", 1);
                Ok(session.AcceptEntryReady(host.NetId));
                Expect(native, 2, "dusk", "dusk", 1);
                Ok(session.ConfirmSharedEntry());
                Check(!session.ConfirmSharedEntry().Success, "Duplicate shared confirmation cannot count twice.");
                Expect(native, 3, "dusk", "night", 3);
                JigsawNativeSession.Restore(native);
                map = session.Map!;
                Expect(native, 3, "dusk", "night", 3);
                Ok(map.CompleteRoom(retry.NextEntry));
                native.PopCurrentRoom();
                var next = map.BeginEnter(map.AvailableDestinations.First(id => id != shop))!;
                native.AddVisitedMapCoord(new MapCoord(0, 3));
                native.AppendToMapPointHistory(MapPointType.Monster, RoomType.Monster, null);
                native.PushRoom(new CombatRoom(HeadlessTestSetup.Combat(native)));
                Expect(native, 3, "night", "night", 3);
                Ok(map.ConfirmEnter(next.Id));
                Expect(native, 4, "night", "night", 2);
                Ok(map.CompleteRoom(next.Id));
                native.PopCurrentRoom();
                Check(map.BeginEnter(map.AvailableDestinations.First(id => id != shop)) != null, "Prepare an unvisited room.");
                var first = native.MapPointHistory[0][1];
                Check(Count(native, "Rests") == 0, "An unused rest site does not advance time.");
                first.GetEntry(1).RestSiteChoices.Add("HEAL");
                first.PlayerStats.Add(new() { PlayerId = 2, RestSiteChoices = ["HEAL"] });
                Check(Count(native, "Rests") == 1, "Two HEAL choices in one room give one rest.");
                native.AppendToMapPointHistory(MapPointType.RestSite, RoomType.RestSite, null);
                Check(Count(native, "Rests") == 1, "An unconfirmed native tail cannot displace the first rest.");
                native.CurrentMapPointHistoryEntry!.GetEntry(1).RestSiteChoices.Add("HEAL");
                Check(Count(native, "Rests") == 1, "An unconfirmed HEAL cannot displace or add to the first rest.");
                Expect(native, 4, "afternoon", "afternoon", 2);
                acts[0] = vanilla;
            }
            finally
            {
                RunManager.Instance.CleanUp(false);
                if (host.IsConnected) host.Disconnect(NetError.Quit);
            }
        }
        finally { start.SetValue(null, before); }
        return Task.CompletedTask;
    }

    private static RunState Native()
    {
        var native = RunState.CreateForTest([Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1)],
            acts: [ModelDb.Act<Overgrowth>()], seed: "GY_CLOCK");
        native.AppendToMapPointHistory(MapPointType.Ancient, RoomType.Event, null);
        native.AddVisitedMapCoord(new MapCoord(0, 0));
        native.AppendToMapPointHistory(MapPointType.RestSite, RoomType.RestSite, null);
        native.AddVisitedMapCoord(new MapCoord(0, 1));
        native.AppendToMapPointHistory(MapPointType.Shop, RoomType.Shop, null);
        return native;
    }

    private static void AppendShop(RunState native)
    {
        native.AddVisitedMapCoord(new MapCoord(0, 2));
        native.AppendToMapPointHistory(MapPointType.Shop, RoomType.Shop, null);
    }
}
