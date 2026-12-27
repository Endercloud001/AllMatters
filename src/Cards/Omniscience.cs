using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.ValueProps;
using STS2RitsuLib.Interop.AutoRegistration;
using STS2RitsuLib.Scaffolding.Content;
using AllMatters.Powers;
namespace AllMatters.Cards;
[RegisterCard(typeof(EventCardPool), FullPublicEntry = "ALL_MATTERS_OMNISCIENCE")]
public sealed class Omniscience : ModCardTemplate
{
    public Omniscience() : base(4, CardType.Skill, CardRarity.Event, TargetType.Self) { }
    public override CardPoolModel VisualCardPool => ModelDb.CardPool<ColorlessCardPool>();
    public override CardAssetProfile AssetProfile => new(PortraitPath: "res://AllMatters/images/card_portraits/omniscience.png");
    public override IEnumerable<CardKeyword> CanonicalKeywords => [CardKeyword.Exhaust];
    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        OmniscienceResolution.BeginSelection(Owner);
        try
        {
            var prefs = new MegaCrit.Sts2.Core.CardSelection.CardSelectorPrefs(
                new MegaCrit.Sts2.Core.Localization.LocString("card_selection", "ALL_MATTERS_OMNISCIENCE"), 1);
            var drainContext = choiceContext;
            IEnumerable<CardModel> selected;
#if !STS2_PUBLIC
            if (choiceContext is BranchingPlayerChoiceContext branching)
            {
                void OnBranched(HookPlayerChoiceContext created) => drainContext = created;
                branching.AfterBranched += OnBranched;
                try
                {
                    selected = await CardSelectCmd.FromCombatPile(choiceContext, Owner.PlayerCombatState!.DrawPile, Owner, prefs);
                }
                finally
                {
                    branching.AfterBranched -= OnBranched;
                }
            }
            else
#endif
            {
                selected = await CardSelectCmd.FromCombatPile(choiceContext, Owner.PlayerCombatState!.DrawPile, Owner, prefs);
            }
            foreach (var card in selected)
            {
                // Reserve the chosen card before another queued Omniscience opens its selector.
                await CardPileCmd.Add(card, PileType.Play);
                OmniscienceResolution.Enqueue(Owner, card, drainContext);
            }
        }
        finally
        {
            await OmniscienceResolution.EndSelection(Owner);
        }
    }
    protected override void OnUpgrade() => EnergyCost.UpgradeBy(-1);
}

// Native OnPlayWrapper must finish (including Exhaust and after-play hooks) before
// a chosen Omniscience opens its next selector. The per-owner FIFO drains only once
// both active wrappers and any paused foreign-owner selections for that owner settle.
internal sealed class OmniscienceResolution
{
    private static readonly ConditionalWeakTable<Player, OmniscienceResolution> Pending = new();
    private readonly Queue<(CardModel Card, PlayerChoiceContext Context)> _cards = new();
    private int _activeWrappers;
    private int _pendingSelections;
    private bool _draining;
    private CardModel? _repeating;
    private TaskCompletionSource? _idle;

    internal static bool IsRepeating(CardModel card)
        => Pending.TryGetValue(card.Owner, out var queue) && ReferenceEquals(queue._repeating, card);

    internal static bool HasPendingWork(Player owner)
        => Pending.TryGetValue(owner, out var queue) &&
           (queue._activeWrappers > 0 || queue._pendingSelections > 0 || queue._draining || queue._cards.Count > 0);

    internal static Task WaitUntilIdle(Player owner)
    {
        if (!HasPendingWork(owner))
            return Task.CompletedTask;
        var queue = Pending.GetOrCreateValue(owner);
        return (queue._idle ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
    }

    internal static void BeginWrapper(Player owner)
        => Pending.GetOrCreateValue(owner)._activeWrappers++;

    internal static void BeginSelection(Player owner)
        => Pending.GetOrCreateValue(owner)._pendingSelections++;

    internal static void Enqueue(Player owner, CardModel card, PlayerChoiceContext context)
        => Pending.GetOrCreateValue(owner)._cards.Enqueue((card, context));

    internal static async Task EndSelection(Player owner)
    {
        var queue = Pending.GetOrCreateValue(owner);
        if (queue._pendingSelections > 0)
            queue._pendingSelections--;
        if (queue._activeWrappers > 0 || queue._pendingSelections > 0 || queue._draining)
        {
            SignalIfIdle(queue);
            return;
        }

        try
        {
            await DrainAsync(queue);
        }
        finally
        {
            AllMatters.Relics.RoseSaltReplay.TryConsumeForcedEndIfIdle(owner);
            SignalIfIdle(queue);
        }
    }

    internal static async Task Complete(Task nativePlay, Omniscience source, PlayerChoiceContext context)
    {
        var queue = Pending.GetOrCreateValue(source.Owner);
        try
        {
            await nativePlay;
        }
        catch
        {
            queue._activeWrappers = Math.Max(0, queue._activeWrappers - 1);
            if (queue._pendingSelections == 0 && !queue._draining)
                queue._cards.Clear();
            SignalIfIdle(queue);
            throw;
        }

        queue._activeWrappers = Math.Max(0, queue._activeWrappers - 1);
        if (queue._draining || queue._pendingSelections > 0 || queue._activeWrappers > 0)
        {
            SignalIfIdle(queue);
            return;
        }

        try
        {
            await DrainAsync(queue);
        }
        finally
        {
            AllMatters.Relics.RoseSaltReplay.TryConsumeForcedEndIfIdle(source.Owner);
            SignalIfIdle(queue);
        }
    }

    private static async Task DrainAsync(OmniscienceResolution queue)
    {
        if (queue._draining)
            return;
        queue._draining = true;
        try
        {
            while (queue._cards.TryDequeue(out var entry))
            {
                var (card, context) = entry;
                card.CanPlay(out var reason, out _);
                if ((reason & ~(UnplayableReason.EnergyCostTooHigh | UnplayableReason.StarCostTooHigh)) == UnplayableReason.None)
                {
                    queue._repeating = card;
                    try
                    {
                        await CardCmd.AutoPlay(context, card, null);
                    }
                    finally
                    {
                        queue._repeating = null;
                    }
                }
                // Native Power resolution removes the card from combat. Preserve that
                // result; ordinary/exhaust cards finish in the Exhaust pile.
                if (card.Pile != null && card.Pile.Type != PileType.Exhaust)
                    await CardCmd.Exhaust(context, card);
            }
        }
        catch
        {
            if (queue._pendingSelections == 0)
                queue._cards.Clear();
            throw;
        }
        finally
        {
            queue._draining = false;
        }
    }

    private static void SignalIfIdle(OmniscienceResolution queue)
    {
        if (queue._activeWrappers == 0 && queue._pendingSelections == 0 && !queue._draining && queue._cards.Count == 0)
        {
            var idle = queue._idle;
            queue._idle = null;
            idle?.TrySetResult();
        }
    }
}

[HarmonyLib.HarmonyPatch(typeof(CardModel), nameof(CardModel.OnPlayWrapper))]
internal static class OmniscienceAfterNativePlay
{
    [HarmonyLib.HarmonyPriority(HarmonyLib.Priority.First)]
    private static void Prefix(CardModel __instance)
    {
        if (__instance is Omniscience source)
            OmniscienceResolution.BeginWrapper(source.Owner);
    }

    private static void Postfix(CardModel __instance, PlayerChoiceContext choiceContext, ref Task __result)
    {
        if (__instance is Omniscience source)
            __result = OmniscienceResolution.Complete(__result, source, choiceContext);
    }
}

[HarmonyLib.HarmonyPatch(typeof(CardModel), "GeneratePlayCount")]
internal static class OmniscienceNativeRepeat
{
    private static void Postfix(CardModel __instance, ref Task<int> __result)
    {
        if (OmniscienceResolution.IsRepeating(__instance))
            __result = AddOnePlay(__result);
    }
    private static async Task<int> AddOnePlay(Task<int> nativeCount) => await nativeCount + 1;
}
