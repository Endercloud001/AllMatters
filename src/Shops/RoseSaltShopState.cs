using AllMatters.Relics;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using STS2RitsuLib.RunData;

namespace AllMatters.Shops;

public enum RoseSaltShopSource
{
    NormalShop,
    UnknownRoomShop,
    FakeMerchant,
    BlitzMerchant,
    TemporaryTrade,
    OldShopRestore,
    OtherNonNormal
}

public sealed class RoseSaltPlayerShopRecord
{
    public bool FirstNormalShopConsumed { get; set; }
    public bool Purchased { get; set; }
    public string? PurchasedLocation { get; set; }
    public int? PurchasedPrice { get; set; }
    public HashSet<string> AppliedTradeKeys { get; set; } = [];
}

public static class RoseSaltShopState
{
    // Matches the prototype rule (65 / 325 = 20%) for independent re-offers
    // after the player leaves their first normal shop without buying Rose Salt.
    public const int ReofferNumerator = 65;
    public const int ReofferDenominator = RoseSalt.MaxShopPrice;

    private static readonly System.Reflection.FieldInfo CostField =
        AccessTools.Field(typeof(MerchantEntry), "_cost");

    private static readonly System.Reflection.FieldInfo PlayerField =
        AccessTools.Field(typeof(MerchantEntry), "_player");

    private static PlayerRunSavedData<RoseSaltPlayerShopRecord>? slot;

    private static PlayerRunSavedData<RoseSaltPlayerShopRecord> Slot =>
        slot ??= RunSavedDataStore.For(ModEntry.ModId)
            .RegisterPerPlayer<RoseSaltPlayerShopRecord>("roseSaltShop");

    public static void EnsureInitialized() => _ = Slot;

    public static RoseSaltPlayerShopRecord Get(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        return Slot.Get(player);
    }

    public static bool IsFirstNormalShopConsumed(Player player) => Get(player).FirstNormalShopConsumed;

    public static bool HasPurchased(Player player) => Get(player).Purchased;

    public static bool HasAppliedTrade(Player player, string tradeKey) =>
        !string.IsNullOrEmpty(tradeKey) && Get(player).AppliedTradeKeys.Contains(tradeKey);

    public static RoseSaltShopSource ClassifyShopSource(
        IRunState? runState,
        bool isBlitzFactory = false,
        bool isFakeMerchantFactory = false,
        bool isTemporaryTrade = false,
        bool isOldShopRestore = false)
    {
        if (isOldShopRestore)
            return RoseSaltShopSource.OldShopRestore;
        if (isBlitzFactory)
            return RoseSaltShopSource.BlitzMerchant;
        if (isFakeMerchantFactory)
            return RoseSaltShopSource.FakeMerchant;
        if (isTemporaryTrade)
            return RoseSaltShopSource.TemporaryTrade;
        if (runState == null)
            return RoseSaltShopSource.OtherNonNormal;
#if !STS2_PUBLIC
        if (runState.GameMode == GameMode.Blitz)
            return RoseSaltShopSource.BlitzMerchant;
#endif
        if (runState.CurrentRoom is EventRoom eventRoom)
        {
            if (eventRoom.CanonicalEvent is FakeMerchant)
                return RoseSaltShopSource.FakeMerchant;
            if (eventRoom.CanonicalEvent is RelicTrader)
                return RoseSaltShopSource.TemporaryTrade;
            return RoseSaltShopSource.OtherNonNormal;
        }
        if (runState.CurrentRoom is not MerchantRoom)
            return RoseSaltShopSource.OtherNonNormal;

        return runState.CurrentMapPointHistoryEntry?.MapPointType == MapPointType.Unknown
            ? RoseSaltShopSource.UnknownRoomShop
            : RoseSaltShopSource.NormalShop;
    }

    public static bool IsNormalShopSource(RoseSaltShopSource source) =>
        source is RoseSaltShopSource.NormalShop or RoseSaltShopSource.UnknownRoomShop;

    public static bool IsNormalShopEligible(IRunState? runState) =>
        IsNormalShopSource(ClassifyShopSource(runState));

    public static bool ShouldOfferInNormalShop(
        Player player,
        bool consumeGuarantee = true,
        RoseSaltShopSource? explicitSource = null)
    {
        ArgumentNullException.ThrowIfNull(player);
        var source = explicitSource ?? ClassifyShopSource(player.RunState);
        if (!IsNormalShopSource(source))
            return false;

        var record = Get(player);
        bool wasFirst = !record.FirstNormalShopConsumed;
        if (consumeGuarantee && wasFirst)
        {
            Slot.Modify(player, state => state.FirstNormalShopConsumed = true);
        }

        // Purchase eligibility depends strictly on the persisted purchase record,
        // never on whether the player currently holds the relic.
        if (record.Purchased)
            return false;

        if (wasFirst)
            return true;

        return player.PlayerRng.Shops.NextInt(ReofferDenominator) < ReofferNumerator;
    }

    public static int RollBasePrice(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        return player.PlayerRng.Shops.NextInt(RoseSalt.MinShopPrice, RoseSalt.MaxShopPrice + 1);
    }

    public static int ClampFinalPrice(int computedPrice) => Math.Max(RoseSalt.MinShopPrice, computedPrice);

    public static int GetBaseCost(MerchantEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return (int)CostField.GetValue(entry)!;
    }

    public static void SetBaseCost(MerchantEntry entry, int cost)
    {
        ArgumentNullException.ThrowIfNull(entry);
        CostField.SetValue(entry, cost);
    }

    public static Player GetOwner(MerchantEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return (Player)PlayerField.GetValue(entry)!;
    }

    public static bool TryRecordPurchase(Player player, string tradeKey, string location, int finalPrice)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentException.ThrowIfNullOrWhiteSpace(tradeKey);

        var current = Get(player);
        if (current.AppliedTradeKeys.Contains(tradeKey))
            return false;

        Slot.Modify(player, state =>
        {
            state.AppliedTradeKeys.Add(tradeKey);
            state.Purchased = true;
            state.PurchasedLocation = location;
            state.PurchasedPrice = finalPrice;
        });
        return true;
    }

    public static void RecordTradeReceipt(Player player, string tradeKey)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentException.ThrowIfNullOrWhiteSpace(tradeKey);

        Slot.Modify(player, state => state.AppliedTradeKeys.Add(tradeKey));
    }

    public static void EnsurePurchasedHistory(Player player, MegaCrit.Sts2.Core.Models.ModelId relicId)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(relicId);

        var entry = player.RunState.CurrentMapPointHistoryEntry?.GetEntry(player.NetId);
        if (entry != null && !entry.BoughtRelics.Contains(relicId))
            entry.BoughtRelics.Add(relicId);
    }

    public static string BuildTradeKey(Player player, int entrySlot, uint? entryId, string modelId)
    {
        ArgumentNullException.ThrowIfNull(player);
        var run = player.RunState;
        return $"{run.CurrentActIndex}:{run.TotalFloor}:{player.NetId}:{entrySlot}:{entryId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}:{modelId}";
    }

    public static string BuildLocationKey(IRunState runState) => $"{runState.CurrentActIndex}:{runState.TotalFloor}";
}
