using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.RelicPools;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.addons.mega_text;
using STS2RitsuLib.Interop.AutoRegistration;
using STS2RitsuLib.Scaffolding.Content;
using STS2RitsuLib.Utils;

namespace AllMatters.Relics;

[RegisterRelic(typeof(EventRelicPool), FullPublicEntry = "ALL_MATTERS_MINI_LEFT_HAND")]
public sealed class MiniLeftHand : ModRelicTemplate
{
    private static readonly SavedAttachedState<RelicModel, int> SummonAmount = new("AllMattersMiniLeftHandSummon");

    public int SummonBase
    {
        get => SummonAmount.GetValueOrDefault(this);
        internal set => SummonAmount[this] = value;
    }

    public override RelicRarity Rarity => RelicRarity.Event;
    public override bool SpawnsPets => SummonBase > 0;
    public override RelicAssetProfile AssetProfile => new(
        IconPath: "res://AllMatters/images/relics/mini_left_hand.png",
        IconOutlinePath: "res://AllMatters/images/relics/outlines/mini_left_hand.png",
        BigIconPath: "res://AllMatters/images/relics/big/mini_left_hand.png");
    protected override IEnumerable<IHoverTip> AdditionalHoverTips => SummonBase > 0
        ? [HoverTipFactory.Static(StaticHoverTip.SummonDynamic, new SummonVar(SummonBase))]
        : [];

    public override async Task BeforeCombatStart()
    {
        if (SummonBase > 0 && Owner.Creature.IsAlive)
            await OstyCmd.Summon(new ThrowingPlayerChoiceContext(), Owner, SummonBase, this);
    }
}

[RegisterRelic(typeof(EventRelicPool), FullPublicEntry = "ALL_MATTERS_KNOWING_SKULL")]
public sealed class KnowingSkullRelic : ModRelicTemplate
{
    public override RelicRarity Rarity => RelicRarity.Event;
    public override RelicAssetProfile AssetProfile => new(
        IconPath: "res://AllMatters/images/relics/knowing_skull.png",
        IconOutlinePath: "res://AllMatters/images/relics/outlines/knowing_skull.png",
        BigIconPath: "res://AllMatters/images/relics/big/knowing_skull.png");
}

[HarmonyPatch(typeof(RelicModel), nameof(RelicModel.DynamicDescription), MethodType.Getter)]
internal static class MiniLeftHandDescription
{
    private static void Postfix(RelicModel __instance, ref LocString __result)
    {
        if (__instance is MiniLeftHand { SummonBase: > 0 } hand)
        {
            __result = new LocString("relics", hand.Id.Entry + ".holderDescription");
            __result.Add("Summon", hand.SummonBase);
        }
    }
}

[HarmonyPatch(typeof(NCardPileScreen), "OnPileContentsChanged", new Type[] { })]
internal static class KnowingSkullDrawPile
{
    private static bool Prefix(NCardPileScreen __instance, NCardGrid ____grid, MegaRichTextLabel ____bottomLabel)
    {
        var pile = __instance.Pile;
        var local = LocalContext.GetMe(RunManager.Instance.DebugOnlyGetState()?.Players);
        if (pile.Type != PileType.Draw || local?.PlayerCombatState?.DrawPile != pile ||
            !local.Relics.OfType<KnowingSkullRelic>().Any())
            return true;

        ____bottomLabel.Text = "[center]" + new LocString("relics", "ALL_MATTERS_KNOWING_SKULL.drawPileInfo").GetFormattedText();
        ____grid.SetCards(pile.Cards, pile.Type, [SortingOrders.Ascending]);
        return false;
    }
}
