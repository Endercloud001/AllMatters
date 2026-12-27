using System.Collections;
using System.Reflection;
using System.Text.Json;
using AllMatters.Jigsaw;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Validation;
using MegaCrit.Sts2.Core.TestSupport;
using MegaCrit.Sts2.Core.Unlocks;

internal static class JigsawGraveyardRestTests
{
    private const string LampOilTypeName = "Graveyard.Core.Items.GyGravekeepersLampOil";
    private const string LastFireHooksType = "Graveyard.Core.Events.GyLastFireHooks";
    private static readonly JsonSerializerOptions CompleteJson = new() { IncludeFields = true };
    private static readonly FieldInfo SubscribersField =
        typeof(ModHelper).GetField("_runHookSubscribers", BindingFlags.Static | BindingFlags.NonPublic)!;

    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        if (System.Environment.GetEnvironmentVariable("ALLMATTERS_GRAVEYARD_DLL") is not { Length: > 0 } path)
            yield break;
        yield return (
            "Jigsaw hunting Graveyard rest real four services enforce soul thresholds and effects",
            () => Services(path));
        yield return (
            "Jigsaw hunting Graveyard rest real native Smith and unrelated GY option stay closed",
            () => Boundaries(path));
        yield return (
            "Jigsaw hunting Graveyard rest real two-player free service keeps legal choices and completion pending",
            () => TwoPlayers(path));
    }

    private static void Require(bool value, string reason) => NativeEventTests.Check(value, reason);
    private static void Ok(JigsawResult result) => Require(result.Success, result.Reason);
    private static bool SkipIo() => false;

    private static async Task Services(string path)
    {
        await WithRest(path, [1UL], null, async rest =>
        {
            var player = rest.Players[0];
            var id = player.NetId;
            rest.Reset();
            rest.RecordMonster(rest.MonsterIds[0]);
            rest.RecordMonster(rest.MonsterIds[1]);
            rest.SetHp(player, 30);
            rest.SetSouls(player, 5);
            rest.SetLedger(player, 1m);
            rest.Sync.BeginRestSite();
            var generated = rest.Options(player);
            RestSiteOption? Real(Type type) => generated.FirstOrDefault(option => option.GetType() == type);
            var ledger = Real(rest.Gy.LedgerType);
            var soulHeal = Real(rest.Gy.SoulHealType);
            var soulSmith = Real(rest.Gy.SoulSmithType);
            var exorcise = generated.Where(option => option.GetType() == rest.Gy.ExorciseType).ToArray();
            Require(ledger != null && soulHeal != null && soulSmith != null && exorcise.Length == 2 &&
                exorcise[0].IsEnabled && exorcise[1].IsEnabled &&
                rest.Gy.Monster(exorcise[0]) == rest.MonsterIds[1] &&
                rest.Gy.Monster(exorcise[1]) == rest.MonsterIds[0] &&
                new[] { ledger!, soulHeal!, soulSmith! }.Concat(exorcise)
                    .All(option => JigsawHuntingServices.AllowedRest(option) && rest.Gy.IsService(option)),
                "The hunted Graveyard last fire generates the four real GyLastFire service models and both Exorcise slots; all are admitted by exact type.");
            Require(ledger!.IsEnabled && soulHeal!.IsEnabled && soulSmith!.IsEnabled,
                "Ledger +1, five souls, missing HP, upgradable cards and two register kinds enable the real four services.");
            var nativeSmith = generated.OfType<SmithRestSiteOption>().Single();
            Require(nativeSmith.IsEnabled && !JigsawHuntingServices.AllowedRest(nativeSmith),
                "The real native Smith is generated and enabled by the deck but remains outside the hunting allow-list.");

            // Ledger settle: Oil grant, disabled greyed copy and no second settlement.
            rest.Reset();
            rest.SetHp(player, 0);
            rest.SetSouls(player, 0);
            rest.SetLedger(player, 2m);
            rest.Sync.BeginRestSite();
            Require(rest.Gy.Projected(player) == "Oil" && rest.Gy.Settled(player) == null,
                "Two ledger points project the native Oil outcome before settlement.");
            var settle = rest.Find(player, rest.Gy.LedgerType);
            Require(settle != null && settle.IsEnabled && JigsawHuntingServices.AllowedRest(settle) &&
                JigsawHuntingServices.RestChoicesRemain(player),
                "An unsettled last fire with two ledger points keeps the real Ledger Settle service as the legal option.");
            int oilBefore = rest.LampOilCount(player);
            int ledgerHistory = rest.HistoryCount(player);
            Require(await rest.ChooseLocal(rest.IndexOf(player, rest.Gy.LedgerType)),
                "The real local sender settles the eligible ledger.");
            Require(rest.Gy.Settled(player) == "Oil" && rest.Gy.Projected(player) == "Oil" &&
                rest.LampOilCount(player) == oilBefore + 1 && rest.HistoryCount(player) == ledgerHistory + 1 &&
                rest.Choices(player)[^1] == "GY_LEDGER_SETTLE",
                "Real Ledger Settle records Oil, grants exactly one native Graveyard lamp oil relic and appends the option id.");
            var greyedSettle = rest.Find(player, rest.Gy.LedgerType);
            Require(greyedSettle != null && !greyedSettle.IsEnabled && JigsawHuntingServices.AllowedRest(greyedSettle) &&
                rest.Options(player).OfType<HealRestSiteOption>().Single().IsEnabled &&
                JigsawHuntingServices.RestChoicesRemain(player) &&
                !JigsawNativeExploration.NativeFlowFinished(rest.Session, id),
                "The settled ledger is disabled, but native Heal remains available and prevents early completion.");
            Require(!await greyedSettle!.OnSelect() && rest.LampOilCount(player) == oilBefore + 1 &&
                rest.Gy.Settled(player) == "Oil",
                "A settled real Graveyard option cannot settle or grant its relic a second time.");
            Require(!await rest.Choose(player, rest.IndexOf(player, rest.Gy.LedgerType)) &&
                rest.LampOilCount(player) == oilBefore + 1 && rest.HistoryCount(player) == ledgerHistory + 1,
                "The native receiver rejects the disabled settled option without extra history or reward.");

            // Soul heal: below three souls and full HP are disabled; three souls heal ten.
            rest.Reset();
            rest.SetHp(player, 30);
            rest.SetSouls(player, 2);
            rest.SetLedger(player, 0m);
            rest.Sync.BeginRestSite();
            var heal = rest.Find(player, rest.Gy.SoulHealType);
            Require(heal != null && !heal.IsEnabled && JigsawHuntingServices.AllowedRest(heal),
                "Soul Heal stays whitelisted but is disabled below three souls.");
            int hp = player.Creature.CurrentHp;
            int healHistory = rest.HistoryCount(player);
            Require(!await rest.Choose(player, rest.IndexOf(player, rest.Gy.SoulHealType)) &&
                player.Creature.CurrentHp == hp && rest.Gy.Souls(player) == 2 &&
                rest.HistoryCount(player) == healHistory && rest.Sync.GetChosenOptionIndex(id) == null,
                "The native receiver rejects real Soul Heal below three souls before healing, spending or writing history.");
            rest.SetSouls(player, 3);
            rest.SetHp(player, 0);
            rest.Sync.BeginRestSite();
            heal = rest.Find(player, rest.Gy.SoulHealType);
            Require(heal != null && !heal.IsEnabled && rest.Gy.Souls(player) == 3,
                "Soul Heal is disabled at full HP even with enough souls.");
            int fullHp = player.Creature.CurrentHp;
            Require(!await rest.Choose(player, rest.IndexOf(player, rest.Gy.SoulHealType)) &&
                player.Creature.CurrentHp == fullHp && rest.Gy.Souls(player) == 3 &&
                rest.HistoryCount(player) == healHistory,
                "Full HP rejects real Soul Heal without spending souls or writing history.");
            rest.SetHp(player, 30);
            rest.Sync.BeginRestSite();
            heal = rest.Find(player, rest.Gy.SoulHealType);
            int beforeHealHp = player.Creature.CurrentHp;
            Require(heal != null && heal.IsEnabled && beforeHealHp < player.Creature.MaxHp,
                "Missing HP with three souls enables real Soul Heal.");
            Require(await rest.ChooseLocal(rest.IndexOf(player, rest.Gy.SoulHealType)) &&
                rest.Gy.Souls(player) == 0 &&
                player.Creature.CurrentHp == Math.Min(player.Creature.MaxHp, beforeHealHp + 10) &&
                rest.HistoryCount(player) == healHistory + 1 && rest.Choices(player)[^1] == "GY_SOUL_HEAL",
                "Real Soul Heal spends three souls, heals ten HP and records the Graveyard option id.");
            Require(rest.Find(player, rest.Gy.SoulHealType) is { IsEnabled: false } &&
                JigsawHuntingServices.RestChoicesRemain(player),
                "After healing, the greyed Soul Heal copy cannot be reused while a native Heal remains a legal hunted choice.");

            // Soul smith: below five souls never opens selection; five souls upgrades exactly the selected card.
            rest.Reset();
            rest.SetHp(player, 0);
            rest.SetSouls(player, 4);
            rest.SetLedger(player, 0m);
            rest.Sync.BeginRestSite();
            var smith = rest.Find(player, rest.Gy.SoulSmithType);
            Require(smith != null && !smith.IsEnabled && JigsawHuntingServices.AllowedRest(smith),
                "Soul Smith stays whitelisted but is disabled below five souls.");
            var upgradable = player.Deck.Cards.First(card => card.IsUpgradable);
            var rejectedPick = new RecordingSelector(upgradable);
            int upgradedBefore = player.Deck.Cards.Count(card => card.IsUpgraded);
            int smithHistory = rest.HistoryCount(player);
            using (HeadlessNativeApi.UseSelector(player.RunState, rejectedPick))
            {
                Require(!await rest.Choose(player, rest.IndexOf(player, rest.Gy.SoulSmithType)) &&
                    rejectedPick.Calls == 0 && rest.Gy.Souls(player) == 4 &&
                    player.Deck.Cards.Count(card => card.IsUpgraded) == upgradedBefore &&
                    rest.HistoryCount(player) == smithHistory,
                    "The native receiver rejects real Soul Smith below five souls without opening card selection, spending or upgrading.");
            }
            rest.SetSouls(player, 5);
            rest.Sync.BeginRestSite();
            smith = rest.Find(player, rest.Gy.SoulSmithType);
            upgradable = player.Deck.Cards.First(card => card.IsUpgradable);
            var acceptedPick = new RecordingSelector(upgradable);
            Require(smith != null && smith.IsEnabled,
                "Five souls and an upgradable deck enable real Soul Smith.");
            using (HeadlessNativeApi.UseSelector(player.RunState, acceptedPick))
            {
                Require(await rest.ChooseLocal(rest.IndexOf(player, rest.Gy.SoulSmithType)) &&
                    acceptedPick.Calls == 1 && rest.Gy.Souls(player) == 0 && upgradable.IsUpgraded &&
                    player.Deck.Cards.Count(card => card.IsUpgraded) == upgradedBefore + 1 &&
                    rest.HistoryCount(player) == smithHistory + 1 && rest.Choices(player)[^1] == "GY_SOUL_SMITH",
                    "Real Soul Smith uses native upgrade selection, spends five souls, upgrades exactly the chosen card and records history.");
            }
            Require(rest.Find(player, rest.Gy.SoulSmithType) is { IsEnabled: false },
                "After forging, the greyed Soul Smith copy is disabled.");

            // Exorcise: below two souls is rejected, ledger makes it free once, then the second slot costs two souls.
            rest.Reset();
            rest.SetHp(player, 0);
            rest.SetSouls(player, 1);
            rest.SetLedger(player, 0m);
            rest.RecordMonster(rest.MonsterIds[0]);
            rest.RecordMonster(rest.MonsterIds[1]);
            rest.Sync.BeginRestSite();
            var exorciseOptions = rest.Options(player).Where(option => option.GetType() == rest.Gy.ExorciseType).ToArray();
            Require(exorciseOptions.Length == 2 &&
                rest.Gy.Monster(exorciseOptions[0]) == rest.MonsterIds[1] &&
                rest.Gy.Monster(exorciseOptions[1]) == rest.MonsterIds[0] &&
                exorciseOptions.All(option => !option.IsEnabled && JigsawHuntingServices.AllowedRest(option)),
                "Exorcise slots list the latest two register kinds and stay disabled below two souls without ledger.");
            int exorciseHistory = rest.HistoryCount(player);
            Require(!await rest.Choose(player, rest.IndexOf(player, rest.Gy.ExorciseType)) &&
                rest.Gy.Exorcised(player) == 0 && rest.Gy.Souls(player) == 1 &&
                rest.Register(player).SequenceEqual(new[] { rest.MonsterIds[0], rest.MonsterIds[1] }) &&
                rest.HistoryCount(player) == exorciseHistory,
                "The native receiver rejects paid real Exorcise below two souls without banishing, spending or writing history.");
            rest.SetLedger(player, 1m);
            var freeExorcise = rest.Options(player).Where(option => option.GetType() == rest.Gy.ExorciseType).ToArray();
            Require(freeExorcise.Length == 2 && freeExorcise.All(option => option.IsEnabled),
                "With one ledger point and no prior exorcise both listed real exorcises become free.");
            Require(await rest.ChooseLocal(rest.IndexOf(player, rest.Gy.ExorciseType)) &&
                rest.Gy.Exorcised(player) == 1 && rest.Gy.Souls(player) == 1 &&
                rest.Gy.Settled(player) == null &&
                rest.Register(player).SequenceEqual(new[] { rest.MonsterIds[0] }) &&
                rest.Choices(player)[^1] == "GY_EXORCISE_0",
                "Free real Exorcise removes only the latest registered kind and records the slot id without spending souls.");
            var remainingExorcise = rest.Options(player).Where(option => option.GetType() == rest.Gy.ExorciseType).ToArray();
            Require(remainingExorcise.All(option => !option.IsEnabled) &&
                remainingExorcise.Any(option => rest.Gy.Monster(option) == rest.MonsterIds[0]) &&
                !await rest.Choose(player, rest.IndexOf(player, rest.Gy.ExorciseType)) &&
                rest.Gy.Exorcised(player) == 1 && rest.Gy.Souls(player) == 1 &&
                rest.Register(player).SequenceEqual(new[] { rest.MonsterIds[0] }),
                "After the free Exorcise, the remaining slot costs two souls and rejects below the threshold.");
            rest.Reset();
            rest.SetHp(player, 0);
            rest.SetSouls(player, 2);
            rest.SetLedger(player, 0m);
            rest.RecordMonster(rest.MonsterIds[0]);
            rest.RecordMonster(rest.MonsterIds[1]);
            rest.Sync.BeginRestSite();
            var paidExorcise = rest.Options(player).Where(option => option.GetType() == rest.Gy.ExorciseType).ToArray();
            Require(paidExorcise.Length == 2 && paidExorcise.All(option => option.IsEnabled && JigsawHuntingServices.AllowedRest(option)),
                "Two souls enable paid real Exorcise below the free ledger threshold.");
            int paidHistory = rest.HistoryCount(player);
            Require(await rest.ChooseLocal(rest.IndexOf(player, rest.Gy.ExorciseType)) &&
                rest.Gy.Souls(player) == 0 && rest.Gy.Exorcised(player) == 1 &&
                rest.Register(player).SequenceEqual(new[] { rest.MonsterIds[0] }) &&
                rest.HistoryCount(player) == paidHistory + 1 && rest.Choices(player)[^1] == "GY_EXORCISE_0",
                "Paid real Exorcise spends two souls, banishes the latest kind and increments the exorcise count.");
            Require(rest.Find(player, rest.Gy.ExorciseType) is { IsEnabled: false } &&
                !await rest.Choose(player, rest.IndexOf(player, rest.Gy.ExorciseType)) &&
                rest.Gy.Exorcised(player) == 1 && rest.Gy.Souls(player) == 0,
                "After paid Exorcise the remaining slot is ineligible and rejected.");
        });
    }

    private static async Task Boundaries(string path)
    {
        await WithRest(path, [1UL], null, async rest =>
        {
            var player = rest.Players[0];
            rest.Reset();
            rest.SetHp(player, 20);
            rest.SetSouls(player, 3);
            rest.SetLedger(player, 1m);
            rest.RecordMonster(rest.MonsterIds[0]);
            rest.RecordMonster(rest.MonsterIds[1]);
            rest.Sync.BeginRestSite();
            var options = rest.Options(player);
            var realServices = options.Where(option => rest.Gy.IsService(option)).ToArray();
            Require(realServices.Length == 5 && realServices.All(JigsawHuntingServices.AllowedRest) &&
                options.Any(option => option is HealRestSiteOption && JigsawHuntingServices.AllowedRest(option)) &&
                !options.Any(option => option is MendRestSiteOption),
                "The four real Graveyard services (two Exorcise slots) and native Heal are the exact hunted rest allow-list without inventing Mend.");
            var smith = options.OfType<SmithRestSiteOption>().Single();
            Require(smith.IsEnabled && !JigsawHuntingServices.AllowedRest(smith) &&
                !JigsawHuntingServices.AllowedGraveyardRest(smith),
                "The real native Smith is enabled by deck state but remains outside the hunting allow-list.");
            int upgraded = player.Deck.Cards.Count(card => card.IsUpgraded);
            int history = rest.HistoryCount(player);
            Require(!await rest.Choose(player, rest.IndexOf(player, typeof(SmithRestSiteOption))) &&
                player.Deck.Cards.Count(card => card.IsUpgraded) == upgraded &&
                rest.HistoryCount(player) == history && rest.Sync.GetChosenOptionIndex(player.NetId) == null,
                "The native receiver rejects the real native Smith before opening upgrade selection or side effects.");
            var unrelated = new UnrelatedOption(player);
            options.Add(unrelated);
            Require(!JigsawHuntingServices.AllowedRest(unrelated) &&
                !JigsawHuntingServices.AllowedGraveyardRest(unrelated),
                "A genuine GY_ option outside the four exact types is never admitted by the hunting allow-list.");
            Require(!await rest.Choose(player, options.Count - 1) && unrelated.Executions == 0 &&
                rest.HistoryCount(player) == history && options.Contains(unrelated),
                "The native receiver rejects the unrelated GY_ option before execution, history and list mutation.");
            options.RemoveAll(option => !ReferenceEquals(option, unrelated));
            Require(unrelated.IsEnabled && !JigsawHuntingServices.RestChoicesRemain(player),
                "RestChoicesRemain ignores an enabled GY_ option that is not one of the four whitelisted types.");
        });
    }

    private static async Task TwoPlayers(string path)
    {
        // #118 already proves settled detours gain no second reward; this slice proves the real
        // four services remain available and that one player's free service never completes the other.
        await WithRest(path, [1UL, 2UL], rest =>
        {
            foreach (var player in rest.Players)
            {
                rest.SetHp(player, 30);
                rest.SetSouls(player, 5);
                rest.SetLedger(player, 1m);
            }
            rest.RecordMonster(rest.MonsterIds[0]);
            rest.RecordMonster(rest.MonsterIds[1]);
        }, async rest =>
        {
            var first = rest.Players[0];
            var second = rest.Players[1];
            var sync = rest.Sync;
            Require(JigsawHuntingServices.RestBlocked(first) && JigsawHuntingServices.RestBlocked(second) &&
                JigsawHuntingServices.RestChoicesRemain(first) && JigsawHuntingServices.RestChoicesRemain(second),
                "Both real hunted players begin with legal Graveyard services at the direct fire.");
            Require(!JigsawNativeExploration.NativeFlowFinished(rest.Session, first.NetId) &&
                !JigsawNativeExploration.NativeFlowFinished(rest.Session, second.NetId),
                "Neither two-player rest flow is complete before anyone chooses.");
#if !STS2_PUBLIC
            Task allCompleted = sync.AfterAllRestSitesCompleted();
            Require(!allCompleted.IsCompleted, "The beta all-role rest completion starts pending.");
#endif
            var firstExorcise = rest.Options(first).First(option => option.GetType() == rest.Gy.ExorciseType);
            Require(firstExorcise.IsEnabled && rest.Gy.Monster(firstExorcise) == rest.MonsterIds[1],
                "Player one's free real Exorcise option targets the latest registered kind.");
            var secondSnapshot = rest.OptionSnapshot(second);
            Require(await rest.ChooseLocal(rest.Options(first).IndexOf(firstExorcise)) &&
                sync.GetChosenOptionIndex(first.NetId) != null && rest.Gy.Exorcised(first) == 1 &&
                rest.Gy.Souls(first) == 5 && !rest.Register(first).Contains(rest.MonsterIds[1]) &&
                rest.Choices(first)[^1] == "GY_EXORCISE_0",
                "Player one's free real Exorcise banishes the latest monster and records history without spending souls.");
            Require(JigsawHuntingServices.RestChoicesRemain(first) &&
                !JigsawNativeExploration.NativeFlowFinished(rest.Session, first.NetId) &&
                !JigsawNativeExploration.MarkLocalExit(rest.Session, canTravel: true),
                "Player one still has legal services after the free choice and cannot finish or leave early.");
            Require(rest.OptionSnapshot(second).SequenceEqual(secondSnapshot) &&
                JigsawHuntingServices.RestChoicesRemain(second) &&
                !JigsawNativeExploration.NativeFlowFinished(rest.Session, second.NetId),
                "Player two's real options remain unchanged and unfinished after player one's free choice.");
#if !STS2_PUBLIC
            Require(!allCompleted.IsCompleted,
                "The beta all-role completion stays pending after one free player choice while the other still has legal options.");
#endif
            int secondExorciseIndex = rest.Options(second).FindIndex(option => option.GetType() == rest.Gy.ExorciseType);
            Require(await rest.Choose(second, secondExorciseIndex) && rest.Gy.Exorcised(second) == 1 &&
                rest.Gy.Souls(second) == 5 && !rest.Register(second).Contains(rest.MonsterIds[1]) &&
                rest.Choices(second)[^1] == "GY_EXORCISE_0" &&
                JigsawHuntingServices.RestChoicesRemain(second) &&
                !JigsawNativeExploration.NativeFlowFinished(rest.Session, second.NetId),
                "Player two independently uses their own free real Exorcise and still has legal services.");
            Require(JigsawHuntingServices.RestChoicesRemain(first) && rest.Gy.Souls(first) == 5 &&
                rest.Gy.Exorcised(first) == 1,
                "Player two's free choice leaves player one's state and remaining legal services intact.");
            Require(await rest.ChooseLocal(rest.IndexOf(first, rest.Gy.SoulHealType)) &&
                rest.Gy.Souls(first) == 2 && JigsawHuntingServices.RestChoicesRemain(first) &&
                !JigsawNativeExploration.NativeFlowFinished(rest.Session, first.NetId),
                "Player one's next real Soul Heal leaves legal choices and keeps the flow unfinished.");
            Require(await rest.ChooseLocal(rest.IndexOf(first, rest.Gy.LedgerType)) &&
                rest.Gy.Settled(first) == "Quiet" && rest.LampOilCount(first) == 0 &&
                JigsawHuntingServices.RestChoicesRemain(first) &&
                !JigsawNativeExploration.NativeFlowFinished(rest.Session, first.NetId),
                "Player one settles a quiet real ledger without a lamp oil and still has legal services.");
            var paidExorcise = rest.Options(first).First(option =>
                option.GetType() == rest.Gy.ExorciseType && option.IsEnabled);
            Require(rest.Gy.Monster(paidExorcise) == rest.MonsterIds[0] && rest.Gy.Souls(first) == 2,
                "The remaining Exorcise becomes paid but stays legal with two souls.");
            Require(await rest.ChooseLocal(rest.Options(first).IndexOf(paidExorcise)) &&
                rest.Gy.Souls(first) == 0 && rest.Gy.Exorcised(first) == 2 &&
                !rest.Register(first).Contains(rest.MonsterIds[0]) &&
                JigsawHuntingServices.RestChoicesRemain(first) &&
                !JigsawNativeExploration.NativeFlowFinished(rest.Session, first.NetId),
                "Player one pays for the second Exorcise and still has a legal native Heal.");
            var firstHeal = rest.Options(first).OfType<HealRestSiteOption>().SingleOrDefault();
            Require(firstHeal != null && firstHeal.IsEnabled,
                "The real native Heal remains available to the hunted player.");
            int firstHp = first.Creature.CurrentHp;
            Require(await rest.ChooseLocal(rest.Options(first).IndexOf(firstHeal!)) &&
                first.Creature.CurrentHp > firstHp && !JigsawHuntingServices.RestChoicesRemain(first) &&
                JigsawNativeExploration.NativeFlowFinished(rest.Session, first.NetId) &&
                JigsawNativeExploration.MarkLocalExit(rest.Session, canTravel: true),
                "Player one's native Heal exhausts their legal choices, completes only their flow and permits a local exit.");
            Require(JigsawHuntingServices.RestChoicesRemain(second) &&
                !JigsawNativeExploration.NativeFlowFinished(rest.Session, second.NetId),
                "Player two still has legal services and an unfinished flow after player one finishes and leaves.");
#if !STS2_PUBLIC
            Require(!allCompleted.IsCompleted,
                "The beta all-role completion remains pending after player one finishes while player two still has legal options.");
#endif
            Require(await rest.Choose(second, rest.IndexOf(second, rest.Gy.SoulHealType)) &&
                rest.Gy.Souls(second) == 2 && JigsawHuntingServices.RestChoicesRemain(second) &&
                !JigsawNativeExploration.NativeFlowFinished(rest.Session, second.NetId),
                "Player two continues with real Soul Heal after player one finished and still has legal choices.");
            Require(await rest.Choose(second, rest.IndexOf(second, rest.Gy.LedgerType)) &&
                rest.Gy.Settled(second) == "Quiet",
                "Player two settles their own independent quiet ledger.");
            var secondHeal = rest.Options(second).OfType<HealRestSiteOption>().SingleOrDefault();
            Require(secondHeal != null && secondHeal.IsEnabled &&
                await rest.Choose(second, rest.Options(second).IndexOf(secondHeal!)),
                "Player two's native Heal completes their remaining legal services.");
            Require(!JigsawHuntingServices.RestChoicesRemain(second) &&
                JigsawNativeExploration.NativeFlowFinished(rest.Session, second.NetId) &&
                rest.Options(first).Count == 0 && rest.Options(second).Count == 0,
                "Both players finish only after each exhausts their own legal services through the real native Heal clear.");
        });
    }

    private static async Task WithRest(string path, ulong[] ids, Action<RestContext>? prepare, Func<RestContext, Task> test)
    {
        using var graveyard = JigsawHuntingGraveyardTests.GraveyardScope.Load(path);
        using var extra = InjectModels(graveyard.Assembly, LampOilTypeName);
        using var atlases = HeadlessTestSetup.LoadAtlases("card_atlas", "relic_atlas", "ui_atlas", "compressed");
        using var events = HeadlessCombatInProgress.EnterEvent();
        var previousProgress = SaveManager.Instance.Progress;
        var profileNode = JsonSerializer.SerializeToNode(previousProgress.ToSerializable(), CompleteJson)!;
        var host = new Harmony("AllMatters.Tests.GraveyardRest");
        var viewport = ((SceneTree)Engine.GetMainLoop()).Root;
        var previousSize = viewport.Size;
        var previousScale = viewport.ContentScaleSize;
        var previousNetId = LocalContext.NetId;
        var subscribers = (IList)SubscribersField.GetValue(null)!;
        var subscribersBefore = subscribers.Cast<object>().ToArray();
        var hooksType = graveyard.Type(LastFireHooksType);
        var subscribe = hooksType.GetMethod("Subscribe", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        var selfField = hooksType.GetField("_self", BindingFlags.Static | BindingFlags.NonPublic)!;
        var runField = hooksType.GetField("_run", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previousSelf = selfField.GetValue(null);
        var previousRun = runField.GetValue(null);
        var forceField = graveyard.Type("Graveyard.Core.Events.GyLastFire")
            .GetField("ForceExorcise", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        var previousForce = forceField.GetValue(null);
        NetHostGameService? server = null;
        NetClientGameService? client = null;
        try
        {
            var profileData = JsonSerializer.Deserialize<SerializableProgress>(profileNode.ToJsonString(), CompleteJson)!;
            var progressContext = new DeserializationContext();
            SaveManager.Instance.Progress = ProgressState.FromSerializable(profileData, progressContext);
            Require(!progressContext.Errors.Any(), "The isolated native progress profile deserializes cleanly.");
            host.Patch(AccessTools.Method(typeof(SaveManager), nameof(SaveManager.SaveProgressFile)),
                prefix: new HarmonyMethod(typeof(JigsawGraveyardRestTests), nameof(SkipIo)));
            host.Patch(AccessTools.Method(typeof(MegaCrit.Sts2.Core.Nodes.NGame), "SetScreenShakeTarget"),
                prefix: new HarmonyMethod(typeof(JigsawGraveyardRestTests), nameof(SkipIo)));
            viewport.Size = viewport.ContentScaleSize = new Vector2I(1920, 1080);
            Activator.CreateInstance(hooksType);
            var subscribeMod = typeof(ModHelper).GetMethod("SubscribeForRunStateHooks", BindingFlags.Public | BindingFlags.Static)!;
            subscribeMod.Invoke(null,
                ["Graveyard.LastFire", subscribe.CreateDelegate(subscribeMod.GetParameters()[1].ParameterType)]);
            forceField.SetValue(null, true);
            var gy = new GyApi(graveyard.Assembly);
            var players = ids.Select(id => Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, id)).ToArray();
            var native = RunState.CreateForTest(players, acts: [graveyard.Act], seed: "GRAVEYARD_REST_119");
            if (ids.Length > 1) (server, client) = await JigsawHuntingGraveyardTests.ConnectOwners();
            RunManager.Instance.SetUpTest(native, server is null ? new NetSingleplayerGameService() : server);
            RunManager.Instance.CombatReplayWriter.IsEnabled = false;
            LocalContext.NetId = ids[0];
            var soulState = gy.Ensure(native);
            native.AppendToMapPointHistory(MapPointType.Ancient, RoomType.Event, null);
            var map = HuntedRestMap(ids, out _);
            JigsawCheckpoint.Capture(native, map);
            JigsawNativeSession.Restore(native);
            var session = JigsawNativeSession.Current!;
            await JigsawHuntingNative.SynchronizeMasks(session);
            var monsterIds = new[]
            {
                ModelDb.GetId(graveyard.Type("Graveyard.Core.Monsters.GyBoneCrow")).Entry,
                ModelDb.GetId(graveyard.Type("Graveyard.Core.Monsters.GyPaperDoll")).Entry
            };
            var rest = new RestContext(native, session, gy, soulState, players,
                RunManager.Instance.RestSiteSynchronizer, monsterIds);
            prepare?.Invoke(rest);
            await RunManager.Instance.EnterRoom(new RestSiteRoom());
            Require(native.CurrentRoom is RestSiteRoom && native.CurrentRoomCount == 1 &&
                session.Map!.CurrentNode != null && session.Map.CurrentRoomHunted &&
                players.All(JigsawHuntingServices.RestBlocked),
                "The real Graveyard direct fire enters as a hunted rest room with the expected live session.");
            await test(rest);
        }
        finally
        {
            try
            {
                if (RunManager.Instance.DebugOnlyGetState() != null) RunManager.Instance.CleanUp(false);
            }
            finally
            {
                if (client?.IsConnected == true) client.Disconnect(NetError.Quit);
                if (server?.IsConnected == true) server.Disconnect(NetError.Quit);
                subscribers.Clear();
                foreach (object item in subscribersBefore) subscribers.Add(item);
                selfField.SetValue(null, previousSelf);
                runField.SetValue(null, previousRun);
                forceField.SetValue(null, previousForce);
                SaveManager.Instance.Progress = previousProgress;
                LocalContext.NetId = previousNetId;
                host.UnpatchAll(host.Id);
                viewport.Size = previousSize;
                viewport.ContentScaleSize = previousScale;
            }
        }
    }

    private static JigsawRun HuntedRestMap(ulong[] players, out int restNode)
    {
        var map = JigsawRun.CreateForAct(JigsawSettlement.Graveyard, 75, 15, false, players);
        foreach (ulong player in players) Ok(map.ChooseEnd(player, EndChoice.Automatic));
        Ok(map.FinishAutomatic(map.AutomaticOperation!, JigsawAutomatic.Solve(map, 0)));
        foreach (ulong player in players) Ok(map.CompleteAncient(player));
        foreach (ulong player in players) Ok(map.Continue(player));
        var directRest = map.DirectRest();
        Require(directRest != null,
            "The real Graveyard settlement pool provides a directly connected last fire.");
        restNode = directRest!.Value;
        var previous = new Dictionary<int, int> { [0] = -1 };
        var pending = new Queue<int>();
        pending.Enqueue(0);
        while (pending.TryDequeue(out int current))
        {
            foreach (var edge in map.Edges.Where(edge => edge.Touches(current)))
            {
                int next = edge.First == current ? edge.Second : edge.First;
                var node = map.Nodes.Single(candidate => candidate.Id == next);
                if (next != restNode && node.Room is (JigsawRoom.Boss or JigsawRoom.SecondBoss))
                    continue;
                if (previous.TryAdd(next, current))
                    pending.Enqueue(next);
            }
        }
        Require(previous.ContainsKey(restNode),
            "The real Graveyard direct fire is reachable from Ancient without crossing a Boss.");
        var path = new List<int>();
        for (int node = restNode; node != 0; node = previous[node])
            path.Add(node);
        path.Reverse();
        Require(path.Count >= 2 && path[^1] == restNode,
            "The hunted direct fire is reachable through an intermediate room.");
        Ok(map.SetRemainingSteps(path.Count - 1));
        foreach (int node in path.Take(path.Count - 1))
        {
            var entry = map.BeginEnter(node) ?? throw new InvalidOperationException("Each intermediate room must be reachable.");
            Ok(map.ConfirmEnter(entry.Id));
            Ok(map.CompleteRoom(entry.Id));
        }
        var rest = map.BeginEnter(restNode)!;
        Ok(map.ConfirmEnter(rest.Id));
        Require(map.CurrentNode == restNode && map.CurrentRoomHunted && map.AtSettlementRest,
            "The real direct-fire node is entered while hunting is active.");
        return map;
    }

    private static IDisposable InjectModels(Assembly assembly, params string[] names)
    {
        var injected = new List<Type>();
        foreach (string name in names)
        {
            var type = assembly.GetType(name, throwOnError: true)!;
            if (ModelDb.Contains(type))
                continue;
            ModelDb.Inject(type);
            injected.Add(type);
        }
        return new ModelScope(injected);
    }

    private sealed class ModelScope(List<Type> types) : IDisposable
    {
        public void Dispose()
        {
            foreach (var type in types)
                ModelDb.Remove(type);
        }
    }

    private sealed class GyApi
    {
        private readonly Type soulStateType;
        private readonly MethodInfo ensure;
        private readonly MethodInfo count;
        private readonly MethodInfo refresh;
        private readonly MethodInfo add;
        private readonly MethodInfo settled;
        private readonly MethodInfo projected;
        private readonly MethodInfo exorcised;
        private readonly MethodInfo addLedger;
        private readonly MethodInfo ledgerHalves;
        private readonly MethodInfo register;
        private readonly MethodInfo recordKill;
        private readonly PropertyInfo monster;
        private readonly PropertyInfo[] stateProperties;
        internal readonly Type LedgerType;
        internal readonly Type SoulHealType;
        internal readonly Type SoulSmithType;
        internal readonly Type ExorciseType;

        internal GyApi(Assembly assembly)
        {
            Type T(string name) => assembly.GetType(name, throwOnError: true)!;
            var lastFire = T("Graveyard.Core.Events.GyLastFire");
            var souls = T("Graveyard.Core.Souls.GraveyardSouls");
            soulStateType = T("Graveyard.Core.Souls.GraveyardSoulState");
            var runState = T("Graveyard.Core.Events.GyRunState");
            LedgerType = T("Graveyard.Core.Events.GyLedgerSettleRestSiteOption");
            SoulHealType = T("Graveyard.Core.Events.GySoulHealRestSiteOption");
            SoulSmithType = T("Graveyard.Core.Events.GySoulSmithRestSiteOption");
            ExorciseType = T("Graveyard.Core.Events.GyExorciseRestSiteOption");
            ensure = Method(souls, "Ensure", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static, typeof(RunState));
            count = Method(souls, "Count", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static, typeof(Player));
            refresh = Method(souls, "RefreshCounters", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static, typeof(IRunState));
            add = Method(soulStateType, "Add", BindingFlags.NonPublic | BindingFlags.Instance, typeof(ulong), typeof(int));
            settled = Method(lastFire, "Settled", BindingFlags.Public | BindingFlags.Static, typeof(Player));
            projected = Method(lastFire, "Projected", BindingFlags.Public | BindingFlags.Static, typeof(Player));
            exorcised = Method(lastFire, "Exorcised", BindingFlags.Public | BindingFlags.Static, typeof(Player));
            addLedger = Method(runState, "AddLedger", BindingFlags.Public | BindingFlags.Static, typeof(Player), typeof(int));
            ledgerHalves = Method(runState, "LedgerHalves", BindingFlags.Public | BindingFlags.Static, typeof(Player));
            register = Method(runState, "Register", BindingFlags.Public | BindingFlags.Static, typeof(Player));
            recordKill = Method(runState, "RecordKill", BindingFlags.NonPublic | BindingFlags.Static, typeof(RunState), typeof(string));
            monster = ExorciseType.GetProperty("Monster", BindingFlags.Public | BindingFlags.Instance)!;
            stateProperties =
            new[]
            {
                "GraveyardSettled", "GraveyardExorcised", "GraveyardRequiem", "GraveyardRegister",
                "GraveyardBanished", "GraveyardSoulCounts"
            }.Select(name => soulStateType.GetProperty(name, BindingFlags.Public | BindingFlags.Instance)!).ToArray();
        }

        private static MethodInfo Method(Type type, string name, BindingFlags flags, params Type[] args) =>
            type.GetMethod(name, flags, null, args, null)
            ?? throw new MissingMethodException(type.FullName, name);

        internal object Ensure(RunState run) => ensure.Invoke(null, [run])!;
        internal void Refresh(RunState run) { refresh.Invoke(null, [run]); }
        internal void Reset(object state)
        {
            foreach (var property in stateProperties)
                property.SetValue(state, "");
        }
        internal int Souls(Player player) => (int)count.Invoke(null, [player])!;
        internal void SetSouls(object state, RunState run, Player player, int target)
        {
            int delta = target - Souls(player);
            if (delta != 0)
                add.Invoke(state, [player.NetId, delta]);
            Refresh(run);
        }
        internal int LedgerHalves(Player player) => (int)ledgerHalves.Invoke(null, [player])!;
        internal void SetLedger(Player player, decimal score)
        {
            int delta = (int)(score * 2m) - LedgerHalves(player);
            if (delta != 0)
                addLedger.Invoke(null, [player, delta]);
        }
        internal string[] Register(Player player) => ((IReadOnlyList<string>)register.Invoke(null, [player])!).ToArray();
        internal void RecordMonster(RunState run, string monsterId) { recordKill.Invoke(null, [run, monsterId]); }
        internal string? Settled(Player player) => settled.Invoke(null, [player])?.ToString();
        internal string? Projected(Player player) => projected.Invoke(null, [player])?.ToString();
        internal int Exorcised(Player player) => (int)exorcised.Invoke(null, [player])!;
        internal string Monster(RestSiteOption option) => (string)monster.GetValue(option)!;
        internal bool IsService(RestSiteOption option) => JigsawHuntingServices.AllowedGraveyardRest(option);
    }

    private sealed class RestContext
    {
        internal readonly RunState Native;
        internal readonly JigsawNativeSession Session;
        internal readonly GyApi Gy;
        internal readonly Player[] Players;
        internal readonly RestSiteSynchronizer Sync;
        internal readonly string[] MonsterIds;
        private readonly object soulState;
        private readonly MethodInfo choose;

        internal RestContext(RunState native, JigsawNativeSession session, GyApi gy,
            object soulState, Player[] players, RestSiteSynchronizer sync, string[] monsterIds)
        {
            Native = native;
            Session = session;
            Gy = gy;
            this.soulState = soulState;
            Players = players;
            Sync = sync;
            MonsterIds = monsterIds;
            choose = AccessTools.Method(typeof(RestSiteSynchronizer), "ChooseOption")!;
        }

        internal List<RestSiteOption> Options(Player player) =>
            (List<RestSiteOption>)Sync.GetOptionsForPlayer(player);
        internal int IndexOf(Player player, Type type) =>
            Options(player).FindIndex(option => option.GetType() == type);
        internal RestSiteOption? Find(Player player, Type type) =>
            Options(player).FirstOrDefault(option => option.GetType() == type);
        internal Task<bool> Choose(Player player, int index) =>
            (Task<bool>)choose.Invoke(Sync, [player, index])!;
        internal Task<bool> ChooseLocal(int index) => Sync.ChooseLocalOption(index);
        internal void Reset()
        {
            Gy.Reset(soulState);
            Gy.Refresh(Native);
        }
        internal void SetSouls(Player player, int target) => Gy.SetSouls(soulState, Native, player, target);
        internal void SetLedger(Player player, decimal score) => Gy.SetLedger(player, score);
        internal void SetHp(Player player, int missing) =>
            player.Creature.SetCurrentHpInternal(Math.Max(1, player.Creature.MaxHp - missing));
        internal void RecordMonster(string monsterId) => Gy.RecordMonster(Native, monsterId);
        internal string[] Register(Player player) => Gy.Register(player);
        internal string[] Choices(Player player) =>
            player.RunState.CurrentMapPointHistoryEntry!.GetEntry(player.NetId).RestSiteChoices.ToArray();
        internal int HistoryCount(Player player) =>
            player.RunState.CurrentMapPointHistoryEntry!.GetEntry(player.NetId).RestSiteChoices.Count;
        internal int LampOilCount(Player player) =>
            player.Relics.Count(relic => relic.GetType().FullName == LampOilTypeName);
        internal string[] OptionSnapshot(Player player) =>
            Options(player).Select(option => option.OptionId + ":" + option.IsEnabled).ToArray();
    }

    private sealed class RecordingSelector(CardModel? selected) : ICardSelector
    {
        internal int Calls;

        public Task<IEnumerable<CardModel>> GetSelectedCards(IEnumerable<CardModel> options, int minSelect, int maxSelect)
        {
            Calls++;
            var cards = options.ToArray();
            CardModel[] chosen = selected != null && cards.Contains(selected) ? [selected] : [];
            return Task.FromResult<IEnumerable<CardModel>>(chosen);
        }

        public CardRewardSelection GetSelectedCardReward(IReadOnlyList<CardCreationResult> options,
            IReadOnlyList<CardRewardAlternative> alternatives) =>
            throw new InvalidOperationException("The Graveyard rest service does not open a card reward.");
    }

    private sealed class UnrelatedOption(Player player) : RestSiteOption(player)
    {
        internal int Executions;
        public override string OptionId => "GY_UNRELATED";
        public override Task<bool> OnSelect()
        {
            Executions++;
            return Task.FromResult(true);
        }
    }
}
