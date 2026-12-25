using System.Reflection;
using System.Runtime.Loader;
using AllMatters.Jigsaw;
using AllMatters.Monsters;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

internal static class JigsawHuntingShameEliteTests
{
    private const string FuneralEncounter = "TheShame.Monsters.ShameFuneralFrameElite";
    private const string DimensionsEncounter = "TheShame.Monsters.ShameQualifiedDimensionsElite";
    private const string OverseerEncounter = "TheShame.Monsters.ShameUnsignedOverseerElite";
    private const string WalkingBedEncounter = "TheShame.Monsters.ShameWalkingBedWeak";
    private const string WhaleBossEncounter = "TheShame.Monsters.ShameLastPageWhaleBoss";

    private const string FuneralFrame = "TheShame.Monsters.ShameFuneralFrame";
    private const string LiftingHand = "TheShame.Monsters.ShameLiftingHand";
    private const string MeasuringKnight = "TheShame.Monsters.ShameMeasuringKnight";
    private const string Counterweight = "TheShame.Monsters.ShameCounterweightAttendant";
    private const string Overseer = "TheShame.Monsters.ShameUnsignedOverseer";
    private const string BlankCast = "TheShame.Monsters.ShameBlankCast";
    private const string BedfootHound = "TheShame.Monsters.ShameBedfootHound";
    private const string LastPageWhale = "TheShame.Monsters.ShameLastPageWhale";

    private static readonly string[] AllShameTypes =
    [
        JigsawHuntingShame.ActType,
        JigsawHuntingShame.StallType,
        FuneralEncounter,
        DimensionsEncounter,
        OverseerEncounter,
        WalkingBedEncounter,
        WhaleBossEncounter,
        FuneralFrame,
        LiftingHand,
        MeasuringKnight,
        Counterweight,
        Overseer,
        BlankCast,
        BedfootHound,
        LastPageWhale,
        "TheShame.Monsters.ShameNeedsRepairPower",
        "TheShame.Monsters.ShameRepairLockPower",
        "TheShame.Monsters.ShameFourHandsPower",
        "TheShame.Monsters.ShameLiftingHandPower",
        "TheShame.Monsters.ShameRulerPower",
        "TheShame.Monsters.ShameRetractPower",
        "TheShame.Monsters.ShameLoosePagesPower"
    ];

    internal static IEnumerable<(string Name, Func<Task> Test)> Cases
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ALLMATTERS_SHAME_DLL")))
            {
                yield return ("Jigsaw hunting Shame elite funeral frame empowers lifting hands only", RealFuneralFrame);
                yield return ("Jigsaw hunting Shame elite qualified dimensions grants one Buffer each", RealQualifiedDimensions);
                yield return ("Jigsaw hunting Shame elite unsigned overseer reinforces blank cast on left in two-player loopback", RealUnsignedOverseerLoopback);
                yield return ("Jigsaw hunting Shame elite boundaries skip unhunted elites normal and boss encounters", RealBoundaries);
            }
            yield return ("Jigsaw hunting Shame elite missing mod returns safely", MissingModReturnsSafely);
        }
    }

    private static Assembly? LoadShame()
    {
        var path = Environment.GetEnvironmentVariable("ALLMATTERS_SHAME_DLL");
        return string.IsNullOrWhiteSpace(path) || !File.Exists(path)
            ? null
            : AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!.LoadFromAssemblyPath(Path.GetFullPath(path));
    }

    private static async Task RealFuneralFrame()
    {
        var assembly = LoadShame();
        if (assembly == null)
            return;
        using var models = InjectShame(assembly);
        var stallType = assembly.GetType(JigsawHuntingShame.StallType, true)!;
        using var fixture = await StartBattle(assembly, FuneralEncounter, hunted: true, JigsawRoom.Elite, playerCount: 1, "SHAME_ELITE_FUNERAL");

        NativeEventTests.Check(JigsawHuntingShameElites.IsEliteEncounter(fixture.Encounter) &&
            JigsawHuntingShameElites.IsHuntedElite(fixture.Run, fixture.Encounter),
            "Funeral frame encounter is recognized as a hunted Shame elite.");
        NativeEventTests.Check(!JigsawHuntingShameElites.NeedsReinforcement(fixture.Encounter, fixture.Run),
            "Funeral frame does not request Blank Cast reinforcement.");

        var members = fixture.Encounter.MonstersWithSlots.Select(pair => pair.Item1).ToArray();
        var hands = members.Where(m => m.GetType().FullName == LiftingHand).ToArray();
        var frame = members.Single(m => m.GetType().FullName == FuneralFrame);
        NativeEventTests.Check(hands.Length == 4 && members.Length == 5,
            "Funeral frame formation has one frame and four lifting hands without additions.");
        NativeEventTests.Check(members.All(m => m.GetType().FullName != BlankCast && m is not FungusBeast),
            "Funeral frame has neither Blank Cast nor Fungus Beast.");

        foreach (var hand in hands)
        {
            NativeEventTests.Check(hand.Creature.MaxHp > 0, "Lifting hand has positive MaxHp.");
            NativeEventTests.Check(hand.Creature.HasPower<BarricadePower>() && hand.Creature.GetPowerAmount<BarricadePower>() == 1,
                "Each lifting hand receives exactly one BarricadePower.");
            NativeEventTests.Check(hand.Creature.Block == hand.Creature.MaxHp,
                "Each lifting hand gains Block equal to MaxHp.");
            NativeEventTests.Check(!hand.Creature.HasPower<BufferPower>(),
                "Lifting hands never receive BufferPower.");
        }
        NativeEventTests.Check(!frame.Creature.HasPower<BarricadePower>() && !frame.Creature.HasPower<BufferPower>() &&
            frame.Creature.Block == 0,
            "The funeral frame body itself receives neither Barricade, Buffer, nor full-HP Block.");
        CheckNoStall(fixture.Players, stallType);

        await Hook.BeforeCombatStart(fixture.Run, fixture.Combat);
        foreach (var member in members)
            await member.AfterAddedToRoom();
        foreach (var hand in hands)
        {
            NativeEventTests.Check(hand.Creature.GetPowerInstances<BarricadePower>().Count() == 1 &&
                hand.Creature.GetPowerAmount<BarricadePower>() == 1 &&
                hand.Creature.Block == hand.Creature.MaxHp,
                "Re-running BeforeCombatStart and AfterAddedToRoom on lifting hands is idempotent.");
        }
    }

    private static async Task RealQualifiedDimensions()
    {
        var assembly = LoadShame();
        if (assembly == null)
            return;
        using var models = InjectShame(assembly);
        var stallType = assembly.GetType(JigsawHuntingShame.StallType, true)!;
        using var fixture = await StartBattle(assembly, DimensionsEncounter, hunted: true, JigsawRoom.Elite, playerCount: 1, "SHAME_ELITE_DIMENSIONS");

        NativeEventTests.Check(JigsawHuntingShameElites.IsEliteEncounter(fixture.Encounter) &&
            JigsawHuntingShameElites.IsHuntedElite(fixture.Run, fixture.Encounter),
            "Qualified dimensions encounter is recognized as a hunted Shame elite.");
        NativeEventTests.Check(!JigsawHuntingShameElites.NeedsReinforcement(fixture.Encounter, fixture.Run),
            "Qualified dimensions does not request Blank Cast reinforcement.");

        var members = fixture.Encounter.MonstersWithSlots.Select(pair => pair.Item1).ToArray();
        var knight = members.Single(m => m.GetType().FullName == MeasuringKnight);
        var attendant = members.Single(m => m.GetType().FullName == Counterweight);
        NativeEventTests.Check(members.Length == 2 &&
            members.All(m => m.GetType().FullName != BlankCast && m is not FungusBeast),
            "Qualified dimensions keeps its exact two members without Blank Cast or Fungus Beast.");

        foreach (var member in new[] { knight, attendant })
        {
            NativeEventTests.Check(member.Creature.HasPower<BufferPower>() && member.Creature.GetPowerAmount<BufferPower>() == 1,
                $"{member.GetType().Name} receives exactly one BufferPower.");
            NativeEventTests.Check(!member.Creature.HasPower<BarricadePower>() && member.Creature.Block == 0,
                $"{member.GetType().Name} receives neither BarricadePower nor opening Block.");
        }
        CheckNoStall(fixture.Players, stallType);

        await Hook.BeforeCombatStart(fixture.Run, fixture.Combat);
        foreach (var member in members)
            await member.AfterAddedToRoom();
        foreach (var member in new[] { knight, attendant })
        {
            NativeEventTests.Check(member.Creature.GetPowerAmount<BufferPower>() == 1 &&
                !member.Creature.HasPower<BarricadePower>(),
                $"Re-running BeforeCombatStart and AfterAddedToRoom on {member.GetType().Name} keeps BufferPower at 1.");
        }
    }

    private static async Task RealUnsignedOverseerLoopback()
    {
        var assembly = LoadShame();
        if (assembly == null)
            return;
        using var models = InjectShame(assembly);
        var stallType = assembly.GetType(JigsawHuntingShame.StallType, true)!;
        using var fixture = await StartBattle(assembly, OverseerEncounter, hunted: true, JigsawRoom.Elite, playerCount: 2, "SHAME_ELITE_OVERSEER");

        NativeEventTests.Check(fixture.HasLoopback, "Unsigned overseer runs on a live two-player loopback session.");
        NativeEventTests.Check(JigsawHuntingShameElites.IsEliteEncounter(fixture.Encounter) &&
            JigsawHuntingShameElites.IsHuntedElite(fixture.Run, fixture.Encounter),
            "Unsigned overseer encounter is recognized as a hunted Shame elite.");

        var pairs = fixture.Encounter.MonstersWithSlots;
        var blankIndex = -1;
        var overseerIndex = -1;
        for (int i = 0; i < pairs.Count; i++)
        {
            if (pairs[i].Item1.GetType().FullName == BlankCast) blankIndex = i;
            if (pairs[i].Item1.GetType().FullName == Overseer) overseerIndex = i;
        }
        NativeEventTests.Check(pairs.Count == 2 &&
            pairs.Count(pair => pair.Item1.GetType().FullName == BlankCast) == 1 &&
            pairs.Count(pair => pair.Item1.GetType().FullName == Overseer) == 1,
            "Unsigned overseer formation contains exactly one Blank Cast and one Unsigned Overseer.");
        if (!fixture.Encounter.HasScene)
        {
            NativeEventTests.Check(blankIndex == 0 && blankIndex < overseerIndex && pairs[blankIndex].Item2 == null,
                "Without an authored scene, Blank Cast is inserted at index 0 to the left of Unsigned Overseer.");
        }
        else
        {
            NativeEventTests.Check(pairs[blankIndex].Item2 == JigsawHuntingCombat.AdditionSlot &&
                JigsawHuntingCombat.HasLayout(fixture.Encounter),
                "With an authored scene, Blank Cast uses JigsawHuntingCombat.AdditionSlot and registers layout.");
        }

        foreach (var (monster, _) in pairs)
        {
            NativeEventTests.Check(monster is not FungusBeast &&
                !monster.Creature.HasPower<BarricadePower>() && !monster.Creature.HasPower<BufferPower>(),
                $"{monster.GetType().Name} receives neither Barricade, Buffer, nor Fungus Beast.");
        }
        CheckNoStall(fixture.Players, stallType);

        NativeEventTests.Check(!JigsawHuntingShameElites.NeedsReinforcement(fixture.Encounter, fixture.Run),
            "Once reinforced, NeedsReinforcement returns false.");
        bool refusedDuplicate = false;
        try { fixture.Encounter.GenerateMonstersWithSlots(fixture.Run); }
        catch (InvalidOperationException) { refusedDuplicate = true; }
        NativeEventTests.Check(refusedDuplicate &&
            fixture.Encounter.MonstersWithSlots.Count(pair => pair.Item1.GetType().FullName == BlankCast) == 1,
            "Repeated GenerateMonstersWithSlots is rejected without adding a second Blank Cast.");

        JigsawNativeSession.Restore(fixture.Run);
        NativeEventTests.Check(!JigsawHuntingShameElites.NeedsReinforcement(fixture.Encounter, fixture.Run) &&
            fixture.Encounter.MonstersWithSlots.Count(pair => pair.Item1.GetType().FullName == BlankCast) == 1,
            "Restoring the two-player checkpoint preserves a single Blank Cast without duplicating it.");

        await Hook.BeforeCombatStart(fixture.Run, fixture.Combat);
        foreach (var (monster, _) in fixture.Encounter.MonstersWithSlots)
            await monster.AfterAddedToRoom();
        NativeEventTests.Check(fixture.Encounter.MonstersWithSlots.All(pair =>
            !pair.Item1.Creature.HasPower<BarricadePower>() && !pair.Item1.Creature.HasPower<BufferPower>()),
            "Re-running BeforeCombatStart and AfterAddedToRoom on unsigned overseer enemies stays unbuffed.");
    }

    private static async Task RealBoundaries()
    {
        var assembly = LoadShame();
        if (assembly == null)
            return;
        using var models = InjectShame(assembly);
        var stallType = assembly.GetType(JigsawHuntingShame.StallType, true)!;

        foreach (var encounterName in new[] { FuneralEncounter, DimensionsEncounter, OverseerEncounter })
        {
            using var fixture = await StartBattle(assembly, encounterName, hunted: false, JigsawRoom.Elite, playerCount: 1, $"SHAME_UNHUNTED_{encounterName}");
            NativeEventTests.Check(!JigsawHuntingShameElites.IsHuntedElite(fixture.Run, fixture.Encounter) &&
                !JigsawHuntingShameElites.NeedsReinforcement(fixture.Encounter, fixture.Run),
                $"Unhunted {encounterName} is excluded from elite reinforcement and buffs.");
            foreach (var (monster, _) in fixture.Encounter.MonstersWithSlots)
            {
                NativeEventTests.Check(monster.GetType().FullName != BlankCast &&
                    !monster.Creature.HasPower<BarricadePower>() &&
                    !monster.Creature.HasPower<BufferPower>() &&
                    monster.Creature.Block == 0,
                    $"Unhunted {encounterName} member {monster.GetType().Name} has no Blank Cast, Barricade, Buffer, or opening Block.");
            }
            CheckNoStall(fixture.Players, stallType);
        }

        using (var normal = await StartBattle(assembly, WalkingBedEncounter, hunted: true, JigsawRoom.Combat, playerCount: 1, "SHAME_ELITE_BOUNDARY_NORMAL"))
        {
            NativeEventTests.Check(!JigsawHuntingShameElites.IsHuntedElite(normal.Run, normal.Encounter) &&
                !JigsawHuntingShameElites.NeedsReinforcement(normal.Encounter, normal.Run) &&
                !JigsawHuntingCombat.IsNativeActThreeReinforcement(normal.Run),
                "Ordinary Shame combat does not trigger elite rules or Act III reinforcement.");
            foreach (var (monster, _) in normal.Encounter.MonstersWithSlots)
            {
                NativeEventTests.Check(monster.GetType().FullName != BlankCast &&
                    !monster.Creature.HasPower<BarricadePower>() && !monster.Creature.HasPower<BufferPower>(),
                    "Ordinary Shame combat receives neither Blank Cast nor elite buffs.");
            }
        }

        using (var boss = await StartBattle(assembly, WhaleBossEncounter, hunted: true, JigsawRoom.Boss, playerCount: 1, "SHAME_ELITE_BOUNDARY_BOSS"))
        {
            NativeEventTests.Check(!JigsawHuntingShameElites.IsHuntedElite(boss.Run, boss.Encounter) &&
                !JigsawHuntingShameElites.NeedsReinforcement(boss.Encounter, boss.Run) &&
                !JigsawHuntingCombat.IsNativeActThreeReinforcement(boss.Run),
                "Boss Shame combat does not trigger elite rules or Act III reinforcement.");
            foreach (var (monster, _) in boss.Encounter.MonstersWithSlots)
            {
                NativeEventTests.Check(monster.GetType().FullName != BlankCast &&
                    !monster.Creature.HasPower<BarricadePower>() && !monster.Creature.HasPower<BufferPower>(),
                    "Boss Shame combat receives neither Blank Cast nor elite buffs.");
            }
            CheckNoStall(boss.Players, stallType);
        }
    }

    private static Task MissingModReturnsSafely()
    {
        var run = RunState.CreateForTest([Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1)],
            [ModelDb.Act<Hive>()], seed: "SHAME_ELITE_MISSING_MOD");
        foreach (var roomType in new[] { RoomType.Monster, RoomType.Elite })
        {
            var encounter = ModelDb.AllEncounters.First(e => e.RoomType == roomType).ToMutable();
            NativeEventTests.Check(!JigsawHuntingShameElites.IsEliteEncounter(encounter) &&
                !JigsawHuntingShameElites.IsHuntedElite(run, encounter) &&
                !JigsawHuntingShameElites.NeedsReinforcement(encounter, run) &&
                JigsawHuntingShameElites.CreateBlankCast(encounter) == null,
                $"A non-Shame {roomType} encounter safely returns false/null without throwing.");
        }
        return Task.CompletedTask;
    }

    private static void CheckNoStall(IEnumerable<Player> players, Type stallType)
    {
        foreach (var player in players)
        {
            var cards = PileType.Hand.GetPile(player).Cards
                .Concat(PileType.Draw.GetPile(player).Cards)
                .Concat(PileType.Discard.GetPile(player).Cards)
                .Concat(PileType.Deck.GetPile(player).Cards);
            NativeEventTests.Check(cards.All(card => card.GetType() != stallType),
                $"Player {player.NetId} receives no ShameStall cards in this encounter.");
        }
    }

    private static async Task<BattleFixture> StartBattle(
        Assembly assembly,
        string encounterName,
        bool hunted,
        JigsawRoom targetRoom,
        int playerCount,
        string seed)
    {
        var actType = assembly.GetType(JigsawHuntingShame.ActType, true)!;
        var encounterType = assembly.GetType(encounterName, true)!;
        var players = Enumerable.Range(1, playerCount)
            .Select(id => Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, (ulong)id)).ToArray();
        var run = RunState.CreateForTest(players, [ModelDb.Act<Hive>()], seed: seed);
        ((IList<ActModel>)run.Acts)[0] = ModelDb.GetById<ActModel>(ModelDb.GetId(actType)).ToMutable();
        var encounter = ModelDb.GetById<EncounterModel>(ModelDb.GetId(encounterType)).ToMutable();
        var combat = new CombatState(encounter, run) { RoundNumber = 1 };
        foreach (var player in players)
        {
            combat.AddPlayer(player);
            player.ResetCombatState();
        }

        ulong? previousNetId = LocalContext.NetId;
        NetHostGameService? host = null;
        NetClientGameService? client = null;
        try
        {
            if (playerCount > 1)
            {
                (host, client) = await JigsawHuntingGraveyardTests.ConnectOwners();
                RunManager.Instance.SetUpTest(run, host);
            }
            else
            {
                RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService());
            }
            LocalContext.NetId = players[0].NetId;
            CombatManager.Instance.Reset(true);
            CombatManager.Instance.SetUpCombat(combat);
            run.PushRoom(new CombatRoom(combat));
            var map = ShameRoot(hunted, players.Select(player => player.NetId), targetRoom);
            JigsawCheckpoint.Capture(run, map);
            JigsawNativeSession.Restore(run);

            encounter.GenerateMonstersWithSlots(run);
            foreach (var (monster, slot) in encounter.MonstersWithSlots)
            {
                combat.AddCreature(combat.CreateCreature(monster, CombatSide.Enemy, slot));
                monster.SetUpForCombat();
                await monster.AfterAddedToRoom();
            }
            await Hook.BeforeCombatStart(run, combat);
            return new BattleFixture(run, encounter, combat, players, previousNetId, host, client);
        }
        catch
        {
            JigsawNativeSession.TryGet(run)?.Close();
            CombatManager.Instance.Reset(true);
            RunManager.Instance.CleanUp(false);
            LocalContext.NetId = previousNetId;
            if (client?.IsConnected == true) client.Disconnect(NetError.Quit);
            if (host?.IsConnected == true) host.Disconnect(NetError.Quit);
            throw;
        }
    }

    private sealed class BattleFixture(
        RunState run,
        EncounterModel encounter,
        CombatState combat,
        Player[] players,
        ulong? previousNetId,
        NetHostGameService? host,
        NetClientGameService? client) : IDisposable
    {
        public RunState Run { get; } = run;
        public EncounterModel Encounter { get; } = encounter;
        public CombatState Combat { get; } = combat;
        public Player[] Players { get; } = players;
        public bool HasLoopback => host != null && client != null;

        public void Dispose()
        {
            JigsawNativeSession.TryGet(Run)?.Close();
            CombatManager.Instance.Reset(true);
            RunManager.Instance.CleanUp(false);
            LocalContext.NetId = previousNetId;
            if (client?.IsConnected == true) client.Disconnect(NetError.Quit);
            if (host?.IsConnected == true) host.Disconnect(NetError.Quit);
        }
    }

    private static IDisposable InjectShame(Assembly assembly)
    {
        var types = AllShameTypes.Select(name => assembly.GetType(name, true)!).ToArray();
        var added = types.Where(type => !ModelDb.Contains(type)).ToArray();
        foreach (var type in added)
            ModelDb.Inject(type);

        var table = LocManager.Instance.GetTable("monsters");
        var translations = (Dictionary<string, string>)typeof(LocTable)
            .GetField("_translations", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(table)!;
        var addedKeys = new List<string>();
        foreach (var type in types.Where(t => typeof(MonsterModel).IsAssignableFrom(t)))
        {
            string key = ModelDb.GetId(type).Entry + ".name";
            if (!table.HasEntry(key) && translations.TryAdd(key, type.Name))
                addedKeys.Add(key);
        }
        return new ShameScope(added, translations, addedKeys);
    }

    private sealed class ShameScope(Type[] types, Dictionary<string, string> translations, List<string> addedKeys) : IDisposable
    {
        public void Dispose()
        {
            foreach (var key in addedKeys)
                translations.Remove(key);
            foreach (var type in types)
                ModelDb.Remove(type);
        }
    }

    private static JigsawRun ShameRoot(bool hunted, IEnumerable<ulong> players, JigsawRoom targetRoom)
    {
        var map = JigsawRun.CreateForAct(null, 75, 13, false, players, players, isShameAct: true);
        foreach (ulong player in map.ActivePlayers) NativeEventTests.Check(map.ChooseEnd(player, EndChoice.Automatic).Success, "choose end");
        NativeEventTests.Check(map.FinishAutomatic(map.AutomaticOperation!, JigsawAutomatic.Solve(map, 0)).Success, "finish map");
        foreach (ulong player in map.ActivePlayers) NativeEventTests.Check(map.CompleteAncient(player).Success, "complete ancient");
        foreach (ulong player in map.ActivePlayers) NativeEventTests.Check(map.Continue(player).Success, "continue map");
        NativeEventTests.Check(map.SetRemainingSteps(hunted ? 0 : 100).Success, "steps");
        var previous = new Dictionary<int, int> { [0] = -1 };
        var queue = new Queue<int>([0]);
        while (queue.TryDequeue(out int current))
            foreach (var edge in map.Edges.Where(edge => edge.Touches(current)))
            {
                int next = edge.First == current ? edge.Second : edge.First;
                if (previous.TryAdd(next, current)) queue.Enqueue(next);
            }
        int target = map.Nodes.Where(node => node.Room == targetRoom).First(node => previous.ContainsKey(node.Id)).Id;
        var path = new List<int>();
        for (int node = target; node != 0; node = previous[node]) path.Add(node);
        path.Reverse();
        foreach (int node in path)
        {
            var entry = map.BeginEnter(node)!;
            NativeEventTests.Check(map.ConfirmEnter(entry.Id).Success, "confirm enter");
            if (node != target) NativeEventTests.Check(map.CompleteRoom(entry.Id).Success, "complete room");
        }
        return map;
    }
}
