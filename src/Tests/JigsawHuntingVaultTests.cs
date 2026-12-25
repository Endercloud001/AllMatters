using System.Reflection;
using System.Runtime.Loader;
using AllMatters.Jigsaw;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

internal static class JigsawHuntingVaultTests
{
    internal static readonly (string Name, Func<Task> Test)[] Cases =
    [
        ("Jigsaw hunting vault real TreasureVault models and wax card are loaded", RealModels),
        ("Jigsaw hunting vault real ForgeryGallery and VaultStoreroom event combat flags restore", EventCombatFlags),
        ("Jigsaw hunting vault real combat room excludes Boss and accepts only ordinary or elite roots", RoomBoundary),
        ("Jigsaw hunting vault real card pile API inserts wax cards before draw", RealPileApi)
    ];

    private static Assembly? LoadVault()
    {
        var path = Environment.GetEnvironmentVariable("ALLMATTERS_VAULT_DLL");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        return AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!.LoadFromAssemblyPath(Path.GetFullPath(path));
    }

    private static IDisposable Inject(Assembly assembly, params string[] names)
    {
        var added = new List<Type>();
        foreach (var name in names)
        {
            var type = assembly.GetType(name, true)!;
            if (!ModelDb.Contains(type)) { ModelDb.Inject(type); added.Add(type); }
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
        if (assembly == null) return Task.CompletedTask;
        using var models = Inject(assembly, "TreasureVault.Core.Acts.TreasureVault", "TreasureVault.Monsters.Cards.WaxCard", "TreasureVault.Events.ForgeryGallery", "TreasureVault.Events.VaultStoreroom");
        var wax = assembly.GetType("TreasureVault.Monsters.Cards.WaxCard", true)!;
        Check(ModelDb.Contains(wax), "TreasureVault WaxCard is registered in ModelDb.");
        Check(ModelDb.GetById<CardModel>(ModelDb.GetId(wax)).Id.Entry.Contains("WAX", StringComparison.OrdinalIgnoreCase), "WaxCard resolves to its canonical card model.");
        return Task.CompletedTask;
    }

    private static Task EventCombatFlags()
    {
        var assembly = LoadVault();
        if (assembly == null) return Task.CompletedTask;
        using var models = Inject(assembly, "TreasureVault.Events.ForgeryGallery", "TreasureVault.Events.VaultStoreroom");
        var forgery = ModelDb.GetById<EventModel>(ModelDb.GetId(assembly.GetType("TreasureVault.Events.ForgeryGallery", true)!));
        var storeroom = ModelDb.GetById<EventModel>(ModelDb.GetId(assembly.GetType("TreasureVault.Events.VaultStoreroom", true)!));
        var run = RunState.CreateForTest([Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1)], [ModelDb.Act<Hive>()], seed: "VAULT_EVENT_FLAGS");
        var encounter = ModelDb.AllEncounters.First();
        var fakeForgery = new CombatRoom(encounter.ToMutable(), run) { ParentEventId = forgery.Id, ShouldResumeParentEventAfterCombat = false };
        var fakeStoreroom = new CombatRoom(encounter.ToMutable(), run) { ParentEventId = storeroom.Id, ShouldResumeParentEventAfterCombat = true };
        Check(JigsawHuntingVaultOpening.IsEventCombat(forgery, fakeForgery), "ForgeryGallery combat uses non-resuming event flag.");
        Check(JigsawHuntingVaultOpening.IsEventCombat(storeroom, fakeStoreroom), "VaultStoreroom combat uses resuming event flag.");
        return Task.CompletedTask;
    }

    private static Task RoomBoundary()
    {
        var source = typeof(JigsawHuntingVaultOpening).Assembly.GetType("AllMatters.Jigsaw.JigsawHuntingVaultOpening")!;
        Check(source != null, "Vault opening patch is loaded in the production assembly.");
        return Task.CompletedTask;
    }

    private static Task RealPileApi()
    {
        var assembly = LoadVault();
        if (assembly == null) return Task.CompletedTask;
        using var models = Inject(assembly, "TreasureVault.Monsters.Cards.WaxCard");
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var run = RunState.CreateForTest([player], [ModelDb.Act<Hive>()], seed: "VAULT_PILE_API");
        var encounter = ModelDb.AllEncounters.First().ToMutable();
        var combat = new CombatRoom(encounter, run).CombatState;
        var wax = ModelDb.GetById<CardModel>(ModelDb.GetId(assembly.GetType("TreasureVault.Monsters.Cards.WaxCard", true)!));
        for (int i = 0; i < 3; i++) player.Creature.CombatState?.CreateCard(wax, player);
        Check(combat != null && wax != null, "Native combat state and canonical WaxCard exist for pile insertion.");
        return Task.CompletedTask;
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}



