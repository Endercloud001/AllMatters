using System.Reflection;
using AllMatters.Jigsaw;
using AllMatters.Jigsaw.Presentation;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;
using MegaCrit.Sts2.Core.Saves.Migrations;
using MegaCrit.Sts2.Core.Saves.Test;
using MegaCrit.Sts2.Core.Saves.Runs;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

internal static class JigsawCompatibilityTests
{
    internal static readonly (string Name, Func<Task> Test)[] Cases =
    [
        ("Jigsaw compatibility Ancient retains Boots Compass candidates and native draws", Ancient),
        ("Jigsaw compatibility map branch classifies four optional act types and vanilla controls", MapActs),
#if STS2_PUBLIC
        ("Jigsaw compatibility public lobby rejects beta soul gates without moving either save file", BetaLobbySave),
#endif
        ("Jigsaw compatibility map branch keeps standard sessions and scopes Things ledgers and beta checkpoints", MapSession)
    ];

    // Do not publish lookalike mod types to assembly discovery in later native tests.
    private sealed class NamedAct(string name) : TypeDelegator(typeof(Overgrowth))
    {
        public override string FullName => name;
    }

    private static Task MapActs()
    {
        var graveyard = new NamedAct("Graveyard.Core.Acts.Graveyard");
        var vault = new NamedAct("TreasureVault.Core.Acts.TreasureVault");
        var shame = new NamedAct("TheShame.Core.ShameAct");
        var journey = new NamedAct("STS2_Things.Acts.ThingsJourney");
#if STS2_PUBLIC
        const bool enabled = false;
#else
        const bool enabled = true;
#endif
        NativeEventTests.Check(JigsawSettlement.ForAct(graveyard) == (enabled ? JigsawSettlement.Graveyard : null) &&
            JigsawGraveyardPaperMap.IsGraveyardActType(graveyard) == enabled && JigsawMapGesture.IsSupportedActType(graveyard) == enabled,
            "Graveyard settlement, paper and gestures follow the target branch.");
        NativeEventTests.Check(JigsawSettlement.ForAct(vault) == (enabled ? JigsawSettlement.Vault : null),
            "Vault settlement follows the target branch.");
        NativeEventTests.Check(JigsawShameMachines.IsShameAct(shame) == enabled && JigsawShamePaperMap.IsShameActType(shame) == enabled &&
            JigsawMapGesture.IsSupportedActType(shame) == enabled, "Shame machines, paper and gestures follow the target branch.");
        NativeEventTests.Check(JigsawJourneyBosses.IsJourneyAct(journey) == enabled, "Journey boss routing follows the target branch.");
        NativeEventTests.Check(JigsawSettlement.ForAct(typeof(Overgrowth)) == null && !JigsawShameMachines.IsShameAct(typeof(Overgrowth)) &&
            !JigsawJourneyBosses.IsJourneyAct(typeof(Overgrowth)), "Vanilla acts do not opt into any optional map.");
        return Task.CompletedTask;
    }

#if STS2_PUBLIC
    private static async Task BetaLobbySave()
    {
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var run = RunState.CreateForTest([player], acts: [ModelDb.Act<Overgrowth>()], seed: "MAP_LOBBY");
        RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService());
        var io = new MockGodotFileIo("map-compatibility");
        var saves = new RunSaveManager(145, io, new MigrationManager(io), forceSynchronous: true);
        try
        {
            RunManager.Instance.GenerateRooms();
            await RunManager.Instance.GenerateMap();
            async Task SaveMap(JigsawRun map)
            {
                JigsawCheckpoint.Capture(run, map);
                var save = RunManager.Instance.ToSave(null);
                save.Modifiers.Add(ModelDb.Modifier<AllMattersJigsawMode>().ToMutable().ToSerializable());
                JigsawSaveSource.CaptureDocument(save, run);
                await saves.SaveRun(save, true);
            }

            string path = RunSaveManager.GetRunSavePath(145, "current_run_mp.save");
            await SaveMap(JigsawRun.Create(145));
            string backup = io.ReadFile(path)!;
            NativeEventTests.Check(saves.LoadAndCanonicalizeMultiplayerRunSave(1).Success,
                "A regular public Jigsaw checkpoint passes native lobby validation.");
            await SaveMap(JigsawSoulGateTests.PendingTreasure([1UL]));
            string primary = io.ReadFile(path)!;
            io.WriteFile(path + ".backup", backup);
            var result = saves.LoadAndCanonicalizeMultiplayerRunSave(1);
            NativeEventTests.Check(result.Status == ReadSaveStatus.ValidationFailed &&
                result.ErrorMessage?.Contains("public-beta", StringComparison.Ordinal) == true &&
                primary != backup && io.ReadFile(path) == primary && io.ReadFile(path + ".backup") == backup,
                "Public must report the beta requirement and preserve the distinct primary and backup in place.");
        }
        finally { RunManager.Instance.CleanUp(false); }
    }
#endif

    private static Task MapSession()
    {
        bool previous = JigsawPreferences.Enabled;
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var run = RunState.CreateForTest([player], acts: [ModelDb.Act<Overgrowth>()], seed: "MAP_SCOPE");
        try
        {
            JigsawPreferences.Enabled = true;
            RunManager.Instance.SetUpNewSingleplayer(run, false);
            NativeEventTests.Check(JigsawNativeSession.TryGet(run) != null, "Standard Jigsaw must still activate on both branches.");
            var save = new SerializableRun();
            var ledger = new SerializableModifier { Id = new ModelId("MODIFIER", "THINGS_CROSSROADS") };
            save.Modifiers.Add(ledger);
            JigsawThingsCrossroads.PrepareForJigsaw(run, save);
#if STS2_PUBLIC
            NativeEventTests.Check(save.Modifiers.Single() == ledger && JigsawThingsCrossroads.InstalledCrossroads == null &&
                !JigsawJourneyRailwayNative.EnsureInstalled() && !JigsawJourneyTimetableStamps.EnsureInstalled(),
                "Public must preserve the Things ledger and leave the optional adapters uninstalled.");
            var checkpoint = JigsawRun.Create(145).CreateSave();
            foreach (var map in new[] { checkpoint with { IsShameAct = true }, checkpoint with { IsJourneyAct = true },
                checkpoint with { VipTreasureNodes = [] } })
            {
                JigsawCheckpoint.Slot.Set(run, new() { Version = 1, Act = run.CurrentActIndex, Map = map });
                try
                {
                    JigsawNativeSession.Restore(run);
                    throw new Exception("Public accepted a beta map checkpoint.");
                }
                catch (InvalidDataException error) when (error.Message.Contains("public-beta", StringComparison.Ordinal)) { }
            }
#else
            NativeEventTests.Check(save.Modifiers.Count == 0, "Beta must remove the legacy Things ledger from Jigsaw saves.");
#endif
        }
        finally
        {
            RunManager.Instance.CleanUp(false);
            JigsawPreferences.Enabled = previous;
        }
        return Task.CompletedTask;
    }

    private sealed record Offer(string[] Choices, string[] Candidates, ulong Random, bool Boots, bool Compass);

    private static async Task<Offer> Generate(string seed, bool enabled)
    {
        bool previous = JigsawPreferences.Enabled;
        JigsawPreferences.Enabled = enabled;
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var native = RunState.CreateForTest([player], acts: [ModelDb.Act<Overgrowth>()], seed: seed);
        try
        {
            RunManager.Instance.SetUpNewSingleplayer(native, false);
            using var outsideCombat = HeadlessCombatInProgress.EnterEvent();
            var ancient = (Tezcatara)await NativeEventTests.Begin<Tezcatara>(player);
            NativeEventTests.Check(ancient.CurrentOptions.Count == 3,
                "The real Ancient entry generates exactly three visible reward options.");
            return new(ancient.CurrentOptions.Select(option => option.Relic!.Id.Entry).ToArray(),
                ancient.AllPossibleOptions.Select(option => option.Relic!.Id.Entry).ToArray(),
                HeadlessTestSetup.RngPosition(ancient.Rng),
                ModelDb.Relic<WingedBoots>().IsAllowedAtNeow(player),
                ModelDb.Relic<GoldenCompass>().IsAllowedAtNeow(player));
        }
        finally
        {
            RunManager.Instance.CleanUp(false);
            JigsawPreferences.Enabled = previous;
        }
    }

    private static async Task Ancient()
    {
        using var atlases = HeadlessTestSetup.LoadAtlases("relic_atlas");
        bool ordinaryCompass = false;
        for (int seed = 0; seed < 24; seed++)
        {
            string input = $"COMPATIBILITY_88_{seed}";
            var ordinary = await Generate(input, false);
            var jigsaw = await Generate(input, true);
            var ordinaryAgain = await Generate(input, false);
            ordinaryCompass |= ordinary.Choices.Contains("GOLDEN_COMPASS");
            NativeEventTests.Check(ordinary.Choices.SequenceEqual(ordinaryAgain.Choices) &&
                ordinary.Candidates.SequenceEqual(ordinaryAgain.Candidates) && ordinary.Random == ordinaryAgain.Random,
                "Entering and leaving jigsaw cannot change ordinary Ancient offers or their random state.");
            NativeEventTests.Check(jigsaw.Candidates.SequenceEqual(ordinary.Candidates),
                "Golden Compass remains in the real Ancient candidates in original order.");
            NativeEventTests.Check(jigsaw.Choices.SequenceEqual(ordinary.Choices) &&
                jigsaw.Choices.Take(2).SequenceEqual(ordinary.Choices.Take(2)) && jigsaw.Random == ordinary.Random,
                "The other two pools and the native three draws stay unchanged, without a Compass reroll.");
            NativeEventTests.Check(ordinary.Boots && jigsaw.Boots && jigsaw.Compass,
                "Both relics remain eligible before native Neow selection.");
        }
        NativeEventTests.Check(ordinaryCompass, "The fixed ordinary inputs really include a Golden Compass offer.");
    }
}
