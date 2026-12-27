using System.Collections;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using AllMatters.Jigsaw;
using AllMatters.Jigsaw.Presentation;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves.Managers;
using MegaCrit.Sts2.Core.Saves.Migrations;
using MegaCrit.Sts2.Core.Saves.Test;
using MegaCrit.Sts2.Core.Unlocks;

internal static class JigsawVaultGateTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        yield return ("Jigsaw Vault toll distance dead ends entry priority exit fallback shared targets cap and budget", Selection);
        yield return ("Jigsaw Vault toll two individually safe doors cannot block the last free path", Blockade);
        yield return ("Jigsaw Vault toll manual automatic free bypass and closed door preservation", Free);
        yield return ("Jigsaw Vault toll mismatched gate kind rejects restore and blocks wrong debit", MismatchedKind);
        yield return ("Jigsaw Vault toll price overlay renders and scales", PriceInput);
        yield return ("Jigsaw Vault toll party gold ledger debit rollback retry and save restore", Retry);
        yield return ("Jigsaw Vault toll ordinary act rejects VaultToll save", OrdinaryActRejectsVaultToll);
        if (System.Environment.GetEnvironmentVariable("ALLMATTERS_VAULT_DLL") is { Length: > 0 } path)
        {
            yield return ("Jigsaw Vault toll Workshop native ledger charge and toll isolation", () => Workshop(path));
#if !STS2_PUBLIC
            yield return ("Jigsaw Vault toll Workshop real ticket pre-roll restore and post-save reload", () => RealTicketSaveRecovery(path));
#else
            Console.WriteLine("LIMIT: public v0.107.1 lacks ModelIdSerializationCache/SavedProperty support for VaultAdmissionTicket pre-roll restore.");
#endif
        }
    }

    private static void Check(bool condition, string reason) => NativeEventTests.Check(condition, reason);
    private static void Ok(JigsawResult result) => Check(result.Success, result.Reason);
    private static JigsawEdge[] Trunk() => [new(1, 0), new(1, 2), new(3, 2), new(3, 4)];

    private static JigsawSoulGate[] Select(JigsawEdge[] edges, int budget, int[] rests, int[] treasures)
    {
        var nodes = edges.SelectMany(e => new[] { e.First, e.Second }).Distinct().Select(id =>
            new JigsawNode(id, null, id == 0 ? JigsawRoom.Ancient : id == 99 ? JigsawRoom.Boss :
                rests.Contains(id) ? JigsawRoom.Rest :
                treasures.Contains(id) ? JigsawRoom.Treasure : JigsawRoom.Combat, default)).ToArray();
        return JigsawRun.SelectSoulGates(nodes, edges, budget, kind: JigsawGateKind.VaultToll).ToArray();
    }

    private static Task Selection()
    {
        // Distance: 0=0, 1=1, 2=2, 3=3, 4=4, 5=5(T), 6=6(R), 7=7(C), 8=5(R dead-end), 9/10/11=5(T dead-ends)
        JigsawEdge[] edges = [.. Trunk(), new(4, 99), new(5, 4), new(6, 5), new(6, 7), new(8, 4),
            new(4, 9), new(4, 10), new(4, 11)];
        var gates = Select(edges, 5, [4, 6, 8], [5, 9, 10, 11]);
        Check(gates.Length == 4 &&
            gates.All(g => g.Kind == JigsawGateKind.VaultToll) &&
            gates.Any(g => g.Connects(4, 5)) &&
            gates.Any(g => g.Connects(6, 7)) &&
            !gates.Any(g => g.Connects(5, 6)) &&
            gates.Count(g => g.Touches(4)) == 3,
            "Distance four is ineligible. Five (Treasure) prefers its entry edge (4,5); six (Rest) cannot share occupied target five so falls back to exit (6,7). Dead ends can share ordinary distance-four neighbor four up to the cap of four.");
        Check(gates.SequenceEqual(Select(edges.Reverse().Select(e => new JigsawEdge(e.Second, e.First)).ToArray(),
            5, [4, 6, 8], [5, 9, 10, 11])), "Edge order and orientation cannot change Vault toll doors.");

        // Entry edge on the only Boss route cannot close; fallback to a non-blocking exit edge.
        JigsawEdge[] fallbackEdges = [.. Trunk(), new(4, 5), new(5, 6), new(6, 99), new(5, 7)];
        var fallback = Select(fallbackEdges, 7, [], [5]);
        Check(fallback.Length == 1 && fallback[0].Connects(5, 7),
            "When entry edge (4,5) would block the only free Boss route, Vault falls back to exit branch (5,7).");

        // Tight budget with no non-blocking edge yields zero gates.
        JigsawEdge[] corridorEdges = [.. Trunk(), new(4, 5), new(5, 99)];
        Check(Select(corridorEdges, 6, [], [5]).Length == 0,
            "A Vault act may place zero gates when every candidate edge would block the Boss route.");

        // Check gate display metadata.
        var closedVault = new JigsawSoulGate(4, 5, false, JigsawGateKind.VaultToll);
        var openVault = closedVault with { Used = true };
        var closedSoul = new JigsawSoulGate(4, 5, false, JigsawGateKind.Soul);
        var (vLines, vDesc) = JigsawScreen.DescribeGate(closedVault);
        var (voLines, voDesc) = JigsawScreen.DescribeGate(openVault);
        var (sLines, sDesc) = JigsawScreen.DescribeGate(closedSoul);
        Check(vLines.SequenceEqual(new[] { "20", "金币" }) && vDesc.Contains("20") && vDesc.Contains("0.5") &&
            voLines.SequenceEqual(new[] { "已开" }) && voDesc.Contains("免费") &&
            sLines.SequenceEqual(new[] { "3魂", "10血" }) && sDesc.Contains("灵魂"),
            "Vault and Graveyard price labels and tooltips stay distinct.");
        return Task.CompletedTask;
    }

    private static Task Blockade()
    {
        JigsawEdge[] edges = [.. Trunk(), new(4, 5), new(4, 6), new(5, 7), new(6, 7), new(7, 99),
            new(4, 8), new(8, 9), new(9, 7)];
        Check(Select(edges, 7, [5], []).Length == 1 && Select(edges, 7, [], [6]).Length == 1 &&
            Select(edges, 7, [5], [6]).Length == 1 && Select(edges, 8, [5], [6]).Length == 2,
            "Both Vault toll doors together require the eight-step detour. Exact budget seven allows only one door; eight allows both.");
        return Task.CompletedTask;
    }

    private static RunState Native(int count = 2) => RunState.CreateForTest(new ulong[] { 1, 2 }.Take(count).Select(id =>
        Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, id)).ToList(),
        acts: [ModelDb.Act<Overgrowth>()], seed: "VAULT");

    private static int TreasureSeed() =>
        Enumerable.Range(1, 1024).First(i =>
        {
            var pool = JigsawPool.Create(i, false);
            return pool[2].Nodes[1].Room != JigsawRoom.Treasure &&
                pool[2].Nodes[2].Room == JigsawRoom.Treasure &&
                pool[3].Nodes[1].Room != JigsawRoom.Treasure &&
                pool[3].Nodes[2].Room != JigsawRoom.Treasure &&
                pool[3].Nodes[3].Room != JigsawRoom.Treasure;
        });

    private static JigsawRun Ready(IJigsawSoulParty? party, bool manual = false, bool solo = false, int? seed = null, ulong[]? players = null)
    {
        int resolvedSeed = seed ?? TreasureSeed();
        var map = JigsawRun.Create(resolvedSeed, players: players ?? (solo ? [1UL] : [1UL, 2UL]));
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
        if (party?.GateKind == JigsawGateKind.VaultToll)
            Check(map.SoulGates.Count == 3 &&
                map.SoulGates.All(g => g.Kind == JigsawGateKind.VaultToll) &&
                map.SoulGates.Any(g => g.Connects(9, 10)) &&
                map.SoulGates.Any(g => g.Connects(11, 12)) &&
                map.SoulGates.Any(g => g.Connects(13, 14)),
                "Vault selects Rest entry (9,10), Treasure entry (11,12), and Rest exit fallback (13,14) on the witness layout.");
        else if (party == null)
            Check(map.SoulGates.Count == 0, "Vanilla has no gates.");
        foreach (ulong id in map.ActivePlayers)
            Ok(map.CompleteAncient(id));
        foreach (ulong id in map.ActivePlayers)
            Ok(map.Continue(id));
        foreach (int node in new[] { 5, 6, 7, 8, 10 })
        {
            var entry = map.BeginEnter(node)!;
            Ok(map.ConfirmEnter(entry.Id));
            Ok(map.CompleteRoom(entry.Id));
        }
        return map;
    }

    private sealed class FundedVault : IJigsawSoulParty
    {
        public JigsawGateKind GateKind => JigsawGateKind.VaultToll;
        public bool CanPay() => true;
        public Task<Action?> TryPay() => throw new InvalidOperationException("Fixture must not confirm payment.");
    }

    private sealed class SwitchableVault(bool canPay) : IJigsawSoulParty
    {
        public bool Affordable { get; set; } = canPay;
        public int PayAttempts { get; private set; }
        public JigsawGateKind GateKind => JigsawGateKind.VaultToll;
        public bool CanPay() => Affordable;
        public Task<Action?> TryPay()
        {
            PayAttempts++;
            return Affordable
                ? Task.FromResult<Action?>(() => { })
                : throw new InvalidOperationException("Free route attempted payment.");
        }
    }

    private static async Task Free()
    {
        Check(Ready(null).SoulGates.Count == 0, "Vanilla is unchanged.");
        var autoMap = Ready(new FundedVault(), manual: false);
        Check(autoMap.SoulGates.Any(g => g.Kind == JigsawGateKind.VaultToll && g.Connects(9, 10)),
            "Automatic finalization creates Vault toll gates with entry priority.");

        var party = new SwitchableVault(false);
        var map = Ready(party, manual: true);
        Check(party.PayAttempts == 0 && !map.VotingDestinations.Contains(9) && map.BeginEnter(9) == null &&
            map.VotingDestinations.Contains(12),
            "Paid-only Rest entry (9,10) is closed when the party cannot afford 20 gold while free neighbor 12 remains open.");

        // Cross (9,10) once while funded to reach 13, then test the free detour around closed exit gate (13,14).
        party.Affordable = true;
        var paid = map.BeginEnter(9)!;
        Check(await map.PayForEntry(paid.Id), "Initial entry across (9,10) succeeds when funded.");
        Ok(map.ConfirmEnter(paid.Id));
        Ok(map.CompleteRoom(paid.Id));
        var toThirteen = map.BeginEnter(13)!;
        Ok(map.ConfirmEnter(toThirteen.Id));
        Ok(map.CompleteRoom(toThirteen.Id));

        party.Affordable = false;
        int paidCount = party.PayAttempts;
        Check(!map.VotingDestinations.Contains(14) && map.BeginEnter(14) == null,
            "Closed exit gate (13,14) blocks entering 14 directly when unaffordable.");
        foreach (int node in new[] { 15 })
        {
            var step = map.BeginEnter(node)!;
            Ok(map.ConfirmEnter(step.Id));
            Ok(map.CompleteRoom(step.Id));
        }
        var detour = map.BeginEnter(16)!;
        Ok(map.ConfirmEnter(detour.Id));
        Ok(map.RecordRoomCompletion(1));
        Ok(map.VoteDestination(1, 14));
        Ok(map.RecordRoomCompletion(2));
        Ok(map.VoteDestination(2, 14));
        Ok(map.FinalizeDestination(14));
        Check(map.PendingEntry!.SourceEdge!.Connects(16, 14),
            "Early ballots select the current room's free approach (16,14).");
        Ok(map.ConfirmEnter(map.PendingEntry.Id));
        Check(party.PayAttempts == paidCount &&
            map.SoulGates.Any(g => g.Connects(11, 12) && !g.Used) &&
            map.SoulGates.Any(g => g.Connects(13, 14) && !g.Used),
            "Free detour charges nothing and leaves unopened Vault toll gates closed.");
    }

    private sealed class WrongSoulParty : IJigsawSoulParty
    {
        public int PayAttempts { get; private set; }
        public JigsawGateKind GateKind => JigsawGateKind.Soul;
        public bool CanPay() => true;
        public Task<Action?> TryPay()
        {
            PayAttempts++;
            throw new InvalidOperationException("Soul adapter must never charge for a Vault toll gate.");
        }
    }

    private static async Task MismatchedKind()
    {
        // Legacy #116 Graveyard save omits Kind and must keep restoring as Soul.
        var legacySave = Ready(new WrongSoulParty(), seed: 75).CreateSave();
        var legacyJson = JsonSerializer.Serialize(legacySave)
            .Replace(",\"Kind\":0", "", StringComparison.Ordinal)
            .Replace("\"Kind\":0,", "", StringComparison.Ordinal);
        var legacyRestored = JigsawRun.Restore(JsonSerializer.Deserialize<JigsawSave>(legacyJson)!);
        Check(legacyRestored.SoulGates.Count > 0 && legacyRestored.SoulGates.All(g => g.Kind == JigsawGateKind.Soul),
            "Legacy #116 saves without Kind keep restoring as Graveyard soul gates.");

        // Vault toll gate paired with a Soul adapter must fail closed.
        var vaultMap = Ready(new FundedVault(), manual: true);
        var wrongParty = new WrongSoulParty();
        vaultMap.SoulParty = wrongParty;
        Check(!vaultMap.AvailableDestinations.Contains(9) && !vaultMap.VotingDestinations.Contains(9) &&
            vaultMap.BeginEnter(9) == null,
            "Mismatched Soul adapter safely blocks paid-only Vault toll entry (9,10).");
        var (_, mismatchDesc) = JigsawScreen.DescribeGate(vaultMap.SoulGates[0], wrongParty, checkMismatch: true);
        Check(mismatchDesc.Contains("不匹配"), "Price description flags mismatched payment adapter.");

        // Free detour around closed gate (13,14) still succeeds without calling the mismatched adapter.
        var funded = new SwitchableVault(true);
        var detourMap = Ready(funded, manual: true);
        var paid = detourMap.BeginEnter(9)!;
        Check(await detourMap.PayForEntry(paid.Id), "Setup crosses (9,10) while funded.");
        Ok(detourMap.ConfirmEnter(paid.Id));
        Ok(detourMap.CompleteRoom(paid.Id));
        var toThirteen = detourMap.BeginEnter(13)!;
        Ok(detourMap.ConfirmEnter(toThirteen.Id));
        Ok(detourMap.CompleteRoom(toThirteen.Id));
        detourMap.SoulParty = wrongParty;
        Check(!detourMap.AvailableDestinations.Contains(14) && detourMap.BeginEnter(14) == null,
            "Mismatched Soul adapter safely blocks closed exit gate (13,14).");
        foreach (int node in new[] { 15, 16 })
        {
            var step = detourMap.BeginEnter(node)!;
            Ok(detourMap.ConfirmEnter(step.Id));
            Ok(detourMap.CompleteRoom(step.Id));
        }
        var freeEntry = detourMap.BeginEnter(14)!;
        Ok(detourMap.ConfirmEnter(freeEntry.Id));
        Check(wrongParty.PayAttempts == 0 && detourMap.SoulGates.Any(g => g.Connects(13, 14) && !g.Used),
            "Free detour works with mismatched adapter without charging or opening (13,14).");

        // Pending Vault toll cannot be paid or opened through a Soul adapter.
        var pendingVault = Ready(new FundedVault(), manual: true);
        var pending = pendingVault.BeginEnter(9)!;
        pendingVault.SoulParty = wrongParty;
        Check(!await pendingVault.PayForEntry(pending.Id) && !pendingVault.ConfirmEnter(pending.Id).Success &&
            wrongParty.PayAttempts == 0 && pendingVault.SoulGates.All(g => !g.Used),
            "Pending Vault toll refuses payment and confirmation when paired with a Soul adapter.");

        // Missing adapter (null SoulParty) also blocks paid-only entry safely.
        var missingAdapter = Ready(new FundedVault(), manual: true);
        missingAdapter.SoulParty = null;
        Check(!missingAdapter.AvailableDestinations.Contains(9) && missingAdapter.BeginEnter(9) == null,
            "Missing payment adapter safely blocks paid-only Vault toll entry.");
    }

    private static async Task PriceInput()
    {
        using var atlases = HeadlessTestSetup.LoadAtlases("ui_atlas", "compressed");
        HeadlessUiHost.EnsureInputActions();
        var tree = (SceneTree)Engine.GetMainLoop();
        var size = tree.Root.Size;
        var map = JigsawRun.Restore(Ready(new FundedVault()).CreateSave() with
        {
            SoulGates = [new(9, 13, false, JigsawGateKind.VaultToll)]
        });
        map.SoulParty = new FundedVault();
        var view = JigsawScreen.Create(map, 1, () => { }, () => Task.CompletedTask, () => Task.CompletedTask,
            _ => Task.CompletedTask, () => { }, new MemoryJigsawTutorialProfile { Sentence = 6 });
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
            Check(prices, "Vault toll prices draw in the front overlay after the road canvas.");
            var edge = At(9) - At(13);
            void Click(Vector2 local, int? hit)
            {
                var position = canvas.GetGlobalTransformWithCanvas() * local;
                tree.Root.PushInput(new InputEventMouseMotion { Position = position, GlobalPosition = position }, true);
                Check(view.HitNodeAtScreen(position) == hit, "Node hover respects Vault toll price priority.");
                foreach (bool pressed in new[] { true, false })
                    tree.Root.PushInput(new InputEventMouseButton
                    {
                        Position = position,
                        GlobalPosition = position,
                        ButtonIndex = MouseButton.Left,
                        Pressed = pressed
                    }, true);
            }
            Click(At(13) + edge * .25f, null);
            Check(votes.Count == 0, "Clicking the Vault toll price overlap does not vote.");
            Click(At(13), 13);
            Check(votes.SequenceEqual(new[] { 13 }), "Clicking the remaining node area votes once.");
        }
        finally { view.Free(); tree.Root.Size = size; }
    }

    private static async Task Retry()
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        var run = Native();
        RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService());
        try
        { await Retry(run); }
        finally { RunManager.Instance.CleanUp(false); }
    }

    private static async Task Retry(RunState run)
    {
        run.AddVisitedMapCoord(new MapCoord(0, 0));
        run.AppendToMapPointHistory(MapPointType.Shop, RoomType.Shop, null);
        var history = run.CurrentMapPointHistoryEntry!;
        var players = run.Players;
        var halfPoints = new Dictionary<ulong, int> { [1] = 2, [2] = 1 };
        players[0].Gold = 20;
        players[1].Gold = 19;
        var beforeGold = players.ToDictionary(p => p.NetId, p => p.Gold);
        var beforeLedger = new Dictionary<ulong, int>(halfPoints);
        bool fail = true;
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var party = new JigsawVaultGates(run, p => halfPoints[p.NetId], (p, v) => halfPoints[p.NetId] = v, async player =>
        {
            await JigsawVaultGates.Charge(player);
            if (fail && player.NetId == 2)
            {
                waiting.SetResult();
                await resume.Task;
                throw new IOException("Injected failure after the second gold debit.");
            }
        });

        var map = Ready(party);
        Check(!map.VoteDestination(1, 9).Success && !map.AvailableDestinations.Contains(9) && map.BeginEnter(9) == null,
            "One player short of 20 gold refuses the entire party.");

        players[1].Gold = 20;
        beforeGold[2] = 20;
        Ok(map.VoteDestination(1, 12));
        Ok(map.VoteDestination(1, 9));
        Ok(map.VoteDestination(1, 9));
        Ok(map.VoteDestination(2, 9));
        players[1].Gold = 19;
        Check(!map.FinalizeDestination(9).Success && map.PendingEntry == null, "19 gold at finalization refuses entry.");
        players[1].Gold = 20;
        Ok(map.FinalizeDestination(9));
        var pending = map.PendingEntry!;
        Check(pending.SourceEdge!.Connects(9, 10) &&
            players.All(p => p.Gold == beforeGold[p.NetId] && halfPoints[p.NetId] == beforeLedger[p.NetId]),
            "Reserving a paid Vault toll approach does not charge gold or add ledger.");

        var checkpoint = RoundTrip(map);
        Ok(map.AbandonEntry(pending.Id));
        Check(!map.ConfirmEnter(pending.Id).Success && map.SoulGates.All(g => !g.Used),
            "Abandoned callbacks cannot charge or open Vault toll doors.");

        map = checkpoint;
        map.SoulParty = party;
        var payment = map.PayForEntry(pending.Id);
        await Task.WhenAny(waiting.Task, payment);
        Check(waiting.Task.IsCompleted &&
            players.All(p => history.GetEntry(p.NetId).GoldSpent == 20 && p.Gold == 0) &&
            halfPoints[1] == beforeLedger[1] + 1 &&
            !await map.PayForEntry(pending.Id) && !map.ConfirmEnter(pending.Id).Success,
            "Both players debit during payment; re-entry cannot charge or open during the await.");
        resume.SetResult();
        Check(!await payment && !map.ConfirmEnter(pending.Id).Success && map.PendingEntry == pending && map.Steps == 5 &&
            players.All(p => p.Gold == 20 && history.GetEntry(p.NetId).GoldSpent == 0 && halfPoints[p.NetId] == beforeLedger[p.NetId]) &&
            map.SoulGates.All(g => !g.Used),
            "A failed second debit restores both players' gold, GoldSpent and LedgerHalfPoints.");

        fail = false;
        map.RollbackPayment();
        Check(await map.PayForEntry(pending.Id), "Retry settles the saved Vault toll edge.");
        Ok(map.ConfirmEnter(pending.Id));
        Check(!map.ConfirmEnter(pending.Id).Success && map.Steps == 6 &&
            map.SoulGates.Single(g => g.Used).Connects(9, 10) &&
            players.All(p => p.Gold == 0 && history.GetEntry(p.NetId).GoldSpent == 20 && halfPoints[p.NetId] == beforeLedger[p.NetId] + 1),
            "Exactly one confirmation charges 20 gold and adds +0.5 ledger per player.");

        Ok(map.RecordResolvedRoom(9, JigsawRoom.Shop));
        Ok(map.CompleteRoom(pending.Id));
        var saved = map.CreateSave();
        map = RoundTrip(map);
        Check(map.SoulGates.Any(g => g.Kind == JigsawGateKind.VaultToll && g.Used && g.Connects(9, 10)),
            "JSON round-trip preserves VaultToll kind and open state without needing SoulParty bound.");
        map.SoulParty = party;
        Ok(map.ConfirmEnter(map.BeginEnter(9)!.Id));
        Check(map.Steps == 7 &&
            players.All(p => p.Gold == 0 && history.GetEntry(p.NetId).GoldSpent == 20 && halfPoints[p.NetId] == beforeLedger[p.NetId] + 1),
            "Revisiting the saved shop over an open Vault toll charges nothing and adds no ledger.");

        bool rejectedMixed = false;
        try
        {
            var g = saved.SoulGates![0];
            JigsawRun.Restore(saved with { SoulGates = [g, new(0, 1, false, JigsawGateKind.Soul)] });
        }
        catch (ArgumentException) { rejectedMixed = true; }
        Check(rejectedMixed, "Mixed gate kinds in a save are rejected.");

        static JigsawRun RoundTrip(JigsawRun m) =>
            JigsawRun.Restore(JsonSerializer.Deserialize<JigsawSave>(JsonSerializer.Serialize(m.CreateSave()))!);
    }

    private static Task OrdinaryActRejectsVaultToll()
    {
        var native = Native(1);
        RunManager.Instance.SetUpTest(native, new NetSingleplayerGameService());
        try
        {
            var vaultMap = Ready(new FundedVault(), solo: true);
            JigsawCheckpoint.Capture(native, vaultMap);
            bool rejectedLive = false;
            try
            { JigsawNativeSession.Restore(native); }
            catch (InvalidDataException) { rejectedLive = true; }
            Check(rejectedLive, "Ordinary act (Overgrowth) rejects restoring VaultToll gates live.");

            // Separate RunState does not match DebugOnlyGetState(), exercising the validation-only branch.
            var validating = Native(1);
            JigsawCheckpoint.Capture(validating, vaultMap);
            bool rejectedValidate = false;
            try
            { JigsawNativeSession.Restore(validating); }
            catch (InvalidDataException) { rejectedValidate = true; }
            Check(rejectedValidate, "Ordinary act (Overgrowth) rejects VaultToll gates during checkpoint validation.");
        }
        finally { RunManager.Instance.CleanUp(false); }
        return Task.CompletedTask;
    }

    private sealed class ModelScope(List<Type> types) : IDisposable
    {
        public void Dispose()
        {
            foreach (var type in types)
                ModelDb.Remove(type);
        }
    }

    internal static IDisposable InjectModels(System.Reflection.Assembly assembly, params string[] names)
    {
        var injected = new List<Type>();
        foreach (string name in names)
        {
            var type = assembly.GetType(name, throwOnError: true)!;
            if (ModelDb.Contains(type))
                continue;
            ModelDb.Inject(type);
            injected.Add(type);
        }
        return new ModelScope(injected);
    }

    private sealed class PropertyCacheScope(Dictionary<Type, List<System.Reflection.PropertyInfo>> cache, Type type) : IDisposable
    {
        public void Dispose() => cache.Remove(type);
    }

    private static IDisposable CacheSavedProperties(Type type)
    {
        var cache = AccessTools.Field(
            typeof(MegaCrit.Sts2.Core.Multiplayer.Serialization.ModelIdSerializationCache), "_savedPropertyCache")
            ?.GetValue(null) as Dictionary<Type, List<System.Reflection.PropertyInfo>>;
        if (cache == null)
            return new ModelScope([]);
        var props = type.GetProperties(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
            .Where(p => p.IsDefined(typeof(MegaCrit.Sts2.Core.Saves.Runs.SavedPropertyAttribute), inherit: true))
            .ToList();
        return cache.TryAdd(type, props) ? new PropertyCacheScope(cache, type) : new ModelScope([]);
    }

    private static async Task RealTicketSaveRecovery(string path)
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        using var atlases = HeadlessTestSetup.LoadAtlases("card_atlas", "relic_atlas");
        var assembly = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!.LoadFromAssemblyPath(Path.GetFullPath(path));
        Type Vault(string name) => assembly.GetType("TreasureVault." + name, true)!;
        using var models = InjectModels(assembly, "TreasureVault.Core.Acts.TreasureVault", "TreasureVault.Core.VaultAdmissionTicket");
        var actType = Vault("Core.Acts.TreasureVault");
        var ticketType = Vault("Core.VaultAdmissionTicket");
        // Optional DLL loads after ModelIdSerializationCache.Init(); register its [SavedProperty] fields for JSON round-trips only.
        using var propertyCache = CacheSavedProperties(ticketType);
        var halfPointsProp = AccessTools.Property(ticketType, "VaultLedgerHalfPoints");
        var roomsField = AccessTools.Field(typeof(ActModel), "_rooms");
        int seed = TreasureSeed();

        foreach (bool fail in new[] { true, false })
        {
            var native = RunState.CreateForTest(
                [Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1)],
                acts: [ModelDb.Act<Hive>()], seed: "VAULT_SAVE");
            var io = new MockGodotFileIo("Jigsaw-vault-toll-memory-only");
            var saves = new RunSaveManager(117, io, new MigrationManager(io), forceSynchronous: true);
            var previousSave = JigsawNativeSaveHost.Save;
            RunManager.Instance.SetUpTest(native, new NetSingleplayerGameService());
            try
            {
                JigsawNativeSaveHost.Save = room => saves.SaveRun(RunManager.Instance.ToSave(room), false);
                RunManager.Instance.GenerateRooms();
                await RunManager.Instance.GenerateMap();

                // Replace with real ModelDb-registered TreasureVault act preserving generated RoomSet.
                var hiveRooms = roomsField.GetValue(native.Acts[0]);
                var vaultAct = ModelDb.GetById<ActModel>(ModelDb.GetId(actType)).ToMutable();
                roomsField.SetValue(vaultAct, hiveRooms);
                ((IList<ActModel>)native.Acts)[0] = vaultAct;

                // Attach real ModelDb-registered VaultAdmissionTicket with initial half-points = 2 (LedgerScore = 1.0).
                var ticket = (RelicModel)ModelDb.GetById<RelicModel>(ModelDb.GetId(ticketType)).ToMutable();
                halfPointsProp.SetValue(ticket, 2);
                native.Players[0].AddRelicInternal(ticket);
                native.Players[0].Gold = 35;

                native.AddVisitedMapCoord(native.Map.StartingMapPoint.coord);
                native.AppendToMapPointHistory(MapPointType.Ancient, RoomType.Event, null);
                native.PushRoom(new MapRoom());

                var boundParty = JigsawVaultGates.Bind(native)!;
                var readyMap = Ready(boundParty, solo: true, seed: seed);
                var toTwelve = readyMap.BeginEnter(12)!;
                Ok(readyMap.ConfirmEnter(toTwelve.Id));
                Ok(readyMap.CompleteRoom(toTwelve.Id));
                JigsawCheckpoint.Capture(native, readyMap);
                JigsawNativeSession.Restore(native);
                var session = JigsawNativeSession.Current!;
                var map = session.Map!;
                Check(map.SoulParty is JigsawVaultGates, "SetActMap binds real JigsawVaultGates for TreasureVault act.");

                // JigsawEntryFailureHost patches TreasureRoom.EnterInternal, so enter Treasure node 11 across closed gate (11,12).
                JigsawEntryFailureHost.Late = fail;
                bool thrown = false;
                try
                { await session.Enter(11); }
                catch (IOException error) when (error.Message.Contains("Injected failure after RoomEntered")) { thrown = true; }
                Check(thrown == fail && native.CurrentRoom is TreasureRoom, "Native room entry outcome matches fault flag.");

                // Physical pre-roll save written by EnterMapPointInternal BEFORE RoomEntered / PayForEntry / ConfirmEnter.
                var preRollSave = saves.LoadRunSave().SaveData!;
                var preState = RunState.FromSerializable(JigsawSaveSource.Copy(preRollSave));
                var preTicket = preState.Players[0].Relics.Single(r => r.GetType() == ticketType);
                int preGold = preState.Players[0].Gold;
                int preHalf = (int)halfPointsProp.GetValue(preTicket)!;
                bool hasPreData = JigsawCheckpoint.Slot.TryGet(preState, out var preData);
                int? prePending = preData?.Map?.PendingEntry?.NodeId;
                int? preCurrent = preData?.Map?.CurrentNode;
                int? preSteps = preData?.Map?.Steps;
                var preGates = preData?.Map?.SoulGates;
                string preSummary = $"preGold={preGold} half={preHalf} hasData={hasPreData} pending={prePending?.ToString() ?? "null"} current={preCurrent?.ToString() ?? "null"} steps={preSteps?.ToString() ?? "null"} gates={(preGates == null ? "null" : string.Join(",", preGates.Select(g => $"{g.First}-{g.Second}:{g.Kind}:used={g.Used}")))}";
                if (System.Environment.GetEnvironmentVariable("VAULT_PREROLL_DIAGNOSTIC") is { Length: > 0 })
                    Console.WriteLine($"[VAULT_PREROLL_DIAGNOSTIC] fail={fail} {preSummary}");
                Check(preGold == 35 &&
                    preHalf == 2 &&
                    hasPreData &&
                    prePending == 11 &&
                    preCurrent == null &&
                    preSteps == 6 &&
                    preGates!.All(g => g.Kind == JigsawGateKind.VaultToll && !g.Used),
                    $"Physical pre-roll save always retains 35 gold, ledger half-points 2, pending entry and closed Vault toll. {preSummary}");

                if (fail)
                {
                    Check(native.Players[0].Gold == 35 &&
                        (int)halfPointsProp.GetValue(ticket)! == 2 &&
                        map.Steps == 6 &&
                        map.SoulGates.All(g => g.Kind == JigsawGateKind.VaultToll && !g.Used) &&
                        session.FailedEntryCheckpoint != null,
                        "Late failure leaves live gold, ticket ledger and closed Vault toll untouched.");
                    var failedDoc = RunManager.Instance.ToSave(null);
                    var failedState = RunState.FromSerializable(JigsawSaveSource.Copy(failedDoc));
                    var failedTicket = failedState.Players[0].Relics.Single(r => r.GetType() == ticketType);
                    Check(failedState.Players[0].Gold == 35 &&
                        (int)halfPointsProp.GetValue(failedTicket)! == 2 &&
                        JigsawCheckpoint.Slot.TryGet(failedState, out var failedData) &&
                        failedData.Map?.PendingEntry?.NodeId == 11 &&
                        failedData.Map.SoulGates!.All(g => !g.Used),
                        "FailedEntryCheckpoint save retains 35 gold, ledger half-points 2 and closed door.");
                    continue;
                }

                Check(native.Players[0].Gold == 15 &&
                    (int)halfPointsProp.GetValue(ticket)! == 3 &&
                    map.Steps == 7 &&
                    map.SoulGates.Single(g => g.Used).Connects(11, 12) &&
                    session.FailedEntryCheckpoint == null,
                    "Successful live entry charges 20 gold (35->15), adds +0.5 ledger (2->3) and opens (11,12).");

                // Recover from the physical pre-roll save through the real singleplayer load entry.
                JigsawEntryFailureHost.Reset();
                RunManager.Instance.CleanUp(false);
                var preCopy = JigsawSaveSource.Copy(preRollSave);
                var recovered = RunState.FromSerializable(preCopy);
                await RunManager.Instance.SetUpSavedSingleplayer(recovered, preCopy);
                await RunManager.Instance.GenerateMap();
                await RunManager.Instance.LoadIntoLatestMapCoord(null);
                var recoveredTicket = recovered.Players[0].Relics.Single(r => r.GetType() == ticketType);
                var recoveredMap = JigsawNativeSession.Current!.Map!;
                Check(recovered.Players[0].Gold == 15 &&
                    (int)halfPointsProp.GetValue(recoveredTicket)! == 3 &&
                    recoveredMap.Steps == 7 &&
                    recoveredMap.CurrentNode == 11 &&
                    recoveredMap.PendingEntry == null &&
                    recoveredMap.SoulGates.Single(g => g.Used).Connects(11, 12),
                    "Recovering from the physical pre-roll save settles 20 gold (35->15), +0.5 ledger (2->3) and opens (11,12) once.");

                // Persist the post-payment state and reload again to confirm no double charge or double ledger.
                await MegaCrit.Sts2.Core.Saves.SaveManager.Instance.SaveRun(null);
                var postPaySave = saves.LoadRunSave().SaveData!;
                var postState = RunState.FromSerializable(JigsawSaveSource.Copy(postPaySave));
                var postTicket = postState.Players[0].Relics.Single(r => r.GetType() == ticketType);
                Check(postState.Players[0].Gold == 15 &&
                    (int)halfPointsProp.GetValue(postTicket)! == 3 &&
                    JigsawCheckpoint.Slot.TryGet(postState, out var postData) &&
                    postData.Map?.PendingEntry == null &&
                    postData.Map.CurrentNode == 11 &&
                    postData.Map.Steps == 7 &&
                    postData.Map.SoulGates!.Single(g => g.Used).Connects(11, 12),
                    "Physical post-payment save stores 15 gold, ledger half-points 3 and open (11,12).");

                RunManager.Instance.CleanUp(false);
                var postCopy = JigsawSaveSource.Copy(postPaySave);
                var reloaded = RunState.FromSerializable(postCopy);
                await RunManager.Instance.SetUpSavedSingleplayer(reloaded, postCopy);
                await RunManager.Instance.GenerateMap();
                await RunManager.Instance.LoadIntoLatestMapCoord(null);
                var reloadedTicket = reloaded.Players[0].Relics.Single(r => r.GetType() == ticketType);
                var reloadedMap = JigsawNativeSession.Current!.Map!;
                Check(reloaded.Players[0].Gold == 15 &&
                    (int)halfPointsProp.GetValue(reloadedTicket)! == 3 &&
                    reloadedMap.Steps == 7 &&
                    reloadedMap.CurrentNode == 11 &&
                    reloadedMap.PendingEntry == null &&
                    reloadedMap.SoulGates.Single(g => g.Used).Connects(11, 12),
                    "Reloading the post-payment save does not double-charge gold or double-increment ledger.");
            }
            finally
            {
                JigsawNativeSaveHost.Save = previousSave;
                JigsawEntryFailureHost.Reset();
                RunManager.Instance.CleanUp(false);
            }
        }
    }

    private static async Task Workshop(string path)
    {
        using var scope = HeadlessCombatInProgress.EnterEvent();
        var assembly = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!.LoadFromAssemblyPath(Path.GetFullPath(path));
        Type Vault(string name) => assembly.GetType("TreasureVault." + name, true)!;
        var native = Native();
        RunManager.Instance.SetUpTest(native, new NetSingleplayerGameService());
        var acts = (IList<ActModel>)native.Acts;
        var original = acts[0];
        var getVaultState = AccessTools.Method(Vault("Core.VaultRunState"), "Get", [typeof(Player)]);
        var halfPointsProp = AccessTools.Property(Vault("Core.VaultRunState"), "LedgerHalfPoints");
        try
        {
            acts[0] = (ActModel)RuntimeHelpers.GetUninitializedObject(Vault("Core.Acts.TreasureVault"));
            native.AddVisitedMapCoord(new MapCoord(0, 0));
            native.AppendToMapPointHistory(MapPointType.Shop, RoomType.Shop, null);
            var history = native.CurrentMapPointHistoryEntry!;
            var states = native.Players.ToDictionary(p => p.NetId, p => getVaultState.Invoke(null, [p])!);
            foreach (var p in native.Players)
                halfPointsProp.SetValue(states[p.NetId], 1);
            native.Players[0].Gold = 20;
            native.Players[1].Gold = 19;

            var party = JigsawVaultGates.Bind(native)!;
            var map = Ready(party);
            Check(map.BeginEnter(9) == null, "Workshop Vault balance of player two below 20 blocks entry.");

            native.Players[1].Gold = 20;
            var pending = map.BeginEnter(9)!;
            Check(await map.PayForEntry(pending.Id), "Workshop Vault payment succeeds.");
            Ok(map.ConfirmEnter(pending.Id));
            Check(native.Players.All(p => p.Gold == 0 &&
                history.GetEntry(p.NetId).GoldSpent == 20 &&
                (int)halfPointsProp.GetValue(states[p.NetId])! == 2) &&
                map.SoulGates.Single(g => g.Used).Connects(9, 10) &&
                map.SoulGates.Any(g => g.Connects(11, 12) && !g.Used) &&
                map.SoulGates.Any(g => g.Connects(13, 14) && !g.Used),
                "Workshop VaultRunState ledger gains +0.5 (half point 1->2), both players pay 20 gold once, and only (9,10) opens.");

            // Restoring a legacy Soul save onto a real TreasureVault act must be rejected.
            var soulMap = Ready(new WrongSoulParty(), seed: 75);
            JigsawCheckpoint.Capture(native, soulMap);
            bool rejectedCrossAct = false;
            try
            { JigsawNativeSession.Restore(native); }
            catch (InvalidDataException) { rejectedCrossAct = true; }
            Check(rejectedCrossAct, "Restoring Soul gates onto a real TreasureVault act is rejected.");
        }
        finally
        {
            acts[0] = original;
            RunManager.Instance.CleanUp(false);
        }
        await Isolation(assembly);
    }

    private static async Task Isolation(System.Reflection.Assembly assembly)
    {
        var run = Native(1);
        RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService());
        Type Vault(string name) => assembly.GetType("TreasureVault." + name, true)!;
        var acts = (IList<ActModel>)run.Acts;
        var original = acts[0];
        var cache = (IDictionary)AccessTools.Field(Vault("Events.TollPassages"), "_cache").GetValue(null)!;
        var key = ((ulong)run.Rng.Seed, 0);
        var old = cache[key];
        var getVaultState = AccessTools.Method(Vault("Core.VaultRunState"), "Get", [typeof(Player)]);
        var halfPointsProp = AccessTools.Property(Vault("Core.VaultRunState"), "LedgerHalfPoints");
        var standProp = AccessTools.Property(Vault("Core.VaultRunState"), "TollStand");
        try
        {
            var boots = (WingedBoots)ModelDb.Relic<WingedBoots>().ToMutable();
            run.Players[0].AddRelicInternal(boots);
            run.Players[0].Gold = 50;
            var first = JigsawEntryProjection.Append(run.Map, 1, JigsawRoom.Shop);
            var second = JigsawEntryProjection.Append(first.Map, 2, JigsawRoom.Shop);
            var third = JigsawEntryProjection.Append(second.Map, 3, JigsawRoom.Shop);
            run.Map = third.Map;
            first.Point.AddChildPoint(second.Point);
            var a = first.Point.coord;
            var b = second.Point.coord;
            var c = third.Point.coord;
            acts[0] = (ActModel)RuntimeHelpers.GetUninitializedObject(Vault("Core.Acts.TreasureVault"));

            var edgeType = Vault("Events.TollEdge");
            var kindType = Vault("Events.TollKind");
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(edgeType))!;
            list.Add(Activator.CreateInstance(edgeType, a, b, Enum.ToObject(kindType, 0))!);
            cache[key] = list;

            var vaultState = getVaultState.Invoke(null, [run.Players[0]])!;
            standProp.SetValue(vaultState, $"0|{a.col},{a.row}|{b.col},{b.row}");
            run.AddVisitedMapCoord(a);
            run.AddVisitedMapCoord(b);
            run.AppendToMapPointHistory(MapPointType.Shop, RoomType.Shop, null);
            JigsawCheckpoint.Capture(run, JigsawRun.Create(TreasureSeed()));
            JigsawNativeSession.Restore(run);

            var passages = (ICollection)AccessTools.Method(Vault("Events.TollPassages"), "Get", [typeof(IRunState)]).Invoke(null, [run])!;
            Check(passages.Count == 0, "TollPassages.Get is empty inside Jigsaw.");
            var stand = (MapCoord?)AccessTools.Method(Vault("Events.TollPassages"), "Stand", [typeof(IRunState)]).Invoke(null, [run]);
            Check(stand == null, "TollPassages.Stand is null inside Jigsaw.");

            var prefix = AccessTools.Method(Vault("Events.TollChargePatch"), "Prefix");
            object?[] chargeArgs = [RunManager.Instance, b, null];
            Check((bool)prefix.Invoke(null, chargeArgs)! &&
                run.Players[0].Gold == 50 &&
                (int)halfPointsProp.GetValue(vaultState)! == 0,
                "Projected native Vault toll cannot divert, charge gold or add ledger inside Jigsaw.");

            var travelable = AccessTools.Method(Vault("Events.TollTravelablePatch"), "Postfix");
            object?[] travelArgs = [run, first.Point, new[] { second.Point }];
            travelable.Invoke(null, travelArgs);
            Check(((IEnumerable<MapPoint>)travelArgs[2]!).SequenceEqual(new[] { second.Point }),
                "TollTravelablePatch does not alter travelable points inside Jigsaw.");

            var historyPatch = AccessTools.Method(Vault("Events.TollHistoryLookupPatch"), "Postfix");
            object?[] historyArgs = [run, new MapLocation(a, 0), null];
            historyPatch.Invoke(null, historyArgs);
            Check(historyArgs[2] == null, "TollHistoryLookupPatch does not hijack history lookup inside Jigsaw.");

            // Exercise the real WingedBoots trigger across a disconnected projected gap (b -> c has no Children edge).
            run.AddVisitedMapCoord(c);
            Check(!boots.ShouldAllowFreeTravel(), "WingedBoots free travel is disabled inside Jigsaw.");
            await Hook.AfterRoomEntered(run, new MerchantRoom());
            Check(boots.TimesUsed == 0, "WingedBoots AfterRoomEntered is suppressed across projected Vault travel inside Jigsaw.");

            JigsawNativeSession.Current!.Close();
            var outsidePassages = (ICollection)AccessTools.Method(Vault("Events.TollPassages"), "Get", [typeof(IRunState)]).Invoke(null, [run])!;
            var staleStand = (MapCoord?)AccessTools.Method(Vault("Events.TollPassages"), "Stand", [typeof(IRunState)]).Invoke(null, [run]);
            standProp.SetValue(vaultState, $"0|{b.col},{b.row}|{c.col},{c.row}");
            var outsideStand = (MapCoord?)AccessTools.Method(Vault("Events.TollPassages"), "Stand", [typeof(IRunState)]).Invoke(null, [run]);
            Check(outsidePassages.Count == 1 && staleStand == null && outsideStand == b,
                "Outside Jigsaw, real Vault toll passages resume, a stand for b stays null at c, and a matching stand at c returns b.");
            Check(boots.ShouldAllowFreeTravel(), "WingedBoots free travel resumes outside Jigsaw.");
            await Hook.AfterRoomEntered(run, new MerchantRoom());
            Check(boots.TimesUsed == 1, "WingedBoots AfterRoomEntered fires once outside Jigsaw on the same disconnected projection.");
        }
        finally
        {
            if (old == null)
                cache.Remove(key);
            else
                cache[key] = old;
            acts[0] = original;
            RunManager.Instance.CleanUp(false);
        }
    }
}
