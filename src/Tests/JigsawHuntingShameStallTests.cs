using System.Reflection;
using System.Runtime.Loader;
using AllMatters.Jigsaw;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Unlocks;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;

internal static class JigsawHuntingShameStallTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ALLMATTERS_SHAME_DLL")))
            {
                yield return ("Jigsaw hunting Shame identifies ShameStall and toolbox event combat", RealModelsAndEventCombat);
                yield return ("Jigsaw hunting Shame ordinary opening inserts transient stalls for every player", RealOrdinaryOpening);
                yield return ("Jigsaw hunting Shame deterministic opening can miss stalls on turn one", RealMissOpening);
                yield return ("Jigsaw hunting Shame elite boss and non-hunted openings stay unchanged", Boundaries);
            }
        }
    }

    private static Assembly? LoadShame()
    {
        var path = Environment.GetEnvironmentVariable("ALLMATTERS_SHAME_DLL");
        return string.IsNullOrWhiteSpace(path) || !File.Exists(path)
            ? null
            : AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!.LoadFromAssemblyPath(Path.GetFullPath(path));
    }

    private static async Task RealModelsAndEventCombat()
    {
        var assembly = LoadShame();
        if (assembly == null)
            return;
        var actType = assembly.GetType(JigsawHuntingShame.ActType, true)!;
        var stallType = assembly.GetType(JigsawHuntingShame.StallType, true)!;
        var eventType = assembly.GetType(JigsawHuntingShame.EventType, true)!;
        var encounterType = assembly.GetType(JigsawHuntingShame.EventEncounterType, true)!;
        var monsterType = assembly.GetType("TheShame.Monsters.ShameBedfootHound", true)!;
        var added = new[] { actType, stallType, eventType, monsterType, encounterType }.Where(type => !ModelDb.Contains(type)).ToArray();
        foreach (var type in added)
            ModelDb.Inject(type);
        try
        {
            NativeEventTests.Check(ModelDb.Contains(stallType), "TheShame ShameStall is available when the Workshop DLL is loaded.");
            var parent = ModelDb.GetById<EventModel>(ModelDb.GetId(eventType));
            var parentState = parent.ToMutable();
            var run = RunState.CreateForTest([Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1)], [ModelDb.Act<Hive>()], seed: "SHAME_STALL_EVENT");
            ((IList<ActModel>)run.Acts)[0] = ModelDb.GetById<ActModel>(ModelDb.GetId(actType)).ToMutable();
            var encounter = ModelDb.GetById<EncounterModel>(ModelDb.GetId(encounterType)).ToMutable();
            using var battle = new HeadlessTestSetup.EncounterCombatScope(run, encounter);
            var combat = new CombatRoom(battle.Combat) { ParentEventId = parent.Id, ShouldResumeParentEventAfterCombat = true };
            run.PushRoom(new EventRoom(parent));
            run.PushRoom(combat);
            var player = run.Players[0];
            var map = ShameRoot(true, [player.NetId], JigsawRoom.Unknown);
            JigsawCheckpoint.Capture(run, map);
            JigsawNativeSession.Restore(run);
            NativeEventTests.Check(JigsawHuntingShame.IsEventCombat(parent, combat), "The Shame toolbox event combat is recognized only with its native encounter and resume flag.");
            var nonResuming = new CombatRoom(encounter, run) { ParentEventId = parent.Id, ShouldResumeParentEventAfterCombat = false };
            NativeEventTests.Check(!JigsawHuntingShame.IsEventCombat(parent, nonResuming), "A non-resuming Shame event combat is excluded.");
            NativeEventTests.Check(JigsawHuntingShame.ResolveEventCombat(parent.Id, encounter.Id, true)?.Id == parent.Id,
                "The Shame event combat checkpoint resolves its parent from serialized IDs.");
            JigsawHuntingShame.RestoreEventPhase(parentState, victory: false);
            NativeEventTests.Check(!parentState.IsFinished, "The Shame event combat checkpoint restores its WAIT page without finishing the parent event.");
            await Hook.BeforeCombatStart(run, battle.Combat);
            await Hook.BeforeCombatStart(run, battle.Combat);
            int stalls = PileType.Hand.GetPile(player).Cards.Count(card => card.GetType() == stallType) +
                PileType.Draw.GetPile(player).Cards.Count(card => card.GetType() == stallType) +
                PileType.Discard.GetPile(player).Cards.Count(card => card.GetType() == stallType);
            NativeEventTests.Check(stalls == 3, "The hunted Shame toolbox event combat inserts exactly three transient stalls across repeated hooks.");
            NativeEventTests.Check(PileType.Deck.GetPile(player).Cards.All(card => card.GetType() != stallType), "Event combat stalls never enter the permanent deck.");
        }
        finally
        {
            foreach (var type in added)
                ModelDb.Remove(type);
        }
    }

    private static async Task RealOrdinaryOpening()
    {
        var assembly = LoadShame();
        if (assembly == null) return;
        var actType = assembly.GetType(JigsawHuntingShame.ActType, true)!;
        var stallType = assembly.GetType(JigsawHuntingShame.StallType, true)!;
        using var models = Inject(assembly, actType, stallType);
        var players = Enumerable.Range(1, 2).Select(id => Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, (ulong)id)).ToArray();
        var run = RunState.CreateForTest(players, [ModelDb.Act<Hive>()], seed: "SHAME_STALL_OPENING");
        ((IList<ActModel>)run.Acts)[0] = ModelDb.GetById<ActModel>(ModelDb.GetId(actType)).ToMutable();
        var encounter = ModelDb.AllEncounters.First(e => e.RoomType == RoomType.Monster).ToMutable();
        var combat = new CombatState(encounter, run) { RoundNumber = 1 };
        foreach (var player in players)
        {
            combat.AddPlayer(player);
            player.ResetCombatState();
        }
        var (host, client) = await JigsawHuntingGraveyardTests.ConnectOwners();
        try
        {
            RunManager.Instance.SetUpTest(run, host);
            LocalContext.NetId = players[0].NetId;
            CombatManager.Instance.Reset(true);
            CombatManager.Instance.SetUpCombat(combat);
            encounter.GenerateMonstersWithSlots(run);
            var (monster, slot) = encounter.MonstersWithSlots.Single();
            combat.AddCreature(combat.CreateCreature(monster, CombatSide.Enemy, slot));
            monster.SetUpForCombat();
            run.PushRoom(new CombatRoom(combat));
            // Keep both native owners in the map checkpoint. Restore validates the
            // original and active roster before replacing player instances.
            var map = ShameRoot(true, players.Select(player => player.NetId), JigsawRoom.Combat);
            JigsawCheckpoint.Capture(run, map);
            JigsawNativeSession.Restore(run);
            var deckCounts = players.ToDictionary(p => p, p => PileType.Deck.GetPile(p).Cards.Count);
            foreach (var player in players)
                while (PileType.Draw.GetPile(player).Cards.Count < 5)
                    await CardPileCmd.Add(combat.CreateCard(player.Deck.Cards[0].CanonicalInstance, player), PileType.Draw, CardPilePosition.Random, null, skipVisuals: true);
            await Hook.BeforeCombatStart(run, combat);
            await Hook.BeforeCombatStart(run, combat);
            var counts = players.Select(player =>
                PileType.Hand.GetPile(player).Cards.Count(c => c.GetType() == stallType) +
                PileType.Draw.GetPile(player).Cards.Count(c => c.GetType() == stallType) +
                PileType.Discard.GetPile(player).Cards.Count(c => c.GetType() == stallType)).ToArray();
            NativeEventTests.Check(counts.SequenceEqual([3, 3]), "Hunted Shame ordinary combat gives each player exactly three stalls and repeated hooks do not duplicate them.");
            NativeEventTests.Check(players.All(player => PileType.Deck.GetPile(player).Cards.Count == deckCounts[player] &&
                PileType.Deck.GetPile(player).Cards.All(card => card.GetType() != stallType)), "Stalls remain transient and never enter permanent decks.");
            foreach (var player in players) await CardPileCmd.Draw(new ThrowingPlayerChoiceContext(), 5, player);
            var handStalls = players.Select(player => PileType.Hand.GetPile(player).Cards.Count(card => card.GetType() == stallType)).ToArray();
            NativeEventTests.Check(handStalls.All(count => count > 0) && handStalls.All(count => count < 3), "The fixed ordinary opening sequence draws some, but not all, stalls on turn one.");
        }
        finally
        {
            CombatManager.Instance.Reset(true);
            RunManager.Instance.CleanUp(false);
            if (client.IsConnected) client.Disconnect(NetError.Quit);
            if (host.IsConnected) host.Disconnect(NetError.Quit);
        }
    }

    private static async Task RealMissOpening()
    {
        var assembly = LoadShame();
        if (assembly == null) return;
        var actType = assembly.GetType(JigsawHuntingShame.ActType, true)!;
        var stallType = assembly.GetType(JigsawHuntingShame.StallType, true)!;
        using var models = Inject(assembly, actType, stallType);
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var run = RunState.CreateForTest([player], [ModelDb.Act<Hive>()], seed: "SHAME_STALL_OPENING_MISS");
        ((IList<ActModel>)run.Acts)[0] = ModelDb.GetById<ActModel>(ModelDb.GetId(actType)).ToMutable();
        using var battle = new HeadlessTestSetup.EncounterCombatScope(run, ModelDb.AllEncounters.First(e => e.RoomType == RoomType.Monster).ToMutable());
        run.PushRoom(new CombatRoom(battle.Combat));
        JigsawCheckpoint.Capture(run, ShameRoot(true, [player.NetId], JigsawRoom.Combat));
        JigsawNativeSession.Restore(run);
        while (PileType.Draw.GetPile(player).Cards.Count < 5)
            await CardPileCmd.Add(battle.Combat.CreateCard(player.Deck.Cards[0].CanonicalInstance, player), PileType.Draw, CardPilePosition.Random, null, skipVisuals: true);
        await Hook.BeforeCombatStart(run, battle.Combat);
        await CardPileCmd.Draw(new ThrowingPlayerChoiceContext(), 1, player);
        int handStalls = PileType.Hand.GetPile(player).Cards.Count(card => card.GetType() == stallType);
        int totalStalls = PileType.Hand.GetPile(player).Cards.Count(card => card.GetType() == stallType) +
            PileType.Draw.GetPile(player).Cards.Count(card => card.GetType() == stallType) +
            PileType.Discard.GetPile(player).Cards.Count(card => card.GetType() == stallType);
        NativeEventTests.Check(handStalls == 0 && totalStalls == 3, "A second fixed opening seed misses all stalls on the first draw while retaining all three in transient piles.");
    }

    private static async Task Boundaries()
    {
        var assembly = LoadShame();
        if (assembly == null) return;
        var actType = assembly.GetType(JigsawHuntingShame.ActType, true)!;
        var stallType = assembly.GetType(JigsawHuntingShame.StallType, true)!;
        using var models = Inject(assembly, actType, stallType);
        foreach ((JigsawRoom target, RoomType roomType, bool hunted) in new[]
        {
            (JigsawRoom.Elite, RoomType.Elite, true), (JigsawRoom.Boss, RoomType.Boss, true), (JigsawRoom.Combat, RoomType.Monster, false)
        })
        {
            var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
            var run = RunState.CreateForTest([player], [ModelDb.Act<Hive>()], seed: $"SHAME_STALL_{target}");
            ((IList<ActModel>)run.Acts)[0] = ModelDb.GetById<ActModel>(ModelDb.GetId(actType)).ToMutable();
            var encounter = ModelDb.AllEncounters.First(e => e.RoomType == roomType).ToMutable();
            using var battle = new HeadlessTestSetup.EncounterCombatScope(run, encounter);
            run.PushRoom(new CombatRoom(battle.Combat));
            JigsawCheckpoint.Capture(run, ShameRoot(hunted, [player.NetId], target));
            JigsawNativeSession.Restore(run);
            await Hook.BeforeCombatStart(run, battle.Combat);
            NativeEventTests.Check(PileType.Draw.GetPile(player).Cards.All(card => card.GetType() != stallType), $"Shame {target} and non-hunted boundaries do not insert stalls.");
            NativeEventTests.Check(!JigsawHuntingCombat.IsNativeActThreeReinforcement(run), "Shame act is excluded from the native Act III FungiBeast reinforcement source.");
        }
    }

    private static IDisposable Inject(Assembly assembly, params Type[] types)
    {
        var added = types.Where(type => !ModelDb.Contains(type)).ToArray();
        foreach (var type in added) ModelDb.Inject(type);
        return new Scope(added);
    }

    private sealed class Scope(Type[] types) : IDisposable
    {
        public void Dispose() { foreach (var type in types) ModelDb.Remove(type); }
    }

    private static JigsawRun ShameRoot(bool hunted, IEnumerable<ulong> players, JigsawRoom targetRoom)
    {
        var map = JigsawRun.CreateForAct(null, 75, 13, false, players, players, isShameAct: true);
        foreach (ulong player in map.ActivePlayers) NativeEventTests.Check(map.ChooseEnd(player, EndChoice.Automatic).Success, "choose end");
        NativeEventTests.Check(map.FinishAutomatic(map.AutomaticOperation!, JigsawAutomatic.Solve(map, 0)).Success, "finish map");
        foreach (ulong player in map.ActivePlayers) NativeEventTests.Check(map.CompleteAncient(player).Success, "complete ancient");
        foreach (ulong player in map.ActivePlayers) NativeEventTests.Check(map.Continue(player).Success, "continue map");
        NativeEventTests.Check(map.SetRemainingSteps(hunted ? 0 : 100).Success, "steps");
        var previous = new Dictionary<int, int> { [0] = -1 }; var queue = new Queue<int>([0]);
        while (queue.TryDequeue(out int current)) foreach (var edge in map.Edges.Where(edge => edge.Touches(current)))
        { int next = edge.First == current ? edge.Second : edge.First; if (previous.TryAdd(next, current)) queue.Enqueue(next); }
        int target = map.Nodes.Where(node => node.Room == targetRoom).First(node => previous.ContainsKey(node.Id)).Id;
        var path = new List<int>(); for (int node = target; node != 0; node = previous[node]) path.Add(node); path.Reverse();
        foreach (int node in path) { var entry = map.BeginEnter(node)!; NativeEventTests.Check(map.ConfirmEnter(entry.Id).Success, "confirm enter"); if (node != target) NativeEventTests.Check(map.CompleteRoom(entry.Id).Success, "complete room"); }
        return map;
    }
}
