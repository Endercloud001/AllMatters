using AllMatters.Relics;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Factories;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

namespace AllMatters.Shops;

// Harmony target signatures verified in local API exports:
//   - .local/api/queries/public-v0.107.1/ (game v0.107.1, 0.1.0+59260271157f76a2896f0eab5bc6ea1245d8b314)
//   - .local/api/queries/public-beta-v0.115.0/ (game v0.115.0, 0.1.0+5b7e59a80e72ecce9b65546a7fcf7bd1baa35a07)
// PushRoom ordering verified at RunManager.EnterRoomInternal:
//   - public-v0.107.1/...RunManager.decompiled.cs:917 (State.PushRoom(room) before room.Enter)
//   - public-beta-v0.115.0/...RunManager.decompiled.cs:1322 (State.PushRoom(room) before room.Enter)
internal static class RoseSaltShopBootstrap
{
    internal static bool Prepare()
    {
        RoseSaltShopState.EnsureInitialized();
        RoseSaltShopProtocol.EnsureInitialized();
        return true;
    }
}

#if STS2_PUBLIC
// Verified: public-v0.107.1/...MerchantInventory.decompiled.cs:126 -> private void PopulateRelicEntries()
[HarmonyPatch(typeof(MerchantInventory), "PopulateRelicEntries")]
internal static class RoseSaltPublicPopulateRelicEntriesPatch
{
    private static bool Prepare() => RoseSaltShopBootstrap.Prepare();

    private static bool Prefix(MerchantInventory __instance)
    {
        var player = __instance.Player;
        var source = RoseSaltShopState.ClassifyShopSource(player.RunState);
        if (!RoseSaltShopState.IsNormalShopSource(source))
            return true;

        var rarities = new[]
        {
            RelicFactory.RollRarity(player),
            RelicFactory.RollRarity(player),
            RelicRarity.Shop
        };

        for (int i = 0; i < rarities.Length; i++)
        {
            if (i == 2 && RoseSaltShopState.ShouldOfferInNormalShop(player, consumeGuarantee: true, explicitSource: source))
            {
                __instance.AddRelicEntry(new MerchantRelicEntry(ModelDb.Relic<RoseSalt>().ToMutable(), player));
            }
            else
            {
                __instance.AddRelicEntry(new MerchantRelicEntry(rarities[i], player));
            }
        }
        return false;
    }
}
#else
// Verified: public-beta-v0.115.0/...MerchantInventory.decompiled.cs:192 -> private static List<MerchantRelicEntry> GetDefaultRelicEntries(Player player)
[HarmonyPatch(typeof(MerchantInventory), "GetDefaultRelicEntries")]
internal static class RoseSaltBetaGetDefaultRelicEntriesPatch
{
    private static bool Prepare() => RoseSaltShopBootstrap.Prepare();

    private static bool Prefix(Player player, ref List<MerchantRelicEntry> __result)
    {
        var source = RoseSaltShopState.ClassifyShopSource(player.RunState);
        if (!RoseSaltShopState.IsNormalShopSource(source))
            return true;

        var rarities = new[]
        {
            RelicFactory.RollRarity(player.PlayerRng.Shops),
            RelicFactory.RollRarity(player.PlayerRng.Shops),
            RelicRarity.Shop
        };

        var entries = new List<MerchantRelicEntry>(rarities.Length);
        for (int i = 0; i < rarities.Length; i++)
        {
            if (i == 2 && RoseSaltShopState.ShouldOfferInNormalShop(player, consumeGuarantee: true, explicitSource: source))
            {
                entries.Add(new MerchantRelicEntry(ModelDb.Relic<RoseSalt>().ToMutable(), player));
            }
            else
            {
                entries.Add(new MerchantRelicEntry(rarities[i], player));
            }
        }
        __result = entries;
        return false;
    }
}
#endif

// Verified:
//   - public-v0.107.1/...MerchantRelicEntry.decompiled.cs:39 -> public override void CalcCost()
//   - public-beta-v0.115.0/...MerchantRelicEntry.decompiled.cs:41 -> public override void CalcCost()
[HarmonyPatch(typeof(MerchantRelicEntry), nameof(MerchantRelicEntry.CalcCost))]
internal static class RoseSaltMerchantCostRollPatch
{
    private static bool Prepare() => RoseSaltShopBootstrap.Prepare();

    private static bool Prefix(MerchantRelicEntry __instance)
    {
        if (__instance.Model is not RoseSalt)
            return true;

        RoseSaltShopState.SetBaseCost(__instance, RoseSaltShopState.RollBasePrice(RoseSaltShopState.GetOwner(__instance)));
        return false;
    }
}

// Verified:
//   - public-v0.107.1/...MerchantEntry.decompiled.cs:15 -> public int Cost { get; }
//   - public-beta-v0.115.0/...MerchantEntry.decompiled.cs:21 -> public virtual int Cost { get; }
[HarmonyPatch(typeof(MerchantEntry), nameof(MerchantEntry.Cost), MethodType.Getter)]
internal static class RoseSaltMerchantCostFloorPatch
{
    private static bool Prepare() => RoseSaltShopBootstrap.Prepare();

    private static void Postfix(MerchantEntry __instance, ref int __result)
    {
        if (__instance is MerchantRelicEntry { Model: RoseSalt })
            __result = RoseSaltShopState.ClampFinalPrice(__result);
    }
}

#if STS2_PUBLIC
// Verified: public-v0.107.1/...MerchantEntry.decompiled.cs:65 -> public async Task<bool> OnTryPurchaseWrapper(MerchantInventory? inventory, bool ignoreCost = false)
[HarmonyPatch(typeof(MerchantEntry), nameof(MerchantEntry.OnTryPurchaseWrapper))]
internal static class RoseSaltPublicPurchaseGuardPatch
{
    private static bool Prepare() => RoseSaltShopBootstrap.Prepare();

    private static bool Prefix(MerchantEntry __instance, MerchantInventory? inventory, ref Task<bool> __result)
    {
        if (__instance is not MerchantRelicEntry { Model: RoseSalt } relicEntry)
            return true;

        if (RoseSaltShopState.HasPurchased(RoseSaltShopState.GetOwner(relicEntry)))
        {
            relicEntry.InvokePurchaseFailed(PurchaseStatus.FailureOutOfStock);
            __result = Task.FromResult(false);
            return false;
        }

        RoseSaltShopProtocol.CapturePendingPurchase(relicEntry, inventory);
        return true;
    }
}

// Verified: public-v0.107.1/...MerchantRelicEntry.decompiled.cs:52 -> protected override async Task<(bool, int)> OnTryPurchase(MerchantInventory? inventory, bool ignoreCost)
[HarmonyPatch(typeof(MerchantRelicEntry), "OnTryPurchase")]
internal static class RoseSaltPublicRelicPurchaseGuardPatch
{
    private static bool Prepare() => RoseSaltShopBootstrap.Prepare();

    private static bool Prefix(MerchantRelicEntry __instance, ref Task<(bool, int)> __result)
    {
        if (__instance.Model is RoseSalt && RoseSaltShopState.HasPurchased(RoseSaltShopState.GetOwner(__instance)))
        {
            __result = Task.FromResult((false, 0));
            return false;
        }
        return true;
    }
}
#else
// Verified: public-beta-v0.115.0/...MerchantEntry.decompiled.cs:89 -> public async Task<bool> OnTryPurchaseUnsynchronized(MerchantInventory? inventory, bool ignoreCost = false)
[HarmonyPatch(typeof(MerchantEntry), nameof(MerchantEntry.OnTryPurchaseUnsynchronized))]
internal static class RoseSaltBetaPurchaseGuardPatch
{
    private static bool Prepare() => RoseSaltShopBootstrap.Prepare();

    private static bool Prefix(MerchantEntry __instance, MerchantInventory? inventory, ref Task<bool> __result)
    {
        if (__instance is not MerchantRelicEntry { Model: RoseSalt } relicEntry)
            return true;

        if (RoseSaltShopState.HasPurchased(RoseSaltShopState.GetOwner(relicEntry)))
        {
            relicEntry.InvokePurchaseFailed(PurchaseStatus.FailureOutOfStock);
            __result = Task.FromResult(false);
            return false;
        }

        RoseSaltShopProtocol.CapturePendingPurchase(relicEntry, inventory);
        return true;
    }
}

// Verified: public-beta-v0.115.0/...MerchantRelicEntry.decompiled.cs:54 -> protected override async Task<(bool, int)> OnTryPurchaseInternal(MerchantInventory? inventory, bool ignoreCost)
[HarmonyPatch(typeof(MerchantRelicEntry), "OnTryPurchaseInternal")]
internal static class RoseSaltBetaRelicPurchaseGuardPatch
{
    private static bool Prepare() => RoseSaltShopBootstrap.Prepare();

    private static bool Prefix(MerchantRelicEntry __instance, ref Task<(bool, int)> __result)
    {
        if (__instance.Model is RoseSalt && RoseSaltShopState.HasPurchased(__instance.Player))
        {
            __result = Task.FromResult((false, 0));
            return false;
        }
        return true;
    }
}

// Verified: public-beta-v0.115.0/...MerchantSynchronizer.decompiled.cs:120 -> public async Task<bool> PurchaseLocalEntry(MerchantEntry entry)
[HarmonyPatch(typeof(MegaCrit.Sts2.Core.Multiplayer.Game.MerchantSynchronizer), nameof(MegaCrit.Sts2.Core.Multiplayer.Game.MerchantSynchronizer.PurchaseLocalEntry))]
internal static class RoseSaltBetaPurchaseLocalEntryPatch
{
    private static bool Prepare() => RoseSaltShopBootstrap.Prepare();

    private static bool Prefix(
        MegaCrit.Sts2.Core.Multiplayer.Game.MerchantSynchronizer __instance,
        MerchantEntry entry,
        ref Task<bool> __result)
    {
        if (entry is not MerchantRelicEntry { Model: RoseSalt } relicEntry)
            return true;

        __result = ExecuteValidated(__instance, relicEntry);
        return false;
    }

    private static async Task<bool> ExecuteValidated(
        MegaCrit.Sts2.Core.Multiplayer.Game.MerchantSynchronizer synchronizer,
        MerchantRelicEntry entry)
    {
        if (!entry.Id.HasValue)
            throw new InvalidOperationException("Attempted to purchase Rose Salt entry with null ID.");

        bool isLeaving = (bool)AccessTools.Field(synchronizer.GetType(), "_isLocalPlayerLeaving").GetValue(synchronizer)!;
        if (isLeaving)
            return false;

        if (!entry.IsStocked || RoseSaltShopState.HasPurchased(entry.Player))
        {
            entry.InvokePurchaseFailed(PurchaseStatus.FailureOutOfStock);
            return false;
        }

        if (!entry.EnoughGold)
        {
            entry.InvokePurchaseFailed(PurchaseStatus.FailureGold);
            return false;
        }

        var inventory = synchronizer.GetInventoryFor(entry.Player);
        if (!inventory.TryBeginPurchase())
            return false;

        IDisposable? voteHold = null;
        try
        {
            var mapSync = (MegaCrit.Sts2.Core.Multiplayer.Game.MapSelectionSynchronizer)
                AccessTools.Field(synchronizer.GetType(), "_mapSelectionSynchronizer").GetValue(synchronizer)!;
            voteHold = await mapSync.HoldLocalVote();
            if (voteHold == null)
                return false;

            var receipt = RoseSaltShopProtocol.CaptureReceipt(entry.Player, inventory, entry);
            var localAttempt = await RoseSaltShopProtocol.TryExecuteBetaPurchase(entry.Player.RunState, entry.Player, inventory, receipt);
            if (!localAttempt.Accepted)
                return false;

            if (RoseSaltShopProtocol.BetaRequestOverride != null || !RunManager.Instance.IsSingleplayerOrFakeMultiplayer)
            {
                if (!RoseSaltShopProtocol.RequestBetaPurchase(receipt))
                    throw new InvalidOperationException("Could not synchronize the Rose Salt purchase.");
            }
            return true;
        }
        finally
        {
            voteHold?.Dispose();
            inventory.EndPurchase();
        }
    }
}
#endif

// Verified:
//   - public-v0.107.1/...MerchantEntry.decompiled.cs:38 -> public void InvokePurchaseCompleted(MerchantEntry entry)
//   - public-beta-v0.115.0/...MerchantEntry.decompiled.cs:55 -> public void InvokePurchaseCompleted(MerchantEntry entry)
[HarmonyPatch(typeof(MerchantEntry), nameof(MerchantEntry.InvokePurchaseCompleted))]
internal static class RoseSaltPurchaseCompletedPatch
{
    private static bool Prepare() => RoseSaltShopBootstrap.Prepare();

    private static void Postfix(MerchantEntry __instance) => RoseSaltShopProtocol.CompletePendingPurchase(__instance);
}
