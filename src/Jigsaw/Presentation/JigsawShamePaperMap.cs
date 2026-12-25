using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;

namespace AllMatters.Jigsaw.Presentation;

/// <summary>
/// Flat paper-city presentation for TheShame act in jigsaw mode.
/// Reuses <see cref="JigsawGraveyardPaperMap"/> layout, draw, and fold/unfold logic
/// with TheShame assets, strictly respecting ShameSettings.PaperMap and
/// ShameTvLook.SuppressPaperMap while isolating ShameMapPerspective and its draw patches.
/// </summary>
internal static class JigsawShamePaperMap
{
    internal const string ShameActTypeName = "TheShame.Core.ShameAct";
    internal const string PaperDir = "res://TheShame/images/map/paper/";

    private const string LightGlow = "shame_glow";

    private static Type? bypassedAct;
    private static MethodInfo? detachPerspective;
    private static Type? settingsAct;
    private static PropertyInfo? paperMapProp;

    internal static bool IsShameAct(ActModel? act) =>
        act != null && IsShameActType(act.GetType());

    internal static bool IsShameActType(Type? actType) =>
        actType != null &&
        typeof(ActModel).IsAssignableFrom(actType) &&
        actType.FullName == ShameActTypeName;

    internal static bool ShouldEnable(bool paperMapSetting, bool tvSuppressed) =>
        paperMapSetting && !tvSuppressed;

    internal static JigsawGraveyardPaperMap.PaperTheme CreateTheme(Func<bool> enabledProvider) => new(
        PaperDir,
        "city_ground",
        "street",
        "plaza",
        "disc",
        "disc",
        ["skyline"],
        "lowSkyline",
        ["yard"],
        [],
        static kind => kind switch
        {
            JigsawShameMachine.Furnace => "regionFurnace",
            JigsawShameMachine.Traction => "regionTraction",
            JigsawShameMachine.Archive => "regionArchive",
            _ => "yard"
        },
        enabledProvider,
        KeepSurfaceWhenDisabled: true,
        DrawEmptySigns: false,
        InnerDensityPercent: 30,
        InnerNodeClearance: 1.35f,
        InnerEdgeClearance: 0.92f,
        InnerHeadroomCheck: 0.65f,
        InnerMinSpacing: 1.9f,
        InnerHeightScale: 0.65f,
        InnerMaxHeight: 1.75f,
        OuterStep: 3.5f,
        OuterMinSpacing: 2.3f,
        OuterHeightScale: 0.88f,
        OuterMinHeight: 0.95f,
        OuterMaxHeight: 3.8f,
        BossPlazaScale: 0.95f,
        AncientPlazaScale: 0.80f);

    internal static JigsawGraveyardPaperMap.PaperPropsTable CreatePropsTable()
    {
        var table = new JigsawGraveyardPaperMap.PaperPropsTable
        {
            Unit = 54f,
            SmallSigns = ["sign_a", "sign_b"],
            EliteSign = "sign_elite"
        };

        var look = table.BaseLook;
        look.GroundPx = 560f;
        look.GroundDesat = 0f;
        look.GroundTint = new Vector3(0.66f, 0.66f, 0.72f);
        look.PathWidth = 44f;
        look.PathDesat = 0.12f;
        look.PathTint = new Vector3(0.76f, 0.74f, 0.78f);
        look.StandeeTint = new Color(0.76f, 0.74f, 0.80f, 1f);
        look.PoolColor = new Color(1f, 0.70f, 0.34f, 0.42f);
        look.PlazaTint = new Color(0.76f, 0.75f, 0.80f, 1f);
        look.PlazaRadius = 24f;
        look.BossPlazaRadius = 48f;
        look.AncientPlazaRadius = 56f;
        look.HazeColor = new Vector3(0.07f, 0.08f, 0.12f);
        look.HazeAmount = 0.25f;
        look.Lit = 1f;
        look.Glow = 1f;
        look.SideAmount = 0f;
        look.Vignette = 0.62f;

        table.Lights[LightGlow] = new JigsawGraveyardPaperMap.LightKind(
            LightGlow,
            Flicker: 0f,
            Rate: 1f,
            Bloom: 0.45f,
            BloomSize: 2.2f,
            Pool: 1.5f,
            Always: true);

        AddGroup(table, "skyline", [
            Kind("tower_block", 250f, 8),
            Kind("spire", 290f, 5),
            Kind("factory_hall", 150f, 6, glow: true),
            Kind("smokestack", 300f, 5),
            Kind("crane", 220f, 3),
            Kind("water_tank", 160f, 3),
            Kind("clock_tower", 270f, 3, noFlip: true),
            Kind("townhouses", 190f, 7),
            Kind("scaffold", 240f, 3)
        ]);

        AddGroup(table, "lowSkyline", [
            Kind("factory_hall", 140f, 6, glow: true),
            Kind("townhouses", 150f, 5),
            Kind("water_tank", 130f, 2),
            Kind("crates", 56f, 4),
            Kind("barrels", 48f, 3)
        ]);

        AddGroup(table, "yard", [
            Kind("cannon", 54f, 6),
            Kind("cannonballs", 38f, 6),
            Kind("crates", 52f, 8),
            Kind("spear_rack", 70f, 4),
            Kind("barrels", 46f, 7),
            Kind("mine_cart", 40f, 4),
            Kind("gas_lamp", 94f, 4, glow: true, noFlip: true),
            Kind("railing", 40f, 5),
            Kind("pipes", 62f, 5)
        ]);

        AddGroup(table, "regionFurnace", [
            Kind("furnace", 112f, 4, glow: true),
            Kind("furnace_b", 112f, 3, glow: true),
            Kind("workshop", 118f, 4, glow: true, noFlip: true),
            Kind("workshop_b", 118f, 3, glow: true, noFlip: true),
            Kind("coal", 56f, 5),
            Kind("coal_b", 56f, 4),
            Kind("cannon", 54f, 3),
            Kind("cannonballs", 38f, 3)
        ]);

        AddGroup(table, "regionTraction", [
            Kind("tent", 100f, 5, glow: true),
            Kind("tent_b", 100f, 4, glow: true),
            Kind("bed", 58f, 5),
            Kind("cabinet", 82f, 4),
            Kind("cabinet_b", 82f, 3),
            Kind("crates", 52f, 2)
        ]);

        AddGroup(table, "regionArchive", [
            Kind("shelf", 104f, 5, glow: true),
            Kind("shelf_b", 104f, 4, glow: true),
            Kind("well", 84f, 4),
            Kind("well_b", 84f, 3),
            Kind("papers", 56f, 5),
            Kind("papers_b", 56f, 4)
        ]);

        table.Signs["sign_a"] = new JigsawGraveyardPaperMap.SignFace("sign_a", 0f, 154f, 88f, 75f);
        table.Signs["sign_b"] = new JigsawGraveyardPaperMap.SignFace("sign_b", 0f, 164.5f, 109f, 102f);
        table.Signs["sign_elite"] = new JigsawGraveyardPaperMap.SignFace("sign_elite", 0f, 138.5f, 139f, 62f);

        return table;
    }

    private static JigsawGraveyardPaperMap.PropKind Kind(string name, float height, int weight, bool glow = false, bool noFlip = false) =>
        new(name, height, weight, glow ? LightGlow : null, noFlip, 0f, false);

    private static void AddGroup(JigsawGraveyardPaperMap.PaperPropsTable table, string groupName, JigsawGraveyardPaperMap.PropKind[] kinds)
    {
        table.Groups[groupName] = kinds;
        foreach (var kind in kinds)
            table.Kinds.TryAdd(kind.Name, kind);
    }

    // The original Shame paper map uses the plaza/disc texture plus a grounded
    // shadow and a dark ink rim. Boss and Ancient discs have distinct warm tints.
    internal static Color SpecialNodeTint(JigsawRoom room) => room switch
    {
        JigsawRoom.Boss or JigsawRoom.SecondBoss => new Color(0.70f, 0.64f, 0.60f, 1f),
        JigsawRoom.Ancient => new Color(0.90f, 0.86f, 0.80f, 1f),
        _ => new Color(0.90f, 0.86f, 0.80f, 1f)
    };

    internal static void DrawSpecialNodePaper(
        CanvasItem target, Vector2 center, float radius, JigsawRoom room,
        Texture2D? plaza, Texture2D? shadow, Texture2D? iconOutline = null,
        Color? iconTint = null)
    {
        if (shadow != null)
        {
            target.DrawSetTransform(center + new Vector2(radius * 0.1f, radius * 0.86f), 0f,
                new Vector2(1f, 0.28f));
            target.DrawTextureRect(shadow, new Rect2(-radius, -radius * 0.28f, radius * 2f, radius * 0.56f), false,
                new Color(1f, 1f, 1f, 0.55f));
            target.DrawSetTransform(Vector2.Zero);
        }
        if (plaza != null)
        {
            float rotation = Mathf.PosMod(center.X * 13f + center.Y, Mathf.Tau);
            target.DrawSetTransform(center, rotation);
            target.DrawTextureRect(plaza, new Rect2(-radius, -radius, radius * 2f, radius * 2f), false,
                SpecialNodeTint(room));
            target.DrawSetTransform(Vector2.Zero);
            target.DrawArc(center, radius * 0.96f, 0f, Mathf.Tau, 48,
                new Color(0.19f, 0.16f, 0.20f, 0.92f), MathF.Max(2f, radius * 0.045f), true);
        }
        if (iconOutline != null)
            target.DrawTextureRect(iconOutline, new Rect2(center - Vector2.One * radius, Vector2.One * radius * 2f),
                false, iconTint ?? Colors.White);
    }

    internal static JigsawGraveyardPaperMap? TryCreate(ActModel? act)
    {
        if (!IsShameAct(act))
            return null;
        if (!InstallPerspectiveBypass(act!.GetType()))
            return null;
        if (JigsawNativeSession.Current?.Map != null)
            TryDetachPerspective();
        InstallSettingsReader(act.GetType());
        var table = CreatePropsTable();
        return JigsawGraveyardPaperMap.CreateForTheme(
            table,
            CreateTheme(ReadActiveEnabled),
            LoadMountedTexture);
    }

    internal static JigsawGraveyardPaperMap CreateForTest(
        Func<bool> paperMapSetting,
        Func<bool> tvSuppressed,
        Func<string, Texture2D?>? textureLoader = null,
        JigsawGraveyardPaperMap.PaperPropsTable? table = null) =>
        JigsawGraveyardPaperMap.CreateForTheme(
            table ?? CreatePropsTable(),
            CreateTheme(() => ShouldEnable(paperMapSetting(), tvSuppressed())),
            textureLoader ?? (_ => null));

    private static Texture2D? LoadMountedTexture(string resourcePath)
    {
        try
        {
            return ResourceLoader.Exists(resourcePath)
                ? ResourceLoader.Load<Texture2D>(resourcePath)
                : null;
        }
        catch
        {
            return null;
        }
    }

    private static void TryDetachPerspective()
    {
        try
        {
            detachPerspective?.Invoke(null, null);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Jigsaw Shame perspective detach failed: {error.Message}");
        }
    }

    internal static bool InstallSettingsReader(Type actType)
    {
        if (!IsShameActType(actType))
            return false;
        if (settingsAct == actType && paperMapProp != null)
            return true;
        try
        {
            var settings = actType.Assembly.GetType("TheShame.Core.ShameSettings", throwOnError: true)!;
            var prop = settings.GetProperty("PaperMap", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (prop?.PropertyType != typeof(bool))
                return false;
            paperMapProp = prop;
            settingsAct = actType;
            return true;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Jigsaw Shame settings reader unavailable: {error.Message}");
            return false;
        }
    }

    internal static bool ReadPaperMapSetting()
    {
        if (paperMapProp == null)
            return false;
        try
        {
            return paperMapProp.GetValue(null) is true;
        }
        catch
        {
            return false;
        }
    }

    internal static bool ReadTvSuppressed()
    {
        try
        {
            var run = JigsawNativeSession.Current?.Native ?? RunManager.Instance?.DebugOnlyGetState();
            return JigsawShameTvNative.IsPaperMapSuppressed(run);
        }
        catch
        {
            return false;
        }
    }

    private static bool ReadActiveEnabled() => ShouldEnable(ReadPaperMapSetting(), ReadTvSuppressed());

    internal static bool InstallPerspectiveBypass(Type actType)
    {
        if (!IsShameActType(actType))
            return false;
        if (bypassedAct == actType)
            return true;

        var harmony = new Harmony(ModEntry.ModId + ".ShamePaperBypass");
        bool patched = false;
        try
        {
            const BindingFlags StaticPrivateExact = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.ExactBinding;
            var assembly = actType.Assembly;
            var perspective = assembly.GetType("TheShame.Core.ShameMapPerspective", throwOnError: true)!;
            var attach = perspective.GetMethod("Attach", StaticPrivateExact, [typeof(NMapScreen), typeof(ActMap)])
                ?? throw new MissingMethodException(perspective.FullName, "Attach");
            var detach = perspective.GetMethod("Detach", StaticPrivateExact, Type.EmptyTypes)
                ?? throw new MissingMethodException(perspective.FullName, "Detach");
            var refresh = perspective.GetMethod("Refresh", StaticPrivateExact, Type.EmptyTypes)
                ?? throw new MissingMethodException(perspective.FullName, "Refresh");
            var drawingPointToMap = perspective.GetMethod("DrawingPointToMap", StaticPrivateExact, [typeof(NMapDrawings), typeof(Vector2)])
                ?? throw new MissingMethodException(perspective.FullName, "DrawingPointToMap");
            var eraseFlags = perspective.GetMethod("EraseFlags", StaticPrivateExact, [typeof(NMapDrawings), typeof(Vector2), typeof(bool?)])
                ?? throw new MissingMethodException(perspective.FullName, "EraseFlags");

            var drawBeginPatch = assembly.GetType("TheShame.Core.ShameMapDrawBeginPatch", throwOnError: false);
            var drawBeginPrefix = drawBeginPatch?.GetMethod("Prefix", StaticPrivateExact,
                [typeof(NMapDrawings), typeof(Vector2).MakeByRefType(), typeof(DrawingMode?)]);
            var drawMovePatch = assembly.GetType("TheShame.Core.ShameMapDrawMovePatch", throwOnError: false);
            var drawMovePrefix = drawMovePatch?.GetMethod("Prefix", StaticPrivateExact,
                [typeof(NMapDrawings), typeof(Vector2).MakeByRefType()]);

            patched = true;
            harmony.Patch(attach, prefix: new HarmonyMethod(typeof(JigsawShamePaperMap), nameof(SkipPerspectiveInJigsaw)));
            harmony.Patch(refresh, prefix: new HarmonyMethod(typeof(JigsawShamePaperMap), nameof(SkipRefreshInJigsaw)));
            harmony.Patch(drawingPointToMap, prefix: new HarmonyMethod(typeof(JigsawShamePaperMap), nameof(KeepJigsawDrawingCoords)));
            harmony.Patch(eraseFlags, prefix: new HarmonyMethod(typeof(JigsawShamePaperMap), nameof(SkipEraseFlagsInJigsaw)));
            if (drawBeginPrefix != null)
                harmony.Patch(drawBeginPrefix, prefix: new HarmonyMethod(typeof(JigsawShamePaperMap), nameof(SkipDrawPatchInJigsaw)));
            if (drawMovePrefix != null)
                harmony.Patch(drawMovePrefix, prefix: new HarmonyMethod(typeof(JigsawShamePaperMap), nameof(SkipDrawPatchInJigsaw)));

            detachPerspective = detach;
            bypassedAct = actType;
            return true;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Jigsaw Shame perspective bypass unavailable: {error}");
            if (patched)
            {
                try
                {
                    harmony.UnpatchAll(harmony.Id);
                }
                catch (Exception cleanup)
                {
                    Console.Error.WriteLine($"Jigsaw Shame perspective bypass cleanup failed: {cleanup}");
                }
                detachPerspective = null;
                bypassedAct = null;
            }
            return false;
        }
    }

    private static bool SkipPerspectiveInJigsaw()
    {
        if (JigsawNativeSession.Current?.Map == null)
            return true;
        TryDetachPerspective();
        return false;
    }

    private static bool SkipRefreshInJigsaw() =>
        JigsawNativeSession.Current?.Map == null;

    private static bool KeepJigsawDrawingCoords(NMapDrawings __0, Vector2 __1, ref Vector2 __result)
    {
        if (!JigsawDrawingTools.UsesLayer(__0))
            return true;
        __result = __1;
        return false;
    }

    private static bool SkipEraseFlagsInJigsaw(NMapDrawings __0) =>
        !JigsawDrawingTools.UsesLayer(__0);

    private static bool SkipDrawPatchInJigsaw(NMapDrawings __0) =>
        !JigsawDrawingTools.UsesLayer(__0);
}
