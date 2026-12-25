using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using AllMatters.Jigsaw;
using AllMatters.Jigsaw.Presentation;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

internal static class JigsawShameTvTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        yield return ("Jigsaw Shame TV missing mod and non-Shame act stay inert", MissingModAndNonShame);
        if (System.Environment.GetEnvironmentVariable("ALLMATTERS_SHAME_DLL") is { Length: > 0 } path && File.Exists(path))
            yield return ("Jigsaw Shame TV suppression, MapOpen bridge, 2P/1P calamity rotation preserving regions and restore", () => Workshop(path));
    }

    private sealed class MinimalMap : ActMap
    {
        protected override MapPoint?[,] Grid { get; } = new MapPoint?[2, 3];
        public override MapPoint StartingMapPoint { get; } = new(0, 0) { PointType = MapPointType.Ancient };
        public override MapPoint BossMapPoint { get; } = new(0, 2) { PointType = MapPointType.Boss };
        public override MapPoint? SecondBossMapPoint => null;
        internal MinimalMap()
        {
            Grid[0, 0] = StartingMapPoint;
            Grid[0, 1] = new(0, 1) { PointType = MapPointType.Monster };
            Grid[0, 2] = BossMapPoint;
            StartingMapPoint.AddChildPoint(Grid[0, 1]!);
            Grid[0, 1]!.AddChildPoint(BossMapPoint);
        }
    }

    private class FakeNetService : DispatchProxy
    {
        internal NetGameType GameType { get; set; } = NetGameType.Host;
        internal ulong LocalId { get; set; } = 1;
        private readonly Dictionary<Type, Delegate> handlers = [];
        internal readonly List<object> Sent = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod == null)
                return null;
            switch (targetMethod.Name)
            {
                case "get_Type": return GameType;
                case "get_NetId": return LocalId;
                case "get_Platform": return PlatformType.None;
                case "get_IsConnected": return true;
                case "get_IsGameLoading": return false;
                case "RegisterMessageHandler":
                    if (args is [Delegate handler])
                        handlers[targetMethod.GetGenericArguments()[0]] = handler;
                    return null;
                case "UnregisterMessageHandler":
                    var messageType = targetMethod.GetGenericArguments()[0];
                    if (args is [Delegate existing] && handlers.TryGetValue(messageType, out var current) && ReferenceEquals(current, existing))
                        handlers.Remove(messageType);
                    return null;
                case "SendMessage":
                    if (args is { Length: > 0 } && args[0] is { } msg)
                        Sent.Add(msg);
                    return null;
                default:
                    return targetMethod.ReturnType != typeof(void) && targetMethod.ReturnType.IsValueType
                        ? Activator.CreateInstance(targetMethod.ReturnType)
                        : null;
            }
        }

        internal void Receive(object message, ulong senderId)
        {
            if (handlers.TryGetValue(message.GetType(), out var handler))
                handler.DynamicInvoke(message, senderId);
        }
    }

    private static Task MissingModAndNonShame()
    {
        JigsawShameTvNative.Install(typeof(Overgrowth));
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var run = RunState.CreateForTest([player], [ModelDb.Act<Overgrowth>()], [], seed: "NO_SHAME_TV");
        Check(!JigsawShameTvNative.IsPaperMapSuppressed(run), "Non-Shame act never reports paper map suppressed.");
        Check(!JigsawShameTvNative.IsTvEnabled(run), "Non-Shame act never reports TV enabled.");
        return Task.CompletedTask;
    }

    private static async Task Workshop(string path)
    {
        var assembly = AssemblyLoadContext.GetLoadContext(typeof(ActModel).Assembly)!.LoadFromAssemblyPath(Path.GetFullPath(path));
        Type Core(string name) => assembly.GetType("TheShame.Core.Shame" + name, true)!;
        var shameActType = Core("Act");
        var stateType = Core("RegionState");
        var tvLook = Core("TvLook");
        var tvChannels = Core("TvChannels");
        var tvVote = Core("TvVote");
        var horsemen = Core("Horsemen");
        var regions = Core("Regions");
        var messageType = Core("TvChannelMessage");
        var settingsType = Core("Settings");

        var lookField = settingsType.GetField("_look", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previousLook = lookField.GetValue(null);
        var previousStatic = tvLook.GetField("_staticAt", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null);
        var encounters = new[] { "Workshop", "Hospital", "Archive" }
            .Select(name => assembly.GetType($"TheShame.Monsters.Shame{name}MachineRoom", true)!).ToArray();
        var bossTypes = new[] { "MasterGovernor", "CurtainCaller", "LastPageWhale", "ShiftSupervisor", "Ringmaster" }
            .Select(name => assembly.GetType($"TheShame.Monsters.Shame{name}Boss", true)!).ToArray();
        var injected = encounters.Concat(bossTypes).Append(shameActType).Append(stateType).Where(t => !ModelDb.Contains(t)).ToArray();

        try
        {
            foreach (var type in injected)
                ModelDb.Inject(type);

            var p1 = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
            var p2 = Player.CreateForNewRun(ModelDb.Character<Silent>(), UnlockState.all, 2);
            var modifier = ModelDb.GetById<ModifierModel>(ModelDb.GetId(stateType)).ToMutable();
            var native = RunState.CreateForTest([p1, p2], [ModelDb.Act<Overgrowth>()], [modifier], seed: "SHAME_TV_128");
            var (host, client) = await JigsawHuntingGraveyardTests.ConnectOwners();
            var voteProxy = DispatchProxy.Create<INetGameService, FakeNetService>();
            var hostNet = (FakeNetService)(object)voteProxy;
            hostNet.GameType = NetGameType.Host;
            hostNet.LocalId = 1;

            RunManager.Instance.SetUpTest(native, host);
            var acts = (IList<ActModel>)native.Acts;
            var vanilla = acts[0];
            JigsawScreen? screen = null;

            void BindVote(INetGameService? svc) => tvVote.GetMethod("Bind", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, [typeof(INetGameService)])!.Invoke(null, [svc]);
            try
            {
                acts[0] = ModelDb.GetById<ActModel>(ModelDb.GetId(shameActType)).ToMutable();
                var bosses = bossTypes.Select(t => ModelDb.GetById<EncounterModel>(ModelDb.GetId(t))).ToArray();
                acts[0].SetBossEncounter(bosses[0]);
                native.Map = new MinimalMap();
                stateType.GetProperty("TvBossRun")!.SetValue(modifier, true);
                stateType.GetProperty("TvFixed")!.SetValue(modifier, false);
                stateType.GetProperty("TvChannel")!.SetValue(modifier, 0);
                stateType.GetProperty("RegionNodes")!.SetValue(modifier, "0,1,1;1,1,2");
                lookField.SetValue(null, "tv");

                JigsawShameRegionNative.Install(acts[0].GetType());
                JigsawShameTvNative.Install(acts[0].GetType());

                bool FullTime(RunState r) => (bool)tvLook.GetMethod("FullTime", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, [typeof(RunState)])!.Invoke(null, [r])!;
                bool Enabled() => (bool)tvLook.GetProperty("Enabled", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(null)!;
                bool SuppressPaper() => (bool)tvLook.GetProperty("SuppressPaperMap", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(null)!;
                bool MapOpen() => (bool)tvLook.GetProperty("MapOpen", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(null)!;
                int Camera(RunState r) => (int)tvLook.GetMethod("Camera", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, [typeof(RunState)])!.Invoke(null, [r])!;
                bool CanSwitch(RunState r) => (bool)tvChannels.GetMethod("CanSwitch", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, [typeof(RunState)])!.Invoke(null, [r])!;
                bool Apply(RunState r, int ch) => (bool)tvChannels.GetMethod("Apply", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, [typeof(RunState), typeof(int)])!.Invoke(null, [r, ch])!;
                bool Turn(RunState r, int dir) => (bool)tvChannels.GetMethod("Turn", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, [typeof(RunState), typeof(int)])!.Invoke(null, [r, dir])!;
                void Sync(RunState r) => tvChannels.GetMethod("Sync", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, [typeof(RunState)])!.Invoke(null, [r]);
                int CurrentChannel() => (int)tvChannels.GetProperty("Current", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(null)!;
                int HorseChannel(RunState r) => (int)horsemen.GetMethod("Channel", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, [typeof(RunState)])!.Invoke(null, [r])!;
                int TvChannelOf(ModifierModel m) => (int)stateType.GetProperty("TvChannel")!.GetValue(m)!;
                string RegionNodesOf(ModifierModel m) => (string)stateType.GetProperty("RegionNodes")!.GetValue(m)!;
                bool Propose(RunState r, int dir) => (bool)tvVote.GetMethod("Propose", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, [typeof(RunState), typeof(int)])!.Invoke(null, [r, dir])!;
                bool VotePending() => (bool)tvVote.GetProperty("Pending", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(null)!;
                int RoundId()
                {
                    var round = tvVote.GetField("_round", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null);
                    return round == null ? 0 : (int)round.GetType().GetField("Id")!.GetValue(round)!;
                }
                object MakeVoteMessage(int id, ulong from, bool yes, string key)
                {
                    var msg = Activator.CreateInstance(messageType)!;
                    messageType.GetProperty("Kind")!.SetValue(msg, (byte)2);
                    messageType.GetProperty("Id")!.SetValue(msg, id);
                    messageType.GetProperty("From")!.SetValue(msg, from);
                    messageType.GetProperty("Yes")!.SetValue(msg, yes);
                    messageType.GetProperty("Key")!.SetValue(msg, key);
                    return msg;
                }
                string ChannelKey(RunState r) => (string)tvChannels.GetMethod("Key", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, [typeof(RunState)])!.Invoke(null, [r])!;

                // Non-Jigsaw control: vanilla FullTime and row-0 CanSwitch rule stay untouched.
                Check(FullTime(native) && Enabled() && SuppressPaper(), "Non-Jigsaw TV mode retains vanilla FullTime behavior.");
                Check(CanSwitch(native), "Non-Jigsaw at row 0 can switch channels.");
                native.AddVisitedMapCoord(new MapCoord(0, 1));
                Check(!CanSwitch(native), "Non-Jigsaw past row 0 keeps vanilla lock.");

                // Enable Jigsaw session in Editing phase.
                var order = JigsawShameBosses.Order(native);
                var map = JigsawRun.CreateForAct(null, 74, 13, false, [1, 2], [1, 2], isShameAct: true,
                    firstEncounters: order.Select(e => e.Id.Entry).ToArray());
                var session = JigsawNativeSession.Enable(native);
                typeof(JigsawNativeSession).GetMethod("SetActMap", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(session, [map, order]);
                Check(map.Phase == JigsawPhase.Editing, "Starts in Editing phase.");
                Check(!FullTime(native) && !Enabled() && !SuppressPaper() && !JigsawShameTvNative.IsPaperMapSuppressed(native),
                    "Editing suppresses TV FullTime, Enabled and SuppressPaperMap.");
                Check(!CanSwitch(native) && !Apply(native, 1) && TvChannelOf(modifier) == 0,
                    "Editing blocks channel switching.");
                BindVote(voteProxy);
                Check(!Propose(native, 1) && TvChannelOf(modifier) == 0,
                    "Editing blocks TV vote proposals.");

                // Non-Shame act control with active Jigsaw session.
                acts[0] = vanilla;
                Check(!JigsawShameTvNative.IsPaperMapSuppressed(native) && !JigsawShameTvNative.IsTvEnabled(native),
                    "Non-Shame act inside Jigsaw reports no TV suppression.");
                acts[0] = ModelDb.GetById<ActModel>(ModelDb.GetId(shameActType)).ToMutable();
                acts[0].SetBossEncounter(bosses[0]);

                // Finalize puzzle into Ancient phase.
                Check(map.ChooseEnd(1, EndChoice.Automatic).Success && map.ChooseEnd(2, EndChoice.Automatic).Success, "Authorize automatic layout.");
                var finalized = map.FinishAutomatic(map.AutomaticOperation!, JigsawAutomatic.Solve(map, 0));
                Check(finalized.Success && map.Phase == JigsawPhase.Ancient && map.ShameRegions.Count == 15,
                    $"Finalized Shame map has 3 machines + 12 neighbors: {finalized.Reason}");
                Check(FullTime(native) && Enabled() && SuppressPaper() && JigsawShameTvNative.IsPaperMapSuppressed(native),
                    "Ancient phase enables TV and exposes SuppressPaperMap seam.");
                Check(CanSwitch(native), "Ancient phase allows channel switching.");

                // Bridge MapOpen and Camera to JigsawScreen visibility.
                var tree = Engine.GetMainLoop() as SceneTree;
                if (tree?.Root != null)
                {
                    screen = JigsawScreen.Create(map, 1, () => { }, () => Task.CompletedTask, () => Task.CompletedTask, _ => Task.CompletedTask, () => { }, nativeAct: acts[0]);
                    tree.Root.AddChild(screen);
                    typeof(JigsawNativeSession).GetField("screen", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(session, screen);
                    screen.Show();
                    Check(MapOpen() && Camera(native) == 1, "Visible JigsawScreen bridges MapOpen and Camera(1).");
                    screen.Hide();
                    Check(!MapOpen(), "Hidden JigsawScreen reports MapOpen == false.");
                    screen.Show();
                    Check(MapOpen(), "Re-shown JigsawScreen reports MapOpen == true.");
                }

                // Move into Exploring and advance 1 room (past vanilla row 0 lock).
                Check(map.CompleteAncient(1).Success && map.CompleteAncient(2).Success && map.Continue(1).Success && map.Continue(2).Success,
                    "Enter Exploring phase.");
                var firstDest = map.AvailableDestinations.First(id => map.Nodes.Single(n => n.Id == id).Room != JigsawRoom.Boss);
                var entry = map.BeginEnter(firstDest)!;
                Check(!CanSwitch(native) && !Apply(native, 2), "Pending room entry temporarily blocks channel switch.");
                Check(map.ConfirmEnter(entry.Id).Success, "Confirm first room.");
                native.PushRoom(new CombatRoom(ModelDb.Encounter<SpinyToadNormal>().ToMutable(), native));
                Check(!CanSwitch(native), "Active combat blocks channel switch.");
                native.PopCurrentRoom();
                Check(map.CompleteRoom(entry.Id).Success && map.Steps == 1, "Complete first room.");
                Check(CanSwitch(native), "Exploring with no pending entry allows channel switching even after row 0.");

                // Snapshot baseline map, edges, machines, industrial regions and hit coordinates.
                var baselineMap = native.Map;
                var baselineRegionNodes = RegionNodesOf(modifier);
                var baselineNodes = map.Nodes.ToArray();
                var baselineEdges = map.Edges.ToArray();
                var baselineRegions = map.ShameRegions.OrderBy(p => p.Key).ToArray();
                var baselineHits = map.Nodes.Select(n => (n.Id, Hit: JigsawShameRegionVisuals.Hit(map, n.Center, true, n))).ToArray();

                void AssertUnchanged(string step)
                {
                    Check(ReferenceEquals(native.Map, baselineMap), $"{step}: native run.Map reference unchanged.");
                    Check(RegionNodesOf(modifier) == baselineRegionNodes, $"{step}: RegionNodes string unchanged.");
                    Check(map.Nodes.SequenceEqual(baselineNodes), $"{step}: puzzle nodes unchanged.");
                    Check(map.Edges.SequenceEqual(baselineEdges), $"{step}: puzzle edges unchanged.");
                    Check(map.ShameRegions.OrderBy(p => p.Key).SequenceEqual(baselineRegions), $"{step}: #125 industrial region ownership unchanged.");
                    Check(map.Nodes.Select(n => (n.Id, Hit: JigsawShameRegionVisuals.Hit(map, n.Center, true, n))).SequenceEqual(baselineHits),
                        $"{step}: hit coordinates unchanged.");
                    if (screen != null)
                        Check(screen.Visible && MapOpen(), $"{step}: JigsawScreen stays open after channel change.");
                    var present = ((IEnumerable)regions.GetMethod("Present", [typeof(IRunState)])!.Invoke(null, [native])!)
                        .Cast<object>().Select(x => x.ToString()).ToArray();
                    Check(present.SequenceEqual(["Furnace", "Traction", "Archive"]), $"{step}: all three Shame regions stay active.");
                }

                // Decline path leaves calamity unchanged.
                Check(Propose(native, 1) && VotePending() && TvChannelOf(modifier) == 0, "Proposal waits for teammate.");
                hostNet.Receive(MakeVoteMessage(RoundId(), 2, false, ChannelKey(native)), 2);
                Check(!VotePending() && TvChannelOf(modifier) == 0 && HorseChannel(native) == 0, "Teammate decline keeps channel 0.");

                // 2-player vote rotation through all 4 calamities: 0 -> 1 -> 2 -> 3 -> 0.
                for (int step = 1; step <= 4; step++)
                {
                    int expected = step % 4;
                    int prev = (step - 1) % 4;
                    Check(Propose(native, 1) && VotePending() && TvChannelOf(modifier) == prev,
                        $"Step {step}: host proposal keeps channel {prev} until P2 agrees.");
                    hostNet.Receive(MakeVoteMessage(RoundId(), 2, true, ChannelKey(native)), 2);
                    Check(!VotePending() && TvChannelOf(modifier) == expected && CurrentChannel() == expected && HorseChannel(native) == expected,
                        $"Step {step}: 2P consensus switches calamity to {expected}.");
                    AssertUnchanged($"2P step {step} (ch {expected})");
                }

                // Switch to War (2) and verify save/restore persistence.
                Check(Propose(native, 2), "Propose War (ch 2).");
                hostNet.Receive(MakeVoteMessage(RoundId(), 2, true, ChannelKey(native)), 2);
                Check(TvChannelOf(modifier) == 2 && HorseChannel(native) == 2, "Now on War (ch 2).");
                int savedChannel = TvChannelOf(modifier);
                JigsawCheckpoint.Capture(native, map);
                var savedJson = JsonSerializer.Deserialize<JigsawSave>(JsonSerializer.Serialize(map.CreateSave()))!;
                // Simulate channel field reset in static cache before reload.
                tvChannels.GetField("_current", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, 0);
                JigsawNativeSession.Restore(native);
                map = JigsawNativeSession.Current!.Map!;
                Sync(native);
                Check(TvChannelOf(modifier) == savedChannel && CurrentChannel() == savedChannel && HorseChannel(native) == savedChannel,
                    "Save/restore preserves selected calamity and re-syncs TV knob channel.");
                Check(map.Nodes.SequenceEqual(baselineNodes) && map.Edges.SequenceEqual(baselineEdges) &&
                    map.ShameRegions.OrderBy(p => p.Key).SequenceEqual(baselineRegions) &&
                    savedJson.ShameRegions != null &&
                    map.Nodes.Select(n => (n.Id, Hit: JigsawShameRegionVisuals.Hit(map, n.Center, true, n))).SequenceEqual(baselineHits),
                    "Save/restore preserves nodes, edges, machine rooms, industrial regions and hit coordinates.");

                // Fixed TV (tvboss) and paper modes disallow switching and suppress FullTime.
                stateType.GetProperty("TvFixed")!.SetValue(modifier, true);
                Check(!FullTime(native) && !CanSwitch(native) && !Apply(native, 3), "tvboss (TvFixed) blocks FullTime and switching.");
                stateType.GetProperty("TvFixed")!.SetValue(modifier, false);
                stateType.GetProperty("TvBossRun")!.SetValue(modifier, false);
                lookField.SetValue(null, "paper");
                Check(!FullTime(native) && !CanSwitch(native) && !Apply(native, 3), "paper mode blocks FullTime and switching.");
                stateType.GetProperty("TvBossRun")!.SetValue(modifier, true);
                lookField.SetValue(null, "tv");

                // Singleplayer direct knob turn through all 4 calamities: 2 -> 3 -> 0 -> 1 -> 2.
                var spPlayer = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
                var spMod = ModelDb.GetById<ModifierModel>(ModelDb.GetId(stateType)).ToMutable();
                stateType.GetProperty("TvBossRun")!.SetValue(spMod, true);
                stateType.GetProperty("TvFixed")!.SetValue(spMod, false);
                stateType.GetProperty("TvChannel")!.SetValue(spMod, 2);
                stateType.GetProperty("RegionNodes")!.SetValue(spMod, "sp_orig");
                var spRun = RunState.CreateForTest([spPlayer], [ModelDb.Act<Overgrowth>()], [spMod], seed: "SHAME_TV_SP");
                var spActs = (IList<ActModel>)spRun.Acts;
                spActs[0] = ModelDb.GetById<ActModel>(ModelDb.GetId(shameActType)).ToMutable();
                spActs[0].SetBossEncounter(bosses[0]);
                var spMapRef = new MinimalMap();
                spRun.Map = spMapRef;
                RunManager.Instance.CleanUp(false);
                RunManager.Instance.SetUpTest(spRun, new NetSingleplayerGameService());
                var spOrder = JigsawShameBosses.Order(spRun);
                var spMap = JigsawRun.CreateForAct(null, 74, 13, false, [1], [1], isShameAct: true,
                    firstEncounters: spOrder.Select(e => e.Id.Entry).ToArray());
                var spSession = JigsawNativeSession.Enable(spRun);
                typeof(JigsawNativeSession).GetMethod("SetActMap", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(spSession, [spMap, spOrder]);
                Check(spMap.ChooseEnd(1, EndChoice.Automatic).Success &&
                    spMap.FinishAutomatic(spMap.AutomaticOperation!, JigsawAutomatic.Solve(spMap, 0)).Success,
                    "Singleplayer Shame map finalized.");
                var spNodes = spMap.Nodes.ToArray();
                var spEdges = spMap.Edges.ToArray();
                var spRegions = spMap.ShameRegions.OrderBy(p => p.Key).ToArray();
                for (int i = 1; i <= 4; i++)
                {
                    int expected = (2 + i) % 4;
                    Check(Turn(spRun, 1) && TvChannelOf(spMod) == expected && CurrentChannel() == expected && HorseChannel(spRun) == expected,
                        $"Singleplayer Turn #{i} switches calamity to {expected}.");
                    Check(ReferenceEquals(spRun.Map, spMapRef) && RegionNodesOf(spMod) == "sp_orig" &&
                        spMap.Nodes.SequenceEqual(spNodes) && spMap.Edges.SequenceEqual(spEdges) &&
                        spMap.ShameRegions.OrderBy(p => p.Key).SequenceEqual(spRegions),
                        $"Singleplayer Turn #{i} preserves map, RegionNodes, nodes, edges and regions.");
                }
            }
            finally
            {
                BindVote(null);
                if (screen != null && GodotObject.IsInstanceValid(screen))
                {
                    screen.GetParent()?.RemoveChild(screen);
                    screen.QueueFree();
                }
                acts[0] = vanilla;
                RunManager.Instance.CleanUp(false);
                if (client.IsConnected) client.Disconnect(NetError.Quit);
                if (host.IsConnected) host.Disconnect(NetError.Quit);
            }
        }
        finally
        {
            lookField.SetValue(null, previousLook);
            tvLook.GetField("_staticAt", BindingFlags.Static | BindingFlags.NonPublic)?.SetValue(null, previousStatic);
            foreach (var type in injected)
                ModelDb.Remove(type);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }
}
