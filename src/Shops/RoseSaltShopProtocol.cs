using System.Runtime.CompilerServices;
using System.Text.Json;
using AllMatters.Relics;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using STS2RitsuLib.Networking.ManagedActions;

namespace AllMatters.Shops;

public enum RoseSaltPurchaseRejection
{
    None,
    WrongPlayerSlot,
    DuplicateDelivery,
    MissingEntry,
    OutOfStock,
    WrongItem,
    WrongBasePrice,
    WrongFinalPrice,
    AlreadyPurchased,
    InsufficientGold,
    WrongRoom
}

public sealed record RoseSaltPurchaseReceipt(
    string TradeKey,
    ulong SenderNetId,
    int PlayerSlot,
    int ActIndex,
    int TotalFloor,
    uint EntryId,
    int EntrySlot,
    string ModelId,
    int BasePrice,
    int FinalPrice,
    bool Refilled = false,
    string? RefillModelId = null,
    int? RefillBasePrice = null);

public sealed record RoseSaltPurchaseAttempt(
    bool Accepted,
    RoseSaltPurchaseRejection Rejection,
    string? Reason = null);

public static class RoseSaltShopProtocol
{
    private static readonly System.Reflection.PropertyInfo RelicModelSetter =
        AccessTools.Property(typeof(MerchantRelicEntry), nameof(MerchantRelicEntry.Model));

    private static readonly ConditionalWeakTable<MerchantEntry, PendingLocalPurchase> pendingPurchases = new();

    private static RitsuLibManagedNetActionDescriptor<RoseSaltPurchaseReceipt>? publicSyncDescriptor;
    private static RitsuLibManagedNetActionDescriptor<RoseSaltPurchaseReceipt>? betaPurchaseDescriptor;
    private static bool registered;

    public static Func<RoseSaltPurchaseReceipt, bool>? PublicRequestOverride { get; set; }
    public static Func<RoseSaltPurchaseReceipt, bool>? BetaRequestOverride { get; set; }

    private sealed record PendingLocalPurchase(
        string TradeKey,
        int EntrySlot,
        uint EntryId,
        string ModelId,
        int BasePrice,
        int FinalPrice);

    public static void EnsureInitialized()
    {
        if (registered)
            return;
        registered = true;

        publicSyncDescriptor = new RitsuLibManagedNetActionDescriptor<RoseSaltPurchaseReceipt>(
            ModEntry.ModId,
            "rose-salt-shop-public-history",
            receipt => JsonSerializer.SerializeToUtf8Bytes(receipt),
            bytes => JsonSerializer.Deserialize<RoseSaltPurchaseReceipt>(bytes)
                ?? throw new InvalidDataException("Missing Rose Salt public shop receipt."),
            context =>
            {
                _ = ApplyPublicRemotePurchase(context.Player, context.Message);
                return Task.CompletedTask;
            },
            GameActionType.NonCombat);

        betaPurchaseDescriptor = new RitsuLibManagedNetActionDescriptor<RoseSaltPurchaseReceipt>(
            ModEntry.ModId,
            "rose-salt-shop-beta-purchase",
            receipt => JsonSerializer.SerializeToUtf8Bytes(receipt),
            bytes => JsonSerializer.Deserialize<RoseSaltPurchaseReceipt>(bytes)
                ?? throw new InvalidDataException("Missing Rose Salt beta purchase receipt."),
            async context =>
            {
                await ApplyBetaRemotePurchase(context.Player, context.Message);
            },
            GameActionType.NonCombat);

        RitsuLibManagedNetActions.Register(publicSyncDescriptor);
        RitsuLibManagedNetActions.Register(betaPurchaseDescriptor);
    }

    public static List<MerchantInventory> GetInventories(MerchantRoom room)
    {
        ArgumentNullException.ThrowIfNull(room);
#if STS2_PUBLIC
        return room.Inventories;
#else
        var synchronizer = RunManager.Instance.MerchantSynchronizer;
        var run = RunManager.Instance.DebugOnlyGetState()
            ?? throw new InvalidOperationException("The native shop run is missing.");
        return run.Players.Select(synchronizer.GetInventoryFor).ToList();
#endif
    }

    public static MerchantInventory? FindInventory(IRunState runState, Player player)
    {
        if (runState.CurrentRoom is not MerchantRoom room)
            return null;
#if STS2_PUBLIC
        return room.Inventories.FirstOrDefault(inventory => ReferenceEquals(inventory.Player, player) || inventory.Player.NetId == player.NetId);
#else
        _ = room;
        return RunManager.Instance.MerchantSynchronizer.GetInventoryFor(player);
#endif
    }

    public static int FindRelicSlot(MerchantInventory inventory, MerchantEntry entry)
    {
        for (int i = 0; i < inventory.RelicEntries.Count; i++)
        {
            if (ReferenceEquals(inventory.RelicEntries[i], entry))
                return i;
        }
        return -1;
    }

    public static RoseSaltPurchaseReceipt CaptureReceipt(
        Player player,
        MerchantInventory inventory,
        MerchantRelicEntry entry,
        string? tradeKey = null)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(entry);

        int slot = FindRelicSlot(inventory, entry);
        string modelId = entry.Model?.Id.ToString() ?? string.Empty;
        uint entryId =
#if STS2_PUBLIC
            slot >= 0 ? (uint)slot : 0u;
#else
            entry.Id ?? (slot >= 0 ? (uint)slot : 0u);
#endif
        int basePrice = RoseSaltShopState.GetBaseCost(entry);
        int finalPrice = entry.Cost;
        string key = tradeKey ?? RoseSaltShopState.BuildTradeKey(player, slot, entryId, modelId);
        return new RoseSaltPurchaseReceipt(
            key,
            player.NetId,
            player.RunState.GetPlayerSlotIndex(player),
            player.RunState.CurrentActIndex,
            player.RunState.TotalFloor,
            entryId,
            slot,
            modelId,
            basePrice,
            finalPrice);
    }

    internal static void CapturePendingPurchase(MerchantEntry entry, MerchantInventory? inventory)
    {
        if (entry is not MerchantRelicEntry { Model: RoseSalt } relicEntry)
            return;
        var player = RoseSaltShopState.GetOwner(relicEntry);
        var resolvedInventory = inventory ?? FindInventory(player.RunState, player);
        int slot = resolvedInventory != null ? FindRelicSlot(resolvedInventory, relicEntry) : -1;
        string modelId = relicEntry.Model!.Id.ToString();
        uint entryId =
#if STS2_PUBLIC
            slot >= 0 ? (uint)slot : 0u;
#else
            relicEntry.Id ?? (slot >= 0 ? (uint)slot : 0u);
#endif
        string tradeKey = RoseSaltShopState.BuildTradeKey(player, slot, entryId, modelId);
        pendingPurchases.Remove(entry);
        pendingPurchases.Add(entry, new PendingLocalPurchase(
            tradeKey,
            slot,
            entryId,
            modelId,
            RoseSaltShopState.GetBaseCost(relicEntry),
            relicEntry.Cost));
    }

    internal static void CompletePendingPurchase(MerchantEntry entry)
    {
        if (!pendingPurchases.TryGetValue(entry, out var pending))
            return;
        pendingPurchases.Remove(entry);

        if (entry is not MerchantRelicEntry relicEntry)
            return;

        var player = RoseSaltShopState.GetOwner(relicEntry);
        var location = RoseSaltShopState.BuildLocationKey(player.RunState);
        RoseSaltShopState.TryRecordPurchase(player, pending.TradeKey, location, pending.FinalPrice);

        var roseSaltId = ModelDb.Relic<RoseSalt>().Id;
        RoseSaltShopState.EnsurePurchasedHistory(player, roseSaltId);

#if STS2_PUBLIC
        if (player.NetId != RunManager.Instance.NetService.NetId)
            return;

        bool refilled = relicEntry.IsStocked;
        string? refillModelId = refilled ? relicEntry.Model?.Id.ToString() : null;
        int? refillBasePrice = refilled ? RoseSaltShopState.GetBaseCost(relicEntry) : null;
        var receipt = new RoseSaltPurchaseReceipt(
            pending.TradeKey,
            player.NetId,
            player.RunState.GetPlayerSlotIndex(player),
            player.RunState.CurrentActIndex,
            player.RunState.TotalFloor,
            pending.EntryId,
            pending.EntrySlot,
            pending.ModelId,
            pending.BasePrice,
            pending.FinalPrice,
            refilled,
            refillModelId,
            refillBasePrice);
        if (PublicRequestOverride != null || !RunManager.Instance.IsSingleplayerOrFakeMultiplayer)
            RequestPublicSync(receipt);
#endif
    }

    public static bool RequestPublicSync(RoseSaltPurchaseReceipt receipt)
    {
        if (PublicRequestOverride != null)
            return PublicRequestOverride(receipt);
        EnsureInitialized();
        return RitsuLibManagedNetActions.Request(RunManager.Instance, publicSyncDescriptor!, receipt);
    }

    public static bool RequestBetaPurchase(RoseSaltPurchaseReceipt receipt)
    {
        if (BetaRequestOverride != null)
            return BetaRequestOverride(receipt);
        EnsureInitialized();
        return RitsuLibManagedNetActions.Request(RunManager.Instance, betaPurchaseDescriptor!, receipt);
    }

    public static RoseSaltPurchaseAttempt ValidatePublicRemoteReceipt(
        IRunState runState,
        Player sender,
        MerchantInventory? inventory,
        RoseSaltPurchaseReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(runState);
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(receipt);

        int senderSlot = runState.GetPlayerSlotIndex(sender);
        if (sender.NetId != receipt.SenderNetId || senderSlot != receipt.PlayerSlot)
            return new(false, RoseSaltPurchaseRejection.WrongPlayerSlot, "Sender does not match receipt player slot.");

        if (inventory == null)
            return new(false, RoseSaltPurchaseRejection.MissingEntry, "Shop inventory is missing for the receipt owner.");

        if (inventory.Player.NetId != sender.NetId || runState.GetPlayerSlotIndex(inventory.Player) != receipt.PlayerSlot)
            return new(false, RoseSaltPurchaseRejection.WrongPlayerSlot, "Inventory owner does not match receipt sender.");

        if (RoseSaltShopState.HasAppliedTrade(sender, receipt.TradeKey))
            return new(false, RoseSaltPurchaseRejection.DuplicateDelivery, "Trade receipt was already applied.");

        if (runState.CurrentRoom is not MerchantRoom)
            return new(false, RoseSaltPurchaseRejection.WrongRoom, "Receipt cannot be applied outside a merchant room.");

        if (runState.CurrentActIndex != receipt.ActIndex || runState.TotalFloor != receipt.TotalFloor)
            return new(false, RoseSaltPurchaseRejection.WrongRoom, "Receipt does not match current shop location.");

        var roseSaltId = ModelDb.Relic<RoseSalt>().Id;
        if (!TryParseRelicModelId(receipt.ModelId, out var parsedModelId) || parsedModelId != roseSaltId)
            return new(false, RoseSaltPurchaseRejection.WrongItem, "Public Rose Salt receipt must reference Rose Salt.");

        if (receipt.FinalPrice < RoseSalt.MinShopPrice)
            return new(false, RoseSaltPurchaseRejection.WrongFinalPrice, "Receipt final price is below the minimum price.");

        if (receipt.Refilled && !string.IsNullOrEmpty(receipt.RefillModelId) && !TryParseRelicModelId(receipt.RefillModelId, out _))
            return new(false, RoseSaltPurchaseRejection.WrongItem, "Receipt refill model ID is not a valid relic.");

        if (receipt.EntrySlot < 0 || receipt.EntrySlot >= inventory.RelicEntries.Count)
            return new(false, RoseSaltPurchaseRejection.MissingEntry, "Relic slot does not exist.");

#if STS2_PUBLIC
        if (receipt.EntryId != (uint)receipt.EntrySlot)
            return new(false, RoseSaltPurchaseRejection.MissingEntry, "Entry ID does not match relic slot.");
#endif

        var entry = inventory.RelicEntries[receipt.EntrySlot];
        if (!entry.IsStocked)
            return new(false, RoseSaltPurchaseRejection.OutOfStock, "Relic slot is already sold out.");

        if (entry.Model is not RoseSalt || entry.Model.Id != roseSaltId)
            return new(false, RoseSaltPurchaseRejection.WrongItem, "Relic slot does not contain Rose Salt.");

        if (RoseSaltShopState.GetBaseCost(entry) != receipt.BasePrice)
            return new(false, RoseSaltPurchaseRejection.WrongBasePrice, "Relic slot base price disagrees with receipt.");

        if (entry.Cost != receipt.FinalPrice)
            return new(false, RoseSaltPurchaseRejection.WrongFinalPrice, "Relic slot final price disagrees with receipt.");

        if (RoseSaltShopState.HasPurchased(sender))
            return new(false, RoseSaltPurchaseRejection.AlreadyPurchased, "Player already purchased Rose Salt this run.");

        return new(true, RoseSaltPurchaseRejection.None);
    }

    public static RoseSaltPurchaseAttempt ApplyPublicRemotePurchase(
        Player sender,
        RoseSaltPurchaseReceipt receipt,
        MerchantInventory? inventoryOverride = null)
    {
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(receipt);

        var runState = sender.RunState;
        var inventory = inventoryOverride ?? FindInventory(runState, sender);
        var validation = ValidatePublicRemoteReceipt(runState, sender, inventory, receipt);
        if (!validation.Accepted)
            return validation;

        // Public RewardSynchronizer already transfers gold and relic separately;
        // this path only backfills purchase history, purchase limit, and slot state
        // after confirming inventory presence, slot, Rose Salt identity, base/final price, and idempotency.
        var roseSaltId = ModelDb.Relic<RoseSalt>().Id;
        RoseSaltShopState.EnsurePurchasedHistory(sender, roseSaltId);
        RoseSaltShopState.TryRecordPurchase(sender, receipt.TradeKey, RoseSaltShopState.BuildLocationKey(runState), receipt.FinalPrice);

        var entry = inventory!.RelicEntries[receipt.EntrySlot];
        ApplySettledSlot(entry, receipt);

        return new(true, RoseSaltPurchaseRejection.None);
    }

    public static RoseSaltPurchaseAttempt ValidateBetaPurchase(
        IRunState runState,
        Player sender,
        MerchantInventory inventory,
        RoseSaltPurchaseReceipt receipt,
        out MerchantRelicEntry? targetEntry)
    {
        ArgumentNullException.ThrowIfNull(runState);
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(receipt);

        targetEntry = null;
        int senderSlot = runState.GetPlayerSlotIndex(sender);
        if (sender.NetId != receipt.SenderNetId || senderSlot != receipt.PlayerSlot || inventory.Player.NetId != sender.NetId)
            return new(false, RoseSaltPurchaseRejection.WrongPlayerSlot, "Sender does not match receipt player slot or inventory owner.");

        if (RoseSaltShopState.HasAppliedTrade(sender, receipt.TradeKey))
            return new(false, RoseSaltPurchaseRejection.DuplicateDelivery, "Trade receipt was already applied.");

        if (runState.CurrentActIndex != receipt.ActIndex || runState.TotalFloor != receipt.TotalFloor)
            return new(false, RoseSaltPurchaseRejection.WrongRoom, "Receipt does not match current shop location.");

        MerchantEntry? matched = null;
#if !STS2_PUBLIC
        matched = inventory.AllEntries.FirstOrDefault(candidate => candidate.Id == receipt.EntryId);
#endif
        if (matched == null && receipt.EntrySlot >= 0 && receipt.EntrySlot < inventory.RelicEntries.Count)
            matched = inventory.RelicEntries[receipt.EntrySlot];

        if (matched is not MerchantRelicEntry relicEntry)
            return new(false, RoseSaltPurchaseRejection.MissingEntry, "Target relic entry was not found.");

#if !STS2_PUBLIC
        if (relicEntry.Id.HasValue && relicEntry.Id.Value != receipt.EntryId)
            return new(false, RoseSaltPurchaseRejection.MissingEntry, "Target entry ID does not match receipt.");
#endif

        if (!relicEntry.IsStocked)
            return new(false, RoseSaltPurchaseRejection.OutOfStock, "Target relic slot is already sold out.");

        if (!TryParseRelicModelId(receipt.ModelId, out var parsedModelId) || relicEntry.Model!.Id != parsedModelId)
            return new(false, RoseSaltPurchaseRejection.WrongItem, "Entry ID points to a different relic model.");

        if (RoseSaltShopState.GetBaseCost(relicEntry) != receipt.BasePrice)
            return new(false, RoseSaltPurchaseRejection.WrongBasePrice, "Entry base price does not match receipt.");

        if (receipt.FinalPrice < RoseSalt.MinShopPrice)
            return new(false, RoseSaltPurchaseRejection.WrongFinalPrice, "Receipt final price is below the minimum price.");

        int actualFinalPrice = relicEntry.Cost;
        if (actualFinalPrice != receipt.FinalPrice)
            return new(false, RoseSaltPurchaseRejection.WrongFinalPrice, "Entry final price does not match receipt.");

        if (relicEntry.Model is RoseSalt && RoseSaltShopState.HasPurchased(sender))
            return new(false, RoseSaltPurchaseRejection.AlreadyPurchased, "Player already purchased Rose Salt this run.");

        if (sender.Gold < actualFinalPrice)
            return new(false, RoseSaltPurchaseRejection.InsufficientGold, "Player does not have enough gold.");

        targetEntry = relicEntry;
        return new(true, RoseSaltPurchaseRejection.None);
    }

    public static async Task<RoseSaltPurchaseAttempt> TryExecuteBetaPurchase(
        IRunState runState,
        Player sender,
        MerchantInventory inventory,
        RoseSaltPurchaseReceipt receipt)
    {
        var validation = ValidateBetaPurchase(runState, sender, inventory, receipt, out var targetEntry);
        if (!validation.Accepted || targetEntry == null)
            return validation;

        bool purchased;
#if STS2_PUBLIC
        purchased = await targetEntry.OnTryPurchaseWrapper(inventory);
#else
        purchased = await targetEntry.OnTryPurchaseUnsynchronized(inventory);
#endif
        if (!purchased)
            return new(false, RoseSaltPurchaseRejection.OutOfStock, "Native purchase failed.");

        RoseSaltShopState.TryRecordPurchase(sender, receipt.TradeKey, RoseSaltShopState.BuildLocationKey(runState), receipt.FinalPrice);
        return new(true, RoseSaltPurchaseRejection.None);
    }

    private static Task ApplyBetaRemotePurchase(Player sender, RoseSaltPurchaseReceipt receipt)
    {
        var inventory = FindInventory(sender.RunState, sender);
        if (inventory == null)
            return Task.CompletedTask;
        return TryExecuteBetaPurchase(sender.RunState, sender, inventory, receipt);
    }

    private static bool TryParseRelicModelId(string? raw, out ModelId? modelId)
    {
        modelId = null;
        if (string.IsNullOrWhiteSpace(raw))
            return false;
        try
        {
            var candidate = ModelId.Deserialize(raw);
            if (ModelDb.GetByIdOrNull<RelicModel>(candidate) == null)
                return false;
            modelId = candidate;
            return true;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static void ApplySettledSlot(MerchantRelicEntry entry, RoseSaltPurchaseReceipt receipt)
    {
        if (receipt.Refilled && !string.IsNullOrEmpty(receipt.RefillModelId) && receipt.RefillBasePrice.HasValue)
        {
            var refillModel = ModelDb.GetById<RelicModel>(ModelId.Deserialize(receipt.RefillModelId)).ToMutable();
            RelicModelSetter.SetValue(entry, refillModel);
            RoseSaltShopState.SetBaseCost(entry, receipt.RefillBasePrice.Value);
        }
        else
        {
            RelicModelSetter.SetValue(entry, null);
        }
        entry.OnMerchantInventoryUpdated();
    }
}
