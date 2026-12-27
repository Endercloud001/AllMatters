using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using AllMatters.Jigsaw;
using AllMatters.Jigsaw.Presentation;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

internal static class JigsawShamePaperMapTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        yield return ("Jigsaw Shame paper map 2x2 settings and TV matrix controls enable state", SettingsAndTvMatrix);
        yield return ("Jigsaw Shame paper map builds region standees, signs, folds on zoom, reveals in four pan directions, and restores", FoldUnfoldAndRegionPools);
        yield return ("Jigsaw Shame paper map degrades safely on missing assets and missing perspective type", MissingResourceDegradation);
        yield return ("Jigsaw Shame paper map scene draw follows settings/TV toggle, preserves regions and flat/share coordinates, and isolates non-Shame acts", SceneDrawAndCoordinateConsistency);
        yield return ("Jigsaw Shame paper cutouts use direct street placement and unified prop scale", PaperCutoutAndPropScale);
        if (System.Environment.GetEnvironmentVariable("ALLMATTERS_SHAME_DLL") is { Length: > 0 } path && File.Exists(path))
            yield return ("Jigsaw Shame paper map binds real TheShame.dll settings, TV suppression, and isolates perspective and draw patches", () => RealShameIntegration(path));
    }

    private sealed class MinimalMap : ActMap
    {
        protected override MapPoint?[,] Grid { get; } = new MapPoint?[2, 3];
        public override MapPoint StartingMapPoint { get; } = new(0, 0) { PointType = MapPointType.Ancient };
        public override MapPoint BossMapPoint { get; } = new(0, 2) { PointType = MapPointType.Boss };
        public override MapPoint? SecondBossMapPoint => null;

        internal MinimalMap()
        {
            Grid[0, 0] = StartingMapPoint;
            Grid[0, 1] = new(0, 1) { PointType = MapPointType.Monster };
            Grid[0, 2] = BossMapPoint;
            StartingMapPoint.AddChildPoint(Grid[0, 1]!);
            Grid[0, 1]!.AddChildPoint(BossMapPoint);
        }
    }

    private static void Check(bool value, string reason) => NativeEventTests.Check(value, reason);

    private static ImageTexture MakePixelTexture()
    {
        var image = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
        image.Fill(Colors.White);
        return ImageTexture.CreateFromImage(image);
    }

    private static JigsawRun CreateShameExploringMap()
    {
        var map = JigsawRun.CreateForAct(null, 74, 13, false, [1], [1], isShameAct: true,
            firstEncounters: ["SHAME_MASTER_GOVERNOR_BOSS"]);
        Check(map.ChooseEnd(1, EndChoice.Automatic).Success, "Choose automatic layout for Shame.");
        var solved = map.FinishAutomatic(map.AutomaticOperation!, JigsawAutomatic.Solve(map, 0));
        Check(solved.Success && map.ShameRegions.Count > 0, $"Solve Shame layout with regions: {solved.Reason}");
        Check(map.CompleteAncient(1).Success, "Complete ancient.");
        Check(map.Continue(1).Success, "Enter exploring phase.");
        return map;
    }

    private static Task SettingsAndTvMatrix()
    {
        Check(!JigsawShamePaperMap.IsShameAct(null), "Null act is not Shame.");
        Check(!JigsawShamePaperMap.IsShameActType(typeof(object)), "Non-ActModel is not Shame.");
        Check(!JigsawShamePaperMap.IsShameActType(typeof(Overgrowth)), "Overgrowth is not Shame.");
        Check(!JigsawShamePaperMap.IsShameActType(typeof(Glory)), "Glory is not Shame.");
        Check(JigsawShamePaperMap.TryCreate(null) == null, "TryCreate returns null for null act.");
        Check(JigsawShamePaperMap.TryCreate(ModelDb.Act<Overgrowth>()) == null, "TryCreate returns null for Overgrowth.");

        // Pure 2x2 matrix for ShouldEnable(PaperMap, SuppressPaperMap)
        Check(JigsawShamePaperMap.ShouldEnable(paperMapSetting: true, tvSuppressed: false), "PaperMap=on, TV=off enables paper map.");
        Check(!JigsawShamePaperMap.ShouldEnable(paperMapSetting: false, tvSuppressed: false), "PaperMap=off, TV=off disables paper map.");
        Check(!JigsawShamePaperMap.ShouldEnable(paperMapSetting: true, tvSuppressed: true), "PaperMap=on, TV=on disables paper map.");
        Check(!JigsawShamePaperMap.ShouldEnable(paperMapSetting: false, tvSuppressed: true), "PaperMap=off, TV=on disables paper map.");

        bool setting = true;
        bool tvSuppressed = false;
        using var tex = MakePixelTexture();
        var paperMap = JigsawShamePaperMap.CreateForTest(() => setting, () => tvSuppressed, _ => tex);

        Check(paperMap.IsEnabled && !paperMap.RefreshEnabled(), "Initial on/off state matches.");

        setting = false;
        Check(!paperMap.IsEnabled && paperMap.RefreshEnabled() && !paperMap.RefreshEnabled(),
            "Turning PaperMap off triggers a single refresh transition.");

        setting = true;
        tvSuppressed = true;
        Check(!paperMap.IsEnabled && !paperMap.RefreshEnabled(),
            "Enabling TV suppression keeps paper map disabled even with PaperMap=on.");

        setting = false;
        Check(!paperMap.IsEnabled && !paperMap.RefreshEnabled(),
            "Both PaperMap=off and TV=on remain disabled.");

        setting = true;
        tvSuppressed = false;
        Check(paperMap.IsEnabled && paperMap.RefreshEnabled(),
            "Restoring PaperMap=on and TV=off re-enables paper map.");

        return Task.CompletedTask;
    }

    private static Task FoldUnfoldAndRegionPools()
    {
        var map = CreateShameExploringMap();
        using var tex = MakePixelTexture();
        var table = JigsawShamePaperMap.CreatePropsTable();
        Check(table.Groups.ContainsKey("skyline") &&
              table.Groups.ContainsKey("lowSkyline") &&
              table.Groups.ContainsKey("yard") &&
              table.Groups.ContainsKey("regionFurnace") &&
              table.Groups.ContainsKey("regionTraction") &&
              table.Groups.ContainsKey("regionArchive"),
            "Shame props table defines skyline, lowSkyline, yard, and all three industrial region groups.");
        Check(table.Kinds["clock_tower"].NoFlip && table.Kinds["gas_lamp"].NoFlip &&
              table.Kinds["workshop"].NoFlip && table.Kinds["workshop_b"].NoFlip,
            "Directional Shame standees disallow horizontal flipping.");

        var paperMap = JigsawShamePaperMap.CreateForTest(() => true, () => false, _ => tex, table);
        paperMap.EnsureLayout(map, includeStandees: true);
        Check(paperMap.Standees.Count > 0 && paperMap.Signs.Count > 0, "Shame layout populates standees and room signs.");
        Check(paperMap.Signs.All(s => s.Room is not (JigsawRoom.Ancient or JigsawRoom.Boss or JigsawRoom.SecondBoss)),
            "Ancient and Boss nodes do not receive room signs.");

        var regionNames = new HashSet<string>(
            table.Groups["regionFurnace"]
                .Concat(table.Groups["regionTraction"])
                .Concat(table.Groups["regionArchive"])
                .Select(k => k.Name),
            StringComparer.Ordinal);
        var innerStandees = paperMap.Standees.Where(s => !s.IsOuter).ToArray();
        Check(innerStandees.Length > 0 && innerStandees.Any(s => regionNames.Contains(s.Kind.Name)),
            "Inner standees include industrial region props sourced from ShameRegions ownership.");

        var skylineNames = new HashSet<string>(
            table.Groups["skyline"].Concat(table.Groups["lowSkyline"]).Select(k => k.Name),
            StringComparer.Ordinal);
        Check(paperMap.Standees.Where(s => s.IsOuter).All(s => skylineNames.Contains(s.Kind.Name)),
            "Outer perimeter standees come exclusively from skyline and lowSkyline pools.");

        // Painter order: descending GridPos.Y (top draws first).
        for (int i = 1; i < paperMap.Standees.Count; i++)
            Check(paperMap.Standees[i - 1].GridPos.Y >= paperMap.Standees[i].GridPos.Y, "Shame standees are sorted back-to-front.");

        var canvasSize = new Vector2(800, 500);
        var center = new Vector2(
            (map.Nodes.Min(n => n.Center.X) + map.Nodes.Max(n => n.Center.X)) * 0.5f,
            (map.Nodes.Min(n => n.Center.Y) + map.Nodes.Max(n => n.Center.Y)) * 0.5f);
        float spanX = Math.Max(1f, map.Nodes.Max(n => n.Center.X + n.Radius + 1.6f) - map.Nodes.Min(n => n.Center.X - n.Radius - 1.6f));
        float spanY = Math.Max(1f, map.Nodes.Max(n => n.Center.Y + n.Radius + 1.6f) - map.Nodes.Min(n => n.Center.Y - n.Radius - 1.6f));
        float fitCell = Math.Min((canvasSize.X - 64f) / spanX, (canvasSize.Y - 64f) / spanY);
        Vector2 FitMap(Vector2 p) => canvasSize * 0.5f + new Vector2(p.X - center.X, -(p.Y - center.Y)) * fitCell;

        // 1. Full map visible -> all standees upright.
        paperMap.UpdateStandeeTargets(map.Nodes, FitMap, fitCell, canvasSize, isDrawingCapture: false, isPanning: false, Vector2.Zero);
        paperMap.AdvanceAnimations(0f, snap: true);
        Check(paperMap.AllNodesFit && paperMap.Standees.All(s => s.TargetUp == 1f && s.Up == 1f),
            "Full Shame map keeps all standees upright.");

        // 2. Zoomed in -> inner zone stays upright, outer rim folds down.
        float zoomCell = fitCell * 3.0f;
        Vector2 ZoomMap(Vector2 p) => canvasSize * 0.5f + new Vector2(p.X - center.X, -(p.Y - center.Y)) * zoomCell;
        paperMap.UpdateStandeeTargets(map.Nodes, ZoomMap, zoomCell, canvasSize, isDrawingCapture: false, isPanning: false, Vector2.Zero);
        paperMap.AdvanceAnimations(0f, snap: true);
        var innerZone = new Rect2(canvasSize * 0.14f, canvasSize * 0.72f);
        Check(!paperMap.AllNodesFit && paperMap.Standees.Any(s => s.IsOuter && s.TargetUp == 0f),
            "Zooming in folds outer Shame standees down.");
        Check(paperMap.Standees.Where(s => innerZone.HasPoint(ZoomMap(s.GridPos))).All(s => s.TargetUp == 1f),
            "Standees inside the zoom view zone always stay upright.");

        // 3. Four-direction drag reveal.
        foreach (var dir in new[] { Vector2.Right, Vector2.Left, Vector2.Down, Vector2.Up })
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
            Check(revealed.All(s => s.TargetUp == 1f), $"Dragging {dir} reveals outer Shame standees in that direction.");
            Check(opposite.All(s => s.TargetUp == 0f), $"Dragging {dir} keeps opposite outer Shame standees folded.");
        }

        // 4. Share capture snaps all standees upright even when zoomed.
        paperMap.UpdateStandeeTargets(map.Nodes, ZoomMap, zoomCell, canvasSize, isDrawingCapture: true, isPanning: false, Vector2.Zero);
        Check(paperMap.Standees.All(s => s.TargetUp == 1f), "Panorama capture forces all Shame standees upright.");

        // 5. Zoom back out restores all standees upright.
        paperMap.UpdateStandeeTargets(map.Nodes, FitMap, fitCell, canvasSize, isDrawingCapture: false, isPanning: false, Vector2.Zero);
        paperMap.AdvanceAnimations(1.0f);
        Check(paperMap.AllNodesFit && paperMap.Standees.All(s => s.Up == 1f), "Zooming back out restores all Shame standees upright.");

        return Task.CompletedTask;
    }

    private static Task PaperCutoutAndPropScale()
    {
        var paperMap = JigsawShamePaperMap.CreateForTest(() => true, () => false, _ => MakePixelTexture());
        var table = JigsawShamePaperMap.CreatePropsTable();
        foreach (var name in new[] { "barrels", "crates", "cannonballs", "cannon", "pipes", "coal", "papers", "bed" })
        {
            var kind = table.Kinds[name];
            Check(Math.Abs(paperMap.HeightUnitsForTest(kind, true) - paperMap.HeightUnitsForTest(kind, false)) < 0.0001f,
                $"Small Shame prop {name} keeps identical inner and outer height.");
        }
        var large = table.Kinds["tower_block"];
        Check(paperMap.HeightUnitsForTest(large, false) < paperMap.HeightUnitsForTest(large, true),
            "Large Shame props are softly compressed inside the map.");
        Check(!JigsawShamePaperMap.SpecialNodeUsesPlaza, "Boss and Ancient cutouts sit directly on streets without a plaza plate.");
        Check(JigsawShamePaperMap.SpecialNodeTint(JigsawRoom.Boss).R < 0.8f &&
              JigsawShamePaperMap.SpecialNodeTint(JigsawRoom.Ancient).R > 0.8f,
            "Shame special-node contract keeps dark Boss ink and warm Ancient paper colors.");
        return Task.CompletedTask;
    }

    private static Task MissingResourceDegradation()
    {
        var map = CreateShameExploringMap();
        using var tex = MakePixelTexture();

        // Missing all textures skips standees/signs without throwing.
        var noTextures = JigsawShamePaperMap.CreateForTest(() => true, () => false, _ => null);
        noTextures.EnsureLayout(map, includeStandees: true);
        Check(noTextures.Standees.Count == 0 && noTextures.Signs.Count == 0,
            "Missing all Shame paper textures skips standees and signs cleanly.");

        // Missing furnace texture skips only furnace while preserving other props.
        var noFurnace = JigsawShamePaperMap.CreateForTest(
            () => true,
            () => false,
            path => path.EndsWith("/furnace.png", StringComparison.Ordinal) ? null : tex);
        noFurnace.EnsureLayout(map, includeStandees: true);
        Check(noFurnace.Standees.Count > 0 && noFurnace.Standees.All(s => s.Kind.Name != "furnace"),
            "Missing furnace texture skips only furnace standees.");

        // Missing sign textures omit signs while keeping standees.
        var noSigns = JigsawShamePaperMap.CreateForTest(
            () => true,
            () => false,
            path => path.Contains("/sign_", StringComparison.Ordinal) ? null : tex);
        noSigns.EnsureLayout(map, includeStandees: true);
        Check(noSigns.Signs.Count == 0 && noSigns.Standees.Count > 0,
            "Missing sign textures omit signs while preserving standees.");

        // Missing ShameMapPerspective disables Shame paper map instead of risking un-isolated perspective offsets.
        var dynamicAssembly = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName("MissingPerspectiveShame_" + Guid.NewGuid().ToString("N")),
            AssemblyBuilderAccess.Run);
        var module = dynamicAssembly.DefineDynamicModule("Main");
        var typeBuilder = module.DefineType(
            JigsawShamePaperMap.ShameActTypeName,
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
        var fakeShameType = typeBuilder.CreateType()!;
        var fakeShameAct = (ActModel)RuntimeHelpers.GetUninitializedObject(fakeShameType);
        Check(JigsawShamePaperMap.IsShameAct(fakeShameAct), "Dynamic Shame test act matches target act name.");
        Check(!JigsawShamePaperMap.InstallPerspectiveBypass(fakeShameType),
            "Perspective bypass reports failure when ShameMapPerspective is absent.");
        Check(JigsawShamePaperMap.TryCreate(fakeShameAct) == null,
            "TryCreate returns null when Shame perspective bypass fails.");

        return Task.CompletedTask;
    }

    private static Task SceneDrawAndCoordinateConsistency() => JigsawHuntingTreasureTests.WithTreasure(true, async (session, _) =>
    {
        HeadlessUiHost.EnsureInputActions();
        using var ui = new JigsawNativeMapUiHost();
        var screen = await ui.Open(session);
        var shameMap = CreateShameExploringMap();
        var tree = (SceneTree)Engine.GetMainLoop();
        var window = (Window)screen.GetViewport();
        var previousWindowSize = window.Size;
        window.Size = new(1280, 720);
        screen.Size = new(1280, 720);
        var spField = AccessTools.Field(typeof(JigsawScreen), "shamePaperMap");
        var hitMethod = AccessTools.Method(typeof(JigsawScreen), "Hit");
        var panField = AccessTools.Field(typeof(JigsawScreen), "pan");
        var zoomField = AccessTools.Field(typeof(JigsawScreen), "zoom");
        var draggingField = AccessTools.Field(typeof(JigsawScreen), "dragging");
        var panDirField = AccessTools.Field(typeof(JigsawScreen), "panDirection");
        var canvas = (JigsawCanvas)screen.MapControl;
        var paper = screen.FindChildren("*", "Control", true, false).OfType<JigsawPaper>().Single();

        try
        {
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);

            // Non-Shame act never activates Shame paper map or Graveyard paper map.
            Check(screen.ShamePaperMap == null && screen.GraveyardMap == null,
                "Vanilla Overgrowth act creates neither Shame nor Graveyard paper map.");

            screen.SetMap(shameMap, session.Native.Act);
            var sampleNode = shameMap.Nodes.First();
            var baselinePos = screen.GridToCanvas(sampleNode.Center);
            var baselineOrigin = screen.DrawingOrigin;
            var baselineCell = screen.DrawingCell;
            using var tex = MakePixelTexture();

            // Verify all 4 (PaperMap x TvSuppressed) combinations in live JigsawScreen _Draw!
            bool setting = true;
            bool tvSuppressed = false;
            var shamePaper = JigsawShamePaperMap.CreateForTest(() => setting, () => tvSuppressed, _ => tex);
            spField.SetValue(screen, shamePaper);
            try
            {
                async Task Redraw()
                {
                    canvas.QueueRedraw();
                    paper.QueueRedraw();
                    await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                    await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                }

                // Case 1: PaperMap=true, TvSuppressed=false -> surface + paper decorations draw.
                setting = true; tvSuppressed = false;
                await Redraw();
                Check(shamePaper.LastBackgroundDrawn && shamePaper.LastPathDrawn && shamePaper.LastDecorationsDrawn && shamePaper.Standees.Count > 0,
                    "PaperMap=on, TV=off renders Shame city ground, streets, and paper standees.");
                Check(screen.GridToCanvas(sampleNode.Center).IsEqualApprox(baselinePos) &&
                      ((JigsawNode?)hitMethod.Invoke(screen, [baselinePos]))?.Id == sampleNode.Id,
                    "PaperMap=on, TV=off preserves flat coordinates and accurate hit-testing.");

                // Case 2: PaperMap=false, TvSuppressed=false -> keeps Shame surface, disables paper decorations.
                setting = false; tvSuppressed = false;
                await Redraw();
                Check(shamePaper.LastBackgroundDrawn && shamePaper.LastPathDrawn && !shamePaper.LastDecorationsDrawn,
                    "PaperMap=off, TV=off keeps Shame ground/streets while suppressing paper standee decorations.");
                Check(shameMap.ShameRegions.Count > 0 && ((JigsawNode?)hitMethod.Invoke(screen, [baselinePos]))?.Id == sampleNode.Id,
                    "PaperMap=off keeps industrial regions and accurate flat hit-testing.");

                // Case 3: PaperMap=true, TvSuppressed=true -> TV keeps Shame surface, suppresses paper decorations, zero double offset.
                setting = true; tvSuppressed = true;
                await Redraw();
                Check(shamePaper.LastBackgroundDrawn && shamePaper.LastPathDrawn && !shamePaper.LastDecorationsDrawn,
                    "PaperMap=on, TV=on keeps Shame ground/streets while suppressing paper standee decorations.");
                Check(screen.DrawingOrigin.IsEqualApprox(baselineOrigin) && screen.DrawingCell == baselineCell &&
                      screen.GridToCanvas(sampleNode.Center).IsEqualApprox(baselinePos) &&
                      ((JigsawNode?)hitMethod.Invoke(screen, [baselinePos]))?.Id == sampleNode.Id,
                    "TV suppression keeps exact flat coordinates with zero offset.");

                // Case 4: PaperMap=false, TvSuppressed=true -> keeps Shame surface, suppresses paper decorations.
                setting = false; tvSuppressed = true;
                await Redraw();
                Check(shamePaper.LastBackgroundDrawn && shamePaper.LastPathDrawn && !shamePaper.LastDecorationsDrawn,
                    "PaperMap=off, TV=on keeps Shame ground/streets while suppressing paper standee decorations.");

                // Zoom/pan/capture consistency with paper map re-enabled.
                setting = true; tvSuppressed = false;
                panField.SetValue(screen, new Vector2(36f, -24f));
                zoomField.SetValue(screen, 2.6f);
                draggingField.SetValue(screen, true);
                panDirField.SetValue(screen, Vector2.Right);
                await Redraw();
                var zoomedOrigin = screen.DrawingOrigin;
                var zoomedCell = screen.DrawingCell;
                var zoomedPos = screen.GridToCanvas(sampleNode.Center);
                Check(shamePaper.LastBackgroundDrawn && shamePaper.LastPathDrawn &&
                      zoomedPos.IsEqualApprox(zoomedOrigin + new Vector2(sampleNode.Center.X, -sampleNode.Center.Y) * zoomedCell),
                    "Zoomed/panned Shame paper map matches DrawingOrigin/DrawingCell coordinates.");

                screen.BeginDrawingCapture();
                try
                {
                    await Redraw();
                    Check(screen.DrawingCell == 48f &&
                          screen.GridToCanvas(sampleNode.Center).IsEqualApprox(screen.DrawingOrigin + new Vector2(sampleNode.Center.X, -sampleNode.Center.Y) * 48f) &&
                          shamePaper.Standees.All(s => s.Up == 1f),
                        "Share panorama capture uses 48px flat coordinates and snaps all Shame standees upright.");
                }
                finally
                {
                    screen.EndDrawingCapture();
                    draggingField.SetValue(screen, false);
                    panDirField.SetValue(screen, Vector2.Zero);
                }
                Check(screen.DrawingCell == zoomedCell && screen.DrawingOrigin.IsEqualApprox(zoomedOrigin),
                    "Ending share capture restores zoomed/panned camera coordinates.");

                // Missing city_ground and street fall back gracefully without throwing.
                var missingGround = JigsawShamePaperMap.CreateForTest(
                    () => true,
                    () => false,
                    path => path.EndsWith("/city_ground.png", StringComparison.Ordinal) || path.EndsWith("/street.png", StringComparison.Ordinal) ? null : tex);
                spField.SetValue(screen, missingGround);
                await Redraw();
                Check(!missingGround.LastBackgroundDrawn && !missingGround.LastPathDrawn &&
                      missingGround.Standees.Count > 0,
                    "Missing city_ground and street fall back cleanly while keeping available standees.");
                // Switching to non-target act clears Shame paper map.
                screen.SetMap(session.Map!, ModelDb.Act<Glory>());
                Check(screen.ShamePaperMap == null && screen.GraveyardMap == null,
                    "Switching to Glory clears Shame and Graveyard paper maps.");
            }
            finally
            {
                spField.SetValue(screen, null);
                panField.SetValue(screen, Vector2.Zero);
                zoomField.SetValue(screen, 1f);
                draggingField.SetValue(screen, false);
                panDirField.SetValue(screen, Vector2.Zero);
            }
        }
        finally
        {
            window.Size = previousWindowSize;
        }
    });

    private static async Task RealShameIntegration(string path)
    {
        var assembly = AssemblyLoadContext.GetLoadContext(typeof(ActModel).Assembly)!
            .LoadFromAssemblyPath(Path.GetFullPath(path));
        Type Core(string name) => assembly.GetType("TheShame.Core.Shame" + name, true)!;
        var shameActType = Core("Act");
        var stateType = Core("RegionState");
        var settingsType = Core("Settings");
        var tvLook = Core("TvLook");
        var perspective = Core("MapPerspective");
        var drawBeginPatch = Core("MapDrawBeginPatch");
        var drawMovePatch = Core("MapDrawMovePatch");

        var lookField = settingsType.GetField("_look", BindingFlags.Static | BindingFlags.NonPublic)!;
        var paperField = settingsType.GetField("_paperMap", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previousLook = lookField.GetValue(null);
        var previousPaper = paperField.GetValue(null);

        var encounters = new[] { "Workshop", "Hospital", "Archive" }
            .Select(name => assembly.GetType($"TheShame.Monsters.Shame{name}MachineRoom", true)!).ToArray();
        var bossTypes = new[] { "MasterGovernor", "CurtainCaller", "LastPageWhale", "ShiftSupervisor", "Ringmaster" }
            .Select(name => assembly.GetType($"TheShame.Monsters.Shame{name}Boss", true)!).ToArray();
        var injected = encounters.Concat(bossTypes).Append(shameActType).Append(stateType).Where(t => !ModelDb.Contains(t)).ToArray();

        try
        {
            foreach (var type in injected)
                ModelDb.Inject(type);

            Check(JigsawShamePaperMap.IsShameActType(shameActType), "Real ShameAct type is detected.");
            Check(JigsawShamePaperMap.InstallPerspectiveBypass(shameActType), "ShameMapPerspective and draw patch bypasses install cleanly.");
            Check(JigsawShamePaperMap.InstallSettingsReader(shameActType), "ShameSettings.PaperMap reader binds cleanly.");

            var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
            var modifier = ModelDb.GetById<ModifierModel>(ModelDb.GetId(stateType)).ToMutable();
            var run = RunState.CreateForTest([player], [ModelDb.Act<Overgrowth>()], [modifier], seed: "SHAME_PAPER_129");
            var acts = (IList<ActModel>)run.Acts;
            var vanilla = acts[0];
            var shameAct = ModelDb.GetById<ActModel>(ModelDb.GetId(shameActType)).ToMutable();
            var bosses = bossTypes.Select(t => ModelDb.GetById<EncounterModel>(ModelDb.GetId(t))).ToArray();
            shameAct.SetBossEncounter(bosses[0]);
#if !STS2_PUBLIC
            shameAct.GetRoomsDebug().Ancient = ModelDb.AllAncients.First();
#endif
            acts[0] = shameAct;
            run.Map = new MinimalMap();
            stateType.GetProperty("TvBossRun")!.SetValue(modifier, true);
            stateType.GetProperty("TvFixed")!.SetValue(modifier, false);
            stateType.GetProperty("TvChannel")!.SetValue(modifier, 0);

            RunManager.Instance.CleanUp(false);
            RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService());
            JigsawScreen? screen = null;
            NMapDrawings? drawings = null;
            ConditionalWeakTable<NMapDrawings, JigsawDrawingTools>? layersTable = null;
            try
            {
                JigsawShameRegionNative.Install(shameActType);
                JigsawShameTvNative.Install(shameActType);

                var order = JigsawShameBosses.Order(run);
                var map = JigsawRun.CreateForAct(null, 74, 13, false, [1], [1], isShameAct: true,
                    firstEncounters: order.Select(e => e.Id.Entry).ToArray());
                var session = JigsawNativeSession.Enable(run);
                typeof(JigsawNativeSession).GetMethod("SetActMap", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(session, [map, order]);

                var paperMap = JigsawShamePaperMap.TryCreate(shameAct);
                Check(paperMap != null, "TryCreate returns an active Shame paper map handler.");

                // 1. Editing phase: TV is suppressed by #128, so PaperMap setting alone controls enabled state.
                lookField.SetValue(null, "tv");
                paperField.SetValue(null, true);
                Check(JigsawShamePaperMap.ReadPaperMapSetting() && !JigsawShamePaperMap.ReadTvSuppressed() && paperMap!.IsEnabled,
                    "In Editing phase with TV mode, PaperMap=on remains enabled while #128 holds TV back.");
                paperField.SetValue(null, false);
                Check(!JigsawShamePaperMap.ReadPaperMapSetting() && !paperMap!.IsEnabled,
                    "In Editing phase, PaperMap=off disables Shame paper map.");

                // 2. Finalize to Ancient/Exploring: test full 2x2 matrix with real ShameSettings.PaperMap x ShameTvLook.SuppressPaperMap.
                Check(map.ChooseEnd(1, EndChoice.Automatic).Success &&
                      map.FinishAutomatic(map.AutomaticOperation!, JigsawAutomatic.Solve(map, 0)).Success,
                    "Finalize Shame map into Ancient phase.");
                Check(map.CompleteAncient(1).Success && map.Continue(1).Success, "Enter Exploring phase.");

                // (PaperMap=true, Look=paper -> TV off) => enabled
                lookField.SetValue(null, "paper");
                paperField.SetValue(null, true);
                Check(JigsawShamePaperMap.ReadPaperMapSetting() && !JigsawShamePaperMap.ReadTvSuppressed() && paperMap!.IsEnabled,
                    "Real TheShame: PaperMap=on, Look=paper enables paper map.");

                // (PaperMap=false, Look=paper -> TV off) => disabled
                paperField.SetValue(null, false);
                Check(!JigsawShamePaperMap.ReadPaperMapSetting() && !JigsawShamePaperMap.ReadTvSuppressed() && !paperMap!.IsEnabled,
                    "Real TheShame: PaperMap=off, Look=paper disables paper map.");

                // (PaperMap=true, Look=tv -> TV on) => disabled by SuppressPaperMap
                lookField.SetValue(null, "tv");
                paperField.SetValue(null, true);
                Check(JigsawShamePaperMap.ReadPaperMapSetting() && JigsawShamePaperMap.ReadTvSuppressed() && !paperMap!.IsEnabled,
                    "Real TheShame: PaperMap=on, Look=tv is suppressed by ShameTvLook.SuppressPaperMap.");

                // (PaperMap=false, Look=tv -> TV on) => disabled
                paperField.SetValue(null, false);
                Check(!JigsawShamePaperMap.ReadPaperMapSetting() && JigsawShamePaperMap.ReadTvSuppressed() && !paperMap!.IsEnabled,
                    "Real TheShame: PaperMap=off, Look=tv remains disabled.");

                // tvboss mode (TvFixed=true) does NOT suppress paper map.
                stateType.GetProperty("TvFixed")!.SetValue(modifier, true);
                paperField.SetValue(null, true);
                Check(!JigsawShamePaperMap.ReadTvSuppressed() && paperMap!.IsEnabled,
                    "Real TheShame: tvboss (TvFixed=true) follows ShameSettings.PaperMap.");
                stateType.GetProperty("TvFixed")!.SetValue(modifier, false);

                // 3. Perspective & draw patch isolation (both TV on and TV off).
                var activeProp = perspective.GetProperty("Active", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
                var attachMethod = perspective.GetMethod("Attach", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.ExactBinding, [typeof(NMapScreen), typeof(ActMap)])!;
                var refreshMethod = perspective.GetMethod("Refresh", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.ExactBinding, Type.EmptyTypes)!;
                var drawingPointToMap = perspective.GetMethod("DrawingPointToMap", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.ExactBinding, [typeof(NMapDrawings), typeof(Vector2)])!;
                var beginPrefix = drawBeginPatch.GetMethod("Prefix", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.ExactBinding,
                    [typeof(NMapDrawings), typeof(Vector2).MakeByRefType(), typeof(DrawingMode?)])!;
                var movePrefix = drawMovePatch.GetMethod("Prefix", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.ExactBinding,
                    [typeof(NMapDrawings), typeof(Vector2).MakeByRefType()])!;

                attachMethod.Invoke(null, [null!, run.Map]);
                refreshMethod.Invoke(null, null);
                Check(activeProp.GetValue(null) is false, "ShameMapPerspective.Attach is skipped and stays inactive during Jigsaw mode.");

                drawings = new NMapDrawings();
                layersTable = (ConditionalWeakTable<NMapDrawings, JigsawDrawingTools>)
                    AccessTools.Field(typeof(JigsawDrawingTools), "layers").GetValue(null)!;
                layersTable.Add(drawings, (JigsawDrawingTools)RuntimeHelpers.GetUninitializedObject(typeof(JigsawDrawingTools)));

                var input = new Vector2(185f, 342f);
                var mapped = (Vector2)drawingPointToMap.Invoke(null, [drawings, input])!;
                Check(mapped.IsEqualApprox(input), "DrawingPointToMap preserves exact coordinates for Jigsaw drawing layer.");

                object?[] beginArgs = [drawings, input, null];
                beginPrefix.Invoke(null, beginArgs);
                Check(((Vector2)beginArgs[1]!).IsEqualApprox(input), "ShameMapDrawBeginPatch.Prefix leaves Jigsaw coordinates untouched.");

                object?[] moveArgs = [drawings, input];
                movePrefix.Invoke(null, moveArgs);
                Check(((Vector2)moveArgs[1]!).IsEqualApprox(input), "ShameMapDrawMovePatch.Prefix leaves Jigsaw coordinates untouched.");

                // Even with TV mode active, screen coordinates stay flat and un-shifted.
                var tree = Engine.GetMainLoop() as SceneTree;
                if (tree?.Root != null)
                {
                    screen = JigsawScreen.Create(map, 1, () => { }, () => Task.CompletedTask, () => Task.CompletedTask, _ => Task.CompletedTask, () => { }, nativeAct: shameAct);
                    tree.Root.AddChild(screen);
                    screen.Size = new(1280, 720);
                    await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);

                    var sample = map.Nodes.First();
                    lookField.SetValue(null, "paper");
                    paperField.SetValue(null, true);
                    var posPaper = screen.GridToCanvas(sample.Center);

                    lookField.SetValue(null, "tv");
                    var posTv = screen.GridToCanvas(sample.Center);
                    Check(posPaper.IsEqualApprox(posTv),
                        "Real TheShame: switching between paper mode and TV mode produces identical flat coordinates (no double offset).");
                }
            }
            finally
            {
                if (drawings != null)
                {
                    layersTable?.Remove(drawings);
                    drawings.Free();
                }
                if (screen != null && GodotObject.IsInstanceValid(screen))
                {
                    screen.GetParent()?.RemoveChild(screen);
                    screen.QueueFree();
                }
                acts[0] = vanilla;
                RunManager.Instance.CleanUp(false);
            }
        }
        finally
        {
            lookField.SetValue(null, previousLook);
            paperField.SetValue(null, previousPaper);
            foreach (var type in injected)
                ModelDb.Remove(type);
        }
    }
}
