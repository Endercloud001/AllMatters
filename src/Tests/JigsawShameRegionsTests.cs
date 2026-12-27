using System.Collections;
using System.Runtime.Loader;
using System.Text.Json;
using AllMatters.Jigsaw;
using AllMatters.Jigsaw.Presentation;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

internal static class JigsawShameRegionsTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        yield return ("Jigsaw Shame regions draft by distance across gaps and chests without roads", Assignment);
        yield return ("Jigsaw Shame regions restore saved ownership and reject corrupt maps", Restore);
        yield return ("Jigsaw Shame regions cache contours and respect hover priority", Overlay);
        if (Environment.GetEnvironmentVariable("ALLMATTERS_SHAME_DLL") is { Length: > 0 } path && File.Exists(path))
            yield return ("Jigsaw Shame regions Workshop pending machine, bag, resident, archive and Boss", () => Workshop(path));
    }

    private static Task Assignment()
    {
        foreach (int count in new[] { 9, 10, 12, 15 })
        {
            var nodes = new List<JigsawNode>
            {
                new(0, null, JigsawRoom.Ancient, new(-5, 0)),
                new(4, 0, JigsawRoom.Treasure, new(2, 0)),
                new(5, 0, JigsawRoom.Boss, new(-5, 4)),
                new(6, 0, JigsawRoom.SecondBoss, new(-5, 8))
            };
            foreach (var kind in JigsawShameMachines.Kinds)
                nodes.Add(new((int)kind, 1, JigsawRoom.Combat, new(0, ((int)kind - 1) * 20)) { ShameMachine = kind });
            for (int i = 0; i < count; i++)
                nodes.Add(new(10 + i, 2, JigsawRoom.Unknown, new(4 + 2 * (i / 3), 20 * (i % 3))));
            var regions = JigsawShameRegions.Assign(nodes);
            var counts = JigsawShameMachines.Kinds.Select(kind => regions.Values.Count(k => k == kind) - 1);
            Check(counts.SequenceEqual(count switch { 9 => [3, 3, 3], 10 => [4, 3, 3], _ => new[] { 4, 4, 4 } }), $"Round-robin split for {count}.");
            foreach (var kind in JigsawShameMachines.Kinds)
            {
                var machine = nodes.Single(n => n.ShameMachine == kind);
                var assigned = nodes.Where(n => regions.GetValueOrDefault(n.Id) == kind && n.ShameMachine == null);
                Check(assigned.All(n => JigsawShameRegions.Distance(machine.Center, n.Center) <= 100),
                    $"Industrial {kind} remains a compact Manhattan cluster for {count}.");
            }
            Check(regions[10] == JigsawShameMachine.Furnace && !regions.Keys.Intersect([0, 4, 5, 6]).Any(), "A chest cannot block or join a region.");
            nodes.Reverse();
            Check(regions.SequenceEqual(JigsawShameRegions.Assign(nodes)), "Input order does not affect ownership.");
            var patches = JigsawShameRegionVisuals.Build(nodes, [], regions);
            Check(patches[0].Cells.Contains(new(4, 0)) && !patches[0].Cells.Contains(new(2, 0)) &&
                patches[0].Cells.Count > 5, "The visual bridge detours around the chest with no road input.");
        }
        var tie = new JigsawNode[]
        {
            new(1, 1, JigsawRoom.Combat, new(0, 0)) { ShameMachine = JigsawShameMachine.Furnace },
            new(2, 1, JigsawRoom.Combat, new(4, 0)) { ShameMachine = JigsawShameMachine.Traction },
            new(3, 1, JigsawRoom.Combat, new(8, 0)) { ShameMachine = JigsawShameMachine.Archive },
            new(11, 2, JigsawRoom.Rest, new(-2, 0)),
            new(10, 2, JigsawRoom.Rest, new(2, 0))
        };
        Check(JigsawShameRegions.Assign(tie)[10] == JigsawShameMachine.Furnace, "Equal grid distances prefer the smaller node ID.");
        return Task.CompletedTask;
    }

    private static JigsawRun Finalized()
    {
        // Six witness pieces supply 23 ordinary destinations plus one Boss.
        var map = JigsawRun.CreateForAct(null, 74, 24, false, isShameAct: true);
        Check(map.ChooseEnd(1, EndChoice.Automatic).Success, "Authorize automatic generation.");
        var result = map.FinishAutomatic(map.AutomaticOperation!, JigsawAutomatic.Solve(map, 0));
        Check(result.Success, $"Finalize real witness: {result.Reason}");
        Check(map.ShameRegions.Count == 15 && map.CompleteAncient(1).Success && map.Continue(1).Success, "Regions exist before exploration.");
        return map;
    }

    private static Task Restore()
    {
        var map = Finalized();
        var save = JsonSerializer.Deserialize<JigsawSave>(JsonSerializer.Serialize(map.CreateSave()))!;
        var regions = save.ShameRegions!;
        var neighbors = map.Nodes.Where(n => n.ShameMachine == null && regions.ContainsKey(n.Id)).ToArray();
        int a = neighbors.First(n => regions[n.Id] == JigsawShameMachine.Archive).Id;
        int b = neighbors.First(n => regions[n.Id] == JigsawShameMachine.Furnace).Id;
        (regions[a], regions[b]) = (regions[b], regions[a]);
        var restored = JigsawRun.Restore(save);
        Check(restored.ShameRegions.OrderBy(p => p.Key).SequenceEqual(regions.OrderBy(p => p.Key)) &&
            restored.ShameRegions[a] != map.ShameRegions[a], "Valid saved ownership wins over fresh distance assignment.");
        regions.Remove(a);
        Reject(save);
        Reject(save with { ShameRegions = null });
        regions[0] = JigsawShameMachine.Furnace;
        Reject(save);
        var ordinary = JigsawRun.Create(74).CreateSave();
        Check(ordinary.ShameRegions == null, "Non-Shame checkpoints omit ownership.");
        Reject(ordinary with { ShameRegions = regions });
        JigsawShameRegionNative.Install(typeof(Overgrowth));
        return Task.CompletedTask;

        static void Reject(JigsawSave corrupt)
        {
            try { JigsawRun.Restore(corrupt); }
            catch (ArgumentException ex) when (ex.Message.Contains("Shame regions", StringComparison.Ordinal)) { return; }
            throw new Exception("Invalid region checkpoint accepted.");
        }
    }

    private static Task Overlay()
    {
        var map = Finalized();
        var edges = map.Edges.ToArray();
        var patches = JigsawShameRegionVisuals.Patches(map);
        Check(patches.Length == 3 && ReferenceEquals(patches, JigsawShameRegionVisuals.Patches(map)) &&
            map.Edges.SequenceEqual(edges), "Cache is shared without mutating exploration paths.");
        foreach (var patch in patches)
        {
            Check(patch.Outline.Length > 0 && patch.Outline.All(e => !patch.Cells.Contains(e.Center + e.Normal)), "Only outer edges are drawn.");
            var machine = map.Nodes.Single(n => n.ShameMachine == patch.Kind);
            var neighbor = map.Nodes.First(n => n.ShameMachine == null && map.ShameRegions.GetValueOrDefault(n.Id) == patch.Kind);
            Check(JigsawShameRegionVisuals.Hit(map, machine.Center, true, machine) == patch.Kind &&
                JigsawShameRegionVisuals.Hit(map, neighbor.Center, true, neighbor) == null &&
                JigsawShameRegionVisuals.Hit(map, neighbor.Center, true, null) == patch.Kind &&
                JigsawShameRegionVisuals.Hit(map, machine.Center, false, machine) == null,
                "Blocked hover suppresses machine tips and ordinary nodes take priority over the region.");
        }
        for (int i = 0; i < patches.Length; i++)
            for (int j = i + 1; j < patches.Length; j++)
                Check(!patches[i].Cells.Overlaps(patches[j].Cells),
                    $"Industrial regions {patches[i].Kind} and {patches[j].Kind} must not overlap any grid cells.");

        // Tight side-by-side machines with interleaved residents must still produce strictly disjoint visual patches.
        var adjacentNodes = new JigsawNode[]
        {
            new(1, 1, JigsawRoom.Combat, new(0, 0)) { ShameMachine = JigsawShameMachine.Furnace },
            new(2, 1, JigsawRoom.Combat, new(2, 0)) { ShameMachine = JigsawShameMachine.Traction },
            new(3, 1, JigsawRoom.Combat, new(4, 0)) { ShameMachine = JigsawShameMachine.Archive },
            new(10, 2, JigsawRoom.Combat, new(4, 2)),
            new(11, 2, JigsawRoom.Combat, new(0, 2)),
            new(12, 2, JigsawRoom.Combat, new(2, 2))
        };
        var interleaved = new Dictionary<int, JigsawShameMachine>
        {
            [1] = JigsawShameMachine.Furnace,
            [2] = JigsawShameMachine.Traction,
            [3] = JigsawShameMachine.Archive,
            [10] = JigsawShameMachine.Furnace,
            [11] = JigsawShameMachine.Archive,
            [12] = JigsawShameMachine.Traction
        };
        var tightPatches = JigsawShameRegionVisuals.Build(adjacentNodes, [new(1, 10), new(3, 11), new(2, 12)], interleaved);
        for (int i = 0; i < tightPatches.Length; i++)
            for (int j = i + 1; j < tightPatches.Length; j++)
                Check(!tightPatches[i].Cells.Overlaps(tightPatches[j].Cells),
                    $"Tight interleaved regions {tightPatches[i].Kind} and {tightPatches[j].Kind} must never overlap.");
        return Task.CompletedTask;
    }

    private static Task Workshop(string path)
    {
        var assembly = AssemblyLoadContext.GetLoadContext(typeof(ActModel).Assembly)!.LoadFromAssemblyPath(Path.GetFullPath(path));
        Type Core(string name) => assembly.GetType("TheShame.Core.Shame" + name, true)!;
        var regions = Core("Regions");
        var state = Core("RegionState");
        var encounters = new[] { "Workshop", "Hospital", "Archive" }
            .Select(name => assembly.GetType($"TheShame.Monsters.Shame{name}MachineRoom", true)!).ToArray();
        var injected = encounters.Append(Core("Act")).Append(state).Where(t => !ModelDb.Contains(t)).ToArray();
        var harmony = new Harmony("AllMatters.Tests.ShameRegions");
        try
        {
            foreach (var type in injected)
                ModelDb.Inject(type);
            var modifier = ModelDb.GetById<ModifierModel>(ModelDb.GetId(state)).ToMutable();
            var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
            var native = RunState.CreateForTest([player], [ModelDb.Act<Overgrowth>()], [modifier], seed: "SHAME_REGIONS");
            RunManager.Instance.SetUpTest(native, new NetSingleplayerGameService());
            var acts = (IList<ActModel>)native.Acts;
            var vanilla = acts[0];
            try
            {
                acts[0] = ModelDb.GetById<ActModel>(ModelDb.GetId(Core("Act"))).ToMutable();
                JigsawShameRegionNative.Install(acts[0].GetType());
                object? Query(string name) => AccessTools.Method(regions, name, [typeof(IRunState)]).Invoke(null, [native]);
                int Active() => Convert.ToInt32(Query("ActiveRegion"));
                bool Resident()
                {
                    object[] args = [MapPointType.Unknown, RoomType.Monster];
                    bool original = (bool)AccessTools.Method(Core("ResidentRoomPatch"), "Prefix").Invoke(null, args)!;
                    return !original && (RoomType)args[1] == RoomType.Event;
                }
                Check(Active() == 0 && (int)Query("RunningCount")! == 0, "No Jigsaw session leaves native empty regions intact.");
                harmony.CreateClassProcessor(Core("EncounterOrderPatch")).Patch();
                harmony.CreateClassProcessor(Core("MachineBagPatch")).Patch();
                var map = Finalized();
                Reload();
                Check(((IEnumerable)Query("Present")!).Cast<object>().Select(x => x.ToString()).SequenceEqual(new[] { "Furnace", "Traction", "Archive" }) &&
                    (int)Query("RunningCount")! == 3, "Three running regions feed the Boss independently of native coordinates.");
#if STS2_PUBLIC
                var rooms = (RoomSet)AccessTools.Field(typeof(ActModel), "_rooms").GetValue(native.Act)!;
#else
                var rooms = native.Act.GetRoomsDebug();
#endif
                rooms.normalEncounters.Add(ModelDb.Encounter<SpinyToadNormal>());
                int machines = 0;
                bool archive = false;
                while (true)
                {
                    int id = map.AvailableDestinations.FirstOrDefault(candidate => !map.Visited.Contains(candidate) &&
                        map.Nodes.Single(n => n.Id == candidate).Room != JigsawRoom.Boss);
                    if (id == 0)
                        break;
                    var node = map.Nodes.Single(n => n.Id == id);
                    var entry = map.BeginEnter(id)!;
                    var kind = map.ShameRegions.GetValueOrDefault(id);
                    Check(Active() == (int)kind && (bool)Query("IsMachineRoom")! == node.ShameMachine.HasValue, "Pending room drives the native queries.");
                    if (node.ShameMachine.HasValue)
                    {
                        int before = rooms.normalEncountersVisited;
                        Check(native.Act.PullNextEncounter(RoomType.Monster).GetType() == encounters[(int)kind - 1], "NextNormal selects the matching machine encounter.");
                        native.Act.MarkRoomVisited(RoomType.Monster);
                        Check(rooms.normalEncountersVisited == before, "Machine visits preserve the normal bag.");
                        machines++;
                    }
                    Check(map.ConfirmEnter(entry.Id).Success && Active() == (int)kind, "Confirmed room keeps pending ownership.");
                    if (!archive && kind == JigsawShameMachine.Archive && node.ShameMachine == null)
                    {
                        native.PushRoom(new CombatRoom(ModelDb.Encounter<SpinyToadNormal>().ToMutable(), native));
                        bool Alternative() => (bool)AccessTools.Method(state, "AddArchiveAlternative")
                            .Invoke(modifier, [player, null, new List<CardRewardAlternative>()])!;
                        Check(Alternative() && !Resident(), "Running Archive offers removal and no resident.");
                        Query("Stop");
                        Check(!Alternative() && Resident() && (int)Query("RunningCount")! == 2, "Stopping Archive unlocks residents and removes one Boss region.");
                        Reload();
                        Check(Active() == 3 && Resident() && !Alternative() && (int)Query("RunningCount")! == 2 &&
                            (int)AccessTools.Property(state, "StoppedMask").GetValue(modifier)! == 8, "Restored membership reads the Workshop stop mask.");
                        native.PopCurrentRoom();
                        archive = true;
                    }
                    Check(map.CompleteRoom(entry.Id).Success && Active() == 0, "Completing the room clears the active region.");
                }
                Check(machines == 3 && archive, "Visited all machine rooms and an Archive neighbor.");
                acts[0] = vanilla;
                Check((int)Query("RunningCount")! == 0, "Other acts use native behavior even with an existing session.");

                void Reload()
                {
                    JigsawCheckpoint.Capture(native, map);
                    JigsawNativeSession.Restore(native);
                    map = JigsawNativeSession.Current!.Map!;
                }
            }
            finally
            {
                acts[0] = vanilla;
                RunManager.Instance.CleanUp(false);
            }
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            foreach (var type in injected)
                ModelDb.Remove(type);
        }
        return Task.CompletedTask;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }
}
