using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using AllMatters.Jigsaw;
using AllMatters.Jigsaw.Presentation;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.RelicPools;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.TopBar;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

internal static class JigsawGraveyardTimeUiTests
{
    private static readonly List<Control> removedHoverOwners = [];

    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        if (System.Environment.GetEnvironmentVariable("ALLMATTERS_GRAVEYARD_DLL") is { Length: > 0 } path)
            yield return ("Jigsaw Graveyard top bar four periods, confirmed visits, legend and soul jar", () => Run(path));
    }

    private static void Check(bool condition, string message) => NativeEventTests.Check(condition, message);
    private static void Ok(JigsawResult result) => Check(result.Success, result.Reason);
    private static bool SkipReady() => false;
    private static bool SkipTopBarHotkeys(NButton __instance) => __instance is not NTopBarButton;
    private static void RecordHoverTipRemoval(Control owner) => removedHoverOwners.Add(owner);

    // The test host freezes relic pools before loading the optional assembly.
    // Extend the returned set without changing a shared native or mod cache.
    private static void IncludeJar(RelicPoolModel __instance, ref HashSet<ModelId> __result)
    {
        if (__instance is EventRelicPool)
            __result = new HashSet<ModelId>(__result) { new ModelId("RELIC", "GY_SOUL_JAR") };
    }

    private static async Task Run(string path)
    {
        // Exercise the native relic branch before installing the late-loaded jar fixture.
        _ = EnergyIconHelper.GetPrefix(ModelDb.Relic<BurningBlood>());
        var assembly = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!.LoadFromAssemblyPath(Path.GetFullPath(path));
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.ChangeExtension(path, ".json")));
        Console.WriteLine($"Graveyard UI {manifest.RootElement.GetProperty("version").GetString()} from {assembly.Location}");
        Check(ProjectSettings.LoadResourcePack(Path.ChangeExtension(path, ".pck"), false), "Mount the real Graveyard resource pack.");
        using var atlas = HeadlessTestSetup.LoadAtlases("relic_atlas");
        var clock = assembly.GetType("Graveyard.Core.GraveyardTimeOfDay", true)!;
        var start = AccessTools.Field(clock, "StartOverride");
        var previousStart = start.GetValue(null);
        var jarType = assembly.GetType("Graveyard.Core.Souls.GySoulJar", true)!;
        var soulType = assembly.GetType("Graveyard.Core.Souls.GraveyardSoulState", true)!;
        var refresh = AccessTools.Method(assembly.GetType("Graveyard.Core.Souls.GraveyardSoulUi", true)!, "Refresh");
        var originalLanguage = LocManager.Instance.Language;
        var native = RunState.CreateForTest([Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1)],
            acts: [ModelDb.Act<Overgrowth>()], seed: "GY_SLIP");
        var acts = (IList<ActModel>)native.Acts;
        var vanilla = acts[0];
        var graveyard = (ActModel)RuntimeHelpers.GetUninitializedObject(assembly.GetType("Graveyard.Core.Acts.Graveyard", true)!);
        var tree = (SceneTree)Engine.GetMainLoop();
        var window = tree.Root.Size;
        var bar = new NTopBar { Size = new(1280, 80) };
        var boss = new MegaCrit.sts2.Core.Nodes.TopBar.NTopBarBossIcon();
        var screen = new NMapScreen();
        var legend = new Control { Size = new(360, 520) };
        screen.AddChild(legend);
        AccessTools.Field(typeof(NMapScreen), "_mapLegend").SetValue(screen, legend);
        AccessTools.Field(typeof(NMapScreen), "_runState").SetValue(screen, native);
        var host = new Harmony("AllMatters.Tests.GraveyardSlip");
        var skip = new HarmonyMethod(typeof(JigsawGraveyardTimeUiTests), nameof(SkipReady));
        async Task Frame()
        {
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }
        void Legend(bool soulVisible, bool hideLegacy = false)
        {
            refresh.Invoke(null, [screen]);
            var soulRow = legend.GetNodeOrNull<Control>("GraveyardSoulRow");
            Check(soulRow != null && soulRow.Visible == soulVisible,
                $"GraveyardSoulRow visible should be {soulVisible}.");
            var legacyTimeRow = legend.GetNodeOrNull<Control>("GraveyardTimeRow");
            if (hideLegacy)
                Check(legacyTimeRow == null || !legacyTimeRow.Visible,
                    "The duplicate native GraveyardTimeRow stays hidden while SoulRow remains visible.");
        }
        try
        {
            tree.Root.Size = new(1280, 720);
            RunManager.Instance.SetUpTest(native, new NetSingleplayerGameService());
            RunManager.Instance.GenerateRooms();
            await RunManager.Instance.GenerateMap();
            acts[0] = graveyard;
            foreach (var type in new[] { typeof(NTopBar), typeof(NTopBarButton), typeof(NTopBarDeckButton) })
                host.Patch(AccessTools.Method(type, "_Ready"), prefix: skip);
#if STS2_PUBLIC
            host.Patch(AccessTools.Method(typeof(NTopBarDeckButton), "_ExitTree"), prefix: skip);
#endif
            foreach (var method in new[] { "_EnterTree", "_ExitTree" })
                host.Patch(AccessTools.Method(typeof(NButton), method),
                    prefix: new HarmonyMethod(typeof(JigsawGraveyardTimeUiTests), nameof(SkipTopBarHotkeys)));
            AccessTools.Property(typeof(NTopBar), "BossIcon").SetValue(bar, boss);
            foreach (var (property, x) in new[] { ("Map", 1040), ("Deck", 1110), ("Pause", 1180) })
            {
                var field = AccessTools.Property(typeof(NTopBar), property);
                var button = (Control)Activator.CreateInstance(field.PropertyType)!;
                button.Position = new(x, 8);
                button.Size = new(60, 54);
                bar.AddChild(button);
                field.SetValue(bar, button);
            }
            await HeadlessUiHost.Mount(bar);
            var slip = bar.GetNode<JigsawGraveyardTimeSlip>("AllMattersGraveyardTime");
            Check(!slip.Visible, "Ordinary Graveyard has no Jigsaw slip.");
            JigsawGraveyardTimeSlip.Attach(bar);
            Check(bar.GetChildren().OfType<JigsawGraveyardTimeSlip>().Count() == 1, "Reattaching never duplicates the slip.");
            Language("eng");
            Legend(true);
            var map = JigsawRun.Create(75);
            JigsawCheckpoint.Capture(native, map);
            JigsawNativeSession.Restore(native);
            map = JigsawNativeSession.Current!.Map!;
            await Frame();
            Check(!slip.Visible, "Editing leaves space for help.");
            Legend(true, true);
            Ok(map.ChooseEnd(1, EndChoice.Automatic));
            Ok(map.FinishAutomatic(map.AutomaticOperation!, JigsawAutomatic.Solve(map, 0)));
            start.SetValue(null, "morning");
            await Frame();
            Legend(true, true);
            Check(slip.Visible, "Ancient shows the initial period.");
            var row = slip.GetNode<Control>("GraveyardTimeRow");
            var title = row.GetNode<Label>("Title");
            var rule = row.GetNode<Label>("Rule");
            var next = row.GetNode<Label>("Next");
            Check(row.Position.Y >= 34f && title.Position.Y >= 10f && next.Position.Y >= 48f,
                "The time slip row and its text stay inside the paper body.");
            Check(title.Text == "Dawn" && !rule.Visible && row.MouseFilter != Control.MouseFilterEnum.Ignore && next.Text.Contains("3 rooms"),
                $"English Dawn text: {title.Text}, {rule.Text}, {next.Text}");
            Check(row.GetNode<TextureRect>("Paper").Texture != null && row.GetNode<TextureRect>("Icon").Texture != null,
                "The installed mod supplies the slip and period artwork.");
            var hoverFixture = new Harmony("AllMatters.Tests.GraveyardSlipHover");
            hoverFixture.Patch(AccessTools.Method(typeof(NHoverTipSet), nameof(NHoverTipSet.Remove), [typeof(Control)]),
                prefix: new HarmonyMethod(typeof(JigsawGraveyardTimeUiTests), nameof(RecordHoverTipRemoval)));
            try
            {
                removedHoverOwners.Clear();
                slip.UiStateProvider = () => new JigsawGraveyardTimeSlip.UiState(EventRoomVisible: true);
                await Frame();
                Check(!slip.Visible, "A visible event page hides the Jigsaw time slip.");
                Check(removedHoverOwners.Contains(row), "Hiding the slip for an event clears its native hover tip.");
                removedHoverOwners.Clear();
                slip.UiStateProvider = () => new JigsawGraveyardTimeSlip.UiState(EventRoomVisible: true, MapOpen: true);
                await Frame();
                Check(slip.Visible, "Opening the Jigsaw map from an event restores the slip.");
                removedHoverOwners.Clear();
                slip.UiStateProvider = () => new JigsawGraveyardTimeSlip.UiState(OverlayVisible: true);
                await Frame();
                Check(!slip.Visible && removedHoverOwners.Contains(row),
                    "A foreground overlay hides the slip and clears its hover tip.");
                slip.UiStateProvider = () => new JigsawGraveyardTimeSlip.UiState(SubmenuOpen: true);
                await Frame();
                Check(!slip.Visible, "An Escape submenu hides the slip.");
                slip.UiStateProvider = () => new JigsawGraveyardTimeSlip.UiState(EventRoomVisible: true, EventRoomInEmbeddedCombat: true);
                await Frame();
                Check(slip.Visible, "An event-embedded combat keeps the slip visible.");
                slip.UiStateProvider = null;
                await Frame();
                Check(slip.Visible, "The real runtime state keeps the slip visible in the uninitialized test host.");
            }
            finally
            {
                slip.UiStateProvider = null;
                hoverFixture.UnpatchAll(hoverFixture.Id);
            }
            Ok(map.CompleteAncient(1));
            Ok(map.Continue(1));
            Language("zhs");
            foreach (var (period, name, effect) in new[] { ("morning", "清晨", "8格挡"), ("afternoon", "下午", "前3回合获得1点力量"),
                ("night", "夜间", "20金币"), ("dusk", "黄昏", "战斗胜利回复5点生命") })
            {
                start.SetValue(null, period);
                await Frame();
                Check(title.Text == name && !rule.Visible && row.MouseFilter != Control.MouseFilterEnum.Ignore && next.Text.Contains("3个房间"),
                    $"Expected {name} and {effect}, got {title.Text}, {rule.Text}, {next.Text}.");
                Check(row.GetNode<TextureRect>("Icon").Texture.ResourcePath.EndsWith($"map_time_{period}.png"),
                    "The icon follows the displayed period.");
            }
            foreach (var scale in new[] { 1f, .75f })
            {
                bar.Scale = Vector2.One * scale;
                bar.Deck.Position = new(1110, scale == 1 ? 8 : 35);
                await Frame();
                var buttons = bar.Map.GetGlobalRect().Merge(bar.Deck.GetGlobalRect()).Merge(bar.Pause.GetGlobalRect());
                var bounds = slip.GetGlobalRect();
                Console.WriteLine($"Graveyard top bar scale={scale} buttons={buttons} slip={bounds}");
                Check(bounds.Position.Y >= buttons.End.Y + 80 * scale && bounds.End.X >= buttons.End.X &&
                    bounds.End.X <= bar.GetGlobalRect().End.X && bounds.Position.X >= 0,
                    $"Slip {bounds} must clear buttons {buttons} and remain in the top bar.");
            }
            int shop = map.AvailableDestinations.First();
            var cancelled = map.BeginEnter(shop)!;
            Ok(map.AbandonEntry(cancelled.Id));
            await Frame();
            Check(next.Text.Contains("3个房间"), "Cancelling a destination leaves the displayed countdown untouched.");
            for (int visit = 1; visit <= 3; visit++)
            {
                var entry = map.BeginEnter(shop)!;
                await Frame();
                Check(title.Text == "黄昏" && next.Text.Contains($"{4 - visit}个房间"), "Pending entry retains its countdown.");
                Ok(map.ConfirmEnter(entry.Id));
                Ok(map.RecordResolvedRoom(shop, JigsawRoom.Shop));
                Ok(map.CompleteRoom(entry.Id));
                await Frame();
            }
            Check(title.Text == "夜间" && next.Text.Contains("3个房间") && next.Text.Contains("清晨"), "The third visit rolls dusk into night.");
            Legend(true, true);
            VerifyJar(native, jarType, soulType);
            acts[0] = vanilla;
            await Frame();
            Check(!slip.Visible, "Returning to a vanilla act hides the slip.");
            acts[0] = graveyard;
            JigsawNativeSession.Current!.Close();
            await Frame();
            Check(!slip.Visible, "A closed session cannot leave a stale slip.");
            Legend(true);
        }
        finally
        {
            acts[0] = vanilla;
            start.SetValue(null, previousStart);
            bar.Free();
            boss.Free();
            screen.Free();
            host.UnpatchAll(host.Id);
            RunManager.Instance.CleanUp(false);
            LocManager.Instance.SetLanguage(originalLanguage);
            tree.Root.Size = window;
        }
    }

    private static void Language(string language)
    {
        LocManager.Instance.SetLanguage(language);
        foreach (var table in new[] { "map", "relics" })
        {
            string json = Godot.FileAccess.GetFileAsString($"res://Graveyard/localization/{language}/{table}.json");
            LocManager.Instance.GetTable(table).MergeWith(JsonSerializer.Deserialize<Dictionary<string, string>>(json)!);
        }
    }

    private static void VerifyJar(RunState native, Type jarType, Type soulType)
    {
        var previous = native.Modifiers;
        var pool = ModelDb.RelicPool<EventRelicPool>();
        var fixture = new Harmony("AllMatters.Tests.GraveyardJarMembership");
        bool injected = !ModelDb.Contains(jarType);
        try
        {
            if (injected)
                ModelDb.Inject(jarType);
            var canonicalJar = ModelDb.GetById<RelicModel>(ModelDb.GetId(jarType));
            fixture.Patch(AccessTools.PropertyGetter(typeof(RelicPoolModel), nameof(RelicPoolModel.AllRelicIds)),
                postfix: new HarmonyMethod(typeof(JigsawGraveyardTimeUiTests), nameof(IncludeJar)) { priority = Priority.Last });
            var state = (ModifierModel)Activator.CreateInstance(soulType)!;
            AccessTools.Method(soulType, "Add").Invoke(state, [1UL, 7]);
            AccessTools.Property(typeof(RunState), "Modifiers").SetValue(native, new ModifierModel[] { state });
            var jar = canonicalJar.ToMutable();
            jar.Owner = native.Players[0];
            Check(jar.ShowCounter && jar.DisplayAmount == 7, "The native jar shows seven souls.");
            var description = jar.HoverTip.Description;
            Check(description.Contains("7") && description.Contains("灵魂门"),
                $"The native jar explains soul gates and shows the current count: {description}");
            Check(ReferenceEquals(jar.Pool, pool), "The native jar resolves to the event relic pool.");
        }
        finally
        {
            fixture.UnpatchAll(fixture.Id);
            AccessTools.Property(typeof(RunState), "Modifiers").SetValue(native, previous);
            if (injected)
                ModelDb.Remove(jarType);
        }
    }
}
