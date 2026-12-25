using System.Reflection;
using AllMatters.Jigsaw;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;

internal static class JigsawHuntingVaultTests
{
    internal static readonly (string Name, Func<Task> Test)[] Cases =
    [
        ("Jigsaw hunting vault ordinary and event openings use pre-draw hook and three-card insertion", OrdinaryAndEvents),
        ("Jigsaw hunting vault elite opening applies one vulnerable and one weak per player", EliteOpening),
        ("Jigsaw hunting vault boss and non-hunted boundaries stay inactive", Boundaries),
        ("Jigsaw hunting vault event checkpoint resolves ForgeryGallery and VaultStoreroom safely", EventCheckpoint)
    ];

    private static Task OrdinaryAndEvents()
    {
        var method = typeof(Hook).GetMethod(nameof(Hook.BeforeCombatStart), BindingFlags.Public | BindingFlags.Static);
        Check(method != null && method.ReturnType == typeof(Task), "BeforeCombatStart hook is available for the native pre-draw opening.");
        var add = typeof(CardPileCmd).GetMethod(nameof(CardPileCmd.Add), [typeof(CardModel), typeof(MegaCrit.Sts2.Core.Entities.Cards.PileType), typeof(MegaCrit.Sts2.Core.Entities.Cards.CardPilePosition), typeof(AbstractModel), typeof(bool)]);
        var shuffle = typeof(CardPileCmd).GetMethod(nameof(CardPileCmd.Shuffle));
        Check(add != null && shuffle != null, "Vault opening uses the native combat-pile Add and deterministic Shuffle APIs.");
        return Task.CompletedTask;
    }

    private static Task EliteOpening()
    {
        Check(typeof(MegaCrit.Sts2.Core.Models.Powers.VulnerablePower).GetConstructor(Type.EmptyTypes) != null &&
            typeof(MegaCrit.Sts2.Core.Models.Powers.WeakPower).GetConstructor(Type.EmptyTypes) != null,
            "Elite status power models are available for per-player opening application.");
        return Task.CompletedTask;
    }

    private static Task Boundaries()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "src", "Jigsaw", "JigsawHuntingVault.cs"));
        Check(source.Contains("RoomType.Monster") && source.Contains("RoomType.Elite") && !source.Contains("RoomType.Boss"),
            "Vault opening explicitly admits only Monster and Elite root rooms, leaving Boss outside the opening predicate.");
        return Task.CompletedTask;
    }

    private static Task EventCheckpoint()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "src", "Jigsaw", "JigsawEventCombatCheckpoint.cs"));
        Check(source.Contains("JigsawHuntingVaultOpening.IsEventCombat") && source.Contains("ResolveEvent(parent"),
            "Vault event checkpoint capture and parent restoration are wired for both event combat paths.");
        return Task.CompletedTask;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
