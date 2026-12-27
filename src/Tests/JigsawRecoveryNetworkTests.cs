using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using AllMatters.Jigsaw;
using AllMatters.Jigsaw.Presentation;
using Godot;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.TestSupport;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Transport.ENet;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;
using MegaCrit.Sts2.Core.Saves.Migrations;
using MegaCrit.Sts2.Core.Saves.Test;
using MegaCrit.Sts2.Core.Unlocks;
using Environment = System.Environment;

// The listener replaces NGame's scene ownership only. The load lobby, packet,
// canonicalization, setup, logical restoration and production screen remain real.
internal static class JigsawRecoveryNetworkTests
{
    private static MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen? merchantMapScreen;
    private static bool MerchantMapInstance(ref MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen __result)
    { __result = merchantMapScreen!; return false; }
    private sealed class CancelRemovalSelector : ICardSelector
    {
        internal TaskCompletionSource<IEnumerable<CardModel>> Selection = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Started;
        internal CardModel? Choice;
        internal void Reset() { Selection = new(TaskCreationOptions.RunContinuationsAsynchronously); Started = false; Choice = null; }
        public Task<IEnumerable<CardModel>> GetSelectedCards(IEnumerable<CardModel> options, int minSelect, int maxSelect) =>
            Select(options);
        private Task<IEnumerable<CardModel>> Select(IEnumerable<CardModel> options)
        {
            Choice = options.First();
            Started = true;
            return Selection.Task;
        }
        public CardRewardSelection GetSelectedCardReward(IReadOnlyList<CardCreationResult> options,
            IReadOnlyList<CardRewardAlternative> alternatives) => throw new InvalidOperationException("Unexpected reward selection.");
    }

    private static TaskCompletionSource<bool>? canceledRemovalCompletion;
    private static void ObserveCanceledRemoval(ulong owner, Task<bool> __result)
    {
        if (owner == 2 && canceledRemovalCompletion is { } completion)
            _ = CompleteCanceledRemoval(__result, completion);
    }
    private static async Task CompleteCanceledRemoval(Task<bool> removal, TaskCompletionSource<bool> completion)
    {
        try { completion.TrySetResult(await removal); }
        catch (Exception error) { completion.TrySetException(error); }
    }

    private const string Prefix = "Jigsaw recovery native load lobby";
    private static bool SkipProfilePersistence() => false;
    private static Task LeaveReloadedRewardsUnclaimed(RewardsSet rewards)
    {
        rewards.ThrowInTestIfRewardsNotTaken = false;
        return Task.CompletedTask;
    }
    private static JsonNode InventoryDocument(object player)
    {
        var original = JsonNode.Parse(JsonSerializer.Serialize(player))!;
        var inventory = new JsonObject();
        foreach (string field in new[] { "net_id", "current_hp", "max_hp", "gold", "deck", "relics", "potions" })
            inventory[field] = original[field]?.DeepClone();
        return inventory;
    }
    private static TaskCompletionSource<bool>? slowRewardCompletion;
    private static bool slowRewardStarted;
    private static bool slowLocalReward;
    private static TaskCompletionSource? treasureRemoval;
    private static bool treasureRemovalStarted;
    private static void SuspendTreasureRemoval(CardModel card, ref Task __result)
    {
        if (card is MegaCrit.Sts2.Core.Models.Cards.SpoilsMap && card.Owner.NetId == 2 && treasureRemoval != null)
            __result = Wait(__result);
        static async Task Wait(Task original)
        {
            await original;
            treasureRemovalStarted = true;
            await treasureRemoval!.Task;
        }
    }
    private static void DelayCombatReward(Reward __instance, ref Task<bool> __result)
    {
        if (__instance.Player.NetId == 2 &&
            (RunManager.Instance.NetService.NetId == 2) == slowLocalReward)
            __result = Delay(__result);
        static async Task<bool> Delay(Task<bool> original)
        {
            bool result = await original;
            slowRewardStarted = true;
            await slowRewardCompletion!.Task;
            return result;
        }
    }
    public static readonly (string Name, Func<Task> Test)[] Cases =
        (from phase in new[] { "editing", "generating", "ancient", "exploring", "visited", "pending" }
         from roster in new[] { "all", "absent", "late", "leave" }
         select ($"{Prefix} {phase} {roster}", (Func<Task>)(() => Run(phase, roster))))
#if !STS2_PUBLIC
        .Concat(new[] { "entry-payment-reject", "entry-payment-throw" }.Select(phase => ($"{Prefix} {phase} absent", (Func<Task>)(() => Run(phase, "absent")))))
#endif
        .Concat(new[] { "shop-hunting", "shop-hunting-completed" }.Select(phase => ($"{Prefix} {phase} absent", (Func<Task>)(() => Run(phase, "absent")))))
        .Concat(new[] { "treasure-hunting" }.Select(phase => ($"{Prefix} {phase} absent", (Func<Task>)(() => Run(phase, "absent")))))
        .Concat(new[] { "deferred", "deferred-pending", "entry-retry", "entry-abandon", "entry-after", "entry-disconnect", "shop-lag", "shop-fault", "combat-exit", "combat-lag", "combat-local-lag", "combat-reload", "event-combat-lag", "event-holes-lag", "event-holes-reward", "event-holes-completed" }
            .Select(phase => ($"{Prefix} {phase} all", (Func<Task>)(() => Run(phase, "all"))))).ToArray();

    // These are existing native reward/failure paths, previously opt-in by environment.
    // Register each scenario so the full suite actually executes the specified inputs.
    public static readonly (string Name, Func<Task> Test)[] RewardCases =
    [
        ("Jigsaw recovery real rewards exclude the absent original owner", () => NativeRewardScenario("JIGSAW_ABSENT_ANCIENT")),
        ("Jigsaw recovery pending absent reward preserves the whole checkpoint", () => NativeRewardScenario("JIGSAW_PENDING_ANCIENT")),
        ("Jigsaw recovery faulted absent reward preserves the whole checkpoint", () => NativeRewardScenario("JIGSAW_PENDING_ANCIENT", "JIGSAW_PENDING_ANCIENT_FAULT")),
        ("Jigsaw recovery Host exit protects partial native rewards", () => NativeRewardScenario("JIGSAW_HOSTEXIT")),
        ("Jigsaw recovery Host exit rejects a late automatic worker", () => NativeRewardScenario("JIGSAW_HOSTEXIT_WORKER")),
        ("Jigsaw recovery native automatic failure keeps the accepted input", () => NativeRewardScenario("JIGSAW_AUTOMATIC_FAILURE")),
        ("Jigsaw recovery native disconnect recalculates the original consensus", () => NativeRewardScenario("JIGSAW_DISCONNECT_CONSENSUS"))
    ];

    private static async Task NativeRewardScenario(params string[] flags)
    {
        var previous = flags.ToDictionary(flag => flag, Environment.GetEnvironmentVariable);
        string directory = ProjectSettings.GlobalizePath("res://../../.local/batch3/reward-processes");
        Directory.CreateDirectory(directory);
        string? oldTemp = Environment.GetEnvironmentVariable("TEMP"), oldTmp = Environment.GetEnvironmentVariable("TMP");
        try
        {
            foreach (string flag in flags) Environment.SetEnvironmentVariable(flag, "1");
            Environment.SetEnvironmentVariable("TEMP", directory);
            Environment.SetEnvironmentVariable("TMP", directory);
            await JigsawNetworkTests.Run();
        }
        finally
        {
            foreach (var pair in previous) Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            Environment.SetEnvironmentVariable("TEMP", oldTemp);
            Environment.SetEnvironmentVariable("TMP", oldTmp);
        }
    }

    private sealed class LoadListener : ILoadRunLobbyListener
    {
        internal LoadRunLobby Lobby = null!;
        internal Task? Loading;
        internal RunState? Native;
        internal string? RestoredMap;
        internal bool AllowEntryFailure;
        internal Action<RunState>? PreparePayment;
        public void BeginRun() => Loading = Load();
        private async Task Load()
        {
            Native = RunState.FromSerializable(Lobby.Run);
            await RunManager.Instance.SetUpSavedMultiplayer(Native, Lobby);
            foreach (var original in Lobby.Run.Players)
                Require(JsonNode.DeepEquals(JsonNode.Parse(JsonSerializer.Serialize(original)), JsonNode.Parse(JsonSerializer.Serialize(Native.Players.Single(player => player.NetId == original.NetId).ToSerializable()))),
                    "Native setup restores the complete saved player before any resumed room consumes its RNG.");
            RestoredMap = JsonSerializer.Serialize(JigsawNativeSession.Current!.Map!.CreateSave());
            Require(JigsawCheckpoint.Slot.TryGet(Native, out var checkpoint) && checkpoint.Map != null, "Native load retains the complete source extension.");
            var expectedMap = checkpoint.Map! with { Players = Connected(Lobby).ToArray() };
            Require(JsonNode.DeepEquals(JsonNode.Parse(JsonSerializer.Serialize(expectedMap)), JsonNode.Parse(RestoredMap)), "Setup preserves every persisted map field; only this session's active roster changes.");
            RunManager.Instance.Launch();
            await RunManager.Instance.GenerateMap();
            PreparePayment?.Invoke(Native);
            bool resumesActiveEventCombat = Lobby.Run.PreFinishedRoom == null && checkpoint.EventCombat != null;
            var replayWriter = RunManager.Instance.CombatReplayWriter;
            if (resumesActiveEventCombat)
                replayWriter.IsEnabled = true;
            try { await RunManager.Instance.LoadIntoLatestMapCoord(Lobby.Run.PreFinishedRoom is { RoomType: RoomType.Monster or RoomType.Elite or RoomType.Boss } finished ? CombatRoom.FromSerializable(finished, Native) : null); }
            catch (Exception error) when (AllowEntryFailure && error is IOException or InvalidOperationException) { }
            if (resumesActiveEventCombat)
            {
                Require(replayWriter.IsRecordingReplay, "Each endpoint starts recording the restored event combat before handling combat checksums.");
                replayWriter.StopRecording();
                replayWriter.IsEnabled = false;
            }
        }
#if STS2_PUBLIC
        public void PlayerConnected(ulong playerId) { }
#else
        public void PlayerConnected(LoadRunLobbyPlayer player) { }
#endif
        public void RemotePlayerDisconnected(ulong playerId) { }
        public void PlayerReadyChanged(ulong playerId) { }
        public void LocalPlayerDisconnected(NetErrorInfo info) { }
        public Task<bool> ShouldAllowRunToBegin() => Task.FromResult(true);
    }

    private static IEnumerable<ulong> Connected(LoadRunLobby lobby) =>
#if STS2_PUBLIC
        lobby.ConnectedPlayerIds;
#else
        lobby.PlayerIds;
#endif

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static async Task<SerializableRun> Fixture(RunSaveManager saves, string phase)
    {
        // Native lobby packets encode run count in a bounded integer. Use a
        // normal representable value so full player comparisons across all
        // endpoints do not compare the test-only UnlockState.all sentinel.
        var unlocks = phase is "event-combat-lag" or "event-holes-lag" or "event-holes-reward" or "event-holes-completed" ? new UnlockState(
            MegaCrit.Sts2.Core.Timeline.EpochModel.AllEpochIds,
            ModelDb.AllEncounters.Select(encounter => encounter.Id), 100) : UnlockState.all;
        var players = Enumerable.Range(1, 3).Select(id => Player.CreateForNewRun(
            ModelDb.Character<Ironclad>(), unlocks, (ulong)id)).ToArray();
        var native = phase is "event-holes-lag" or "event-holes-reward" or "event-holes-completed" ? JigsawHuntingHolesMultiownerTests.CreateFixtureRun(players) : RunState.CreateForTest(players: players, acts: phase is "shop-lag" or "treasure-hunting" ? new ActModel[] { ModelDb.Act<Overgrowth>(), ModelDb.Act<Hive>() } : [ModelDb.Act<Overgrowth>()], seed: "RECOVERY_81");
        RunManager.Instance.SetUpTest(native, new NetSingleplayerGameService());
        try
        {
            if (phase is "shop-lag" or "treasure-hunting") native.CurrentActIndex = 1;
            RunManager.Instance.GenerateRooms();
            await RunManager.Instance.GenerateMap();
            if (phase is "exploring" or "visited" or "pending" || phase.StartsWith("treasure-", StringComparison.Ordinal) || phase.StartsWith("combat-", StringComparison.Ordinal) || phase.StartsWith("deferred", StringComparison.Ordinal) || phase.StartsWith("shop-", StringComparison.Ordinal) || phase.StartsWith("entry-", StringComparison.Ordinal))
            {
                native.ExtraFields.StartedWithNeow = true;
                native.AppendToMapPointHistory(MegaCrit.Sts2.Core.Map.MapPointType.Ancient, RoomType.Event, null);
                native.AddVisitedMapCoord(native.Map.StartingMapPoint.coord);
            }
            foreach (var player in players)
            {
                MegaCrit.Sts2.Core.Commands.CardCmd.Upgrade(player.Deck.Cards[0]);
                player.AddRelicInternal(ModelDb.Relic<MegaCrit.Sts2.Core.Models.Relics.GoldenPearl>().ToMutable());
                await MegaCrit.Sts2.Core.Commands.PlayerCmd.GainGold((int)player.NetId * 17 + (phase.StartsWith("shop-", StringComparison.Ordinal) ? 1000 : 0), player);
                await MegaCrit.Sts2.Core.Commands.PotionCmd.TryToProcure<MegaCrit.Sts2.Core.Models.Potions.FirePotion>(player);
            }
            bool entryFault = phase.StartsWith("entry-", StringComparison.Ordinal);
            bool shop = phase.StartsWith("shop-", StringComparison.Ordinal);
            bool treasure = phase.StartsWith("treasure-", StringComparison.Ordinal);
            bool combatExit = phase.StartsWith("combat-", StringComparison.Ordinal);
            var map = entryFault || shop || treasure ? Enumerable.Range(0, 100).Select(seed => JigsawRun.Create(seed, players: players.Select(player => player.NetId)))
                .First(candidate => candidate.Pool[0].Nodes[0].Room == (shop ? JigsawRoom.Shop : phase == "entry-disconnect" ? JigsawRoom.Combat : JigsawRoom.Treasure)) : JigsawRun.Create(81, players: players.Select(player => player.NetId));
            if (phase.StartsWith("entry-payment-", StringComparison.Ordinal))
                map = JigsawSoulGateTests.PendingTreasure(players.Select(p => p.NetId).ToArray());
            else if (entryFault || shop || treasure)
            {
                Require(map.Take(1, 0).Success && map.Drop(1, new(3, 0)).Success && map.AddEdge(1, 0, 1).Success, "Failure fixture has a real reachable destination.");
                foreach (var player in players) Require(map.ChooseEnd(player.NetId, EndChoice.Manual).Success, "The fault fixture uses genuine manual consensus.");
                Require(map.Inspect().Success, "The fault fixture passes production validation.");
                if (treasure)
                {
                    var owner = players.Single(player => player.NetId == 2);
                    owner.Deck.AddInternal(native.CreateCard<MegaCrit.Sts2.Core.Models.Cards.SpoilsMap>(owner));
                    Require(!map.FinalizeSpoils(true, native.CurrentActIndex) && map.SpoilsNode == 1,
                        "The second-act fixture saves its sole logical marked chest before entry.");
                }
                foreach (var player in players) Require(map.CompleteAncient(player.NetId).Success, "Fault fixture owners have completed Ancient.");
                foreach (var player in players) Require(map.Continue(player.NetId).Success, "Fault fixture owners continue exploration.");
                if (phase is "shop-hunting" or "shop-hunting-completed") Require(map.SetRemainingSteps(1).Success, "Prepare the true last safe shop entry.");
                if (treasure) Require(map.SetRemainingSteps(0).Success, "The real treasure entry begins in hunting.");
                Require(map.BeginEnter(1) != null, "The checkpoint keeps its already chosen Treasure destination.");
            }
            else if (phase == "editing")
            {
                Require(map.Take(1, 0).Success && map.Drop(1, new(3, 0)).Success, "Editing fixture contains a real accepted placement.");
                Require(map.Take(2, 1).Success, "Editing fixture has a held piece that must be cleared in the new session.");
            }
            else
            {
                foreach (var player in players) Require(map.ChooseEnd(player.NetId, EndChoice.Automatic).Success, "Fixture authorizes automatic layout through the public API.");
                if (phase != "generating")
                {
                    Require(map.FinishAutomatic(map.AutomaticOperation!, JigsawAutomatic.Solve(map, 0)).Success, "Fixture uses an accepted production layout.");
                    if (phase != "ancient")
                    {
                        if (phase.StartsWith("deferred", StringComparison.Ordinal)) map.Disconnect(3);
                        foreach (ulong owner in map.ActivePlayers) Require(map.CompleteAncient(owner).Success, "Fixture completes the active owners' logical Ancient boundary.");
                        foreach (ulong owner in map.ActivePlayers) Require(map.Continue(owner).Success, "Fixture enters shared exploration.");
                        if (phase == "visited")
                        {
                            var entry = map.BeginEnter(map.AvailableDestinations.First())!;
                            Require(map.ConfirmEnter(entry.Id).Success && map.CompleteRoom(entry.Id).Success, "Visited fixture has one completed shared destination.");
                        }
                        if (combatExit) Require(map.BeginEnter(map.AvailableDestinations.First(node => map.ResolvedRoom(node) == JigsawRoom.Combat)) != null, "The checkpoint enters actual combat from an accepted production layout.");
                        if (phase is "pending" or "deferred-pending") Require(map.BeginEnter(map.AvailableDestinations.First()) != null, "Pending fixture already chose its destination.");
                    }
                }
            }
            JigsawCheckpoint.Capture(native, map);
            var save = RunManager.Instance.ToSave(null);
            save.Modifiers.Add(ModelDb.Modifier<AllMattersJigsawMode>().ToMutable().ToSerializable());
            JigsawSaveSource.CaptureDocument(save, native);
            await saves.SaveRun(save, true);
            var loaded = saves.LoadAndCanonicalizeMultiplayerRunSave(1);
            Require(loaded.Success && loaded.SaveData != null, "Native multiplayer canonicalization reads the complete fixture.");
            return loaded.SaveData!;
        }
        finally { RunManager.Instance.CleanUp(false); }
    }

    private static Process Launch(string role, string directory, string filter, ushort? port = null)
    {
        var start = new ProcessStartInfo(OS.GetExecutablePath())
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "--headless", "--path", ProjectSettings.GlobalizePath("res://"), "--", filter })
            start.ArgumentList.Add(argument);
        start.Environment["JIGSAW_RECOVERY_ROLE"] = role;
        start.Environment["JIGSAW_RECOVERY_DIR"] = directory;
        if (port != null) start.Environment["JIGSAW_RECOVERY_PORT"] = port.ToString();
        var process = Process.Start(start)!;
        TextWriter Writer(string extension) => TextWriter.Synchronized(new StreamWriter(new FileStream(
            Path.Combine(directory, role + extension), FileMode.Create, System.IO.FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true });
        var output = Writer(".log");
        var errors = Writer(".err");
        process.OutputDataReceived += (_, args) => { if (args.Data != null) output.WriteLine(args.Data); else output.Dispose(); };
        process.ErrorDataReceived += (_, args) => { if (args.Data != null) errors.WriteLine(args.Data); else errors.Dispose(); };
        process.BeginOutputReadLine(); process.BeginErrorReadLine();
        return process;
    }

    private static async Task Run(string phase, string roster)
    {
        string name = $"{Prefix} {phase} {roster}";
        string? role = Environment.GetEnvironmentVariable("JIGSAW_RECOVERY_ROLE");
        if (role == null)
        {
            string evidence = ProjectSettings.GlobalizePath("res://../../.local/batch3/recovery/" + phase + "-" + roster + "-" + Guid.NewGuid());
            Directory.CreateDirectory(evidence);
            using var process = Launch("host", evidence, name);
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(50)); }
            finally { if (!process.HasExited) process.Kill(true); }
            process.WaitForExit(); // Flush redirected asynchronous log callbacks before inspecting evidence.
            Console.WriteLine($"RECOVERY evidence={evidence} host exit={process.ExitCode}");
            Require(process.ExitCode == 0, "Native recovery Host failed; inspect " + evidence);
            foreach (string errorLog in Directory.EnumerateFiles(evidence, "*.err"))
                Require(!File.ReadLines(errorLog).Any(line => line.StartsWith("ERROR:", StringComparison.Ordinal) || line.StartsWith("FATAL:", StringComparison.Ordinal) || line.StartsWith("[ERROR]", StringComparison.Ordinal) || line.StartsWith("[FATAL]", StringComparison.Ordinal)),
                    "Native recovery endpoint reported an engine error; inspect " + errorLog);
            if (phase is "combat-reload" or "event-combat-lag" or "event-holes-lag" or "event-holes-reward" or "event-holes-completed")
            {
                string resumed = Path.Combine(evidence, "reloaded");
                Directory.CreateDirectory(resumed);
                File.Copy(Path.Combine(evidence, "combat-checkpoint.json"), Path.Combine(resumed, "combat-checkpoint.json"));
                if (phase is "event-combat-lag" or "event-holes-lag" or "event-holes-reward" or "event-holes-completed") File.Copy(Path.Combine(evidence, "event-opening.json"), Path.Combine(resumed, "event-opening.json"));
                using var reloaded = Launch("host", resumed, name);
                try { await reloaded.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(50)); }
                finally { if (!reloaded.HasExited) reloaded.Kill(true); }
                reloaded.WaitForExit();
                Console.WriteLine($"RECOVERY combat reload evidence={resumed} host exit={reloaded.ExitCode}");
                Require(reloaded.ExitCode == 0, "Native post-combat reload failed; inspect " + resumed);
                foreach (string errorLog in Directory.EnumerateFiles(resumed, "*.err"))
                    Require(!File.ReadLines(errorLog).Any(line => line.StartsWith("ERROR:", StringComparison.Ordinal) || line.StartsWith("FATAL:", StringComparison.Ordinal) || line.StartsWith("[ERROR]", StringComparison.Ordinal) || line.StartsWith("[FATAL]", StringComparison.Ordinal)),
                        "Reloaded combat endpoint reported an engine error; inspect " + errorLog);
            }
            if (phase == "event-holes-completed")
            {
                string completed = Path.Combine(evidence, "completed");
                Directory.CreateDirectory(completed);
                File.Copy(Path.Combine(evidence, "reloaded", "completed-checkpoint.json"), Path.Combine(completed, "completed-checkpoint.json"));
                File.Copy(Path.Combine(evidence, "reloaded", "completed-expected.json"), Path.Combine(completed, "completed-expected.json"));
                using var freshCompleted = Launch("host", completed, name);
                try { await freshCompleted.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(50)); }
                finally { if (!freshCompleted.HasExited) freshCompleted.Kill(true); }
                freshCompleted.WaitForExit();
                Console.WriteLine($"RECOVERY completed reload evidence={completed} host exit={freshCompleted.ExitCode}");
                Require(freshCompleted.ExitCode == 0, "Native completed Holes reload failed; inspect " + completed);
                foreach (string errorLog in Directory.EnumerateFiles(completed, "*.err"))
                    Require(!File.ReadLines(errorLog).Any(line => line.StartsWith("ERROR:", StringComparison.Ordinal) || line.StartsWith("FATAL:", StringComparison.Ordinal) || line.StartsWith("[ERROR]", StringComparison.Ordinal) || line.StartsWith("[FATAL]", StringComparison.Ordinal)),
                        "Completed Holes endpoint reported an engine error; inspect " + errorLog);
            }
            return;
        }
        MegaCrit.Sts2.Core.Multiplayer.Serialization.MessageTypes.Initialize();
        var tree = (SceneTree)Engine.GetMainLoop();
        var originalSize = tree.Root.Size;
        tree.Root.Size = new(1280, 720);
        string directory = Environment.GetEnvironmentVariable("JIGSAW_RECOVERY_DIR")!;
        bool completedReloaded = File.Exists(Path.Combine(directory, "completed-checkpoint.json"));
        bool combatReloaded = phase is "combat-reload" or "event-combat-lag" or "event-holes-lag" or "event-holes-reward" or "event-holes-completed" && File.Exists(Path.Combine(directory, "combat-checkpoint.json"));
        var previousRewardsSelector = RewardsSet.testSelector;
        if (combatReloaded || phase is "event-holes-reward" or "event-holes-completed") RewardsSet.testSelector = LeaveReloadedRewardsUnclaimed;
        var children = new List<Process>();
#if STS2_PUBLIC
        var host = role == "host" ? new NetHostGameService() : null;
        var client = role != "host" ? new NetClientGameService() : null;
#else
        var host = role == "host" ? new NetHostGameService(PeerVersionInfo.LocalDefault()) : null;
        var client = role != "host" ? new NetClientGameService(PeerVersionInfo.LocalDefault()) : null;
#endif
        INetGameService net = (INetGameService?)host ?? client!;
        async Task Until(Func<bool> predicate, string stage)
        {
            var timer = Stopwatch.StartNew();
            while (!predicate())
            {
                if (timer.Elapsed.TotalSeconds > 20)
                {
                    var executor = RunManager.Instance.ActionExecutor;
                    var state = JigsawNativeSession.Current?.Map;
                    throw new TimeoutException($"Recovery {role}: {stage}; paused={executor.IsPaused} running={executor.IsRunning} action={executor.CurrentlyRunningAction} recovery={JigsawNativeSession.Current?.EntryRecoveryTask?.Status} round={JigsawNativeSession.Current?.EntryRound} steps={state?.Steps} current={state?.CurrentNode} pending={state?.PendingEntry?.Id} completed={string.Join(',', state?.RoomCompletedPlayers ?? [])} votes={string.Join(',', state?.DestinationVotes.Select(pair => pair.Key + ":" + pair.Value) ?? [])}; evidence={directory}");
                }
                net.Update();
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            }
        }
        void Signal(string stage) => File.WriteAllText(Path.Combine(directory, role + "." + stage), "ready");
        bool Signaled(string peer, string stage) => File.Exists(Path.Combine(directory, peer + "." + stage));
        var listener = new LoadListener();
        bool entryFault = phase.StartsWith("entry-", StringComparison.Ordinal);
        listener.AllowEntryFailure = entryFault;
        bool payment = phase.StartsWith("entry-payment-", StringComparison.Ordinal);
        bool abandon = payment || phase == "entry-abandon";
        int expectedSteps = payment ? 6 : abandon ? 0 : 1;
        bool faultOwner = role == (phase == "entry-payment-throw" ? "host" : "2");
        var balances = new Dictionary<ulong, int>();
        var health = new Dictionary<ulong, int>();
        int readyAttempts = 0, failureAttempts = 0, damageCount = 0;
        if (payment)
            listener.PreparePayment = native =>
            {
                foreach (var player in native.Players)
                {
                    balances[player.NetId] = 3;
                    health[player.NetId] = player.Creature.CurrentHp;
                }
                var endpoint = JigsawNativeSession.Current!;
                endpoint.Map!.SoulParty = new JigsawGraveyardGates(native, _ => balances.Values.All(n => n >= 3),
                    p => balances[p.NetId], (p, amount) => (balances[p.NetId] -= amount) >= 0,
                    (id, amount) => balances[id] += amount, _ => { }, async player =>
                    {
                        player.Creature.SetCurrentHpInternal(health[player.NetId] - 10);
                        damageCount++;
                        if (damageCount == native.Players.Count)
                        {
                            Signal("debited");
                            await Until(() => Signaled("host", "debited") && Signaled("2", "debited"), "both replicas really pay before either submission fails");
                        }
                    });
                endpoint.EntryNoticeOverride = operation =>
                {
                    if (operation == JigsawEditorOperation.PaymentReady)
                    {
                        readyAttempts++;
                        if (faultOwner && phase == "entry-payment-throw")
                            throw new IOException("Injected payment submission exception.");
                    }
                    else if (operation == JigsawEditorOperation.EntryFailed)
                        failureAttempts++;
                    return faultOwner ? JigsawResult.Reject(JigsawFailure.StaleEntry) : null;
                };
            };
        if (entryFault && !payment && phase != "entry-disconnect" && role == "2")
        {
            JigsawEntryFailureHost.Fail = phase != "entry-after";
            JigsawEntryFailureHost.Late = phase == "entry-after";
        }
        void NativeReady() => Signal("native-ready");
        if (phase == "entry-disconnect")
        {
            RunManager.Instance.RoomEntered += NativeReady;
            if (role == "3")
                JigsawEntryFailureHost.Wrap = async original =>
                {
                    await original;
                    await Until(() => Signaled("host", "native-ready") && Signaled("2", "native-ready"), "both remaining endpoints report real native readiness before this endpoint leaves");
                    net.Disconnect(NetError.Quit);
                    await Until(() => Signaled("host", "entry-peer-left"), "the native Host acknowledges this endpoint's graceful departure before its process ends");
                    throw new IOException("Injected disconnection before RoomEntered, after the other two endpoints are ready.");
                };
        }
        JigsawScreen? screen = null;
        JigsawNativeMapUiHost? nativeUi = null;
        JigsawNativeMapUiHost? merchantUi = null;
        bool deferred = phase.StartsWith("deferred", StringComparison.Ordinal);
        bool unfinishedAncient = phase is "editing" or "generating" or "ancient";
        bool hunting = phase is "shop-hunting" or "shop-hunting-completed";
        bool treasure = phase.StartsWith("treasure-", StringComparison.Ordinal);
        bool shopLag = phase is "shop-lag" or "shop-hunting" or "shop-hunting-completed", shopFault = phase == "shop-fault";
        using var eventScope = deferred || unfinishedAncient || shopLag || shopFault || treasure || phase is "event-combat-lag" or "event-holes-lag" or "event-holes-reward" or "event-holes-completed" ? HeadlessCombatInProgress.EnterEvent() : null;
        using var atlases = HeadlessTestSetup.LoadAtlases("card_atlas", "relic_atlas", "ui_atlas");
        using var eventAtlas = phase is "event-combat-lag" or "event-holes-lag" or "event-holes-reward" or "event-holes-completed" ? HeadlessTestSetup.LoadAtlases("compressed") : null;
        var rewardHarmony = new HarmonyLib.Harmony("AllMatters.Tests.RecoveryDeferred");
        if (phase.StartsWith("combat-", StringComparison.Ordinal) || phase == "event-combat-lag")
        {
            // Own profile/replay persistence only; the real native victory, room,
            // action synchronizer, rewards, completion and map input still execute.
            foreach (var method in new[] {
                HarmonyLib.AccessTools.Method(typeof(RunManager), nameof(RunManager.WriteReplay)),
                HarmonyLib.AccessTools.Method(typeof(SaveManager), nameof(SaveManager.SaveProgressFile)),
                HarmonyLib.AccessTools.Method(typeof(SaveManager), nameof(SaveManager.UpdateProgressAfterCombatWon)) })
                rewardHarmony.Patch(method, prefix: new HarmonyLib.HarmonyMethod(typeof(JigsawRecoveryNetworkTests), nameof(SkipProfilePersistence)));
            if (phase is "combat-lag" or "combat-local-lag")
            {
                slowLocalReward = phase == "combat-local-lag";
                slowRewardStarted = false;
                slowRewardCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                rewardHarmony.Patch(HarmonyLib.AccessTools.Method(typeof(Reward), nameof(Reward.SelectUnsynchronized)),
                    postfix: new HarmonyLib.HarmonyMethod(typeof(JigsawRecoveryNetworkTests), nameof(DelayCombatReward)));
            }
        }
        if (hunting) rewardHarmony.Patch(HarmonyLib.AccessTools.Method(typeof(SaveManager), nameof(SaveManager.SaveProgressFile)), prefix: new HarmonyLib.HarmonyMethod(typeof(JigsawRecoveryNetworkTests), nameof(SkipProfilePersistence)));
        if (treasure)
        {
            treasureRemoval = new(TaskCreationOptions.RunContinuationsAsynchronously);
            treasureRemovalStarted = false;
            rewardHarmony.Patch(HarmonyLib.AccessTools.Method(typeof(MegaCrit.Sts2.Core.Hooks.Hook), nameof(MegaCrit.Sts2.Core.Hooks.Hook.BeforeCardRemoved)),
                postfix: new HarmonyLib.HarmonyMethod(typeof(JigsawRecoveryNetworkTests), nameof(SuspendTreasureRemoval)));
            rewardHarmony.Patch(HarmonyLib.AccessTools.Method(typeof(SaveManager), nameof(SaveManager.SaveProgressFile)), prefix: new HarmonyLib.HarmonyMethod(typeof(JigsawRecoveryNetworkTests), nameof(SkipProfilePersistence)));
        }
        if (shopFault)
        {
            canceledRemovalCompletion = null;
            rewardHarmony.Patch(HarmonyLib.AccessTools.Method(typeof(
#if STS2_PUBLIC
                JigsawNativeShopRemovalReceived
#else
                JigsawNativeShopPurchaseReceived
#endif
            ), "Track"),
                postfix: new HarmonyLib.HarmonyMethod(typeof(JigsawRecoveryNetworkTests), nameof(ObserveCanceledRemoval)));
        }
        if (deferred || unfinishedAncient)
            rewardHarmony.Patch(HarmonyLib.AccessTools.Method(typeof(EventSynchronizer), nameof(EventSynchronizer.BeginEvent)),
                prefix: new HarmonyLib.HarmonyMethod(typeof(JigsawNetworkTests), nameof(JigsawNetworkTests.ForceReward)));
        try
        {
            var io = new MockGodotFileIo("recovery-81-" + role);
            var saves = new RunSaveManager(81, io, new MigrationManager(io), forceSynchronous: true);
            JigsawNativeSaveHost.Save = room => saves.SaveRun(RunManager.Instance.ToSave(room), true);
            await using var holesReload = phase is "event-holes-lag" or "event-holes-reward" or "event-holes-completed" && (combatReloaded || completedReloaded)
                ? new JigsawHuntingHolesMultiownerTests.ReloadObservation(phase is "event-holes-reward" or "event-holes-completed") : null;
            if (host != null)
            {
                var save = completedReloaded ? JigsawSaveSource.Deserialize(File.ReadAllText(Path.Combine(directory, "completed-checkpoint.json"))) : combatReloaded ? JigsawSaveSource.Deserialize(File.ReadAllText(Path.Combine(directory, "combat-checkpoint.json"))) : await Fixture(saves, phase);
                using var socket = new System.Net.Sockets.UdpClient(0);
                ushort port = (ushort)((System.Net.IPEndPoint)socket.Client.LocalEndPoint!).Port;
                socket.Close();
                Require(!host.StartENetHost(port, 2).HasValue, "The actual ENet Host starts.");
                host.ClientConnected += id => host.SetPeerReadyForBroadcasting(id);
                listener.Lobby = new LoadRunLobby(net, listener, save);
                listener.Lobby.AddLocalHostPlayer();
                if (phase == "event-holes-completed")
                {
                    // Exercise a real connection order different from the
                    // saved original-player order on every completion round.
                    children.Add(Launch("3", directory, name, port));
                    await Until(() => Connected(listener.Lobby).SequenceEqual(new ulong[] { 1, 3 }),
                        "the host accepts owner three before starting owner two");
                    children.Add(Launch("2", directory, name, port));
                }
                else if (phase == "event-holes-lag")
                {
                    // A reloaded host must resolve the same active owners in a
                    // genuinely different lobby order. Pin the join order instead of
                    // leaving it to ENet connection races: the original round accepts
                    // 1,2,3 and the reloaded round accepts 1,3,2.
                    var joined = new List<ulong> { 1 };
                    foreach (string child in combatReloaded ? new[] { "3", "2" } : new[] { "2", "3" })
                    {
                        children.Add(Launch(child, directory, name, port));
                        joined.Add(ulong.Parse(child));
                        ulong[] prefix = joined.ToArray();
                        await Until(() => Connected(listener.Lobby).SequenceEqual(prefix),
                            "the host accepts each enabled owner in the pinned lobby order");
                    }
                }
                else
                    foreach (string child in roster == "absent" ? new[] { "2" } : new[] { "2", "3" })
                        children.Add(Launch(child, directory, name, port));
            }
            else
            {
                if (role == "3" && roster == "late") await Until(() => Signaled("host", "two-in-lobby"), "late original player waits for the two-player lobby");
                var transport = new ENetClient(client!);
                client!.Initialize(transport, PlatformType.None);
                net.RegisterMessageHandler<InitialGameInfoMessage>((_, _) => { }); // NGame normally consumes the native handshake's display metadata.
                var connect = transport.ConnectToHost(ulong.Parse(role), "127.0.0.1", ushort.Parse(Environment.GetEnvironmentVariable("JIGSAW_RECOVERY_PORT")!), CancellationToken.None);
                await Until(() => connect.IsCompleted, "native transport handshake");
                Require(!(await connect).HasValue, "Native transport connects.");
                await Until(() => client.IsConnected, "native authentication");
                net.RegisterMessageHandler<ClientLoadJoinResponseMessage>((message, _) => listener.Lobby = new LoadRunLobby(net, listener, message));
                net.SendMessage(new ClientLoadJoinRequestMessage());
            }
            await Until(() => listener.Lobby != null && Connected(listener.Lobby).Count() >= 2, "native load lobby receives full save and identities");
            if (host != null) Signal("two-in-lobby");
            int connectedCount = roster == "absent" ? 2 : 3;
            await Until(() => Connected(listener.Lobby).Count() == connectedCount, "expected original players join");
            if (host != null && phase == "event-holes-completed")
                Require(Connected(listener.Lobby).SequenceEqual(new ulong[] { 1, 3, 2 }),
                    "The completed-point host really loads the ordered 1,3,2 roster rather than the original 1,2,3 order.");
            Signal("joined");
            var originalRoles = connectedCount == 2 ? new[] { "host", "2" } : new[] { "host", "2", "3" };
            await Until(() => originalRoles.All(peer => Signaled(peer, "joined")), "all endpoints observe the same load lobby");
            if (roster == "leave")
            {
                if (role == "3")
                {
                    listener.Lobby.CleanUp(true);
                    Signal("left");
                    return;
                }
                await Until(() => Signaled("3", "left") && Connected(listener.Lobby).Count() == 2, "native disconnect removes only the current member");
            }
            ulong[] active = roster is "absent" or "leave" || phase == "entry-disconnect" ? [1, 2] : [1, 2, 3];
            var expected = listener.Lobby.Run;
            Require(expected.Players.Count == 3, "The native packet retains all three original inventories.");
            listener.Lobby.SetReady(true);
            await Until(() => listener.Loading?.IsCompleted == true, "native ready/start callback finishes real saved setup and room restoration");
            await listener.Loading!;
            if (phase == "entry-disconnect" && role == "3") return;
            var session = JigsawNativeSession.Current;
            if (phase == "entry-disconnect")
            {
                await Until(() => session?.Map?.ActivePlayers.Count == 2, "Host removes the departed original player from the current entry quorum");
                Require(listener.Native!.CurrentRoom is CombatRoom,
                    "The remaining peers confirm a real combat room while the third peer disconnects.");
                if (host != null) Signal("entry-peer-left");
            }
            Require(session?.Map != null && session.Map.ActivePlayers.Order().SequenceEqual(active), "The restored production map uses the actual load-lobby participants.");
            var map = session!.Map!;
            Require(map.OriginalPlayers.Order().SequenceEqual(new ulong[] { 1, 2, 3 }), "Absent original characters remain in the map.");
            if (phase is "exploring" or "visited")
                Require(listener.Native!.CurrentRoom is MapRoom && map.Phase == JigsawPhase.Exploring, "The production resume callback enters the completed exploration map.");
            if (phase == "editing") Require(map.Phase == JigsawPhase.Editing && map.Holdings.Count == 0 && map.Placements.Count == 1, "Editing keeps accepted placements and clears the former session's holdings.");
            if (phase is "generating" or "ancient") Require(map.Phase == JigsawPhase.Ancient && listener.Native!.CurrentRoom is EventRoom, "The production resume callback completes generation or reopens the unfinished Ancient.");
            if (phase == "pending") Require(map.Steps == 1 && map.PendingEntry == null && map.CurrentNode != null, "Native readiness confirms the already chosen pending destination exactly once.");
            foreach (var original in phase.StartsWith("shop-", StringComparison.Ordinal) || treasure || combatReloaded || completedReloaded ? [] : expected.Players)
                Require(JsonNode.DeepEquals(JsonNode.Parse(JsonSerializer.Serialize(original)), JsonNode.Parse(JsonSerializer.Serialize(listener.Native.Players.Single(player => player.NetId == original.NetId).ToSerializable()))), "Native load restores the complete player document, including upgraded cards, relics and potions.");
            if (deferred)
            {
                var completed = listener.Native!.Players.Where(player => player.NetId != 3)
                    .ToDictionary(player => player.NetId, player => JsonSerializer.Serialize(player.ToSerializable()));
                Require(map.HasDeferredAncient && session.BeforeAncient != null && listener.Native.CurrentRoom is EventRoom,
                    "A returning original owner enters native Ancient before exploration can continue.");
                Require(map.AvailableDestinations.Count == 0, "Outstanding native rewards block exploration.");
                RunManager.Instance.ActionExecutor.Unpause();
                using var selector = global::HeadlessNativeApi.UseSelector(new JigsawNetworkTests.LegalSelector());
                Signal("debt-ready");
                await Until(() => new[] { "host", "2", "3" }.All(peer => Signaled(peer, "debt-ready")), "all replicas enter deferred Ancient");
                if (net.NetId == 3)
                {
#if STS2_PUBLIC
                    const string reward = "PRECISE_SCISSORS";
#else
                    const string reward = "POMANDER";
#endif
                    int option = RunManager.Instance.EventSynchronizer.GetLocalEvent().CurrentOptions.ToList().FindIndex(item => item.Relic?.Id.Entry == reward);
                    Require(option >= 0, "The owing player receives a real native reward option.");
                    RunManager.Instance.EventSynchronizer.ChooseLocalOption(option);
                }
                await Until(() => session.AncientReady && session.BeforeAncient == null, "Host records the owing player's completed native option on every endpoint");
                await RunManager.Instance.EventSynchronizer.AwaitPendingOptionTasks();
                int? chosen = map.PendingEntry?.NodeId;
                var continuation = session.Continue();
                await Until(() => continuation.IsCompleted, "native pending-room continuation completes while transport is pumped");
                await continuation;
                await Until(() => session.DeferredAncient == null && (chosen == null ? listener.Native.CurrentRoom is MapRoom : map.CurrentNode == chosen), "every endpoint returns to its preserved exploration source");
                Require(completed.All(pair => JsonSerializer.Serialize(listener.Native.Players.Single(player => player.NetId == pair.Key).ToSerializable()) == pair.Value),
                    "Settling the returning owner never repeats completed owners' full native reward effects.");
                Require(map.Steps == (chosen == null ? 0 : 1) && map.FirstProgress == (chosen == null ? 0 : 1) && map.CurrentNode == chosen && map.PendingEntry == null &&
                    map.CreateSave().AncientCompleted.Order().SequenceEqual(new ulong[] { 1, 2, 3 }), "Deferred reward changes no exploration entry or progress.");
                listener.RestoredMap = JsonSerializer.Serialize(map.CreateSave());
            }
            HeadlessUiHost.EnsureInputActions();
            if (phase == "exploring")
            { nativeUi = new(); screen = await nativeUi.Open(session); }
            else
            { screen = session.CreateScreen(new MemoryJigsawTutorialProfile { Sentence = 6 }); await HeadlessUiHost.Mount(screen); }
            Require(screen.IsInsideTree() && screen.IsVisibleInTree(), "The actual production screen presents the recovered map.");
            if (phase is "exploring" or "visited") Require(map.AvailableDestinations.Count > 0, "Recovered exploration exposes the next decision.");
            File.WriteAllText(Path.Combine(directory, role + ".map.json"), listener.RestoredMap);
            Console.WriteLine($"RECOVERY restored role={role} original=3 active={active.Length} pool={map.Pool.Count} placements={map.Placements.Count} phase={map.Phase} steps={map.Steps}");
            Signal("restored");
            var remaining = active.Length == 2 ? new[] { "host", "2" } : new[] { "host", "2", "3" };
            await Until(() => remaining.All(peer => Signaled(peer, "restored")), "all production endpoints restore before Host exit");
            foreach (string peer in remaining)
                Require(JsonNode.DeepEquals(JsonNode.Parse(listener.RestoredMap!), JsonNode.Parse(File.ReadAllText(Path.Combine(directory, peer + ".map.json")))), "All endpoints have the same complete map, RNG, operation input and exploration document after native setup.");
            if (phase == "event-combat-lag")
                await JigsawCombatCheckpointTests.NetworkOwners(listener.Native!, saves, combatReloaded, directory, role,
                    Until, Signal, Signaled);
            if (completedReloaded)
                await JigsawHuntingHolesMultiownerTests.RestoredCompleted(listener.Native!, holesReload!, listener.RestoredMap!, directory, role, Until, Signal, Signaled);
            else if (phase is "event-holes-lag" or "event-holes-reward" or "event-holes-completed")
                await JigsawHuntingHolesMultiownerTests.NetworkOwners(listener.Native!, saves, combatReloaded, holesReload, phase is "event-holes-reward" or "event-holes-completed", phase == "event-holes-completed", listener.RestoredMap!, directory, role,
                    Until, Signal, Signaled);
            if (treasure)
            {
                var native = listener.Native!;
                Require(native.CurrentRoom is TreasureRoom && map.CurrentRoomHunted && map.Steps == 1,
                    "Both real endpoints enter the same authoritative hunted treasure root.");
                var room = (TreasureRoom)native.CurrentRoom!;
                var owner = native.Players.Single(player => player.NetId == 2);
                var quest = owner.Deck.Cards.OfType<MegaCrit.Sts2.Core.Models.Cards.SpoilsMap>().Single();
                var gold = native.Players.ToDictionary(player => player.NetId, player => player.Gold);
                var absent = JsonSerializer.Serialize(native.Players.Single(player => player.NetId == 3).ToSerializable());
                RunManager.Instance.ActionExecutor.Unpause();
                var descriptor = (STS2RitsuLib.Networking.ManagedActions.RitsuLibManagedNetActionDescriptor<JigsawEditorIntent>)HarmonyLib.AccessTools.Field(typeof(JigsawEditorAction), "descriptor").GetValue(null)!;
                void Complete(ulong player) => Require(STS2RitsuLib.Networking.ManagedActions.RitsuLibManagedNetActions.Request(RunManager.Instance, descriptor,
                    new JigsawEditorIntent(native.CurrentActIndex, JigsawEditorOperation.CompleteRoom,
                        Sequence: 100, EditRevision: map.EditRevision, CompletedOwner: player, EntryRevision: map.CreateSave().NextEntry)),
                    "The actual authenticated native action carries its owner's completion intent.");
                if (net.NetId == 2) Complete(2);
                for (int frame = 0; frame < 15; frame++) { net.Update(); await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame); }
                Require(map.RoomCompletedPlayers.Count == 0 && !JigsawNativeExploration.NativeFlowFinished(session, 2),
                    "Receiving an authenticated completion before its source starts does not complete an empty chest on either endpoint.");
                Signal("treasure-intent-waits");
                await Until(() => remaining.All(peer => Signaled(peer, "treasure-intent-waits")), "both endpoints wait before sending the real native chest message");
                var opening = room.DoNormalRewards();
                await Until(() => treasureRemovalStarted, "the native local or received chest source reaches actual Spoils removal");
                Require(map.RoomCompletedPlayers.Count == 0 && owner.Deck.Cards.Contains(quest),
                    "The actual received task holds room completion while its real card removal is suspended.");
                Signal("treasure-source-waits");
                await Until(() => remaining.All(peer => Signaled(peer, "treasure-source-waits")), "both endpoints observe the source suspended before releasing it");
                treasureRemoval!.SetResult();
                await Until(() => opening.IsCompleted && map.RoomCompletedPlayers.Contains(2UL), "the same pending native completion resumes after actual source tasks finish");
                await opening;
                if (net.NetId == 1) Complete(1);
                await Until(() => map.RoomCompletedPlayers.Count == 2, "both owners complete before destination ballots exist");
                Require(native.Players.All(player => player.Gold == gold[player.NetId] + (player.NetId == 2 ? 600 : 0)) && !owner.Deck.Cards.Contains(quest) &&
                    native.CurrentMapPointHistoryEntry!.GetEntry(2).CompletedQuests.Count(id => id == quest.Id) == 1,
                    "The marked quest pays only its owner, once, while hunting still suppresses ordinary gold.");
                Require(JsonSerializer.Serialize(native.Players.Single(player => player.NetId == 3).ToSerializable()) == absent,
                    "The absent original owner receives no invented native chest work.");
                await saves.SaveRun(RunManager.Instance.ToSave(null), true);
                var persisted = saves.LoadAndCanonicalizeMultiplayerRunSave(net.NetId);
                Require(persisted.Success && persisted.SaveData != null, "The real multiplayer IO path reloads the completed native point.");
                var restored = RunState.FromSerializable(persisted.SaveData!);
                Require(JigsawCheckpoint.Slot.TryGet(restored, out var point) && point.Map!.CurrentNode == null && point.Map.PendingEntry == null && point.Map.Completed.Contains(1) && point.Map.Steps == 1 &&
                    restored.Players.Single(player => player.NetId == 2).Deck.Cards.All(card => card is not MegaCrit.Sts2.Core.Models.Cards.SpoilsMap),
                    "Both endpoints save the same complete native/puzzle point without reopening or replaying the treasure root.");
                Signal("treasure-complete");
                await Until(() => remaining.All(peer => Signaled(peer, "treasure-complete")), "both real endpoints validate the complete saved point");
            }
            if (phase.StartsWith("combat-", StringComparison.Ordinal) && !combatReloaded)
            {
                Require(listener.Native!.CurrentRoom is CombatRoom && map.CurrentNode != null,
                    "The native restored pending entry enters an actual combat room.");
                var combat = (CombatRoom)listener.Native.CurrentRoom!;
                using var combatEnded = HeadlessCombatInProgress.EnterEvent();
                var endCombat = HarmonyLib.AccessTools.Method(typeof(MegaCrit.Sts2.Core.Combat.CombatManager), "EndCombatInternal", Type.EmptyTypes);
                await (Task)endCombat.Invoke(MegaCrit.Sts2.Core.Combat.CombatManager.Instance, null)!;
                Require(combat.IsPreFinished, "The real native combat victory flow marks this room finished.");
                var synchronizer = RunManager.Instance.RewardsSetSynchronizer;
                var rewards = new List<RewardsSet>();
                foreach (var owner in listener.Native.Players)
                {
                    var set = phase == "combat-exit" ? await RewardsCmd.GenerateForRoomEnd(owner, combat) :
                        new RewardsSet(owner).EmptyForRoom(combat).WithCustomRewards([new GoldReward(17, owner)]);
                    await set.GenerateWithoutOffering();
                    _ = synchronizer.BeginRewardsSet(set);
                    rewards.Add(set);
                }
                int goldBefore = listener.Native.Players.Single(owner => owner.NetId == 2).Gold;
                Signal("combat-rewards-ready");
                await Until(() => remaining.All(peer => Signaled(peer, "combat-rewards-ready")), "all endpoints offer actual native combat rewards");
                if (phase != "combat-exit")
                {
                    var localRewards = rewards.Single(set => set.Player.NetId == net.NetId);
                    var selection = synchronizer.SelectLocalReward(localRewards.Rewards.Single());
                    if (slowLocalReward && net.NetId == 2)
                    {
                        await Until(() => slowRewardStarted, "the local real reward selection pauses after applying gold");
                        var proceeding = HeadlessNativeApi.Proceed(RunManager.Instance);
                        for (int frame = 0; frame < 30; frame++) { net.Update(); await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame); }
                        Require(!proceeding.IsCompleted && !synchronizer.IsRewardsSetCompleted(localRewards) && !map.RoomCompletedPlayers.Contains(2UL),
                            "Proceed waits for an already-started local reward instead of skipping it or completing the room.");
                        slowRewardCompletion!.TrySetResult(true);
                        await selection;
                        await proceeding;
                    }
                    else { await selection; await HeadlessNativeApi.Proceed(RunManager.Instance); }
                    Signal("all-rewards-proceeded");
                    await Until(() => remaining.All(peer => Signaled(peer, "all-rewards-proceeded")), "all owners claim every reward and proceed through native messages");
                    if (phase == "combat-lag" && net.NetId != 2)
                    {
                        await Until(() => slowRewardStarted, "the remote native reward Task is actually delayed");
                        for (int frame = 0; frame < 30; frame++) { net.Update(); await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame); }
                        slowRewardCompletion!.TrySetResult(true);
                    }
                }
                else
                {
                if (net.NetId == 1)
                {
                    await HeadlessNativeApi.Proceed(RunManager.Instance);
                    Signal("host-rewards-proceeded");
                }
                await Until(() => Signaled("host", "host-rewards-proceeded"), "Host proceeds before the other players choose rewards");
                Require(rewards.Where(set => set.Player.NetId != 1).All(set => !synchronizer.IsRewardsSetCompleted(set)),
                    "Host proceeding preserves every other player's unclaimed native rewards.");
                Signal("other-rewards-preserved");
                await Until(() => remaining.All(peer => Signaled(peer, "other-rewards-preserved")), "all endpoints preserve the other owners' rewards before they proceed");
                // Native terminal Proceed leaves unclaimed rewards until BeforeLeavingRoom.
                if (net.NetId != 1) await HeadlessNativeApi.Proceed(RunManager.Instance);
                }
                await Until(() => map.RoomCompletedPlayers.Count == active.Length,
                    "native combat rewards proceed records every owner's completion on every endpoint");
                if (phase != "combat-exit")
                    Require(listener.Native.Players.Single(owner => owner.NetId == 2).Gold == goldBefore + 17 && rewards.All(synchronizer.IsRewardsSetCompleted),
                        "Delayed native selections retain the earned gold and settle every set before the next room.");
                int historyCount = listener.Native.MapPointHistory[listener.Native.CurrentActIndex].Count;
                string battleHistory = JsonSerializer.Serialize(listener.Native.MapPointHistory[listener.Native.CurrentActIndex].Last());
                if (phase == "combat-reload")
                {
                    await session.WaitForSave();
                    var persisted = saves.LoadAndCanonicalizeMultiplayerRunSave(1);
                    Require(persisted.Success && persisted.SaveData?.PreFinishedRoom is { IsPreFinished: true },
                        "The actual native victory save is a canonical completed-combat checkpoint.");
                    Require(persisted.SaveData.Players.Single(owner => owner.NetId == 2).Gold == goldBefore,
                        "Native victory saves before reward selection; reload legally returns to that checkpoint instead of synthesizing an after-reward save.");
                    if (host != null) File.WriteAllText(Path.Combine(directory, "combat-checkpoint.json"), JigsawSaveSource.Serialize(persisted.SaveData!));
                    Signal("combat-saved");
                    await Until(() => remaining.All(peer => Signaled(peer, "combat-saved")), "all endpoints save the completed combat before transport shutdown");
                }
                else
                {
                session.ShowMap();
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                int next = map.VotingDestinations.First();
                var position = screen.MapControl.GlobalPosition + screen.GridToCanvas(map.Nodes.Single(node => node.Id == next).Center);
                Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = position, GlobalPosition = position });
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = position, GlobalPosition = position });
                await Until(() => map.CurrentNode == next && map.Steps == 2,
                    "actual map clicks after combat enter the agreed next destination");
                Signal("combat-entered");
                await Until(() => remaining.All(peer => Signaled(peer, "combat-entered")),
                    "every endpoint confirms native entry after combat before Host shutdown");
                Require(listener.Native.MapPointHistory[listener.Native.CurrentActIndex].Count == historyCount + 1 &&
                    JsonSerializer.Serialize(listener.Native.MapPointHistory[listener.Native.CurrentActIndex][historyCount - 1]) == battleHistory &&
                    (phase == "combat-exit" || listener.Native.Players.Single(owner => owner.NetId == 2).Gold == goldBefore + 17),
                    "Native entry preserves the completed battle history and earned inventory without delayed writes to the next room.");
                }
            }
            if (combatReloaded && phase == "combat-reload")
            {
                Require(map.Steps == 1 && map.CurrentNode != null && listener.Native!.CurrentRoom is CombatRoom { IsPreFinished: true },
                    $"The original load lobby restores the completed real combat without entering or charging another room. current={map.CurrentNode} room={listener.Native!.CurrentRoom?.GetType().Name} finished={listener.Native.CurrentRoom?.IsPreFinished}");
                var checkpoint = JigsawSaveSource.Deserialize(File.ReadAllText(Path.Combine(directory, "combat-checkpoint.json")));
                Require(checkpoint.Players.All(owner => JsonNode.DeepEquals(InventoryDocument(owner),
                    InventoryDocument(listener.Native.Players.Single(player => player.NetId == owner.NetId).ToSerializable()))),
                    "Reload restores the actual saved pre-reward inventory without retaining or duplicating post-checkpoint reward selections.");
                await HeadlessNativeApi.Proceed(RunManager.Instance);
                await Until(() => map.RoomCompletedPlayers.Count == active.Length, "all reloaded owners finish native terminal rewards");
                session.ShowMap();
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                int next = map.VotingDestinations.First();
                var position = screen.MapControl.GlobalPosition + screen.GridToCanvas(map.Nodes.Single(node => node.Id == next).Center);
                Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = position, GlobalPosition = position });
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = position, GlobalPosition = position });
                await Until(() => map.CurrentNode == next && map.Steps == 2, "all reloaded owners' actual same-target clicks enter the next room once");
                Signal("combat-reloaded-entered");
                await Until(() => remaining.All(peer => Signaled(peer, "combat-reloaded-entered")), "every reloaded endpoint confirms the same next native room");
                Require(checkpoint.Players.All(owner => JsonNode.DeepEquals(InventoryDocument(owner),
                    InventoryDocument(listener.Native.Players.Single(player => player.NetId == owner.NetId).ToSerializable()))),
                    "The next room preserves all earned inventory after the reloaded reward screen is dismissed.");
            }
            if (shopLag || shopFault)
            {
                RunManager.Instance.ActionExecutor.Unpause();
                Require(listener.Native!.CurrentRoom is MerchantRoom && map.CurrentNode == 1 && map.Steps == 1,
                    "Every endpoint mounts the same actual native shop before the first purchase.");
                var inventories = ((MerchantRoom)listener.Native.CurrentRoom).Inventories();
                var first = listener.Native.Players.Single(player => player.NetId == 1);
                var delayed = listener.Native.Players.Single(player => player.NetId == 2);
                async Task SetSteps(int value)
                {
                    Task? completion = null;
                    if (host != null)
                    {
                        var response = new JigsawStepsCommand().Process(first, [value.ToString()]);
                        Require(response.success && response.task != null, "Host submits a native queued step command."); completion = response.task;
                    }
                    else Require(!new JigsawStepsCommand().Process(delayed, [value.ToString()]).success, "A Client command rejects locally without changing the shared balance.");
                    await Until(() => map.RemainingSteps == value && (completion == null || completion.IsCompleted), "all real endpoints apply the Host balance once");
                    if (completion != null) await completion;
                    Signal("steps-" + value);
                    await Until(() => remaining.All(peer => Signaled(peer, "steps-" + value)), "all endpoints observe the authoritative balance before the next command");
                }
                if (hunting)
                {
                    Require(map.RemainingSteps == 0 && !map.HuntingActive && !map.CurrentRoomHunted, "The final shop step is safe on every endpoint.");
                    await SetSteps(40); await SetSteps(1); await SetSteps(0); if (phase == "shop-hunting-completed") await SetSteps(40);
                    Require(!map.HuntingActive && listener.Native.Players.All(player => !player.Relics.OfType<AllMatters.Relics.ArchitectMask>().Any()), "Setting zero inside the safe shop neither grants masks nor invents completion.");
                }
                int firstGold = first.Gold, firstDeck = first.Deck.Cards.Count;
                int delayedGold = delayed.Gold, delayedDeck = delayed.Deck.Cards.Count;
                int firstPrice = inventories.Single(inventory => inventory.Player.NetId == 1).CardEntries.First().Cost;
                Signal("shop-ready");
                await Until(() => remaining.All(peer => Signaled(peer, "shop-ready")), "all endpoints observe complete inventories before the first owner buys");
                if (shopFault)
                {
                    var ownerInventory = inventories.Single(inventory => inventory.Player.NetId == 2);
                    var purchased = ownerInventory.CardEntries.First();
                    string originalModelId = purchased.CreationResult!.Card.Id.ToString();
                    int price = purchased.Cost;
                    if (net.NetId == 2)
                    {
                        JigsawNativeShopSync.RequestOverride = _ => false;
                        try { await purchased.PurchaseLocal(ownerInventory); }
                        catch (InvalidOperationException) { }
                        Require(delayed.Gold == delayedGold - price && delayed.Deck.Cards.Count == delayedDeck + 1 && !purchased.IsStocked,
                            "The native purchase completes even when its custom stock request fails.");
                    }
                    await Until(() => delayed.Gold == delayedGold - price && delayed.Deck.Cards.Count == delayedDeck + 1,
                        "native gold and card messages reach every endpoint before stock is retried");
#if STS2_PUBLIC
                    Require(net.NetId == 2 || purchased.IsStocked,
                        "The Host and other client still have stale stock after the failed request.");
#else
                    Require(!purchased.IsStocked,
                        "The synchronized native purchase sells the card on every endpoint before the custom stock retry.");
                    Require(net.NetId == 2 || map.GetShopInventory(map.CurrentNode!.Value, 2)!.Cards.First().ModelId == originalModelId,
                        "Remote persisted shop stock still retains the original card until its ordered stock update.");
#endif
                    bool blocked = false;
                    try { _ = RunManager.Instance.ToSave(null); }
                    catch (InvalidOperationException error) when (error.Message.Contains("shop purchase", StringComparison.Ordinal)) { blocked = true; }
                    Require(blocked, "No endpoint can save native gold/deck effects with stale stock.");
                    Signal("shop-save-blocked");
                    await Until(() => remaining.All(peer => Signaled(peer, "shop-save-blocked")), "all endpoints reject the half-transaction save");
                    if (net.NetId == 2)
                    {
                        JigsawNativeShopSync.RequestOverride = null;
                        try { _ = RunManager.Instance.ToSave(null); }
                        catch (InvalidOperationException error) when (error.Message.Contains("shop purchase", StringComparison.Ordinal)) { }
                    }
                    await Until(() =>
                    {
                        if (((MerchantRoom)listener.Native.CurrentRoom!).Inventories().Single(inventory => inventory.Player.NetId == 2).CardEntries.First().IsStocked)
                            return false;
                        try { _ = RunManager.Instance.ToSave(null); return true; }
                        catch (InvalidOperationException error) when (error.Message.Contains("shop purchase", StringComparison.Ordinal)) { return false; }
                    }, "the same full stock update settles after the owner retries");
                    Signal("shop-save-settled");
                    await Until(() => remaining.All(peer => Signaled(peer, "shop-save-settled")), "all endpoints save only the complete purchase");
                    canceledRemovalCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    var selectorState = new CancelRemovalSelector();
                    using var cancelSelector = HeadlessNativeApi.UseSelector(selectorState);
                    var cancelOwner = listener.Native.Players.Single(player => player.NetId == 2);
                    int cancelGold = cancelOwner.Gold, cancelDeck = cancelOwner.Deck.Cards.Count;
                    Signal("shop-cancel-ready");
                    await Until(() => remaining.All(peer => Signaled(peer, "shop-cancel-ready")),
                        "all endpoints install the cancellation selector before the native request");
                    Task<bool>? canceledPurchase = null;
                    if (net.NetId == 2)
                    {
                        var removalInventory = ((MerchantRoom)listener.Native.CurrentRoom!).Inventories().Single(inventory => inventory.Player.NetId == 2);
                        canceledPurchase = removalInventory.CardRemovalEntry.PurchaseLocal(removalInventory);
                    }
                    await Until(() => selectorState.Started,
                        "this endpoint enters its real native card-removal selection");
                    Signal("shop-cancel-started");
                    await Until(() => remaining.All(peer => Signaled(peer, "shop-cancel-started")),
                        "all endpoints enter native removal before cancellation");
                    bool pendingRemovalBlocked = false;
                    try { _ = RunManager.Instance.ToSave(null); }
                    catch (InvalidOperationException error) when (error.Message.Contains("shop purchase", StringComparison.Ordinal)) { pendingRemovalBlocked = true; }
                    Require(net.NetId == 2 || pendingRemovalBlocked,
                        "Remote saves reject a native removal while its selection is still open.");
                    selectorState.Selection.TrySetResult([]);
                    if (canceledPurchase != null)
                        Require(!await canceledPurchase, "The purchasing client cancels the real native card-removal service.");
                    if (net.NetId != 2)
                    {
                        await Until(() => canceledRemovalCompletion!.Task.IsCompleted,
                            "this endpoint finishes its real native card-removal task");
                        Require(!await canceledRemovalCompletion!.Task,
                            "The native removal task reports cancellation on this endpoint.");
                    }
                    await Until(() =>
                    {
                        if (cancelOwner.Gold != cancelGold || cancelOwner.Deck.Cards.Count != cancelDeck)
                            throw new InvalidOperationException("Cancellation deducted gold or removed a card.");
                        try { _ = RunManager.Instance.ToSave(null); return true; }
                        catch (InvalidOperationException error) when (error.Message.Contains("shop purchase", StringComparison.Ordinal)) { return false; }
                    }, "remote canceled removal releases its pending shop save");
                    Signal("shop-cancel-saved");
                    await Until(() => remaining.All(peer => Signaled(peer, "shop-cancel-saved")), "all endpoints save after cancellation");
                    canceledRemovalCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    selectorState.Reset();
                    var delayedSelectorState = selectorState;
                    Signal("shop-removal-ready");
                    await Until(() => remaining.All(peer => Signaled(peer, "shop-removal-ready")),
                        "all endpoints prepare a delayed successful native removal");
                    Task<bool>? completedPurchase = null;
                    if (net.NetId == 2)
                    {
                        var removalInventory = ((MerchantRoom)listener.Native.CurrentRoom!).Inventories().Single(inventory => inventory.Player.NetId == 2);
                        completedPurchase = removalInventory.CardRemovalEntry.PurchaseLocal(removalInventory);
                    }
                    await Until(() => delayedSelectorState.Started,
                        "all native removal tasks reach their card selection");
                    if (net.NetId == 2)
                    {
                        delayedSelectorState.Selection.TrySetResult([delayedSelectorState.Choice!]);
                        Require(await completedPurchase!, "The owner completes a real removal while remote native tasks are delayed.");
                    }
                    if (net.NetId != 2)
                    {
                        await Until(() => ((MerchantRoom)listener.Native.CurrentRoom!).Inventories().Single(inventory => inventory.Player.NetId == 2).CardRemovalEntry.Used,
                            "the complete stock update arrives while native removal is still pending");
                        Require(!canceledRemovalCompletion!.Task.IsCompleted,
                            "The remote native removal task is still pending after stock settles.");
                        bool blockedDuringRemoval = false;
                        try { _ = RunManager.Instance.ToSave(null); }
                        catch (InvalidOperationException error) when (error.Message.Contains("shop purchase", StringComparison.Ordinal)) { blockedDuringRemoval = true; }
                        Require(blockedDuringRemoval,
                            "A remote save rejects stock settled before the native card removal finishes.");
                    }
                    Signal("shop-removal-blocked");
                    await Until(() => remaining.All(peer => Signaled(peer, "shop-removal-blocked")),
                        "all endpoints observe stock before remote native removal completion");
                    if (net.NetId != 2)
                    {
                        delayedSelectorState.Selection.TrySetResult([delayedSelectorState.Choice!]);
                        await Until(() => canceledRemovalCompletion!.Task.IsCompleted,
                            "the delayed remote native removal completes");
                        Require(await canceledRemovalCompletion.Task,
                            "The remote native removal task reports the completed purchase.");
                    }
                    await Until(() =>
                    {
                        try { _ = RunManager.Instance.ToSave(null); return true; }
                        catch (InvalidOperationException error) when (error.Message.Contains("shop purchase", StringComparison.Ordinal)) { return false; }
                    }, "all endpoints save after the native removal and stock both settle");
                    Signal("shop-removal-saved");
                    await Until(() => remaining.All(peer => Signaled(peer, "shop-removal-saved")),
                        "every endpoint saves the completed native removal");
                }
                else
                {
                if (net.NetId == 1)
                    Require(await inventories.Single(inventory => inventory.Player.NetId == 1).CardEntries.First().PurchaseLocal(inventories.Single(inventory => inventory.Player.NetId == 1)),
                        "The first owner purchases through the exact native wrapper used by the shop UI.");
                await Until(() => first.Gold == firstGold - firstPrice && first.Deck.Cards.Count == firstDeck + 1 &&
                    !inventories.Single(inventory => inventory.Player.NetId == 1).CardEntries.First().IsStocked,
                    "native reward messages and the production stock update converge on every endpoint");
                Require(delayed.Gold == delayedGold && delayed.Deck.Cards.Count == delayedDeck && inventories.Single(inventory => inventory.Player.NetId == 2).CardEntries.First().IsStocked,
                    "The delayed owner keeps their independent untouched inventory and native player state.");
                Signal("first-purchased");
                await Until(() => remaining.All(peer => Signaled(peer, "first-purchased")), "all replicas observe the first sale before the delayed owner uses a service");
                using var selector = global::HeadlessNativeApi.UseSelector(new JigsawNetworkTests.LegalSelector());
                int removalCost = inventories.Single(inventory => inventory.Player.NetId == 2).CardRemovalEntry.Cost;
                if (net.NetId == 2)
                    Require(await inventories.Single(inventory => inventory.Player.NetId == 2).CardRemovalEntry.PurchaseLocal(inventories.Single(inventory => inventory.Player.NetId == 2)),
                        "The delayed owner uses the real native card-removal service.");
                await Until(() => delayed.Gold == delayedGold - removalCost && delayed.Deck.Cards.Count == delayedDeck - 1 &&
                    inventories.Single(inventory => inventory.Player.NetId == 2).CardRemovalEntry.Used,
                    "native card removal and the used service state synchronize on every endpoint");
                string stock = JsonSerializer.Serialize(map.CreateSave().ShopStates);
                File.WriteAllText(Path.Combine(directory, role + ".shop-stock"), stock);
                Signal("shop-purchased");
                await Until(() => remaining.All(peer => Signaled(peer, "shop-purchased")), "all owners finish the real native transactions before comparing stock");
                foreach (string peer in remaining)
                    Require(JsonNode.DeepEquals(JsonNode.Parse(stock), JsonNode.Parse(File.ReadAllText(Path.Combine(directory, peer + ".shop-stock")))),
                        "Every endpoint saves the same complete stock after one owner buys and another later removes a card.");
                var shopRandom = listener.Native.Players.ToDictionary(player => player.NetId, player => HeadlessTestSetup.RngPosition(player.PlayerRng.Shops));
                screen.Free();
                merchantUi = new();
                screen = await merchantUi.Open(session);
                session.HideMap();
                merchantMapScreen = new();
                HarmonyLib.AccessTools.Property(typeof(MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen), "IsTravelEnabled").SetValue(merchantMapScreen, true);
                rewardHarmony.Patch(HarmonyLib.AccessTools.PropertyGetter(typeof(MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen), "Instance"),
                    prefix: new HarmonyLib.HarmonyMethod(typeof(JigsawRecoveryNetworkTests), nameof(MerchantMapInstance)));
                merchantMapScreen.Open(true);
                Require(screen.Visible && screen.CanReturnToRoom && map.RoomCompletedPlayers.Count == 0,
                    "Opening the merchant map previews it without completing any player's room.");
                Signal("merchant-map-ready");
                await Until(() => remaining.All(peer => Signaled(peer, "merchant-map-ready")), "all players open the actual merchant map");
                if (phase == "shop-hunting-completed")
                {
                    JigsawNativeExploration.MerchantExited(session);
                    session.CompleteCurrentRoom(true);
                    await Until(() => map.ActivePlayers.All(map.RoomCompletedPlayers.Contains), "all actual merchant owners exit while no destination ballot has been cast");
                    Require(!map.HuntingActive && map.DestinationVotes.Count == 0, "A positive control balance keeps the completed root safe while destination consensus is incomplete.");
                    await SetSteps(0);
                    Require(!map.HuntingActive, "Setting zero after all room completions does not issue masks outside the destination boundary.");
                }
                if (net.NetId != 1)
                    await Until(() => Signaled("host", "merchant-first-checked"), "the Host chooses first without completing another owner");
                var merchantTarget = screen.MapControl.GlobalPosition + screen.GridToCanvas(map.Nodes.Single(node => node.Id == 1).Center);
                Input.ParseInputEvent(new InputEventMouseButton { Position = merchantTarget, GlobalPosition = merchantTarget, ButtonIndex = MouseButton.Left, Pressed = true });
                if (net.NetId == 1)
                {
                    await Until(() => map.RoomCompletedPlayers.Contains(1UL), "the first actual click completes only its owner");
                    Require((phase == "shop-hunting-completed" ? map.ActivePlayers.All(map.RoomCompletedPlayers.Contains) : map.RoomCompletedPlayers.SequenceEqual(new ulong[] { 1 })) && map.Steps == 1 && map.PendingEntry == null,
                        "The first merchant vote cannot complete or move the other players.");
                    if (hunting) Require(!map.HuntingActive && listener.Native.Players.All(player => !player.Relics.OfType<AllMatters.Relics.ArchitectMask>().Any()), "One owner's actual departure does not punish the lagging owner or issue any mask.");
                    Signal("merchant-first-checked");
                }
                merchantUi.ReleaseSceneOwnership();
                await Until(() =>
                {
                    if (HarmonyLib.AccessTools.Field(typeof(JigsawNativeSession), "enteringTask").GetValue(session) is Task { IsFaulted: true } failedEntry)
                        failedEntry.GetAwaiter().GetResult();
                    return map.Steps == 2 && map.CurrentNode == 1 && map.PendingEntry == null;
                }, "the Host admits a new common shop entry once all owners leave");
                var revisited = (MerchantRoom)listener.Native.CurrentRoom!;
                Require(!revisited.Inventories().Single(inventory => inventory.Player.NetId == 1).CardEntries.First().IsStocked &&
                    revisited.Inventories().Single(inventory => inventory.Player.NetId == 2).CardRemovalEntry.Used && map.FirstProgress == 1 &&
                    listener.Native.Players.All(player => HeadlessTestSetup.RngPosition(player.PlayerRng.Shops) == shopRandom[player.NetId]),
                    "A genuine second native entry retains sold and used slots without rerolling inventories or increasing first progress.");
                if (hunting)
                {
                    await Until(() => listener.Native.Players.All(player => player.Relics.OfType<AllMatters.Relics.ArchitectMask>().Count() == 1), "the original absent role also keeps its one mask");
                    Require(map.HuntingActive && map.CurrentRoomHunted && map.RemainingSteps == 0, "All owners' actual merchant departure activates hunting before reentry.");
                    var ownerInventory = revisited.Inventories().Single(inventory => inventory.Player.NetId == net.NetId);
                    string restrictedStock = JsonSerializer.Serialize(JigsawNativeShopPersistence.Capture(ownerInventory));
                    Require(!await ownerInventory.CardEntries.First(entry => entry.IsStocked).PurchaseUnsynchronized(ownerInventory, true), "A free purchase is blocked on the real owner endpoint after reentry.");
                    Require(!await HeadlessNativeApi.LocalRemoval(ownerInventory), "The native direct sender refuses hunted removal.");
                    Require(JsonSerializer.Serialize(JigsawNativeShopPersistence.Capture(ownerInventory)) == restrictedStock, "Blocked native actions leave stock and Used unchanged.");
                    Signal("hunting-blocked");
                    await Until(() => remaining.All(peer => Signaled(peer, "hunting-blocked")), "both actual endpoints reject purchases before the next control value");
                    await SetSteps(99);
                    Require(map.HuntingActive && listener.Native.Players.All(player => player.Relics.OfType<AllMatters.Relics.ArchitectMask>().Count() == 1), "Increasing the authoritative balance preserves existing hunting and unique masks.");
                    var savedHunting = JigsawCheckpoint.Slot.TryGet(listener.Native, out var huntingCheckpoint) ? huntingCheckpoint.Map?.Hunting : null;
                    _ = RunManager.Instance.ToSave(null);
                    Require(savedHunting is { Active: true, RootHunted: true }, "A normal native complete point includes the active punished-root facts.");
                }
                Signal("shop-revisited");
                await Until(() => remaining.All(peer => Signaled(peer, "shop-revisited")), "all endpoints confirm the second shop entry before the Host ends");
                }
            }
            if (entryFault)
            {
                RunManager.Instance.ActionExecutor.Unpause();
                if (phase is "entry-after" or "entry-disconnect")
                {
                    await Until(() => map.PendingEntry == null && map.CurrentNode == 1 && map.Steps == 1, "a callback failure after readiness still confirms the one common entry");
                }
                else
                {
                    await Until(() => session.FailedEntryCheckpoint != null, "the failed endpoint makes the shared entry retryable on every replica");
                    Require(map.PendingEntry?.NodeId == (payment ? 11 : 1) && map.CurrentNode == null && map.Steps == (payment ? 6 : 0), "Failure before reliable readiness charges no endpoint.");
                    if (payment)
                        Require(damageCount == 3 && !map.PaymentStarted &&
                            (!faultOwner || readyAttempts == 1 && failureAttempts == 1) && map.SoulGates.All(gate => !gate.Used),
                            "Both endpoints reverse actual damage and souls after the ready and failure submissions fail.");
                    Signal("failed");
                    await Until(() => remaining.All(peer => Signaled(peer, "failed")), "all endpoints observe the failure before Host chooses recovery");
                    if (host != null)
                    {
                        var recovery = abandon ? session.AbandonEntry() : session.Enter(1);
                        await Until(() => recovery.IsCompleted, "Host recovery request finishes while transport is pumped");
                        await recovery;
                    }
                    await Until(() =>
                    {
                        if (session.EntryRecoveryTask is { IsFaulted: true } failure) failure.GetAwaiter().GetResult();
                        return JigsawNativeSession.Current is { } current && current != session &&
                            (abandon ? current.Map?.PendingEntry == null && current.Map?.CurrentNode == null : current.Map?.CurrentNode == 1);
                    },
                        "native multiplayer reload replaces the whole failed run on every endpoint");
                    session = JigsawNativeSession.Current!;
                    map = session.Map!;
                    Require(ReferenceEquals(RunManager.Instance.NetService, net) && net.IsConnected && map.ActivePlayers.Order().SequenceEqual(active),
                        "Whole-run recovery preserves the original authenticated transport and active roster.");
                    Require(map.Steps == expectedSteps && map.PendingEntry == null &&
                        map.OriginalPlayers.Order().SequenceEqual(new ulong[] { 1, 2, 3 }), "Retry charges once; abandonment restores selection and preserves all original characters.");
                }
                if (payment)
                    Require(session.Native.Players.All(p => p.Creature.CurrentHp == health[p.NetId]) &&
                        map.SoulGates.Any(g => g.Connects(9, 11) && !g.Used) && session.EntryRound > 0,
                        "Whole-run recovery restores health and keeps the unpaid gate closed in a new round.");
                File.WriteAllText(Path.Combine(directory, role + ".fault-result"), $"{map.CurrentNode}:{map.Steps}:{map.CreateSave().DestinationRandomState}");
                Signal("fault-done");
                await Until(() => remaining.All(peer => Signaled(peer, "fault-done")), "all endpoints finish the recovery decision");
                foreach (string peer in remaining)
                    Require(File.ReadAllText(Path.Combine(directory, peer + ".fault-result")) == File.ReadAllText(Path.Combine(directory, role + ".fault-result")), "All replicas agree after native entry recovery.");
                var entryDescriptor = (STS2RitsuLib.Networking.ManagedActions.RitsuLibManagedNetActionDescriptor<JigsawEditorIntent>)HarmonyLib.AccessTools.Field(typeof(JigsawEditorAction), "entryDescriptor").GetValue(null)!;
                foreach (var (operation, sequence) in new[] { (JigsawEditorOperation.EntryReady, 100L), (JigsawEditorOperation.EntryFailed, 101L), (JigsawEditorOperation.PaymentReady, 102L) })
                    Require(STS2RitsuLib.Networking.ManagedActions.RitsuLibManagedNetActions.Request(RunManager.Instance, entryDescriptor,
                        new JigsawEditorIntent(session.Native.CurrentActIndex, operation, Sequence: sequence, EditRevision: map.EditRevision,
                            CompletedOwner: net.NetId, EntryRevision: map.CreateSave().NextEntry, EntryRound: Math.Max(0, session.EntryRound - 1))),
                        "Repeated and stale authenticated entry notifications reach the real native queue.");
                for (int frame = 0; frame < 30; frame++) { net.Update(); await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame); }
                Require(map.PendingEntry == null && map.Steps == expectedSteps,
                    "Old-round and repeated entry notifications cannot reopen a completed decision or charge another step.");
            }
            if (unfinishedAncient)
            {
                RunManager.Instance.ActionExecutor.Unpause();
                if (phase == "editing")
                {
                    var button = (Button)HarmonyLib.AccessTools.Field(typeof(JigsawScreen), "automatic").GetValue(screen)!;
                    var position = button.GetGlobalRect().GetCenter();
                    Require(!button.Disabled && button.IsVisibleInTree(), "The recovered editor exposes its real automatic-consensus button.");
                    Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = position, GlobalPosition = position });
                    await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                    Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = position, GlobalPosition = position });
                    await Until(() => map.Choices.ContainsKey(net.NetId) || map.Phase != JigsawPhase.Editing,
                        "the recovered editor's engine click reaches the local owner's consensus vote");
                }
                await Until(() => map.Phase == JigsawPhase.Ancient && listener.Native!.CurrentRoom is EventRoom,
                    "recovered editor or generation continues through production consensus into native Ancient");
                Signal("ancient-ready");
                await Until(() => remaining.All(peer => Signaled(peer, "ancient-ready")), "all native Ancient endpoints are ready for their individual options");
                using var selector = global::HeadlessNativeApi.UseSelector(new JigsawNetworkTests.LegalSelector());
#if STS2_PUBLIC
                const string reward = "PRECISE_SCISSORS";
#else
                const string reward = "POMANDER";
#endif
                int option = RunManager.Instance.EventSynchronizer.GetLocalEvent().CurrentOptions.ToList().FindIndex(item => item.Relic?.Id.Entry == reward);
                Require(option >= 0, "Every current player can continue the recovered real Ancient.");
                RunManager.Instance.EventSynchronizer.ChooseLocalOption(option);
                await Until(() => session.AncientReady && session.BeforeAncient == null, "all current owners finish real native rewards");
                await RunManager.Instance.EventSynchronizer.AwaitPendingOptionTasks();
                await HeadlessNativeApi.Proceed(RunManager.Instance);
                await Until(() => map.Phase == JigsawPhase.Exploring, "the original Continue needs no second round of puzzle votes");
                session.ShowMap();
                RunManager.Instance.ActionExecutor.Unpause();
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            }
            if (phase is "exploring" or "visited" || unfinishedAncient)
            {
                RunManager.Instance.ActionExecutor.Unpause();
                await Until(() => map.AvailableDestinations.Count > 1, "the recovered map exposes distinct destination ballots");
                int[] choices = map.AvailableDestinations.Order().ToArray();
                int steps = map.Steps;
                async Task Click(int destination)
                {
                    Require(screen.IsProcessingInput(), "The production map accepts input on every local endpoint.");
                    var position = screen.MapControl.GlobalPosition + screen.GridToCanvas(map.Nodes.Single(node => node.Id == destination).Center);
                    Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = position, GlobalPosition = position });
                    await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                    Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = position, GlobalPosition = position });
                }
                if (net.NetId == 2) await Click(choices[0]);
                await Until(() => map.DestinationVotes.ContainsKey(2), "the Client's first real click independently casts its own ballot");
                Require(!map.DestinationVotes.ContainsKey(1) && map.PendingEntry == null && map.Steps == steps,
                    "A Client vote never becomes the Host's vote or enters before the other players.");
                Require(screen.MapControl.GetParent().FindChild("DestinationVoters" + choices[0], true, false) is HBoxContainer portraits &&
                    portraits.GetChildren().OfType<TextureRect>().Any(portrait => portrait.Name == "Voter2" && portrait.Texture != null),
                    "The Client's first vote is visible as its character portrait on every replica.");
                Signal("first-client-ballot");
                await Until(() => remaining.All(peer => Signaled(peer, "first-client-ballot")), "all replicas see the Client portrait before it changes its selection");
                if (net.NetId == 2) await Click(choices[1]);
                await Until(() => map.DestinationVotes.GetValueOrDefault(2UL) == choices[1], "the Client changes its own destination through a second click");
                Require(screen.MapControl.GetParent().FindChild("DestinationVoters" + choices[1], true, false) is HBoxContainer moved && moved.GetChildCount() == 1,
                    "Changing the Client ballot moves the portrait to its new node.");
                Signal("client-moved");
                await Until(() => remaining.All(peer => Signaled(peer, "client-moved")), "the moved portrait reaches every replica");
                // Native room scene startup is owned by the existing logical test host.
                // End the NGame shell after observing production parent/input ownership.
                nativeUi?.ReleaseSceneOwnership();
                if (net.NetId != 1) await Click(choices[1]);
                await Until(() => map.DestinationVotes.Count == active.Length - 1, "all Clients can choose while the Host has not voted");
                Require(map.PendingEntry == null && map.Steps == steps, "All Client votes still wait for the Host's one ballot.");
                Signal("clients-voted");
                await Until(() => remaining.All(peer => Signaled(peer, "clients-voted")), "all endpoints wait before the final Host ballot");
                if (net.NetId == 1) await Click(choices[0]);
                await Until(() => map.CurrentNode != null && map.Steps == steps + 1, "engine-routed votes choose and natively enter one common destination");
                Require(choices.Contains(map.CurrentNode!.Value), "The final Host ballot enters exactly one of the voted destinations.");
                Require(map.PendingEntry == null && map.DestinationVotes.Count == 0 && listener.Native!.CurrentRoom is not (null or MapRoom), "Native RoomEntered confirms one room, consumes all ballots and charges exactly once.");
                File.WriteAllText(Path.Combine(directory, role + ".destination"), $"{map.CurrentNode}:{map.Steps}:{map.CreateSave().DestinationRandomState}");
                Signal("entered");
                await Until(() => remaining.All(peer => Signaled(peer, "entered")), "all peers confirm the same native destination");
                foreach (string peer in remaining)
                    Require(File.ReadAllText(Path.Combine(directory, peer + ".destination")) == File.ReadAllText(Path.Combine(directory, role + ".destination")), "Real endpoints agree on the selected target, step count and independent random state.");
                if (listener.Native!.CurrentRoom is CombatRoom { IsPreFinished: false } or EventRoom)
                {
                    var descriptor = (STS2RitsuLib.Networking.ManagedActions.RitsuLibManagedNetActionDescriptor<JigsawEditorIntent>)HarmonyLib.AccessTools.Field(typeof(JigsawEditorAction), "descriptor").GetValue(null)!;
                    var premature = new JigsawEditorIntent(listener.Native.CurrentActIndex, JigsawEditorOperation.CompleteRoom,
                        Sequence: 100, EditRevision: map.EditRevision, CompletedOwner: net.NetId, EntryRevision: map.CreateSave().NextEntry);
                    Require(STS2RitsuLib.Networking.ManagedActions.RitsuLibManagedNetActions.Request(RunManager.Instance, descriptor, premature), "The authenticated native action reaches the production completion handler.");
                    for (int frame = 0; frame < 30; frame++) { net.Update(); await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame); }
                    Require(map.RoomCompletedPlayers.Count == 0 && map.CurrentNode != null && map.Steps == steps + 1, "Premature authenticated completion cannot skip the native room or diverge on any endpoint.");
                }
            }
            if (host != null)
            {
                RunManager.Instance.CleanUp(false);
                Signal("stopped");
                await Until(() => children.All(child => child.HasExited), "clients finish after the native Host ends");
                Require(children.All(child => child.ExitCode == 0), "All native recovery Client processes pass.");
            }
            else await Until(() => Signaled("host", "stopped"), "native Host shutdown");
        }
        finally
        {
            rewardHarmony.UnpatchAll(rewardHarmony.Id);
            RewardsSet.testSelector = previousRewardsSelector;
            canceledRemovalCompletion = null;
            treasureRemoval?.TrySetResult(); treasureRemoval = null;
            JigsawNativeShopSync.RequestOverride = null;
            RunManager.Instance.RoomEntered -= NativeReady;
            JigsawEntryFailureHost.Reset();
            if (GodotObject.IsInstanceValid(screen)) screen!.Free();
            nativeUi?.Dispose();
            merchantUi?.Dispose();
            merchantMapScreen?.Free(); merchantMapScreen = null;
            foreach (var child in children) { if (!child.HasExited) child.Kill(true); child.Dispose(); }
            RunManager.Instance.CleanUp(false);
            JigsawNativeSaveHost.Save = null;
            if (net.IsConnected) net.Disconnect(NetError.Quit);
            tree.Root.Size = originalSize;
        }
    }
}
