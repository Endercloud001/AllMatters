using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Models.RelicPools;
using MegaCrit.Sts2.Core.Runs;
using STS2RitsuLib.Interop.AutoRegistration;
using STS2RitsuLib.Scaffolding.Content;

namespace AllMatters.Relics;

[RegisterRelic(typeof(EventRelicPool), FullPublicEntry = "ALL_MATTERS_ROSE_SALT")]
public sealed class RoseSalt : ModRelicTemplate
{
    public const int MinShopPrice = 1;
    public const int MaxShopPrice = 325;

    public override RelicRarity Rarity => RelicRarity.Shop;
    public override RelicAssetProfile AssetProfile => new(
        IconPath: "res://AllMatters/images/relics/rose_salt.tres",
        IconOutlinePath: "res://AllMatters/images/relics/outlines/rose_salt.png",
        BigIconPath: "res://AllMatters/images/relics/big/rose_salt.png");
    public override int MerchantCost => 163;
#if STS2_PUBLIC
    public override bool IsAllowed(IRunState runState) => false;
#else
    protected override bool IsAllowedInternal(IRunState runState) => false;
#endif
    public override bool IsAllowedInShops => false;
}
