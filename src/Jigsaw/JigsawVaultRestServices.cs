using MegaCrit.Sts2.Core.Entities.RestSite;

namespace AllMatters.Jigsaw;

internal static class JigsawVaultRestServices
{
    // Vault's own fire hook generates these options and owns their eligibility and effects.
    internal static bool Allows(RestSiteOption option) => JigsawCompatibility.MapModsEnabled && option.GetType().FullName is
        "TreasureVault.Events.LedgerSettlementRestSiteOption" or
        "TreasureVault.Events.LedgerCompensationRestSiteOption" or
        "TreasureVault.Events.PawnRedeemRestSiteOption";
}
