using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace AllMatters.Jigsaw;

public sealed partial class JigsawRun
{
    private readonly Dictionary<ulong, int> destinationVotes = [];
    private readonly HashSet<ulong> roomCompleted = [];
    private readonly Dictionary<int, JigsawRoom> resolvedRooms = [];
    private ulong destinationRandomState = 1;

    public IReadOnlyDictionary<ulong, int> DestinationVotes => new System.Collections.ObjectModel.ReadOnlyDictionary<ulong, int>(destinationVotes);
    public IReadOnlyCollection<ulong> RoomCompletedPlayers => roomCompleted.ToArray();
    public JigsawRoom ResolvedRoom(int node) => resolvedRooms.GetValueOrDefault(node, VaultPreviewRoom(node));
    public JigsawResult RecordResolvedRoom(int node, JigsawRoom room)
    {
        if (CurrentNode != node || Phase != JigsawPhase.Exploring || room == JigsawRoom.Ancient || !Enum.IsDefined(room))
            return JigsawResult.Reject(JigsawFailure.StaleEntry);
        if (resolvedRooms.TryGetValue(node, out var previous) && previous != room)
            return JigsawResult.Reject(JigsawFailure.StaleEntry);
        resolvedRooms[node] = room;
        return JigsawResult.Ok;
    }

    public IReadOnlyCollection<int> VotingDestinations => VotingRoutes().Keys.ToArray();

    private Dictionary<int, JigsawEdge> VotingRoutes(int? target = null)
    {
        if (Phase != JigsawPhase.Exploring || HasDeferredAncient || PendingEntry != null)
            return [];
        if (CurrentNode is int boss && Bosses.IsBoss(boss) && roomCompleted.Count == 0 && (Bosses.Cross || Bosses.Journey && JourneyHighAscension))
            return [];
        return DestinationsAfter(CurrentNode is int current ? completed.Append(current).ToHashSet() : completed, target);
    }

    private Dictionary<int, JigsawEdge> DestinationsAfter(IReadOnlySet<int> completedNodes, int? target = null)
    {
        var nodes = Nodes.ToDictionary(n => n.Id);
        bool followUp = Bosses.First.Overlaps(completedNodes);
        if (Bosses.Journey)
        {
            var won = Bosses.First.Concat(Bosses.Second).Where(completedNodes.Contains).ToArray();
            if (!JourneyHighAscension && won.Length > 0 || won.Length >= 2)
                return [];
            if (JourneyHighAscension && won.Length == 1)
            {
                int winner = won[0];
                return Bosses.First.Concat(Bosses.Second).Where(id => id != winner && (target == null || target == id))
                    .ToDictionary(id => id, id => new JigsawEdge(winner, id, true));
            }
        }
        if (followUp && Bosses.Second.Count == 0 || Bosses.Second.Overlaps(completedNodes))
            return [];
        if (followUp && Bosses.Cross)
        {
            // A stage transition can cross the diagonal of the square. Its
            // source records the winner without adding an edge to the layout.
            int winner = Bosses.First.Single(completedNodes.Contains);
            return Bosses.Second.Where(id => target == null || target == id)
                .ToDictionary(id => id, id => new JigsawEdge(winner, id, true));
        }
        var routes = new Dictionary<int, JigsawEdge>();
        foreach (var edge in Edges)
        {
            Consider(edge.First, edge.Second, edge);
            Consider(edge.Second, edge.First, edge);
        }
        // Only consult balances after seeing every approach to the requested room.
        var paid = routes.Where(pair => ClosedGate(pair.Value) != null).ToArray();
        if (paid.Length > 0)
        {
            bool? canPay = null;
            foreach (var (id, edge) in paid)
            {
                var gate = ClosedGate(edge)!;
                bool matched = SoulParty != null && gate.Kind == SoulParty.GateKind;
                if (!matched || !(canPay ??= SoulParty!.CanPay()))
                    routes.Remove(id);
            }
        }
        return routes;

        void Consider(int from, int to, JigsawEdge edge)
        {
            if (to == 0 || target != null && target != to || !completedNodes.Contains(from) ||
                !Bosses.Journey && followUp != Bosses.Second.Contains(to) ||
                visited.Contains(to) && resolvedRooms.GetValueOrDefault(to, nodes[to].Room) != JigsawRoom.Shop)
                return;
            if (routes.TryGetValue(to, out var existing))
            {
                bool paidBefore = ClosedGate(existing) != null, paidNow = ClosedGate(edge) != null;
                if (paidNow != paidBefore ? paidNow : from >= Other(existing, to))
                    return;
            }
            routes[to] = edge;
        }
    }

    public JigsawResult RecordRoomCompletion(ulong player)
    {
        if (Phase != JigsawPhase.Exploring || HasDeferredAncient || CurrentNode == null || !players.Contains(player))
            return JigsawResult.Reject(JigsawFailure.StaleCompletion);
        roomCompleted.Add(player);
        if (players.All(roomCompleted.Contains))
            ActivateHuntingAfterCompletion();
        return JigsawResult.Ok;
    }

    public JigsawResult VoteDestination(ulong player, int node)
    {
        if (!players.Contains(player))
            return JigsawResult.Reject(JigsawFailure.UnknownPlayer);
        if (CurrentNode != null && !roomCompleted.Contains(player))
            return JigsawResult.Reject(JigsawFailure.StaleCompletion);
        if (!VotingRoutes(node).ContainsKey(node))
            return JigsawResult.Reject(JigsawFailure.UnknownNode);
        destinationVotes[player] = node;
        return JigsawResult.Ok;
    }

    public int? ProposedDestination
    {
        get
        {
            if (players.Count == 0 || players.Any(player => !destinationVotes.ContainsKey(player)) ||
                CurrentNode != null && players.Any(player => !roomCompleted.Contains(player)))
                return null;
            var ballots = players.Order().Select(player => destinationVotes[player]).ToArray();
            return ballots[(int)(NextDestinationState(destinationRandomState) % (ulong)ballots.Length)];
        }
    }

    public JigsawResult FinalizeDestination(int node)
    {
        if (ProposedDestination != node || !VotingRoutes(node).TryGetValue(node, out var source))
            return JigsawResult.Reject(JigsawFailure.StaleEntry);
        if (CurrentNode != null && !CompleteRoom(currentEntry!.Value).Success)
            return JigsawResult.Reject(JigsawFailure.StaleCompletion);
        destinationRandomState = NextDestinationState(destinationRandomState);
        PrepareEntry(node, source);
        return JigsawResult.Ok;
    }

    private static ulong NextDestinationState(ulong state)
    {
        state ^= state << 13;
        state ^= state >> 7;
        state ^= state << 17;
        return state;
    }
}

internal static class JigsawNativeExploration
{
    private sealed class ExitState
    {
        internal long MerchantExit;
        internal long TreasureOpen;
        internal long LocalExit;
        internal bool DrainingTreasure;
        internal readonly Dictionary<ulong, long> TerminalRewards = [];
        internal readonly Dictionary<(long Entry, ulong Player), HashSet<int>> RewardSets = [];
        internal readonly Dictionary<(long Entry, ulong Player), List<Task>> RewardSelections = [];
        internal readonly Dictionary<((int Act, long Entry) Room, ulong Player), List<Task>> TreasureTasks = [];
        internal readonly Dictionary<(int Act, long Entry), Task> TreasureOpenTasks = [];
        internal readonly Dictionary<((int Act, long Entry) Room, ulong Player), TaskCompletionSource> TreasureSources = [];
    }

    private static readonly ConditionalWeakTable<JigsawNativeSession, ExitState> exits = new();
    private static ExitState State(JigsawNativeSession session) => exits.GetValue(session, _ => new());
    private static long Entry(JigsawNativeSession session) => session.Map?.CreateSave().NextEntry ?? 0;
    private static (int Act, long Entry) TreasureEntry(JigsawNativeSession session) =>
        (session.Native.CurrentActIndex, Entry(session));

    internal static void MerchantExited(JigsawNativeSession session) => State(session).MerchantExit = Entry(session);
    internal static void TreasureOpened(JigsawNativeSession session) => State(session).TreasureOpen = Entry(session);
    private static TaskCompletionSource TreasureSource(JigsawNativeSession session, ulong player)
    {
        var key = (TreasureEntry(session), player);
        if (!State(session).TreasureSources.TryGetValue(key, out var source))
            State(session).TreasureSources[key] = source = new(TaskCreationOptions.RunContinuationsAsynchronously);
        return source;
    }
    internal static void TreasureSourceBegan(JigsawNativeSession session, ulong player, Task task)
    {
        TreasureTaskBegan(session, player, task);
        TreasureSource(session, player).TrySetResult();
    }

    internal static bool IsTrackedTreasure(JigsawNativeSession session) =>
        session.Map is { CurrentNode: not null } map && (map.CurrentRoomHunted || map.IsSpoilsDestination) &&
        session.Native.CurrentRoom is TreasureRoom;
    internal static void TreasureTaskBegan(JigsawNativeSession session, ulong player, Task task)
    {
        var key = (TreasureEntry(session), player);
        if (!State(session).TreasureTasks.TryGetValue(key, out var tasks))
            State(session).TreasureTasks[key] = tasks = [];
        tasks.Add(task);
    }

    internal static void TreasureOpenBegan(JigsawNativeSession session, Task task)
    {
        State(session).TreasureOpenTasks.TryAdd(TreasureEntry(session), task);
    }

    private static bool TreasureOpenFinished(JigsawNativeSession session, ulong player) =>
        player != RunManager.Instance.NetService.NetId ||
        State(session).TreasureOpenTasks.GetValueOrDefault(TreasureEntry(session)) is not { IsCompletedSuccessfully: false };

    private static IEnumerable<Task> TreasureTasks(JigsawNativeSession session, ulong player) =>
        State(session).TreasureTasks.GetValueOrDefault((TreasureEntry(session), player)) ?? [];

    internal static bool TreasureTasksFinished(JigsawNativeSession session) => session.Map is { } map &&
        map.ActivePlayers.All(player => TreasureOpenFinished(session, player) &&
            TreasureTasks(session, player).Any() && TreasureTasks(session, player).All(task => task.IsCompletedSuccessfully));

    internal static bool HasUnsettledTreasureTasks(JigsawNativeSession session) =>
        State(session).TreasureTasks.Values.SelectMany(tasks => tasks).Any(task => !task.IsCompleted);

    internal static void StopNewTreasureTasks(JigsawNativeSession session)
    {
        if (IsTrackedTreasure(session))
            State(session).DrainingTreasure = true;
    }

    internal static void ResumeTreasureTasksAfterFailedExit(JigsawNativeSession session)
    {
        if (!session.ClosedToken.IsCancellationRequested)
            State(session).DrainingTreasure = false;
    }

    internal static bool RejectTreasureTask(MegaCrit.Sts2.Core.Entities.Players.Player player) =>
        JigsawNativeSession.SaveSession is { } session && ReferenceEquals(session.Native, player.RunState) && State(session).DrainingTreasure;

    internal static async Task DrainTreasureTasks(JigsawNativeSession session)
    {
        StopNewTreasureTasks(session);
        // Native quest/reward hooks have no cancellation token. Closing our waiter
        // cannot stop their continuations from consulting the global native run.
        Task[] observed;
        do
        {
            observed = State(session).TreasureTasks.Values.SelectMany(tasks => tasks).ToArray();
            try
            { await Task.WhenAll(observed); }
            catch (Exception error)
            {
                // WhenAll has drained every sibling; failure still excludes this
                // source from successful completion and preserves the old point.
                Console.Error.WriteLine($"Jigsaw treasure task failed while draining entry {Entry(session)}: {error}");
            }
        }
        while (State(session).TreasureTasks.Values.Sum(tasks => tasks.Count) != observed.Length);
    }
    internal static void TerminalRewardsFinished(JigsawNativeSession session)
    {
        // Native terminal Proceed leaves unclaimed rewards on the stack until room
        // exit. Exploration needs that same local exit before it can vote to leave.
        var synchronizer = RunManager.Instance.RewardsSetSynchronizer;
        var player = session.Native.Players.Single(owner => owner.NetId == RunManager.Instance.NetService.NetId);
        if (State(session).RewardSets.TryGetValue((Entry(session), player.NetId), out var ids))
            foreach (int id in ids.OrderDescending())
                if (!synchronizer.IsRewardsSetCompleted(player, id))
                    synchronizer.SkipLocalRewardsSet();
        State(session).TerminalRewards[RunManager.Instance.NetService.NetId] = Entry(session);
    }

    internal static void RewardSetBegan(JigsawNativeSession session, RewardsSet rewards)
    {
        if (session.Map?.Phase != JigsawPhase.Exploring ||
            session.Map.CurrentNode == null && session.Map.PendingEntry == null || rewards.Id < 0)
            return;
        var key = (Entry(session), rewards.Player.NetId);
        if (!State(session).RewardSets.TryGetValue(key, out var ids))
            State(session).RewardSets[key] = ids = [];
        ids.Add(rewards.Id);
    }

    internal static void RewardSelectionBegan(JigsawNativeSession session, Reward reward, Task selection)
    {
        if (session.Map?.Phase != JigsawPhase.Exploring || session.Map.CurrentNode == null && session.Map.PendingEntry == null)
            return;
        var key = (Entry(session), reward.Player.NetId);
        if (!State(session).RewardSelections.TryGetValue(key, out var selections))
            State(session).RewardSelections[key] = selections = [];
        selections.Add(selection);
    }

    internal static async Task<bool> WaitForStartedRewards(JigsawNativeSession session, ulong player)
    {
        var map = session.Map;
        int act = session.Native.CurrentActIndex;
        long entry = Entry(session);
        try
        {
            if (State(session).RewardSelections.TryGetValue((entry, player), out var selections))
                await Task.WhenAll(selections.Where(task => !task.IsCompleted).ToArray()).WaitAsync(session.ClosedToken);
            if (IsTrackedTreasure(session))
            {
                await TreasureSource(session, player).Task.WaitAsync(session.ClosedToken);
                if (player == RunManager.Instance.NetService.NetId &&
                    State(session).TreasureOpenTasks.GetValueOrDefault((act, entry)) is { } opening)
                    await opening.WaitAsync(session.ClosedToken);
            }
            Task[] observed;
            do
            {
                observed = TreasureTasks(session, player).ToArray();
                await Task.WhenAll(observed).WaitAsync(session.ClosedToken);
            }
            while (TreasureTasks(session, player).Count() != observed.Length);
        }
        catch (OperationCanceledException) when (session.ClosedToken.IsCancellationRequested) { return false; }
        return ReferenceEquals(JigsawNativeSession.Current, session) && ReferenceEquals(session.Map, map) &&
            session.Native.CurrentActIndex == act && Entry(session) == entry;
    }

    internal static async Task<bool> ReceiveRoomCompletion(JigsawNativeSession session, ulong player)
    {
        // A finished native room authenticates the boundary; only selections that
        // have already started on this replica may delay its ordered completion.
        if (!NativeFlowFinished(session, player, requireLocalSignals: false, checkRewards: false) ||
            !await WaitForStartedRewards(session, player))
            return false;
        return NativeFlowFinished(session, player);
    }

    internal static bool MarkLocalExit(JigsawNativeSession session, bool canTravel)
    {
        if (session.Map?.ActivePlayers.Count == 1 && !canTravel || !NativeFlowFinished(session, RunManager.Instance.NetService.NetId, requireLocalSignals: true))
            return false;
        State(session).LocalExit = Entry(session);
        return true;
    }

    internal static bool LocalCompletionWasObserved(JigsawNativeSession session, ulong player) =>
        player == RunManager.Instance.NetService.NetId && State(session).LocalExit == Entry(session) &&
        NativeFlowFinished(session, player, requireLocalSignals: true);

    internal static bool NativeFlowFinished(JigsawNativeSession session, ulong player) => NativeFlowFinished(session, player, requireLocalSignals: false);

    internal static bool RestFlowFinished(bool restBlocked, int? chosenOptionIndex, bool choicesRemain) =>
        !restBlocked ? chosenOptionIndex != null : !choicesRemain;

    private static bool NativeFlowFinished(JigsawNativeSession session, ulong player, bool requireLocalSignals, bool checkRewards = true)
    {
        if (State(session).DrainingTreasure)
            return false;
        if (session.Map?.CurrentNode == null)
            return false;
        // Terminal child rewards proceed to the map without popping the parent event.
        if (session.Native.CurrentRoomCount > 1 && session.Native.CurrentRoom is not CombatRoom
            { IsPreFinished: true, ParentEventId: not null, ShouldResumeParentEventAfterCombat: false })
            return false;
        var nativePlayer = session.Native.Players.FirstOrDefault(candidate => candidate.NetId == player);
        if (nativePlayer == null)
            return false;
        if (checkRewards && (IsTrackedTreasure(session) && !TreasureSource(session, player).Task.IsCompletedSuccessfully ||
            !TreasureOpenFinished(session, player) || TreasureTasks(session, player).Any(task => !task.IsCompletedSuccessfully)))
            return false;
        if (checkRewards && State(session).RewardSets.TryGetValue((Entry(session), player), out var ids) &&
            ids.Any(id => !RunManager.Instance.RewardsSetSynchronizer.IsRewardsSetCompleted(nativePlayer, id)))
            return false;
        if (State(session).TerminalRewards.GetValueOrDefault(player) == Entry(session))
            return true;
        return session.Native.CurrentRoom switch
        {
            CombatRoom combat => combat.IsPreFinished,
            EventRoom => RunManager.Instance.EventSynchronizer.GetEventForPlayer(nativePlayer)?.IsFinished == true,
            RestSiteRoom => RestFlowFinished(
                JigsawHuntingServices.RestBlocked(nativePlayer),
                RunManager.Instance.RestSiteSynchronizer.GetChosenOptionIndex(player),
                JigsawHuntingServices.RestBlocked(nativePlayer) && JigsawHuntingServices.RestChoicesRemain(nativePlayer)),
            TreasureRoom => (!requireLocalSignals || State(session).TreasureOpen == Entry(session)) &&
                (RunManager.Instance.TreasureRoomRelicSynchronizer.CurrentRelics?.Count is not > 0 ||
                 RunManager.Instance.TreasureRoomRelicSynchronizer.GetPlayerVote(nativePlayer)?.voteReceived == true),
            MerchantRoom => !requireLocalSignals || State(session).MerchantExit == Entry(session),
            _ => false
        };
    }
}

[HarmonyPatch]
internal static class JigsawObserveRewardSelection
{
    private static System.Reflection.MethodBase TargetMethod() => AccessTools.GetDeclaredMethods(typeof(RewardsSetSynchronizer))
        .Single(method => method.Name == "SelectRewardForPlayer" && method.GetParameters() is { Length: 2 } parameters && parameters[1].ParameterType == typeof(Reward));
    private static void Postfix(Reward reward, Task __result)
    {
        if (JigsawNativeSession.Current is { } session)
            JigsawNativeExploration.RewardSelectionBegan(session, reward, __result);
    }
}

[HarmonyPatch(typeof(RewardsSetSynchronizer), nameof(RewardsSetSynchronizer.BeginRewardsSet))]
internal static class JigsawObserveRoomRewards
{
    private static void Postfix(RewardsSet set)
    {
        if (JigsawNativeSession.Current is { } session)
            JigsawNativeExploration.RewardSetBegan(session, set);
    }
}
