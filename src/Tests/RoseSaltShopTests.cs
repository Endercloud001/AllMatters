using AllMatters.Jigsaw;
using AllMatters.Relics;
using AllMatters.Shops;
using HarmonyLib;
using Godot;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Factories;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;
using MegaCrit.Sts2.Core.Saves.Migrations;
using MegaCrit.Sts2.Core.Saves.Test;
using MegaCrit.Sts2.Core.Unlocks;

// Standalone test suite for #149 (Rose Salt P3 multiplayer shop & cross-shop limits).
// Registration note: HelloWorldTests.cs is a shared hotspot outside P3 ownership, so
// integrate by adding `.Concat(RoseSaltShopTests.Cases)` to HelloWorldTests.Run.
internal static class RoseSaltShopTests
{
    private const decimal TestMarkupMultiplier = 1.2m;
    private static bool testMarkupEnabled;

    internal static (string Name, Func<Task> Test)[] Cases =>
    [
        ("Rose Salt is excluded from standard pools and rewards but deserializes by ModelId", ExcludedFromStandardPools),
        ("Rose Salt first normal shop and unknown-room shop consume guarantee and fill third slot", FirstNormalAndUnknownShops),
        ("Rose Salt is skipped by FakeMerchant, Blitz, temporary trade, and Jigsaw old shop restore", NonNormalSourcesAndOldRestore),
        ("Rose Salt base price covers 1 and 325 without jitter, clamps final price to 1, and allows markup above 325", PriceBoundsAndModifiers),
        ("Rose Salt keeps two players inventory, price, RNG stream, gold, and purchase limit independent", TwoPlayersIndependent),
        ("Rose Salt public remote purchase backfills history and rejects duplicate, wrong slot, and wrong item", PublicRemoteHistoryAndRejections),
        ("Rose Salt beta validated purchase rejects wrong slot, duplicate, same-ID different item, wrong price, and repurchase", BetaValidatedPurchaseAndRejections),
        ("Rose Salt purchase limit, guarantee, and unsold price survive native save and reload", SaveReloadPersistence),
        ("Rose Salt profile, bilingual text, and three relic textures load from PCK", Presentation)
    ];

    private static Task Presentation()
    {
        var profile = ModelDb.Relic<RoseSalt>().AssetProfile;
        foreach (string path in new[] { profile.IconPath, profile.IconOutlinePath, profile.BigIconPath })
            Check(ResourceLoader.Load<Texture2D>(path).GetWidth() > 0, $"Rose Salt texture must load from PCK: {path}");

        try
        {
            foreach (string language in new[] { "eng", "zhs" })
            {
                LocManager.Instance.SetLanguage(language);
                string expectedTitle = language == "zhs" ? "瑰盐" : "Rose Salt";
                string expectedDescription = language == "zhs"
                    ? "每回合开始获得[blue]6[/blue]层[gold]瑰盐[/gold]。你的起始手牌[red]无法打出[/red]。改为从[red]抽牌堆[/red]中选择至多等同于[gold]瑰盐[/gold]层数的牌加入手牌。"
                    : "At the start of each turn, gain [blue]6[/blue] layers of [gold]Rose Salt[/gold]. Your starting hand [red]cannot be played[/red]. Instead, choose up to as many cards from your [red]Draw Pile[/red] as you have layers of [gold]Rose Salt[/gold] to add to your hand.";
                string expectedFlavor = language == "zhs" ? "绝妙的长效药呀。" : "What a wonderful long-lasting medicine.";
                Check(new LocString("relics", "ALL_MATTERS_ROSE_SALT.title").GetFormattedText() == expectedTitle,
                    $"Rose Salt {language} title must match the relic name.");
                Check(new LocString("relics", "ALL_MATTERS_ROSE_SALT.description").GetFormattedText() == expectedDescription,
                    $"Rose Salt {language} description must preserve Q72 wording and highlight both power references in gold.");
                Check(new LocString("relics", "ALL_MATTERS_ROSE_SALT.flavor").GetFormattedText() == expectedFlavor,
                    $"Rose Salt {language} flavor must match the relic quotation.");
            }
        }
        finally
        {
            LocManager.Instance.SetLanguage("eng");
        }
        return Task.CompletedTask;
    }

    private static async Task ExcludedFromStandardPools()
    {
        RoseSaltShopBootstrap.Prepare();
        var (run, player) = CreateRun("RS_POOL_1");
        try
        {
            var roseSalt = ModelDb.Relic<RoseSalt>();
            Check(roseSalt.Id.Entry == "ALL_MATTERS_ROSE_SALT", "Rose Salt uses the agreed model ID.");
            Check(roseSalt.Rarity == RelicRarity.Shop, "Rose Salt uses Shop rarity.");
            Check(!roseSalt.IsAllowedInShops, "Rose Salt is blocked from normal random shop pulls.");
            Check(!roseSalt.IsAllowed(run), "Rose Salt is blocked from standard run relic pulls.");

            if (!player.RelicGrabBag.IsPopulated)
                player.RelicGrabBag.Populate(player, run.Rng.UpFront);
            Check(!player.RelicGrabBag.Contains(roseSalt), "Rose Salt must not enter the standard player RelicGrabBag.");

            var deserialized = ModelDb.GetById<RelicModel>(roseSalt.Id);
            Check(deserialized is RoseSalt, "ModelDb must still resolve Rose Salt for debug commands and save deserialization.");

            var pulled = RelicFactory.PullNextRelicFromFront(player, RelicRarity.Shop, r => r.IsAllowed(run));
            Check(pulled is not RoseSalt, "Standard reward pulls must never yield Rose Salt.");
            await Task.CompletedTask;
        }
        finally { RunManager.Instance.CleanUp(false); }
    }

    private static async Task FirstNormalAndUnknownShops()
    {
        RoseSaltShopBootstrap.Prepare();
        using var atlases = HeadlessTestSetup.LoadAtlases("card_atlas", "relic_atlas");
        var (run, player) = CreateRun("RS_FIRST_1");
        try
        {
            Check(!RoseSaltShopState.IsFirstNormalShopConsumed(player), "Guarantee starts unconsumed.");

            // Act 2 first shop still guarantees Rose Salt when no shop was entered in Act 1.
            run.CurrentActIndex = 1;
            await RunManager.Instance.EnterRoom(new MerchantRoom());
            var firstInventory = GetInventory((MerchantRoom)run.CurrentRoom!, player);
            Check(firstInventory.RelicEntries.Count == 3, "Normal shop keeps all 3 relic slots.");
            Check(firstInventory.RelicEntries[2].Model is RoseSalt, "First normal shop places Rose Salt in the 3rd relic slot.");
            Check(RoseSaltShopState.IsFirstNormalShopConsumed(player), "Entering first normal shop consumes guarantee immediately.");
            int firstBase = RoseSaltShopState.GetBaseCost(firstInventory.RelicEntries[2]);
            Check(firstBase is >= RoseSalt.MinShopPrice and <= RoseSalt.MaxShopPrice,
                $"First shop Rose Salt base price must be in 1..325, got {firstBase}.");

            // Leave without buying -> subsequent normal shops roll independently (20%).
            bool sawOffered = false;
            bool sawNotOffered = false;
            for (int i = 0; i < 60 && (!sawOffered || !sawNotOffered); i++)
            {
                await RunManager.Instance.EnterRoom(new MerchantRoom());
                var inv = GetInventory((MerchantRoom)run.CurrentRoom!, player);
                Check(inv.RelicEntries.Count == 3, "Subsequent normal shop keeps all 3 relic slots.");
                if (inv.RelicEntries[2].Model is RoseSalt)
                    sawOffered = true;
                else
                    sawNotOffered = true;
            }
            Check(sawOffered && sawNotOffered,
                $"Unsold Rose Salt must re-offer independently in later normal shops (offered={sawOffered}, notOffered={sawNotOffered}).");
        }
        finally { RunManager.Instance.CleanUp(false); }

        // Unknown (?) room opening a normal shop consumes guarantee and offers Rose Salt in slot 2.
        var (unknownRun, unknownPlayer) = CreateRun("RS_UNKNOWN_1");
        try
        {
            unknownRun.AppendToMapPointHistory(MapPointType.Unknown, RoomType.Shop, null);
            await RunManager.Instance.EnterRoom(new MerchantRoom());
            var unknownInventory = GetInventory((MerchantRoom)unknownRun.CurrentRoom!, unknownPlayer);
            Check(unknownInventory.RelicEntries.Count == 3 && unknownInventory.RelicEntries[2].Model is RoseSalt,
                "An unknown-room normal shop places Rose Salt in slot 3.");
            Check(RoseSaltShopState.IsFirstNormalShopConsumed(unknownPlayer),
                "An unknown-room normal shop consumes the first-shop guarantee.");
        }
        finally { RunManager.Instance.CleanUp(false); }
    }

    private static async Task NonNormalSourcesAndOldRestore()
    {
        RoseSaltShopBootstrap.Prepare();
        using var atlases = HeadlessTestSetup.LoadAtlases("card_atlas", "relic_atlas");
        var (run, player) = CreateRun("RS_NONNORMAL_1");
        try
        {
            // Explicit source classification must distinguish normal & unknown-room shops
            // from FakeMerchant, Blitz, temporary trades, old shop restores, and non-shop rooms.
            Check(RoseSaltShopState.ClassifyShopSource(null) == RoseSaltShopSource.OtherNonNormal
                && !RoseSaltShopState.IsNormalShopSource(RoseSaltShopSource.OtherNonNormal),
                "Null run state classifies as OtherNonNormal.");
            Check(RoseSaltShopState.ClassifyShopSource(run, isOldShopRestore: true) == RoseSaltShopSource.OldShopRestore
                && !RoseSaltShopState.IsNormalShopSource(RoseSaltShopSource.OldShopRestore),
                "Old shop restore classifies as OldShopRestore and is excluded.");
            Check(RoseSaltShopState.ClassifyShopSource(run, isBlitzFactory: true) == RoseSaltShopSource.BlitzMerchant
                && !RoseSaltShopState.IsNormalShopSource(RoseSaltShopSource.BlitzMerchant),
                "Blitz factory classifies as BlitzMerchant and is excluded.");
            Check(RoseSaltShopState.ClassifyShopSource(run, isFakeMerchantFactory: true) == RoseSaltShopSource.FakeMerchant
                && !RoseSaltShopState.IsNormalShopSource(RoseSaltShopSource.FakeMerchant),
                "FakeMerchant factory classifies as FakeMerchant and is excluded.");
            Check(RoseSaltShopState.ClassifyShopSource(run, isTemporaryTrade: true) == RoseSaltShopSource.TemporaryTrade
                && !RoseSaltShopState.IsNormalShopSource(RoseSaltShopSource.TemporaryTrade),
                "Temporary trade classifies as TemporaryTrade and is excluded.");

            // FakeMerchant EventRoom rejects normal-shop offer even if CreateForNormalMerchant is invoked directly.
            await RunManager.Instance.EnterRoom(new EventRoom(ModelDb.Event<FakeMerchant>()));
            Check(RoseSaltShopState.ClassifyShopSource(run) == RoseSaltShopSource.FakeMerchant,
                "FakeMerchant EventRoom classifies explicitly as FakeMerchant.");
            var directInFake = MerchantInventory.CreateForNormalMerchant(player);
            Check(!RoseSaltShopState.IsFirstNormalShopConsumed(player) && directInFake.RelicEntries.All(e => e.Model is not RoseSalt),
                "CreateForNormalMerchant inside FakeMerchant room must not offer Rose Salt or consume guarantee.");

            // Temporary trade EventRoom (RelicTrader) rejects normal-shop offer even if CreateForNormalMerchant is invoked directly.
            await RunManager.Instance.EnterRoom(new EventRoom(ModelDb.Event<RelicTrader>()));
            Check(RoseSaltShopState.ClassifyShopSource(run) == RoseSaltShopSource.TemporaryTrade,
                "RelicTrader EventRoom classifies explicitly as TemporaryTrade.");
            var directInTrade = MerchantInventory.CreateForNormalMerchant(player);
            Check(!RoseSaltShopState.IsFirstNormalShopConsumed(player) && directInTrade.RelicEntries.All(e => e.Model is not RoseSalt),
                "CreateForNormalMerchant inside RelicTrader room must not offer Rose Salt or consume guarantee.");

            // MapRoom is not a shop room and must not consume guarantee or offer Rose Salt.
            await RunManager.Instance.EnterRoom(new MapRoom());
            Check(RoseSaltShopState.ClassifyShopSource(run) == RoseSaltShopSource.OtherNonNormal,
                "Non-shop room classifies as OtherNonNormal.");
            Check(!RoseSaltShopState.ShouldOfferInNormalShop(player, consumeGuarantee: true)
                && !RoseSaltShopState.IsFirstNormalShopConsumed(player),
                "Non-shop room must not consume the first-shop guarantee.");

            // FakeMerchant builds its inventory directly without CreateForNormalMerchant.
            var fakeEntry = new MerchantRelicEntry(ModelDb.Relic<FakeAnchor>().ToMutable(), player);
#if STS2_PUBLIC
            var fakeInventory = new MerchantInventory(player);
            fakeInventory.AddRelicEntry(fakeEntry);
#else
            var fakeInventory = new MerchantInventory(player, [], [], [fakeEntry], [], null, []);
#endif
            Check(!RoseSaltShopState.IsFirstNormalShopConsumed(player) && fakeInventory.RelicEntries.All(e => e.Model is not RoseSalt),
                "FakeMerchant must not offer Rose Salt or consume guarantee.");

            // Temporary trade pulls from RelicFactory.
            if (!player.RelicGrabBag.IsPopulated)
                player.RelicGrabBag.Populate(player, run.Rng.UpFront);
#if STS2_PUBLIC
            var tradeRelic = RelicFactory.PullNextRelicFromFront(player);
#else
            var tradeRelic = RelicFactory.PullNextRelicFromFront(player, player.PlayerRng.Rewards);
#endif
            Check(tradeRelic is not RoseSalt && !RoseSaltShopState.IsFirstNormalShopConsumed(player),
                "Temporary relic trade must not yield Rose Salt or consume guarantee.");

#if !STS2_PUBLIC
            var blitzInventory = MerchantInventory.CreateForBlitzMerchant(player);
            Check(!RoseSaltShopState.IsFirstNormalShopConsumed(player) && blitzInventory.RelicEntries.All(e => e.Model is not RoseSalt),
                "Blitz merchant must not offer Rose Salt or consume guarantee.");
#endif

            // Now enter a real normal shop once, save via JigsawNativeShopPersistence,
            // verify restoring an old shop does NOT consume guarantee or re-roll price/RNG.
        }
        finally { RunManager.Instance.CleanUp(false); }

        JigsawShopInventory saved;
        int origBase;
        var (restoreRun, restorePlayer) = CreateRun("RS_RESTORE_1");
        try
        {
            await RunManager.Instance.EnterRoom(new MerchantRoom());
            var orig = GetInventory((MerchantRoom)restoreRun.CurrentRoom!, restorePlayer);
            origBase = RoseSaltShopState.GetBaseCost(orig.RelicEntries[2]);
            saved = JigsawNativeShopPersistence.Capture(orig);
        }
        finally { RunManager.Instance.CleanUp(false); }

        // Simulate a player whose guarantee is not yet consumed restoring an old shop snapshot.
        var (freshRun, freshPlayer) = CreateRun("RS_RESTORE_FRESH");
        try
        {
            ulong rngBefore = HeadlessTestSetup.RngPosition(freshPlayer.PlayerRng.Shops);
            var rebuilt = JigsawNativeShopPersistence.Restore(freshPlayer, saved);
            Check(!RoseSaltShopState.IsFirstNormalShopConsumed(freshPlayer),
                "Restoring a persisted old shop must not consume the first-shop guarantee.");
            Check(rebuilt.RelicEntries[2].Model is RoseSalt && RoseSaltShopState.GetBaseCost(rebuilt.RelicEntries[2]) == origBase,
                "Restoring an old shop keeps Rose Salt and its exact persisted base price.");
            Check(HeadlessTestSetup.RngPosition(freshPlayer.PlayerRng.Shops) == rngBefore,
                "Restoring an old shop must not consume shop RNG.");
        }
        finally { RunManager.Instance.CleanUp(false); }
    }

    private static async Task PriceBoundsAndModifiers()
    {
        RoseSaltShopBootstrap.Prepare();
        using var atlases = HeadlessTestSetup.LoadAtlases("card_atlas", "relic_atlas");
        var (run, player) = CreateRun("RS_PRICE_1");
        var harmony = new Harmony("AllMatters.RoseSaltPriceTest");
        try
        {
            // Verify uniform roll spans both 1 and 325 inclusive and never leaves 1..325.
            bool hitMin = false, hitMax = false;
            for (int i = 0; i < 6000; i++)
            {
                int price = RoseSaltShopState.RollBasePrice(player);
                Check(price is >= RoseSalt.MinShopPrice and <= RoseSalt.MaxShopPrice,
                    $"Rolled Rose Salt price out of bounds: {price}.");
                if (price == RoseSalt.MinShopPrice) hitMin = true;
                if (price == RoseSalt.MaxShopPrice) hitMax = true;
                if (hitMin && hitMax) break;
            }
            Check(hitMin && hitMax, $"Expected rolls to hit both 1 and 325 (min={hitMin}, max={hitMax}).");

            // Base price 1 with MembershipCard (50% off => raw 0) clamps to minimum final price 1.
            await RunManager.Instance.EnterRoom(new MerchantRoom());
            await RelicCmd.Obtain(ModelDb.Relic<MembershipCard>().ToMutable(), player);
            var inv = GetInventory((MerchantRoom)run.CurrentRoom!, player);
            var entry = inv.RelicEntries[2];
            Check(entry.Model is RoseSalt, "Slot 3 contains Rose Salt.");
            RoseSaltShopState.SetBaseCost(entry, 1);
            Check(entry.Cost == 1, $"Base price 1 with 50% discount must clamp to 1, got {entry.Cost}.");

            player.Gold = 0;
            bool failedZero = !(await PurchaseUnsynced(entry, inv));
            Check(failedZero && player.Gold == 0 && entry.IsStocked && !RoseSaltShopState.HasPurchased(player),
                "Player with 0 gold cannot buy a minimum-price-1 Rose Salt.");

            player.Gold = 1;
            Check(await PurchaseUnsynced(entry, inv) && player.Gold == 0 && !entry.IsStocked && RoseSaltShopState.HasPurchased(player),
                "Player with 1 gold buys discounted Rose Salt for final price 1.");
        }
        finally { RunManager.Instance.CleanUp(false); }

        // Base price 325 with 1.2x markup exceeds 325 (390) and requires 390 gold.
        harmony.Patch(
            AccessTools.Method(typeof(Hook), nameof(Hook.ModifyMerchantPrice)),
            postfix: new HarmonyMethod(typeof(RoseSaltShopTests), nameof(ApplyTestMarkup)));
        testMarkupEnabled = true;

        var (markupRun, markupPlayer) = CreateRun("RS_PRICE_MARKUP");
        try
        {
            await RunManager.Instance.EnterRoom(new MerchantRoom());
            var markupInv = GetInventory((MerchantRoom)markupRun.CurrentRoom!, markupPlayer);
            var markupEntry = markupInv.RelicEntries[2];
            RoseSaltShopState.SetBaseCost(markupEntry, 325);
            ulong rngBefore = HeadlessTestSetup.RngPosition(markupPlayer.PlayerRng.Shops);
            Check(markupEntry.Cost == 390, $"Base price 325 with 1.2x markup must be 390, got {markupEntry.Cost}.");
            Check(RoseSaltShopState.GetBaseCost(markupEntry) == 325, "Price modifier must not overwrite persisted base price.");
            Check(HeadlessTestSetup.RngPosition(markupPlayer.PlayerRng.Shops) == rngBefore, "Reading modified price must not re-roll RNG.");

            markupPlayer.Gold = 325;
            Check(!(await PurchaseUnsynced(markupEntry, markupInv)) && markupPlayer.Gold == 325 && markupEntry.IsStocked,
                "325 gold must not buy a 390-gold marked-up Rose Salt.");

            markupPlayer.Gold = 400;
            Check(await PurchaseUnsynced(markupEntry, markupInv) && markupPlayer.Gold == 10 && !markupEntry.IsStocked,
                "400 gold buys a 390-gold marked-up Rose Salt leaving 10 gold.");
        }
        finally
        {
            testMarkupEnabled = false;
            harmony.UnpatchAll(harmony.Id);
            RunManager.Instance.CleanUp(false);
        }
    }

    private static async Task TwoPlayersIndependent()
    {
        RoseSaltShopBootstrap.Prepare();
        using var atlases = HeadlessTestSetup.LoadAtlases("card_atlas", "relic_atlas");
        var (run, p1, p2) = CreateTwoPlayerRun("RS_TWO_1");
        try
        {
            p1.Gold = 1000;
            p2.Gold = 1000;
            await RunManager.Instance.EnterRoom(new MerchantRoom());
            var room = (MerchantRoom)run.CurrentRoom!;
            var inv1 = GetInventory(room, p1);
            var inv2 = GetInventory(room, p2);
            var salt1 = inv1.RelicEntries[2];
            var salt2 = inv2.RelicEntries[2];

            Check(salt1.Model is RoseSalt && salt2.Model is RoseSalt, "Both players get Rose Salt in their own first normal shop.");
            int price1 = salt1.Cost;
            int price2 = salt2.Cost;
            ulong rng2Before = HeadlessTestSetup.RngPosition(p2.PlayerRng.Shops);

            // Player 1 buys; Player 2 is completely unaffected.
            Check(await PurchaseUnsynced(salt1, inv1), "Player 1 buys Rose Salt.");
            Check(p1.Gold == 1000 - price1 && !salt1.IsStocked && RoseSaltShopState.HasPurchased(p1),
                "Player 1 purchase deducts only Player 1 gold and records purchase.");
            Check(p2.Gold == 1000 && salt2.IsStocked && salt2.Model is RoseSalt && salt2.Cost == price2
                && !RoseSaltShopState.HasPurchased(p2) && HeadlessTestSetup.RngPosition(p2.PlayerRng.Shops) == rng2Before,
                "Player 1 purchase must not affect Player 2 inventory, price, gold, RNG, or eligibility.");

            // Player 2 buys independently.
            Check(await PurchaseUnsynced(salt2, inv2), "Player 2 buys Rose Salt independently.");
            Check(p2.Gold == 1000 - price2 && !salt2.IsStocked && RoseSaltShopState.HasPurchased(p2),
                "Player 2 purchase settles independently.");
            Check(p1.Gold == 1000 - price1, "Player 2 purchase must not alter Player 1 gold.");

            // Player 1 loses Rose Salt -> purchase limit MUST NOT reset!
            var p1Salt = p1.Relics.OfType<RoseSalt>().Single();
            await RelicCmd.Remove(p1Salt);
            Check(!p1.Relics.OfType<RoseSalt>().Any(), "Player 1 no longer holds Rose Salt.");
            Check(RoseSaltShopState.HasPurchased(p1), "Losing Rose Salt must not clear purchase history.");

            for (int i = 0; i < 40; i++)
            {
                await RunManager.Instance.EnterRoom(new MerchantRoom());
                var laterInv = GetInventory((MerchantRoom)run.CurrentRoom!, p1);
                Check(laterInv.RelicEntries.All(e => e.Model is not RoseSalt),
                    "After buying and losing Rose Salt, future normal shops must never offer it again.");
            }
        }
        finally { RunManager.Instance.CleanUp(false); }
    }

    private static async Task PublicRemoteHistoryAndRejections()
    {
        RoseSaltShopBootstrap.Prepare();
        using var atlases = HeadlessTestSetup.LoadAtlases("card_atlas", "relic_atlas");
        var (run, p1, p2) = CreateTwoPlayerRun("RS_PUB_SYNC_1");
        try
        {
            p1.Gold = 500;
            p2.Gold = 500;
            run.AppendToMapPointHistory(MapPointType.Shop, RoomType.Shop, null);
            await RunManager.Instance.EnterRoom(new MerchantRoom());
            var room = (MerchantRoom)run.CurrentRoom!;
            var inv1 = GetInventory(room, p1);
            var inv2 = GetInventory(room, p2);
            var salt1 = inv1.RelicEntries[2];
            var receipt = RoseSaltShopProtocol.CaptureReceipt(p1, inv1, salt1);

            // Missing inventory must fail before mutating history, purchase limit, stock, or gold.
            var missingInventory = RoseSaltShopProtocol.ValidatePublicRemoteReceipt(run, p1, null, receipt);
            Check(!missingInventory.Accepted && missingInventory.Rejection == RoseSaltPurchaseRejection.MissingEntry
                && !RoseSaltShopState.HasPurchased(p1) && p1.Gold == 500
                && !run.CurrentMapPointHistoryEntry!.GetEntry(p1.NetId).BoughtRelics.Contains(ModelDb.Relic<RoseSalt>().Id),
                "Missing inventory must fail without mutating history, limit, or gold.");

            // Out-of-range slot must fail before mutating any state.
            var outOfRangeSlot = RoseSaltShopProtocol.ApplyPublicRemotePurchase(p1, receipt with { EntrySlot = 99 }, inv1);
            Check(!outOfRangeSlot.Accepted && outOfRangeSlot.Rejection == RoseSaltPurchaseRejection.MissingEntry
                && salt1.IsStocked && !RoseSaltShopState.HasPurchased(p1) && p1.Gold == 500
                && !run.CurrentMapPointHistoryEntry!.GetEntry(p1.NetId).BoughtRelics.Contains(ModelDb.Relic<RoseSalt>().Id),
                "Out-of-range relic slot must fail without mutating history, limit, stock, or gold.");

            // Same-ID non-Rose-Salt item (receipt and slot both reference slot 0's non-Rose-Salt relic) must be rejected.
            var nonSaltEntry = inv1.RelicEntries[0];
            var nonSaltReceipt = RoseSaltShopProtocol.CaptureReceipt(p1, inv1, nonSaltEntry, "public-non-salt-same-id");
            var nonSaltAttempt = RoseSaltShopProtocol.ApplyPublicRemotePurchase(p1, nonSaltReceipt, inv1);
            Check(!nonSaltAttempt.Accepted && nonSaltAttempt.Rejection == RoseSaltPurchaseRejection.WrongItem
                && nonSaltEntry.IsStocked && !RoseSaltShopState.HasPurchased(p1) && p1.Gold == 500
                && run.CurrentMapPointHistoryEntry!.GetEntry(p1.NetId).BoughtRelics.Count == 0,
                "Public Rose Salt receipt matching a non-Rose-Salt item must be rejected without writing state.");

            // Rose Salt receipt targeting a non-Rose-Salt slot must be rejected before mutating any state.
            var wrongSlotItem = RoseSaltShopProtocol.ApplyPublicRemotePurchase(
                p1,
                receipt with { EntrySlot = 0, EntryId = nonSaltReceipt.EntryId, TradeKey = "public-salt-wrong-slot" },
                inv1);
            Check(!wrongSlotItem.Accepted && wrongSlotItem.Rejection == RoseSaltPurchaseRejection.WrongItem
                && nonSaltEntry.IsStocked && salt1.IsStocked && !RoseSaltShopState.HasPurchased(p1) && p1.Gold == 500
                && run.CurrentMapPointHistoryEntry!.GetEntry(p1.NetId).BoughtRelics.Count == 0,
                "Rose Salt receipt pointing at a non-Rose-Salt slot must be rejected without writing state.");

            // Wrong player slot must be rejected before mutating history or stock.
            var wrongSlot = RoseSaltShopProtocol.ApplyPublicRemotePurchase(p2, receipt, inv2);
            Check(!wrongSlot.Accepted && wrongSlot.Rejection == RoseSaltPurchaseRejection.WrongPlayerSlot,
                "Wrong player slot must be rejected.");
            Check(p2.Gold == 500 && inv2.RelicEntries[2].IsStocked && !RoseSaltShopState.HasPurchased(p2),
                "Wrong slot rejection leaves Player 2 untouched.");

            // Same slot, different item must be rejected.
            var wrongItemReceipt = receipt with { ModelId = ModelDb.Relic<BurningBlood>().Id.ToString() };
            var wrongItem = RoseSaltShopProtocol.ApplyPublicRemotePurchase(p1, wrongItemReceipt, inv1);
            Check(!wrongItem.Accepted && wrongItem.Rejection == RoseSaltPurchaseRejection.WrongItem,
                "Same slot with different item must be rejected.");
            Check(salt1.IsStocked && !RoseSaltShopState.HasPurchased(p1),
                "Wrong item rejection leaves slot and eligibility untouched.");

            // Invalid model ID must be rejected before mutating history or stock.
            var invalidModel = RoseSaltShopProtocol.ApplyPublicRemotePurchase(p1, receipt with { ModelId = "NOT_A_VALID_MODEL" }, inv1);
            Check(!invalidModel.Accepted && invalidModel.Rejection == RoseSaltPurchaseRejection.WrongItem
                && salt1.IsStocked && !RoseSaltShopState.HasPurchased(p1) && p1.Gold == 500,
                "Malformed model ID must be rejected before any mutation.");

            // Mismatched final price must be rejected before mutating history, gold, or stock.
            var wrongFinal = RoseSaltShopProtocol.ApplyPublicRemotePurchase(p1, receipt with { FinalPrice = receipt.FinalPrice + 10 }, inv1);
            Check(!wrongFinal.Accepted && wrongFinal.Rejection == RoseSaltPurchaseRejection.WrongFinalPrice
                && salt1.IsStocked && !RoseSaltShopState.HasPurchased(p1) && p1.Gold == 500
                && !run.CurrentMapPointHistoryEntry!.GetEntry(p1.NetId).BoughtRelics.Contains(ModelDb.Relic<RoseSalt>().Id),
                "Public remote receipt with mismatched final price must be rejected before mutating history or stock.");

            // Final price below minimum 1 must be rejected before mutating history or stock.
            var belowMinFinal = RoseSaltShopProtocol.ApplyPublicRemotePurchase(p1, receipt with { FinalPrice = 0 }, inv1);
            Check(!belowMinFinal.Accepted && belowMinFinal.Rejection == RoseSaltPurchaseRejection.WrongFinalPrice
                && salt1.IsStocked && !RoseSaltShopState.HasPurchased(p1) && p1.Gold == 500,
                "Public remote receipt with final price below 1 must be rejected before any mutation.");

            // Valid remote history backfill marks BoughtRelics, purchase limit, and clears slot without double deducting gold.
            var applied = RoseSaltShopProtocol.ApplyPublicRemotePurchase(p1, receipt, inv1);
            Check(applied.Accepted && applied.Rejection == RoseSaltPurchaseRejection.None,
                "Valid public remote receipt must be accepted.");
            var p1History = run.CurrentMapPointHistoryEntry!.GetEntry(p1.NetId);
            Check(p1History.BoughtRelics.Count(id => id == ModelDb.Relic<RoseSalt>().Id) == 1,
                "Remote purchase must backfill BoughtRelics once.");
            Check(RoseSaltShopState.HasPurchased(p1) && !salt1.IsStocked && p1.Gold == 500,
                "Remote history backfill marks purchased and clears slot without double deducting gold.");

            // Duplicate delivery must be rejected with zero side effects.
            var duplicate = RoseSaltShopProtocol.ApplyPublicRemotePurchase(p1, receipt, inv1);
            Check(!duplicate.Accepted && duplicate.Rejection == RoseSaltPurchaseRejection.DuplicateDelivery,
                "Duplicate remote delivery must be rejected.");
            Check(p1History.BoughtRelics.Count(id => id == ModelDb.Relic<RoseSalt>().Id) == 1 && p1.Gold == 500,
                "Duplicate remote delivery must not duplicate history or deduct gold.");

            // Repurchase after already purchased (both direct entry and fresh public remote receipt) fails without deducting gold.
            var freshEntry = new MerchantRelicEntry(ModelDb.Relic<RoseSalt>().ToMutable(), p1);
            RoseSaltShopState.SetBaseCost(freshEntry, 50);
            var freshInv = new MerchantInventory(p1);
#if STS2_PUBLIC
            freshInv.AddRelicEntry(freshEntry);
#else
            ((List<MerchantRelicEntry>)AccessTools.Field(typeof(MerchantInventory), "_relicEntries").GetValue(freshInv)!).Add(freshEntry);
            freshEntry.Id = 88;
#endif
            var freshReceipt = RoseSaltShopProtocol.CaptureReceipt(p1, freshInv, freshEntry, "public-fresh-after-buy");
            var remoteRepurchase = RoseSaltShopProtocol.ApplyPublicRemotePurchase(p1, freshReceipt, freshInv);
            Check(!remoteRepurchase.Accepted && remoteRepurchase.Rejection == RoseSaltPurchaseRejection.AlreadyPurchased
                && freshEntry.IsStocked && p1.Gold == 500
                && p1History.BoughtRelics.Count(id => id == ModelDb.Relic<RoseSalt>().Id) == 1,
                "Public remote receipt for an already-purchased player with a fresh trade key must be rejected.");
            Check(!(await PurchaseUnsynced(freshEntry, inv1)) && p1.Gold == 500 && RoseSaltShopState.HasPurchased(p1),
                "Already purchased player cannot buy Rose Salt again even via a direct entry.");

#if STS2_PUBLIC
            // Outgoing public sync must not emit a receipt for a non-local player (NetService.NetId is p1).
            RoseSaltPurchaseReceipt? nonLocalSent = null;
            RoseSaltShopProtocol.PublicRequestOverride = r => { nonLocalSent = r; return true; };
            try
            {
                var salt2 = inv2.RelicEntries[2];
                Check(await PurchaseUnsynced(salt2, inv2), "Non-local Player 2 purchase completes locally in harness.");
                Check(nonLocalSent == null,
                    "Public outbound guard must not emit a receipt when owner NetId does not match NetService.NetId.");
            }
            finally { RoseSaltShopProtocol.PublicRequestOverride = null; }
#endif

            // Calling ApplyPublicRemotePurchase outside a MerchantRoom (missing live inventory) must reject without writing state.
            int p2GoldBefore = p2.Gold;
            bool p2PurchasedBefore = RoseSaltShopState.HasPurchased(p2);
            int p2HistoryBefore = run.CurrentMapPointHistoryEntry!.GetEntry(p2.NetId).BoughtRelics.Count;
            await RunManager.Instance.EnterRoom(new MapRoom());
            var outsideReceipt = receipt with
            {
                SenderNetId = p2.NetId,
                PlayerSlot = run.GetPlayerSlotIndex(p2),
                TradeKey = "public-outside-merchant"
            };
            var outsideShop = RoseSaltShopProtocol.ApplyPublicRemotePurchase(p2, outsideReceipt);
            Check(!outsideShop.Accepted && outsideShop.Rejection == RoseSaltPurchaseRejection.MissingEntry
                && RoseSaltShopState.HasPurchased(p2) == p2PurchasedBefore
                && p2.Gold == p2GoldBefore
                && run.CurrentMapPointHistoryEntry!.GetEntry(p2.NetId).BoughtRelics.Count == p2HistoryBefore,
                "Applying public remote receipt outside a MerchantRoom must fail without mutating history, limit, or gold.");
        }
        finally
        {
            RoseSaltShopProtocol.PublicRequestOverride = null;
            RunManager.Instance.CleanUp(false);
        }

#if STS2_PUBLIC
        // Outgoing public sync on the actual local player (p1.NetId == NetService.NetId) emits a complete receipt.
        RoseSaltPurchaseReceipt? localSent = null;
        int expectedAct;
        int expectedFloor;
        int expectedSlot;
        int expectedBase;
        int expectedFinal;
        var (outRun, outP1, _) = CreateTwoPlayerRun("RS_PUB_OUT_1");
        try
        {
            outP1.Gold = 500;
            outRun.AppendToMapPointHistory(MapPointType.Shop, RoomType.Shop, null);
            await RunManager.Instance.EnterRoom(new MerchantRoom());
            var outInv1 = GetInventory((MerchantRoom)outRun.CurrentRoom!, outP1);
            var outSalt1 = outInv1.RelicEntries[2];
            expectedAct = outRun.CurrentActIndex;
            expectedFloor = outRun.TotalFloor;
            expectedSlot = outRun.GetPlayerSlotIndex(outP1);
            expectedBase = RoseSaltShopState.GetBaseCost(outSalt1);
            expectedFinal = outSalt1.Cost;

            RoseSaltShopProtocol.PublicRequestOverride = r => { localSent = r; return true; };
            Check(await PurchaseUnsynced(outSalt1, outInv1), "Local Player 1 public purchase succeeds.");
            Check(localSent != null
                && localSent.SenderNetId == outP1.NetId
                && localSent.PlayerSlot == expectedSlot
                && localSent.ActIndex == expectedAct
                && localSent.TotalFloor == expectedFloor
                && localSent.EntrySlot == 2
                && localSent.EntryId == 2u
                && localSent.ModelId == ModelDb.Relic<RoseSalt>().Id.ToString()
                && localSent.BasePrice == expectedBase
                && localSent.FinalPrice == expectedFinal
                && !localSent.Refilled
                && localSent.RefillModelId == null
                && localSent.RefillBasePrice == null,
                "Public local purchase must emit receipt with owner, slot, location, model ID, and base/final price.");

            var echoed = RoseSaltShopProtocol.ApplyPublicRemotePurchase(outP1, localSent!, outInv1);
            Check(!echoed.Accepted && echoed.Rejection == RoseSaltPurchaseRejection.DuplicateDelivery,
                "Echoing the emitted public receipt back to the sender must be rejected as DuplicateDelivery.");
        }
        finally
        {
            RoseSaltShopProtocol.PublicRequestOverride = null;
            RunManager.Instance.CleanUp(false);
        }

        // The emitted outbound receipt must validate and backfill history on a matching receiver run.
        var (recvRun, recvP1, _) = CreateTwoPlayerRun("RS_PUB_OUT_1");
        try
        {
            recvP1.Gold = 500;
            recvRun.AppendToMapPointHistory(MapPointType.Shop, RoomType.Shop, null);
            await RunManager.Instance.EnterRoom(new MerchantRoom());
            var recvInv1 = GetInventory((MerchantRoom)recvRun.CurrentRoom!, recvP1);
            var recvApplied = RoseSaltShopProtocol.ApplyPublicRemotePurchase(recvP1, localSent!, recvInv1);
            Check(recvApplied.Accepted && recvApplied.Rejection == RoseSaltPurchaseRejection.None,
                "Receiver run must accept the exact receipt emitted by public local purchase.");
            var recvHistory = recvRun.CurrentMapPointHistoryEntry!.GetEntry(recvP1.NetId);
            Check(recvHistory.BoughtRelics.Count(id => id == ModelDb.Relic<RoseSalt>().Id) == 1
                && RoseSaltShopState.HasPurchased(recvP1)
                && !recvInv1.RelicEntries[2].IsStocked
                && recvP1.Gold == 500,
                "Applying the emitted public receipt backfills history, records limit, clears slot, and avoids double charge.");
        }
        finally { RunManager.Instance.CleanUp(false); }
#endif
    }

    private static async Task BetaValidatedPurchaseAndRejections()
    {
        RoseSaltShopBootstrap.Prepare();
        using var atlases = HeadlessTestSetup.LoadAtlases("card_atlas", "relic_atlas");
        var (run, p1, p2) = CreateTwoPlayerRun("RS_BETA_VAL_1");
        try
        {
            p1.Gold = 500;
            p2.Gold = 500;
            run.AppendToMapPointHistory(MapPointType.Shop, RoomType.Shop, null);
            await RunManager.Instance.EnterRoom(new MerchantRoom());
            var room = (MerchantRoom)run.CurrentRoom!;
            var inv1 = GetInventory(room, p1);
            var inv2 = GetInventory(room, p2);
            var salt1 = inv1.RelicEntries[2];
            var receipt = RoseSaltShopProtocol.CaptureReceipt(p1, inv1, salt1);

            // 1. Wrong player slot
            var wrongSlot = await RoseSaltShopProtocol.TryExecuteBetaPurchase(run, p2, inv2, receipt);
            Check(!wrongSlot.Accepted && wrongSlot.Rejection == RoseSaltPurchaseRejection.WrongPlayerSlot && p2.Gold == 500,
                "Wrong player slot must fail without deducting gold.");

            // 2. Same entry ID, different item model
            var wrongItem = await RoseSaltShopProtocol.TryExecuteBetaPurchase(run, p1, inv1,
                receipt with { ModelId = ModelDb.Relic<BurningBlood>().Id.ToString() });
            Check(!wrongItem.Accepted && wrongItem.Rejection == RoseSaltPurchaseRejection.WrongItem && p1.Gold == 500 && salt1.IsStocked,
                "Same entry ID with different item must fail before deducting gold.");

            // 3. Wrong base price
            var wrongBase = await RoseSaltShopProtocol.TryExecuteBetaPurchase(run, p1, inv1,
                receipt with { BasePrice = receipt.BasePrice + 1 });
            Check(!wrongBase.Accepted && wrongBase.Rejection == RoseSaltPurchaseRejection.WrongBasePrice && p1.Gold == 500 && salt1.IsStocked,
                "Mismatched base price must fail before deducting gold.");

            // 4. Wrong final price
            var wrongFinal = await RoseSaltShopProtocol.TryExecuteBetaPurchase(run, p1, inv1,
                receipt with { FinalPrice = receipt.FinalPrice + 10 });
            Check(!wrongFinal.Accepted && wrongFinal.Rejection == RoseSaltPurchaseRejection.WrongFinalPrice && p1.Gold == 500 && salt1.IsStocked,
                "Mismatched final price must fail before deducting gold.");

            // 5. Valid purchase succeeds once
            var valid = await RoseSaltShopProtocol.TryExecuteBetaPurchase(run, p1, inv1, receipt);
            Check(valid.Accepted && valid.Rejection == RoseSaltPurchaseRejection.None,
                "Valid receipt executes purchase once.");
            Check(p1.Gold == 500 - receipt.FinalPrice && p1.Relics.OfType<RoseSalt>().Count() == 1
                && RoseSaltShopState.HasPurchased(p1) && !salt1.IsStocked,
                "Valid receipt deducts gold once, grants Rose Salt, records limit, and clears slot.");

            // 6. Duplicate delivery fails without deducting gold
            var duplicate = await RoseSaltShopProtocol.TryExecuteBetaPurchase(run, p1, inv1, receipt);
            Check(!duplicate.Accepted && duplicate.Rejection == RoseSaltPurchaseRejection.DuplicateDelivery
                && p1.Gold == 500 - receipt.FinalPrice && p1.Relics.OfType<RoseSalt>().Count() == 1,
                "Duplicate delivery must fail without charging or duplicating relic.");

            // 7. Losing relic and retrying with a fresh entry + fresh trade key still fails as AlreadyPurchased
            await RelicCmd.Remove(p1.Relics.OfType<RoseSalt>().Single());
            var freshEntry = new MerchantRelicEntry(ModelDb.Relic<RoseSalt>().ToMutable(), p1);
            RoseSaltShopState.SetBaseCost(freshEntry, 50);
            var freshInv = new MerchantInventory(p1);
#if STS2_PUBLIC
            freshInv.AddRelicEntry(freshEntry);
#else
            ((List<MerchantRelicEntry>)AccessTools.Field(typeof(MerchantInventory), "_relicEntries").GetValue(freshInv)!).Add(freshEntry);
            freshEntry.Id = 99;
#endif
            var secondReceipt = RoseSaltShopProtocol.CaptureReceipt(p1, freshInv, freshEntry, "fresh-trade-after-loss");
            var repurchase = await RoseSaltShopProtocol.TryExecuteBetaPurchase(run, p1, freshInv, secondReceipt);
            Check(!repurchase.Accepted && repurchase.Rejection == RoseSaltPurchaseRejection.AlreadyPurchased
                && p1.Gold == 500 - receipt.FinalPrice && RoseSaltShopState.HasPurchased(p1) && !p1.Relics.OfType<RoseSalt>().Any(),
                "Already-purchased player who lost Rose Salt must still be rejected without deducting gold or resetting limit.");
        }
        finally { RunManager.Instance.CleanUp(false); }
    }

    private static async Task SaveReloadPersistence()
    {
        RoseSaltShopBootstrap.Prepare();
        using var atlases = HeadlessTestSetup.LoadAtlases("card_atlas", "relic_atlas");
        var io = new MockGodotFileIo("rose-salt-save-149");
        var saves = new RunSaveManager(149, io, new MigrationManager(io), forceSynchronous: true);
        var (run, player) = CreateRun("RS_SAVE_1");
        try
        {
            RunManager.Instance.GenerateRooms();
            player.Gold = 500;
            run.AppendToMapPointHistory(MapPointType.Shop, RoomType.Shop, null);
            await RunManager.Instance.EnterRoom(new MerchantRoom());
            var inv = GetInventory((MerchantRoom)run.CurrentRoom!, player);
            var salt = inv.RelicEntries[2];
            int origBase = RoseSaltShopState.GetBaseCost(salt);
            var savedStock = JigsawNativeShopPersistence.Capture(inv);

            // Save while unsold -> reload preserves guarantee consumed and base price.
            await saves.SaveRun(RunManager.Instance.ToSave(null), false);
            var loadedUnsold = saves.LoadRunSave();
            Check(loadedUnsold.Success && loadedUnsold.SaveData != null, "Save unsold Rose Salt state.");
            RunManager.Instance.CleanUp(false);

            var restoredUnsold = RunState.FromSerializable(loadedUnsold.SaveData!);
            await RunManager.Instance.SetUpSavedSingleplayer(restoredUnsold, loadedUnsold.SaveData!);
            LocalContext.NetId = restoredUnsold.Players[0].NetId;
            var rp1 = restoredUnsold.Players.Single();
            Check(RoseSaltShopState.IsFirstNormalShopConsumed(rp1) && !RoseSaltShopState.HasPurchased(rp1),
                "Reload preserves consumed first-shop guarantee and unpurchased limit.");
            var rebuiltUnsold = JigsawNativeShopPersistence.Restore(rp1, savedStock);
            Check(rebuiltUnsold.RelicEntries[2].Model is RoseSalt && RoseSaltShopState.GetBaseCost(rebuiltUnsold.RelicEntries[2]) == origBase,
                "Reloaded shop preserves Rose Salt and exact base price.");

            // Buy, lose relic, save -> reload preserves Purchased == true and blocks repurchase.
            int paid = rebuiltUnsold.RelicEntries[2].Cost;
            Check(await PurchaseUnsynced(rebuiltUnsold.RelicEntries[2], rebuiltUnsold), "Buy Rose Salt before second save.");
            await RelicCmd.Remove(rp1.Relics.OfType<RoseSalt>().Single());
            await saves.SaveRun(RunManager.Instance.ToSave(null), false);
            var loadedPurchased = saves.LoadRunSave();
            Check(loadedPurchased.Success && loadedPurchased.SaveData != null, "Save purchased-and-lost Rose Salt state.");
            RunManager.Instance.CleanUp(false);

            var restoredPurchased = RunState.FromSerializable(loadedPurchased.SaveData!);
            await RunManager.Instance.SetUpSavedSingleplayer(restoredPurchased, loadedPurchased.SaveData!);
            LocalContext.NetId = restoredPurchased.Players[0].NetId;
            var rp2 = restoredPurchased.Players.Single();
            Check(RoseSaltShopState.HasPurchased(rp2) && RoseSaltShopState.Get(rp2).PurchasedPrice == paid,
                "Reload preserves purchase record and paid price even after losing Rose Salt.");
            Check(rp2.Gold == 500 - paid && !rp2.Relics.OfType<RoseSalt>().Any(),
                "Reload preserves gold and lost relic state.");

            var rebuiltRetry = JigsawNativeShopPersistence.Restore(rp2, savedStock);
            Check(!(await PurchaseUnsynced(rebuiltRetry.RelicEntries[2], rebuiltRetry)) && rp2.Gold == 500 - paid,
                "After reload, attempting to buy a restored old Rose Salt slot fails without deducting gold.");
        }
        finally { RunManager.Instance.CleanUp(false); }
    }

    private static void ApplyTestMarkup(MerchantEntry entry, ref decimal __result)
    {
        if (testMarkupEnabled && entry is MerchantRelicEntry { Model: RoseSalt })
            __result *= TestMarkupMultiplier;
    }

    private static (RunState Run, Player Player) CreateRun(string seed)
    {
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var run = RunState.CreateForTest(players: [player], acts: [ModelDb.Act<Overgrowth>(), ModelDb.Act<Hive>()], seed: seed);
        RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService());
        LocalContext.NetId = player.NetId;
        return (run, player);
    }

    private static (RunState Run, Player P1, Player P2) CreateTwoPlayerRun(string seed)
    {
        var p1 = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var p2 = Player.CreateForNewRun(ModelDb.Character<Silent>(), UnlockState.all, 2);
        var run = RunState.CreateForTest(players: [p1, p2], acts: [ModelDb.Act<Overgrowth>(), ModelDb.Act<Hive>()], seed: seed);
        RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService());
        LocalContext.NetId = p1.NetId;
        return (run, p1, p2);
    }

    private static MerchantInventory GetInventory(MerchantRoom room, Player player) =>
        RoseSaltShopProtocol.GetInventories(room).Single(inventory => inventory.Player.NetId == player.NetId);

    private static Task<bool> PurchaseUnsynced(MerchantEntry entry, MerchantInventory inventory) =>
#if STS2_PUBLIC
        entry.OnTryPurchaseWrapper(inventory);
#else
        entry.OnTryPurchaseUnsynchronized(inventory);
#endif

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }
}
