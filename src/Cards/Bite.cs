// SPDX-License-Identifier: GPL-3.0-only
// Adapted from Slay the Spire 1 Bite; event attack with the specified 7/2 and 9/3 values.
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.ValueProps;
using STS2RitsuLib.Interop.AutoRegistration;
using STS2RitsuLib.Scaffolding.Content;

namespace AllMatters.Cards;

/// <summary>
/// The event attack granted by Vampires(?). It stays colorless/event despite the
/// source game's colorless pool because it must never enter ordinary card rewards.
/// </summary>
[RegisterCard(typeof(EventCardPool), FullPublicEntry = "ALL_MATTERS_BITE")]
public sealed class Bite : ModCardTemplate
{
    public Bite() : base(1, CardType.Attack, CardRarity.Event, TargetType.AnyEnemy)
    {
    }

    public override CardAssetProfile AssetProfile => new(PortraitPath: "res://AllMatters/images/card_portraits/bite.png");

    protected override IEnumerable<DynamicVar> CanonicalVars =>
    [
        new DamageVar(7, ValueProp.Move),
        new HealVar(2),
    ];

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await ReturningCardAttack.Single(this, cardPlay, choiceContext);
        await CreatureCmd.Heal(Owner.Creature, DynamicVars.Heal.BaseValue);
    }

    protected override void OnUpgrade()
    {
        DynamicVars.Damage.UpgradeValueBy(2);
        DynamicVars.Heal.UpgradeValueBy(1);
    }
}
