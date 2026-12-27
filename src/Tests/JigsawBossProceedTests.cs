using AllMatters.Jigsaw;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

internal static class JigsawBossProceedTests
{
    internal static readonly (string Name, Func<Task> Test)[] Cases =
    [
#if !STS2_PUBLIC
        ("Jigsaw Boss proceed Journey A10 Sun Moon then corridor", () => Play(journey: true, high: true, sunFirst: true)),
        ("Jigsaw Boss proceed Journey A10 corridor then Sun Moon", () => Play(journey: true, high: true, sunFirst: false)),
        ("Jigsaw Boss proceed Journey A0 corridor", () => Play(journey: true, high: false, sunFirst: false)),
        ("Jigsaw Boss proceed Journey A0 Sun Moon", () => Play(journey: true, high: false, sunFirst: true)),
#endif
        ("Jigsaw Boss proceed ordinary act three single", () => Play(journey: false, high: false, sunFirst: false)),
        ("Jigsaw Boss proceed ordinary act three double", () => Play(journey: false, high: true, sunFirst: false)),
        ("Jigsaw Boss proceed preserves non-puzzle double", () => Play(journey: false, high: true, sunFirst: false, puzzle: false))
    ];

    private static int votes;
    private static int returns;
    private static bool CaptureVote() { votes++; return false; }
    private static void CaptureReturn() => returns++;

    private static async Task Play(bool journey, bool high, bool sunFirst, bool puzzle = true)
    {
        using var scope = journey ? JigsawJourneyRailwayTests.JourneyScope.Load() : null;
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var native = RunState.CreateForTest(players: [player], ascensionLevel: high ? 10 : 0, seed: "BOSS_PROCEED");
        var manager = RunManager.Instance;
        manager.SetUpTest(native, new NetSingleplayerGameService());
        LocalContext.NetId = player.NetId;
        var probe = new Harmony("AllMatters.Tests.BossProceed");
        try
        {
            manager.GenerateRooms();
            native.CurrentActIndex = 2;
            await manager.GenerateMap();
            // Journey keeps both identities on the native map even below A10.
            if (journey && native.Map.SecondBossMapPoint == null)
                native.Map = JigsawEntryProjection.Append(native.Map, 15, JigsawRoom.SecondBoss).Map;
            native.AddVisitedMapCoord(native.Map.StartingMapPoint.coord);
            native.AppendToMapPointHistory(MapPointType.Ancient, RoomType.Event, native.Act.Ancient.Id);
            if (scope != null)
            {
                var act = ModelDb.GetById<ActModel>(ModelDb.GetId(scope.Act)).ToMutable();
                ((IList<ActModel>)native.Acts)[native.CurrentActIndex] = act;
                AccessTools.Field(typeof(ActModel), "_rooms").SetValue(act, new RoomSet
                {
                    Boss = scope.Pool("AllCorridorBossEncounters").Single(),
                    SecondBoss = scope.Pool("AllRailBossEncounters").Single()
                });
                probe.CreateClassProcessor(scope.Assembly.GetType("STS2_Things.Map.Journey.JourneyRewardsProceedPatch", true)!).Patch();
            }
            var session = puzzle ? JigsawNativeSession.Enable(native) : null;
            if (session != null)
            {
                native.PushRoom(new MapRoom());
                await session.StartAct();
                native.PopCurrentRoom();
            }
            var map = JigsawJourneyBossTests.Accepted(session?.Map ?? JigsawRun.Create(127, doubleBoss: high));
            int first = sunFirst ? map.Bosses.Second.Single() : map.Bosses.First.Single();
            int[] order = high ? [first, map.Bosses.All.Single(id => id != first)] : [first];
            // Stop at the native readiness vote, before the synchronized scene change.
            probe.Patch(AccessTools.Method(typeof(ActChangeSynchronizer), nameof(ActChangeSynchronizer.SetLocalPlayerReady)),
                prefix: new HarmonyMethod(typeof(JigsawBossProceedTests), nameof(CaptureVote)));
            probe.Patch(AccessTools.Method(typeof(RunManager),
#if STS2_PUBLIC
                nameof(RunManager.ProceedFromTerminalRewardsScreen)
#else
                nameof(RunManager.ProceedFromTerminalRewardsScreenAsync)
#endif
                ), postfix: new HarmonyMethod(typeof(JigsawBossProceedTests), nameof(CaptureReturn)));
            votes = returns = 0;
            foreach (int node in order)
            {
                var entry = JigsawJourneyBossTests.EnterBoss(map, node);
                int row = native.MapPointHistory[native.CurrentActIndex].Count - 1;
                var projection = JigsawEntryProjection.Append(native.Map, row, map.ResolvedRoom(node));
                native.Map = projection.Map;
                NativeEventTests.Check(native.AddVisitedMapCoord(projection.Point.coord) &&
                    native.CurrentMapPoint == projection.Point, "Each Boss needs a distinct, current native point.");
                map.PrepareBoss(native.Act, node);
                var encounter = map.Bosses.Second.Contains(node) ? native.Act.SecondBossEncounter! : native.Act.BossEncounter;
                native.AppendToMapPointHistory(MapPointType.Boss, RoomType.Boss, encounter.Id);
                var room = new CombatRoom(encounter.ToMutable(), native);
                native.PushRoom(room);
                room.MarkPreFinished();
                PressProceed(native);
                if (session != null)
                    await session.WaitForSave();
                if (high && node == first)
                {
                    NativeEventTests.Check(votes == 0 && returns == 1, "The first A10 victory must return to the map without voting.");
                    if (!puzzle)
                        NativeEventTests.Check(map.CompleteRoom(entry.Id).Success, "Prepare the second non-puzzle encounter.");
                    NativeEventTests.Check(map.AvailableDestinations.SequenceEqual([order[1]]), "Only the other Boss may open after the first win.");
                    if (session != null)
                    {
                        JigsawNativeSession.Restore(native);
                        map = session.Map!;
                        NativeEventTests.Check(map.AvailableDestinations.SequenceEqual([order[1]]), "The first win must survive checkpoint restore.");
                    }
                    native.PopCurrentRoom();
                }
                else
                {
                    NativeEventTests.Check(votes == 1 && returns == (high ? 1 : 0),
                        $"Terminal {map.ResolvedRoom(node)} must send one act-change vote instead of reopening the map. Votes={votes}, returns={returns}.");
                }
            }
        }
        finally
        {
            probe.UnpatchAll(probe.Id);
            JigsawNativeSession.TryGet(native)?.Close();
            manager.CleanUp(false);
        }
    }

    private static void PressProceed(RunState native)
    {
        var rewards = new NRewardsScreen();
        var button = new NProceedButton();
        try
        {
            // The headless button is already disabled so Disable() needs no mounted animation.
            AccessTools.Field(typeof(NClickableControl), "_isEnabled").SetValue(button, false);
            AccessTools.Field(typeof(NRewardsScreen), "_runState").SetValue(rewards, native);
            AccessTools.Field(typeof(NRewardsScreen), "_isTerminal").SetValue(rewards, true);
            AccessTools.Field(typeof(NRewardsScreen), "_proceedButton").SetValue(rewards, button);
            AccessTools.Method(typeof(NRewardsScreen), "OnProceedButtonPressed").Invoke(rewards, [button]);
        }
        finally
        {
            rewards.Free();
            button.Free();
        }
    }
}
