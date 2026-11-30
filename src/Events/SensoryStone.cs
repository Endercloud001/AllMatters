// SPDX-License-Identifier: GPL-3.0-only
// Adapted from Slay the Spire Sensory Stone (act 3 event); v0.1.3 makes the
// three memories personal, act 1 choices with explicit reward boundaries.
using AllMatters.Cards;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Runs;
using STS2RitsuLib.Interop.AutoRegistration;
using STS2RitsuLib.Scaffolding.Content;

namespace AllMatters.Events;

[RegisterSharedEvent]
public sealed class SensoryStone : ModEventTemplate
{
    private static readonly string[] MemoryPages =
    [
        "MEMORY_IRONCLAD",
        "MEMORY_SILENT",
        "MEMORY_NECROBINDER",
        "MEMORY_DEFECT",
        "MEMORY_FOOL",
    ];

    private bool _choosing;

    public override bool IsShared => false;

    public override EventAssetProfile AssetProfile => new(InitialPortraitPath: "res://AllMatters/images/events/sensory_stone.png");

    public override bool IsAllowed(IRunState runState) => runState.CurrentActIndex == 0
        && runState.Players.All(player => player.Creature.CurrentHp > 10);

    // Regular colorless reward templates: unlocks and multiplayer constraints apply,
    // basic/event/token cards are not part of the reward pool.
    public static IReadOnlyList<CardModel> ColorlessRewards(Player owner) =>
        ModelDb.CardPool<ColorlessCardPool>()
            .GetUnlockedCards(owner.UnlockState, owner.RunState.CardMultiplayerConstraint)
            .Where(card => card.Rarity is CardRarity.Common or CardRarity.Uncommon or CardRarity.Rare)
            .DistinctBy(card => card.Id)
            .ToArray();

    // Every other native character's regular reward pool. ModelDb.AllCharacters is
    // the target version's explicit native boundary (five in public, six in beta),
    // so colorless, curse, event and mod-character pools never enter the list.
    public static IReadOnlyList<CardModel> CrossClassRewards(Player owner) =>
        ModelDb.AllCharacters
            .Where(character => character.Id != owner.Character.Id)
            .SelectMany(character => character.CardPool.GetUnlockedCards(owner.UnlockState, owner.RunState.CardMultiplayerConstraint))
            .Where(card => card.Rarity is CardRarity.Common or CardRarity.Uncommon or CardRarity.Rare)
            .DistinctBy(card => card.Id)
            .ToArray();

    // One of the five memory pages, excluding the page that belongs to this
    // character. Regent and mod characters have no own page and may see all five.
    public static IReadOnlyList<string> EligibleMemories(CharacterModel character) =>
        MemoryPages.Where(page => !IsOwnMemory(character, page)).ToArray();

    protected override IReadOnlyList<EventOption> GenerateInitialOptions()
    {
        var owner = Owner!;
        bool canRemember = ColorlessRewards(owner).Count > 0;
        bool canRecall = owner.Deck.Cards.Count(card => card.Type != CardType.Quest && card.IsTransformable) >= 2
            && CrossClassRewards(owner).Count > 0;
        return
        [
            new(this, canRemember ? Remember : null, InitialOptionKey(canRemember ? "MEMORY" : "MEMORY_LOCKED"), []),
            new(this, canRecall ? Recall : null, InitialOptionKey(canRecall ? "MEMORY_OTHER" : "MEMORY_OTHER_LOCKED"), []),
            new(this, AddMadnessAndWrithe, InitialOptionKey("MADNESS"),
                [HoverTipFactory.FromCard(ModelDb.Card<Madness>()), HoverTipFactory.FromCard(ModelDb.Card<Writhe>())]),
        ];
    }

    private async Task Remember()
    {
        var owner = Owner!;
        var pool = ColorlessRewards(owner);
        if (pool.Count == 0 || !StartChoice())
            return;
        var template = pool[owner.PlayerRng.Rewards.NextInt(pool.Count)];
        var card = owner.RunState.CreateCard(template, owner);
        var result = await CardPileCmd.Add(card, PileType.Deck);
        CardCmd.PreviewCardPileAdd(result, 2f);
        FinishWithMemory();
    }

    private async Task Recall()
    {
        var owner = Owner!;
        var pool = CrossClassRewards(owner);
        if (pool.Count == 0
            || owner.Deck.Cards.Count(card => card.Type != CardType.Quest && card.IsTransformable) < 2
            || !StartChoice())
            return;
        var preferences = new CardSelectorPrefs(L10NLookup($"{Id.Entry}.pages.MEMORY_OTHER.selectionScreenPrompt"), 2)
        {
            Cancelable = false,
        };
        var selected = (await CardSelectCmd.FromDeckForTransformation(owner, preferences)).ToArray();
        foreach (var original in selected)
        {
            // Independent uniform template draws: two selections may land on the
            // same template and produce two separate instances of that model.
            var template = pool[owner.PlayerRng.Rewards.NextInt(pool.Count)];
            var replacement = owner.RunState.CreateCard(template, owner);
            await CardCmd.Transform(original, replacement, CardPreviewStyle.EventLayout);
        }
        FinishWithMemory();
    }

    private async Task AddMadnessAndWrithe()
    {
        if (!StartChoice())
            return;
        var owner = Owner!;
        foreach (var template in new CardModel[] { ModelDb.Card<Madness>(), ModelDb.Card<Writhe>() })
        {
            var card = owner.RunState.CreateCard(template, owner);
            var result = await CardPileCmd.Add(card, PileType.Deck);
            CardCmd.PreviewCardPileAdd(result, 2f);
        }
        FinishWithMemory();
    }

    private void FinishWithMemory()
    {
        var memories = EligibleMemories(Owner!.Character);
        SetEventFinished(PageDescription(memories[Rng.NextInt(memories.Count)]));
    }

    private bool StartChoice()
    {
        if (IsFinished || _choosing)
            return false;
        _choosing = true;
        return true;
    }

    private static bool IsOwnMemory(CharacterModel character, string page) => page switch
    {
        "MEMORY_IRONCLAD" => character is Ironclad,
        "MEMORY_SILENT" => character is Silent,
        "MEMORY_NECROBINDER" => character is Necrobinder,
        "MEMORY_DEFECT" => character is Defect,
        "MEMORY_FOOL" => character.GetType().Name == "Fool",
        _ => false,
    };
}
