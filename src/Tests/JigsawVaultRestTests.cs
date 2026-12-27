using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using AllMatters.Jigsaw;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.RestSite;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Validation;
using MegaCrit.Sts2.Core.Unlocks;

internal static class JigsawVaultRestTests
{
    private const string Settle = "VAULT_LEDGER_SETTLE";
    private const string Compensate = "VAULT_LEDGER_PAY";
    private const string Redeem = "VAULT_REDEEM_0";
    private const string RedeemSecond = "VAULT_REDEEM_1";
    private static readonly MethodInfo ChooseOption = AccessTools.Method(typeof(RestSiteSynchronizer), "ChooseOption");
    private static readonly JsonSerializerOptions CompleteJson = new() { IncludeFields = true };

    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        if (Environment.GetEnvironmentVariable("ALLMATTERS_VAULT_DLL") is not { Length: > 0 } path)
            yield break;
        yield return ("Jigsaw hunting Vault rest real options preserve eligibility, buttons and one-time effects", () => Services(path));
        yield return ("Jigsaw hunting Vault rest real two-owner free services keep remaining choices open", () => TwoOwners(path));
#if !STS2_PUBLIC
        yield return ("Jigsaw hunting Vault rest detour and native save restore preserve closed ledger and pawn state", () => Detour(path));
#else
        Console.WriteLine("Jigsaw hunting Vault rest detour native SavedProperty restore is skipped on public 0.107.1; the target API has no ModelIdSerializationCache/SavedProperty export.");
#endif
    }

    private static void Require(bool value, string reason) => NativeEventTests.Check(value, reason);
    private static void Ok(JigsawResult result) => Require(result.Success, result.Reason);
    private static bool SkipProfileWrite() => false;
    private static RestSiteSynchronizer Sync => RunManager.Instance.RestSiteSynchronizer;
    private static List<RestSiteOption> Options(Player player) => (List<RestSiteOption>)Sync.GetOptionsForPlayer(player);
    private static RestSiteOption? Find(Player player, string id) => Options(player).SingleOrDefault(option => option.OptionId == id);
    private static Task<bool> Receive(Player player, RestSiteOption option) =>
        (Task<bool>)ChooseOption.Invoke(Sync, [player, Options(player).IndexOf(option)])!;
    private static Task<bool> Local(Player player, string id)
    {
        int index = Options(player).FindIndex(option => option.OptionId == id);
        Require(index >= 0, $"The native option list must contain {id} before sending a choice.");
        return Sync.ChooseLocalOption(index);
    }
    private static IReadOnlyList<string> Choices(Player player) => player.RunState.CurrentMapPointHistoryEntry!.GetEntry(player.NetId).RestSiteChoices;
    private static int CountRelic(Player player, ModelId id) => player.Relics.Count(relic => relic.Id == id);

    private static Task Services(string path) => WithRest(path, false, (vault, native) =>
    {
        var player = native.Players[0];
        Require(!RestSiteOption.Generate(player).Any(JigsawVaultRestServices.Allows),
            "A hunted direct fire offers no Vault service before a ledger or pawn exists.");
        vault.Stage.SetValue(vault.State(player), 1);
        vault.AddLedger(player, 1f);
        vault.CasesShattered.SetValue(vault.State(player), 1);
        vault.Pawned(player).Add((ModelDb.Relic<Anchor>().Id, 25));
        player.Gold = 24;
    }, async (vault, session) =>
    {
        var player = session.Native.Players[0];
        var pawn = ModelDb.Relic<Anchor>().Id;
        var settle = Find(player, Settle)!;
        var compensation = Find(player, Compensate)!;
        var redeem = Find(player, Redeem)!;
        Require(settle is { IsEnabled: true } && compensation is { IsEnabled: false } && redeem is { IsEnabled: false } &&
            Options(player).Count(JigsawVaultRestServices.Allows) == 3,
            "The genuine options include settlement and both disabled purchases when the owner has 24 gold.");
        var smith = Options(player).OfType<SmithRestSiteOption>().Single();
        var unrelated = new UnrelatedVaultOption(player);
        Options(player).Add(unrelated);
        Require(smith.IsEnabled && !JigsawHuntingServices.AllowedRest(smith) && !JigsawHuntingServices.AllowedRest(unrelated) &&
            !await Receive(player, smith) && !await Receive(player, unrelated) && unrelated.Executions == 0,
            "Hunting still rejects an enabled native Smith and an unrelated option with a Vault ID.");
        CheckButton(settle, true);
        CheckButton(compensation, false);
        CheckButton(redeem, false);
        CheckButton(smith, false);
        Require(!await Receive(player, compensation) && !await Receive(player, redeem) &&
            player.Gold == 24 && vault.HalfPoints(player) == 2 && vault.LedgerStage(player) == 1 &&
            vault.Pawned(player).Count == 1 && CountRelic(player, pawn) == 0 && Choices(player).Count == 0,
            "Both native purchases reject insufficient gold before spending, changing the ledger or recording a choice.");

        player.Gold = 110;
        CheckButton(compensation, true);
        CheckButton(redeem, true);
        int beforeCompensationGold = player.Gold;
        Require(await Local(player, Compensate) && player.Gold < beforeCompensationGold && vault.HalfPoints(player) == 8 &&
            vault.LedgerStage(player) == 2, "Real compensation buys three points, applies the native gold deduction and advances the ledger once.");
        Require(Find(player, Compensate) == null && !await Receive(player, compensation),
            "The native synchronizer has consumed the compensation option.");
        CheckButton(Find(player, Redeem)!, true);
        CheckButton(Find(player, Settle)!, true);
        CheckButton(smith, false);
        int beforeRedeemGold = player.Gold;
        var redeemOption = Find(player, Redeem)!;
        int beforeRedeemSpent = player.RunState.CurrentMapPointHistoryEntry!.GetEntry(player.NetId).GoldSpent;
        Console.WriteLine($"VAULT_REDEEM_BEFORE gold={beforeRedeemGold} goldSpent={beforeRedeemSpent} description={redeemOption.Description.GetFormattedText()}");
        Require(await Local(player, Redeem), "Real redemption succeeds for the eligible pawn.");
        int afterRedeemSpent = player.RunState.CurrentMapPointHistoryEntry!.GetEntry(player.NetId).GoldSpent;
        int observedRedeemDebit = afterRedeemSpent - beforeRedeemSpent;
        Console.WriteLine($"VAULT_REDEEM_DIAGNOSTIC beforeGold={beforeRedeemGold} gold={player.Gold} goldSpentDelta={observedRedeemDebit} pawned={string.Join(',', vault.Pawned(player).Select(p => $"{p.Id}:{p.Price}"))} relics={string.Join(',', player.Relics.Select(relic => relic.Id))}");
        Require(observedRedeemDebit > 0 && player.Gold == beforeRedeemGold - observedRedeemDebit &&
            vault.Pawned(player).Count == 0 && CountRelic(player, pawn) == 1,
            "Real redemption applies the native GoldSpent debit, consumes the pawn and grants exactly one Anchor relic.");
        Require(Find(player, Redeem) == null && !await Receive(player, redeem),
            "The consumed pawn cannot be selected again.");
        Require(await Local(player, Settle) && vault.LedgerStage(player) == 3 && CountRelic(player, vault.LetterId) == 1 &&
            Find(player, Settle) == null && !await Receive(player, settle),
            "The compensated ledger settles once and grants one real Darv's Letter.");
        Require(!Options(player).Any(JigsawVaultRestServices.Allows) && !RestSiteOption.Generate(player).Any(JigsawVaultRestServices.Allows) &&
            player.Gold == beforeRedeemGold - observedRedeemDebit && vault.HalfPoints(player) == 8 &&
            CountRelic(player, pawn) == 1 && CountRelic(player, vault.LetterId) == 1 &&
            Choices(player).SequenceEqual(new[] { Compensate, Redeem, Settle }),
            "Regenerating options at the same fire cannot reopen a processed service or duplicate its effects.");
    });

    private static Task TwoOwners(string path) => WithRest(path, true, (vault, native) =>
    {
        var pawn = ModelDb.Relic<Anchor>().Id;
        foreach (var player in native.Players)
        {
            vault.Stage.SetValue(vault.State(player), 1);
            vault.Pawned(player).Add((pawn, 10));
            player.Gold = 24;
            player.Creature.SetCurrentHpInternal(20);
        }
    }, async (vault, session) =>
    {
        var first = session.Native.Players[0];
        var second = session.Native.Players[1];
        var pawn = ModelDb.Relic<Anchor>().Id;
#if !STS2_PUBLIC
        var allCompleted = Sync.AfterAllRestSitesCompleted();
        Require(!allCompleted.IsCompleted, "The beta all-owner completion starts pending when either owner has a choice.");
#endif
        Require(await Local(first, Settle) && vault.LedgerStage(first) == 3 && first.Gold == 24 &&
            Find(first, Compensate) == null && Find(first, Redeem) is { IsEnabled: true },
            "The local owner's free settlement removes only their compensation and leaves their valid redemption.");
        Require(vault.LedgerStage(second) == 1 && Find(second, Settle) is { IsEnabled: true } &&
            Find(second, Compensate) is { IsEnabled: false } && Choices(second).Count == 0 &&
            !JigsawNativeExploration.NativeFlowFinished(session, first.NetId) &&
            !JigsawNativeExploration.NativeFlowFinished(session, second.NetId) &&
            !JigsawNativeExploration.MarkLocalExit(session, canTravel: true),
            "The free local choice cannot complete either owner while they still have legal options.");
        Require(await Receive(second, Find(second, Settle)!) && vault.LedgerStage(second) == 3 &&
            Find(second, Redeem) is { IsEnabled: true } && !JigsawNativeExploration.NativeFlowFinished(session, second.NetId),
            "The native receiver runs the second owner's free settlement and leaves their own valid redemption.");
        Require(await Local(first, Redeem) && first.Gold == 12 && CountRelic(first, pawn) == 1 &&
            second.Gold == 24 && CountRelic(second, pawn) == 0,
            "The first owner can follow settlement with redemption without affecting the second owner's pawn.");
        Require(await Local(first, Options(first).OfType<HealRestSiteOption>().Single().OptionId) &&
            JigsawNativeExploration.NativeFlowFinished(session, first.NetId) &&
            !JigsawNativeExploration.NativeFlowFinished(session, second.NetId),
            "Native Heal ends only the first owner's available choices.");
#if !STS2_PUBLIC
        Require(!allCompleted.IsCompleted, "The beta all-owner completion is still pending while the second owner can redeem.");
#endif
        Require(await Receive(second, Find(second, Redeem)!) && second.Gold == 12 && CountRelic(second, pawn) == 1 &&
            await Receive(second, Options(second).OfType<HealRestSiteOption>().Single()) &&
            Options(first).Count == 0 && Options(second).Count == 0 && JigsawNativeExploration.NativeFlowFinished(session, second.NetId),
            "The second owner can still redeem exactly once and then finish by healing.");
#if !STS2_PUBLIC
        await allCompleted.WaitAsync(TimeSpan.FromSeconds(3));
        Require(allCompleted.IsCompletedSuccessfully,
            "The beta all-owner completion succeeds after the second native Heal clears their final options.");
#endif
    });

    private static Task Detour(string path) => WithRest(path, false, (vault, native) =>
    {
        var player = native.Players[0];
        vault.Stage.SetValue(vault.State(player), 1);
        vault.AddLedger(player, 1f);
        vault.Pawned(player).Add((ModelDb.Relic<Anchor>().Id, 10));
        vault.Pawned(player).Add((ModelDb.Relic<BagOfPreparation>().Id, 100));
        player.Gold = 24;
    }, async (vault, session) =>
    {
        var native = session.Native;
        var map = session.Map!;
        var player = native.Players[0];
        var redeemed = ModelDb.Relic<Anchor>().Id;
        var outstanding = ModelDb.Relic<BagOfPreparation>().Id;
        Require(Find(player, RedeemSecond) is { IsEnabled: false } && await Local(player, Redeem) &&
            await Local(player, Settle) && vault.LedgerStage(player) == 3 && CountRelic(player, vault.LetterId) == 0,
            "One pawn is redeemed and the one-point ledger closes without a letter at the hunted direct fire.");
        Require(await Local(player, Options(player).OfType<HealRestSiteOption>().Single().OptionId) &&
            JigsawNativeExploration.NativeFlowFinished(session, player.NetId),
            "Native Heal ends the direct-fire turn while the expensive pawn stays unredeemed.");
        Ok(map.CompleteRoom(map.CreateSave().NextEntry));
        await RunManager.Instance.EnterRoom(new MapRoom());
        var detour = map.BeginEnter(5)!;
        Ok(map.ConfirmEnter(detour.Id));
        Require(map.CurrentRoomHunted && !map.AtSettlementRest, "Node 5 is a hunted rest site without the first Boss edge.");
        vault.AddLedger(player, 4f);
        player.Gold = 150;
        await EnterNativeRest(native);
        Require(!Options(player).Any(JigsawVaultRestServices.Allows) && vault.HalfPoints(player) == 10 &&
            vault.Pawned(player).Single() == (outstanding, 100) && CountRelic(player, vault.LetterId) == 0,
            "The detour offers none of the three services even with a letter-worthy score and an affordable pawn.");
        Require(await Local(player, Options(player).OfType<HealRestSiteOption>().Single().OptionId) &&
            JigsawNativeExploration.NativeFlowFinished(session, player.NetId),
            "The detour completes through its available native Heal.");
        Ok(map.CompleteRoom(detour.Id));
        await RunManager.Instance.EnterRoom(new MapRoom());
        // RunState.FromSerializable requires the native ActModel room sets that a real run generates before saving.
        RunManager.Instance.GenerateRooms();
        JigsawCheckpoint.Capture(native, map);
        var saved = RunManager.Instance.ToSave(null);
        JigsawSaveSource.CaptureDocument(saved, native);
        var copy = JigsawSaveSource.Copy(saved);
        RunManager.Instance.CleanUp(false);
        var restored = RunState.FromSerializable(copy);
        await RunManager.Instance.SetUpSavedSingleplayer(restored, copy);
        LocalContext.NetId = restored.Players[0].NetId;
        await RunManager.Instance.GenerateMap();
        await RunManager.Instance.LoadIntoLatestMapCoord(null);
        var reloaded = JigsawNativeSession.Current!.Map!;
        var owner = restored.Players[0];
        Require(reloaded.Steps == 4 && reloaded.RemainingSteps == 0 && reloaded.HuntingActive &&
            reloaded.Completed.Contains(3) && !reloaded.AvailableDestinations.Contains(3) && !reloaded.AtSettlementRest,
            "The restored checkpoint preserves the detour and the consumed Boss-adjacent fire.");
        Require(vault.LedgerStage(owner) == 3 && vault.HalfPoints(owner) == 10 && owner.Gold == 150 &&
            vault.Pawned(owner).Single() == (outstanding, 100) && CountRelic(owner, redeemed) == 1 &&
            CountRelic(owner, outstanding) == 0 && CountRelic(owner, vault.LetterId) == 0 &&
            !RestSiteOption.Generate(owner).Any(JigsawVaultRestServices.Allows),
            "A new native owner restores the saved ticket and inventory without either retroactive reward.");
    });

    private static void CheckButton(RestSiteOption option, bool clickable)
    {
        JigsawHuntingNativeTests.RegisterScripts();
        var button = NRestSiteButton.Create(option);
        try
        {
            bool unclickable = (bool)AccessTools.Field(typeof(NRestSiteButton), "_isUnclickable").GetValue(button)!;
            Require(unclickable == !clickable,
                $"The real Create button for {option.OptionId} follows its native eligibility and the hunted allow-list.");
        }
        finally { button.Free(); }
    }

    private static JigsawRun HuntedDirectFire(ulong[] owners)
    {
        var map = JigsawRun.CreateForAct(JigsawSettlement.Vault, 75, 15, false, owners);
        foreach (ulong owner in owners) Ok(map.ChooseEnd(owner, EndChoice.Automatic));
        Ok(map.FinishAutomatic(map.AutomaticOperation!, JigsawAutomatic.Solve(map, 0)));
        foreach (ulong owner in owners) Ok(map.CompleteAncient(owner));
        foreach (ulong owner in owners) Ok(map.Continue(owner));
        Ok(map.SetRemainingSteps(2));
        foreach (int node in new[] { 1, 2, 3 })
        {
            var entry = map.BeginEnter(node)!;
            Ok(map.ConfirmEnter(entry.Id));
            if (node != 3) Ok(map.CompleteRoom(entry.Id));
        }
        Require(map.DirectRest() == 3 && map.AtSettlementRest && map.CurrentRoomHunted,
            "The third visit is the directly connected first-Boss fire after the step budget runs out.");
        return map;
    }

    private static void Start(RunState native, INetGameService service)
    {
        RunManager.Instance.SetUpTest(native, service);
        RunManager.Instance.CombatReplayWriter.IsEnabled = false;
        LocalContext.NetId = service.NetId;
    }

    private static async Task EnterNativeRest(RunState native)
    {
        native.AppendToMapPointHistory(MapPointType.RestSite, RoomType.RestSite, null);
        await RunManager.Instance.EnterRoom(new RestSiteRoom());
        Require(native.CurrentRoom is RestSiteRoom && native.CurrentRoomCount == 1,
            "Native entry creates the single root rest room and generates its options.");
    }

    private static async Task WithRest(string path, bool twoOwners, Action<VaultApi, RunState> prepare,
        Func<VaultApi, JigsawNativeSession, Task> test)
    {
        using var vault = new VaultApi(path);
        using var atlases = HeadlessTestSetup.LoadAtlases("card_atlas", "relic_atlas", "ui_atlas", "compressed");
        using var events = HeadlessCombatInProgress.EnterEvent();
        var profile = SaveManager.Instance.Progress;
        var previousNetId = LocalContext.NetId;
        var host = new Harmony("AllMatters.Tests.VaultRest");
        NetHostGameService? server = null;
        NetClientGameService? client = null;
        try
        {
            var progressContext = new DeserializationContext();
            var progress = JsonSerializer.SerializeToNode(profile.ToSerializable(), CompleteJson)!;
            SaveManager.Instance.Progress = ProgressState.FromSerializable(
                JsonSerializer.Deserialize<SerializableProgress>(progress.ToJsonString(), CompleteJson)!, progressContext);
            Require(!progressContext.Errors.Any(), "The isolated native progress profile deserializes cleanly.");
            host.Patch(AccessTools.Method(typeof(SaveManager), nameof(SaveManager.SaveProgressFile), []),
                prefix: new HarmonyMethod(typeof(JigsawVaultRestTests), nameof(SkipProfileWrite)));
            if (twoOwners) (server, client) = await JigsawHuntingGraveyardTests.ConnectOwners();
            ulong[] owners = twoOwners ? [server!.NetId, client!.NetId] : [1UL];
            var players = owners.Select(id => Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, id)).ToArray();
            var native = RunState.CreateForTest(players, acts: [vault.Act], seed: "VAULT_REST_120");
            Start(native, server is null ? new NetSingleplayerGameService() : server);
            foreach (var player in players) player.AddRelicInternal(vault.NewTicket());
            JigsawCheckpoint.Capture(native, HuntedDirectFire(owners));
            JigsawNativeSession.Restore(native);
            prepare(vault, native);
            await EnterNativeRest(native);
            Require(players.All(JigsawHuntingServices.RestBlocked), "The native root belongs to the hunted Vault fire for every owner.");
            await test(vault, JigsawNativeSession.Current!);
        }
        finally
        {
            try { RunManager.Instance.CleanUp(false); }
            finally
            {
                if (client?.IsConnected == true) client.Disconnect(NetError.Quit);
                if (server?.IsConnected == true) server.Disconnect(NetError.Quit);
                host.UnpatchAll(host.Id);
                SaveManager.Instance.Progress = profile;
                LocalContext.NetId = previousNetId;
            }
        }
    }

    private sealed class VaultApi : IDisposable
    {
        private readonly List<Type> injected = [];
        private readonly IList subscribers = (IList)AccessTools.Field(typeof(ModHelper), "_runHookSubscribers").GetValue(null)!;
        private readonly object[] oldSubscribers;
        private readonly FieldInfo hookRun;
        private readonly object? oldHookRun;
        private readonly PropertyInfo hookInstance;
        private readonly object? oldHookInstance;
        private readonly HashSet<Player> freeRestActions;
        private readonly Player[] oldFreeRestActions;
        private readonly Type ticket;
        private readonly MethodInfo get;
        private readonly MethodInfo addLedger;
        private readonly PropertyInfo ledgerHalfPoints;
        private readonly PropertyInfo pawned;
#if !STS2_PUBLIC
        private readonly Dictionary<Type, List<PropertyInfo>> savedPropertyCache;
        private readonly bool addedTicketProperties;
#endif
        internal ActModel Act { get; }
        internal ModelId LetterId { get; }
        internal PropertyInfo Stage { get; }
        internal PropertyInfo CasesShattered { get; }

        internal VaultApi(string path)
        {
            var load = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!;
            var fullPath = System.IO.Path.GetFullPath(path);
            var name = AssemblyName.GetAssemblyName(fullPath).Name;
            var assembly = load.Assemblies.SingleOrDefault(candidate => candidate.GetName().Name == name) ?? load.LoadFromAssemblyPath(fullPath);
            Type Type(string name) => assembly.GetType("TreasureVault." + name, throwOnError: true)!;
            var hook = Type("Events.VaultEventHooks");
            hookRun = AccessTools.Field(hook, "_run");
            hookInstance = AccessTools.Property(hook, "Instance");
            oldHookRun = hookRun.GetValue(null);
            oldHookInstance = hookInstance.GetValue(null);
            freeRestActions = (HashSet<Player>)AccessTools.Field(hook, "_freeRestAction").GetValue(null)!;
            oldFreeRestActions = freeRestActions.ToArray();
            oldSubscribers = subscribers.Cast<object>().ToArray();
            ticket = Type("Core.VaultAdmissionTicket");
            var act = Type("Core.Acts.TreasureVault");
            var letter = Type("Relics.DarvsLetter");
            var state = Type("Core.VaultRunState");
            get = AccessTools.Method(state, "Get", [typeof(Player)]);
            addLedger = AccessTools.Method(state, "AddLedger", [typeof(Player), typeof(float)]);
            Stage = AccessTools.Property(state, "LedgerStage");
            ledgerHalfPoints = AccessTools.Property(state, "LedgerHalfPoints");
            CasesShattered = AccessTools.Property(state, "CasesShattered");
            pawned = AccessTools.Property(state, "PawnedRelics");
#if !STS2_PUBLIC
            // The headless host scanned saved fields before loading the optional Workshop DLL.
            savedPropertyCache = (Dictionary<Type, List<PropertyInfo>>)AccessTools.Field(
                typeof(MegaCrit.Sts2.Core.Multiplayer.Serialization.ModelIdSerializationCache), "_savedPropertyCache").GetValue(null)!;
            addedTicketProperties = savedPropertyCache.TryAdd(ticket, ticket.GetProperties()
                .Where(property => property.IsDefined(typeof(MegaCrit.Sts2.Core.Saves.Runs.SavedPropertyAttribute))).ToList());
#endif
            try
            {
                freeRestActions.Clear();
                // A native save serializes the generated Vault event and encounter tables. Inject every concrete
                // Workshop model before GenerateRooms, matching the game's model discovery order instead of only
                // the three types used by the rest-site assertions.
                foreach (var type in assembly.GetTypes()
                    .Where(type => !type.IsAbstract && typeof(AbstractModel).IsAssignableFrom(type))
                    .Where(type =>
                    {
                        string ns = type.Namespace ?? string.Empty;
                        bool modelNamespace = ns == "TreasureVault.Core" || ns.StartsWith("TreasureVault.Core.Acts", StringComparison.Ordinal) ||
                            ns.StartsWith("TreasureVault.Events", StringComparison.Ordinal) ||
                            ns.StartsWith("TreasureVault.Relics", StringComparison.Ordinal) ||
                            ns.StartsWith("TreasureVault.Monsters", StringComparison.Ordinal);
                        return modelNamespace && type.Name != "VaultEventHooks" &&
                            !type.Name.EndsWith("Hooks", StringComparison.Ordinal) &&
                            !type.Name.EndsWith("Proxy", StringComparison.Ordinal) &&
                            !type.Name.EndsWith("Patch", StringComparison.Ordinal) &&
                            !type.Name.EndsWith("Registry", StringComparison.Ordinal);
                    })
                    .OrderBy(type => type.FullName, StringComparer.Ordinal))
                {
                    if (ModelDb.Contains(type)) continue;
                    ModelDb.Inject(type);
                    injected.Add(type);
                }
                Act = ModelDb.GetById<ActModel>(ModelDb.GetId(act));
                LetterId = ModelDb.GetId(letter);
                Activator.CreateInstance(hook);
                var subscribe = AccessTools.Method(hook, "Subscribe", [typeof(RunState)]);
                var register = AccessTools.Method(typeof(ModHelper), "SubscribeForRunStateHooks");
                register.Invoke(null, ["TreasureVault", subscribe.CreateDelegate(register.GetParameters()[1].ParameterType)]);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal RelicModel NewTicket() => ModelDb.GetById<RelicModel>(ModelDb.GetId(ticket)).ToMutable();
        internal object State(Player player) => get.Invoke(null, [player])!;
        internal int LedgerStage(Player player) => (int)Stage.GetValue(State(player))!;
        internal int HalfPoints(Player player) => (int)ledgerHalfPoints.GetValue(State(player))!;
        internal void AddLedger(Player player, float points) => addLedger.Invoke(null, [player, points]);
        internal List<(ModelId Id, int Price)> Pawned(Player player) => (List<(ModelId, int)>)pawned.GetValue(State(player))!;

        public void Dispose()
        {
            subscribers.Clear();
            foreach (object subscriber in oldSubscribers) subscribers.Add(subscriber);
            hookInstance.SetValue(null, oldHookInstance);
            hookRun.SetValue(null, oldHookRun);
            freeRestActions.Clear();
            freeRestActions.UnionWith(oldFreeRestActions);
            foreach (var type in injected) ModelDb.Remove(type);
#if !STS2_PUBLIC
            if (addedTicketProperties) savedPropertyCache.Remove(ticket);
#endif
        }
    }

    private sealed class UnrelatedVaultOption(Player player) : RestSiteOption(player)
    {
        internal int Executions;
        public override string OptionId => "VAULT_UNRELATED";
        public override Task<bool> OnSelect()
        {
            Executions++;
            return Task.FromResult(true);
        }
    }
}
