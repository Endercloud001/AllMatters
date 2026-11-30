using AllMatters.Relics;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using MegaCrit.Sts2.Core.Saves;
using STS2RitsuLib.Interop.AutoRegistration;
using STS2RitsuLib.Scaffolding.Content;

namespace AllMatters.Events;

[RegisterSharedEvent]
public sealed class KnowingSkull : ModEventTemplate
{
    private const int Cost = 12;
    private bool settling;
    private bool claimed;
    private RelicModel? revengeReward;

    public override bool IsShared => false;
    public override EventAssetProfile AssetProfile => new(InitialPortraitPath: "res://AllMatters/images/events/knowing_skull.png");
    public override bool IsAllowed(IRunState runState) => runState.CurrentActIndex is 0 or 1
        && runState.Players.All(player => player.Creature.CurrentHp > Cost);

    protected override void SetInitialEventState(bool isPreFinished)
    {
        string prefix = $"{Id.Entry}.pages.INITIAL.options.";
        string? savedTitle = Owner!.RunState.CurrentMapPointHistoryEntry?.GetEntry(Owner.NetId).EventChoices
            .Select(choice => choice.Title.LocEntryKey)
            .LastOrDefault(key => key.StartsWith(prefix, StringComparison.Ordinal));
        if (savedTitle is not null)
        {
            string page = savedTitle.Split('.')[^2];
            SetEventFinished(PageDescription(page));
            return;
        }

        // A room saved after one player's trade can still have unanswered options for another.
        base.SetInitialEventState(false);
    }

    protected override IReadOnlyList<EventOption> GenerateInitialOptions()
    {
        var creature = Owner!.Creature;
        decimal ratio = decimal.Round((decimal)creature.CurrentHp / creature.MaxHp, 2, MidpointRounding.AwayFromZero);
        int gold = (int)decimal.Ceiling(325m * (1m - ratio));
        int life = creature.CurrentHp - 1;
        var wealth = Option("WEALTH", async () =>
        {
            await NativeEventActions.LoseHp(this, Cost);
            if (creature.IsAlive)
                await PlayerCmd.GainGold(gold, Owner);
        }, gold == 0 ? "ZERO" : null).ThatDoesDamage(Cost);
        wealth.Description.Add("Gold", gold);

        string? OmniscienceLock() => LockFor<KnowingSkullRelic>(creature.MaxHp > Cost);
        var omniscience = Option("OMNISCIENCE", async () =>
        {
            await CreatureCmd.LoseMaxHp(new ThrowingPlayerChoiceContext(), creature, Cost,
#if STS2_PUBLIC
                isFromCard: false);
#else
                cardSource: null);
#endif
            await RelicCmd.Obtain<KnowingSkullRelic>(Owner);
        }, OmniscienceLock(), HoverTipFactory.FromRelic(ModelDb.Relic<KnowingSkullRelic>()).ToArray(),
            canSettle: () => OmniscienceLock() == null);

        return [wealth, Owner.Character is Necrobinder ? Revenge() : Longevity(life), omniscience, Option("LEAVE", () => Task.CompletedTask)];
    }

    private EventOption Longevity(int life)
    {
        var hand = (MiniLeftHand)ModelDb.Relic<MiniLeftHand>().ToMutable();
        hand.Owner = Owner!;
        hand.SummonBase = life;
        string? LongevityLock() => LockFor<MiniLeftHand>(Owner!.Creature.CurrentHp > 1);
        var option = Option("LONGEVITY", async () =>
        {
            hand.SummonBase = Owner!.Creature.CurrentHp - 1;
            await CreatureCmd.SetCurrentHp(Owner.Creature, 1);
            await RelicCmd.Obtain(hand, Owner);
        }, LongevityLock(), HoverTipFactory.FromRelic(hand).ToArray(), canSettle: () => LongevityLock() == null);
        option.Description.Add("Life", life);
        return option;
    }

    private EventOption Revenge()
    {
        RelicModel[] candidates =
        [
            ModelDb.Relic<BoneFlute>(), ModelDb.Relic<BookRepairKnife>(), ModelDb.Relic<FuneraryMask>(),
            ModelDb.Relic<BigHat>(), ModelDb.Relic<Bookmark>(), ModelDb.Relic<IvoryTile>(), ModelDb.Relic<UndyingSigil>(),
        ];
        var missing = candidates.Where(candidate => Owner!.Relics.All(relic => relic.Id != candidate.Id)).ToArray();
        if (missing.Length == 0)
            return Option("REVENGE", () => Task.CompletedTask, "ALL_OWNED");

        // The event RNG is seeded by run, event and player slot. Re-entering with the same
        // inventory reproduces the entry preview even after a teammate has finished.
        var reward = revengeReward ??= missing[Rng.NextInt(missing.Length)];
        var option = Option("REVENGE", async () => await RelicCmd.Obtain(reward.ToMutable(), Owner!),
            tips: HoverTipFactory.FromRelic(reward).ToArray());
        option.Description.Add("Relic", reward.Title);
        return option.WithRelic(reward.ToMutable());
    }

    private string? LockFor<T>(bool canPay) where T : RelicModel =>
        Owner!.Relics.OfType<T>().Any() ? "OWNED" : canPay ? null : "CANNOT_PAY";

    private EventOption Option(string page, Func<Task> action, string? locked = null, IHoverTip[]? tips = null,
        Func<bool>? canSettle = null)
    {
        string key = InitialOptionKey(page);
        var title = GetOptionTitle(key)!;
        var description = GetOptionDescription(locked is null ? key : $"{key}_{locked}")!;
        return new EventOption(this, locked is null ? () => Settle(page, title, action, canSettle) : null, title, description, key, tips ?? [])
            .ThatWontSaveToChoiceHistory();
    }

    private async Task Settle(string page, LocString title, Func<Task> action, Func<bool>? canSettle)
    {
        if (claimed || IsFinished)
            return;
        if (canSettle is not null && !canSettle())
        {
            SetInitialEventState(false);
            return;
        }
        claimed = settling = true;
        try
        {
            await action();
            // Record the choice only after its native commands finish so saved history and
            // inventory describe the same transaction.
            var run = Owner!.RunState;
            run.CurrentMapPointHistoryEntry?.GetEntry(Owner.NetId).EventChoices.Add(new EventOptionHistoryEntry
            {
                Title = title,
                Variables = [],
            });
        }
        finally
        {
            settling = false;
        }

        await SaveRoomIfSettled();
        SetEventFinished(PageDescription(Owner!.Creature.IsDead ? "DEAD" : page));
    }

    private async Task SaveRoomIfSettled()
    {
        var manager = RunManager.Instance;
        if (Owner!.RunState is not RunState { CurrentRoom: EventRoom room } run || room.CanonicalEvent.Id != Id ||
            !manager.ShouldSave)
            return;
        var saves = SaveManager.Instance;
        if (saves.CurrentRunSaveTask is { } pending)
            await pending;
        if (manager.DebugOnlyGetState() != run || run.CurrentRoom != room ||
            manager.EventSynchronizer.Events.OfType<KnowingSkull>().Any(skull => skull.settling))
            return;

        room.MarkPreFinished();
        await saves.SaveRun(room);
    }
}
