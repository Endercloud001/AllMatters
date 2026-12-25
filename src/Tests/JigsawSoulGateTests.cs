using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using AllMatters.Jigsaw;
using AllMatters.Jigsaw.Presentation;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves.Managers;
using MegaCrit.Sts2.Core.Saves.Migrations;
using MegaCrit.Sts2.Core.Saves.Test;
using MegaCrit.Sts2.Core.Unlocks;

internal static class JigsawSoulGateTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        yield return ("Jigsaw soul gates overlay and overlapping click priority", PriceInput);
        yield return ("Jigsaw soul gate tag lifecycle stays isolated by act", SoulGateTagLifecycle);
        yield return ("Jigsaw soul gates distance dead ends shared targets cap and exact budget", Selection);
        yield return ("Jigsaw soul gates two individually safe doors cannot block the last free path", Blockade);
        yield return ("Jigsaw soul gates manual automatic and free early ballot from another neighbor", Free);
        yield return ("Jigsaw soul gates full party changed ballot failed debit retry and saved shop", Retry);
        yield return ("Jigsaw soul gates failed damage hook reloads full native checkpoint", HookFailure);
        yield return ("Jigsaw soul gates real treasure late failure and successful native entry", NativeEntry);
        if (System.Environment.GetEnvironmentVariable("ALLMATTERS_GRAVEYARD_DLL") is { Length: > 0 } path)
            yield return ("Jigsaw soul gates Workshop native charge and boots isolation", () => Workshop(path));
        foreach (var test in JigsawVaultGateTests.Cases())
            yield return test;
    }

    private static void Check(bool condition, string reason) => NativeEventTests.Check(condition, reason);
    private static void Ok(JigsawResult result) => Check(result.Success, result.Reason);
    private static JigsawEdge[] Trunk() => [new(1, 0), new(1, 2), new(3, 2), new(3, 4)];

    private static JigsawSoulGate[] Select(JigsawEdge[] edges, int budget, params int[] rests)
    {
        var nodes = edges.SelectMany(e => new[] { e.First, e.Second }).Distinct().Select(id =>
            new JigsawNode(id, null, id == 0 ? JigsawRoom.Ancient : id == 99 ? JigsawRoom.Boss :
                rests.Contains(id) ? JigsawRoom.Rest : JigsawRoom.Combat, default)).ToArray();
        return JigsawRun.SelectSoulGates(nodes, edges, budget).ToArray();
    }

    private static Task SoulGateTagLifecycle()
    {
        var texture = ImageTexture.CreateFromImage(Image.CreateEmpty(40, 80, false, Image.Format.Rgba8));
        var bounds = JigsawScreen.SoulGateTextureBounds(new Rect2(10, 20, 80, 40), texture, 64);
        Check(Math.Abs(bounds.Size.Y - 69.12f) < .1f && Math.Abs(bounds.Size.X - 34.56f) < .1f, "Soul gate drawing bounds preserve texture aspect ratio at the compact scale.");
        var screen = JigsawScreen.Create(JigsawRun.Create(91), 1, () => { }, () => Task.CompletedTask, () => Task.CompletedTask, _ => Task.CompletedTask, () => { }, new MemoryJigsawTutorialProfile { Sentence = 6 }, nativeAct: ModelDb.Act<Overgrowth>());
        var tags = (System.Collections.IDictionary)AccessTools.Field(typeof(JigsawScreen), "soulGateTags").GetValue(screen)!;
        var stale = new Control(); tags["stale"] = stale; screen.AddChild(stale);
        AccessTools.Method(typeof(JigsawScreen), "SyncSoulGateTags").Invoke(screen, null);
        Check(tags.Count == 0, "Non-Graveyard sync clears every soul gate tag.");
        screen.Free(); texture.Dispose();
        return Task.CompletedTask;
    }
    private static Task Selection()
    {
        JigsawEdge[] edges = [.. Trunk(), new(4, 99), new(5, 4), new(6, 5), new(6, 7), new(8, 4),
            new(4, 9), new(4, 10), new(4, 11)];
        var gates = Select(edges, 5, 4, 5, 6, 8, 9, 10, 11);
        Check(gates.Length == 4 && gates.Any(g => g.Connects(5, 6)) && !gates.Any(g => g.Connects(6, 7)) &&
            gates.Count(g => g.Touches(4)) == 3, "Distance four is ineligible. Five prefers its exit and occupies both eligible ends. Dead ends can share an ordinary neighbor.");
        Check(gates.SequenceEqual(Select(edges.Reverse().Select(e => new JigsawEdge(e.Second, e.First)).ToArray(),
            5, 4, 5, 6, 8, 9, 10, 11)), "Edge order and orientation cannot change doors.");
        var small = JigsawScreen.SoulPriceBounds(new(10, 20), new(90, 20), 40);
        var large = JigsawScreen.SoulPriceBounds(new(20, 40), new(180, 40), 80);
        Check(small.HasPoint(new(50, 20)) && !small.HasPoint(new(10, 20)) && large.Size == small.Size * 2 &&
            large.GetCenter() == small.GetCenter() * 2, "Price hover and drawing scale together at the edge midpoint.");
        return Task.CompletedTask;
    }

    private static Task Blockade()
    {
        JigsawEdge[] edges = [.. Trunk(), new(4, 5), new(4, 6), new(5, 7), new(6, 7), new(7, 99),
            new(4, 8), new(8, 9), new(9, 7)];
        Check(Select(edges, 7, 5).Length == 1 && Select(edges, 7, 6).Length == 1 &&
            Select(edges, 7, 5, 6).Length == 1 && Select(edges, 8, 5, 6).Length == 2,
            "Both doors together require the eight-step detour. Seven allows either door alone.");
        return Task.CompletedTask;
    }

    private static RunState Native(int count = 2) => RunState.CreateForTest(new ulong[] { 1, 2 }.Take(count).Select(id =>
        Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, id)).ToList(),
        acts: [ModelDb.Act<Overgrowth>()], seed: "GATES");

    private static JigsawRun Ready(IJigsawSoulParty? party, bool manual = false, bool solo = false, int seed = 75, ulong[]? players = null)
    {
        var map = JigsawRun.Create(seed, players: players ?? (solo ? [1UL] : [1UL, 2UL]));
        map.SoulParty = party;
        var layout = map.AutomaticWitness!;
        if (manual)
        {
            foreach (var place in layout.Placements)
            {
                Ok(map.Take(1, place.PieceId));
                for (int i = 0; i < place.Rotation; i++)
                    Ok(map.Rotate(1));
                Ok(map.Drop(1, place.Anchor));
            }
            foreach (var edge in layout.Edges)
                Ok(map.AddEdge(1, edge.Second, edge.First));
        }
        Check(map.SoulGates.Count == 0, "Editing is gate-free.");
        foreach (ulong id in map.ActivePlayers)
            Ok(map.ChooseEnd(id, manual ? EndChoice.Manual : EndChoice.Automatic));
        Ok(manual ? map.Inspect() : map.FinishAutomatic(map.AutomaticOperation!, layout));
        Check(map.SoulGates.Any(g => g.Connects(9, 11)) == (party != null), "Only the Graveyard guards the witness exit before Ancient.");
        foreach (ulong id in map.ActivePlayers)
            Ok(map.CompleteAncient(id));
        foreach (ulong id in map.ActivePlayers)
            Ok(map.Continue(id));
        foreach (int node in new[] { 5, 6, 7, 8, 10, 9 })
        {
            var entry = map.BeginEnter(node)!;
            Ok(map.ConfirmEnter(entry.Id));
            Ok(map.CompleteRoom(entry.Id));
        }
        return map;
    }

    internal static JigsawRun PendingTreasure(ulong[] players)
    {
        int seed = Enumerable.Range(1, 256).First(i => JigsawPool.Create(i, false)[2].Nodes[2].Room == JigsawRoom.Treasure);
        var map = Ready(new Funded(), seed: seed, players: players);
        Check(map.BeginEnter(11) != null && map.PaymentPending, "A paid treasure is pending in the multiplayer save.");
        return map;
    }

    private sealed class Funded : IJigsawSoulParty
    {
        public bool CanPay() => true;
        public Task<Action?> TryPay() => throw new InvalidOperationException("Fixture must not confirm payment.");
    }

    private static async Task PriceInput()
    {
        using var atlases = HeadlessTestSetup.LoadAtlases("ui_atlas", "compressed");
        HeadlessUiHost.EnsureInputActions();
        var tree = (SceneTree)Engine.GetMainLoop();
        var size = tree.Root.Size;
        var map = JigsawRun.Restore(Ready(new Funded()).CreateSave() with { SoulGates = [new(9, 13)] });
        map.SoulParty = new Funded();
        var view = JigsawScreen.Create(map, 1, () => {}, () => Task.CompletedTask, () => Task.CompletedTask,
            _ => Task.CompletedTask, () => {}, new MemoryJigsawTutorialProfile { Sentence = 6 });
        var votes = new List<int>();
        view.VoteRequested = node => { votes.Add(node); return JigsawResult.Ok; };
        try
        {
            tree.Root.Size = new Vector2I(1280, 720);
            await HeadlessUiHost.Mount(view);
            view.Refresh();
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            var canvas = view.MapControl;
            Vector2 At(int id) => view.GridToCanvas(map.Nodes.Single(n => n.Id == id).Center);
            view.PanBy(canvas.Size / 2 - At(13));
            bool roads = false, prices = false;
            canvas.Draw += () => roads = true;
            view.SoulPricesDrawn += target => prices = roads && target is JigsawOverlay layer &&
                layer.GetParent() == canvas && layer.ZIndex > 0;
            canvas.QueueRedraw();
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            Check(prices, "Prices draw in the front overlay after the road canvas.");
            var edge = At(9) - At(13);
            Check(Math.Abs(edge.Y) < .01f && Math.Abs(edge.Length() - 2 * view.DrawingCell) < .01f, "The short horizontal edge overlaps the node hit area.");
            void Click(Vector2 local, int? hit)
            {
                var position = canvas.GetGlobalTransformWithCanvas() * local;
                tree.Root.PushInput(new InputEventMouseMotion { Position = position, GlobalPosition = position }, true);
                Check(view.HitNodeAtScreen(position) == hit, "Node hover respects price priority.");
                foreach (bool pressed in new[] { true, false })
                    tree.Root.PushInput(new InputEventMouseButton { Position = position, GlobalPosition = position,
                        ButtonIndex = MouseButton.Left, Pressed = pressed }, true);
            }
            Click(At(13) + edge * .25f, null);
            Check(votes.Count == 0, "Clicking the overlap does not vote.");
            Click(At(13), 13);
            Check(votes.SequenceEqual(new[] { 13 }), "The remaining node area votes exactly once.");
        }
        finally { view.Free(); tree.Root.Size = size; }
    }

    private sealed class NoPayment : IJigsawSoulParty
    {
        public bool CanPay() => false;
        public Task<Action?> TryPay() => throw new InvalidOperationException("Free route attempted payment.");
    }

    private static Task Free()
    {
        Check(Ready(null).SoulGates.Count == 0, "Vanilla is unchanged.");
        var map = Ready(new NoPayment(), true);
        Check(!map.VotingDestinations.Contains(11) && map.BeginEnter(11) == null, "Closed from 9 alone.");
        var detour = map.BeginEnter(12)!;
        Ok(map.ConfirmEnter(detour.Id));
        Ok(map.RecordRoomCompletion(1));
        Ok(map.VoteDestination(1, 11));
        Ok(map.RecordRoomCompletion(2));
        Ok(map.VoteDestination(2, 11));
        Ok(map.FinalizeDestination(11));
        Check(map.PendingEntry!.SourceEdge!.Connects(12, 11), "Early ballots see the current room's free approach.");
        Ok(map.ConfirmEnter(map.PendingEntry.Id));
        Check(map.SoulGates.All(g => !g.Used), "Free entry leaves all doors closed.");
        return Task.CompletedTask;
    }

    private static async Task Retry()
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        var run = Native();
        RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService());
        try { await Retry(run); }
        finally { RunManager.Instance.CleanUp(false); }
    }

    private static async Task Retry(RunState run)
    {
        run.AddVisitedMapCoord(new MapCoord(0, 0));
        run.AppendToMapPointHistory(MapPointType.Shop, RoomType.Shop, null);
        var history = run.CurrentMapPointHistoryEntry!;
        var players = run.Players;
        var souls = new Dictionary<ulong, int> { [1] = 3, [2] = 2 };
        bool fail = true;
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var party = new JigsawGraveyardGates(run, _ => players.All(p => souls[p.NetId] >= 3 && p.Creature.CurrentHp > 10),
            p => souls[p.NetId], (p, n) =>
            {
                souls[p.NetId] -= n;
                return true;
            }, (id, n) => souls[id] += n, _ => { }, async player =>
            {
                await JigsawGraveyardGates.Damage(player);
                if (fail && player.NetId == 2)
                {
                    waiting.SetResult();
                    await resume.Task;
                    throw new IOException("Injected failure after the second real damage command.");
                }
            });
        foreach (var player in players)
            player.Creature.SetCurrentHpInternal(11);
        var map = Ready(party);
        Check(!map.VoteDestination(1, 11).Success && !map.AvailableDestinations.Contains(11) && map.BeginEnter(11) == null,
            "One short balance excludes the entire party.");
        souls[2] = 3;
        Ok(map.VoteDestination(1, 12));
        Ok(map.VoteDestination(1, 11));
        Ok(map.VoteDestination(1, 11));
        Ok(map.VoteDestination(2, 11));
        players[1].Creature.SetCurrentHpInternal(10);
        Check(!map.FinalizeDestination(11).Success && map.PendingEntry == null, "Ten HP at finalization is insufficient.");
        players[1].Creature.SetCurrentHpInternal(11);
        Ok(map.FinalizeDestination(11));
        var pending = map.PendingEntry!;
        Check(pending.SourceEdge!.Connects(9, 11) && souls.Values.All(n => n == 3), "Paid approach is reserved without charging.");
        var checkpoint = RoundTrip(map);
        Ok(map.AbandonEntry(pending.Id));
        Check(!map.ConfirmEnter(pending.Id).Success && map.SoulGates.All(g => !g.Used), "Abandoned callbacks cannot charge.");
        map = checkpoint;
        map.SoulParty = party;
        var payment = map.PayForEntry(pending.Id);
        await Task.WhenAny(waiting.Task, payment);
        Check(waiting.Task.IsCompleted && players.All(p => history.GetEntry(p.NetId).DamageTaken == 10) &&
            !await map.PayForEntry(pending.Id) && !map.ConfirmEnter(pending.Id).Success,
            "Real damage is recorded for both owners. Repeated confirmation cannot charge or open during the await.");
        resume.SetResult();
        Check(!await payment && !map.ConfirmEnter(pending.Id).Success && map.PendingEntry == pending && map.Steps == 6 &&
            players.All(p => history.GetEntry(p.NetId).DamageTaken == 0) &&
            map.SoulGates.All(g => !g.Used) && souls.Values.All(n => n == 3) && players.All(p => p.Creature.CurrentHp == 11),
            "A failed second debit restores the first player's souls and health.");
        fail = false;
        map.RollbackPayment();
        Check(await map.PayForEntry(pending.Id), "Retry can settle the saved edge.");
        Ok(map.ConfirmEnter(pending.Id));
        Check(!map.ConfirmEnter(pending.Id).Success && map.Steps == 7 && map.SoulGates.Single(g => g.Used).Connects(9, 11),
            "Exactly one confirmation opens the actual edge.");
        Ok(map.RecordResolvedRoom(11, JigsawRoom.Shop));
        Ok(map.CompleteRoom(pending.Id));
        map = RoundTrip(map);
        map.SoulParty = party;
        Ok(map.ConfirmEnter(map.BeginEnter(11)!.Id));
        Check(map.Steps == 8 && souls.Values.All(n => n == 0) &&
            players.All(p => p.Creature.CurrentHp == 1 && history.GetEntry(p.NetId).DamageTaken == 10),
            "Both paid exactly three souls and ten HP including the saved shop revisit.");

        static JigsawRun RoundTrip(JigsawRun m) =>
            JigsawRun.Restore(JsonSerializer.Deserialize<JigsawSave>(JsonSerializer.Serialize(m.CreateSave()))!);
    }

    private static async Task NativeEntry()
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        using var atlases = HeadlessTestSetup.LoadAtlases("card_atlas", "relic_atlas");
        int seed = Enumerable.Range(1, 256).First(i => JigsawPool.Create(i, false)[2].Nodes[2].Room == JigsawRoom.Treasure);
        foreach (bool fail in new[] { true, false })
        {
            var native = Native(1);
            var io = new MockGodotFileIo("Jigsaw-soul-gate-memory-only");
            var saves = new RunSaveManager(116, io, new MigrationManager(io), forceSynchronous: true);
            var previousSave = JigsawNativeSaveHost.Save;
            RunManager.Instance.SetUpTest(native, new NetSingleplayerGameService());
            try
            {
                JigsawNativeSaveHost.Save = room => saves.SaveRun(RunManager.Instance.ToSave(room), false);
                RunManager.Instance.GenerateRooms();
                await RunManager.Instance.GenerateMap();
                native.AddVisitedMapCoord(native.Map.StartingMapPoint.coord);
                native.AppendToMapPointHistory(MapPointType.Ancient, RoomType.Event, null);
                native.PushRoom(new MapRoom());
                int hp = native.Players[0].Creature.CurrentHp, souls = 3;
                var party = new JigsawGraveyardGates(native, _ => souls >= 3, _ => souls,
                    (_, cost) => (souls -= cost) >= 0, (_, amount) => souls += amount, _ => { });
                JigsawCheckpoint.Capture(native, Ready(party, solo: true, seed: seed));
                JigsawNativeSession.Restore(native);
                var session = JigsawNativeSession.Current!;
                var map = session.Map!;
                map.SoulParty = party;
                JigsawEntryFailureHost.Late = fail;
                bool thrown = false;
                try { await session.Enter(11); }
                catch (IOException error) when (error.Message.Contains("Injected failure after RoomEntered")) { thrown = true; }
                Check(saves.LoadRunSave().SaveData != null, "Native travel writes a readable isolated run save.");
                Check(thrown == fail && native.CurrentRoom is TreasureRoom && souls == (fail ? 3 : 0) &&
                    native.Players[0].Creature.CurrentHp == hp - (fail ? 0 : 10) && map.Steps == (fail ? 6 : 7) &&
                    map.SoulGates.Any(g => g.Used) == !fail && (session.FailedEntryCheckpoint != null) == fail,
                    "Late native failure retains the closed door and untouched party. Only a completed native load charges.");
            }
            finally
            {
                JigsawNativeSaveHost.Save = previousSave;
                JigsawEntryFailureHost.Reset();
                RunManager.Instance.CleanUp(false);
            }
        }
    }

    private static async Task HookFailure()
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        var run = Native(1);
        RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService());
        try
        {
            RunManager.Instance.GenerateRooms();
            await RunManager.Instance.GenerateMap();
            run.AppendToMapPointHistory(MapPointType.Ancient, RoomType.Event, null);
            run.AddVisitedMapCoord(new MapCoord(0, 0));
            int gold = run.Players[0].Gold, hp = run.Players[0].Creature.CurrentHp, souls = 3;
            var party = new JigsawGraveyardGates(run, _ => souls >= 3, _ => souls,
                (_, cost) => (souls -= cost) >= 0, (_, amount) => souls += amount, _ => { }, async player =>
                {
                    await JigsawGraveyardGates.Damage(player);
                    player.Gold += 13;
                    throw new IOException("Injected post-damage side effect.");
                });
            var map = Ready(party, solo: true);
            var pending = map.BeginEnter(11)!;
            JigsawCheckpoint.Capture(run, map);
            JigsawNativeSession.Restore(run);
            var checkpoint = RunManager.Instance.ToSave(null);
            JigsawNativeSession.Restore(run, checkpoint: checkpoint);
            var session = JigsawNativeSession.Current!;
            session.Map!.SoulParty = party;
            run.AppendToMapPointHistory(MapPointType.Shop, RoomType.Shop, null);
            run.PushRoom(new MerchantRoom());
            await session.ConfirmPaidRestore();
            Check(run.Players[0].Gold == gold + 13 && session.FailedEntryCheckpoint != null &&
                session.Map.PendingEntry == pending && souls == 3, "Failure must retain the full source after the hook mutated another field.");
            var saved = RunManager.Instance.ToSave(null);
            var restored = RunState.FromSerializable(JigsawSaveSource.Copy(saved));
            Check(restored.Players[0].Gold == gold && restored.Players[0].Creature.CurrentHp == hp &&
                restored.MapPointHistory[0].Count == 1 && JigsawCheckpoint.Slot.TryGet(restored, out var data) &&
                data.Map?.PendingEntry == pending && data.Map.SoulGates!.All(g => !g.Used),
                "The native failed-entry save restores prior gold, HP, history and closed door from the same point.");
        }
        finally { RunManager.Instance.CleanUp(false); }
    }

    private static async Task Workshop(string path)
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        var assembly = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!.LoadFromAssemblyPath(Path.GetFullPath(path));
        var native = Native();
        RunManager.Instance.SetUpTest(native, new NetSingleplayerGameService());
        var acts = (IList<ActModel>)native.Acts;
        var original = acts[0];
        try
        {
            acts[0] = (ActModel)RuntimeHelpers.GetUninitializedObject(assembly.GetType("Graveyard.Core.Acts.Graveyard", true)!);
            var state = (ModifierModel)Activator.CreateInstance(assembly.GetType("Graveyard.Core.Souls.GraveyardSoulState", true)!)!;
            AccessTools.PropertySetter(typeof(RunState), "Modifiers").Invoke(native, [new[] { state }]);
            var balances = AccessTools.Property(state.GetType(), "GraveyardSoulCounts");
            balances.SetValue(state, "1=3;2=2");
            var party = JigsawGraveyardGates.Bind(native)!;
            var map = Ready(party);
            Check(map.BeginEnter(11) == null, "The real Workshop balance of player two blocks entry.");
            balances.SetValue(state, "1=3;2=3");
            var hp = native.Players.Select(p => p.Creature.CurrentHp).ToArray();
            var pending = map.BeginEnter(11)!;
            Check(await map.PayForEntry(pending.Id), "Workshop payment succeeds.");
            Ok(map.ConfirmEnter(pending.Id));
            Check((string)balances.GetValue(state)! == "1=0;2=0" && native.Players.Select(p => p.Creature.CurrentHp).SequenceEqual(hp.Select(n => n - 10)),
                "Workshop modifier and both real creatures pay once.");
        }
        finally
        {
            acts[0] = original;
            RunManager.Instance.CleanUp(false);
        }
        Isolation(assembly);
    }

#if STS2_PUBLIC
    // Graveyard 1.1.7's Get references BlitzActMap, absent from public 0.107.
    // Supply the colliding native edge at Find and keep the real boots logic.
    private static object? publicGate;
    private static bool PublicMap(ref object __result)
    {
        __result = publicGate!;
        return false;
    }
#endif

    private static void Isolation(System.Reflection.Assembly assembly)
    {
        var run = Native(1);
        RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService());
        Type Souls(string name) => assembly.GetType("Graveyard.Core.Souls." + name, true)!;
        var acts = (IList<ActModel>)run.Acts;
        var original = acts[0];
        var cache = (System.Collections.IDictionary)AccessTools.Field(Souls("GraveyardSoulGates"), "Cache").GetValue(null)!;
        var key = ((ulong)run.Rng.Seed, 0, false);
        var old = cache[key];
        var owner = AccessTools.Field(Souls("GraveyardSoulHooks"), "_run");
        var previous = owner.GetValue(null);
#if STS2_PUBLIC
        var compatibility = new Harmony("AllMatters.Tests.SoulGateMap");
#endif
        try
        {
            var boots = (WingedBoots)ModelDb.Relic<WingedBoots>().ToMutable();
            run.Players[0].AddRelicInternal(boots);
            var first = JigsawEntryProjection.Append(run.Map, 1, JigsawRoom.Shop);
            var second = JigsawEntryProjection.Append(first.Map, 2, JigsawRoom.Shop);
            run.Map = second.Map;
            first.Point.AddChildPoint(second.Point);
            var a = first.Point.coord;
            var b = second.Point.coord;
            acts[0] = (ActModel)RuntimeHelpers.GetUninitializedObject(assembly.GetType("Graveyard.Core.Acts.Graveyard", true)!);
            owner.SetValue(null, run);
            var gate = Souls("SoulGate");
            var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(gate))!;
            list.Add(Activator.CreateInstance(gate, a, b));
            cache[key] = list;
#if STS2_PUBLIC
            publicGate = list[0];
            compatibility.Patch(AccessTools.Method(Souls("GraveyardSoulGates"), "Find", [typeof(IRunState), typeof(MapCoord), typeof(MapCoord)]),
                prefix: new HarmonyMethod(typeof(JigsawSoulGateTests), nameof(PublicMap)));
#endif
            run.AddVisitedMapCoord(a);
            JigsawCheckpoint.Capture(run, JigsawRun.Create(75));
            JigsawNativeSession.Restore(run);
            var state = (ModifierModel)Activator.CreateInstance(Souls("GraveyardSoulState"))!;
            AccessTools.PropertySetter(typeof(RunState), "Modifiers").Invoke(run, [new[] { state }]);
            var balances = AccessTools.Property(state.GetType(), "GraveyardSoulCounts");
            balances.SetValue(state, "1=3");
            var prefix = AccessTools.Method(Souls("GraveyardGateChargePatch"), "Prefix");
            Check((bool)prefix.Invoke(null, [RunManager.Instance, b, null])! && (string)balances.GetValue(state)! == "1=3",
                "Projected native toll cannot divert or charge Jigsaw travel.");
            run.AddVisitedMapCoord(b);
            var fly = AccessTools.Method(Souls("GraveyardSoulHooks"), "BootsOverUnpaidGate");
            fly.Invoke(null, null);
            Check(boots.TimesUsed == 0, "Projected unpaid gate must not consume boots.");
            JigsawNativeSession.Current!.Close();
            fly.Invoke(null, null);
            Check(boots.TimesUsed == 1, "The same real gate consumes boots outside Jigsaw.");
        }
        finally
        {
#if STS2_PUBLIC
            compatibility.UnpatchAll(compatibility.Id);
            publicGate = null;
#endif
            if (old == null) cache.Remove(key); else cache[key] = old;
            owner.SetValue(null, previous);
            acts[0] = original;
            RunManager.Instance.CleanUp(false);
        }
    }
}

