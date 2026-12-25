using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Entities.Players;
using System.Reflection;
using System.Runtime.Loader;
using AllMatters.Jigsaw;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

internal static class JigsawHuntingVaultTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ALLMATTERS_VAULT_DLL")))
                yield break;
            yield return ("Jigsaw hunting vault real TreasureVault models and wax card are loaded", RealModels);
            yield return ("Jigsaw hunting vault real ForgeryGallery and VaultStoreroom event combat flags restore", EventCombatFlags);
            yield return ("Jigsaw hunting vault real elite opening applies per-player debuffs", EliteOpening);
            yield return ("Jigsaw hunting vault real Boss and non-hunted boundaries stay inactive", BossAndNonHunted);
            yield return ("Jigsaw hunting vault real card pile API inserts wax cards before draw", RealPileApi);
        }
    }

    private static Assembly? LoadVault()
    {
        var path = Environment.GetEnvironmentVariable("ALLMATTERS_VAULT_DLL");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;
        return AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!.LoadFromAssemblyPath(Path.GetFullPath(path));
    }

    private static IDisposable Inject(Assembly assembly, params string[] names)
    {
        var added = new List<Type>();
        foreach (var name in names)
        {
            var type = assembly.GetType(name, true)!;
            if (!ModelDb.Contains(type))
            { ModelDb.Inject(type); added.Add(type); }
        }
        return new Scope(added);
    }

    private sealed class Scope(List<Type> types) : IDisposable
    {
        public void Dispose() { foreach (var type in types) ModelDb.Remove(type); }
    }

    private static Task RealModels()
    {
        var assembly = LoadVault();
        if (assembly == null)
            return Task.CompletedTask;
        using var models = Inject(assembly, "TreasureVault.Core.Acts.TreasureVault", "TreasureVault.Monsters.Cards.WaxCard", "TreasureVault.Events.ForgeryGallery", "TreasureVault.Events.VaultStoreroom");
        var wax = assembly.GetType("TreasureVault.Monsters.Cards.WaxCard", true)!;
        Check(ModelDb.Contains(wax), "TreasureVault WaxCard is registered in ModelDb.");
        Check(ModelDb.GetById<CardModel>(ModelDb.GetId(wax)).Id.Entry.Contains("WAX", StringComparison.OrdinalIgnoreCase), "WaxCard resolves to its canonical card model.");
        return Task.CompletedTask;
    }

    private static Task EventCombatFlags()
    {
        var assembly = LoadVault();
        if (assembly == null)
            return Task.CompletedTask;
        using var models = Inject(assembly, "TreasureVault.Events.ForgeryGallery", "TreasureVault.Events.VaultStoreroom");
        var forgeryCanonical = ModelDb.GetById<EventModel>(ModelDb.GetId(assembly.GetType("TreasureVault.Events.ForgeryGallery", true)!));
        var storeroomCanonical = ModelDb.GetById<EventModel>(ModelDb.GetId(assembly.GetType("TreasureVault.Events.VaultStoreroom", true)!));
        var run = RunState.CreateForTest([Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1)], [ModelDb.Act<Hive>()], seed: "VAULT_EVENT_FLAGS");
        var forgery = forgeryCanonical.ToMutable();
        var storeroom = storeroomCanonical.ToMutable();
        var encounter = ModelDb.AllEncounters.First();
        var fakeForgery = new CombatRoom(encounter.ToMutable(), run) { ParentEventId = forgery.Id, ShouldResumeParentEventAfterCombat = false };
        var fakeStoreroom = new CombatRoom(encounter.ToMutable(), run) { ParentEventId = storeroom.Id, ShouldResumeParentEventAfterCombat = true };
        Check(JigsawHuntingVaultOpening.IsEventCombat(forgery, fakeForgery), "ForgeryGallery combat uses non-resuming event flag.");
        Check(JigsawHuntingVaultOpening.IsEventCombat(storeroom, fakeStoreroom), "VaultStoreroom combat uses resuming event flag.");
        Check(!JigsawHuntingVaultOpening.IsEventCombat(forgery, fakeStoreroom) && !JigsawHuntingVaultOpening.IsEventCombat(storeroom, fakeForgery),
            "Vault event combat matching rejects the opposite parent-resume flag.");
        JigsawHuntingVaultOpening.RestoreEventPhase(forgery, victory: false);
        Check(!forgery.IsFinished, "ForgeryGallery combat recovery restores its fight page without finishing the parent event.");
        JigsawHuntingVaultOpening.RestoreEventPhase(forgery, victory: true);
        Check(forgery.IsFinished, "ForgeryGallery victory recovery finishes the non-resuming parent event.");
        JigsawHuntingVaultOpening.RestoreEventPhase(storeroom, victory: false);
        Check(!storeroom.IsFinished, "VaultStoreroom combat recovery restores its ambush page without finishing the parent event.");
        JigsawHuntingVaultOpening.RestoreEventPhase(storeroom, victory: true);
        Check(!storeroom.IsFinished, "VaultStoreroom victory recovery resumes the parent event instead of finishing it.");
        return Task.CompletedTask;
    }

    private static async Task EliteOpening()
    {
        var assembly = LoadVault();
        if (assembly == null)
            return;
        var vaultActType = assembly.GetType("TreasureVault.Core.Acts.TreasureVault", true)!;
        var waxType = assembly.GetType("TreasureVault.Monsters.Cards.WaxCard", true)!;
        using var models = Inject(assembly, "TreasureVault.Core.Acts.TreasureVault", "TreasureVault.Monsters.Cards.WaxCard");
        var players = Enumerable.Range(1, 2).Select(id => Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, (ulong)id)).ToArray();
        var run = RunState.CreateForTest([players[0]], acts: [ModelDb.Act<Hive>()], seed: "VAULT_REAL_ELITE");
        ((IList<ActModel>)run.Acts)[0] = ModelDb.GetById<ActModel>(ModelDb.GetId(vaultActType)).ToMutable();
        var encounter = ModelDb.AllEncounters.First(e => e.RoomType == RoomType.Elite).ToMutable();
        using var battle = new HeadlessTestSetup.EncounterCombatScope(run, encounter);
        foreach (var player in players.Skip(1))
        { player.RunState = run; battle.Combat.AddPlayer(player); player.ResetCombatState(); }
        run.PushRoom(new CombatRoom(battle.Combat));
        JigsawCheckpoint.Capture(run, BossRoot(true, [players[0].NetId], JigsawRoom.Elite));
        JigsawNativeSession.Restore(run);
        await Hook.BeforeCombatStart(run, battle.Combat);
        foreach (var player in players)
            Check(player.Creature.GetPowerAmount<VulnerablePower>() == 1 && player.Creature.GetPowerAmount<WeakPower>() == 1 && PileType.Draw.GetPile(player).Cards.All(c => c.GetType() != waxType), "Elite opening applies exactly one Vulnerable and Weak without WaxCards.");
        await Hook.BeforeCombatStart(run, battle.Combat);
        Check(players.All(p => p.Creature.GetPowerAmount<VulnerablePower>() == 1 && p.Creature.GetPowerAmount<WeakPower>() == 1), "Repeated elite opening does not stack debuffs.");
    }
    private static async Task BossAndNonHunted()
    {
        var assembly = LoadVault();
        if (assembly == null)
            return;
        var vaultActType = assembly.GetType("TreasureVault.Core.Acts.TreasureVault", true)!;
        var waxType = assembly.GetType("TreasureVault.Monsters.Cards.WaxCard", true)!;
        using var models = Inject(assembly, "TreasureVault.Core.Acts.TreasureVault", "TreasureVault.Monsters.Cards.WaxCard");
        foreach ((JigsawRoom root, bool hunted) in new[] { (JigsawRoom.Boss, true), (JigsawRoom.Combat, false), (JigsawRoom.Elite, false) })
        {
            var players = Enumerable.Range(1, 2).Select(id => Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, (ulong)id)).ToArray();
            var run = RunState.CreateForTest([players[0]], acts: [ModelDb.Act<Hive>()], seed: "VAULT_BOUNDARY");
            ((IList<ActModel>)run.Acts)[0] = ModelDb.GetById<ActModel>(ModelDb.GetId(vaultActType)).ToMutable();
            var encounter = ModelDb.AllEncounters.First(e => e.RoomType == (root == JigsawRoom.Boss ? RoomType.Boss : root == JigsawRoom.Elite ? RoomType.Elite : RoomType.Monster)).ToMutable();
            using var battle = new HeadlessTestSetup.EncounterCombatScope(run, encounter);
            foreach (var player in players.Skip(1))
            { player.RunState = run; battle.Combat.AddPlayer(player); player.ResetCombatState(); }
            run.PushRoom(new CombatRoom(battle.Combat));
            JigsawCheckpoint.Capture(run, BossRoot(hunted, [players[0].NetId], root));
            JigsawNativeSession.Restore(run);
            await Hook.BeforeCombatStart(run, battle.Combat);
            foreach (var player in players)
                Check(PileType.Draw.GetPile(player).Cards.All(c => c.GetType() != waxType) && player.Creature.GetPowerAmount<VulnerablePower>() == 0 && player.Creature.GetPowerAmount<WeakPower>() == 0, "Boss and non-hunted boundaries remain inactive.");
        }
    }
    private static async Task RealPileApi()
    {
        var assembly = LoadVault();
        if (assembly == null)
            return;
        var vaultActType = assembly.GetType("TreasureVault.Core.Acts.TreasureVault", true)!;
        var waxType = assembly.GetType("TreasureVault.Monsters.Cards.WaxCard", true)!;
        using var models = Inject(assembly, "TreasureVault.Core.Acts.TreasureVault", "TreasureVault.Monsters.Cards.WaxCard");
        var players = Enumerable.Range(1, 2).Select(id => Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, (ulong)id)).ToArray();
        var run = RunState.CreateForTest([players[0]], acts: [ModelDb.Act<Hive>()], seed: "VAULT_REAL_OPENING");
        run.CurrentActIndex = 0;
        ((IList<ActModel>)run.Acts)[0] = ModelDb.GetById<ActModel>(ModelDb.GetId(vaultActType)).ToMutable();
        using var battle = new HeadlessTestSetup.EncounterCombatScope(run, ModelDb.Encounter<SpinyToadNormal>().ToMutable());
        foreach (var player in players.Skip(1))
        { player.RunState = run; battle.Combat.AddPlayer(player); player.ResetCombatState(); }
        run.PushRoom(new CombatRoom(battle.Combat));
        foreach (var player in players)
            while (PileType.Draw.GetPile(player).Cards.Count < 5)
                await CardPileCmd.Add(battle.Combat.CreateCard(player.Deck.Cards[PileType.Draw.GetPile(player).Cards.Count % player.Deck.Cards.Count].CanonicalInstance, player),
                    PileType.Draw, CardPilePosition.Random, null, skipVisuals: true);
        JigsawCheckpoint.Capture(run, BossRoot(true, [players[0].NetId], JigsawRoom.Combat));
        JigsawNativeSession.Restore(run);
        await Hook.BeforeCombatStart(run, battle.Combat);
        foreach (var player in players)
            await CardPileCmd.Draw(new ThrowingPlayerChoiceContext(), 5, player);
        foreach (var player in players)
        {
            int wax = PileType.Hand.GetPile(player).Cards.Count(c => c.GetType() == waxType) + PileType.Draw.GetPile(player).Cards.Count(c => c.GetType() == waxType);
            Check(wax == 3 && PileType.Deck.GetPile(player).Cards.All(c => c.GetType() != waxType) &&
                PileType.Hand.GetPile(player).Cards.Any(c => c.GetType() == waxType) &&
                player.Creature.GetPowerAmount<VulnerablePower>() == 0 && player.Creature.GetPowerAmount<WeakPower>() == 0,
                "Native hunted Vault ordinary opening gives each player exactly three transient WaxCard instances and no debuffs.");
        }
        await Hook.BeforeCombatStart(run, battle.Combat);
        Check(players.All(p => PileType.Hand.GetPile(p).Cards.Count(c => c.GetType() == waxType) + PileType.Draw.GetPile(p).Cards.Count(c => c.GetType() == waxType) == 3),
            "Repeated native opening hook does not duplicate WaxCards.");
    }

    private static JigsawRun BossRoot(bool hunted, IEnumerable<ulong> players, JigsawRoom targetRoom)
    {
        var map = JigsawRun.Create(75, players: players);
        foreach (ulong player in map.ActivePlayers)
            NativeEventTests.Check(map.ChooseEnd(player, EndChoice.Automatic).Success, "choose end");
        NativeEventTests.Check(map.FinishAutomatic(map.AutomaticOperation!, JigsawAutomatic.Solve(map, 0)).Success, "finish map");
        foreach (ulong player in map.ActivePlayers)
            NativeEventTests.Check(map.CompleteAncient(player).Success, "complete ancient");
        foreach (ulong player in map.ActivePlayers)
            NativeEventTests.Check(map.Continue(player).Success, "continue map");
        NativeEventTests.Check(map.SetRemainingSteps(hunted ? 0 : 100).Success, "steps");
        var queue = new Queue<int>();
        var previous = new Dictionary<int, int> { [0] = -1 };
        queue.Enqueue(0);
        while (queue.TryDequeue(out int current))
            foreach (var edge in map.Edges.Where(edge => edge.Touches(current)))
            {
                int next = edge.First == current ? edge.Second : edge.First;
                if (previous.TryAdd(next, current))
                    queue.Enqueue(next);
            }
        int target = map.Nodes.Where(node => node.Room == targetRoom).First(node => previous.ContainsKey(node.Id)).Id;
        var path = new List<int>();
        for (int node = target; node != 0; node = previous[node])
            path.Add(node);
        path.Reverse();
        foreach (int node in path)
        {
            var entry = map.BeginEnter(node)!;
            NativeEventTests.Check(map.ConfirmEnter(entry.Id).Success, "confirm enter");
            if (node != target)
                NativeEventTests.Check(map.CompleteRoom(entry.Id).Success, "complete room");
        }
        return map;
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
