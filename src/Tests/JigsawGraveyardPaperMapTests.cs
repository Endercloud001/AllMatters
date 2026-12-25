using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using AllMatters.Jigsaw;
using AllMatters.Jigsaw.Presentation;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;

internal static class JigsawGraveyardPaperMapTests
{
    private const string SamplePropsJson = """
        {
          // Matches Graveyard 1.1.7 props.json schema
          "look": {
            "groundPx": 520,
            "groundDesat": 0.38,
            "groundTint": [0.60, 0.68, 0.74],
            "pathWidth": 46,
            "pathDesat": 0.35,
            "pathTint": [0.74, 0.78, 0.84],
            "standeeTint": [0.72, 0.75, 0.83],
            "plazaTint": [0.78, 0.82, 0.88],
            "plazaRadius": 32,
            "bossPlazaRadius": 80,
            "ancientPlazaRadius": 84,
            "lit": 1,
            "glow": 1,
            "vignette": 0.58,
          },
          "kinds": {
            "cypress": { "units": 4.5, "weight": 6 },
            "headstone_round": { "units": 1, "weight": 4 },
            "lamp_post": { "units": 2.2, "weight": 6, "light": "lantern" },
            "weed_grass": { "height": 24.5, "weight": 5, "noShadow": true }
          },
          "lights": {
            "lantern": { "flicker": 0.22, "rate": 3.2, "bloom": 0.55, "bloomSize": 2.6, "pool": 1.5 }
          },
          "groups": {
            "landmark": ["cypress"],
            "grave": ["headstone_round"],
            "pathLight": ["lamp_post"],
            "weed": ["weed_grass"]
          },
          "layout": { "unit": 54 },
          "signs": {
            "sign_a": { "faceX": -0.5, "faceY": 140.5, "faceW": 89, "faceH": 83 },
            "sign_elite": { "faceX": -0.5, "faceY": 143.0, "faceW": 103, "faceH": 62 }
          },
          "roomSigns": { "small": ["sign_a"], "elite": "sign_elite" },
          "moods": {
            "morning": { "standeeTint": [0.92, 0.93, 0.97], "lit": 0, "glow": 0, "vignette": 0.76 },
            "afternoon": { "standeeTint": [1.0, 0.98, 0.93], "lit": 0, "glow": 0, "vignette": 0.82 },
            "dusk": { "standeeTint": [0.86, 0.72, 0.70], "lit": 0.75, "glow": 0.45, "vignette": 0.55 },
            "night": { "standeeTint": [0.50, 0.55, 0.68], "lit": 1, "glow": 1.2, "vignette": 0.48 }
          }
        }
        """;

    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        yield return ("Jigsaw graveyard paper map parses props, moods, and refreshes ForMap lighting", PropsAndMoodRefresh);
        yield return ("Jigsaw graveyard paper map keeps small prop scale continuous and compresses large landmarks", PropScaleParity);
        yield return ("Jigsaw graveyard paper map tolerates missing props.json and degrades per missing texture", MissingResourceDegradation);
        yield return ("Jigsaw graveyard paper map folds outer props on zoom, reveals in four pan directions, and restores on zoom-out or share", FoldUnfoldAndFourWayPan);
        yield return ("Jigsaw graveyard paper map draws via scene entry, isolates non-target acts, tolerates missing assets, and keeps coordinates aligned", SceneDrawVanillaAndMissingAssets);
        if (System.Environment.GetEnvironmentVariable("ALLMATTERS_GRAVEYARD_DLL") is { Length: > 0 } path)
        {
            yield return ("Jigsaw graveyard paper map binds real Graveyard act and bypasses GraveyardMapPerspective safely", () => RealGraveyardBypass(path));
        }
    }

    private static void Check(bool value, string reason) => NativeEventTests.Check(value, reason);

    private static ImageTexture MakePixelTexture()
    {
        var image = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
        image.Fill(Colors.White);
        return ImageTexture.CreateFromImage(image);
    }

    private static JigsawRun CreateExploringMap()
    {
        var map = JigsawRun.Create(75);
        Check(map.ChooseEnd(1, EndChoice.Automatic).Success, "Choose automatic layout.");
        Check(map.FinishAutomatic(map.AutomaticOperation!, JigsawAutomatic.Solve(map, 0)).Success, "Solve layout.");
        Check(map.CompleteAncient(1).Success, "Complete ancient.");
        Check(map.Continue(1).Success, "Enter exploring phase.");
        return map;
    }

    private static Task PropsAndMoodRefresh()
    {
        Check(!JigsawGraveyardPaperMap.IsGraveyardAct(null), "Null act is not Graveyard.");
        Check(!JigsawGraveyardPaperMap.IsGraveyardActType(typeof(object)), "Non-ActModel type is not Graveyard.");
        Check(!JigsawGraveyardPaperMap.IsGraveyardActType(typeof(Overgrowth)), "Overgrowth is not Graveyard.");
        Check(JigsawGraveyardPaperMap.TryCreate(null) == null, "TryCreate returns null for null act.");
        Check(JigsawGraveyardPaperMap.TryCreate(ModelDb.Act<Overgrowth>()) == null, "TryCreate returns null for non-target Overgrowth act.");

        Check(JigsawGraveyardPaperMap.PaperPropsTable.Parse("not json {") == null, "Malformed props JSON returns null without throwing.");
        Check(JigsawGraveyardPaperMap.PaperPropsTable.Parse("") == null, "Empty props JSON returns null.");
        Check(JigsawGraveyardPaperMap.PaperPropsTable.Parse("[]") == null, "Non-object props JSON returns null.");
        Check(JigsawGraveyardPaperMap.GraveyardEmblemBase(null) == null && JigsawGraveyardPaperMap.GraveyardEmblemBase("") == null,
            "Null or empty boss path returns null emblem base.");
        Check(JigsawGraveyardPaperMap.GraveyardEmblemBase("res://Graveyard/images/map/boss/gy_tombstone_boss_icon") ==
              "res://Graveyard/images/map/boss/gy_tombstone_boss_emblem", "Graveyard boss icon path maps to emblem base.");
        Check(JigsawGraveyardPaperMap.GraveyardEmblemBase("res://Graveyard/images/map/boss/gy_doll_boss") ==
              "res://Graveyard/images/map/boss/gy_doll_boss_emblem", "Graveyard boss path without _icon suffix maps to emblem base.");
        Check(JigsawGraveyardPaperMap.GraveyardEmblemBase("res://images/map/boss.png") == null, "Non-Graveyard boss path does not map to Graveyard emblem.");

        var table = JigsawGraveyardPaperMap.PaperPropsTable.Parse(SamplePropsJson);
        Check(table != null, "Valid Graveyard props JSON parses cleanly with comments and trailing commas.");
        Check(table!.Kinds.Count == 4 && table.MoodNames.Count == 4 && table.Lights.ContainsKey("lantern"), "All kinds, lights, and moods parsed.");

        string mood = "morning";
        var paperMap = JigsawGraveyardPaperMap.CreateForTest(table, _ => null, () => mood);
        Check(paperMap.CurrentMood == "morning" && paperMap.CurrentLook.Lit == 0f, "Initial morning look applied from mood provider.");
        Check(!paperMap.RefreshMood(), "Unchanged mood reports no refresh needed.");

        mood = "dusk";
        Check(paperMap.RefreshMood() && paperMap.CurrentMood == "dusk" && paperMap.CurrentLook.Lit == 0.75f, "Transition to dusk updates lighting immediately.");

        mood = "night";
        Check(paperMap.RefreshMood() && paperMap.CurrentMood == "night" && paperMap.CurrentLook.Glow == 1.2f, "Transition to night updates glow immediately.");

        mood = "afternoon";
        Check(paperMap.RefreshMood() && paperMap.CurrentMood == "afternoon" && paperMap.CurrentLook.Lit == 0f, "Transition to afternoon updates lighting immediately.");

        return Task.CompletedTask;
    }

    private static Task PropScaleParity()
    {
        var table = JigsawGraveyardPaperMap.PaperPropsTable.Parse(SamplePropsJson)!;
        var paperMap = JigsawGraveyardPaperMap.CreateForTest(table, _ => null, () => "night");

        // These values mirror the Graveyard props.json unit-based graves, lamps,
        // and a pixel-height weed entry. Tiny entries exercise the shared floor.
        foreach (var name in new[] { "headstone_round", "lamp_post", "weed_grass" })
        {
            var kind = table.Kinds[name];
            float outer = paperMap.HeightUnitsForTest(kind, outer: true);
            float inner = paperMap.HeightUnitsForTest(kind, outer: false);
            Check(Math.Abs(outer - inner) < 0.0001f,
                $"Small Graveyard prop {name} keeps identical inner and outer height.");
        }

        var landmark = table.Kinds["cypress"];
        float landmarkOuter = paperMap.HeightUnitsForTest(landmark, outer: true);
        float landmarkInner = paperMap.HeightUnitsForTest(landmark, outer: false);
        Check(landmarkInner < landmarkOuter,
            "Large Graveyard cypress landmarks are softly compressed inside the map.");
        Check(landmarkInner > 1.15f,
            "Large Graveyard landmark compression preserves visible headroom above the threshold.");
        return Task.CompletedTask;
    }

    private static Task MissingResourceDegradation()
    {
        var map = CreateExploringMap();
        var table = JigsawGraveyardPaperMap.PaperPropsTable.Parse(SamplePropsJson)!;
        using var tex = MakePixelTexture();

        // 1. Missing props.json (null table) keeps map safe with zero standees/signs.
        var noTable = JigsawGraveyardPaperMap.CreateForTest(null, _ => tex, () => "night");
        noTable.BuildLayout(map.Nodes, map.Edges, includeStandees: true);
        Check(!noTable.HasPropsTable && noTable.Standees.Count == 0 && noTable.Signs.Count == 0,
            "Missing props.json produces no standees or signs.");

        // 2. Missing outer landmark texture skips only that kind while preserving inner graves/signs.
        var noCypress = JigsawGraveyardPaperMap.CreateForTest(
            table,
            path => path.EndsWith("/cypress.png", StringComparison.Ordinal) ? null : tex,
            () => "dusk");
        noCypress.BuildLayout(map.Nodes, map.Edges, includeStandees: true);
        Check(noCypress.Standees.All(s => s.Kind.Name != "cypress") && noCypress.Standees.Count > 0 && noCypress.Signs.Count > 0,
            "Missing cypress texture skips only cypress while keeping available standees and signs.");

        // 3. Missing sign textures skip signs cleanly without dropping decorations.
        var noSigns = JigsawGraveyardPaperMap.CreateForTest(
            table,
            path => path.Contains("/sign_", StringComparison.Ordinal) ? null : tex,
            () => "morning");
        noSigns.BuildLayout(map.Nodes, map.Edges, includeStandees: true);
        Check(noSigns.Signs.Count == 0 && noSigns.Standees.Count > 0,
            "Missing sign textures omit signs while retaining decorations.");

        // 4. Bypass failure disables custom Graveyard paper map instead of risking duplicate/offset rendering.
        var assemblyName = new AssemblyName("MissingPerspectiveGraveyard_" + Guid.NewGuid().ToString("N"));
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
        var fakeGraveyardType = typeBuilder.CreateType()!;
        var fakeGraveyardAct = (ActModel)RuntimeHelpers.GetUninitializedObject(fakeGraveyardType);
        Check(JigsawGraveyardPaperMap.IsGraveyardAct(fakeGraveyardAct),
            "Dynamic Graveyard test act matches target act name.");
        Check(!JigsawGraveyardPaperMap.InstallPerspectiveBypass(fakeGraveyardType),
            "Perspective bypass reports failure when GraveyardMapPerspective is absent.");
        Check(JigsawGraveyardPaperMap.TryCreate(fakeGraveyardAct) == null,
            "TryCreate returns null when perspective bypass fails.");

        return Task.CompletedTask;
    }

    private static Task FoldUnfoldAndFourWayPan()
    {
        var table = JigsawGraveyardPaperMap.PaperPropsTable.Parse(SamplePropsJson)!;
        using var tex = MakePixelTexture();
        var paperMap = JigsawGraveyardPaperMap.CreateForTest(table, _ => tex, () => "night");
        var map = CreateExploringMap();
        paperMap.BuildLayout(map.Nodes, map.Edges, includeStandees: true);
        Check(paperMap.Standees.Count > 0 && paperMap.Signs.Count > 0, "Layout builds both standees and room signs.");
        float nodeMinX = map.Nodes.Min(n => n.Center.X - n.Radius);
        float nodeMaxX = map.Nodes.Max(n => n.Center.X + n.Radius);
        float nodeMinY = map.Nodes.Min(n => n.Center.Y - n.Radius);
        float nodeMaxY = map.Nodes.Max(n => n.Center.Y + n.Radius);
        var outer = paperMap.Standees.Where(s => s.IsOuter).ToArray();
        Check(outer.Length >= 4 && outer.Any(s => s.GridPos.X <= nodeMinX - 10f || s.GridPos.X >= nodeMaxX + 10f ||
                                                   s.GridPos.Y <= nodeMinY - 7f || s.GridPos.Y >= nodeMaxY + 7f),
            "Outer Graveyard decorations cover the broad overscan beyond the former single perimeter ring.");
        Check(paperMap.Signs.All(s => s.Room is not (JigsawRoom.Ancient or JigsawRoom.Boss or JigsawRoom.SecondBoss)),
            "Ancient and Boss nodes do not receive room signs.");

        // Painter order: descending GridPos.Y (top of map draws first).
        for (int i = 1; i < paperMap.Standees.Count; i++)
        {
            Check(paperMap.Standees[i - 1].GridPos.Y >= paperMap.Standees[i].GridPos.Y, "Standees are sorted back-to-front.");
        }

        var canvasSize = new Vector2(800, 500);
        var center = new Vector2(
            (map.Nodes.Min(n => n.Center.X) + map.Nodes.Max(n => n.Center.X)) * 0.5f,
            (map.Nodes.Min(n => n.Center.Y) + map.Nodes.Max(n => n.Center.Y)) * 0.5f);
        float spanX = Math.Max(1f, map.Nodes.Max(n => n.Center.X + n.Radius + 1.6f) - map.Nodes.Min(n => n.Center.X - n.Radius - 1.6f));
        float spanY = Math.Max(1f, map.Nodes.Max(n => n.Center.Y + n.Radius + 1.6f) - map.Nodes.Min(n => n.Center.Y - n.Radius - 1.6f));
        float fitCell = Math.Min((canvasSize.X - 64f) / spanX, (canvasSize.Y - 64f) / spanY);
        Vector2 FitMap(Vector2 p) => canvasSize * 0.5f + new Vector2(p.X - center.X, -(p.Y - center.Y)) * fitCell;

        // 1. Full map fits -> every standee targets upright (1).
        paperMap.UpdateStandeeTargets(map.Nodes, FitMap, fitCell, canvasSize, isDrawingCapture: false, isPanning: false, Vector2.Zero);
        paperMap.AdvanceAnimations(0f, snap: true);
        Check(paperMap.AllNodesFit && paperMap.Standees.All(s => s.TargetUp == 1f && s.Up == 1f),
            "When full map fits viewport, all decorations stay upright.");

        // 2. Zoomed in so full map does not fit -> outer rim lies down, inner zoom zone stays upright.
        float zoomCell = fitCell * 3.0f;
        Vector2 ZoomMap(Vector2 p) => canvasSize * 0.5f + new Vector2(p.X - center.X, -(p.Y - center.Y)) * zoomCell;
        paperMap.UpdateStandeeTargets(map.Nodes, ZoomMap, zoomCell, canvasSize, isDrawingCapture: false, isPanning: false, Vector2.Zero);
        paperMap.AdvanceAnimations(0f, snap: true);
        var outerLying = paperMap.Standees.Where(s => s.IsOuter && s.TargetUp == 0f).ToArray();
        Check(!paperMap.AllNodesFit && outerLying.Length > 0, "Zooming past full map folds outer decorations down.");

        var innerZone = new Rect2(canvasSize * 0.14f, canvasSize * 0.72f);
        Check(paperMap.Standees.Where(s => innerZone.HasPoint(ZoomMap(s.GridPos))).All(s => s.TargetUp == 1f),
            "Decorations inside the zoom view zone always stay upright.");

        // 3. Four-direction drag reveals outer props in the mouse movement direction while opposite side stays down.
        var directions = new[] { Vector2.Right, Vector2.Left, Vector2.Down, Vector2.Up };
        foreach (var dir in directions)
        {
            paperMap.UpdateStandeeTargets(map.Nodes, ZoomMap, zoomCell, canvasSize, isDrawingCapture: false, isPanning: true, dir);
            var revealed = paperMap.Standees.Where(s =>
            {
                var offset = ZoomMap(s.GridPos) - canvasSize * 0.5f;
                return !innerZone.HasPoint(ZoomMap(s.GridPos)) && offset.Length() > 1f && offset.Normalized().Dot(dir) >= 0.75f;
            }).ToArray();
            var opposite = paperMap.Standees.Where(s =>
            {
                var offset = ZoomMap(s.GridPos) - canvasSize * 0.5f;
                return !innerZone.HasPoint(ZoomMap(s.GridPos)) && offset.Length() > 1f && offset.Normalized().Dot(dir) <= -0.75f;
            }).ToArray();
            Check(revealed.All(s => s.TargetUp == 1f), $"Dragging {dir} flips outer props in that direction upright.");
            Check(opposite.All(s => s.TargetUp == 0f), $"Dragging {dir} leaves opposite outer props folded down.");
        }

        // 4. Share panorama capture forces every standee upright even when zoomed.
        paperMap.UpdateStandeeTargets(map.Nodes, ZoomMap, zoomCell, canvasSize, isDrawingCapture: true, isPanning: false, Vector2.Zero);
        Check(paperMap.Standees.All(s => s.TargetUp == 1f), "Panorama capture forces all decorations upright.");

        // 5. Zooming back out restores all decorations upright.
        paperMap.UpdateStandeeTargets(map.Nodes, FitMap, fitCell, canvasSize, isDrawingCapture: false, isPanning: false, Vector2.Zero);
        paperMap.AdvanceAnimations(1.0f);
        Check(paperMap.AllNodesFit && paperMap.Standees.All(s => s.Up == 1f), "Zooming back out restores all decorations upright.");

        return Task.CompletedTask;
    }

    private static Task SceneDrawVanillaAndMissingAssets() => JigsawHuntingTreasureTests.WithTreasure(true, async (session, _) =>
    {
        HeadlessUiHost.EnsureInputActions();
        using var ui = new JigsawNativeMapUiHost();
        var screen = await ui.Open(session);
        var map = session.Map!;
        var tree = (SceneTree)Engine.GetMainLoop();
        var window = (Window)screen.GetViewport();
        var previousWindowSize = window.Size;
        window.Size = new(1280, 720);
        screen.Size = new(1280, 720);
        try
        {
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);

            // Vanilla act never activates Graveyard paper map.
            Check(screen.GraveyardMap == null, "Vanilla Overgrowth act does not create Graveyard paper map.");
            var canvas = (JigsawCanvas)screen.MapControl;
            var paper = screen.FindChildren("*", "Control", true, false).OfType<JigsawPaper>().SingleOrDefault()
                ?? throw new InvalidOperationException("Locate JigsawPaper child.");
            var sampleNode = map.Nodes.First();
            var vanillaNodePos = screen.GridToCanvas(sampleNode.Center);
            canvas.QueueRedraw();
            paper.QueueRedraw();
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);

            // Inject a test Graveyard paper map with missing textures: draw & coordinates must remain usable without throwing.
            var table = JigsawGraveyardPaperMap.PaperPropsTable.Parse(SamplePropsJson)!;
            var gmField = AccessTools.Field(typeof(JigsawScreen), "graveyardMap");
            var missingTexMap = JigsawGraveyardPaperMap.CreateForTest(table, _ => null, () => "dusk");
            gmField.SetValue(screen, missingTexMap);
            try
            {
                canvas.QueueRedraw();
                paper.QueueRedraw();
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                Check(!missingTexMap.LastBackgroundDrawn && !missingTexMap.LastPathDrawn,
                    "Missing ground and path textures fall back cleanly to vanilla paper and path inside _Draw.");
                Check(screen.GridToCanvas(sampleNode.Center).IsEqualApprox(vanillaNodePos),
                    "Graveyard flat paper map keeps node canvas coordinates identical to vanilla.");
                var hitMethod = AccessTools.Method(typeof(JigsawScreen), "Hit");
                Check(((JigsawNode?)hitMethod.Invoke(screen, [vanillaNodePos]))?.Id == sampleNode.Id,
                    "Node hit-testing matches drawn canvas coordinates with missing assets.");
            }
            finally
            {
                gmField.SetValue(screen, null);
            }

            // Missing path texture only: ground still draws, path returns false to fall back to vanilla dotted path.
            using var tex = MakePixelTexture();
            var missingPathOnly = JigsawGraveyardPaperMap.CreateForTest(
                table,
                path => path.EndsWith("/path.png", StringComparison.Ordinal) ? null : tex,
                () => "afternoon");
            gmField.SetValue(screen, missingPathOnly);
            try
            {
                canvas.QueueRedraw();
                paper.QueueRedraw();
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                Check(missingPathOnly.LastBackgroundDrawn && !missingPathOnly.LastPathDrawn,
                    "Ground texture stays active while missing path texture falls back to vanilla path inside _Draw.");
            }
            finally
            {
                gmField.SetValue(screen, null);
            }

            // Inject with valid in-memory textures: real JigsawPaper._Draw & JigsawCanvas._Draw paths run cleanly.
            var loadedMap = JigsawGraveyardPaperMap.CreateForTest(table, _ => tex, () => "night");
            gmField.SetValue(screen, loadedMap);
            try
            {
                var panField = AccessTools.Field(typeof(JigsawScreen), "pan");
                var zoomField = AccessTools.Field(typeof(JigsawScreen), "zoom");
                var draggingField = AccessTools.Field(typeof(JigsawScreen), "dragging");
                var panDirField = AccessTools.Field(typeof(JigsawScreen), "panDirection");
                panField.SetValue(screen, new Vector2(40, -25));
                zoomField.SetValue(screen, 2.8f);
                draggingField.SetValue(screen, true);
                panDirField.SetValue(screen, Vector2.Right);
                canvas.QueueRedraw();
                paper.QueueRedraw();
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);

                var zoomedOrigin = screen.DrawingOrigin;
                var zoomedCell = screen.DrawingCell;
                var zoomedPos = screen.GridToCanvas(sampleNode.Center);
                Check(loadedMap.LastBackgroundDrawn && loadedMap.LastPathDrawn,
                    "Mounted ground and path textures execute inside real JigsawPaper._Draw and JigsawCanvas._Draw.");
                Check(zoomedPos.IsEqualApprox(zoomedOrigin + new Vector2(sampleNode.Center.X, -sampleNode.Center.Y) * zoomedCell),
                    "Zoomed/panned node coordinate matches DrawingOrigin/DrawingCell exactly.");
                Check(loadedMap.Standees.Count > 0 && loadedMap.Signs.Count > 0,
                    "Target-act DrawMap frame populates standees and room signs.");

                // Panorama capture resets camera to full-map flat coordinates and restores afterward.
                screen.BeginDrawingCapture();
                try
                {
                    Check(screen.DrawingCell == 48f && screen.GridToCanvas(sampleNode.Center).IsEqualApprox(screen.DrawingOrigin + new Vector2(sampleNode.Center.X, -sampleNode.Center.Y) * 48f),
                        "Share capture uses unified 48px flat coordinates.");
                    canvas.QueueRedraw();
                    paper.QueueRedraw();
                    await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                    await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                    Check(loadedMap.Standees.All(s => s.Up == 1f), "Share capture snaps all Graveyard standees upright.");
                }
                finally
                {
                    screen.EndDrawingCapture();
                    draggingField.SetValue(screen, false);
                    panDirField.SetValue(screen, Vector2.Zero);
                }
                Check(screen.DrawingCell == zoomedCell && screen.DrawingOrigin.IsEqualApprox(zoomedOrigin),
                    "Ending share capture restores exact zoomed/panned camera coordinates.");

                // Switching to a different non-target act clears Graveyard paper map state.
                screen.SetMap(map, ModelDb.Act<Glory>());
                Check(screen.GraveyardMap == null,
                    "Switching to non-target Glory act clears Graveyard paper map.");
                screen.SetMap(map, session.Native.Act);
            }
            finally
            {
                gmField.SetValue(screen, null);
            }
        }
        finally
        {
            window.Size = previousWindowSize;
        }
    });

    private static Task RealGraveyardBypass(string path)
    {
        var assembly = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(ActModel).Assembly)!
            .LoadFromAssemblyPath(Path.GetFullPath(path));
        var graveyardType = assembly.GetType(JigsawGraveyardPaperMap.GraveyardActTypeName, throwOnError: true)!;
        Check(JigsawGraveyardPaperMap.IsGraveyardActType(graveyardType), "Real Graveyard act type is detected.");
        Check(!JigsawGraveyardPaperMap.IsGraveyardActType(typeof(Overgrowth)), "Overgrowth is not detected as Graveyard.");
        Check(JigsawGraveyardPaperMap.InstallPerspectiveBypass(graveyardType), "GraveyardMapPerspective bypass installs against loaded assembly.");
        Check(JigsawGraveyardPaperMap.InstallClockReader(graveyardType), "GraveyardTimeOfDay.ForMap reader binds against loaded assembly.");

        var act = (ActModel)RuntimeHelpers.GetUninitializedObject(graveyardType);
        Check(JigsawGraveyardPaperMap.IsGraveyardAct(act), "Real Graveyard ActModel instance is detected.");
        var created = JigsawGraveyardPaperMap.TryCreate(act);
        Check(created != null, "TryCreate returns an active Graveyard paper map handler even when PCK assets are absent.");

        var perspective = assembly.GetType("Graveyard.Core.Map.GraveyardMapPerspective", throwOnError: true)!;
        var drawingPointToMap = AccessTools.Method(perspective, "DrawingPointToMap");
        var input = new Vector2(123f, 456f);
        var drawings = new NMapDrawings();
        try
        {
            var result = (Vector2)drawingPointToMap.Invoke(null, [drawings, input])!;
            Check(result.IsEqualApprox(input), "DrawingPointToMap leaves coordinates untouched when not attached.");
        }
        finally
        {
            drawings.Free();
        }
        return Task.CompletedTask;
    }
}
