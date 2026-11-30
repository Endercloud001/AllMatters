// SPDX-License-Identifier: GPL-3.0-only
// Adapted from Slay the Spire Madness (event skill); only the target's energy
// cost is changed for this combat, matching the v0.1.3 Q12/Q15/Q16 decisions.
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using STS2RitsuLib.Interop.AutoRegistration;
using STS2RitsuLib.Scaffolding.Content;

namespace AllMatters.Cards;

[RegisterCard(typeof(EventCardPool), FullPublicEntry = "ALL_MATTERS_MADNESS")]
public sealed class Madness : ModCardTemplate
{
    public Madness() : base(1, CardType.Skill, CardRarity.Event, TargetType.Self) { }

    public override CardPoolModel VisualCardPool => ModelDb.CardPool<ColorlessCardPool>();

    public override CardAssetProfile AssetProfile => new(PortraitPath: "res://AllMatters/images/card_portraits/madness.png");

    public override IEnumerable<CardKeyword> CanonicalKeywords => [CardKeyword.Exhaust];

    protected override Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        var owner = Owner;
        var hand = owner.PlayerCombatState!.Hand.Cards
            .Where(card => !card.EnergyCost.CostsX && !card.HasStarCostX)
            .Where(CanChoose)
            .ToArray();

        // Positive current energy cost wins even when the player cannot pay it.
        // Resource shortages are deliberately ignored; real play restrictions are not.
        var candidates = hand
            .Where(card => card.EnergyCost.GetWithModifiers(CostModifiers.All) > 0)
            .ToArray();

        if (candidates.Length == 0)
        {
            // Fallback: a card whose positive base cost was temporarily reduced to
            // zero (for example, Mummified Hand). Natural zero-cost cards and cards
            // already made free for this combat are excluded. Cloning the cost lets
            // us remove turn/until-played modifiers without touching the real card.
            candidates = hand.Where(IsTemporaryZero).ToArray();
        }

        if (candidates.Length > 0)
        {
            var chosen = candidates[owner.RunState.Rng.CombatCardGeneration.NextInt(candidates.Length)];
            // Energy only: star cost and the next combat's original cost stay intact.
            chosen.EnergyCost.SetThisCombat(0);
        }

        return Task.CompletedTask;
    }

    private static bool CanChoose(CardModel card)
    {
        card.CanPlay(out var reason, out _);
        return (reason & ~(UnplayableReason.EnergyCostTooHigh | UnplayableReason.StarCostTooHigh)) == UnplayableReason.None;
    }

    private static bool IsTemporaryZero(CardModel card)
    {
        var energy = card.EnergyCost;
        if (energy.Canonical <= 0 || !energy.HasLocalModifiers || energy.GetWithModifiers(CostModifiers.All) != 0)
            return false;
        // Remove only the short-lived zeroes on a clone. If a persistent this-combat
        // zero remains, the card is already free and must not consume the fallback.
        var probe = energy.Clone(card);
        probe.EndOfTurnCleanup();
        probe.AfterCardPlayedCleanup();
        return probe.GetWithModifiers(CostModifiers.Local) > 0;
    }

    protected override void OnUpgrade() => EnergyCost.UpgradeBy(-1);
}
