// SPDX-License-Identifier: GPL-3.0-only
// Adapted from Slay the Spire 1 Vampires; personal choices, fake vial, Pael's
// Blood and the Blood-Soaked Rose are defined by docs/v0.1.3-scope.md.
using AllMatters.Cards;
using AllMatters.Relics;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;
using STS2RitsuLib.Interop.AutoRegistration;
using STS2RitsuLib.Scaffolding.Content;
using STS2RitsuLib.Utils;
using BiteCard = AllMatters.Cards.Bite;

namespace AllMatters.Events;

[RegisterSharedEvent]
public sealed class Vampires : ModEventTemplate
{
    internal const int BiteCount = 5;
    internal const int MaxFakeRemovals = 6;

    private const string EventEntry = "ALL_MATTERS_EVENT_VAMPIRES";

    private bool _resolving;
    private RelicModel? _paelsReward;

    public override bool IsShared => false;

    public override EventAssetProfile AssetProfile => new(
        InitialPortraitPath: "res://AllMatters/images/events/vampires.png");

    public override bool IsAllowed(IRunState runState) => runState.CurrentActIndex is 1 or 2
        && runState.Players.All(player => player.Deck.Cards.Any(VampireRules.IsNativeBasicStrike));

    protected override IEnumerable<DynamicVar> CanonicalVars =>
    [
        new IntVar("MaxHpCost", 0),
        new IntVar("HpCost", 0),
    ];

    public override void CalculateVars()
    {
        var owner = Owner;
        if (owner == null)
            return;
        DynamicVars["MaxHpCost"].BaseValue = VampireRules.MaxHpCost(owner.Creature.MaxHp);
        DynamicVars["HpCost"].BaseValue = VampireRules.CurrentHpCost(owner.Creature.CurrentHp);
    }

    protected override IReadOnlyList<EventOption> GenerateInitialOptions()
    {
        var owner = Owner!;
        bool canExchange = VampireRules.RemovableStrikes(owner).Count > 0;
        var biteTips = BiteHoverTips(owner);
        var options = new List<EventOption>
        {
            new(this, canExchange ? Accept : null,
                InitialOptionKey(canExchange ? "ACCEPT" : "ACCEPT_LOCKED"), biteTips),
        };

        if (owner.Relics.Any(relic => relic is BloodVial))
        {
            options.Add(new EventOption(this, canExchange ? ShowTrueVial : null,
                InitialOptionKey(canExchange ? "TRUE" : "TRUE_LOCKED"),
                [.. HoverTipFactory.FromRelic(ModelDb.Relic<BloodVial>()), .. biteTips]));
        }

        // The real vial always wins the display when both vials are held and is
        // never consumed; only the fake vial is offered and removed otherwise.
        if (owner.Relics.Any(relic => relic is FakeBloodVial)
            && !owner.Relics.Any(relic => relic is BloodVial))
        {
            options.Add(new EventOption(this, ShowFakeVial, InitialOptionKey("FAKE"),
                [.. HoverTipFactory.FromRelic(ModelDb.Relic<FakeBloodVial>())]));
        }

        bool rose = owner.Relics.Any(relic => relic is BloodSoakedRose);
        if (!rose && owner.Relics.Any(relic => relic is PaelsBlood))
        {
            var reward = PaelsReward(owner);
            if (reward == null)
            {
                options.Add(new EventOption(this, null, InitialOptionKey("PAELS_LOCKED"), []));
            }
            else
            {
                var option = new EventOption(this, ShowPaels, InitialOptionKey("PAELS"),
                    [.. HoverTipFactory.FromRelic(reward)]);
                option.Description.Add("RelicName", reward.Title);
                options.Add(option);
            }
        }

        if (rose && RoseTargets(owner).Count > 0)
        {
            options.Add(new EventOption(this, ShowRose, InitialOptionKey("ROSE"),
                [.. HoverTipFactory.FromCardWithCardHoverTips<Enthralled>()]));
        }

        options.Add(new EventOption(this, Refuse, InitialOptionKey("REFUSE"), []));
        return options;
    }

    // Normal events save their entry inventory, not their current page. Restore
    // the stage recorded by the native event-choice history so reconnects resume
    // the attacked/finished page instead of applying a second transaction.
    protected override void SetInitialEventState(bool isPreFinished)
    {
        if (isPreFinished)
        {
            base.SetInitialEventState(isPreFinished);
            return;
        }

        switch (RestoredOption())
        {
            case "ACCEPT":
                SetEventFinished(PageDescription("ACCEPT"));
                return;
            case "TRUE":
                SetEventFinished(PageDescription("TRUE"));
                return;
            case "FAKE":
                ShowAttackedPage();
                return;
            case "WAKE":
                SetEventFinished(PageDescription("WAKE"));
                return;
            case "PAELS":
                SetEventFinished(PageDescription("PAELS"));
                return;
            case "ROSE":
                SetEventFinished(PageDescription("ROSE"));
                return;
            case "REFUSE":
                SetEventFinished(PageDescription("REFUSE"));
                return;
            default:
                base.SetInitialEventState(isPreFinished);
                return;
        }
    }

    private async Task Accept()
    {
        if (IsFinished || _resolving)
            return;
        _resolving = true;
        await LoseMaxHp(VampireRules.MaxHpCost(Owner!.Creature.MaxHp));
        if (Owner!.Creature.IsDead)
        {
            SetEventFinished(PageDescription("DEAD"));
            return;
        }
        await ExchangeStrikesForBites(Owner!);
        SetEventFinished(PageDescription("ACCEPT"));
    }

    private async Task ShowTrueVial()
    {
        if (IsFinished || _resolving)
            return;
        _resolving = true;
        await ExchangeStrikesForBites(Owner!);
        SetEventFinished(PageDescription("TRUE"));
    }

    private async Task ShowFakeVial()
    {
        if (IsFinished || _resolving)
            return;
        _resolving = true;
        var owner = Owner!;

        var fake = owner.Relics.OfType<FakeBloodVial>().FirstOrDefault();
        if (fake != null)
            await RelicCmd.Remove(fake);

        int hpCost = VampireRules.CurrentHpCost(owner.Creature.CurrentHp);
        if (hpCost > 0)
            await DamageOwner(hpCost);

        var candidates = owner.Deck.Cards.Where(card => card.IsRemovable).ToList();
        int removeCount = Math.Min(MaxFakeRemovals,
            Math.Min(candidates.Count, Math.Max(0, owner.Deck.Cards.Count - 1)));
        var removed = new List<CardModel>(removeCount);
        for (int i = 0; i < removeCount; i++)
        {
            int index = Rng.NextInt(candidates.Count);
            removed.Add(candidates[index]);
            candidates.RemoveAt(index);
        }
        if (removed.Count > 0)
            await CardPileCmd.RemoveFromDeck(removed, showPreview: false);

        ShowAttackedPage();
    }

    private void ShowAttackedPage() => SetEventState(PageDescription("ATTACK"),
    [
        new EventOption(this, Wake, $"{EventEntry}.pages.ATTACK.options.WAKE", []),
    ]);

    private Task Wake()
    {
        if (IsFinished)
            return Task.CompletedTask;
        SetEventFinished(PageDescription("WAKE"));
        return Task.CompletedTask;
    }

    private async Task ShowPaels()
    {
        if (IsFinished || _resolving)
            return;
        _resolving = true;
        if (_paelsReward != null)
            await RelicCmd.Obtain(_paelsReward.ToMutable(), Owner!);
        SetEventFinished(PageDescription("PAELS"));
    }

    private async Task ShowRose()
    {
        if (IsFinished || _resolving)
            return;
        _resolving = true;
        foreach (var target in RoseTargets(Owner!))
            await ConvertToExhaust(target);
        SetEventFinished(PageDescription("ROSE"));
    }

    private Task Refuse()
    {
        if (IsFinished || _resolving)
            return Task.CompletedTask;
        _resolving = true;
        SetEventFinished(PageDescription("REFUSE"));
        return Task.CompletedTask;
    }

    // Remove every non-Eternal native basic strike. A bottled strike is changed
    // through the native transformation path so its animation and the egg's
    // add-to-deck hook run; the binding is moved to the actual added Bite.
    private static async Task ExchangeStrikesForBites(Player owner)
    {
        var strikes = VampireRules.RemovableStrikes(owner);
        if (strikes.Count == 0)
            return;

        var bottled = new List<(CardModel Card, string Entry)>();
        foreach (var card in strikes)
        {
            var original = card.DeckVersion ?? card;
            string? entry = BottledCard.Binding.GetValueOrDefault(original);
            if (!string.IsNullOrEmpty(entry) && BottledCard.IsBound(card))
                bottled.Add((card, entry));
        }

        int slotCount = Math.Min(bottled.Count, BiteCount);
        var transformed = new HashSet<CardModel>();
        int bites = 0;

        for (int i = 0; i < slotCount; i++)
        {
            var (card, entry) = bottled[i];
            var original = card.DeckVersion ?? card;
            BottledCard.Binding.Remove(original);
            try
            {
                var replacement = owner.RunState.CreateCard(ModelDb.Card<BiteCard>(), owner);
                var result = await CardCmd.Transform(card, replacement, CardPreviewStyle.EventLayout);
                if (result?.cardAdded is { } addedCard)
                {
                    BottledCard.Binding[addedCard] = entry;
                    transformed.Add(card);
                    bites++;
                }
                else
                {
                    BottledCard.Binding[original] = entry;
                }
            }
            catch
            {
                BottledCard.Binding[original] = entry;
                throw;
            }
        }

        // A sixth or later bottled strike cannot attach to one of the fixed five
        // Bites; release it so the deck removal below remains valid.
        foreach (var (card, _) in bottled.Skip(slotCount))
            BottledCard.Binding.Remove(card.DeckVersion ?? card);

        // Clear bindings whose bottle was lost so they cannot block removal.
        foreach (var card in strikes)
        {
            if (!BottledCard.IsBound(card))
                BottledCard.Binding.Remove(card.DeckVersion ?? card);
        }

        var toRemove = strikes.Where(card => !transformed.Contains(card)).ToArray();
        if (toRemove.Length > 0)
            await CardPileCmd.RemoveFromDeck(toRemove, showPreview: false);

        var previews = new List<CardPileAddResult>();
        int remaining = BiteCount - bites;
        for (int i = 0; i < remaining; i++)
        {
            var bite = owner.RunState.CreateCard(ModelDb.Card<BiteCard>(), owner);
            var result = await CardPileCmd.Add(bite, PileType.Deck);
            if (result.success)
            {
                bites++;
                previews.Add(result);
            }
        }
        if (previews.Count > 0)
            CardCmd.PreviewCardPileAdd(previews, 2f);
    }

    // Use the native transformation animation while keeping the instance state
    // that matters by recording the conversion on the replacement itself.
    private async Task ConvertToExhaust(CardModel target)
    {
        var original = target.DeckVersion ?? target;
        bool bound = BottledCard.IsBound(target);
        string? bottle = BottledCard.Binding.GetValueOrDefault(original);
        if (bound)
            BottledCard.Binding.Remove(original);

        RoseConversion.Mark(target);
        try
        {
            var replacement = Owner!.RunState.CreateCard(ModelDb.Card<Enthralled>(), Owner);
            var result = await CardCmd.Transform(target, replacement, CardPreviewStyle.EventLayout);
            if (result?.cardAdded is { } added)
            {
                RoseConversion.Mark(added);
                added.AddKeyword(CardKeyword.Exhaust);
                if (bound && !string.IsNullOrEmpty(bottle))
                    BottledCard.Binding[added] = bottle;
            }
            else
            {
                RoseConversion.Unmark(target);
                if (bound && !string.IsNullOrEmpty(bottle))
                    BottledCard.Binding[original] = bottle;
            }
        }
        catch
        {
            RoseConversion.Unmark(target);
            if (bound && !string.IsNullOrEmpty(bottle))
                BottledCard.Binding[original] = bottle;
            throw;
        }
    }

    private RelicModel? PaelsReward(Player owner)
    {
        if (_paelsReward != null)
            return _paelsReward;
        var held = owner.Relics.Select(relic => relic.Id).ToHashSet();
        var candidates = VampireRules.PaelsRewards().Where(relic => !held.Contains(relic.Id)).ToArray();
        _paelsReward = candidates.Length == 0 ? null : candidates[Rng.NextInt(candidates.Length)];
        return _paelsReward;
    }

    private static List<CardModel> RoseTargets(Player owner) => owner.Deck.Cards
        .Where(card => card is Enthralled && card.Keywords.Contains(CardKeyword.Eternal))
        .ToList();

    private static IHoverTip[] BiteHoverTips(Player owner)
    {
        var card = ModelDb.Card<BiteCard>().ToMutable();
        if (owner.Relics.Any(relic => relic is MoltenEgg))
        {
            card.UpgradeInternal();
            card.FinalizeUpgradeInternal();
        }
        return [HoverTipFactory.FromCard(card)];
    }

    private string? RestoredOption()
    {
        var owner = Owner;
        var history = owner?.RunState.CurrentMapPointHistoryEntry?.GetEntry(owner.NetId);
        if (history == null)
            return null;

        string prefix = EventEntry + ".pages.";
        string? last = null;
        foreach (var choice in history.EventChoices)
        {
            string key = choice.Title.LocEntryKey;
            if (choice.Title.LocTable != "events" || !key.StartsWith(prefix, StringComparison.Ordinal))
                continue;
            int at = key.LastIndexOf(".options.", StringComparison.Ordinal);
            if (at < 0)
                continue;
            string rest = key[(at + ".options.".Length)..];
            int dot = rest.IndexOf('.');
            last = dot >= 0 ? rest[..dot] : rest;
        }
        return last;
    }

    private async Task LoseMaxHp(int amount)
    {
#if STS2_PUBLIC
        await CreatureCmd.LoseMaxHp(new ThrowingPlayerChoiceContext(), Owner!.Creature, amount, false);
#else
        await CreatureCmd.LoseMaxHp(new ThrowingPlayerChoiceContext(), Owner!.Creature, amount, null);
#endif
    }

    private async Task DamageOwner(int amount)
    {
#if STS2_PUBLIC
        await CreatureCmd.Damage(new ThrowingPlayerChoiceContext(), Owner!.Creature, amount,
            ValueProp.Unblockable | ValueProp.Unpowered, dealer: null, cardSource: null);
#else
        await CreatureCmd.Damage(new ThrowingPlayerChoiceContext(), Owner!.Creature, amount,
            ValueProp.Unblockable | ValueProp.Unpowered, dealer: null, cardSource: null, cardPlay: null);
#endif
    }
}

internal static class VampireRules
{
    private static readonly Lazy<HashSet<ModelId>> StrikeIds = new(CreateStrikeIds);

    internal static bool IsNativeBasicStrike(CardModel card) => StrikeIds.Value.Contains(card.Id);

    internal static List<CardModel> RemovableStrikes(Player owner) => owner.Deck.Cards
        .Where(card => IsNativeBasicStrike(card) && !card.Keywords.Contains(CardKeyword.Eternal))
        .ToList();

    internal static int MaxHpCost(int maxHp) => (int)Math.Ceiling(maxHp * 0.30m);

    internal static int CurrentHpCost(int currentHp) =>
        Math.Min((int)Math.Ceiling(currentHp * 0.30m), Math.Max(0, currentHp - 1));

    internal static RelicModel[] PaelsRewards() =>
    [
        ModelDb.Relic<UnsettlingLamp>(),
        ModelDb.Relic<MummifiedHand>(),
        ModelDb.Relic<DemonTongue>(),
        ModelDb.Relic<BloodVial>(),
        ModelDb.Relic<DarkstonePeriapt>(),
        ModelDb.Relic<GhostSeed>(),
        ModelDb.Relic<Brimstone>(),
    ];

    private static HashSet<ModelId> CreateStrikeIds()
    {
        HashSet<ModelId> ids = new()
        {
            ModelDb.Card<StrikeIronclad>().Id,
            ModelDb.Card<StrikeSilent>().Id,
            ModelDb.Card<StrikeRegent>().Id,
            ModelDb.Card<StrikeNecrobinder>().Id,
            ModelDb.Card<StrikeDefect>().Id,
        };
#if !STS2_PUBLIC
        ids.Add(ModelDb.Card<StrikeFool>().Id);
#endif
        return ids;
    }
}

internal static class RoseConversion
{
    // SerializableCard does not persist raw keywords. Keep the conversion in the
    // native saved-properties channel used by the bottles and derive both keywords.
    internal static readonly SavedAttachedState<CardModel, bool> Converted = new("AllMattersRoseConverted");

    internal static bool IsConverted(CardModel card)
    {
        var original = card.DeckVersion ?? card;
        return !original.IsCanonical && Converted.GetValueOrDefault(original);
    }

    internal static void Mark(CardModel card)
    {
        var original = card.DeckVersion ?? card;
        Converted[original] = true;
        card.AddKeyword(CardKeyword.Exhaust);
    }

    internal static void Unmark(CardModel card) => Converted.Remove(card.DeckVersion ?? card);
}

[HarmonyPatch(typeof(CardModel), nameof(CardModel.GetKeywordsWithSources))]
internal static class RoseConversionKeywords
{
    private static void Postfix(CardModel __instance, KeywordSources sources, ref IReadOnlySet<CardKeyword> __result)
    {
        if (!sources.HasFlag(KeywordSources.Local) || !RoseConversion.IsConverted(__instance))
            return;
        var keywords = new HashSet<CardKeyword>(__result) { CardKeyword.Exhaust };
        keywords.Remove(CardKeyword.Eternal);
        __result = keywords;
    }
}
