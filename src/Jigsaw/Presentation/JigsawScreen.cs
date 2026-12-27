using Godot;
using MegaCrit.Sts2.Core.ControllerInput;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
namespace AllMatters.Jigsaw.Presentation;

/// <summary>A local input/read surface. All accepted map decisions belong to JigsawRun.</summary>
public partial class JigsawScreen : Control
{
    public static readonly string[] Opening = ["先古之民们决定赐予你更多的帮助。", "你有权利决定自己的来路...以及自己的去向。", "从左侧可用的碎块中构建你的心愿，交付给我们。", "你必须从先古之民出发，在一定步数内到达本幕的Boss。", "若你在同一幕内停留得太久，建筑师的诅咒将降临于你。", "当然，若你自身举棋不定，也可交由我们决定。"];
    private JigsawRun map = null!;
    private ulong player;
    private Action changed = null!, pause = null!;
    private Func<Task> inspected = null!, continued = null!;
    private Func<int, Task> enter = null!;
    private Func<Task>? automaticRequested;
    private Func<Task>? abandonRequested;
    internal Func<JigsawResult>? CancelRequested { get; set; }
    internal Func<int, JigsawResult>? ReturnRequested { get; set; }
    internal Func<int, JigsawResult>? TakeRequested { get; set; }
    internal Func<JigsawResult>? RotateRequested { get; set; }
    internal Func<GridPoint, JigsawResult>? DropRequested { get; set; }
    internal Func<int?, JigsawResult>? EndpointRequested { get; set; }
    internal Func<EndChoice, JigsawResult>? ChoiceRequested { get; set; }
    internal Func<int, JigsawResult>? VoteRequested { get; set; }
    internal Func<bool>? CanVoteRequested { get; set; }
    internal Func<bool>? EntryHasFailed { get; set; }
    internal IOverlayScreen? CoveredRewardOverlay { get; set; }
    private Func<ulong, Texture2D?>? avatar;
    private Func<ulong, Color>? playerColor;
    private readonly HBoxContainer manualVoters = new(), autoVoters = new();
    private readonly HBoxContainer continueVoters = new() { Name = "ContinueVoters" };
    private readonly Dictionary<int, HBoxContainer> destinationVoters = [];
    private readonly Dictionary<int, Control> pingAnchors = [];
    private JigsawMultiplayerHud? multiplayerHud;
    private JigsawDrawingTools? drawingTools;
    private bool drawingCapture;
    internal Rect2 DrawingBounds => ContentBounds;
    internal float DrawingCell => Cell;
    internal Vector2 DrawingOrigin => MapOrigin;
    internal void AttachDrawingTools(MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen native) =>
        drawingTools ??= JigsawDrawingTools.Attach(this, canvas, paper, native);
    internal void BeginDrawingCapture() => drawingCapture = true;
    internal void EndDrawingCapture() => drawingCapture = false;
    private int helpIndex;
    private readonly Theme adaptiveTheme = new();
    private JigsawNativeArt art = null!;
    private readonly Dictionary<int, Node2D> bossVisuals = [];
    private readonly Dictionary<int, JigsawRoomPulse> roomVisuals = [];
    private IJigsawTutorialProfile profile = null!;
    private readonly Label dialog = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
    private readonly Label steps = new();
    private readonly Label poolTitle = new() { Text = "可用碎块", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Label explorationNotice = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly ColorRect helpShade = new() { Name = "JigsawHelpShade", Color = new Color(0, 0, 0, .65f), ZIndex = 4, MouseFilter = MouseFilterEnum.Stop };
    private readonly VBoxContainer cards = new();
    private readonly PanelContainer poolFrame = new();
    private readonly ScrollContainer pool = new() { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
    private readonly HBoxContainer dialogueRow = new() { SizeFlagsVertical = SizeFlags.ExpandFill };
    private readonly ScrollContainer dialogScroll = new() { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
    private readonly HBoxContainer root = new();
    private readonly VBoxContainer main = new(), footer = new();
    private readonly HBoxContainer decisions = new();
    private readonly HBoxContainer bottom = new(), top = new();
    private Action? returnToRoom;
    private MegaCrit.Sts2.Core.Models.ActModel? nativeAct;
    private JigsawPaper paper = null!;
    public bool CanReturnToRoom => returnToRoom != null;
    public void SetRoomPreview(Action? close) { returnToRoom = close; Refresh(); }
    private readonly Button next = new(), manual = new(), automatic = new(), resume = new(), abandon = new(), help = new();
    private readonly PanelContainer helpPanel = new();
    private readonly VBoxContainer helpContent = new();
    private readonly Label helpText = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly List<(int PieceId, Button Button)> poolButtons = [];
    private readonly List<Button> actionButtons = [];
    private readonly List<(TextureRect Icon, string Action)> inputIcons = [];
    private readonly HBoxContainer hints = new();
    private readonly Label mouseHints = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private JigsawCanvas canvas = null!;
    private JigsawOverlay overlay = null!;
    private int? replay;
    private bool helpOpen, tutorialPaused;
    private JigsawPhase previousPhase;
    private enum FocusRegion { Pool, Map, Actions }
    private FocusRegion zone;
    private int poolIndex, nodeIndex, actionIndex;
    private GridPoint cursor = new(4, 0);
    private Vector2 pan;
    private float zoom = 1;
    private bool dragging;
    private Vector2 panDirection;
    private int? hoveredNodeId;
    private JigsawGraveyardPaperMap? graveyardMap;
    private JigsawGraveyardPaperMap? shamePaperMap;
    internal JigsawGraveyardPaperMap? GraveyardMap => graveyardMap;
    internal JigsawGraveyardPaperMap? ShamePaperMap => shamePaperMap;
    private JigsawGraveyardPaperMap? ActivePaperMap =>
        graveyardMap ?? (shamePaperMap is { IsEnabled: true } activeShame ? activeShame : null);
    private JigsawGraveyardPaperMap? SurfacePaperMap =>
        graveyardMap ?? (shamePaperMap is { DrawsSurface: true } surfaceShame ? surfaceShame : null);
    internal JigsawRun CurrentMap => map;
    internal MegaCrit.Sts2.Core.Models.ActModel? CurrentAct => nativeAct;
    internal bool IsGraveyardAct => JigsawGraveyardPaperMap.IsGraveyardAct(nativeAct);
    internal bool IsShameAct => JigsawShamePaperMap.IsShameAct(nativeAct);
    internal bool IsReading => Reading;
    internal bool IsHelpOpen => helpOpen;
    internal bool IsInMapCanvas(Vector2 viewportPosition)
    {
        var p = canvas.GetGlobalTransformWithCanvas().AffineInverse() * viewportPosition;
        return new Rect2(Vector2.Zero, canvas.Size).HasPoint(p);
    }
    internal int? HitNodeAtScreen(Vector2 viewportPosition)
    {
        var p = canvas.GetGlobalTransformWithCanvas().AffineInverse() * viewportPosition;
        return new Rect2(Vector2.Zero, canvas.Size).HasPoint(p) ? Hit(p)?.Id : null;
    }
    internal void PanBy(Vector2 delta)
    {
        pan += delta;
        if (delta.LengthSquared() >= 4f)
            panDirection = delta.Normalized();
        paper.QueueRedraw();
    }
    private readonly JigsawMapGesture mapGesture = new();
    private bool ExplorationGestureEnabled =>
        map.Phase == JigsawPhase.Exploring && JigsawMapGesture.IsSupportedAct(nativeAct);
    private bool IsVaultAct => JigsawSettlement.ForAct(nativeAct?.GetType()) == JigsawSettlement.Vault;
    private void ApplyCanvasInset()
    {
        if (canvas == null)
            return;
        // Clip TreasureVault maps to the inner parchment bounds so zoomed or
        // panned nodes and roads cannot render over the burnt paper margin.
        bool vault = IsVaultAct;
        bool journey = JigsawJourneyBosses.IsJourneyAct(nativeAct?.GetType());
        canvas.AnchorLeft = vault ? .055f : journey ? .045f : .01f;
        canvas.AnchorTop = vault ? .065f : journey ? .055f : .01f;
        canvas.AnchorRight = vault ? .945f : journey ? .955f : .99f;
        canvas.AnchorBottom = vault ? .935f : journey ? .945f : .99f;
    }
    private void SetGraveyardMap(MegaCrit.Sts2.Core.Models.ActModel? currentAct)
    {
        graveyardMap = JigsawGraveyardPaperMap.TryCreate(currentAct);
        shamePaperMap = JigsawShamePaperMap.TryCreate(currentAct);
        ApplyCanvasInset();
        if (paper != null)
            paper.QueueRedraw();
    }
    internal void CancelMapGesture()
    {
        dragging = false;
        panDirection = Vector2.Zero;
        hoveredNodeId = null;
        mapGesture.Reset();
    }
    private double errorRemaining;
    private EndChoice? pendingSettlement;
    private string recent = "", secondError = "";
    private ColorRect? generationCover;
    public bool IsGenerating => generationCover is { Visible: true };
    public void SetGenerating(bool active)
    {
        if (generationCover == null)
        {
            generationCover = new ColorRect { Color = Colors.Black, ZIndex = 20, MouseFilter = MouseFilterEnum.Stop };
            AddChild(generationCover);
            generationCover.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            var caption = new Label { Text = L("先古之民的意志正在影响高塔"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.WordSmart, MouseFilter = MouseFilterEnum.Ignore };
            generationCover.AddChild(caption);
            caption.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        }
        generationCover.Visible = active;
        Refresh();
    }
    public void ShowAutomaticFailure(string reason)
    {
        ShowNotice("已保留原布局，可再次手动调整拼图。");
        var popup = NErrorPopup.Create(L("自动拼图失败"), L(reason), false);
        if (popup != null)
        { popup.TreeExiting += RestoreFocus; NModalContainer.Instance?.Add(popup); }
    }

    private readonly HashSet<string> tips = [];
    public string DialogText => dialog.Text;
    public bool Reading => (!tutorialPaused && profile.Sentence < Opening.Length) || replay != null || helpOpen;
    public IReadOnlyList<int> NavigableNodeIds => map.Nodes.OrderBy(n => n.Center.Y).ThenBy(n => n.Center.X).ThenBy(n => n.Id).Select(n => n.Id).ToArray();
    public int? FocusedNodeId => NavigableNodeIds.Count == 0 ? null : NavigableNodeIds[Math.Clamp(nodeIndex, 0, NavigableNodeIds.Count - 1)];
    public Control MapControl => canvas;
    public Control PoolControl => pool;
    public Control DialogControl => dialogScroll;
    public Control DecisionControl => decisions;
    internal Control ControllerHints => hints;
    internal Control MouseHints => mouseHints;
    public static JigsawScreen Create(JigsawRun map, ulong player, Action changed, Func<Task> inspected, Func<Task> continued, Func<int, Task> enter, Action pause, IJigsawTutorialProfile? profile = null, Func<Task>? automaticRequested = null, Func<ulong, Texture2D?>? avatar = null, Func<Task>? abandonRequested = null, MegaCrit.Sts2.Core.Models.ActModel? nativeAct = null, Func<ulong, Color>? playerColor = null)
    {
        var view = new JigsawScreen { map = map, player = player, changed = changed, inspected = inspected, continued = continued, enter = enter, pause = pause, profile = profile ?? new JigsawTutorialProfile(), previousPhase = map.Phase, automaticRequested = automaticRequested, avatar = avatar, abandonRequested = abandonRequested };
        view.nativeAct = nativeAct;
        view.playerColor = playerColor;
        view.art = new JigsawNativeArt(nativeAct, map);
        view.Build();
        view.SetGraveyardMap(nativeAct);
        view.Refresh();
        return view;
    }
    private static string L(string text) => TranslationServer.Translate(text);
    public override void _Ready()
    {
        if (MegaCrit.Sts2.Core.Nodes.NRun.Instance?.GlobalUi.MultiplayerPlayerContainer is { } hud)
            BindMultiplayerHud(hud);
    }
    internal void BindMultiplayerHud(CanvasItem hud)
    {
        multiplayerHud?.Dispose();
        multiplayerHud = new JigsawMultiplayerHud(this, hud, () => map.Phase is JigsawPhase.Editing or JigsawPhase.Inspecting or JigsawPhase.Generating or JigsawPhase.Ancient);
    }
    private Button MakeButton(string text, Action pressed)
    {
        var b = new Button { Text = L(text), AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new(0, 42), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        b.Pressed += pressed;
        return b;
    }
    private void Build()
    {
        adaptiveTheme.DefaultFont = ResourceLoader.Load<Font>("res://fonts/zhs/SourceHanSerifSC-Medium.otf");
        adaptiveTheme.SetFont("font", "Button", ResourceLoader.Load<Font>("res://fonts/zhs/SourceHanSerifSC-Bold.otf"));
        ProcessMode = ProcessModeEnum.Always;
        Theme = adaptiveTheme;
        Name = "AllMattersJigsaw";
        MouseFilter = MouseFilterEnum.Stop;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var buttonStyle = JigsawNativeArt.Panel("packed/common_ui/event_button.png", 20);
        foreach (var state in new[] { "normal", "hover", "pressed", "focus", "disabled" })
            adaptiveTheme.SetStylebox(state, "Button", buttonStyle);
        adaptiveTheme.SetStylebox("focus", "Button", JigsawNativeArt.Panel("packed/common_ui/event_button_outline.png", 20));
        var pressedStyle = (StyleBoxTexture)buttonStyle.Duplicate();
        pressedStyle.ModulateColor = new Color(.8f, .8f, .8f);
        adaptiveTheme.SetStylebox("pressed", "Button", pressedStyle);
        var disabledStyle = (StyleBoxTexture)buttonStyle.Duplicate();
        disabledStyle.ModulateColor = new Color(.65f, .65f, .65f);
        adaptiveTheme.SetStylebox("disabled", "Button", disabledStyle);
        adaptiveTheme.SetColor("font_color", "Button", new Color("f4dfad"));
        adaptiveTheme.SetColor("font_hover_color", "Button", Colors.White);
        adaptiveTheme.SetColor("font_disabled_color", "Button", new Color("8f897c"));
        poolFrame.AddThemeStyleboxOverride("panel", JigsawNativeArt.Panel("ui/reward_screen/reward_panel.png", 30));
        dialog.AddThemeColorOverride("font_color", new Color("f4eee2"));
        var background = new ColorRect { Color = new Color("17202d"), MouseFilter = MouseFilterEnum.Ignore };
        AddChild(background);
        background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(root);
        root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        root.AddThemeConstantOverride("separation", 16);
        root.AddChild(poolFrame);
        var poolColumn = new VBoxContainer();
        poolFrame.AddChild(poolColumn);
        var banner = new TextureRect { Texture = JigsawNativeArt.Load("ui/reward_screen/reward_banner.png"), CustomMinimumSize = new(0, 55), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = MouseFilterEnum.Ignore };
        poolColumn.AddChild(banner);
        poolTitle.Text = L("可用碎块");
        banner.AddChild(poolTitle);
        poolTitle.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        poolColumn.AddChild(pool);
        pool.SizeFlagsVertical = SizeFlags.ExpandFill;
        pool.AddChild(cards);
        cards.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        root.AddChild(main);
        main.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        main.SizeFlagsVertical = SizeFlags.ExpandFill;
        main.AddChild(top);
        top.Alignment = BoxContainer.AlignmentMode.End;
        top.AddChild(steps);
        steps.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        help.Text = L("帮助");
        help.Pressed += OpenHelp;
        top.AddChild(help);
        paper = new JigsawPaper { OwnerScreen = this, Art = art, ClipContents = true, SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        paper.AddLightingOverlay();
        main.AddChild(paper);
        AddChild(explorationNotice);
        explorationNotice.MouseFilter = MouseFilterEnum.Ignore;
        explorationNotice.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomWide);
        explorationNotice.OffsetLeft = 20;
        explorationNotice.OffsetRight = -20;
        explorationNotice.OffsetTop = -90;
        explorationNotice.OffsetBottom = -20;
        canvas = new JigsawCanvas { OwnerScreen = this, FocusMode = FocusModeEnum.All, ClipContents = true, MouseFilter = MouseFilterEnum.Stop };
        paper.AddChild(canvas);
        // Keep the clipping surface flush with the paper for non-Vault acts so
        // graveyard scenery is not cut off at an invisible frame.
        ApplyCanvasInset();
        overlay = new JigsawOverlay { OwnerScreen = this, ZIndex = 0, MouseFilter = MouseFilterEnum.Ignore };
        canvas.AddChild(overlay);
        overlay.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        main.AddChild(bottom);
        bottom.AddChild(footer);
        footer.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        footer.AddChild(dialogueRow);
        dialogueRow.AddThemeConstantOverride("separation", -12);
        var tail = new TextureRect { Texture = JigsawNativeArt.Load("ui/dialogue_tail.png"), Modulate = new Color("28454f"), CustomMinimumSize = new(28, 0), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = MouseFilterEnum.Ignore };
        dialogueRow.AddChild(tail);
        var tailShadow = new TextureRect { Texture = tail.Texture, Modulate = new Color(0, 0, 0, .25f), ShowBehindParent = true, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = MouseFilterEnum.Ignore };
        tail.AddChild(tailShadow);
        tailShadow.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        tailShadow.OffsetLeft = tailShadow.OffsetRight = 2;
        tailShadow.OffsetTop = tailShadow.OffsetBottom = 5;
        var bubble = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        dialogueRow.AddChild(bubble);
        NinePatchRect Bubble(Color color) => new() { Texture = JigsawNativeArt.Load("ui/dialogue_nine_patch.png"), RegionRect = new Rect2(0, 0, 116, 85), PatchMarginLeft = 27, PatchMarginRight = 27, PatchMarginTop = 28, PatchMarginBottom = 28, AxisStretchHorizontal = NinePatchRect.AxisStretchMode.Tile, AxisStretchVertical = NinePatchRect.AxisStretchMode.Tile, Modulate = color, MouseFilter = MouseFilterEnum.Ignore };
        var shadow = Bubble(new Color(0, 0, 0, .25f));
        bubble.AddChild(shadow);
        shadow.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        shadow.OffsetLeft = shadow.OffsetRight = 2;
        shadow.OffsetTop = shadow.OffsetBottom = 5;
        var frame = Bubble(new Color("28454f"));
        bubble.AddChild(frame);
        frame.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        bubble.AddChild(dialogScroll);
        dialogScroll.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        dialogScroll.OffsetLeft = 20;
        dialogScroll.OffsetRight = -18;
        dialogScroll.OffsetTop = 10;
        dialogScroll.OffsetBottom = -12;
        dialogScroll.AddChild(dialog);

        next.Text = L("继续");
        next.Pressed += AdvanceDialog;
        footer.AddChild(next);
        bottom.AddChild(decisions);
        var confirmTexture = JigsawNativeArt.Load("atlases/ui_atlas.sprites/confirm_button.tres");
        var sourceAtlas = (AtlasTexture)confirmTexture;
        var confirmHalf = new AtlasTexture { Atlas = sourceAtlas.Atlas, Region = new Rect2(sourceAtlas.Region.Position, new Vector2(150, sourceAtlas.Region.Size.Y)) };
        foreach (var state in new[] { "normal", "hover", "pressed", "disabled" })
            automatic.AddThemeStyleboxOverride(state, new StyleBoxEmpty { ContentMarginLeft = 12, ContentMarginRight = 12, ContentMarginTop = 12, ContentMarginBottom = 12 });
        var confirmArt = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore, ShowBehindParent = true };
        automatic.AddChild(confirmArt);
        confirmArt.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        confirmArt.AddThemeConstantOverride("separation", 0);
        foreach (bool mirrored in new[] { false, true })
            confirmArt.AddChild(new TextureRect { Texture = confirmHalf, FlipH = mirrored, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
        manual.Text = L("由先古之民审视");
        manual.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        manual.Pressed += () => Choose(EndChoice.Manual);
        automatic.Text = L("令先古之民决定");
        automatic.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        automatic.Pressed += () => Choose(EndChoice.Automatic);
        manual.MouseEntered += ExplainEnding;
        automatic.MouseEntered += ExplainEnding;
        manual.FocusEntered += ExplainEnding;
        automatic.FocusEntered += ExplainEnding;
        resume.Text = L("继续前行");
        resume.Pressed += () => RunAsync(map.PendingEntry is { } pending ? enter(pending.NodeId) : continued());
        decisions.AddChild(manualVoters);
        decisions.AddChild(manual);
        decisions.AddChild(autoVoters);
        decisions.AddChild(automatic);
        resume.AddChild(continueVoters);
        continueVoters.MouseFilter = MouseFilterEnum.Ignore;
        continueVoters.Resized += PositionContinueVoters;
        resume.Resized += PositionContinueVoters;
        decisions.AddChild(resume);
        abandon.Text = L("放弃进入");
        abandon.Pressed += () => { if (abandonRequested != null) RunAsync(abandonRequested()); };
        decisions.AddChild(abandon);
        actionButtons.AddRange([manual, automatic, resume, abandon, help]);
        var returnButton = MakeButton("归还碎块", ReturnHeld);
        cards.AddChild(returnButton);
        footer.AddChild(hints);
        footer.AddChild(mouseHints);
        foreach (var pair in new[] { (MegaInput.select, "拿放"), (MegaInput.cancel, "返回"), (MegaInput.viewDiscardPile, "旋转／连拆线"), (MegaInput.viewDrawPile, "归还"), (MegaInput.viewDeckAndTabLeft, "切换区域"), (MegaInput.pauseAndBack, "帮助") })
        {
            var icon = new TextureRect { CustomMinimumSize = new(22, 22), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered };
            hints.AddChild(icon);
            inputIcons.Add((icon, pair.Item1));
            hints.AddChild(new Label { Text = L(pair.Item2) });
        }
        AddChild(helpShade);
        helpShade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        helpShade.Hide();
        AddChild(helpPanel);
        helpPanel.AddThemeStyleboxOverride("panel", JigsawNativeArt.Panel("atlases/ui_atlas.sprites/popup_vertical.tres", 40));
        var popupMaterial = new ShaderMaterial { Shader = ResourceLoader.Load<Shader>("res://shaders/hsv.gdshader") };
        popupMaterial.SetShaderParameter("h", .505f);
        popupMaterial.SetShaderParameter("s", 1f);
        popupMaterial.SetShaderParameter("v", .75f);
        helpPanel.Material = popupMaterial;
        helpPanel.AddChild(helpContent);
        helpPanel.Visible = false;
        helpPanel.ZIndex = 5;
        var helpTitle = new Label { Text = L("帮助"), HorizontalAlignment = HorizontalAlignment.Center };
        helpTitle.AddThemeColorOverride("font_color", new Color("efc851"));
        helpContent.AddChild(helpTitle);
        helpContent.AddChild(MakeButton("操作与规则", () => helpText.Text = L(Rules)));
        var helpScroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        helpContent.AddChild(helpScroll);
        helpScroll.AddChild(helpText);
        helpText.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        helpContent.AddChild(MakeButton("返回", Back));
        Resized += AdaptLayout;
        VisibilityChanged += CancelMapGesture;
        VisibilityChanged += SyncSoulGateTags;
        TreeExiting += ClearSoulGateTags;
    }
    private const string Rules = "鼠标左键拿取、放置碎块；\n\n持有碎块时右键旋转碎块；\n\n持有碎块时左键点击\"归还碎块\"可放回；\n\n空手连续右键两个碎块连线，重复操作拆除连线；\n\n按住中键可拖动地图，滚轮缩放；\n\n目的是存在至少一条规定步数内从先古之民出发到达Boss的路线，当然玩家也可以选择随机生成。";
    public void SetMap(JigsawRun value, MegaCrit.Sts2.Core.Models.ActModel? currentAct = null)
    {
        if (currentAct != null && (!ReferenceEquals(nativeAct, currentAct) || !ReferenceEquals(map, value)))
        {
            nativeAct = currentAct;
            art = new JigsawNativeArt(currentAct, value);
            paper.Art = art;
            SetGraveyardMap(currentAct);
            paper.QueueRedraw();
            foreach (var visual in bossVisuals.Values)
            { visual.GetParent()?.RemoveChild(visual); visual.QueueFree(); }
            bossVisuals.Clear();
            CancelMapGesture();
        }
        if (!ReferenceEquals(map, value))
        { ClearRecent(); tips.Clear(); zoom = 1; pan = Vector2.Zero; graveyardMap?.InvalidateLayout(); shamePaperMap?.InvalidateLayout(); CancelMapGesture(); }
        map = value;
        drawingTools?.GraveyardFlags.SyncMap(map, nativeAct, Time.GetTicksMsec() / 1000f);
        Refresh();
    }
    public void ClearRecent() { pendingSettlement = null; recent = ""; secondError = ""; errorRemaining = 0; }
    public void Refresh()
    {
        multiplayerHud?.Update();
        UpdateDestinationVoters();
        foreach (var id in bossVisuals.Keys.Where(id => !map.Nodes.Any(n => n.Id == id)).ToArray())
        { bossVisuals[id].QueueFree(); bossVisuals.Remove(id); }
        poolFrame.Visible = pool.Visible = map.Phase is JigsawPhase.Editing or JigsawPhase.Inspecting or JigsawPhase.Generating;
        help.Visible = pool.Visible;
        hints.Visible = false;
        mouseHints.Visible = false;
        mouseHints.Text = L(pool.Visible ? "左键 拿放 · 右键 旋转／连拆线 · 中键 平移 · 滚轮 缩放 · Esc 取消／暂停" : "左键 选择目的地 · 中键 平移 · 滚轮 缩放 · Esc 暂停");
        if (previousPhase != map.Phase)
        { CancelMapGesture(); if (map.Phase != JigsawPhase.Editing) ClearRecent(); replay = null; helpOpen = false; helpShade.Hide(); helpPanel.Hide(); previousPhase = map.Phase; zone = FocusRegion.Map; nodeIndex = 0; }
        int? focusedPiece = poolButtons.Count > 0 ? poolButtons[poolIndex].PieceId : null;
        foreach (var (_, b) in poolButtons)
        { cards.RemoveChild(b); b.QueueFree(); }
        poolButtons.Clear();
        foreach (var p in map.Pool.Where(p => !map.Placements.Any(x => x.PieceId == p.Id)))
        {
            int row = poolButtons.Count;
            var holders = map.Holdings.Where(h => h.Value.PieceId == p.Id).Select(h => h.Key).ToArray();
            var b = MakeButton("", () => Take(p.Id));
            b.TooltipText = string.Join("\n", p.Nodes.Where(n => n.ShameMachine.HasValue)
                .Select(n => JigsawShameMachineVisuals.Tooltip(n.ShameMachine!.Value)));
            b.FocusEntered += () =>
            {
                if (Reading)
                    return;
                zone = FocusRegion.Pool;
                poolIndex = row;
            };
            foreach (var state in new[] { "normal", "hover", "pressed", "disabled" })
                b.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
            var cardFrame = new JigsawCardFrame { MouseFilter = MouseFilterEnum.Ignore, ShowBehindParent = true };
            b.AddChild(cardFrame);
            cardFrame.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            b.CustomMinimumSize = new(0, 100 * Math.Max(1, Size.Y / 720));
            var preview = new JigsawPiecePreview { Art = art, Piece = p, Position = new(12, 8), Size = new(100, 80), MouseFilter = MouseFilterEnum.Ignore };
            b.AddChild(preview);
            b.Resized += () => preview.Size = new Vector2(Math.Max(100, b.Size.X - 24), Math.Max(80, b.Size.Y - 16));
            foreach (var holder in holders)
            { var portrait = Portrait(holder); portrait.Position = new(135, 16); b.AddChild(portrait); }
            cards.AddChild(b);
            cards.MoveChild(b, row + 1);
            poolButtons.Add((p.Id, b));
            if (p.Id == focusedPiece)
                poolIndex = row;
            if (holders.Length > 0)
                b.Modulate = new Color(1, 1, 1, .55f);
        }
        poolIndex = Math.Clamp(poolIndex, 0, Math.Max(0, poolButtons.Count - 1));
        nodeIndex = Math.Clamp(nodeIndex, 0, Math.Max(0, NavigableNodeIds.Count - 1));
        steps.Text = L("剩余步数") + "  " + map.RemainingSteps + " / " + map.Budget;
        steps.Visible = false;
        dialogueRow.Visible = map.Phase != JigsawPhase.Exploring;
        bool showRecovery = map.PendingEntry != null && EntryHasFailed?.Invoke() == true;
        bottom.Visible = !CanReturnToRoom && (map.Phase != JigsawPhase.Exploring || showRecovery);
        manual.Visible = automatic.Visible = map.Phase is JigsawPhase.Editing or JigsawPhase.Inspecting or JigsawPhase.Generating;
        manual.Disabled = automatic.Disabled = Reading || map.Phase != JigsawPhase.Editing;
        if (pendingSettlement is { } pendingChoice && map.SettlementWarning(player, pendingChoice) == null)
            pendingSettlement = null;
        manual.Text = L(pendingSettlement == null ? "由先古之民审视" : "返回修改");
        automatic.Text = L(pendingSettlement == null ? "令先古之民决定" : "确认继续");
        UpdateVoters(manualVoters, EndChoice.Manual);
        UpdateVoters(autoVoters, EndChoice.Automatic);
        UpdateVoters(continueVoters, map.Phase == JigsawPhase.Ancient ? map.ContinuedPlayers : []);
        resume.Visible = map.Phase == JigsawPhase.Ancient || showRecovery;
        resume.Disabled = Reading;
        resume.Text = L(map.PendingEntry != null ? "重试进入" : "继续前行");
        abandon.Visible = showRecovery && abandonRequested != null;
        abandon.Disabled = Reading;
        next.Visible = (!tutorialPaused && profile.Sentence < Opening.Length) || replay != null;
        if (next.Visible)
            dialog.Text = L(Opening[replay ?? Math.Clamp(profile.Sentence, 0, 5)]);
        else if (errorRemaining <= 0)
            dialog.Text = CurrentInstruction();
        AdaptLayout();
        canvas.QueueRedraw();
        RestoreFocus();
    }
    private TextureRect Portrait(ulong id) => new() { Texture = avatar?.Invoke(id), CustomMinimumSize = new(32, 32), Size = new(32, 32), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = MouseFilterEnum.Ignore };
    private void PositionContinueVoters() => continueVoters.Position = new(
        (resume.Size.X - continueVoters.Size.X) / 2, -continueVoters.Size.Y - 4 * Math.Max(.75f, Size.Y / 1080f));
    private void UpdateDestinationVoters()
    {
        foreach (var row in destinationVoters.Values)
        { overlay.RemoveChild(row); row.QueueFree(); }
        destinationVoters.Clear();
        if (map.Phase != JigsawPhase.Exploring)
            return;
        foreach (var ballots in map.DestinationVotes.GroupBy(ballot => ballot.Value))
        {
            var row = new HBoxContainer { Name = "DestinationVoters" + ballots.Key, MouseFilter = MouseFilterEnum.Ignore };
            foreach (var ballot in ballots.OrderBy(ballot => ballot.Key))
            {
                var portrait = Portrait(ballot.Key);
                portrait.Name = "Voter" + ballot.Key;
                row.AddChild(portrait);
            }
            destinationVoters.Add(ballots.Key, row);
            overlay.AddChild(row);
        }
    }
    private void UpdateVoters(HBoxContainer row, EndChoice choice)
        => UpdateVoters(row, map.Choices.Where(x => x.Value == choice).Select(x => x.Key));
    private void UpdateVoters(HBoxContainer row, IEnumerable<ulong> players)
    {
        foreach (var child in row.GetChildren())
        { row.RemoveChild(child); child.QueueFree(); }
        foreach (var voter in players)
            row.AddChild(Portrait(voter));
        row.Visible = row.GetChildCount() > 0;
    }
    private string CurrentInstruction()
    {
        if (pendingSettlement != null && map.Settlement != null)
            return L(map.Settlement.Warning);
        if (map.Phase == JigsawPhase.Generating)
            return L("先古之民的意志正在影响高塔");
        if (map.Phase == JigsawPhase.Ancient)
            return L("你的愿望实现了...");
        if (map.Phase == JigsawPhase.Exploring)
        {
            if (map.HuntingActive || map.BossReachedOnTime || map.IsEndgame || map.RemainingSteps > 1)
                return "";
            return new MegaCrit.Sts2.Core.Localization.LocString("static_hover_tips", JigsawStepCounter.DescriptionKey(map)).GetFormattedText();
        }
        return L(map.Holdings.ContainsKey(player) ? "放置碎块，旋转，返回取消，或归还碎块。" : "从左侧拿取碎块，或选择两端连线／拆线。");
    }
    public void AdvanceDialog()
    {
        if (replay is int r)
        { replay = r < 5 ? r + 1 : null; }
        else if (profile.Sentence < 6)
            profile.Sentence++;
        Refresh();
    }
    public void OpenHelp()
    {
        if (!help.Visible)
            return;
        var cancelled = CancelRequested?.Invoke() ?? map.Cancel(player);
        CancelMapGesture();
        changed();
        helpOpen = true;
        helpShade.Show();
        helpPanel.Show();
        helpText.Text = L(Rules);
        Refresh();
        helpPanel.Show();
        helpIndex = 0;
        if (IsInsideTree())
            helpContent.GetChildren().OfType<Button>().First().GrabFocus();
    }
    public void Back()
    {
        if (helpOpen)
        { helpOpen = false; helpShade.Hide(); helpPanel.Hide(); Refresh(); return; }
        if (replay != null)
        { replay = null; Refresh(); return; }
        if (pendingSettlement != null)
        { ClearRecent(); Refresh(); return; }
        if (map.Holdings.ContainsKey(player) || map.SelectedEndpoints.ContainsKey(player))
        { Apply(CancelRequested?.Invoke() ?? map.Cancel(player)); return; }
        if (returnToRoom != null)
        { returnToRoom(); return; }
        tutorialPaused = true;
        CancelMapGesture();
        SetProcessInput(false);
        pause();
    }
    public void ResumeFromPause() { tutorialPaused = false; SetProcessInput(true); Refresh(); }
    private void Apply(JigsawResult result, bool silent = false)
    {
        if (!result.Success && !silent)
            ShowResult(result);
        changed();
        Refresh();
    }
    private void Take(int piece)
    {
        if (Reading)
            return;
        var result = TakeRequested?.Invoke(piece) ?? map.Take(player, piece);
        if (!result.Success || TakeRequested != null)
            return;
        Apply(result, true);
        Tip("holding", "放置碎块，旋转，返回取消，或归还碎块。");
    }
    internal void EditorResult(JigsawEditorOperation operation, JigsawResult result)
    {
        if (operation == JigsawEditorOperation.Take)
        { if (result.Success) Tip("holding", "放置碎块，旋转，返回取消，或归还碎块。"); }
        else if (!result.Success)
            ShowResult(result);
        Refresh();
    }
    private void Tip(string id, string text) { if (errorRemaining <= 0 && tips.Add(id)) ShowNotice(text); }
    private void ExplainEnding()
    {
        if (map.Phase == JigsawPhase.Editing && !Reading && pendingSettlement == null)
            Tip("end", "令先古之民决定将重新安排地图整体布局，请谨慎选择。");
    }
    private void ReturnHeld() { if (!Reading && map.Holdings.TryGetValue(player, out var h)) Apply(ReturnRequested?.Invoke(h.PieceId) ?? map.ReturnToPool(player, h.PieceId)); }
    private void Choose(EndChoice choice)
    {
        if (Reading)
            return;
        if (pendingSettlement is { } pending)
        {
            ClearRecent();
            Refresh();
            if (choice == EndChoice.Manual)
                return;
            choice = pending;
        }
        else if (map.SettlementWarning(player, choice) != null)
        {
            ClearRecent();
            pendingSettlement = choice;
            Refresh();
            return;
        }
        if (choice == EndChoice.Automatic && automaticRequested != null)
        { RunAsync(automaticRequested()); return; }
        if (ChoiceRequested != null)
        { Apply(ChoiceRequested(choice)); return; }
        var result = map.ChooseEnd(player, choice);
        Apply(result);
        if (result.Success && map.Phase == JigsawPhase.Inspecting)
            RunAsync(inspected());
        if (result.Success && map.Phase == JigsawPhase.Generating)
            ShowNotice("将重塑尖塔的一部分");
    }
    private async void RunAsync(Task task)
    {
        try
        { await task; if (GodotObject.IsInstanceValid(this)) Refresh(); }
        catch (Exception e)
        {
            if (!GodotObject.IsInstanceValid(this))
                return;
            if (map.Phase == JigsawPhase.Editing && map.AutomaticOperation != null)
                ShowNotice("已保留原布局，可再次手动调整拼图。");
            else if (map.Phase == JigsawPhase.Ancient && map.AutomaticOperation != null)
                ShowNotice("布局已保留，保存未完成。请再次继续以重试。");
            else if (map.PendingEntry != null)
                ShowNotice("进入未完成，目的地已保留。可重试进入，或放弃进入后重新选择。");
            else
                ShowResult(JigsawResult.Reject(e.Message));
        }
    }
    public void ShowNotice(string text) { recent = L(text); dialog.Text = recent; errorRemaining = 5; secondError = ""; }
    public void ShowResult(JigsawResult result, bool manual = false)
    {
        if (result.Success)
        { ShowNotice("你的愿望实现了..."); return; }
        string reason = result.Failure == JigsawFailure.ShameMachineRequirements ? result.Reason : Reason(result.Failure);
        secondError = manual ? L("（提示：" + reason + "）") : "";
        dialog.Text = L(manual ? "你的愿景触犯了尖塔的规则，我不能实现……" : "你的愿景触犯了尖塔的规则...") + (!manual ? L("（提示：" + reason + "）") : "");
        recent = dialog.Text + (manual ? "\n" + secondError : "");
        errorRemaining = 5;
    }
    private static string Reason(JigsawFailure reason) => reason switch
    {
        JigsawFailure.InsufficientClearance => "碎块之间的距离不足",
        JigsawFailure.BossUnreachable => "从先古之民不可到达Boss",
        JigsawFailure.BossOverBudget => "到达Boss的最短路线所需步数超出本幕限额",
        JigsawFailure.MissingEndpoint => "连接端点已不存在",
        JigsawFailure.MisalignedPath => "通路必须沿网格横向或纵向对齐",
        JigsawFailure.InvalidInternalPath => "内部通路必须属于同一碎块",
        JigsawFailure.InvalidExternalEndpoint => "跨碎块通路须连接不同碎块，首领中仅并列首战可接外线",
        JigsawFailure.InvalidExternalGap => "节点实际占地之间须恰好留一个空格",
        JigsawFailure.OccupiedPort => "连接位置占用",
        JigsawFailure.IntersectingPaths => "通路交叉或重合",
        JigsawFailure.PathThroughNode => "通路穿过节点",
        JigsawFailure.TooManyPairPaths => "同对碎块最多两条通路",
        JigsawFailure.ReservedPath => "相关碎块正被持有",
        JigsawFailure.InternalPathFixed => "内部通路不可编辑",
        JigsawFailure.EditIncomplete => "请先完成当前拿放或连线",
        JigsawFailure.DisconnectedLayout => "所有提交节点必须连接先古之民",
        JigsawFailure.BossNotTerminal => "Boss必须位于固定内部通路终端",
        JigsawFailure.BossBlocksOrdinaryRooms => "普通房间的路线不能穿过Boss",
        _ => "此操作不符合节点、通路或当前阶段的规则"
    };
    public override void _Process(double delta)
    {
        if (!IsVisibleInTree() || tutorialPaused)
        {
            ClearVaultTip();
            return;
        }
        AdvanceTime(delta);
        drawingTools?.Update(map.Phase == JigsawPhase.Exploring);
        explorationNotice.OffsetBottom = drawingTools == null ? -20 : -90;
        explorationNotice.OffsetTop = explorationNotice.OffsetBottom - 70;
        explorationNotice.Visible = map.Phase == JigsawPhase.Exploring;
        explorationNotice.Text = errorRemaining > 0 ? dialog.Text : CurrentInstruction();
        hints.Visible = false;
        mouseHints.Visible = false;
        foreach (var (icon, action) in inputIcons)
        {
#if STS2_PUBLIC
   icon.Texture=NControllerManager.Instance?.GetHotkeyIcon(action);
#else
            icon.Texture = NInputManager.Instance?.GetHotkeyIcon(action);
#endif
        }
        if (graveyardMap != null)
        {
            if (graveyardMap.RefreshMood())
                paper.QueueRedraw();
            graveyardMap.AdvanceAnimations((float)delta);
        }
        if (shamePaperMap != null)
        {
            if (shamePaperMap.RefreshEnabled())
            {
                paper.QueueRedraw();
                canvas.QueueRedraw();
            }
            if (shamePaperMap.IsEnabled)
                shamePaperMap.AdvanceAnimations((float)delta);
        }
        SyncSoulGateTags();
        canvas.QueueRedraw();
        overlay.QueueRedraw();
    }
    public void AdvanceTime(double seconds)
    {
        if (errorRemaining <= 0)
            return;
        errorRemaining -= seconds;
        if (Math.Abs(errorRemaining) < .000001)
            errorRemaining = 0;
        if (errorRemaining <= 0 && secondError.Length > 0)
        { dialog.Text = secondError; secondError = ""; errorRemaining += 5; }
        if (errorRemaining <= 0 && !Reading)
            dialog.Text = CurrentInstruction();
    }
    private void AdaptLayout()
    {
        if (Size.X <= 0)
            return;
        float scale = Math.Max(.75f, Size.Y / 1080f);
        poolTitle.OffsetTop = poolTitle.OffsetBottom = -6 * scale;
        adaptiveTheme.DefaultFontSize = (int)(22 * scale);
        root.OffsetTop = Size.Y * .12f;
        bool exploring = map.Phase == JigsawPhase.Exploring;
        root.OffsetLeft = (exploring ? 4 : 20) * scale;
        root.OffsetRight = -(exploring ? 4 : 20) * scale;
        root.OffsetBottom = -(exploring ? 4 : 20) * scale;
        float poolWidth = Size.Y <= 800 ? 240 : 300 * scale, buttonWidth = Size.Y <= 800 ? 225 : 300 * scale;
        poolFrame.CustomMinimumSize = new(poolWidth, 0);
        foreach (var (_, card) in poolButtons)
            card.CustomMinimumSize = new(0, Math.Max(105, 126 * scale));
        bool continueOnly = map.Phase == JigsawPhase.Ancient && map.PendingEntry == null;
        decisions.CustomMinimumSize = new(continueOnly ? buttonWidth : buttonWidth * 2 + 12 * scale, 0);
        decisions.AddThemeConstantOverride("separation", (int)(12 * scale));
        foreach (var button in new[] { manual, automatic, resume, abandon })
        {
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            button.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            button.CustomMinimumSize = new(buttonWidth, 88 * scale);
        }
        PositionContinueVoters();
        bottom.CustomMinimumSize = new(0, Size.Y <= 800 ? 112 : 140 * scale);
        bottom.SizeFlagsVertical = SizeFlags.ShrinkEnd;
        dialog.CustomMinimumSize = Vector2.Zero;
        help.CustomMinimumSize = new(80 * scale, 48 * scale);
        help.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        helpPanel.Size = new Vector2(Math.Min(Size.X - 40, 522 * scale), Math.Min(Size.Y * .8f, 600 * scale));
        helpPanel.Position = (Size - helpPanel.Size) / 2;
        helpText.CustomMinimumSize = new(Math.Max(100, helpPanel.Size.X - 100), 0);

    }
    private void RestoreFocus()
    {
        if (!IsInsideTree() || helpOpen)
            return;
        if (next.Visible)
        { next.GrabFocus(); return; }
        if (zone == FocusRegion.Pool && poolButtons.Count > 0)
        {
            var button = poolButtons[poolIndex].Button;
            button.GrabFocus();
            pool.EnsureControlVisible(button);
        }
        if (zone == FocusRegion.Map)
            canvas.GrabFocus();
        if (zone == FocusRegion.Actions)
        { var buttons = actionButtons.Where(b => b.Visible).ToArray(); if (buttons.Length > 0) buttons[actionIndex % buttons.Length].GrabFocus(); }
    }
    public void Navigate(int direction)
    {
        if (Reading)
            return;
        if (zone == FocusRegion.Pool)
            poolIndex = Wrap(poolIndex + direction, poolButtons.Count);
        else if (zone == FocusRegion.Map)
        {
            if (map.Holdings.ContainsKey(player))
                cursor += new GridPoint(direction, 0);
            else
            { nodeIndex = Wrap(nodeIndex + direction, NavigableNodeIds.Count); FollowFocused(); }
        }
        else
        { actionIndex = Wrap(actionIndex + direction, actionButtons.Count(b => b.Visible)); ExplainEnding(); }
        RestoreFocus();
        canvas.QueueRedraw();
    }
    private static int Wrap(int value, int count) => count == 0 ? 0 : (value % count + count) % count;
    public void SwitchZone(int direction) { if (Reading) return; do { zone = (FocusRegion)Wrap((int)zone + direction, 3); } while (zone == FocusRegion.Pool && !pool.Visible); if (zone == FocusRegion.Actions) ExplainEnding(); RestoreFocus(); canvas.QueueRedraw(); }
    private void FollowFocused()
    {
        var n = map.Nodes.FirstOrDefault(n => n.Id == FocusedNodeId);
        if (n == null)
            return;
        pan = (ContentBounds.GetCenter() - new Vector2(n.Center.X, -n.Center.Y)) * Cell;
    }
    private Rect2 ContentBounds
    {
        get
        {
            var nodes = map.Nodes;
            var min = new Vector2(nodes.Min(n => n.Center.X - n.Radius - 1.6f), nodes.Min(n => -n.Center.Y - n.Radius - 1.6f));
            var max = new Vector2(nodes.Max(n => n.Center.X + n.Radius + 1.6f), nodes.Max(n => -n.Center.Y + n.Radius + 1.6f));
            return new Rect2(min, max - min);
        }
    }
    private float Cell
    {
        get
        {
            if (drawingCapture)
                return 48;
            float maxCell = 64 * Math.Max(1, Size.Y / 720);
            float fitX = Math.Max(1, canvas.Size.X * .88f) / ContentBounds.Size.X;
            float fitY = Math.Max(1, canvas.Size.Y * .88f) / ContentBounds.Size.Y;
            return Math.Clamp(Math.Min(fitX, fitY), 30f, maxCell) * zoom;
        }
    }
    private Vector2 MapOrigin => canvas.Size / 2 + (drawingCapture ? Vector2.Zero : pan) - ContentBounds.GetCenter() * Cell;
    private Vector2 GridFloatToCanvas(Vector2 p) => MapOrigin + new Vector2(p.X, -p.Y) * Cell;
    public Vector2 GridToCanvas(GridPoint p) => MapOrigin + new Vector2(p.X, -p.Y) * Cell;
    internal bool DrawGraveyardPaper(CanvasItem target, Vector2 size)
    {
        if (SurfacePaperMap is not { } surface)
        {
            shamePaperMap?.MarkDisabledDraw();
            return false;
        }
        var drawn = surface.DrawPaperBackground(target, size, canvas.Position + MapOrigin, Cell);
        paper.ApplyLighting(surface.CurrentLook, drawn && surface.IsEnabled);
        return drawn;
    }
    private GridPoint CanvasToGrid(Vector2 p) => GridPoint.Snap((p.X - MapOrigin.X) / Cell, -(p.Y - MapOrigin.Y) / Cell);
    private JigsawNode? Hit(Vector2 p) =>
        drawingTools?.GraveyardFlags.FlagMode != true && HitSoulPrice(p) ? null :
        map.Nodes.OrderBy(n => (GridToCanvas(n.Center) - p).LengthSquared()).FirstOrDefault(n => Math.Abs(GridToCanvas(n.Center).X - p.X) <= Cell * (n.Radius + .55f) && Math.Abs(GridToCanvas(n.Center).Y - p.Y) <= Cell * (n.Radius + .55f));
    private void ActivateMap(int? id, GridPoint point, bool secondary)
    {
        if (Reading)
            return;
        if (CanReturnToRoom && !(map.Phase == JigsawPhase.Exploring && (CanVoteRequested?.Invoke() ?? map.RoomCompletedPlayers.Contains(player))))
            return;
        if (map.Phase == JigsawPhase.Exploring)
        {
            if (id != null && !secondary)
            {
                if (VoteRequested != null)
                    Apply(VoteRequested(id.Value));
                else
                    RunAsync(enter(id.Value));
            }
            return;
        }
        if (secondary)
        {
            if (map.Holdings.ContainsKey(player))
                Apply(RotateRequested?.Invoke() ?? map.Rotate(player));
            else
                Apply(EndpointRequested?.Invoke(id) ?? map.SelectEndpoint(player, id));
        }
        else if (map.Holdings.ContainsKey(player))
            Apply(DropRequested?.Invoke(point) ?? map.Drop(player, point));
        else if (id != null && map.Nodes.First(n => n.Id == id).PieceId is int piece)
            Take(piece);
    }
    internal bool IsBlockedByForegroundUi()
    {
        if (!IsVisibleInTree())
            return true;
        var game = MegaCrit.Sts2.Core.Nodes.NGame.Instance;
        if (game?.InspectRelicScreen is { } relicScreen && relicScreen.IsVisibleInTree() ||
            game?.InspectCardScreen is { } cardScreen && cardScreen.IsVisibleInTree())
            return true;
        if (MegaCrit.Sts2.Core.Nodes.NRun.Instance?.GlobalUi.SubmenuStack.Stack?.SubmenusOpen == true)
            return true;
        var overlay = NOverlayStack.Instance?.Peek();
        // The native rewards overlay fades its contents without hiding its root.
        if (MegaCrit.Sts2.Core.Nodes.Screens.Capstones.NCapstoneContainer.Instance?.InUse == true ||
            overlay is Control overlayControl && overlayControl.IsVisibleInTree() && !ReferenceEquals(overlay, CoveredRewardOverlay))
            return true;
        if (NModalContainer.Instance?.OpenModal != null)
            return true;
        return false;
    }
    public override bool _HasPoint(Vector2 point) => new Rect2(0, Size.Y * .12f, Size.X, Size.Y * .88f).HasPoint(point);
    public override void _Input(InputEvent ev)
    {
        if (IsBlockedByForegroundUi())
        {
            CancelMapGesture();
            drawingTools?.GraveyardFlags.CancelGesture();
            return;
        }
        if (drawingTools?.IsSharing == true)
        {
            CancelMapGesture();
            drawingTools.GraveyardFlags.CancelGesture();
            GetViewport()?.SetInputAsHandled();
            return;
        }
        if (drawingTools?.IsDrawing == true)
        {
            CancelMapGesture();
            drawingTools.GraveyardFlags.CancelGesture();
            if (ev.IsActionPressed(MegaInput.viewMap) || ev.IsActionPressed(MegaInput.cancel) ||
                ev.IsActionPressed(MegaInput.pauseAndBack) ||
                ev is InputEventKey { Pressed: true, Keycode: Key.Escape } or InputEventKey { Pressed: true, PhysicalKeycode: Key.Escape })
            {
                drawingTools.Stop();
                GetViewport()?.SetInputAsHandled();
            }
            return;
        }
        if (CanReturnToRoom && ev.IsActionPressed(MegaInput.viewMap))
        {
            CancelMapGesture();
            drawingTools?.GraveyardFlags.CancelGesture();
            returnToRoom!();
            GetViewport()?.SetInputAsHandled();
            return;
        }
        if (IsGenerating)
        {
            CancelMapGesture();
            drawingTools?.GraveyardFlags.CancelGesture();
            GetViewport()?.SetInputAsHandled();
            return;
        }
        if (map.Phase == JigsawPhase.Exploring && drawingTools?.TryConsumePriorityInput(ev) == true)
        {
            CancelMapGesture();
            GetViewport()?.SetInputAsHandled();
            return;
        }
        // This dedicated screen consumes map drawing/erasing before native unhandled input.
        if (ev is InputEventMouseButton mouse)
        {
            if (helpOpen)
            {
                CancelMapGesture();
                return;
            } // Leave wheel/click events to the Help GUI, never the map camera.
            var p = canvas.GetGlobalTransformWithCanvas().AffineInverse() * mouse.Position;
            bool inMap = new Rect2(Vector2.Zero, canvas.Size).HasPoint(p);
            bool overOverlayUi = drawingTools?.IsOverToolbar(mouse.Position) == true ||
                JigsawGraveyardTimeSlip.IsOverVisibleSlip(mouse.Position);
            if (mouse.ButtonIndex == MouseButton.Middle)
            {
                mapGesture.Reset();
                dragging = mouse.Pressed && inMap && !Reading && !overOverlayUi;
                if (!dragging)
                    panDirection = Vector2.Zero;
            }
            if (inMap && !overOverlayUi && mouse.Pressed && mouse.ButtonIndex is (MouseButton.WheelUp or MouseButton.WheelDown))
            {
                mapGesture.Reset();
                zoom = Math.Clamp(zoom * (mouse.ButtonIndex == MouseButton.WheelUp ? 1.12f : 1 / 1.12f), .25f, 3);
                paper.QueueRedraw();
            }
            else if (ExplorationGestureEnabled && mouse.ButtonIndex == MouseButton.Left)
            {
                bool overToolbar = overOverlayUi;
                if (mouse.Pressed)
                {
                    if (Reading || !inMap || overToolbar)
                        mapGesture.Reset();
                    else
                    {
                        mapGesture.BeginPress(p, Hit(p)?.Id);
                        GetViewport()?.SetInputAsHandled();
                    }
                }
                else if (mapGesture.EndRelease(p, !Reading && inMap && !overToolbar, Hit(p)?.Id, out var activateNodeId))
                {
                    panDirection = Vector2.Zero;
                    if (activateNodeId is int nodeId)
                    {
                        cursor = CanvasToGrid(p);
                        ActivateMap(nodeId, cursor, false);
                    }
                    GetViewport()?.SetInputAsHandled();
                }
            }
            else if (inMap && mouse.Pressed && mouse.ButtonIndex is MouseButton.Left or MouseButton.Right &&
                     !overOverlayUi)
            { cursor = CanvasToGrid(p); ActivateMap(Hit(p)?.Id, cursor, mouse.ButtonIndex == MouseButton.Right); GetViewport()?.SetInputAsHandled(); }
            if (mouse.ButtonIndex is MouseButton.Right or MouseButton.Middle)
                GetViewport()?.SetInputAsHandled();
            return;
        }
        if (ev is InputEventMouseMotion motion)
        {
            if (helpOpen)
            {
                CancelMapGesture();
                return;
            }
            if (dragging)
            {
                pan += motion.Relative;
                if (motion.Relative.LengthSquared() >= 4f)
                    panDirection = motion.Relative.Normalized();
                paper.QueueRedraw();
                GetViewport()?.SetInputAsHandled();
            }
            else if (ExplorationGestureEnabled && mapGesture.IsActive)
            {
                if (Reading)
                    CancelMapGesture();
                else
                {
                    var p = canvas.GetGlobalTransformWithCanvas().AffineInverse() * motion.Position;
                    if (mapGesture.UpdateMotion(p, out var delta))
                    {
                        pan += delta;
                        if (delta.LengthSquared() >= 4f)
                            panDirection = delta.Normalized();
                        paper.QueueRedraw();
                        GetViewport()?.SetInputAsHandled();
                    }
                }
            }
            else if (map.Holdings.ContainsKey(player))
                cursor = CanvasToGrid(canvas.GetLocalMousePosition());
            else if (map.Phase == JigsawPhase.Exploring && !Reading)
            {
                var p = canvas.GetGlobalTransformWithCanvas().AffineInverse() * motion.Position;
                hoveredNodeId = new Rect2(Vector2.Zero, canvas.Size).HasPoint(p) ? Hit(p)?.Id : null;
            }
            return;
        }
        if (ev is InputEventKey { Pressed: true, Keycode: Key.Escape } or InputEventKey { Pressed: true, PhysicalKeycode: Key.Escape } || ev.IsActionPressed(MegaInput.cancel) || ev.IsActionPressed(MegaInput.pauseAndBack))
        { Back(); GetViewport()?.SetInputAsHandled(); return; }
        if (ev.IsActionPressed(MegaInput.select))
        {
            if (helpOpen)
            { GetViewport()?.GuiGetFocusOwner()?.EmitSignal(Button.SignalName.Pressed); }
            else if (next.Visible)
                AdvanceDialog();
            else if (zone == FocusRegion.Pool && poolButtons.Count > 0)
                poolButtons[poolIndex].Button.EmitSignal(Button.SignalName.Pressed);
            else if (zone == FocusRegion.Map)
                ActivateMap(FocusedNodeId, cursor, false);
            else if (zone == FocusRegion.Actions)
                GetViewport()?.GuiGetFocusOwner()?.EmitSignal(Button.SignalName.Pressed);
            GetViewport()?.SetInputAsHandled();
            return;
        }
        if (Reading)
        {
            if (helpOpen && (ev.IsActionPressed(MegaInput.up) || ev.IsActionPressed(MegaInput.down) || ev.IsActionPressed(MegaInput.left) || ev.IsActionPressed(MegaInput.right)))
            {
                int delta = ev.IsActionPressed(MegaInput.up) || ev.IsActionPressed(MegaInput.left) ? -1 : 1;
                var buttons = helpContent.GetChildren().OfType<Button>().ToArray();
                helpIndex = Wrap(helpIndex + delta, buttons.Length);
                buttons[helpIndex].GrabFocus();
            }
            GetViewport()?.SetInputAsHandled();
            return;
        }
        if (ev.IsActionPressed(MegaInput.viewDeckAndTabLeft))
            SwitchZone(-1);
        else if (ev.IsActionPressed(MegaInput.viewExhaustPileAndTabRight))
            SwitchZone(1);
        else if (ev.IsActionPressed(MegaInput.viewDiscardPile))
            ActivateMap(FocusedNodeId, cursor, true);
        else if (ev.IsActionPressed(MegaInput.viewDrawPile))
            ReturnHeld();
        else if (ev.IsActionPressed(MegaInput.left) || ev.IsActionPressed(MegaInput.up))
        { if (zone == FocusRegion.Map && map.Holdings.ContainsKey(player) && ev.IsActionPressed(MegaInput.up)) cursor += new GridPoint(0, 1); else Navigate(-1); }
        else if (ev.IsActionPressed(MegaInput.right) || ev.IsActionPressed(MegaInput.down))
        { if (zone == FocusRegion.Map && map.Holdings.ContainsKey(player) && ev.IsActionPressed(MegaInput.down)) cursor += new GridPoint(0, -1); else Navigate(1); }
        else if (ev is InputEventJoypadMotion axis)
        {
            if (axis.Axis == JoyAxis.RightX)
                pan.X -= axis.AxisValue * 18;
            if (axis.Axis == JoyAxis.RightY)
                pan.Y -= axis.AxisValue * 18;
            if (axis.Axis == JoyAxis.TriggerLeft)
                zoom = Math.Clamp(zoom - axis.AxisValue * .04f, .25f, 3);
            if (axis.Axis == JoyAxis.TriggerRight)
                zoom = Math.Clamp(zoom + axis.AxisValue * .04f, .25f, 3);
        }
        else
            return;
        GetViewport()?.SetInputAsHandled();
        canvas.QueueRedraw();
    }
    internal void DrawMap(JigsawCanvas target)
    {
        foreach (var visual in roomVisuals.Values)
        {
            visual.Hide();
        }
        float now = Time.GetTicksMsec() / 1000f;
        var flags = drawingTools?.GraveyardFlags;
        JigsawVaultZoneVisuals.Draw(target, map, GridToCanvas, Cell);
        JigsawShameRegionVisuals.Draw(target, map, GridToCanvas, Cell);
        flags?.SyncMap(map, nativeAct, now);
        if (SurfacePaperMap is { HasPropsTable: true } gm)
        {
            gm.RefreshMood();
            bool decorations = gm.IsEnabled;
            if (decorations)
            {
                gm.EnsureLayout(map, map.Phase is JigsawPhase.Ancient or JigsawPhase.Exploring);
                gm.UpdateStandeeTargets(map.Nodes, GridFloatToCanvas, Cell, target.Size, drawingCapture, dragging || mapGesture.IsPanning || flags?.IsPanning == true, panDirection, hoveredNodeId);
                if (drawingCapture)
                    gm.AdvanceAnimations(0f, snap: true);
            }
            else
                gm.MarkDisabledDraw();
            gm.DrawPlazas(target, map.Nodes, GridFloatToCanvas, Cell);
            foreach (var e in map.Edges)
            {
                var a = map.Nodes.First(n => n.Id == e.First);
                var b = map.Nodes.First(n => n.Id == e.Second);
                var start = GridToCanvas(a.Center);
                var end = GridToCanvas(b.Center);
                if (!gm.DrawPath(target, start, end, Cell))
                    JigsawNativeArt.DrawPath(target, start, end, Cell, new Color("554637"));
            }
            JigsawJourneyRailwayDraw.Draw(target, map, GridToCanvas, Cell);
            flags?.DrawRoutes(target, map.Nodes, GridToCanvas, Cell, now);
            if (decorations)
                gm.DrawDecorations(target, GridFloatToCanvas, Cell);
            foreach (var n in map.Nodes)
                DrawNode(target, n, GridToCanvas(n.Center), false);
            if (decorations)
                gm.DrawSigns(target, map.Nodes, map.Visited, GridFloatToCanvas, Cell);
            foreach (var node in HeldPreview())
                DrawNode(target, node, GridToCanvas(node.Center), true);
            return;
        }
        shamePaperMap?.MarkDisabledDraw();
        var gates = map.SoulGates;
        foreach (var e in map.Edges)
        {
            var a = map.Nodes.First(n => n.Id == e.First);
            var b = map.Nodes.First(n => n.Id == e.Second);
            var start = GridToCanvas(a.Center);
            var end = GridToCanvas(b.Center);
            if (map.JourneyRailways?.RailEdges.Any(rail => rail.Connects(e.First, e.Second)) == true)
                continue;
            var toll = gates.FirstOrDefault(g => g.Kind == JigsawGateKind.VaultToll && g.Connects(e.First, e.Second));
            var dot = toll == null ? art.JourneyCorridorPath : LoadTollDot(CanPassToll(toll));
            var pathColor = toll != null
                ? Colors.White
                : dot != null
                    ? (map.Visited.Contains(e.First) && map.Visited.Contains(e.Second) ? art.MapTraveledColor : art.MapInkColor)
                    : new Color("554637");
            JigsawNativeArt.DrawPath(target, start, end, Cell, pathColor, dot);
        }
        JigsawJourneyRailwayDraw.Draw(target, map, GridToCanvas, Cell);
        flags?.DrawRoutes(target, map.Nodes, GridToCanvas, Cell, now);
        foreach (var n in map.Nodes)
            DrawNode(target, n, GridToCanvas(n.Center), false);
        foreach (var node in HeldPreview())
            DrawNode(target, node, GridToCanvas(node.Center), true);
    }
    private JigsawNode[] HeldPreview()
    {
        if (!map.Holdings.TryGetValue(player, out var held))
            return [];
        return map.Pool.First(p => p.Id == held.PieceId).Nodes.Select(n => { var point = n.Offset; for (int r = 0; r < held.Rotation; r++) point = point.Rotate(); return new JigsawNode(n.Id, held.PieceId, n.Room, point + cursor) { ShameMachine = n.ShameMachine }; }).ToArray();
    }
    internal void DrawMarkers(CanvasItem target)
    {
        foreach (var (node, anchor) in pingAnchors)
        {
            if (map.Nodes.FirstOrDefault(candidate => candidate.Id == node) is not { } point)
                continue;
            var size = Vector2.One * Cell * (point.Radius * 2 + 1);
            anchor.Position = GridToCanvas(point.Center) - size / 2;
            anchor.Size = size;
        }
        foreach (var (node, row) in destinationVoters)
        {
            var at = GridToCanvas(map.Nodes.Single(candidate => candidate.Id == node).Center);
            row.Position = at + new Vector2(-row.Size.X / 2, Cell * .65f);
        }
        var heldNodes = HeldPreview();
        foreach (var n in map.Nodes)
        {
            float size = Cell * (n.Radius * 2 + 1);
            var at = GridToCanvas(n.Center);
            var rect = new Rect2(at - Vector2.One * size / 2, Vector2.One * size);
            DrawFocus(target, n, rect);
        }
        DrawHolding(target, heldNodes, player);
        foreach (var holding in map.Holdings.Where(h => h.Key != player))
            DrawHolding(target, map.Nodes.Where(n => n.PieceId == holding.Value.PieceId).ToArray(), holding.Key);
        drawingTools?.GraveyardFlags.DrawFlags(target, map.Nodes, map.Completed, GridToCanvas, Cell, Time.GetTicksMsec() / 1000f, graveyardMap?.Signs);
        DrawSoulPrices(target);
    }
    internal void PingNode(int node, Color color)
    {
        if (!IsInsideTree() || !map.Nodes.Any(candidate => candidate.Id == node))
            return;
        if (!pingAnchors.TryGetValue(node, out var anchor))
        {
            anchor = new Control { MouseFilter = MouseFilterEnum.Ignore };
            canvas.AddChild(anchor);
            pingAnchors.Add(node, anchor);
        }
        var point = map.Nodes.Single(candidate => candidate.Id == node);
        anchor.Size = Vector2.One * Cell * (point.Radius * 2 + 1);
        anchor.Position = GridToCanvas(point.Center) - anchor.Size / 2;
        var ripple = MegaCrit.Sts2.Core.Nodes.Vfx.NMapPingVfx.Create();
        if (ripple == null)
            return;
        ripple.Modulate = color;
        anchor.AddChild(ripple);
        ripple.Position = Vector2.Zero;
        ripple.Size *= anchor.Size.X / 64f;
        ripple.PivotOffset = ripple.Size / 2;
    }
    private void DrawHolding(CanvasItem target, JigsawNode[] nodes, ulong holder)
    {
        if (nodes.Length == 0)
            return;
        var points = nodes.Select(n => (Point: GridToCanvas(n.Center), Radius: n.Radius + .5f)).ToArray();
        var min = new Vector2(points.Min(n => n.Point.X - n.Radius * Cell), points.Min(n => n.Point.Y - n.Radius * Cell));
        var max = new Vector2(points.Max(n => n.Point.X + n.Radius * Cell), points.Max(n => n.Point.Y + n.Radius * Cell));
        target.DrawRect(new Rect2(min, max - min).Grow(3), playerColor?.Invoke(holder) ?? new Color("f4d79a"), false, 3);
        if (avatar?.Invoke(holder) is { } portrait)
            target.DrawTextureRect(portrait, new Rect2(new Vector2(max.X, min.Y) - new Vector2(24, 24), new Vector2(24, 24)), false);
    }
    private void DrawFocus(CanvasItem target, JigsawNode n, Rect2 rect)
    {
        if (JigsawInputPresentation.UsingController && zone == FocusRegion.Map && FocusedNodeId == n.Id)
        {
            var focus = rect.Grow(5);
            float arm = Math.Min(focus.Size.X, focus.Size.Y) * .22f;
            foreach (var corner in new[] { focus.Position, new Vector2(focus.End.X, focus.Position.Y), focus.End, new Vector2(focus.Position.X, focus.End.Y) })
            {
                var inward = new Vector2(corner.X == focus.Position.X ? 1 : -1, corner.Y == focus.Position.Y ? 1 : -1);
                target.DrawLine(corner, corner + new Vector2(inward.X * arm, 0), Colors.White, 3);
                target.DrawLine(corner, corner + new Vector2(0, inward.Y * arm), Colors.White, 3);
            }
        }
        if (map.Phase == JigsawPhase.Editing && map.SelectedEndpoints.GetValueOrDefault(player, -1) == n.Id)
            target.DrawRect(rect.Grow(9), new Color("f4d79a"), false, 2);
    }
    internal static (JigsawRoom Room, JigsawRoom? Resolved) IconRooms(JigsawRun map, JigsawNode node, bool preview)
    {
        if (preview || map.Phase != JigsawPhase.Exploring)
            return (node.Room, null);
        return (map.EffectiveRoom(node.Id), map.Visited.Contains(node.Id) ? map.ResolvedRoom(node.Id) : map.VaultPreviewRoom(node.Id));
    }

    private void AddRoomVisual(JigsawCanvas target, Node visual)
    {
        // Room sprites are created lazily, after the marker overlay is already mounted.
        target.AddChild(visual);
        target.MoveChild(visual, overlay.GetIndex());
    }

    private void DrawNode(JigsawCanvas target, JigsawNode n, Vector2 at, bool preview)
    {
        var (effectiveRoom, resolved) = IconRooms(map, n, preview);
        float size = Cell * (n.Radius * 2 + 1);
        var rect = new Rect2(at - new Vector2(size, size) / 2, new(size, size));
        bool available = (map.CurrentNode != null && map.RoomCompletedPlayers.Contains(player) ? map.VotingDestinations : map.AvailableDestinations).Contains(n.Id);
        float pulse = available ? 1 + .12f * (float)Math.Sin(Time.GetTicksMsec() / 260d) : 1;
        rect = new Rect2(rect.GetCenter() - rect.Size * pulse / 2, rect.Size * pulse);


        bool shamePaperCutout = shamePaperMap is { IsEnabled: true } && !preview;
        if (effectiveRoom is JigsawRoom.Boss or JigsawRoom.SecondBoss)
        {
            if (shamePaperCutout)
                JigsawShamePaperMap.DrawSpecialNodePaper(
                    target, at, size * pulse * .46f, effectiveRoom,
                    shamePaperMap!.Tex("plaza") ?? shamePaperMap.Tex("disc"),
                    shamePaperMap.Tex("shadow"));
            if (!bossVisuals.TryGetValue(n.Id, out var visual) && art.Boss(effectiveRoom, n.Id) is { } created)
            {
                bossVisuals[n.Id] = visual = created;
                visual.Name = $"JigsawBoss{n.Id}";
                AddRoomVisual(target, visual);
            }
            if (visual != null)
            {
                JigsawNativeArt.FitBoss(visual, at, size * pulse);
                var tint = shamePaperCutout
                    ? Colors.White
                    : ActivePaperMap != null ? ActivePaperMap.CurrentLook.StandeeTint : Colors.White;
                visual.Modulate = new Color(tint.R, tint.G, tint.B, preview ? .55f : 1);
            }
            else
                target.DrawTextureRect(art.Icon(effectiveRoom), rect, false, new Color("433427"));
        }
        else
        {
            if (shamePaperCutout && effectiveRoom == JigsawRoom.Ancient)
                JigsawShamePaperMap.DrawSpecialNodePaper(
                    target, at, size * pulse * .46f, effectiveRoom,
                    shamePaperMap!.Tex("disc") ?? shamePaperMap.Tex("plaza"),
                    shamePaperMap.Tex("shadow"));
            if (!roomVisuals.TryGetValue(n.Id, out var icon))
            {
                icon = new JigsawRoomPulse { Name = $"Room{n.Id}" };
                icon.AddChild(new Sprite2D { Name = "Visited", Texture = JigsawNativeArt.MapDecoration("map_circle_4"), ShowBehindParent = true, Modulate = Colors.Black });
                roomVisuals[n.Id] = icon;
                AddRoomVisual(target, icon);
            }
            var ancientOutline = icon.GetNodeOrNull<Sprite2D>("AncientOutline");
            if ((shamePaperCutout || map.IsJourneyAct) && effectiveRoom == JigsawRoom.Ancient && art.AncientOutline() is { } outline)
            {
                ancientOutline ??= new Sprite2D { Name = "AncientOutline", ShowBehindParent = true };
                if (ancientOutline.GetParent() == null)
                    icon.AddChild(ancientOutline);
                ancientOutline.Texture = outline;
                ancientOutline.SelfModulate = art.MapBgColor;
                ancientOutline.Visible = true;
                icon.SelfModulate = art.MapInkColor;
            }
            else if (map.IsJourneyAct && art.JourneyNodeOutline(effectiveRoom, resolved) is { } journeyOutline)
            {
                ancientOutline ??= new Sprite2D { Name = "AncientOutline", ShowBehindParent = true };
                if (ancientOutline.GetParent() == null)
                    icon.AddChild(ancientOutline);
                ancientOutline.Texture = journeyOutline;
                ancientOutline.SelfModulate = art.MapBgColor;
                ancientOutline.Visible = true;
                icon.SelfModulate = Colors.White;
            }
            else
            {
                if (ancientOutline != null)
                    ancientOutline.Visible = false;
                icon.SelfModulate = Colors.White;
            }
            icon.Show();
            var shameMachine = n.ShameMachine;
            var gear = shameMachine.HasValue ? JigsawShameMachineVisuals.GearTextureForIcon : null;
            if (shameMachine.HasValue && gear == null)
            {
                icon.Hide();
                if (!preview && map.Visited.Contains(n.Id))
                {
                    var visited = JigsawNativeArt.MapDecoration("map_circle_4");
                    target.DrawTextureRect(visited, new Rect2(at - Vector2.One * size * .7f, Vector2.One * size * 1.4f), false, Colors.Black);
                }
                JigsawShameMachineVisuals.Draw(target, at, size, shameMachine.Value, adaptiveTheme.DefaultFont);
            }
            else
                icon.Texture = gear ?? art.Icon(effectiveRoom, resolved);
            icon.Position = at;
            if (icon.Texture != null)
                icon.BaseScale = size / Math.Max(icon.Texture.GetWidth(), icon.Texture.GetHeight());
            icon.Available = available;
            icon.Modulate = shameMachine.HasValue ? new Color(JigsawShameMachineVisuals.Tint(shameMachine.Value), preview ? .55f : 1) :
                map.IsVipTreasure(n.Id) ? new Color(.784f, .220f, .247f, preview ? .55f : 1) :
                shamePaperCutout && effectiveRoom == JigsawRoom.Ancient
                    ? new Color(1f, 1f, 1f, preview ? .55f : 1f)
                    : new Color(1, 1, 1, preview || map.Holdings.Values.Any(h => h.PieceId == n.PieceId) ? .55f : 1);
            var ring = icon.GetChild<Sprite2D>(0);
            ring.Visible = (!shameMachine.HasValue || gear != null) && !preview && map.Visited.Contains(n.Id) && n.Room is not (JigsawRoom.Shop or JigsawRoom.Ancient);
            if (icon.Texture != null)
                ring.Scale = Vector2.One * (Math.Max(icon.Texture.GetWidth(), icon.Texture.GetHeight()) * 1.4f / Math.Max(ring.Texture.GetWidth(), ring.Texture.GetHeight()));
            if (!preview && (map.SpoilsNode == n.Id || map.HasFurMarker(n.Id)))
                target.DrawTextureRect(JigsawNativeArt.QuestMarker(), new Rect2(at + new Vector2(size * .15f, -size * .65f), Vector2.One * size * .55f), false);
        }

    }
}
public partial class JigsawCanvas : Control
{
    public JigsawScreen OwnerScreen { get; set; } = null!;
    public override void _Draw() => OwnerScreen.DrawMap(this);
}

public partial class JigsawPiecePreview : Control
{
    internal JigsawNativeArt Art { get; set; } = new(null);
    private readonly Dictionary<int, Node2D> bosses = [];
    public JigsawPiece Piece { get; set; } = null!;
    public override void _Draw()
    {
        var min = new Vector2(Piece.Nodes.Min(n => n.Offset.X), Piece.Nodes.Min(n => n.Offset.Y));
        var max = new Vector2(Piece.Nodes.Max(n => n.Offset.X), Piece.Nodes.Max(n => n.Offset.Y));
        float unit = Math.Min(Size.X / (max.X - min.X + 4), Size.Y / (max.Y - min.Y + 4));
        Vector2 Point(GridPoint p) => Size / 2 + new Vector2(p.X - (min.X + max.X) / 2, -p.Y + (min.Y + max.Y) / 2) * unit;
        foreach (var edge in Piece.InternalEdges)
            JigsawNativeArt.DrawPath(this, Point(Piece.Nodes.First(n => n.Id == edge.First).Offset), Point(Piece.Nodes.First(n => n.Id == edge.Second).Offset), unit, new Color("b6bdc6"));
        foreach (var node in Piece.Nodes)
        {
            float side = unit * (node.Room is JigsawRoom.Boss or JigsawRoom.SecondBoss ? 3 : 1);
            DrawRect(new Rect2(Point(node.Offset) - new Vector2(side, side) / 2, new(side, side)), new Color("e4d5b6"));
            DrawRect(new Rect2(Point(node.Offset) - new Vector2(side, side) / 2, new(side, side)), new Color("806947"), false, 1);
            if (node.Room is JigsawRoom.Boss or JigsawRoom.SecondBoss)
            {
                if (!bosses.TryGetValue(node.Id, out var boss) && Art.Boss(node.Room, node.Id) is { } created)
                { bosses[node.Id] = boss = created; AddChild(boss); }
                if (boss != null)
                { JigsawNativeArt.FitBoss(boss, Point(node.Offset), side); continue; }
            }
            if (node.ShameMachine is { } machine)
            {
                if (JigsawShameMachineVisuals.GearTextureForIcon is not null)
                    DrawTextureRect(JigsawShameMachineVisuals.GearTextureForIcon, new Rect2(Point(node.Offset) - Vector2.One * side / 2, Vector2.One * side), false, JigsawShameMachineVisuals.Tint(machine));
                else
                    JigsawShameMachineVisuals.Draw(this, Point(node.Offset), side, machine, GetThemeDefaultFont());
            }
            else
                DrawTextureRect(Art.Icon(node.Room), new Rect2(Point(node.Offset) - Vector2.One * side / 2, Vector2.One * side), false);
        }
    }
}

public partial class JigsawPaper : Control
{
    internal JigsawScreen? OwnerScreen { get; set; }
    internal JigsawNativeArt Art { get; set; } = null!;
    private ColorRect? lightingOverlay;

    internal void AddLightingOverlay()
    {
        lightingOverlay = new ColorRect { Color = Colors.White, Visible = false, MouseFilter = MouseFilterEnum.Ignore };
        lightingOverlay.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        lightingOverlay.Material = new ShaderMaterial
        {
            Shader = new Shader
            {
                Code = """
shader_type canvas_item;
uniform vec3 side_tint = vec3(1.0);
uniform vec3 haze_color = vec3(0.36, 0.42, 0.50);
uniform float side_amount = 0.0;
uniform float side_x = 1.0;
uniform float haze_amount = 0.0;
uniform float vignette = 1.0;

void fragment() {
    float side_edge = side_x >= 0.0 ? UV.x : 1.0 - UV.x;
    float side = smoothstep(0.18, 0.92, side_edge) * clamp(side_amount * 0.16, 0.0, 0.25);
    float haze = (1.0 - smoothstep(0.0, 0.48, UV.y)) * clamp(haze_amount * 0.28, 0.0, 0.35);
    float edge_distance = min(min(UV.x, 1.0 - UV.x), min(UV.y, 1.0 - UV.y));
    float vignette_amount = (1.0 - smoothstep(0.0, 0.42, edge_distance)) * clamp((1.0 - vignette) * 0.35, 0.0, 0.25);
    float alpha = clamp(side + haze + vignette_amount, 0.0, 0.55);
    vec3 effect = side_tint * side + haze_color * haze;
    vec3 rgb = alpha > 0.0001 ? effect / alpha : vec3(0.0);
    COLOR = vec4(rgb, alpha);
}
"""
            }
        };
        AddChild(lightingOverlay);
        MoveChild(lightingOverlay, 0);
    }

    internal void ApplyLighting(JigsawGraveyardPaperMap.PaperLook look, bool visible)
    {
        if (lightingOverlay?.Material is not ShaderMaterial material)
            return;
        lightingOverlay.Visible = visible;
        material.SetShaderParameter("side_tint", look.SideTint);
        material.SetShaderParameter("haze_color", look.HazeColor);
        material.SetShaderParameter("side_amount", look.SideAmount);
        material.SetShaderParameter("side_x", look.SideX);
        material.SetShaderParameter("haze_amount", look.HazeAmount);
        material.SetShaderParameter("vignette", look.Vignette);
    }
    public override void _Draw()
    {
        if (OwnerScreen?.DrawGraveyardPaper(this, Size) == true)
            return;
        if (lightingOverlay != null)
            lightingOverlay.Visible = false;
        Art.DrawPaper(this, Size);
    }
}

public partial class JigsawCardFrame : Control
{
    public override void _Draw()
    {
        var texture = JigsawNativeArt.Load("packed/common_ui/event_button.png");
        DrawRect(new Rect2(Vector2.One * 10, Size - Vector2.One * 20), new Color("0a171b"));
        float[] sx = [0, 28, texture.GetWidth() - 28, texture.GetWidth()], sy = [0, 28, texture.GetHeight() - 28, texture.GetHeight()];
        float[] dx = [0, 10, Size.X - 10, Size.X], dy = [0, 10, Size.Y - 10, Size.Y];
        for (int x = 0; x < 3; x++)
            for (int y = 0; y < 3; y++)
            {
                if (x == 1 && y == 1)
                    continue;
                DrawTextureRectRegion(texture, new Rect2(dx[x], dy[y], dx[x + 1] - dx[x], dy[y + 1] - dy[y]), new Rect2(sx[x], sy[y], sx[x + 1] - sx[x], sy[y + 1] - sy[y]));
            }
    }
}

public partial class JigsawOverlay : Control
{
    public JigsawScreen OwnerScreen { get; set; } = null!;
    public override void _Draw() => OwnerScreen.DrawMarkers(this);
}

public partial class JigsawRoomPulse : Sprite2D
{
    public float BaseScale { get; set; } = 1;
    public bool Available { get; set; }
    public JigsawRoomPulse() { ProcessMode = ProcessModeEnum.Always; }
    public override void _Process(double delta)
    {
        if (!IsVisibleInTree())
            return;
        float pulse = Available ? 1.2f + .25f * (float)Math.Sin(Time.GetTicksMsec() / 250d) : 1;
        Scale = Vector2.One * BaseScale * pulse;
    }
}
