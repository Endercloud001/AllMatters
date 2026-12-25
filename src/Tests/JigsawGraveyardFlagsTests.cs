using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using AllMatters.Jigsaw;
using AllMatters.Jigsaw.Presentation;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;

internal static class JigsawGraveyardFlagsTests
{
    internal static readonly (string Name, Func<Task> Test)[] Cases =
    [
        ("Jigsaw graveyard flags plan undirected shortest paths across cycles, folds, and no-edge adjacency without shortcuts", RoutePlanning),
        ("Jigsaw graveyard flags flip down when nodes complete and re-route remaining live flags", CompletedNodeFlipsFlag),
        ("Jigsaw graveyard flags enforce input priority, exit tools, panning, drawing, and zoom alignment in scene", SceneInputAndZoomAlignment),
        ("Jigsaw graveyard flag button keeps HBox minimum size and restores drawing width", FlagButtonHBoxLayout),
        .. OptionalRealGraveyardCases()
    ];

    private static IEnumerable<(string Name, Func<Task> Test)> OptionalRealGraveyardCases()
    {
        if (System.Environment.GetEnvironmentVariable("ALLMATTERS_GRAVEYARD_DLL") is { Length: > 0 } path)
        {
            yield return ("Jigsaw graveyard flags bind real Graveyard act in scene without view toggle button", () => RealGraveyardScene(path));
        }
    }

    private static void Check(bool value, string reason) => NativeEventTests.Check(value, reason);
    private static void Set(object owner, string field, object value) => AccessTools.Field(owner.GetType(), field).SetValue(owner, value);

    private static Vector2 ExpectedFlagFoot(JigsawNode node, Vector2 center, float cell, float side)
    {
        float offsetX = node.Room is JigsawRoom.Boss or JigsawRoom.SecondBoss
            ? 1.15f
            : node.Room == JigsawRoom.Ancient
                ? 0.85f
                : 0.48f;
        return center + new Vector2(side * offsetX * cell, 0.15f * cell);
    }

    private static void AssertNoWallShortcuts(IReadOnlyList<JigsawEdge> edges, IReadOnlyList<JigsawGraveyardFlags.FlagRoute> routes, string context)
    {
        foreach (var route in routes)
        {
            if (!route.Reachable)
            {
                Check(route.Path.Count == 0, $"{context}: unreachable flag {route.NodeId} must not emit a shortcut path.");
                continue;
            }
            Check(route.Path.Count >= 2 && route.Path[^1] == route.NodeId,
                $"{context}: reachable flag {route.NodeId} path must end at the flag node.");
            for (int i = 1; i < route.Path.Count; i++)
            {
                int a = route.Path[i - 1];
                int b = route.Path[i];
                Check(edges.Any(e => e.Connects(a, b)),
                    $"{context}: segment {a}->{b} on route to {route.NodeId} is not backed by an undirected edge.");
            }
        }
    }

    private static JigsawGraveyardFlags.FlagSnapshot Live(int nodeId, int order) =>
        new(nodeId, order, Live: true, PlantTime: 0f, FallTime: null);

    private static Task RoutePlanning()
    {
        // 1. Fold / U-turn where (0,0) and (0,1) are grid-adjacent with NO edge, and (1,0)-(1,1) have NO edge.
        JigsawNode[] foldNodes =
        [
            new(0, null, JigsawRoom.Ancient, new(0, 0)),
            new(1, 1, JigsawRoom.Combat, new(1, 0)),
            new(2, 1, JigsawRoom.Combat, new(2, 0)),
            new(3, 2, JigsawRoom.Rest, new(2, 1)),
            new(4, 2, JigsawRoom.Shop, new(1, 1)),
            new(5, 3, JigsawRoom.Elite, new(0, 1))
        ];
        // Deliberately mix edge endpoint directions to prove undirected traversal.
        JigsawEdge[] foldEdges =
        [
            new(1, 0),
            new(1, 2),
            new(3, 2),
            new(3, 4),
            new(5, 4)
        ];
        var foldSingle = JigsawGraveyardFlags.PlanRoutes(foldNodes, foldEdges, [0], [Live(5, 0)]);
        AssertNoWallShortcuts(foldEdges, foldSingle, "Fold single");
        Check(foldSingle.Count == 1 && foldSingle[0].Reachable && foldSingle[0].Path.SequenceEqual([0, 1, 2, 3, 4, 5]),
            "Fold routes all the way around actual edges instead of cutting across grid-adjacent (0,0)-(0,1).");

        // Out-of-order placement (5 flagged before 4) still orders cleanly along route distance.
        var foldMulti = JigsawGraveyardFlags.PlanRoutes(foldNodes, foldEdges, [0], [Live(5, 0), Live(4, 1)]);
        AssertNoWallShortcuts(foldEdges, foldMulti, "Fold multi");
        var route4 = foldMulti.Single(r => r.NodeId == 4);
        var route5 = foldMulti.Single(r => r.NodeId == 5);
        Check(route4.Number == 1 && route4.ParentNodeId == null && route4.Path.SequenceEqual([0, 1, 2, 3, 4]),
            "Closer node 4 becomes step 1 from completed node 0.");
        Check(route5.Number == 2 && route5.ParentNodeId == 4 && route5.Path.SequenceEqual([4, 5]),
            "Further node 5 chains from node 4 as step 2 even when placed first.");

        // 2. Cycle with equal-length paths: tie-breaking must be stable by node ID regardless of edge order.
        JigsawNode[] cycleNodes =
        [
            new(0, null, JigsawRoom.Ancient, new(0, 0)),
            new(1, 1, JigsawRoom.Combat, new(1, 1)),
            new(2, 1, JigsawRoom.Combat, new(2, 1)),
            new(3, 2, JigsawRoom.Combat, new(1, -1)),
            new(4, 2, JigsawRoom.Combat, new(2, -1)),
            new(5, 3, JigsawRoom.Elite, new(3, 0))
        ];
        JigsawEdge[] cycleEdgesA = [new(0, 3), new(3, 4), new(4, 5), new(0, 1), new(1, 2), new(2, 5)];
        JigsawEdge[] cycleEdgesB = [new(5, 2), new(2, 1), new(1, 0), new(5, 4), new(4, 3), new(3, 0)];
        var cycleA = JigsawGraveyardFlags.PlanRoutes(cycleNodes, cycleEdgesA, [0], [Live(5, 0)]);
        var cycleB = JigsawGraveyardFlags.PlanRoutes(cycleNodes, cycleEdgesB, [0], [Live(5, 0)]);
        AssertNoWallShortcuts(cycleEdgesA, cycleA, "Cycle A");
        AssertNoWallShortcuts(cycleEdgesB, cycleB, "Cycle B");
        Check(cycleA[0].Path.SequenceEqual([0, 1, 2, 5]) && cycleB[0].Path.SequenceEqual([0, 1, 2, 5]),
            "Equal-length cycle paths stably choose lower node IDs regardless of edge list order or direction.");

        // Multi-flag cycle: 2 and 4 both at distance 2 from 0; 5 is distance 1 from both -> tie-breaks parent to 2 (< 4).
        var cycleMulti = JigsawGraveyardFlags.PlanRoutes(cycleNodes, cycleEdgesA, [0], [Live(4, 0), Live(2, 1), Live(5, 2)]);
        AssertNoWallShortcuts(cycleEdgesA, cycleMulti, "Cycle multi");
        var c2 = cycleMulti.Single(r => r.NodeId == 2);
        var c4 = cycleMulti.Single(r => r.NodeId == 4);
        var c5 = cycleMulti.Single(r => r.NodeId == 5);
        Check(c2.Number == 1 && c2.ParentNodeId == null && c2.Path.SequenceEqual([0, 1, 2]), "Cycle flag 2 routes from 0.");
        Check(c4.Number == 1 && c4.ParentNodeId == null && c4.Path.SequenceEqual([0, 3, 4]), "Cycle flag 4 branches from 0 at equal distance.");
        Check(c5.Number == 2 && c5.ParentNodeId == 2 && c5.Path.SequenceEqual([2, 5]), "Cycle flag 5 stably picks parent 2 over 4.");

        // 3. Adjacent node with NO connecting edge (disconnected island) never produces a wall shortcut.
        JigsawNode[] islandNodes =
        [
            new(0, null, JigsawRoom.Ancient, new(0, 0)),
            new(9, 1, JigsawRoom.Combat, new(1, 0)) // Directly adjacent on grid, zero edges.
        ];
        var island = JigsawGraveyardFlags.PlanRoutes(islandNodes, [], [0], [Live(9, 0)]);
        AssertNoWallShortcuts([], island, "Disconnected adjacent island");
        Check(island.Count == 1 && !island[0].Reachable && island[0].Path.Count == 0,
            "Grid-adjacent node with no edge is marked unreachable with no shortcut line.");

        // 4. Empty completed set marks flags unreachable without crashing or inventing edges.
        var noSource = JigsawGraveyardFlags.PlanRoutes(foldNodes, foldEdges, [], [Live(1, 0)]);
        AssertNoWallShortcuts(foldEdges, noSource, "No completed source");
        Check(!noSource[0].Reachable, "No completed source leaves flag unreachable.");

        return Task.CompletedTask;
    }

    private static Task CompletedNodeFlipsFlag()
    {
        var map = JigsawRun.Create(75);
        Check(map.ChooseEnd(1, EndChoice.Automatic).Success, "Choose automatic layout.");
        Check(map.FinishAutomatic(map.AutomaticOperation!, JigsawAutomatic.Solve(map, 0)).Success, "Solve layout.");
        Check(map.CompleteAncient(1).Success, "Complete ancient.");
        Check(map.Continue(1).Success, "Enter exploring phase.");

        var firstId = map.AvailableDestinations.Order().First();
        var nextId = map.Edges
            .Where(e => e.Touches(firstId))
            .Select(e => e.First == firstId ? e.Second : e.First)
            .Where(id => id != 0 && !map.Completed.Contains(id))
            .Order()
            .First();

        var fakeAct = CreateDynamicGraveyardAct();
        var flags = new JigsawGraveyardFlags(_ => null);
        flags.SyncMap(map, fakeAct, now: 1.0f);
        Check(flags.Enabled, "Dynamic Graveyard act enables route flags.");
        Check(!flags.ToggleFlag(0, map, 1.0f), "Completed Ancient node 0 cannot be flagged.");
        Check(flags.ToggleFlag(firstId, map, 1.0f), "First uncompleted destination can be flagged.");
        Check(flags.ToggleFlag(nextId, map, 1.1f), "Second node can be flagged.");
        Check(flags.Flags.Count == 2 && flags.Flags.All(f => f.Live), "Both planted flags start live.");
        Check(flags.CurrentRoutes.Single(r => r.NodeId == nextId).ParentNodeId == firstId,
            "Second flag chains through first live flag.");

        // Non-Graveyard act disables and clears flags.
        var overgrowth = new JigsawGraveyardFlags(_ => null);
        overgrowth.SyncMap(map, ModelDb.Act<Overgrowth>(), 1.0f);
        Check(!overgrowth.Enabled && !overgrowth.ToggleFlag(firstId, map, 1.0f),
            "Non-Graveyard Overgrowth act keeps route flags disabled.");

        // Complete the first room on the real JigsawRun.
        var attempt = map.BeginEnter(firstId)!;
        Check(map.ConfirmEnter(attempt.Id).Success, "Confirm enter first room.");
        Check(map.CompleteRoom(attempt.Id).Success, "Complete first room.");
        Check(map.Completed.Contains(firstId), "First room is now in JigsawRun.Completed.");

        // Syncing at t=2.0 immediately flips the completed node's flag down and re-routes the remaining live flag.
        flags.SyncMap(map, fakeAct, now: 2.0f);
        var flipped = flags.Flags.Single(f => f.NodeId == firstId);
        var remaining = flags.Flags.Single(f => f.NodeId == nextId);
        Check(!flipped.Live && flipped.FallTime == 2.0f, "Completed node flag flips down immediately.");
        Check(JigsawGraveyardFlags.ComputeFallScale(flipped, 2.0f) == 1f &&
              JigsawGraveyardFlags.ComputeFallScale(flipped, 2.125f) < 0.6f &&
              JigsawGraveyardFlags.ComputeFallScale(flipped, 2.25f) == 0f,
            "Fallen flag animates smoothly from 1 to 0 over fall duration.");
        Check(remaining.Live, "Uncompleted node flag remains live.");
        var remainingRoute = flags.CurrentRoutes.Single(r => r.NodeId == nextId);
        Check(remainingRoute.ParentNodeId == null && remainingRoute.Number == 1 && remainingRoute.Path.SequenceEqual([firstId, nextId]),
            "Remaining flag re-routes cleanly from newly completed node as step 1.");
        Check(!flags.ToggleFlag(firstId, map, 2.0f), "Completed node cannot be re-flagged.");

        // After prune duration, fallen flag is removed while live flag remains.
        flags.SyncMap(map, fakeAct, now: 2.5f);
        Check(flags.Flags.Count == 1 && flags.Flags[0].NodeId == nextId, "Fallen flag is pruned after animation finishes.");

        // Switching to a new JigsawRun instance invalidates and clears flags from the old map.
        var nextMap = JigsawRun.Create(76);
        Check(nextMap.ChooseEnd(1, EndChoice.Automatic).Success, "Choose automatic layout for second map.");
        Check(nextMap.FinishAutomatic(nextMap.AutomaticOperation!, JigsawAutomatic.Solve(nextMap, 0)).Success, "Solve second map.");
        Check(nextMap.CompleteAncient(1).Success, "Complete ancient on second map.");
        Check(nextMap.Continue(1).Success, "Enter exploring phase on second map.");
        flags.SyncMap(nextMap, fakeAct, now: 2.6f);
        Check(flags.Flags.Count == 0 && flags.CurrentRoutes.Count == 0, "Replacing the map instance clears stale flags and routes.");

        // Explicit Clear on JigsawGraveyardFlags flips live flags down.
        var nextDest = nextMap.AvailableDestinations.Order().First();
        Check(flags.ToggleFlag(nextDest, nextMap, 2.7f), "Flag a destination on second map.");
        flags.Clear(3.0f);
        flags.SyncMap(nextMap, fakeAct, now: 3.0f);
        Check(flags.Flags.All(f => !f.Live) && flags.CurrentRoutes.Count == 0, "Explicit Clear flips live flags down.");

        return Task.CompletedTask;
    }

    private static Task SceneInputAndZoomAlignment() => RunSceneInputTest(CreateDynamicGraveyardAct(), useRealTexture: false);

    private static async Task FlagButtonHBoxLayout()
    {
        await JigsawDrawingToolsTests.WithAttachedTools(async host =>
        {
            var actField = AccessTools.Field(typeof(JigsawScreen), "nativeAct");
            var original = actField.GetValue(host.Screen);
            var button = host.Adapter.FlagButton;
            try
            {
                host.Adapter.Update(true);
                var baseRight = host.Tools.OffsetRight;
                actField.SetValue(host.Screen, CreateDynamicGraveyardAct());
                host.Adapter.Update(true);
                await host.Tree.ToSignal(host.Tree, SceneTree.SignalName.ProcessFrame);
                Check(button.GetParent() is HBoxContainer, "Flag button is mounted inside the native HBoxContainer.");
                Check(button.CustomMinimumSize.X >= 60f && button.CustomMinimumSize.Y >= 60f && button.Size.X >= 60f && button.Size.Y >= 60f, "Flag button keeps a 60x60 minimum and rendered size.");
                Check(string.IsNullOrEmpty(button.TooltipText), "Flag button leaves native tooltip text empty.");
                Check(host.Tools.OffsetRight >= baseRight + 59f, "Graveyard flag layout expands DrawingTools width.");
                actField.SetValue(host.Screen, ModelDb.Act<Overgrowth>());
                host.Adapter.Update(true);
                Check(Math.Abs(host.Tools.OffsetRight - baseRight) < 0.1f, "Non-Graveyard layout restores DrawingTools width.");
            }
            finally { actField.SetValue(host.Screen, original); }
        });
    }
    private static Task RealGraveyardScene(string path)
    {
        var assembly = AssemblyLoadContext.GetLoadContext(typeof(ActModel).Assembly)!
            .LoadFromAssemblyPath(Path.GetFullPath(path));
        var graveyardType = assembly.GetType(JigsawGraveyardPaperMap.GraveyardActTypeName, throwOnError: true)!;
        var act = (ActModel)RuntimeHelpers.GetUninitializedObject(graveyardType);
        return RunSceneInputTest(act, useRealTexture: true);
    }

    private static async Task RunSceneInputTest(ActModel graveyardAct, bool useRealTexture)
    {
        var priorModal = NModalContainer.Instance;
        var modal = new NModalContainer();
        modal.AddChild(new ColorRect { Name = "Backstop" });
        try
        {
            await JigsawDrawingToolsTests.WithAttachedTools(async host =>
            {
                var (session, screen, mapNode, _, _, draw, _, clear, viewport, _, _, adapter, tree) = host;
                var nativeActField = AccessTools.Field(typeof(JigsawScreen), "nativeAct");
                var graveyardMapField = AccessTools.Field(typeof(JigsawScreen), "graveyardMap");
                var originalAct = nativeActField.GetValue(screen);
                var originalGraveyardMap = graveyardMapField.GetValue(screen);
                var flags = adapter.GraveyardFlags;
                var flagButton = adapter.FlagButton;
                ImageTexture? pixelTex = null;
                try
                {
                    // WithAttachedTools skips button _Ready; forward Released to the real NMapScreen handlers.
                    draw.Connect(NClickableControl.SignalName.Released, Callable.From<NButton>(b =>
                        AccessTools.Method(typeof(NMapScreen), "OnMapDrawingButtonPressed").Invoke(mapNode, [b])));
                    draw.GuiInput += ev =>
                    {
                        if (ev is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false })
                            draw.EmitSignal(NClickableControl.SignalName.Released, draw);
                    };
                    clear.Connect(NClickableControl.SignalName.Released, Callable.From<NButton>(b =>
                        AccessTools.Method(typeof(NMapScreen), "OnClearMapDrawingButtonPressed").Invoke(mapNode, [b])));
                    clear.GuiInput += ev =>
                    {
                        if (ev is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false })
                            clear.EmitSignal(NClickableControl.SignalName.Released, clear);
                    };

                    // 1. Non-Graveyard act keeps flag button hidden.
                    adapter.Update(true);
                    Check(!flagButton.Visible && !flags.Enabled, "Non-Graveyard act hides the flag tool button.");

                    // 2. Activate Graveyard act: flag button appears next to clear button, no view toggle button exists.
                    nativeActField.SetValue(screen, graveyardAct);
                    if (!useRealTexture)
                    {
                        var image = Image.CreateEmpty(8, 8, false, Image.Format.Rgba8);
                        image.Fill(Colors.Red);
                        pixelTex = ImageTexture.CreateFromImage(image);
                        Set(flags, "flagTextureLoaded", true);
                        Set(flags, "flagTexture", pixelTex);
                    }
                    adapter.Update(true);
                    await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                    Check(flagButton.Visible && flags.Enabled, "Graveyard act shows the flag tool button.");
                    Check(Math.Abs(draw.GetGlobalRect().Position.X - screen.GetGlobalRect().Position.X - 32f) < 1f,
                        "Flag button does not displace the existing lower-left DrawButton anchor.");
                    Check(flagButton.GetGlobalRect().Position.X > clear.GetGlobalRect().End.X,
                        "Flag button sits cleanly to the right of ClearButton.");
                    Check(screen.FindChildren("GraveyardViewButton", "Control", true, false).Count == 0,
                        "Perspective toggle button is removed in jigsaw Graveyard mode.");

                    var panField = AccessTools.Field(typeof(JigsawScreen), "pan");
                    var zoomField = AccessTools.Field(typeof(JigsawScreen), "zoom");
                    Vector2 Pan() => (Vector2)panField.GetValue(screen)!;
                    void SetPan(Vector2 value) => panField.SetValue(screen, value);
                    void SetZoom(float value) => zoomField.SetValue(screen, value);
                    Vector2 ToScreen(Vector2 canvasPos) => screen.MapControl.GetGlobalTransformWithCanvas() * canvasPos;
                    Vector2 NodeScreen(JigsawNode node) => ToScreen(screen.GridToCanvas(node.Center));
                    async Task PushMouse(MouseButton button, bool pressed, Vector2 position)
                    {
                        tree.Root.PushInput(new InputEventMouseButton { Position = position, GlobalPosition = position, ButtonIndex = button, Pressed = pressed }, true);
                        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                    }
                    async Task PushMotion(Vector2 position, Vector2 relative = default)
                    {
                        tree.Root.PushInput(new InputEventMouseMotion { Position = position, GlobalPosition = position, Relative = relative }, true);
                        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                    }

                    var run = session.Map!;
                    var firstNode = run.Nodes.First(n => !run.Completed.Contains(n.Id) && run.Edges.Any(e => e.Touches(n.Id)));
                    var secondNode = run.Nodes.First(n => !run.Completed.Contains(n.Id) && n.Id != firstNode.Id && run.Edges.Any(e => e.Connects(firstNode.Id, n.Id)));
                    var canvas = (JigsawCanvas)screen.MapControl;
                    var overlay = canvas.GetChildren().OfType<JigsawOverlay>().Single();

                    int votes = 0;
                    screen.CanVoteRequested = () => true;
                    screen.VoteRequested = _ => { votes++; return JigsawResult.Ok; };

                    tree.Root.CanvasTransform = new Transform2D(0, new Vector2(45, 34));
                    var basePan = new Vector2(75, -31);
                    SetPan(basePan);
                    SetZoom(1.7f);
                    adapter.Update(true);
                    await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);

                    // 3. Click flag button to enter FlagMode without voting.
                    var flagBtnCenter = tree.Root.CanvasTransform * flagButton.GetGlobalRect().GetCenter();
                    await PushMouse(MouseButton.Left, true, flagBtnCenter);
                    await PushMouse(MouseButton.Left, false, flagBtnCenter);
                    Check(flags.FlagMode && votes == 0, "Clicking flag button enables FlagMode without voting.");

                    // 4. Plant two flags via real PushInput without voting.
                    var p1 = NodeScreen(firstNode);
                    await PushMouse(MouseButton.Left, true, p1);
                    await PushMouse(MouseButton.Left, false, p1);
                    var p2 = NodeScreen(secondNode);
                    await PushMouse(MouseButton.Left, true, p2);
                    await PushMouse(MouseButton.Left, false, p2);
                    Check(flags.Flags.Count(f => f.Live) == 2 && votes == 0, "Clicking nodes in FlagMode plants live flags without voting.");

                    // 5. Left-drag > threshold in FlagMode pans instead of toggling flag or voting.
                    SetPan(basePan);
                    var dragStart = NodeScreen(firstNode);
                    await PushMouse(MouseButton.Left, true, dragStart);
                    await PushMotion(dragStart + new Vector2(24, -12), new Vector2(24, -12));
                    await PushMouse(MouseButton.Left, false, dragStart + new Vector2(24, -12));
                    Check(Pan().IsEqualApprox(basePan + new Vector2(24, -12)) &&
                          flags.Flags.Count(f => f.Live) == 2 && votes == 0,
                        "Left-dragging in FlagMode pans without toggling flags or voting.");

                    // 6. Middle-drag pans in FlagMode without toggling flags or voting.
                    var beforeMid = Pan();
                    await PushMouse(MouseButton.Middle, true, dragStart);
                    await PushMotion(dragStart + new Vector2(-16, 10), new Vector2(-16, 10));
                    await PushMouse(MouseButton.Middle, false, dragStart + new Vector2(-16, 10));
                    Check(Pan().IsEqualApprox(beforeMid + new Vector2(-16, 10)) &&
                          flags.Flags.Count(f => f.Live) == 2 && votes == 0,
                        "Middle-dragging in FlagMode pans without toggling flags or voting.");

                    // 7. Zoom/pan/share alignment with independently derived flag-foot coordinates.
                    async Task VerifyAlignment(string stage, Dictionary<int, float> expectedSides)
                    {
                        canvas.QueueRedraw();
                        overlay.QueueRedraw();
                        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                        Check(flags.LastRouteSegments.Count > 0 && flags.LastDrawnFlags.Count == 2,
                            $"{stage}: routes and flags rendered.");
                        foreach (var seg in flags.LastRouteSegments)
                        {
                            var match = run.Edges.Any(e =>
                            {
                                var a = screen.GridToCanvas(run.Nodes.First(n => n.Id == e.First).Center);
                                var b = screen.GridToCanvas(run.Nodes.First(n => n.Id == e.Second).Center);
                                return (seg.Start.IsEqualApprox(a) && seg.End.IsEqualApprox(b)) ||
                                       (seg.Start.IsEqualApprox(b) && seg.End.IsEqualApprox(a));
                            });
                            Check(match, $"{stage}: route segment aligns with actual edge endpoints at current zoom/pan.");
                        }
                        foreach (var drawn in flags.LastDrawnFlags)
                        {
                            var node = run.Nodes.First(n => n.Id == drawn.NodeId);
                            var nodeCenter = screen.GridToCanvas(node.Center);
                            float side = expectedSides.TryGetValue(drawn.NodeId, out float s) ? s : 1f;
                            var expectedFoot = ExpectedFlagFoot(node, nodeCenter, screen.DrawingCell, side);
                            Check(drawn.Foot.IsEqualApprox(expectedFoot), $"{stage}: flag {drawn.NodeId} foot aligns with independently derived offset.");
                            Check(drawn.Flip == (side < 0f), $"{stage}: flag {drawn.NodeId} flip matches expected side ({side}).");
                        }
                    }

                    Dictionary<int, float> defaultSides = [];
                    var posZoom17 = screen.GridToCanvas(firstNode.Center);
                    var cellZoom17 = screen.DrawingCell;
                    await VerifyAlignment("Zoom 1.7x", defaultSides);

                    SetZoom(0.65f);
                    SetPan(new Vector2(-40, 22));
                    adapter.Update(true);
                    Check(!screen.GridToCanvas(firstNode.Center).IsEqualApprox(posZoom17) &&
                          Math.Abs(screen.DrawingCell - cellZoom17) > 1f,
                        "Changing zoom and pan updates both node screen position and DrawingCell.");
                    await VerifyAlignment("Zoom 0.65x", defaultSides);

                    // 7b. Sign-opposite offset via real DrawMarkers -> DrawFlags path at two zooms/pans.
                    var signMap = JigsawGraveyardPaperMap.CreateForTest(null, _ => null, () => null);
                    var dummyFace = new JigsawGraveyardPaperMap.SignFace("sign_a", 0f, 0f, 64f, 64f);
                    var signList = (List<JigsawGraveyardPaperMap.SignInstance>)AccessTools.Field(typeof(JigsawGraveyardPaperMap), "signs").GetValue(signMap)!;
                    signList.Add(new JigsawGraveyardPaperMap.SignInstance
                    {
                        NodeId = firstNode.Id,
                        Room = firstNode.Room,
                        SignName = "sign_a",
                        Face = dummyFace,
                        GridOffset = new Vector2(0.72f, -0.18f),
                        Side = 1f
                    });
                    signList.Add(new JigsawGraveyardPaperMap.SignInstance
                    {
                        NodeId = secondNode.Id,
                        Room = secondNode.Room,
                        SignName = "sign_a",
                        Face = dummyFace,
                        GridOffset = new Vector2(-0.72f, -0.18f),
                        Side = -1f
                    });
                    Dictionary<int, float> oppositeOfSigns = new() { [firstNode.Id] = -1f, [secondNode.Id] = 1f };
                    graveyardMapField.SetValue(screen, signMap);
                    try
                    {
                        await VerifyAlignment("Sign offset zoom 0.65x", oppositeOfSigns);
                        SetZoom(1.45f);
                        SetPan(new Vector2(36, -18));
                        adapter.Update(true);
                        await VerifyAlignment("Sign offset zoom 1.45x", oppositeOfSigns);
                    }
                    finally
                    {
                        graveyardMapField.SetValue(screen, originalGraveyardMap);
                    }

                    // 8. Panorama share capture exits FlagMode while keeping flags aligned at 48px flat coordinates.
                    adapter.BeginShare();
                    try
                    {
                        Check(!flags.FlagMode && screen.DrawingCell == 48f, "Share capture exits FlagMode and locks 48px cell.");
                        await VerifyAlignment("Share capture 48px", defaultSides);
                    }
                    finally
                    {
                        adapter.EndShare();
                    }

                    // 9. Re-enter FlagMode, exit with Right-click, Escape, and FlagButton without voting.
                    flagBtnCenter = tree.Root.CanvasTransform * flagButton.GetGlobalRect().GetCenter();
                    await PushMouse(MouseButton.Left, true, flagBtnCenter);
                    await PushMouse(MouseButton.Left, false, flagBtnCenter);
                    Check(flags.FlagMode, "Re-enter FlagMode via flag button.");
                    await PushMouse(MouseButton.Right, true, NodeScreen(firstNode));
                    await PushMouse(MouseButton.Right, false, NodeScreen(firstNode));
                    Check(!flags.FlagMode && votes == 0, "Right-click exits FlagMode without voting.");

                    await PushMouse(MouseButton.Left, true, flagBtnCenter);
                    await PushMouse(MouseButton.Left, false, flagBtnCenter);
                    Check(flags.FlagMode, "Re-enter FlagMode for Escape test.");
                    tree.Root.PushInput(new InputEventKey { PhysicalKeycode = Key.Escape, Pressed = true }, true);
                    await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                    Check(!flags.FlagMode && screen.IsVisibleInTree() && votes == 0, "Escape exits FlagMode without closing map or voting.");

                    await PushMouse(MouseButton.Left, true, flagBtnCenter);
                    await PushMouse(MouseButton.Left, false, flagBtnCenter);
                    Check(flags.FlagMode, "Re-enter FlagMode for toggle-off test.");
                    await PushMouse(MouseButton.Left, true, flagBtnCenter);
                    await PushMouse(MouseButton.Left, false, flagBtnCenter);
                    Check(!flags.FlagMode && votes == 0, "Clicking flag button again exits FlagMode without voting.");

                    // 10. Switching straight from FlagMode to DrawButton exits FlagMode and draws a native stroke without voting.
                    await PushMouse(MouseButton.Left, true, flagBtnCenter);
                    await PushMouse(MouseButton.Left, false, flagBtnCenter);
                    Check(flags.FlagMode, "Re-enter FlagMode before clicking DrawButton.");
                    var drawCenter = tree.Root.CanvasTransform * draw.GetGlobalRect().GetCenter();
                    await PushMouse(MouseButton.Left, true, drawCenter);
                    await PushMouse(MouseButton.Left, false, drawCenter);
                    Check(!flags.FlagMode && adapter.IsDrawing && votes == 0, "Clicking DrawButton exits FlagMode and enters drawing mode without voting.");
                    int strokesBefore = viewport.GetChildren().OfType<Line2D>().Count();
                    var strokeAt = NodeScreen(firstNode);
                    await PushMouse(MouseButton.Left, true, strokeAt);
                    await PushMotion(strokeAt + new Vector2(20, 0), new Vector2(20, 0));
                    await PushMouse(MouseButton.Left, false, strokeAt + new Vector2(20, 0));
                    Check(viewport.GetChildren().OfType<Line2D>().Count() == strokesBefore + 1 && votes == 0,
                        "Drawing stroke after exiting FlagMode records a line without voting.");

                    // 11. Modal opening mid-press cancels pending flag toggle without voting.
                    adapter.Toggle(DrawingMode.Drawing);
                    await PushMouse(MouseButton.Left, true, flagBtnCenter);
                    await PushMouse(MouseButton.Left, false, flagBtnCenter);
                    Check(flags.FlagMode, "Re-enter FlagMode for modal preemption test.");
                    var popup = new FakeJigsawModal { Name = "FakeFlagModal" };
                    var pressAt = NodeScreen(firstNode);
                    await PushMouse(MouseButton.Left, true, pressAt);
                    modal.Add(popup);
                    try
                    {
                        await PushMouse(MouseButton.Left, false, pressAt);
                        Check(flags.Flags.Count(f => f.Live) == 2 && votes == 0,
                            "Releasing under a modal does not toggle a flag or vote.");
                    }
                    finally
                    {
                        modal.Clear();
                        if (GodotObject.IsInstanceValid(popup) && popup.GetParent() == null)
                            popup.Free();
                    }
                    await PushMouse(MouseButton.Left, false, pressAt);
                    Check(flags.Flags.Count(f => f.Live) == 2 && votes == 0,
                        "Closing the modal does not revive the cancelled flag press.");

                    // 12. ClearButton exits FlagMode and clears drawn lines while preserving the two live flags and routes without voting.
                    int strokesBeforeClear = viewport.GetChildren().OfType<Line2D>().Count();
                    Check(strokesBeforeClear > 0, "Precondition: at least one real drawing stroke exists before clicking ClearButton.");
                    var routesBeforeClear = flags.CurrentRoutes
                        .OrderBy(r => r.NodeId)
                        .Select(r => (r.NodeId, r.Number, r.ParentNodeId, r.Reachable, Path: r.Path.ToArray()))
                        .ToArray();
                    Check(routesBeforeClear.Length == 2, "Precondition: both live flags have planned routes before clicking ClearButton.");
                    var clearCenter = tree.Root.CanvasTransform * clear.GetGlobalRect().GetCenter();
                    await PushMouse(MouseButton.Left, true, clearCenter);
                    await PushMouse(MouseButton.Left, false, clearCenter);
                    var routesAfterClear = flags.CurrentRoutes
                        .OrderBy(r => r.NodeId)
                        .Select(r => (r.NodeId, r.Number, r.ParentNodeId, r.Reachable, Path: r.Path.ToArray()))
                        .ToArray();
                    Check(!flags.FlagMode &&
                          viewport.GetChildren().OfType<Line2D>().Count() == 0 &&
                          flags.Flags.Count(f => f.Live) == 2 &&
                          routesAfterClear.Length == routesBeforeClear.Length &&
                          routesAfterClear.Zip(routesBeforeClear).All(pair =>
                              pair.First.NodeId == pair.Second.NodeId &&
                              pair.First.Number == pair.Second.Number &&
                              pair.First.ParentNodeId == pair.Second.ParentNodeId &&
                              pair.First.Reachable == pair.Second.Reachable &&
                              pair.First.Path.SequenceEqual(pair.Second.Path)) &&
                          votes == 0,
                        "ClearButton exits FlagMode and clears drawn strokes while keeping both live flags and routes without voting.");

                    // 13. Switching back to a non-Graveyard act hides the flag button and disables FlagMode.
                    nativeActField.SetValue(screen, ModelDb.Act<Glory>());
                    adapter.Update(true);
                    Check(!flagButton.Visible && !flags.FlagMode && !flags.Enabled,
                        "Switching to a non-Graveyard act hides the flag button and disables flags.");
                }
                finally
                {
                    graveyardMapField.SetValue(screen, originalGraveyardMap);
                    nativeActField.SetValue(screen, originalAct);
                    pixelTex?.Dispose();
                }
            }, extraNodes: [modal], installController: true);
        }
        finally
        {
            modal.Free();
            AccessTools.Property(typeof(NModalContainer), "Instance").SetValue(null, priorModal);
        }
    }

    private static ActModel CreateDynamicGraveyardAct()
    {
        var assemblyName = new AssemblyName("FlagsTestGraveyard_" + Guid.NewGuid().ToString("N"));
        var dynamicAssembly = AssemblyBuilder.DefineDynamicAssembly(assemblyName, AssemblyBuilderAccess.Run);
        var dynamicModule = dynamicAssembly.DefineDynamicModule("Main");
        var typeBuilder = dynamicModule.DefineType(
            JigsawGraveyardPaperMap.GraveyardActTypeName,
            TypeAttributes.Public | TypeAttributes.Class,
            typeof(ActModel));
        foreach (var method in typeof(ActModel).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Where(m => m.IsAbstract))
        {
            var attrs = (method.Attributes & ~(MethodAttributes.Abstract | MethodAttributes.NewSlot)) | MethodAttributes.Virtual;
            var impl = typeBuilder.DefineMethod(
                method.Name,
                attrs,
                method.ReturnType,
                method.GetParameters().Select(p => p.ParameterType).ToArray());
            var il = impl.GetILGenerator();
            if (method.ReturnType == typeof(void))
                il.Emit(OpCodes.Ret);
            else if (method.ReturnType.IsValueType)
            {
                var local = il.DeclareLocal(method.ReturnType);
                il.Emit(OpCodes.Ldloca_S, local);
                il.Emit(OpCodes.Initobj, method.ReturnType);
                il.Emit(OpCodes.Ldloc_S, local);
                il.Emit(OpCodes.Ret);
            }
            else
            {
                il.Emit(OpCodes.Ldnull);
                il.Emit(OpCodes.Ret);
            }
            typeBuilder.DefineMethodOverride(impl, method);
        }
        var type = typeBuilder.CreateType()!;
        return (ActModel)RuntimeHelpers.GetUninitializedObject(type);
    }
}


