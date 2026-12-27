using System.Reflection;
using System.Text.Json;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;

namespace AllMatters.Jigsaw.Presentation;

/// <summary>
/// Flat paper-diorama presentation for the optional Graveyard act in jigsaw mode.
/// Reads mounted res://Graveyard assets without hard dependencies or asset copies,
/// locks the view to a flat plane matching jigsaw hit/draw/share coordinates,
/// follows GraveyardTimeOfDay.ForMap for lighting, and folds/unfolds outer props
/// on zoom and four-direction drag panning.
/// </summary>
internal sealed class JigsawGraveyardPaperMap
{
    internal const string GraveyardActTypeName = "Graveyard.Core.Acts.Graveyard";
    internal const string PaperDir = "res://Graveyard/images/map/paper/";
    internal const string PropsFile = PaperDir + "props.json";
    internal const string BasesFile = PaperDir + "bases.json";

    private const float RiseSpeed = 4.2f;
    private const float FallSpeed = 5.0f;
    private const float FlatSquashY = 0.14f;
    private const float InnerZoneInsetFraction = 0.14f;
    private const float RevealSectorCosThreshold = 0.2f;
    private const float ReferenceCellPixels = 54f;

    private static Type? bypassedAct;
    private static MethodInfo? detachPerspective;
    private static Type? clockAct;
    private static Func<IRunState, string>? forMapDelegate;

    internal sealed record PropKind(
        string Name,
        float Height,
        int Weight,
        string? Light,
        bool NoFlip,
        float Gap,
        bool NoShadow);

    internal sealed record LightKind(
        string Name,
        float Flicker,
        float Rate,
        float Bloom,
        float BloomSize,
        float Pool,
        bool Always);

    internal sealed record SignFace(string Tex, float FaceX, float FaceY, float FaceW, float FaceH);

    internal sealed class PaperLook
    {
        public float GroundPx { get; set; } = 520f;
        public float GroundDesat { get; set; } = 0.38f;
        public Vector3 GroundTint { get; set; } = new(0.60f, 0.68f, 0.74f);
        public float PathWidth { get; set; } = 46f;
        public float PathDesat { get; set; } = 0.35f;
        public Vector3 PathTint { get; set; } = new(0.74f, 0.78f, 0.84f);
        public Color StandeeTint { get; set; } = new(0.72f, 0.75f, 0.83f, 1f);
        public Color PoolColor { get; set; } = new(1f, 0.784f, 0.471f, 0.32f);
        public Color PlazaTint { get; set; } = new(0.78f, 0.82f, 0.88f, 1f);
        public float PlazaRadius { get; set; } = 32f;
        public float BossPlazaRadius { get; set; } = 80f;
        public float AncientPlazaRadius { get; set; } = 84f;
        public Vector3 HazeColor { get; set; } = new(0.36f, 0.42f, 0.50f);
        public float HazeAmount { get; set; } = 0.62f;
        public float Lit { get; set; } = 1f;
        public float Glow { get; set; } = 1f;
        public Vector3 SideTint { get; set; } = Vector3.One;
        public float SideAmount { get; set; }
        public float SideX { get; set; } = 1f;
        public float Vignette { get; set; } = 0.58f;
        public string Mood { get; set; } = "";

        internal PaperLook CloneWith(Dictionary<string, float[]> overrides, string moodName)
        {
            var copy = (PaperLook)MemberwiseClone();
            copy.Apply(overrides);
            copy.Mood = moodName;
            return copy;
        }

        internal void Apply(Dictionary<string, float[]> look)
        {
            GroundPx = Fl(look, "groundPx", GroundPx);
            GroundDesat = Fl(look, "groundDesat", GroundDesat);
            GroundTint = V3(look, "groundTint", GroundTint);
            PathWidth = Fl(look, "pathWidth", PathWidth);
            PathDesat = Fl(look, "pathDesat", PathDesat);
            PathTint = V3(look, "pathTint", PathTint);
            StandeeTint = Cl(look, "standeeTint", StandeeTint);
            PoolColor = Cl(look, "poolColor", PoolColor);
            PlazaTint = Cl(look, "plazaTint", PlazaTint);
            PlazaRadius = Fl(look, "plazaRadius", PlazaRadius);
            BossPlazaRadius = Fl(look, "bossPlazaRadius", BossPlazaRadius);
            AncientPlazaRadius = Fl(look, "ancientPlazaRadius", AncientPlazaRadius);
            HazeColor = V3(look, "hazeColor", HazeColor);
            HazeAmount = Fl(look, "hazeAmount", HazeAmount);
            Lit = Fl(look, "lit", Lit);
            Glow = Fl(look, "glow", Glow);
            SideTint = V3(look, "sideTint", SideTint);
            SideAmount = Fl(look, "sideAmount", SideAmount);
            SideX = Fl(look, "sideX", SideX);
            Vignette = Fl(look, "vignette", Vignette);
        }

        private static float Fl(Dictionary<string, float[]> d, string key, float fallback) =>
            d.TryGetValue(key, out var v) && v.Length > 0 ? v[0] : fallback;

        private static Vector3 V3(Dictionary<string, float[]> d, string key, Vector3 fallback) =>
            d.TryGetValue(key, out var v) && v.Length >= 3 ? new Vector3(v[0], v[1], v[2]) : fallback;

        private static Color Cl(Dictionary<string, float[]> d, string key, Color fallback) =>
            d.TryGetValue(key, out var v) && v.Length >= 3
                ? new Color(v[0], v[1], v[2], v.Length > 3 ? v[3] : 1f)
                : fallback;
    }

    internal sealed class PaperPropsTable
    {
        internal Dictionary<string, PropKind> Kinds { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, PropKind[]> Groups { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, LightKind> Lights { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, SignFace> Signs { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, float> Layout { get; } = new(StringComparer.Ordinal);
        internal string[] SmallSigns { get; set; } = ["sign_a", "sign_b"];
        internal string EliteSign { get; set; } = "sign_elite";
        internal float Unit { get; set; } = 54f;
        internal PaperLook BaseLook { get; } = new();
        internal List<string> MoodNames { get; } = [];
        private readonly Dictionary<string, Dictionary<string, float[]>> moodOverrides = new(StringComparer.Ordinal);
        private readonly Dictionary<string, PaperLook> moodCache = new(StringComparer.Ordinal);

        internal PaperLook ForMood(string? mood)
        {
            if (string.IsNullOrEmpty(mood) || !moodOverrides.TryGetValue(mood, out var overrides))
                return BaseLook;
            if (moodCache.TryGetValue(mood, out var cached))
                return cached;
            var derived = BaseLook.CloneWith(overrides, mood);
            moodCache[mood] = derived;
            return derived;
        }

        internal PropKind[] Group(string name) =>
            Groups.TryGetValue(name, out var array) ? array : [];

        internal static PaperPropsTable? Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;
            try
            {
                using var document = JsonDocument.Parse(json, new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                });
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return null;

                var table = new PaperPropsTable();
                if (root.TryGetProperty("layout", out var layoutElement) && layoutElement.ValueKind == JsonValueKind.Object)
                {
                    float parsedUnit = ReadFloat(layoutElement, "unit", 0f);
                    if (parsedUnit > 0f)
                        table.Unit = parsedUnit;
                    foreach (var prop in layoutElement.EnumerateObject())
                    {
                        if (prop.Value.ValueKind == JsonValueKind.Number)
                            table.Layout[prop.Name] = prop.Value.GetSingle();
                    }
                }

                if (root.TryGetProperty("kinds", out var kindsElement) && kindsElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in kindsElement.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.Object)
                            continue;
                        float units = ReadFloat(prop.Value, "units", 0f);
                        float height = units > 0f ? units * table.Unit : ReadFloat(prop.Value, "height", 40f);
                        string? light = prop.Value.TryGetProperty("light", out var lightEl) && lightEl.ValueKind == JsonValueKind.String
                            ? lightEl.GetString()
                            : null;
                        table.Kinds[prop.Name] = new PropKind(
                            prop.Name,
                            height,
                            Math.Max(0, (int)ReadFloat(prop.Value, "weight", 1f)),
                            light,
                            ReadBool(prop.Value, "noFlip"),
                            ReadFloat(prop.Value, "gap", 0f),
                            ReadBool(prop.Value, "noShadow"));
                    }
                }

                if (root.TryGetProperty("lights", out var lightsElement) && lightsElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in lightsElement.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.Object)
                            continue;
                        table.Lights[prop.Name] = new LightKind(
                            prop.Name,
                            ReadFloat(prop.Value, "flicker", 0.1f),
                            ReadFloat(prop.Value, "rate", 1f),
                            ReadFloat(prop.Value, "bloom", 0f),
                            ReadFloat(prop.Value, "bloomSize", 2.5f),
                            ReadFloat(prop.Value, "pool", 0f),
                            ReadBool(prop.Value, "always"));
                    }
                }

                if (root.TryGetProperty("groups", out var groupsElement) && groupsElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in groupsElement.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.Array)
                            continue;
                        var resolved = new List<PropKind>();
                        foreach (var item in prop.Value.EnumerateArray())
                        {
                            if (item.ValueKind == JsonValueKind.String && item.GetString() is { } name && table.Kinds.TryGetValue(name, out var kind))
                                resolved.Add(kind);
                        }
                        table.Groups[prop.Name] = resolved.ToArray();
                    }
                }

                if (root.TryGetProperty("signs", out var signsElement) && signsElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in signsElement.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.Object)
                            continue;
                        table.Signs[prop.Name] = new SignFace(
                            prop.Name,
                            ReadFloat(prop.Value, "faceX", 0f),
                            ReadFloat(prop.Value, "faceY", 150f),
                            ReadFloat(prop.Value, "faceW", 88f),
                            ReadFloat(prop.Value, "faceH", 80f));
                    }
                }

                if (root.TryGetProperty("roomSigns", out var roomSignsEl) && roomSignsEl.ValueKind == JsonValueKind.Object)
                {
                    if (roomSignsEl.TryGetProperty("small", out var smallEl) && smallEl.ValueKind == JsonValueKind.Array)
                    {
                        var small = smallEl.EnumerateArray()
                            .Where(e => e.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(e.GetString()))
                            .Select(e => e.GetString()!)
                            .ToArray();
                        if (small.Length > 0)
                            table.SmallSigns = small;
                    }
                    if (roomSignsEl.TryGetProperty("elite", out var eliteEl) && eliteEl.ValueKind == JsonValueKind.String && eliteEl.GetString() is { Length: > 0 } elite)
                        table.EliteSign = elite;
                }

                if (root.TryGetProperty("look", out var lookEl) && lookEl.ValueKind == JsonValueKind.Object)
                    table.BaseLook.Apply(ReadNumbers(lookEl));

                if (root.TryGetProperty("moods", out var moodsEl) && moodsEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in moodsEl.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.Object)
                            continue;
                        table.MoodNames.Add(prop.Name);
                        table.moodOverrides[prop.Name] = ReadNumbers(prop.Value);
                    }
                }

                return table;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static Dictionary<string, float[]> ReadNumbers(JsonElement element)
        {
            var result = new Dictionary<string, float[]>(StringComparer.Ordinal);
            foreach (var prop in element.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.Number)
                    result[prop.Name] = [prop.Value.GetSingle()];
                else if (prop.Value.ValueKind == JsonValueKind.Array && prop.Value.EnumerateArray().All(e => e.ValueKind == JsonValueKind.Number))
                    result[prop.Name] = prop.Value.EnumerateArray().Select(e => e.GetSingle()).ToArray();
            }
            return result;
        }

        private static float ReadFloat(JsonElement e, string key, float fallback) =>
            e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetSingle() : fallback;

        private static bool ReadBool(JsonElement e, string key) =>
            e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.True;
    }

    internal sealed class StandeeInstance
    {
        public required PropKind Kind { get; init; }
        public required Vector2 GridPos { get; init; }
        public required float HeightUnits { get; init; }
        public required bool FlipH { get; init; }
        public required bool IsOuter { get; init; }
        public required float Wobble { get; init; }
        public float Up { get; set; } = 1f;
        public float TargetUp { get; set; } = 1f;
    }

    internal sealed class SignInstance
    {
        public required int NodeId { get; init; }
        public required JigsawRoom Room { get; init; }
        public required string SignName { get; init; }
        public required SignFace Face { get; init; }
        public required Vector2 GridOffset { get; init; }
        public required float Side { get; init; }
        public float Up { get; set; } = 1f;
        public float TargetUp { get; set; } = 1f;
    }

    internal sealed record PaperTheme(
        string AssetDir,
        string GroundTexture,
        string PathTexture,
        string PlazaTexture,
        string? PlazaFallbackTexture,
        string? AncientPlazaTexture,
        string[] OuterGroups,
        string? BottomOuterGroup,
        string[] InnerGroups,
        string[] WeedGroups,
        Func<JigsawShameMachine, string>? RegionGroupFor,
        Func<bool>? EnabledProvider,
        bool KeepSurfaceWhenDisabled = false,
        bool DrawEmptySigns = true,
        int InnerDensityPercent = 42,
        float InnerNodeClearance = 1.15f,
        float InnerEdgeClearance = 0.72f,
        float InnerHeadroomCheck = 0f,
        float InnerMinSpacing = 0f,
        float InnerHeightScale = 0.58f,
        float InnerMaxHeight = 1.9f,
        float InnerLargePropThreshold = 1.15f,
        float InnerLargePropCompression = 0.55f,
        float OuterStep = 2.45f,
        float OuterMinSpacing = 0f,
        float OuterHeightScale = 0.58f,
        float OuterMinHeight = 0.35f,
        float OuterMaxHeight = 2.5f,
        float BossPlazaScale = 1.15f,
        float AncientPlazaScale = 0.85f);

    private static readonly PaperTheme GraveyardTheme = new(
        PaperDir,
        "ground",
        "path",
        "plaza",
        null,
        null,
        ["landmark", "landmarkNear", "landmarkFill"],
        null,
        ["grave", "plotEnd", "lawnGrave", "pathLight", "scatter"],
        ["weed"],
        null,
        null,
        InnerLargePropThreshold: 1.35f);

    private readonly PaperPropsTable? table;
    private readonly PaperTheme theme;
    private readonly Func<string, Texture2D?> textureLoader;
    private readonly Func<string?> moodProvider;
    private readonly Dictionary<string, Texture2D?> textureCache = new(StringComparer.Ordinal);
    private readonly List<StandeeInstance> standees = [];
    private readonly List<SignInstance> signs = [];
    private PaperLook currentLook;
    private string currentMood = "";
    private bool lastEnabled = true;
    private int layoutSignature;
    private bool hasLayout;
    private bool allNodesFit = true;

    internal bool HasPropsTable => table != null;
    internal bool IsEnabled => theme.EnabledProvider?.Invoke() ?? true;
    internal bool DrawsSurface => IsEnabled || theme.KeepSurfaceWhenDisabled;
    internal bool AllNodesFit => allNodesFit;
    internal bool LastBackgroundDrawn { get; private set; }
    internal bool LastPathDrawn { get; private set; }
    internal bool LastDecorationsDrawn { get; private set; }
    internal string CurrentMood => currentMood;
    internal PaperLook CurrentLook => currentLook;
    internal IReadOnlyList<StandeeInstance> Standees => standees;
    internal IReadOnlyList<SignInstance> Signs => signs;

    internal bool RefreshEnabled()
    {
        bool enabled = IsEnabled;
        if (enabled == lastEnabled)
            return false;
        lastEnabled = enabled;
        if (!enabled)
            MarkDisabledDraw();
        return true;
    }

    internal void MarkDisabledDraw()
    {
        if (!DrawsSurface)
        {
            LastBackgroundDrawn = false;
            LastPathDrawn = false;
        }
        LastDecorationsDrawn = false;
    }

    internal static bool IsGraveyardAct(ActModel? act) =>
        act != null && IsGraveyardActType(act.GetType());

    internal static bool IsGraveyardActType(Type? actType) =>
        JigsawCompatibility.MapModsEnabled && actType != null &&
        typeof(ActModel).IsAssignableFrom(actType) &&
        actType.FullName == GraveyardActTypeName;

    internal static string? GraveyardEmblemBase(string? bossNodePath)
    {
        if (string.IsNullOrEmpty(bossNodePath) || !bossNodePath.StartsWith("res://Graveyard/", StringComparison.Ordinal))
            return null;
        string trimmed = bossNodePath.EndsWith("_icon", StringComparison.Ordinal)
            ? bossNodePath[..^5]
            : bossNodePath;
        return trimmed + "_emblem";
    }

    internal static JigsawGraveyardPaperMap? TryCreate(ActModel? act)
    {
        if (!IsGraveyardAct(act))
            return null;
        if (!InstallPerspectiveBypass(act!.GetType()))
            return null;
        if (JigsawNativeSession.Current?.Map != null)
            TryDetachPerspective();
        InstallClockReader(act.GetType());
        var table = LoadPropsTable();
        return new JigsawGraveyardPaperMap(table, GraveyardTheme, LoadMountedTexture, ReadActiveForMap);
    }

    private static void TryDetachPerspective()
    {
        try
        {
            detachPerspective?.Invoke(null, null);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Jigsaw Graveyard perspective detach failed: {error.Message}");
        }
    }

    internal static JigsawGraveyardPaperMap CreateForTest(
        PaperPropsTable? table,
        Func<string, Texture2D?>? textureLoader = null,
        Func<string?>? moodProvider = null) =>
        new(table, GraveyardTheme, textureLoader ?? (_ => null), moodProvider ?? (() => null));

    internal static JigsawGraveyardPaperMap CreateForTheme(
        PaperPropsTable? table,
        PaperTheme theme,
        Func<string, Texture2D?>? textureLoader = null,
        Func<string?>? moodProvider = null) =>
        new(table, theme, textureLoader ?? LoadMountedTexture, moodProvider ?? (() => null));

    private JigsawGraveyardPaperMap(
        PaperPropsTable? table,
        PaperTheme theme,
        Func<string, Texture2D?> textureLoader,
        Func<string?> moodProvider)
    {
        this.table = table;
        this.theme = theme;
        this.textureLoader = textureLoader;
        this.moodProvider = moodProvider;
        currentLook = table?.BaseLook ?? new PaperLook();
        lastEnabled = IsEnabled;
        RefreshMood();
    }

    private static PaperPropsTable? LoadPropsTable()
    {
        try
        {
            if (!Godot.FileAccess.FileExists(PropsFile))
                return null;
            return PaperPropsTable.Parse(Godot.FileAccess.GetFileAsString(PropsFile));
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Jigsaw Graveyard paper props unavailable: {error.Message}");
            return null;
        }
    }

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

    internal Texture2D? Tex(string name)
    {
        if (string.IsNullOrEmpty(name))
            return null;
        string path = theme.AssetDir + name + ".png";
        if (textureCache.TryGetValue(path, out var cached))
            return cached;
        var loaded = textureLoader(path);
        textureCache[path] = loaded;
        return loaded;
    }

    internal static Texture2D? TryLoadBossTexture(string resourcePath) => LoadMountedTexture(resourcePath);

    internal static bool InstallPerspectiveBypass(Type actType)
    {
        if (!IsGraveyardActType(actType))
            return false;
        if (bypassedAct == actType)
            return true;

        var harmony = new Harmony(ModEntry.ModId + ".GraveyardPaperBypass");
        try
        {
            var perspective = actType.Assembly.GetType("Graveyard.Core.Map.GraveyardMapPerspective", throwOnError: true)!;
            var afterSetMap = perspective.GetMethod(
                "AfterSetMap",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.ExactBinding,
                [typeof(NMapScreen), typeof(ActMap)])
                ?? throw new MissingMethodException(perspective.FullName, "AfterSetMap");
            var detach = perspective.GetMethod(
                "Detach",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.ExactBinding,
                Type.EmptyTypes)
                ?? throw new MissingMethodException(perspective.FullName, "Detach");
            var drawingPointToMap = perspective.GetMethod(
                "DrawingPointToMap",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.ExactBinding,
                [typeof(NMapDrawings), typeof(Vector2)])
                ?? throw new MissingMethodException(perspective.FullName, "DrawingPointToMap");

            detachPerspective = detach;
            harmony.Patch(afterSetMap, prefix: new HarmonyMethod(typeof(JigsawGraveyardPaperMap), nameof(SkipPerspectiveInJigsaw)));
            harmony.Patch(drawingPointToMap, prefix: new HarmonyMethod(typeof(JigsawGraveyardPaperMap), nameof(KeepJigsawDrawingCoords)));
            bypassedAct = actType;
            return true;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Jigsaw Graveyard perspective bypass unavailable: {error}");
            try
            {
                harmony.UnpatchAll(harmony.Id);
            }
            catch (Exception cleanup)
            {
                Console.Error.WriteLine($"Jigsaw Graveyard perspective bypass cleanup failed: {cleanup}");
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

    private static bool KeepJigsawDrawingCoords(NMapDrawings __0, Vector2 __1, ref Vector2 __result)
    {
        if (!JigsawDrawingTools.UsesLayer(__0))
            return true;
        __result = __1;
        return false;
    }

    internal static bool InstallClockReader(Type actType)
    {
        if (!IsGraveyardActType(actType))
            return false;
        if (clockAct == actType && forMapDelegate != null)
            return true;
        try
        {
            var clock = actType.Assembly.GetType("Graveyard.Core.GraveyardTimeOfDay", throwOnError: true)!;
            var method = clock.GetMethod(
                "ForMap",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.ExactBinding,
                [typeof(IRunState)]);
            if (method?.ReturnType != typeof(string) || method.ContainsGenericParameters)
                return false;
            forMapDelegate = method.CreateDelegate<Func<IRunState, string>>();
            clockAct = actType;
            return true;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Jigsaw Graveyard clock reader unavailable: {error.Message}");
            return false;
        }
    }

    private static string? ReadActiveForMap()
    {
        if (forMapDelegate == null)
            return null;
        try
        {
            var state = RunManager.Instance.DebugOnlyGetState();
            return state != null ? forMapDelegate(state) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Polls ForMap mood and returns true when the lighting palette changed.</summary>
    internal bool RefreshMood()
    {
        string next = moodProvider() ?? "";
        if (next == currentMood)
            return false;
        currentMood = next;
        currentLook = table != null ? table.ForMood(next) : new PaperLook();
        return true;
    }

    internal void InvalidateLayout()
    {
        hasLayout = false;
        layoutSignature = 0;
        standees.Clear();
        signs.Clear();
    }

    internal void EnsureLayout(JigsawRun map, bool includeStandees)
    {
        int signature = ComputeLayoutSignature(map, includeStandees);
        if (hasLayout && signature == layoutSignature)
            return;
        layoutSignature = signature;
        hasLayout = true;
        BuildLayout(map.Nodes, map.Edges, includeStandees, theme.RegionGroupFor != null ? map.ShameRegions : null);
    }

    internal void BuildLayout(
        IReadOnlyList<JigsawNode> nodes,
        IReadOnlyList<JigsawEdge> edges,
        bool includeStandees,
        IReadOnlyDictionary<int, JigsawShameMachine>? regionOwners = null)
    {
        standees.Clear();
        signs.Clear();
        if (table == null || nodes.Count == 0)
            return;

        var byId = new Dictionary<int, JigsawNode>(nodes.Count);
        foreach (var node in nodes)
            byId[node.Id] = node;

        BuildSigns(nodes, edges, byId);
        if (includeStandees)
            BuildStandees(nodes, edges, byId, regionOwners);
    }

    private void BuildSigns(IReadOnlyList<JigsawNode> nodes, IReadOnlyList<JigsawEdge> edges, Dictionary<int, JigsawNode> byId)
    {
        if (table == null)
            return;
        foreach (var node in nodes)
        {
            if (node.Room is JigsawRoom.Ancient or JigsawRoom.Boss or JigsawRoom.SecondBoss)
                continue;
            bool isElite = node.Room == JigsawRoom.Elite;
            string signName = isElite
                ? table.EliteSign
                : table.SmallSigns[Hash(node.Id * 37 + node.Center.X * 13 + node.Center.Y * 101) % table.SmallSigns.Length];
            if (!table.Signs.TryGetValue(signName, out var face))
                continue;
            if (Tex(signName) == null)
                continue;

            float leftWeight = 0f;
            float rightWeight = 0f;
            foreach (var edge in edges)
            {
                int otherId = edge.First == node.Id ? edge.Second : edge.Second == node.Id ? edge.First : -1;
                if (otherId < 0 || !byId.TryGetValue(otherId, out var other))
                    continue;
                var dir = new Vector2(other.Center.X - node.Center.X, other.Center.Y - node.Center.Y);
                if (dir.LengthSquared() < 0.001f)
                    continue;
                dir = dir.Normalized();
                float weight = MathF.Abs(dir.X) * (dir.Y > 0f ? 1.4f : 1f);
                if (dir.X < 0f)
                    leftWeight += weight;
                else
                    rightWeight += weight;
            }
            float side = leftWeight <= rightWeight ? -1f : 1f;
            float offsetX = side * (isElite ? 0.85f : 0.72f);
            signs.Add(new SignInstance
            {
                NodeId = node.Id,
                Room = node.Room,
                SignName = signName,
                Face = face,
                GridOffset = new Vector2(offsetX, -0.18f),
                Side = side,
                Up = 1f,
                TargetUp = 1f
            });
        }
    }

    private void BuildStandees(
        IReadOnlyList<JigsawNode> nodes,
        IReadOnlyList<JigsawEdge> edges,
        Dictionary<int, JigsawNode> byId,
        IReadOnlyDictionary<int, JigsawShameMachine>? regionOwners)
    {
        if (table == null)
            return;

        float minX = nodes.Min(n => n.Center.X - n.Radius);
        float maxX = nodes.Max(n => n.Center.X + n.Radius);
        float minY = nodes.Min(n => n.Center.Y - n.Radius);
        float maxY = nodes.Max(n => n.Center.Y + n.Radius);

        var segments = new List<(Vector2 A, Vector2 B)>(edges.Count);
        foreach (var edge in edges)
        {
            if (byId.TryGetValue(edge.First, out var a) && byId.TryGetValue(edge.Second, out var b))
                segments.Add((new Vector2(a.Center.X, a.Center.Y), new Vector2(b.Center.X, b.Center.Y)));
        }

        PropKind[] outerPool = CombineAvailable(table, theme.OuterGroups);
        PropKind[] bottomOuterPool = !string.IsNullOrEmpty(theme.BottomOuterGroup)
            ? CombineAvailable(table, theme.BottomOuterGroup)
            : [];
        PropKind[] innerPool = CombineAvailable(table, theme.InnerGroups);
        PropKind[] weedPool = CombineAvailable(table, theme.WeedGroups);

        Dictionary<JigsawShameMachine, PropKind[]>? regionPools = null;
        List<(Vector2 Pos, JigsawShameMachine Kind)>? regionNodes = null;
        if (theme.RegionGroupFor != null && regionOwners is { Count: > 0 })
        {
            regionPools = [];
            foreach (var kind in JigsawShameMachines.Kinds)
            {
                var pool = CombineAvailable(table, theme.RegionGroupFor(kind));
                if (pool.Length > 0)
                    regionPools[kind] = pool;
            }
            if (regionPools.Count > 0)
            {
                regionNodes = [];
                foreach (var node in nodes)
                {
                    if (regionOwners.TryGetValue(node.Id, out var kind) && regionPools.ContainsKey(kind))
                        regionNodes.Add((new Vector2(node.Center.X, node.Center.Y), kind));
                }
            }
        }

        if (outerPool.Length == 0 && bottomOuterPool.Length == 0 && innerPool.Length == 0 && weedPool.Length == 0 && (regionNodes == null || regionNodes.Count == 0))
            return;

        bool IsClear(Vector2 pos, float nodeClear, float edgeClear)
        {
            foreach (var node in nodes)
            {
                var nc = new Vector2(node.Center.X, node.Center.Y);
                if (pos.DistanceTo(nc) < node.Radius + nodeClear)
                    return false;
            }
            foreach (var (a, b) in segments)
            {
                if (DistanceToSegment(pos, a, b) < edgeClear)
                    return false;
            }
            return true;
        }

        float unitDiv = Math.Max(1f, table.Unit);

        bool HasNeighborWithin(Vector2 pos, float minSpacing, bool outer)
        {
            if (minSpacing <= 0f)
                return false;
            float minSq = minSpacing * minSpacing;
            foreach (var existing in standees)
                if (existing.IsOuter == outer && existing.GridPos.DistanceSquaredTo(pos) < minSq)
                    return true;
            return false;
        }

        // 1. Several broad perimeter rings. Keeping the layers deterministic
        // fills the camera overscan without leaving a hard rectangle of ground.
        if (outerPool.Length > 0 || bottomOuterPool.Length > 0)
        {
            // Inner-to-outer ranges intentionally reach well beyond the old
            // single 2.6 by 2.4 ring, while spacing each layer to avoid clumps.
            var layers = theme.OuterStep > 3.2f
                ? new (float PadX, float PadY, int Salt)[]
                {
                    (3.4f, 3.0f, 101),
                    (7.2f, 6.0f, 503),
                    (11.4f, 9.2f, 907)
                }
                : new (float PadX, float PadY, int Salt)[]
                {
                    (2.6f, 2.4f, 101),
                    (5.4f, 4.4f, 503),
                    (8.4f, 6.4f, 907),
                    (11.5f, 8.5f, 1301)
                };
            var foregroundPool = bottomOuterPool.Length > 0 ? bottomOuterPool : outerPool;
            var backgroundPool = outerPool.Length > 0 ? outerPool : bottomOuterPool;
            float step = theme.OuterStep;
            foreach (var (padX, padY, salt) in layers)
            {
                for (float x = minX - padX; x <= maxX + padX; x += step)
                {
                    TryAddRing(x, maxY + padY, backgroundPool, salt + 0);
                    TryAddRing(x, minY - padY, foregroundPool, salt + 110);
                }
                for (float y = minY - padY + step; y <= maxY + padY - step; y += step)
                {
                    var sidePool = y < minY + 1.5f ? foregroundPool : backgroundPool;
                    TryAddRing(minX - padX, y, sidePool, salt + 220);
                    TryAddRing(maxX + padX, y, sidePool, salt + 330);
                }
            }
        }

        void TryAddRing(float gx, float gy, PropKind[] pool, int salt)
        {
            if (pool.Length == 0)
                return;
            int h = Hash((int)MathF.Round(gx * 17f) * 31 + (int)MathF.Round(gy * 17f) * 97 + salt);
            var jitter = new Vector2(((h % 100) / 100f - 0.5f) * 0.9f, (((h >> 8) % 100) / 100f - 0.5f) * 0.7f);
            var pos = new Vector2(gx, gy) + jitter;
            if (!IsClear(pos, MathF.Max(1.35f, theme.InnerNodeClearance), MathF.Max(0.95f, theme.InnerEdgeClearance)) ||
                HasNeighborWithin(pos, theme.OuterMinSpacing, outer: true))
                return;
            var kind = PickWeighted(pool, h);
            if (kind == null)
                return;
            standees.Add(new StandeeInstance
            {
                Kind = kind,
                GridPos = pos,
                HeightUnits = ComputePropHeight(kind, outer: true, unitDiv),
                FlipH = !kind.NoFlip && (h & 1) == 1,
                IsOuter = true,
                Wobble = ((h >> 12) % 1000) / 1000f
            });
        }

        // 2. Inner lawns/yards between nodes/edges (stays upright inside the zoom zone).
        if (innerPool.Length > 0 || weedPool.Length > 0 || (regionNodes != null && regionNodes.Count > 0))
        {
            int startX = (int)MathF.Floor(minX - 1f);
            int endX = (int)MathF.Ceiling(maxX + 1f);
            int startY = (int)MathF.Floor(minY - 1f);
            int endY = (int)MathF.Ceiling(maxY + 1f);
            for (int y = startY; y <= endY; y++)
            {
                for (int x = startX; x <= endX; x++)
                {
                    int h = Hash(x * 73856093 ^ y * 19349663 ^ 911);
                    if ((h % 100) > theme.InnerDensityPercent)
                        continue;
                    var pos = new Vector2(x + ((h % 100) / 100f - 0.5f) * 0.45f, y + (((h >> 8) % 100) / 100f - 0.5f) * 0.45f);
                    if (!IsClear(pos, theme.InnerNodeClearance, theme.InnerEdgeClearance) ||
                        (theme.InnerHeadroomCheck > 0f && !IsClear(pos + new Vector2(0f, theme.InnerHeadroomCheck), theme.InnerNodeClearance * 0.85f, theme.InnerEdgeClearance * 0.7f)) ||
                        HasNeighborWithin(pos, theme.InnerMinSpacing, outer: false))
                        continue;

                    PropKind[] chosenPool;
                    if (regionNodes is { Count: > 0 } && regionPools != null && (h % 7) < 5)
                    {
                        float bestDistSq = 3.2f * 3.2f;
                        JigsawShameMachine? nearest = null;
                        foreach (var (rpos, rkind) in regionNodes)
                        {
                            float dSq = pos.DistanceSquaredTo(rpos);
                            if (dSq < bestDistSq)
                            {
                                bestDistSq = dSq;
                                nearest = rkind;
                            }
                        }
                        if (nearest is { } rk && regionPools.TryGetValue(rk, out var rp))
                            chosenPool = rp;
                        else
                            chosenPool = innerPool;
                    }
                    else
                    {
                        chosenPool = (weedPool.Length > 0 && ((h >> 16) % 4 == 0)) || innerPool.Length == 0 ? weedPool : innerPool;
                    }

                    var kind = PickWeighted(chosenPool, h >> 4);
                    if (kind == null)
                        continue;
                    standees.Add(new StandeeInstance
                    {
                        Kind = kind,
                        GridPos = pos,
                        HeightUnits = ComputePropHeight(kind, outer: false, unitDiv),
                        FlipH = !kind.NoFlip && (h & 2) == 2,
                        IsOuter = false,
                        Wobble = ((h >> 10) % 1000) / 1000f
                    });
                }
            }
        }

        // Back-to-front painter order: higher GridY (further up on screen) draws first.
        standees.Sort((a, b) =>
        {
            int y = b.GridPos.Y.CompareTo(a.GridPos.Y);
            return y != 0 ? y : a.GridPos.X.CompareTo(b.GridPos.X);
        });
    }

    internal float HeightUnitsForTest(PropKind kind, bool outer, float unitDiv = ReferenceCellPixels)
        => ComputePropHeight(kind, outer, unitDiv);

    private float ComputePropHeight(PropKind kind, bool outer, float unitDiv)
    {
        float height = kind.Height / MathF.Max(1f, unitDiv) * (outer ? theme.OuterHeightScale : theme.InnerHeightScale);
        if (!outer && height > theme.InnerLargePropThreshold)
        {
            float excess = height - theme.InnerLargePropThreshold;
            height = theme.InnerLargePropThreshold + excess * Math.Clamp(theme.InnerLargePropCompression, 0f, 1f);
        }
        return Math.Clamp(height,
            // Keep tiny props continuous at the map boundary. A theme may still
            // request a larger outer floor for scenery, but small props use the
            // same minimum as their inner counterparts.
            outer ? MathF.Max(theme.OuterMinHeight, 0.35f) : 0.35f,
            outer ? theme.OuterMaxHeight : theme.InnerMaxHeight);
    }

    private PropKind[] CombineAvailable(PaperPropsTable source, params string[] groupNames)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<PropKind>();
        foreach (var groupName in groupNames)
        {
            foreach (var kind in source.Group(groupName))
            {
                if (seen.Add(kind.Name) && Tex(kind.Name) != null)
                    list.Add(kind);
            }
        }
        return list.ToArray();
    }

    private static PropKind? PickWeighted(PropKind[] pool, int hash)
    {
        if (pool.Length == 0)
            return null;
        int total = 0;
        foreach (var k in pool)
            total += Math.Max(1, k.Weight);
        int pick = Math.Abs(hash) % total;
        foreach (var k in pool)
        {
            pick -= Math.Max(1, k.Weight);
            if (pick < 0)
                return k;
        }
        return pool[^1];
    }

    /// <summary>
    /// Computes fold/unfold targets from viewport visibility and drag pan direction.
    /// Full map visible or capture mode: all standees upright (1).
    /// Zoomed in: inner view-zone upright (1), outer rim down (0),
    /// with a directional sector popping up toward the mouse drag direction.
    /// </summary>
    internal void UpdateStandeeTargets(
        IReadOnlyList<JigsawNode> nodes,
        Func<Vector2, Vector2> gridToCanvas,
        float cell,
        Vector2 canvasSize,
        bool isDrawingCapture,
        bool isPanning,
        Vector2 panDirection,
        int? hoveredNodeId = null)
    {
        if (nodes.Count == 0 || canvasSize.X <= 0f || canvasSize.Y <= 0f)
        {
            allNodesFit = true;
            return;
        }

        var viewport = new Rect2(Vector2.Zero, canvasSize);
        allNodesFit = true;
        if (!isDrawingCapture)
        {
            foreach (var node in nodes)
            {
                var center = gridToCanvas(new Vector2(node.Center.X, node.Center.Y));
                float half = cell * (node.Radius + 0.55f);
                var nodeRect = new Rect2(center - Vector2.One * half, Vector2.One * (half * 2f));
                if (!viewport.Encloses(nodeRect))
                {
                    allNodesFit = false;
                    break;
                }
            }
        }

        var viewCenter = canvasSize * 0.5f;
        var inset = new Vector2(canvasSize.X * InnerZoneInsetFraction, canvasSize.Y * InnerZoneInsetFraction);
        var innerZone = new Rect2(inset, canvasSize - inset * 2f);
        bool hasPanDir = isPanning && panDirection.LengthSquared() > 0.001f;
        Vector2 normDir = hasPanDir ? panDirection.Normalized() : Vector2.Zero;

        foreach (var st in standees)
        {
            if (isDrawingCapture || allNodesFit)
            {
                st.TargetUp = 1f;
                continue;
            }
            var foot = gridToCanvas(st.GridPos);
            if (innerZone.HasPoint(foot))
            {
                st.TargetUp = 1f;
                continue;
            }
            if (hasPanDir)
            {
                var offset = foot - viewCenter;
                if (offset.LengthSquared() > 0.001f && offset.Normalized().Dot(normDir) >= RevealSectorCosThreshold)
                {
                    st.TargetUp = 1f;
                    continue;
                }
            }
            st.TargetUp = 0f;
        }

        foreach (var sign in signs)
        {
            if (isDrawingCapture || allNodesFit || sign.NodeId == hoveredNodeId)
            {
                sign.TargetUp = 1f;
                continue;
            }
            var node = nodes.FirstOrDefault(n => n.Id == sign.NodeId);
            if (node == null)
            {
                sign.TargetUp = 0f;
                continue;
            }
            var foot = gridToCanvas(new Vector2(node.Center.X, node.Center.Y) + sign.GridOffset);
            if (innerZone.HasPoint(foot))
                sign.TargetUp = 1f;
            else if (hasPanDir && (foot - viewCenter).LengthSquared() > 0.001f && (foot - viewCenter).Normalized().Dot(normDir) >= RevealSectorCosThreshold)
                sign.TargetUp = 1f;
            else
                sign.TargetUp = 0f;
        }
    }

    internal void AdvanceAnimations(float delta, bool snap = false)
    {
        foreach (var st in standees)
            st.Up = StepUp(st.Up, st.TargetUp, delta, snap);
        foreach (var sign in signs)
            sign.Up = StepUp(sign.Up, sign.TargetUp, delta, snap);
    }

    private static float StepUp(float current, float target, float delta, bool snap)
    {
        if (snap || delta <= 0f)
            return target;
        float speed = target > current ? RiseSpeed : FallSpeed;
        return current < target
            ? MathF.Min(target, current + speed * delta)
            : MathF.Max(target, current - speed * delta);
    }

    internal bool DrawPaperBackground(CanvasItem target, Vector2 size, Vector2 mapOrigin, float cell)
    {
        if (!DrawsSurface)
        {
            LastBackgroundDrawn = false;
            return false;
        }
        var ground = Tex(theme.GroundTexture);
        if (ground == null)
        {
            LastBackgroundDrawn = false;
            return false;
        }

        var look = currentLook;
        var tint = DesaturatedColor(look.GroundTint, look.GroundDesat);
        float tileWorld = MathF.Max(96f, cell * (look.GroundPx / ReferenceCellPixels));
        int colStart = (int)MathF.Floor(-mapOrigin.X / tileWorld) - 1;
        int colEnd = (int)MathF.Ceiling((size.X - mapOrigin.X) / tileWorld) + 1;
        int rowStart = (int)MathF.Floor(-mapOrigin.Y / tileWorld) - 1;
        int rowEnd = (int)MathF.Ceiling((size.Y - mapOrigin.Y) / tileWorld) + 1;
        var tileRect = new Rect2(-tileWorld * 0.5f, -tileWorld * 0.5f, tileWorld + 1f, tileWorld + 1f);

        for (int row = rowStart; row <= rowEnd; row++)
        {
            float cy = mapOrigin.Y + (row + 0.5f) * tileWorld;
            float sy = (row & 1) != 0 ? -1f : 1f;
            for (int col = colStart; col <= colEnd; col++)
            {
                float cx = mapOrigin.X + (col + 0.5f) * tileWorld;
                float sx = (col & 1) != 0 ? -1f : 1f;
                target.DrawSetTransform(new Vector2(cx, cy), 0f, new Vector2(sx, sy));
                target.DrawTextureRect(ground, tileRect, false, tint);
            }
        }
        target.DrawSetTransform(Vector2.Zero);

        LastBackgroundDrawn = true;
        return true;
    }

    internal bool DrawPath(CanvasItem target, Vector2 start, Vector2 end, float cell)
    {
        if (!DrawsSurface)
        {
            LastPathDrawn = false;
            return false;
        }
        var road = Tex(theme.PathTexture);
        if (road == null)
        {
            LastPathDrawn = false;
            return false;
        }

        var delta = end - start;
        float length = delta.Length();
        if (length < 1f)
            return true;

        var look = currentLook;
        float width = MathF.Max(8f, cell * (look.PathWidth / 150f));
        float angle = delta.Angle();
        var tint = DesaturatedColor(look.PathTint, look.PathDesat);

        // Soft shadow offset under road strip
        target.DrawSetTransform(start + new Vector2(2f, 3f), angle);
        target.DrawRect(new Rect2(0f, -width * 0.54f, length, width * 1.08f), new Color(0f, 0f, 0f, 0.28f));

        // Tiled textured road strip
        target.DrawSetTransform(start, angle);
        float texAspect = MathF.Max(0.2f, (float)road.GetWidth() / MathF.Max(1f, road.GetHeight()));
        float tileLen = width * texAspect;
        for (float offset = 0f; offset < length; offset += tileLen)
        {
            float segLen = MathF.Min(tileLen, length - offset);
            float srcW = road.GetWidth() * (segLen / tileLen);
            target.DrawTextureRectRegion(
                road,
                new Rect2(offset, -width * 0.5f, segLen, width),
                new Rect2(0f, 0f, srcW, road.GetHeight()),
                tint);
        }
        target.DrawSetTransform(Vector2.Zero);
        LastPathDrawn = true;
        return true;
    }

    internal void DrawPlazas(CanvasItem target, IReadOnlyList<JigsawNode> nodes, Func<Vector2, Vector2> gridToCanvas, float cell)
    {
        if (!DrawsSurface)
            return;
        var primaryPlaza = Tex(theme.PlazaTexture);
        var fallbackPlaza = theme.PlazaFallbackTexture != null ? Tex(theme.PlazaFallbackTexture) : null;
        var ancientPlaza = theme.AncientPlazaTexture != null ? Tex(theme.AncientPlazaTexture) : null;
        if (primaryPlaza == null && fallbackPlaza == null && ancientPlaza == null)
            return;

        var look = currentLook;
        foreach (var node in nodes)
        {
            var plaza = node.Room == JigsawRoom.Ancient
                ? ancientPlaza ?? primaryPlaza ?? fallbackPlaza
                : primaryPlaza ?? fallbackPlaza;
            if (plaza == null)
                continue;
            var center = gridToCanvas(new Vector2(node.Center.X, node.Center.Y));
            float radius = node.Room switch
            {
                JigsawRoom.Boss or JigsawRoom.SecondBoss => cell * (look.BossPlazaRadius / ReferenceCellPixels) * theme.BossPlazaScale,
                JigsawRoom.Ancient => cell * (look.AncientPlazaRadius / ReferenceCellPixels) * theme.AncientPlazaScale,
                _ => cell * (look.PlazaRadius / ReferenceCellPixels) * 0.95f
            };
            float rotation = (Hash(node.Id * 131 + node.Center.X * 17 + node.Center.Y * 31) % 628) / 100f;
            float size = radius * 2f;
            target.DrawSetTransform(center, rotation);
            target.DrawTextureRect(plaza, new Rect2(-radius, -radius, size, size), false, look.PlazaTint);
        }
        target.DrawSetTransform(Vector2.Zero);
    }

    internal void DrawDecorations(CanvasItem target, Func<Vector2, Vector2> gridFloatToCanvas, float cell)
    {
        if (!IsEnabled || standees.Count == 0)
        {
            LastDecorationsDrawn = false;
            return;
        }
        LastDecorationsDrawn = true;

        var look = currentLook;
        foreach (var st in standees)
        {
            var texture = Tex(st.Kind.Name);
            if (texture == null)
                continue;

            var foot = gridFloatToCanvas(st.GridPos);
            float height = cell * st.HeightUnits;
            float aspect = (float)texture.GetWidth() / MathF.Max(1f, texture.GetHeight());
            float width = height * aspect;
            float up = Math.Clamp(st.Up, 0f, 1f);
            float scaleY = Mathf.Lerp(FlatSquashY, 1f, up);
            float lean = (st.Wobble - 0.5f) * 0.08f * up;
            float brightness = Mathf.Lerp(0.72f, 1f, up);

            // Contact shadow under the paper foot.
            if (!st.Kind.NoShadow)
            {
                float shadowAlpha = Math.Clamp(0.32f * MathF.Max(0.25f, up), 0f, 0.35f);
                target.DrawSetTransform(foot + new Vector2(0f, 1f), 0f, new Vector2(1f, 0.32f));
                target.DrawCircle(Vector2.Zero, width * 0.42f, new Color(0f, 0f, 0f, shadowAlpha));
            }

            float drawH = height * scaleY;
            var rect = new Rect2(-width * 0.5f, -drawH, width, drawH);
            var flipScale = new Vector2(st.FlipH ? -1f : 1f, 1f);

            // Dusk/night lantern, candle, and window glow layer behind cutout holes.
            if (up > 0.15f && st.Kind.Light != null && table?.Lights.TryGetValue(st.Kind.Light, out var light) == true)
            {
                float lit = light.Always ? 1f : look.Lit;
                if (lit > 0.01f)
                {
                    if (light.Pool > 0f && look.Glow > 0.01f)
                    {
                        var poolColor = look.PoolColor;
                        poolColor.A *= Math.Clamp(lit * look.Glow * 0.45f * up, 0f, 0.55f);
                        target.DrawSetTransform(foot, 0f, new Vector2(1f, 0.55f));
                        target.DrawCircle(Vector2.Zero, height * light.Pool * 0.4f, poolColor);
                    }
                    if (Tex(st.Kind.Name + "_glow") is { } glowTex)
                    {
                        target.DrawSetTransform(foot, lean, flipScale);
                        target.DrawTextureRect(glowTex, rect, false, new Color(1f, 0.96f, 0.84f, lit * up));
                    }
                }
            }

            target.DrawSetTransform(foot, lean, flipScale);
            var tint = new Color(
                look.StandeeTint.R * brightness,
                look.StandeeTint.G * brightness,
                look.StandeeTint.B * brightness,
                look.StandeeTint.A);
            target.DrawTextureRect(texture, rect, false, tint);
        }
        target.DrawSetTransform(Vector2.Zero);
    }

    internal void DrawSigns(
        CanvasItem target,
        IReadOnlyList<JigsawNode> nodes,
        IReadOnlyCollection<int> visited,
        Func<Vector2, Vector2> gridFloatToCanvas,
        float cell)
    {
        if (!IsEnabled || !theme.DrawEmptySigns || signs.Count == 0)
            return;

        var look = currentLook;
        var byId = nodes.ToDictionary(n => n.Id);
        foreach (var sign in signs)
        {
            if (!byId.TryGetValue(sign.NodeId, out var node))
                continue;
            bool walked = visited.Contains(sign.NodeId);
            var tex = (walked ? Tex(sign.SignName + "_red") : null) ?? Tex(sign.SignName);
            if (tex == null)
                continue;

            var foot = gridFloatToCanvas(new Vector2(node.Center.X, node.Center.Y) + sign.GridOffset);
            float height = cell * (sign.Room == JigsawRoom.Elite ? 0.95f : 0.78f);
            float aspect = (float)tex.GetWidth() / MathF.Max(1f, tex.GetHeight());
            float width = height * aspect;
            float up = Math.Clamp(sign.Up, 0f, 1f);
            float scaleY = Mathf.Lerp(FlatSquashY, 1f, up);
            float drawH = height * scaleY;
            float brightness = Mathf.Lerp(0.75f, 1f, up);

            target.DrawSetTransform(foot + new Vector2(0f, 1f), 0f, new Vector2(1f, 0.30f));
            target.DrawCircle(Vector2.Zero, width * 0.36f, new Color(0f, 0f, 0f, 0.28f * MathF.Max(0.3f, up)));

            target.DrawSetTransform(foot, 0f);
            target.DrawTextureRect(
                tex,
                new Rect2(-width * 0.5f, -drawH, width, drawH),
                false,
                new Color(look.StandeeTint.R * brightness, look.StandeeTint.G * brightness, look.StandeeTint.B * brightness, 1f));
        }
        target.DrawSetTransform(Vector2.Zero);
    }

    private static Color DesaturatedColor(Vector3 tint, float desat)
    {
        float lum = tint.X * 0.299f + tint.Y * 0.587f + tint.Z * 0.114f;
        float r = Mathf.Lerp(tint.X, lum, desat * 0.5f);
        float g = Mathf.Lerp(tint.Y, lum, desat * 0.5f);
        float b = Mathf.Lerp(tint.Z, lum, desat * 0.5f);
        return new Color(Math.Clamp(r, 0f, 1.5f), Math.Clamp(g, 0f, 1.5f), Math.Clamp(b, 0f, 1.5f), 1f);
    }

    private int ComputeLayoutSignature(JigsawRun map, bool includeStandees)
    {
        var hash = new HashCode();
        hash.Add(includeStandees);
        hash.Add(map.Nodes.Count);
        foreach (var node in map.Nodes)
        {
            hash.Add(node.Id);
            hash.Add(node.Room);
            hash.Add(node.Center.X);
            hash.Add(node.Center.Y);
        }
        hash.Add(map.Edges.Count);
        foreach (var edge in map.Edges)
        {
            hash.Add(edge.First);
            hash.Add(edge.Second);
        }
        if (theme.RegionGroupFor != null)
        {
            hash.Add(map.ShameRegions.Count);
            foreach (var pair in map.ShameRegions.OrderBy(p => p.Key))
            {
                hash.Add(pair.Key);
                hash.Add(pair.Value);
            }
        }
        return hash.ToHashCode();
    }

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float lenSq = ab.LengthSquared();
        float t = lenSq < 0.0001f ? 0f : Math.Clamp((p - a).Dot(ab) / lenSq, 0f, 1f);
        return p.DistanceTo(a + ab * t);
    }

    private static int Hash(int x)
    {
        int h = x * -1640531535;
        h = (h ^ (h >>> 15)) * -2048144777;
        return (h ^ (h >>> 13)) & 0x7FFFFFFF;
    }
}
