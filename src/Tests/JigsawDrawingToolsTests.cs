using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using AllMatters.Jigsaw;
using AllMatters.Jigsaw.Presentation;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves.MapDrawing;

internal static class JigsawDrawingToolsTests
{
    internal static readonly (string Name, Func<Task> Test)[] Cases =
    [
        ("Jigsaw drawing tools native strokes follow camera and panorama capture restores it", NativeCanvas),
        ("Jigsaw drawing tools editing mode preserves middle-button drag across frames", EditingMiddleDrag),
        ("Jigsaw drawing tools exploration gesture respects branch and act boundaries", ActBoundary),
        ("Jigsaw drawing tools exploration gesture state machine and non-mod guards", ExplorationGuards),
        ("Jigsaw drawing tools modal blocks new strokes, preempts mid-stroke drag, and restores drawing on close", DrawingModalIsolation),
#if !STS2_PUBLIC
        .. JigsawGraveyardPaperMapTests.Cases(),
        .. OptionalGraveyardCases()
#endif
    ];

    private static IEnumerable<(string Name, Func<Task> Test)> OptionalGraveyardCases()
    {
        if (System.Environment.GetEnvironmentVariable("ALLMATTERS_GRAVEYARD_DLL") is { Length: > 0 } path)
        {
            yield return ("Jigsaw drawing tools Graveyard act enables release activation, four-direction pan, drawing, popups, and priority input", () => GraveyardExplorationInput(path));
        }
    }

    private static void Check(bool value, string reason) => NativeEventTests.Check(value, reason);
    private static bool Skip() => false;
    private static void Set(object owner, string field, object value) => AccessTools.Field(owner.GetType(), field).SetValue(owner, value);

    internal sealed record AttachedTools(
        JigsawNativeSession Session,
        JigsawScreen Screen,
        NMapScreen Map,
        NMapDrawings Drawings,
        Control Tools,
        NMapDrawButton Draw,
        NMapEraseButton Erase,
        NMapClearButton Clear,
        SubViewport Viewport,
        TextureRect Texture,
        Line2D Erased,
        JigsawDrawingTools Adapter,
        SceneTree Tree);

    internal static Task WithAttachedTools(
        Func<AttachedTools, Task> body,
        Action<NMapDrawings>? beforeAttach = null,
        Node[]? extraNodes = null,
        bool installController = false) => JigsawHuntingTreasureTests.WithTreasure(true, async (session, _) =>
    {
        HeadlessUiHost.EnsureInputActions();
        foreach (var action in new[] { MegaCrit.Sts2.Core.ControllerInput.MegaInput.viewMap, MegaCrit.Sts2.Core.ControllerInput.MegaInput.pauseAndBack })
        {
            if (!InputMap.HasAction(action))
            {
                InputMap.AddAction(action);
            }
        }
        using var ui = new JigsawNativeMapUiHost();
        var screen = await ui.Open(session);
        var window = (Window)screen.GetViewport();
        var previousWindowSize = window.Size;
        window.Size = new(1280, 720);
        screen.Size = new(1280, 720);
        using var peripheral = new HarmonyScope();
        var map = new NMapScreen();
        var drawings = new NMapDrawings { Size = new(960, 1200) };
        var tools = new Control { Name = "DrawingTools", Size = new(180, 60) };
        var flagRow = new HBoxContainer { Name = "HBoxContainer", Position = new(0, 0), Size = new(180, 60) };
        tools.AddChild(flagRow);
        var draw = new NMapDrawButton { Name = "DrawButton", CustomMinimumSize = new(48, 48), Size = new(48, 48) };
        var erase = new NMapEraseButton { Name = "EraseButton", CustomMinimumSize = new(48, 48), Size = new(48, 48) };
        var clear = new NMapClearButton { Name = "ClearButton", CustomMinimumSize = new(48, 48), Size = new(48, 48) };
        var owner = ResourceLoader.Load<PackedScene>("res://scenes/screens/map/map_drawing.tscn").Instantiate<Control>();
        var viewport = owner.GetNode<SubViewport>("DrawViewport");
        var texture = owner.GetNode<TextureRect>("DrawViewportTextureRect");
        var tree = (SceneTree)Engine.GetMainLoop();
        var previousCanvas = tree.Root.CanvasTransform;
        PropertyInfo? controllerProperty = null;
        object? previousController = null;
        Node? controller = null;
        Line2D? erased = null;
        JigsawDrawingTools? adapter = null;
        bool initialized = false;
        try
        {
            map.AddChild(drawings);
            map.AddChild(tools);
            tools.Owner = map;
            tools.UniqueNameInOwner = true;
            flagRow.AddChild(draw);
            draw.Owner = map;
            draw.UniqueNameInOwner = true;
            flagRow.AddChild(erase);
            erase.Owner = map;
            erase.UniqueNameInOwner = true;
            peripheral.SkipReady(typeof(NMapClearButton));
            flagRow.AddChild(clear);
            clear.Owner = map;
            clear.UniqueNameInOwner = true;
            var drawIcon = new TextureRect();
            draw.AddChild(drawIcon);
            Set(draw, "_icon", drawIcon);
            var eraseIcon = new TextureRect();
            erase.AddChild(eraseIcon);
            Set(erase, "_icon", eraseIcon);
#if !STS2_PUBLIC
            var share = new NMapShareButton { Name = "ShareButton" };
            map.AddChild(share);
            share.Owner = map;
            share.UniqueNameInOwner = true;
            var toastType = AccessTools.Field(typeof(NMapShareButton), "_toast").FieldType;
            var toast = (Node)Activator.CreateInstance(toastType)!;
            peripheral.SkipReady(toastType);
            toast.Name = "ShareToast";
            map.AddChild(toast);
            toast.Owner = map;
            toast.UniqueNameInOwner = true;
#endif
            drawings.AddChild(owner);
            AccessTools.Property(typeof(NMapScreen), nameof(NMapScreen.Drawings)).SetValue(map, drawings);
            AccessTools.Property(NRun.Instance.GlobalUi.GetType(), "MapScreen").SetValue(NRun.Instance.GlobalUi, map);
            drawings.Initialize(RunManager.Instance.NetService, session.Native, RunManager.Instance.InputSynchronizer);
            var lineScene = ResourceLoader.Load<PackedScene>("res://scenes/screens/map/map_line_draw.tscn");
            var eraseScene = ResourceLoader.Load<PackedScene>("res://scenes/screens/map/map_line_erase.tscn");
            Check(lineScene != null && eraseScene != null, "The test uses packaged native stroke scenes.");
            Set(drawings, "_lineDrawScene", lineScene!);
            Set(drawings, "_lineEraseScene", eraseScene!);
            erased = eraseScene!.Instantiate<Line2D>();
            Set(drawings, "_eraserMaterial", erased.Material);
            var stateType = typeof(NMapDrawings).GetNestedType("DrawingState", BindingFlags.NonPublic)!;
            var state = Activator.CreateInstance(stateType, true)!;
            Set(state, "playerId", session.Native.Players[0].NetId);
            Set(state, "drawViewport", viewport);
            Set(state, "drawingTexture", texture);
            ((System.Collections.IList)AccessTools.Field(typeof(NMapDrawings), "_drawingStates").GetValue(drawings)!).Add(state);
            initialized = true;
            beforeAttach?.Invoke(drawings);
            if (installController)
            {
                controllerProperty = AccessTools.Property(NGame.Instance.InputManager.GetType(), "ControllerManager");
                previousController = controllerProperty.GetValue(NGame.Instance.InputManager);
                controller = (Node)Activator.CreateInstance(controllerProperty.PropertyType)!;
                controllerProperty.SetValue(NGame.Instance.InputManager, controller);
            }
            var mountNodes = extraNodes != null ? extraNodes.Append<Node>(map).ToArray() : new Node[] { map };
            await HeadlessUiHost.Mount(mountNodes);
            screen.AttachDrawingTools(map);
            adapter = JigsawDrawingTools.For(map)!;
            Check(adapter != null, "Native tools attach to the existing puzzle canvas.");
            adapter!.Update(true);
            await body(new AttachedTools(session, screen, map, drawings, tools, draw, erase, clear, viewport, texture, erased, adapter, tree));
        }
        finally
        {
            tree.Root.CanvasTransform = previousCanvas;
            if (controllerProperty != null)
            {
                controllerProperty.SetValue(NGame.Instance.InputManager, previousController);
                controller?.Free();
            }
            if (initialized && GodotObject.IsInstanceValid(drawings))
            {
                drawings.ClearDrawnLinesLocal();
            }
            adapter?.Dispose();
            map.Free();
            if (erased != null && GodotObject.IsInstanceValid(erased))
            {
                erased.Free();
            }
            window.Size = previousWindowSize;
        }
    });

    private static Task NativeCanvas()
    {
        SerializablePlayerMapDrawings? playerDrawing = null;
        return WithAttachedTools(async host =>
        {
            var (session, screen, _, drawings, tools, draw, erase, clear, viewport, texture, erased, adapter, tree) = host;
            var actualPoints = drawings.GetSerializableMapDrawings().drawings.Single().lines.Single().mapPoints;
            var expectedPoints = playerDrawing!.lines.Single().mapPoints;
            Check(actualPoints.Count == expectedPoints.Count && actualPoints.Zip(expectedPoints).All(pair => pair.First.IsEqualApprox(pair.Second)),
                "A fresh native layer loaded before puzzle attachment retains its saved normalized coordinates after expansion.");
            drawings.ClearAllLines();
            Check(drawings.GetParent() == screen.MapControl && tools.GetParent() == screen,
                "The native drawing layer and toolbar move to the puzzle map.");
            var screenRect = screen.GetGlobalRect();
            foreach (var button in new Control[] { draw, erase, clear })
                Check(screenRect.Grow(-16).Encloses(button.GetGlobalRect()),
                    $"Native button {button.Name} at {button.GetGlobalRect()} must fit inside the map {screenRect}.");
            Check(draw.GetGlobalRect().Position.X - screenRect.Position.X == 32 &&
                clear.GetGlobalRect().End.Y >= screenRect.End.Y - 24,
                "The drawing tools stay at the screen's lower left.");
            Check(viewport.Size == (Vector2I)(drawings.Size / 2) && texture.Size.IsEqualApprox(drawings.Size),
                "Native half-resolution strokes cover the entire expanded puzzle canvas.");
            var point = new Vector2(80, 120);
            drawings.BeginLineLocal(point, DrawingMode.Drawing);
            drawings.UpdateCurrentLinePositionLocal(point + new Vector2(30, 40)); drawings.StopLineLocal();
            drawings.BeginLineLocal(point + new Vector2(10, 10), DrawingMode.Erasing); drawings.StopLineLocal();
            var strokes = viewport.GetChildren().OfType<Line2D>().ToArray();
            Check(strokes.Length == 2 && strokes[0].Points[0] == point / 2 && strokes[1].Material == erased.Material,
                "Native drawing creates half-resolution points and native erasing creates a subtractive stroke.");
            var saved = JigsawSaveSource.Copy(RunManager.Instance.ToSave(null));
            Check(saved.MapDrawings!.drawings.Single().lines.Count == 2, "The real save contains both native strokes.");
            session.HideMap();
            session.ShowMap();
            Check(viewport.GetChildren().OfType<Line2D>().Count() == 2,
                "Returning from the native room reuses the same drawing data.");
            var controllerProperty = AccessTools.Property(NGame.Instance.InputManager.GetType(), "ControllerManager");
            var previousController = controllerProperty.GetValue(NGame.Instance.InputManager);
            var controller = (Node)Activator.CreateInstance(controllerProperty.PropertyType)!;
            controllerProperty.SetValue(NGame.Instance.InputManager, controller);
            var previousCanvas = tree.Root.CanvasTransform;
            try
            {
                tree.Root.CanvasTransform = new Transform2D(0, new Vector2(45, 34));
                Set(screen, "pan", new Vector2(75, -31)); Set(screen, "zoom", 1.7f); adapter.Update(true);
                adapter.Toggle(DrawingMode.Drawing);
                int votes = 0;
                screen.VoteRequested = _ => { votes++; return JigsawResult.Ok; };
                var at = screen.MapControl.GetGlobalTransformWithCanvas() * screen.GridToCanvas(new(3, 0));
                tree.Root.PushInput(new InputEventMouseButton { Position = at, GlobalPosition = at, ButtonIndex = MouseButton.Left, Pressed = true }, true);
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                tree.Root.PushInput(new InputEventMouseMotion { Position = at + new Vector2(20, 0), GlobalPosition = at + new Vector2(20, 0) }, true);
                tree.Root.PushInput(new InputEventMouseButton { Position = at, GlobalPosition = at, ButtonIndex = MouseButton.Left, Pressed = false }, true);
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                Check(viewport.GetChildren().OfType<Line2D>().Count() == 3 && votes == 0,
                    "Engine painting creates a native line while leaving map votes untouched.");
                var stroke = viewport.GetChildren().OfType<Line2D>().Last();
                Vector2 ToScreen(Vector2 p) =>
                    texture.GetGlobalTransformWithCanvas() * (p * texture.Size / (Vector2)viewport.Size);
                Check(ToScreen(stroke.Points[0]).DistanceTo(at) < 2 &&
                    ToScreen(stroke.Points[^1]).DistanceTo(at + new Vector2(20, 0)) < 2,
                    "Press and drag track the mouse under a scaled and translated map.");
                adapter.Toggle(DrawingMode.Drawing);
            }
            finally
            {
                tree.Root.CanvasTransform = previousCanvas;
                controllerProperty.SetValue(NGame.Instance.InputManager, previousController);
                controller.Free();
            }
            Set(screen, "pan", new Vector2(75, -31)); Set(screen, "zoom", 1.7f); adapter.Update(true);
            var before = drawings.Position; var scale = drawings.Scale;
            Check(drawings.Scale.IsEqualApprox(Vector2.One * screen.DrawingCell / 64) &&
                drawings.Position.IsEqualApprox(screen.DrawingOrigin + screen.DrawingBounds.Grow(2).Position * screen.DrawingCell),
                "Pan and zoom transform the same native drawing coordinates as puzzle cells.");
            adapter.BeginShare();
            Check(adapter.IsSharing && screen.DrawingCell == 48 && drawings.Scale.IsEqualApprox(Vector2.One * .75f),
                "Panorama capture replaces camera zoom with the full-map 48 pixel cell transform.");
            adapter.EndShare();
            Check(!adapter.IsSharing && drawings.Position.IsEqualApprox(before) && drawings.Scale.IsEqualApprox(scale),
                "Finishing native panorama capture restores the player's camera and annotations.");
#if STS2_PUBLIC
            if (System.Environment.GetEnvironmentVariable("ALLMATTERS_DRAWING_CAPTURE") is { } capture)
            {
                using var image = await adapter.CapturePanorama();
                Check(image.GetWidth() >= 1280 && image.GetHeight() >= 720 &&
                    image.SavePng(capture) == Error.Ok, "The rendered panorama exports a full-size PNG.");
                Check(!adapter.IsSharing && drawings.Position.IsEqualApprox(before), "Image export restores the live map camera.");
            }
#endif
            drawings.ClearDrawnLinesLocal();
            Check(RunManager.Instance.ToSave(null).MapDrawings!.drawings.Single().lines.Count == 0,
                "Native clear is immediately reflected in a same-frame save.");
            drawings.LoadDrawings(saved.MapDrawings);
            var restored = drawings.GetSerializableMapDrawings();
            Check(restored.drawings.Single().lines.Count == 2 &&
                restored.drawings.Single().lines[0].mapPoints.SequenceEqual(saved.MapDrawings.drawings.Single().lines[0].mapPoints),
                "Native loading restores the saved lines and normalized coordinates without repainting them.");
            drawings.ClearDrawnLinesLocal();
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        },
        beforeAttach: drawings =>
        {
            var imported = new SerializableMapDrawings();
            playerDrawing = new SerializablePlayerMapDrawings { playerId = RunManager.Instance.DebugOnlyGetState()!.Players[0].NetId };
            playerDrawing.lines.Add(new SerializableMapDrawingLine { mapPoints = [new(0, .15f), new(.05f, .2f)] });
            imported.drawings.Add(playerDrawing);
            drawings.LoadDrawings(imported);
        });
    }

    private static Task EditingMiddleDrag() => WithAttachedTools(async host =>
    {
        var (_, screen, _, _, _, _, _, _, _, _, _, _, tree) = host;
        var editMap = JigsawRun.Create(74);
        screen.SetRoomPreview(null);
        screen.SetMap(editMap);
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        var panField = AccessTools.Field(typeof(JigsawScreen), "pan");
        Vector2 Pan() => (Vector2)panField.GetValue(screen)!;
        var start = screen.MapControl.GetGlobalTransformWithCanvas() * (screen.MapControl.Size / 2);
        var before = Pan();
        tree.Root.PushInput(new InputEventMouseButton { Position = start, GlobalPosition = start, ButtonIndex = MouseButton.Middle, Pressed = true }, true);
        // Wait multiple frames so JigsawScreen._Process invokes drawingTools.Update(false) while dragging.
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        var delta = new Vector2(24, -16);
        tree.Root.PushInput(new InputEventMouseMotion { Position = start + delta, GlobalPosition = start + delta, Relative = delta }, true);
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        tree.Root.PushInput(new InputEventMouseButton { Position = start + delta, GlobalPosition = start + delta, ButtonIndex = MouseButton.Middle, Pressed = false }, true);
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        Check(Pan().IsEqualApprox(before + delta),
            $"Editing mode with drawing tools attached keeps middle-button drag alive across frames (before={before}, after={Pan()}, expected={before + delta}).");
    }, installController: true);

    private static Task ActBoundary() => WithAttachedTools(async host =>
    {
        var (session, screen, _, _, _, _, _, _, _, _, _, _, tree) = host;
        var dynamicAssembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("AllMatters.Tests.ModActNames"), AssemblyBuilderAccess.Run);
        var dynamicModule = dynamicAssembly.DefineDynamicModule("Main");
        var graveyardType = dynamicModule.DefineType("Graveyard.Core.Acts.Graveyard", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Class, typeof(ActModel)).CreateType()!;
        var shameType = dynamicModule.DefineType("TheShame.Core.ShameAct", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Class, typeof(ActModel)).CreateType()!;
        var decoyAssembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("AllMatters.Tests.DecoyActNames"), AssemblyBuilderAccess.Run);
        var decoyModule = decoyAssembly.DefineDynamicModule("Main");
        var decoyType = decoyModule.DefineType("Graveyard.Core.Acts.Graveyard", TypeAttributes.Public | TypeAttributes.Class, typeof(object)).CreateType()!;

#if STS2_PUBLIC
        Check(!JigsawMapGesture.IsSupportedActType(graveyardType) && !JigsawMapGesture.IsSupportedActType(shameType),
            "Public retains ordinary map input even for both optional ActModel types.");
#else
        Check(JigsawMapGesture.IsSupportedActType(graveyardType), "Graveyard.Core.Acts.Graveyard deriving from ActModel enables paper-map gestures.");
        Check(JigsawMapGesture.IsSupportedActType(shameType), "TheShame.Core.ShameAct deriving from ActModel enables paper-map gestures.");
#endif
        Check(!JigsawMapGesture.IsSupportedActType(decoyType), "A non-ActModel type sharing the name is rejected.");
        Check(!JigsawMapGesture.IsSupportedActType(null), "A null act type keeps default immediate press activation.");
        Check(!JigsawMapGesture.IsSupportedActType(typeof(Overgrowth)), "Vanilla Overgrowth keeps immediate press activation.");
        Check(!JigsawMapGesture.IsSupportedActType(typeof(Underdocks)), "Vanilla Underdocks keeps immediate press activation.");
        Check(!JigsawMapGesture.IsSupportedActType(typeof(Glory)), "Vanilla Glory keeps immediate press activation.");

        // Real negative case 1: vanilla Overgrowth loaded via SetMap activates immediately on Left press.
        Check(session.Native.Act is Overgrowth, "Treasure fixture uses vanilla Overgrowth as the negative control act.");
        var targetNode = session.Map!.Nodes.First(n => n.Center == new GridPoint(3, 0));
        int votes = 0;
        screen.CanVoteRequested = () => true;
        screen.VoteRequested = _ => { votes++; return JigsawResult.Ok; };
        var panField = AccessTools.Field(typeof(JigsawScreen), "pan");
        var beforePan = (Vector2)panField.GetValue(screen)!;
        var at = screen.MapControl.GetGlobalTransformWithCanvas() * screen.GridToCanvas(targetNode.Center);
        tree.Root.PushInput(new InputEventMouseButton { Position = at, GlobalPosition = at, ButtonIndex = MouseButton.Left, Pressed = true }, true);
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        Check(votes == 1, "Vanilla Overgrowth retains immediate Left-press activation before release.");
        tree.Root.PushInput(new InputEventMouseMotion { Position = at + new Vector2(20, 0), GlobalPosition = at + new Vector2(20, 0) }, true);
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        Check(((Vector2)panField.GetValue(screen)!).IsEqualApprox(beforePan), "Vanilla Overgrowth does not enter Left-drag panning.");
        tree.Root.PushInput(new InputEventMouseButton { Position = at + new Vector2(20, 0), GlobalPosition = at + new Vector2(20, 0), ButtonIndex = MouseButton.Left, Pressed = false }, true);
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        Check(votes == 1, "Releasing after immediate Overgrowth press does not activate twice.");

        // Real negative case 2: null nativeAct (no mod act) also activates immediately on Left press.
        votes = 0;
        AccessTools.Field(typeof(JigsawScreen), "nativeAct").SetValue(screen, null);
        tree.Root.PushInput(new InputEventMouseButton { Position = at, GlobalPosition = at, ButtonIndex = MouseButton.Left, Pressed = true }, true);
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        Check(votes == 1, "A null nativeAct retains immediate Left-press activation before release.");
        tree.Root.PushInput(new InputEventMouseButton { Position = at, GlobalPosition = at, ButtonIndex = MouseButton.Left, Pressed = false }, true);
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        Check(votes == 1, "Releasing after immediate null-act press does not activate twice.");
    }, installController: true);

    private static async Task ExplorationGuards()
    {
        // Pure state-machine coverage requiring no external workshop DLL.
        var gesture = new JigsawMapGesture();
        gesture.BeginPress(new Vector2(100, 100), 7);
        Check(!gesture.UpdateMotion(new Vector2(103, 102), out var delta) && delta == Vector2.Zero,
            "Motion within the drag threshold keeps the click candidate pending without panning.");
        Check(gesture.EndRelease(new Vector2(103, 102), true, 7, out var activate) && activate == 7,
            "Short release on the same node activates once.");
        Check(!gesture.EndRelease(new Vector2(100, 100), true, 7, out activate) && activate == null,
            "Extra release after activation is ignored.");

        foreach (var drag in new[] { new Vector2(20, 0), new Vector2(-20, 0), new Vector2(0, 20), new Vector2(0, -20) })
        {
            gesture.BeginPress(new Vector2(100, 100), 7);
            Check(gesture.UpdateMotion(new Vector2(100, 100) + drag, out delta) && delta.IsEqualApprox(drag),
                $"Exceeding threshold in direction {drag} enters panning with exact delta.");
            Check(gesture.UpdateMotion(new Vector2(100, 100), out delta) && delta.IsEqualApprox(-drag),
                $"Returning from direction {drag} tracks back to start.");
            Check(gesture.EndRelease(new Vector2(100, 100), true, 7, out activate) && activate == null,
                $"Drag-out-and-back in direction {drag} cancels activation.");
        }

        gesture.BeginPress(new Vector2(100, 100), null);
        Check(gesture.UpdateMotion(new Vector2(118, 86), out delta) && delta.IsEqualApprox(new Vector2(18, -14)),
            "Empty-space drag pans the map.");
        Check(gesture.EndRelease(new Vector2(118, 86), true, null, out activate) && activate == null,
            "Empty-space drag release never activates.");

        gesture.BeginPress(new Vector2(100, 100), 7);
        Check(gesture.EndRelease(new Vector2(102, 100), false, 7, out activate) && activate == null,
            "Out-of-bounds release cancels activation.");
        gesture.BeginPress(new Vector2(100, 100), 7);
        Check(gesture.EndRelease(new Vector2(102, 100), true, 8, out activate) && activate == null,
            "Releasing on a different node cancels activation.");
        gesture.BeginPress(new Vector2(100, 100), 7);
        Check(gesture.EndRelease(new Vector2(120, 100), true, 7, out activate) && activate == null,
            "Jump release beyond threshold without intermediate motion cancels activation.");
        gesture.BeginPress(new Vector2(100, 100), 7);
        gesture.Reset();
        Check(!gesture.EndRelease(new Vector2(100, 100), true, 7, out activate) && activate == null,
            "Reset discards pending press so a later release is ignored.");

        var priorModal = NModalContainer.Instance;
        var modal = new NModalContainer();
        modal.AddChild(new ColorRect { Name = "Backstop" });
        try
        {
            await WithAttachedTools(async host =>
            {
                var (session, screen, _, _, tools, draw, _, _, viewport, _, _, adapter, inputTree) = host;
                var panField = AccessTools.Field(typeof(JigsawScreen), "pan");
                Vector2 Pan() => (Vector2)panField.GetValue(screen)!;
                void SetPan(Vector2 value) => panField.SetValue(screen, value);
                Vector2 NodeScreen(JigsawNode node) => screen.MapControl.GetGlobalTransformWithCanvas() * screen.GridToCanvas(node.Center);
                async Task PushMouse(MouseButton button, bool pressed, Vector2 position)
                {
                    inputTree.Root.PushInput(new InputEventMouseButton { Position = position, GlobalPosition = position, ButtonIndex = button, Pressed = pressed }, true);
                    await inputTree.ToSignal(inputTree, SceneTree.SignalName.ProcessFrame);
                }
                async Task PushMotion(Vector2 position, Vector2 relative = default)
                {
                    inputTree.Root.PushInput(new InputEventMouseMotion { Position = position, GlobalPosition = position, Relative = relative }, true);
                    await inputTree.ToSignal(inputTree, SceneTree.SignalName.ProcessFrame);
                }

                var targetNode = session.Map!.Nodes.First(n => n.Center == new GridPoint(3, 0));
                var basePan = new Vector2(75, -31);
                inputTree.Root.CanvasTransform = new Transform2D(0, new Vector2(45, 34));
                SetPan(basePan);
                Set(screen, "zoom", 1.7f);
                adapter.Update(true);
                int votes = 0;
                int? lastVoted = null;
                screen.CanVoteRequested = () => true;
                screen.VoteRequested = id => { votes++; lastVoted = id; return JigsawResult.Ok; };

                // Drawing mode stroke and Escape stop never vote or close the map.
                int strokesBefore = viewport.GetChildren().OfType<Line2D>().Count();
                var at = NodeScreen(targetNode);
                adapter.Toggle(DrawingMode.Drawing);
                Check(adapter.IsDrawing, "Drawing mode activates.");
                await PushMouse(MouseButton.Left, true, at);
                await PushMotion(at + new Vector2(20, 0));
                await PushMouse(MouseButton.Left, false, at + new Vector2(20, 0));
                Check(viewport.GetChildren().OfType<Line2D>().Count() == strokesBefore + 1 && votes == 0,
                    "Finishing a drawing stroke creates a line without activating the room underneath.");
                inputTree.Root.PushInput(new InputEventKey { PhysicalKeycode = Key.Escape, Pressed = true }, true);
                await inputTree.ToSignal(inputTree, SceneTree.SignalName.ProcessFrame);
                Check(!adapter.IsDrawing && screen.IsVisibleInTree(), "Escape stops drawing mode without closing the map.");
                await PushMouse(MouseButton.Left, false, at);
                Check(votes == 0, "A left release after stopping drawing does not activate the map.");

                // Overlapping toolbar button is protected from voting even without the paper-map gesture.
                votes = 0;
                var oldToolsPos = tools.GlobalPosition;
                try
                {
                    var nodePos = NodeScreen(targetNode);
                    var drawShift = (inputTree.Root.CanvasTransform.AffineInverse() * nodePos) - draw.GetGlobalRect().GetCenter();
                    tools.GlobalPosition += drawShift;
                    Check(adapter.IsOverToolbar(nodePos), "Toolbar hit test detects the overlapped draw button in viewport coordinates.");
                    await PushMouse(MouseButton.Left, true, nodePos);
                    await PushMouse(MouseButton.Left, false, nodePos);
                    Check(votes == 0, "Clicking a toolbar button overlapping the canvas does not vote.");
                }
                finally
                {
                    tools.GlobalPosition = oldToolsPos;
                }

                // Modal blocks exploration clicks while open.
                votes = 0;
                at = NodeScreen(targetNode);
                var popup = new FakeJigsawModal { Name = "FakeModal" };
                modal.Add(popup);
                try
                {
                    await PushMouse(MouseButton.Left, true, at);
                    await PushMouse(MouseButton.Left, false, at);
                    Check(votes == 0, "Clicking while a modal is open does not activate the map.");
                }
                finally
                {
                    modal.Clear();
                    if (GodotObject.IsInstanceValid(popup) && popup.GetParent() == null)
                    {
                        popup.Free();
                    }
                }

                // Priority consumer (reserved for flagging tool) consumes input before activation.
                votes = 0;
                int priorityCalls = 0;
                at = NodeScreen(targetNode);
                adapter.PriorityInput = ev =>
                {
                    if (ev is InputEventMouseButton { ButtonIndex: MouseButton.Left })
                    {
                        priorityCalls++;
                        return true;
                    }
                    return false;
                };
                await PushMouse(MouseButton.Left, true, at);
                await PushMouse(MouseButton.Left, false, at);
                adapter.PriorityInput = null;
                Check(priorityCalls == 2 && votes == 0, "Priority input consumes exploration left click before room activation.");

                // Middle drag, wheel zoom, and keyboard confirm remain intact.
                votes = 0;
                SetPan(basePan);
                at = NodeScreen(targetNode);
                await PushMouse(MouseButton.Middle, true, at);
                await PushMotion(at + new Vector2(15, -12), new Vector2(15, -12));
                await PushMouse(MouseButton.Middle, false, at + new Vector2(15, -12));
                Check(Pan().IsEqualApprox(basePan + new Vector2(15, -12)) && votes == 0, "Middle-button dragging continues to pan the map.");

                float Spacing() => screen.GridToCanvas(new(1, 0)).DistanceTo(screen.GridToCanvas(new(0, 0)));
                float spacingBefore = Spacing();
                await PushMouse(MouseButton.WheelUp, true, at);
                Check(Spacing() > spacingBefore, "Mouse wheel continues to zoom the exploration map.");

                screen.SwitchZone(1);
                inputTree.Root.PushInput(new InputEventAction { Action = MegaCrit.Sts2.Core.ControllerInput.MegaInput.select, Pressed = true }, true);
                await inputTree.ToSignal(inputTree, SceneTree.SignalName.ProcessFrame);
                Check(votes == 1 && lastVoted == screen.FocusedNodeId, $"Keyboard confirm still activates the focused node once (votes={votes}, last={lastVoted}, focused={screen.FocusedNodeId}).");

                // Editing mode preserves immediate left-press pickup and drop.
                var editMap = JigsawRun.Create(74);
                var piece = editMap.Pool[0];
                Check(editMap.Take(1, piece.Id).Success && editMap.Drop(1, new(3, 0)).Success, "Prepare a placed editable piece.");
                screen.TakeRequested = null;
                screen.DropRequested = null;
                screen.SetRoomPreview(null);
                screen.SetMap(editMap);
                adapter.Update(false);
                await inputTree.ToSignal(inputTree, SceneTree.SignalName.ProcessFrame);
                var placedNode = editMap.Nodes.First(n => n.PieceId == piece.Id);
                await PushMouse(MouseButton.Left, true, NodeScreen(placedNode));
                Check(editMap.Holdings.TryGetValue(1, out var held) && held.PieceId == piece.Id,
                    "Editing mode still picks up a piece immediately on left press.");
                await PushMouse(MouseButton.Left, false, NodeScreen(placedNode));
                var dropPoint = screen.MapControl.GetGlobalTransformWithCanvas() * screen.GridToCanvas(new(3, 0));
                await PushMouse(MouseButton.Left, true, dropPoint);
                Check(!editMap.Holdings.ContainsKey(1) && editMap.Placements.Any(x => x.PieceId == piece.Id),
                    "Editing mode still drops the held piece immediately on left press.");
            }, extraNodes: [modal], installController: true);
        }
        finally
        {
            modal.Free();
            AccessTools.Property(typeof(NModalContainer), "Instance").SetValue(null, priorModal);
        }
    }

    private static async Task DrawingModalIsolation()
    {
        var priorModal = NModalContainer.Instance;
        var modal = new NModalContainer();
        modal.AddChild(new ColorRect { Name = "Backstop" });
        try
        {
            await WithAttachedTools(async host =>
            {
                var (session, screen, _, drawings, _, _, _, _, viewport, _, _, adapter, inputTree) = host;
                async Task PushMouse(MouseButton button, bool pressed, Vector2 position)
                {
                    inputTree.Root.PushInput(new InputEventMouseButton { Position = position, GlobalPosition = position, ButtonIndex = button, Pressed = pressed }, true);
                    await inputTree.ToSignal(inputTree, SceneTree.SignalName.ProcessFrame);
                }
                async Task PushMotion(Vector2 position)
                {
                    inputTree.Root.PushInput(new InputEventMouseMotion { Position = position, GlobalPosition = position }, true);
                    await inputTree.ToSignal(inputTree, SceneTree.SignalName.ProcessFrame);
                }

                var targetNode = session.Map!.Nodes.First(n => n.Center == new GridPoint(3, 0));
                var at = screen.MapControl.GetGlobalTransformWithCanvas() * screen.GridToCanvas(targetNode.Center);
                int votes = 0;
                screen.CanVoteRequested = () => true;
                screen.VoteRequested = _ => { votes++; return JigsawResult.Ok; };

                adapter.Toggle(DrawingMode.Drawing);
                Check(adapter.IsDrawing, "Drawing mode activates before opening modal.");
                int strokesBefore = viewport.GetChildren().OfType<Line2D>().Count();

                // 1. Opening a modal in drawing mode blocks press/drag/release strokes, dangling lines, and voting, while letting the modal receive input.
                var popup = new FakeJigsawModal { Name = "DrawingModal", Size = new(1280, 720), MouseFilter = Control.MouseFilterEnum.Stop };
                modal.Add(popup);
                try
                {
                    await PushMouse(MouseButton.Left, true, at);
                    await PushMotion(at + new Vector2(20, 12));
                    await PushMouse(MouseButton.Left, false, at + new Vector2(20, 12));
                    Check(viewport.GetChildren().OfType<Line2D>().Count() == strokesBefore,
                        "Drawing press/drag/release while a modal is open must not add a new stroke.");
                    Check(!drawings.IsLocalDrawing(),
                        "Drawing input while a modal is open must not leave a dangling open line.");
                    Check(votes == 0,
                        "Drawing input while a modal is open must not enter a room.");
                    Check(popup.LeftClicks > 0,
                        "The open modal still receives mouse input when drawing is blocked.");
                }
                finally
                {
                    modal.Clear();
                    if (GodotObject.IsInstanceValid(popup) && popup.GetParent() == null)
                    {
                        popup.Free();
                    }
                }

                // Closing the modal lets the player re-enable drawing and create a complete stroke (native ActiveScreenContext.Updated stops drawing on modal open).
                Check(!adapter.IsDrawing, "Native ActiveScreenContext update stops drawing mode when the modal opens.");
                adapter.Toggle(DrawingMode.Drawing);
                await PushMouse(MouseButton.Left, true, at);
                await PushMotion(at + new Vector2(18, 0));
                await PushMouse(MouseButton.Left, false, at + new Vector2(18, 0));
                Check(viewport.GetChildren().OfType<Line2D>().Count() == strokesBefore + 1 && !drawings.IsLocalDrawing() && votes == 0,
                    "After the modal closes, drawing creates a complete stroke without voting.");

                // 2. A modal opening mid-stroke preempts the active drag without extending or leaving it open.
                int strokesAfterFirst = viewport.GetChildren().OfType<Line2D>().Count();
                await PushMouse(MouseButton.Left, true, at);
                await PushMotion(at + new Vector2(10, 0));
                Check(drawings.IsLocalDrawing() && viewport.GetChildren().OfType<Line2D>().Count() == strokesAfterFirst + 1,
                    "Mid-stroke drag starts a real local line before the modal opens.");
                var midStroke = viewport.GetChildren().OfType<Line2D>().Last();
                int pointsBeforeModal = midStroke.Points.Length;

                var preemptModal = new FakeJigsawModal { Name = "PreemptDrawingModal" };
                modal.Add(preemptModal);
                try
                {
                    await PushMotion(at + new Vector2(40, 20));
                    await PushMouse(MouseButton.Left, false, at + new Vector2(40, 20));
                    Check(!drawings.IsLocalDrawing(),
                        "A modal preempting an active drawing drag must close the local line.");
                    Check(midStroke.Points.Length == pointsBeforeModal,
                        "Mouse motion while a modal preempts drawing must not extend the active stroke.");
                    Check(votes == 0,
                        "Releasing under the preempting modal must not enter a room.");
                }
                finally
                {
                    modal.Clear();
                    if (GodotObject.IsInstanceValid(preemptModal) && preemptModal.GetParent() == null)
                    {
                        preemptModal.Free();
                    }
                }

                // After closing the preempting modal, stray motion/release do not resume the old stroke, and a new stroke works after re-enabling drawing.
                await PushMotion(at + new Vector2(55, 25));
                await PushMouse(MouseButton.Left, false, at + new Vector2(55, 25));
                Check(!drawings.IsLocalDrawing() && midStroke.Points.Length == pointsBeforeModal && votes == 0,
                    "Closing the preempting modal does not revive the interrupted stroke.");

                adapter.Toggle(DrawingMode.Drawing);
                await PushMouse(MouseButton.Left, true, at);
                await PushMotion(at + new Vector2(20, 0));
                await PushMouse(MouseButton.Left, false, at + new Vector2(20, 0));
                Check(viewport.GetChildren().OfType<Line2D>().Count() == strokesAfterFirst + 2 && !drawings.IsLocalDrawing() && votes == 0,
                    "After closing the preempting modal, a fresh drawing stroke still succeeds without voting.");
            }, extraNodes: [modal], installController: true);
        }
        finally
        {
            modal.Free();
            AccessTools.Property(typeof(NModalContainer), "Instance").SetValue(null, priorModal);
        }
    }

    private static async Task GraveyardExplorationInput(string path)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.ChangeExtension(path, ".json")));
        var assembly = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!.LoadFromAssemblyPath(Path.GetFullPath(path));
        Console.WriteLine($"Graveyard {manifest.RootElement.GetProperty("version").GetString()} loaded from {assembly.Location}");
        // Supply only the actual act identity. The host has no Workshop model registry or scene assets.
        var graveyardAct = (ActModel)RuntimeHelpers.GetUninitializedObject(assembly.GetType("Graveyard.Core.Acts.Graveyard", true)!);
        var priorModal = NModalContainer.Instance;
        var modal = new NModalContainer();
        modal.AddChild(new ColorRect { Name = "Backstop" });
        try
        {
            await WithAttachedTools(async host =>
            {
                var (session, screen, _, _, tools, draw, _, _, viewport, _, _, adapter, inputTree) = host;
                var nativeActField = AccessTools.Field(typeof(JigsawScreen), "nativeAct");
                var originalAct = nativeActField.GetValue(screen);
                nativeActField.SetValue(screen, graveyardAct);
                try
                {
                    var panField = AccessTools.Field(typeof(JigsawScreen), "pan");
                    Vector2 Pan() => (Vector2)panField.GetValue(screen)!;
                    void SetPan(Vector2 value) => panField.SetValue(screen, value);
                    Vector2 NodeScreen(JigsawNode node) => screen.MapControl.GetGlobalTransformWithCanvas() * screen.GridToCanvas(node.Center);
                    async Task PushMouse(MouseButton button, bool pressed, Vector2 position)
                    {
                        inputTree.Root.PushInput(new InputEventMouseButton { Position = position, GlobalPosition = position, ButtonIndex = button, Pressed = pressed }, true);
                        await inputTree.ToSignal(inputTree, SceneTree.SignalName.ProcessFrame);
                    }
                    async Task PushMotion(Vector2 position, Vector2 relative = default)
                    {
                        inputTree.Root.PushInput(new InputEventMouseMotion { Position = position, GlobalPosition = position, Relative = relative }, true);
                        await inputTree.ToSignal(inputTree, SceneTree.SignalName.ProcessFrame);
                    }

                    var targetNode = session.Map!.Nodes.First(n => n.Center == new GridPoint(3, 0));
                    var basePan = new Vector2(75, -31);
                    inputTree.Root.CanvasTransform = new Transform2D(0, new Vector2(45, 34));
                    SetPan(basePan);
                    Set(screen, "zoom", 1.7f);
                    adapter.Update(true);
                    var at = NodeScreen(targetNode);
                    int votes = 0;
                    int? lastVoted = null;
                    screen.CanVoteRequested = () => true;
                    screen.VoteRequested = id => { votes++; lastVoted = id; return JigsawResult.Ok; };

                    // 1. Short left click activates only on release, and only once, via default production gating.
                    await PushMouse(MouseButton.Left, true, at);
                    Check(votes == 0, "Graveyard Left press does not activate before release.");
                    await PushMotion(at + new Vector2(3, 2));
                    Check(Pan().IsEqualApprox(basePan) && votes == 0, "Motion within drag threshold neither pans nor activates.");
                    await PushMouse(MouseButton.Left, false, at + new Vector2(3, 2));
                    Check(votes == 1 && lastVoted == targetNode.Id, $"Graveyard short left release activates once (votes={votes}, last={lastVoted}, target={targetNode.Id}).");
                    await PushMouse(MouseButton.Left, false, at);
                    Check(votes == 1, "An extra stray left release does not activate a second time.");

                    // 2. Four-direction drags exceeding threshold pan and cancel activation even when returning to start.
                    foreach (var delta in new[] { new Vector2(20, 0), new Vector2(-20, 0), new Vector2(0, 20), new Vector2(0, -20) })
                    {
                        votes = 0;
                        SetPan(basePan);
                        var start = NodeScreen(targetNode);
                        await PushMouse(MouseButton.Left, true, start);
                        await PushMotion(start + delta);
                        Check(Pan().IsEqualApprox(basePan + delta), $"Graveyard drag {delta} beyond threshold pans in drag direction.");
                        await PushMotion(start);
                        Check(Pan().IsEqualApprox(basePan), $"Graveyard drag back from {delta} tracks back to start.");
                        await PushMouse(MouseButton.Left, false, start);
                        Check(votes == 0, $"Graveyard release after {delta} drag-out-and-back never activates.");
                    }

                    // 3. Empty-space drag pans without voting.
                    votes = 0;
                    SetPan(basePan);
                    var hitMethod = AccessTools.Method(typeof(JigsawScreen), "Hit");
                    var emptyLocal = Enumerable.Range(0, 20).SelectMany(x => Enumerable.Range(0, 10).Select(y => new Vector2(24 + x * 40, 24 + y * 24)))
                        .First(p => screen.MapControl.GetRect().Size.X > p.X && screen.MapControl.GetRect().Size.Y > p.Y && hitMethod.Invoke(screen, [p]) == null);
                    var emptyScreen = screen.MapControl.GetGlobalTransformWithCanvas() * emptyLocal;
                    await PushMouse(MouseButton.Left, true, emptyScreen);
                    await PushMotion(emptyScreen + new Vector2(18, -14));
                    Check(Pan().IsEqualApprox(basePan + new Vector2(18, -14)) && votes == 0, "Graveyard empty-space drag pans without voting.");
                    await PushMouse(MouseButton.Left, false, emptyScreen + new Vector2(18, -14));
                    Check(votes == 0, "Releasing an empty-space drag does not vote.");

                    // 4. Out-of-bounds press/release and node-edge slide within threshold cancel activation.
                    votes = 0;
                    SetPan(basePan);
                    at = NodeScreen(targetNode);
                    var outside = screen.MapControl.GetGlobalTransformWithCanvas() * new Vector2(-24, -24);
                    await PushMouse(MouseButton.Left, true, outside);
                    await PushMotion(at);
                    await PushMouse(MouseButton.Left, false, at);
                    Check(votes == 0, "Press starting outside the map cannot activate after moving onto a node.");

                    var canvasRect = new Rect2(Vector2.Zero, screen.MapControl.Size);
                    var edgeTarget = NodeScreen(targetNode);
                    var edgeLocal = screen.MapControl.GetGlobalTransformWithCanvas().AffineInverse() * edgeTarget;
                    SetPan(basePan + new Vector2(canvasRect.End.X - 4 - edgeLocal.X, 0));
                    var nearEdge = NodeScreen(targetNode);
                    await PushMouse(MouseButton.Left, true, nearEdge);
                    await PushMouse(MouseButton.Left, false, nearEdge + new Vector2(6, 0));
                    Check(votes == 0, "Releasing just outside map bounds cancels activation within threshold.");

                    votes = 0;
                    SetPan(basePan);
                    var nodeLocal = screen.GridToCanvas(targetNode.Center);
                    Vector2? offNodeLocal = null;
                    Vector2? onNodeLocal = null;
                    for (float dx = 0; dx < 400; dx += 1f)
                    {
                        var inside = nodeLocal + new Vector2(dx, 0);
                        var outsideNode = inside + new Vector2(4, 0);
                        if (canvasRect.HasPoint(inside) && canvasRect.HasPoint(outsideNode) &&
                            ((JigsawNode?)hitMethod.Invoke(screen, [inside]))?.Id == targetNode.Id &&
                            hitMethod.Invoke(screen, [outsideNode]) == null)
                        {
                            onNodeLocal = inside;
                            offNodeLocal = outsideNode;
                            break;
                        }
                    }
                    Check(onNodeLocal != null && offNodeLocal != null, "Locate a boundary point inside node hitbox 4px from empty canvas.");
                    var toScreen = screen.MapControl.GetGlobalTransformWithCanvas();
                    await PushMouse(MouseButton.Left, true, toScreen * onNodeLocal!.Value);
                    await PushMouse(MouseButton.Left, false, toScreen * offNodeLocal!.Value);
                    Check(votes == 0, "Sliding off the pressed node within threshold cancels activation.");

                    // 5. Modal opening mid-press cancels pending activation during and after modal.
                    votes = 0;
                    at = NodeScreen(targetNode);
                    var popup = new FakeJigsawModal { Name = "FakeModal" };
                    await PushMouse(MouseButton.Left, true, at);
                    modal.Add(popup);
                    try
                    {
                        await PushMouse(MouseButton.Left, false, at);
                        Check(votes == 0, "Releasing left while a modal is open does not activate.");
                    }
                    finally
                    {
                        modal.Clear();
                        if (GodotObject.IsInstanceValid(popup) && popup.GetParent() == null)
                        {
                            popup.Free();
                        }
                    }
                    await PushMouse(MouseButton.Left, false, at);
                    Check(votes == 0, "Releasing left after the modal closes does not revive the cancelled press.");

                    // 6. Mid-press priority takeover, toolbar overlap, drawing end, and wheel zoom cancel pending click.
                    votes = 0;
                    int priorityCalls = 0;
                    at = NodeScreen(targetNode);
                    await PushMouse(MouseButton.Left, true, at);
                    adapter.PriorityInput = ev =>
                    {
                        if (ev is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false })
                        {
                            priorityCalls++;
                            return true;
                        }
                        return false;
                    };
                    await PushMouse(MouseButton.Left, false, at);
                    adapter.PriorityInput = null;
                    await PushMouse(MouseButton.Left, false, at);
                    Check(priorityCalls == 1 && votes == 0, "Mid-press priority takeover cancels the pending Graveyard map gesture.");

                    votes = 0;
                    int strokesBefore = viewport.GetChildren().OfType<Line2D>().Count();
                    adapter.Toggle(DrawingMode.Drawing);
                    await PushMouse(MouseButton.Left, true, at);
                    await PushMotion(at + new Vector2(20, 0));
                    await PushMouse(MouseButton.Left, false, at + new Vector2(20, 0));
                    Check(viewport.GetChildren().OfType<Line2D>().Count() == strokesBefore + 1 && votes == 0,
                        "Finishing a drawing stroke on Graveyard does not activate the room underneath.");
                    inputTree.Root.PushInput(new InputEventKey { PhysicalKeycode = Key.Escape, Pressed = true }, true);
                    await inputTree.ToSignal(inputTree, SceneTree.SignalName.ProcessFrame);
                    Check(!adapter.IsDrawing && screen.IsVisibleInTree(), "Escape stops drawing on Graveyard without closing the map.");

                    votes = 0;
                    var oldToolsPos = tools.GlobalPosition;
                    try
                    {
                        tools.GlobalPosition += (inputTree.Root.CanvasTransform.AffineInverse() * at) - draw.GetGlobalRect().GetCenter();
                        await PushMouse(MouseButton.Left, true, at);
                        await PushMouse(MouseButton.Left, false, at);
                        Check(votes == 0, "Clicking an overlapping toolbar button on Graveyard does not vote.");
                    }
                    finally
                    {
                        tools.GlobalPosition = oldToolsPos;
                    }

                    votes = 0;
                    await PushMouse(MouseButton.Left, true, at);
                    await PushMouse(MouseButton.WheelUp, true, at);
                    await PushMouse(MouseButton.Left, false, at);
                    Check(votes == 0, "Wheel zoom cancels a pending Graveyard left-click candidate.");

                    // 7. Restoring vanilla Overgrowth reverts immediately to press activation.
                    votes = 0;
                    nativeActField.SetValue(screen, originalAct);
                    await PushMouse(MouseButton.Left, true, at);
                    Check(votes == 1, "Restoring vanilla Overgrowth triggers immediately on Left press.");
                    await PushMouse(MouseButton.Left, false, at);
                    Check(votes == 1, "Releasing vanilla Overgrowth does not activate twice.");
                }
                finally
                {
                    nativeActField.SetValue(screen, originalAct);
                }
            }, extraNodes: [modal], installController: true);
        }
        finally
        {
            modal.Free();
            AccessTools.Property(typeof(NModalContainer), "Instance").SetValue(null, priorModal);
        }
    }

    // Only absent scene startup and peripheral cursor refresh are suppressed; stroke creation stays native.
    private sealed class HarmonyScope : IDisposable
    {
        private readonly Harmony harmony = new("AllMatters.Tests.DrawingToolsHost");
        private readonly Node cursor;
        private readonly object? previousCursor;
        internal void SkipReady(Type type) => harmony.Patch(AccessTools.Method(type, "_Ready"),
            prefix: new HarmonyMethod(typeof(JigsawDrawingToolsTests), nameof(Skip)));
        internal HarmonyScope()
        {
            var skip = new HarmonyMethod(typeof(JigsawDrawingToolsTests), nameof(Skip));
            foreach (var type in new[] { typeof(NMapScreen), typeof(NMapDrawings), typeof(NMapDrawButton), typeof(NMapEraseButton)
#if !STS2_PUBLIC
                , typeof(NMapShareButton)
#endif
            }) harmony.Patch(AccessTools.Method(type, "_Ready"), prefix: skip);
            harmony.Patch(AccessTools.Method(typeof(NMapScreen), "_Process"), prefix: skip);
            harmony.Patch(AccessTools.Method(typeof(NMapDrawings), "UpdateLocalCursor"), prefix: skip);
            var cursorProperty = AccessTools.Property(typeof(NGame), "RemoteCursorContainer");
            previousCursor = cursorProperty.GetValue(NGame.Instance);
            cursor = (Node)Activator.CreateInstance(cursorProperty.PropertyType)!;
            cursorProperty.SetValue(NGame.Instance, cursor);
            harmony.Patch(AccessTools.Method(cursorProperty.PropertyType, "DrawingCursorStateChanged"), prefix: skip);
        }
        public void Dispose()
        {
            AccessTools.Property(typeof(NGame), "RemoteCursorContainer").SetValue(NGame.Instance, previousCursor);
            cursor.Free();
            harmony.UnpatchAll(harmony.Id);
        }
    }
}

internal sealed partial class FakeJigsawModal : Control, MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext.IScreenContext
{
    public int LeftClicks { get; private set; }
    public Control? DefaultFocusedControl => null;
    public Control? FocusedControlFromTopBar => null;
    public override void _GuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true })
        {
            LeftClicks++;
            AcceptEvent();
        }
    }
}


