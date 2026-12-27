using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using AllMatters.Jigsaw;
using AllMatters.Jigsaw.Presentation;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

internal static class JigsawSettlementTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        yield return ("Jigsaw settlement default manual and automatic routes preserve quotas and double Boss", Layout);
        yield return ("Jigsaw settlement adjacent unlinked fire warns before voting and hard errors win", Warning);
        yield return ("Jigsaw settlement restored legacy automatic layout accepts loss only after confirmation", LegacyAutomatic);
        yield return ("Jigsaw settlement detour counts once and restore cannot reopen the fire", Detour);
        yield return ("Jigsaw settlement vanilla restore needs no optional mod", Vanilla);
        if (!JigsawCompatibility.MapModsEnabled)
            yield break;
        if (System.Environment.GetEnvironmentVariable("ALLMATTERS_GRAVEYARD_DLL") is { Length: > 0 } graveyard)
        {
            yield return ("Jigsaw settlement Graveyard native fire and saved outcome", () => Native(graveyard, true));
            yield return ("Jigsaw settlement Graveyard Boss entry respects missing fire and disabled puzzle", () => BossEntry(graveyard));
        }
        if (System.Environment.GetEnvironmentVariable("ALLMATTERS_VAULT_DLL") is { Length: > 0 } vault)
            yield return ("Jigsaw settlement Vault native fire and saved ledger", () => Native(vault, false));
    }

    private static void Check(bool condition, string reason) => NativeEventTests.Check(condition, reason);
    private static void Ok(JigsawResult result) => Check(result.Success, result.Reason);

    private static void Place(JigsawRun map)
    {
        Ok(map.Take(1, 0));
        Ok(map.Drop(1, new(3, 0)));
        Ok(map.AddEdge(1, 0, 1));
    }

    private static Task Layout()
    {
        foreach (var settlement in new[] { JigsawSettlement.Graveyard, JigsawSettlement.Vault })
        foreach (bool doubled in new[] { false, true })
        foreach (int seed in new[] { 0, 1, 7, 75, 9999 })
        {
            var ordinary = JigsawRun.Create(seed, 13, doubled);
            var map = JigsawRun.CreateForAct(settlement, seed, 13, doubled);
            Check(ordinary.Pool[0].Nodes[1].Room == JigsawRoom.Rest, "Ordinary acts keep their original rest.");
            if (doubled)
                Check(map.Pool.SelectMany(p => p.Nodes).SequenceEqual(ordinary.Pool.SelectMany(p => p.Nodes)), "Double Boss pool changed.");
            int rest = doubled ? 2 : 3;
            Check(map.Pool[0].Nodes[rest - 1].Room == JigsawRoom.Rest && map.Pool[0].InternalEdges.Any(e => e.Connects(rest, rest + 1)), "Expected a real edge to first Boss.");
            Place(map);
            Check(map.SettlementWarning(1, EndChoice.Manual) == null, "A connected fire should not warn.");
            Ok(map.ChooseEnd(1, EndChoice.Manual));
            Ok(map.Inspect(out var fire));
            Check(fire == rest, "Manual inspection lost the direct fire.");
            JigsawRun.Restore(map.CreateSave());
            var automatic = JigsawRun.CreateForAct(settlement, seed, 13, doubled);
            Ok(automatic.ChooseEnd(1, EndChoice.Automatic));
            Ok(automatic.FinishAutomatic(automatic.AutomaticOperation!, JigsawAutomatic.Solve(automatic, 0)));
            Check(JigsawRun.Restore(automatic.CreateSave()).DirectRest() == rest, "Automatic fallback lost the direct fire.");
        }
        return Task.CompletedTask;
    }

    private static Task Warning()
    {
        HeadlessUiHost.EnsureInputActions();
        foreach (var settlement in new[] { JigsawSettlement.Graveyard, JigsawSettlement.Vault })
        foreach (int budget in new[] { 1, 15 })
        {
            // The two right cells touch on the skeleton, but the road runs around the left side.
            var map = new JigsawRun([new(0, JigsawShape.O,
                [new(1, new(0, 0), JigsawRoom.Combat), new(2, new(3, 0), JigsawRoom.Boss),
                 new(3, new(3, 3), JigsawRoom.Rest), new(4, new(0, 3), JigsawRoom.Unknown)],
                [new(1, 2, true), new(1, 4, true), new(4, 3, true)])], budget) { Settlement = settlement };
            Place(map);
            JigsawResult? inspection = null;
            var view = JigsawScreen.Create(map, 1, () => { }, () => { inspection = map.Inspect(); return Task.CompletedTask; },
                () => Task.CompletedTask, _ => Task.CompletedTask, () => { }, new MemoryJigsawTutorialProfile { Sentence = 6 });
            try
            {
                var buttons = view.DecisionControl.GetChildren().OfType<Button>().ToArray();
                void Press(int index) => buttons[index].EmitSignal(Button.SignalName.Pressed);
                Press(0);
                if (budget == 1)
                {
                    Check(inspection?.Failure == JigsawFailure.BossOverBudget && map.Phase == JigsawPhase.Editing, "A hard error must reach inspection before a warning.");
                    continue;
                }
                view.AdvanceTime(10);
                Check(view.DialogText.Contains(settlement == JigsawSettlement.Graveyard ? "安魂簿" : "账本") &&
                    map.Choices.Count == 0 && inspection == null, "Loss warning must precede the vote and persist.");
                Press(0);
                Check(map.Phase == JigsawPhase.Editing && map.Edges.Count == 4 && inspection == null, "Back must preserve the draft.");
                Press(0);
                Press(1);
                Check(inspection?.Success == true && map.Phase == JigsawPhase.Ancient && map.DirectRest() == null, "Confirmation must submit the original manual choice.");
            }
            finally { view.Free(); }
        }
        return Task.CompletedTask;
    }

    private static Task LegacyAutomatic()
    {
        HeadlessUiHost.EnsureInputActions();
        var map = JigsawRun.Restore(JigsawRun.Create(75).CreateSave());
        Check(map.SettlementWarning(1, EndChoice.Automatic) == null, "An ordinary act must not warn.");
        map.Settlement = JigsawSettlement.Vault;
        var view = JigsawScreen.Create(map, 1, () => { }, () => Task.CompletedTask, () => Task.CompletedTask,
            _ => Task.CompletedTask, () => { }, new MemoryJigsawTutorialProfile { Sentence = 6 });
        try
        {
            var automatic = view.DecisionControl.GetChildren().OfType<Button>().ElementAt(1);
            automatic.EmitSignal(Button.SignalName.Pressed);
            Check(map.Phase == JigsawPhase.Editing && view.DialogText.Contains("账本"), "An old automatic pool needs consent.");
            view.Back();
            Check(map.Choices.Count == 0 && !view.DialogText.Contains("账本"), "Back must cancel without voting.");
            automatic.EmitSignal(Button.SignalName.Pressed);
            automatic.EmitSignal(Button.SignalName.Pressed);
            Ok(map.FinishAutomatic(map.AutomaticOperation!, JigsawAutomatic.Solve(map, 0)));
            Check(map.Phase == JigsawPhase.Ancient && map.DirectRest() == null, "Loss is optional even for an old automatic pool.");
        }
        finally { view.Free(); }
        return Task.CompletedTask;
    }

    private static JigsawRun Approach(JigsawSettlement? settlement)
    {
        var map = JigsawRun.CreateForAct(settlement, 75, 15, false);
        Ok(map.ChooseEnd(1, EndChoice.Automatic));
        Ok(map.FinishAutomatic(map.AutomaticOperation!, JigsawAutomatic.Solve(map, 0)));
        Ok(map.CompleteAncient(1));
        Ok(map.Continue(1));
        foreach (int node in new[] { 1, 2 })
        {
            var visit = map.BeginEnter(node)!;
            Ok(map.ConfirmEnter(visit.Id));
            Ok(map.CompleteRoom(visit.Id));
        }
        return map;
    }

    private static Task Detour()
    {
        var map = Approach(JigsawSettlement.Vault);
        var fire = map.BeginEnter(3)!;
        Check(map.AtSettlementRest && !map.HuntingActive, "Incoming direct rest must be eligible before native confirmation.");
        Ok(map.ConfirmEnter(fire.Id));
        Check(map.AtSettlementRest && !map.CurrentRoomHunted, "Confirmed direct rest must be eligible.");
        Ok(map.CompleteRoom(fire.Id));
        map = JigsawRun.Restore(map.CreateSave());
        Check(!map.AtSettlementRest && !map.AvailableDestinations.Contains(3) && map.AvailableDestinations.Contains(4), "Completed fire must stay closed.");
        Ok(map.SetRemainingSteps(1));
        var detour = map.BeginEnter(5)!;
        Check(!map.AtSettlementRest, "A different rest cannot inherit the settlement.");
        Ok(map.ConfirmEnter(detour.Id));
        Ok(map.CompleteRoom(detour.Id));
        map = JigsawRun.Restore(map.CreateSave());
        Check(map.Steps == 4 && map.RemainingSteps == 0 && map.HuntingActive && !map.AvailableDestinations.Contains(3), "Detour must consume its step and activate hunting without reopening settlement.");
        return Task.CompletedTask;
    }

    private static Task Vanilla()
    {
        var native = RunState.CreateForTest([Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1)],
            acts: [ModelDb.Act<Overgrowth>()], seed: "NO_WORKSHOP");
        RunManager.Instance.SetUpTest(native, new NetSingleplayerGameService());
        try
        {
            JigsawCheckpoint.Capture(native, JigsawRun.Create(75));
            JigsawNativeSession.Restore(native);
            var map = JigsawNativeSession.Current!.Map!;
            Place(map);
            Check(map.Settlement == null && map.SettlementWarning(1, EndChoice.Manual) == null, "Vanilla layout must not require either Workshop mod.");
            Ok(map.ChooseEnd(1, EndChoice.Manual));
            Ok(map.Inspect());
            Check(map.DirectRest() == null && map.Phase == JigsawPhase.Ancient, "Vanilla Boss piece must remain unchanged.");
        }
        finally { RunManager.Instance.CleanUp(false); }
        return Task.CompletedTask;
    }

    private static ModifierModel AttachSouls(RunState native, Type type)
    {
        var state = (ModifierModel)RuntimeHelpers.GetUninitializedObject(type);
        foreach (string field in new[] { "_settled", "_requiem" })
            AccessTools.Field(type, field).SetValue(state, new SortedDictionary<ulong, int>());
        AccessTools.PropertySetter(typeof(RunState), "Modifiers").Invoke(native, [new ModifierModel[] { state }]);
        return state;
    }

    private static async Task BossEntry(string path)
    {
        var assembly = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!.LoadFromAssemblyPath(System.IO.Path.GetFullPath(path));
        Type Model(string name) => assembly.GetType(name, true)!;
        var hooks = Model("Graveyard.Core.Events.GyLastFireHooks");
        var lastFire = Model("Graveyard.Core.Events.GyLastFire");
        var souls = Model("Graveyard.Core.Souls.GraveyardSoulState");
        var instance = RuntimeHelpers.GetUninitializedObject(hooks);
        var boundRun = AccessTools.Field(hooks, "_run");
        var previous = boundRun.GetValue(null);
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var native = RunState.CreateForTest([player], acts: [ModelDb.Act<Overgrowth>()], seed: "BOSS_FIRE");
        var acts = (IList<ActModel>)native.Acts;
        var vanilla = acts[0];
        RunManager.Instance.SetUpTest(native, new NetSingleplayerGameService());
        try
        {
            var boss = new CombatRoom(ModelDb.Encounter<WaterfallGiantBoss>().ToMutable(), native);
            Check(boss.RoomType == RoomType.Boss, "Exercise the real Boss predicate.");
            acts[0] = (ActModel)RuntimeHelpers.GetUninitializedObject(Model("Graveyard.Core.Acts.Graveyard"));
            AccessTools.Method(hooks, "Subscribe").Invoke(null, [native]);
            Task Enter() => (Task)AccessTools.Method(hooks, "AfterRoomEntered").Invoke(instance, [boss])!;
            string? Outcome() => AccessTools.Method(lastFire, "Settled").Invoke(null, [player])?.ToString();
            foreach (bool direct in new[] { true, false })
            {
                var map = Approach(direct ? JigsawSettlement.Graveyard : null);
                var third = map.BeginEnter(3)!;
                Ok(map.ConfirmEnter(third.Id));
                Ok(map.CompleteRoom(third.Id));
                JigsawCheckpoint.Capture(native, map);
                JigsawNativeSession.Restore(native);
                map = JigsawNativeSession.Current!.Map!;
                var incoming = map.BeginEnter(4)!;
                Check(map.DirectRest().HasValue == direct && incoming.NodeId == 4, "Restore the expected Boss route.");
                var state = AttachSouls(native, souls);
                Check(Outcome() == null, "Boss entrant must be unsettled.");
                await Enter();
                Check(Outcome() == (direct ? "Quiet" : null), "Only a connected fire permits native Boss auto-settlement.");
                Ok(map.ConfirmEnter(incoming.Id));
                if (direct)
                    continue;
                AccessTools.Method(souls, "AddRequiem").Invoke(state, [1UL, 4]);
                Check(AccessTools.Method(lastFire, "Projected").Invoke(null, [player])?.ToString() == "Oil", "Unsettled ledger must qualify for oil.");
                await Enter();
                Check(Outcome() == null && !player.Relics.Any(r => r.GetType().Name == "GyGravekeepersLampOil"), "No fire must also suppress the oil reward.");
                AccessTools.Method(souls, "SetSettled").Invoke(state, [1UL, -1]);
                await Enter();
                Check(Outcome() == "Grudge" && (bool)AccessTools.Method(lastFire, "AnyGrudge").Invoke(null, [native])!, "Preserve an existing curse.");
            }
            JigsawNativeSession.Current!.Close();
            AttachSouls(native, souls);
            await Enter();
            Check(Outcome() == "Quiet", "Installed patches must leave a non-puzzle run's automatic settlement intact.");
        }
        finally
        {
            boundRun.SetValue(null, previous);
            acts[0] = vanilla;
            RunManager.Instance.CleanUp(false);
        }
    }

    private static async Task Native(string path, bool graveyard)
    {
        var assembly = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!.LoadFromAssemblyPath(System.IO.Path.GetFullPath(path));
        Type Model(string name) => assembly.GetType(name, true)!;
        var act = (ActModel)RuntimeHelpers.GetUninitializedObject(Model(graveyard ? "Graveyard.Core.Acts.Graveyard" : "TreasureVault.Core.Acts.TreasureVault"));
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var native = RunState.CreateForTest([player], acts: [ModelDb.Act<Overgrowth>()], seed: "LAST_FIRE");
        var acts = (IList<ActModel>)native.Acts;
        var vanilla = acts[0];
        RunManager.Instance.SetUpTest(native, new NetSingleplayerGameService());
        try
        {
            Check(JigsawSettlement.For(native) == null, "Vanilla act must keep native behavior.");
            acts[0] = act;
            var settlement = graveyard ? JigsawSettlement.Graveyard : JigsawSettlement.Vault;
            var map = Approach(settlement);
            JigsawCheckpoint.Capture(native, map);
            JigsawNativeSession.Restore(native);
            map = JigsawNativeSession.Current!.Map!;
            var hook = Model(settlement.HookType);
            bool LastFire() => (bool)AccessTools.Method(hook, settlement.Method).Invoke(null, [native])!;
            var fire = map.BeginEnter(3)!;
            Check(LastFire(), "The real mod hook must see the pending direct rest without native map projection.");
            Ok(map.ConfirmEnter(fire.Id));
            Check(LastFire(), "The real mod hook must see the confirmed rest.");
            Action gain;
            Func<Task> verify;
            if (graveyard)
            {
                var type = Model("Graveyard.Core.Souls.GraveyardSoulState");
                var owner = AttachSouls(native, type);
                Task Settle(bool auto) => (Task)AccessTools.Method(hook, "Settle").Invoke(null, [player, auto])!;
                await Settle(false);
                var saved = AccessTools.Property(type, "GraveyardSettled");
                var outcome = saved.GetValue(owner);
                Check(AccessTools.Method(hook, "Settled").Invoke(null, [player])?.ToString() == "Quiet", "Expected a quiet settlement before detour.");
                gain = () => AccessTools.Method(type, "AddRequiem").Invoke(owner, [1UL, 4]);
                verify = async () =>
                {
                    var fresh = AttachSouls(native, type);
                    foreach (var property in new[] { saved, AccessTools.Property(type, "GraveyardRequiem") })
                        property.SetValue(fresh, property.GetValue(owner));
                    Check(AccessTools.Method(hook, "Projected").Invoke(null, [player])?.ToString() == "Oil", "Later gain must cross the reward threshold.");
                    await Settle(true);
                    Check(Equals(saved.GetValue(fresh), outcome) && AccessTools.Method(hook, "Settled").Invoke(null, [player])?.ToString() == "Quiet", "Boss auto-settle cannot upgrade the restored outcome.");
                };
            }
            else
            {
                var type = Model("TreasureVault.Core.VaultRunState");
                var state = AccessTools.Method(type, "Get", [typeof(Player)]).Invoke(null, [player])!;
                var stage = AccessTools.Property(type, "LedgerStage");
                var score = AccessTools.Property(type, "LedgerHalfPoints");
                stage.SetValue(state, 1);
                var option = Model("TreasureVault.Events.LedgerSettlementRestSiteOption");
                RunManager.Instance.RestSiteSynchronizer.BeginRestSite();
                List<RestSiteOption> Options()
                {
                    var options = new List<RestSiteOption>();
                    AccessTools.Method(hook, "AddRestSiteOptions").Invoke(null, [player, options]);
                    return options;
                }
                var action = Options().Single(o => o.GetType() == option);
                Check(await (Task<bool>)AccessTools.Method(option, "OnSelect").Invoke(action, null)! && Equals(stage.GetValue(state), 3), "Settlement must close the native ledger.");
                Check(!Options().Any(o => o.GetType() == option), "The same fire must not offer settlement twice.");
                gain = () => score.SetValue(state, 8);
                verify = () =>
                {
                    var ticket = Model("TreasureVault.Core.VaultAdmissionTicket");
                    var before = RuntimeHelpers.GetUninitializedObject(ticket);
                    var after = RuntimeHelpers.GetUninitializedObject(ticket);
                    var restored = Activator.CreateInstance(type)!;
                    AccessTools.Field(ticket, "_state").SetValue(before, state);
                    AccessTools.Field(ticket, "_state").SetValue(after, restored);
                    foreach (string field in new[] { "VaultLedgerStage", "VaultLedgerHalfPoints" })
                    {
                        var property = AccessTools.Property(ticket, field);
                        property.SetValue(after, property.GetValue(before));
                    }
                    Check(Equals(stage.GetValue(restored), 3) && Equals(score.GetValue(restored), 8), "New score must not reopen the closed ledger.");
                    return Task.CompletedTask;
                };
            }
            Ok(map.CompleteRoom(fire.Id));
            var detour = map.BeginEnter(5)!;
            Check(!LastFire(), "Other rest must not inherit eligibility.");
            Ok(map.ConfirmEnter(detour.Id));
            gain();
            Ok(map.CompleteRoom(detour.Id));
            JigsawCheckpoint.Capture(native, map);
            JigsawNativeSession.Restore(native);
            map = JigsawNativeSession.Current!.Map!;
            Check(map.Steps == 4 && map.RemainingSteps == 11 && !map.AvailableDestinations.Contains(3) && !LastFire(), "Restored detour must not reopen settlement.");
            await verify();
        }
        finally
        {
            acts[0] = vanilla;
            RunManager.Instance.CleanUp(false);
        }
    }
}
