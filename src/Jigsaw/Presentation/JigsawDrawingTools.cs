using System.Reflection;
using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;

namespace AllMatters.Jigsaw.Presentation;

internal sealed class JigsawDrawingTools : IDisposable
{
    private static readonly ConditionalWeakTable<NMapScreen, JigsawDrawingTools> maps = new();
    private static readonly ConditionalWeakTable<NMapDrawings, JigsawDrawingTools> layers = new();
    [ThreadStatic] private static int moving;
    private readonly JigsawScreen screen;
    private readonly Control canvas;
    private readonly Control paper;
    private readonly NMapScreen native;
    private readonly NMapDrawings drawings;
    private readonly Control tools;
    private readonly NMapDrawButton drawButton;
    private readonly NMapEraseButton eraseButton;
    private readonly NMapClearButton clearButton;
    private readonly Node drawingsParent;
    private readonly Node toolsParent;
    private readonly Vector2 toolsPosition;
    private readonly HBoxContainer? flagContainer;
    private readonly Control? toolsHotkey;
    private readonly float toolsRight, containerLeft, containerRight, hotkeyLeft, hotkeyRight;
    private readonly Control share;
    private readonly Node? shareParent;
    private readonly JigsawGraveyardFlags graveyardFlags = new();
    private readonly Button flagButton;
    private readonly List<(Node Node, Node? Owner)> borrowedOwners = [];
    private NMapDrawingInput? input;
    private Rect2 bounds;
    private bool sharing;
    private bool flagLayoutExpanded;
    private Vector2 oldPaperSize, oldPaperPosition, oldNativeSize;
    private float oldLeft, oldTop, oldRight, oldBottom;

    internal bool IsDrawing => input != null;
    internal bool IsSharing => sharing;
    internal JigsawGraveyardFlags GraveyardFlags => graveyardFlags;
    internal Button FlagButton => flagButton;
    internal Func<InputEvent, bool>? PriorityInput { get; set; }
    internal bool TryConsumePriorityInput(InputEvent inputEvent) =>
        PriorityInput != null
            ? PriorityInput(inputEvent)
            : graveyardFlags.TryConsumeInput(inputEvent, screen, this, screen.CurrentMap, Time.GetTicksMsec() / 1000f);
    internal bool IsOverToolbar(Vector2 viewportPosition)
    {
        if (!tools.IsVisibleInTree() && !share.IsVisibleInTree())
            return false;
        foreach (var control in new Control[] { drawButton, eraseButton, clearButton, share, flagButton })
        {
            if (!GodotObject.IsInstanceValid(control) || !control.IsVisibleInTree())
                continue;
            var local = control.GetGlobalTransformWithCanvas().AffineInverse() * viewportPosition;
            if (new Rect2(Vector2.Zero, control.Size).HasPoint(local))
                return true;
        }
        return false;
    }
    internal static bool IsMoving(NMapDrawings layer) => moving > 0 && layers.TryGetValue(layer, out _);
    internal static bool UsesLayer(NMapDrawings layer) => layers.TryGetValue(layer, out _);
    internal static bool ShouldBlockMouseInput(NMapDrawings layer, NMouseModeMapDrawingInput inputInstance)
    {
        if (!layers.TryGetValue(layer, out var adapter))
            return false;
        return !ReferenceEquals(adapter.input, inputInstance) ||
               inputInstance.IsQueuedForDeletion() ||
               adapter.sharing ||
               adapter.screen.IsGenerating ||
               adapter.screen.IsBlockedByForegroundUi() ||
               layer.GetLocalDrawingMode(true) == DrawingMode.None;
    }
    private static void Move(Node node, Node parent)
    {
        moving++;
        try
        { node.Reparent(parent, false); }
        finally { moving--; }
    }

    internal static JigsawDrawingTools? Attach(JigsawScreen screen, Control canvas, Control paper, NMapScreen native)
    {
        if (maps.TryGetValue(native, out var existing))
            return existing;
        if (native.Drawings == null || native.GetNodeOrNull<Control>("%DrawingTools") is not { } tools)
            return null;
        return new(screen, canvas, paper, native, tools);
    }

    private JigsawDrawingTools(JigsawScreen screen, Control canvas, Control paper, NMapScreen native, Control tools)
    {
        this.screen = screen;
        this.canvas = canvas;
        this.paper = paper;
        this.native = native;
        this.tools = tools;
        drawings = native.Drawings;
        drawButton = native.GetNode<NMapDrawButton>("%DrawButton");
        eraseButton = native.GetNode<NMapEraseButton>("%EraseButton");
        clearButton = native.GetNode<NMapClearButton>("%ClearButton");
        drawingsParent = drawings.GetParent();
        toolsParent = tools.GetParent();
        toolsPosition = tools.Position;
        flagContainer = tools.GetNodeOrNull<HBoxContainer>("HBoxContainer");
        toolsHotkey = tools.GetNodeOrNull<Control>("DrawingToolsHotkey");
        toolsRight = tools.OffsetRight;
        containerLeft = flagContainer?.OffsetLeft ?? 0;
        containerRight = flagContainer?.OffsetRight ?? 0;
        hotkeyLeft = toolsHotkey?.OffsetLeft ?? 0;
        hotkeyRight = toolsHotkey?.OffsetRight ?? 0;
        maps.Add(native, this);
        layers.Add(drawings, this);
        RememberOwners(drawings);
        RememberOwners(tools);
        Move(drawings, canvas);
        drawings.MouseFilter = Control.MouseFilterEnum.Ignore;
        tools.Reparent(screen, false);
#if !STS2_PUBLIC
        var button = native.GetNode<NMapShareButton>("%ShareButton");
        RememberOwners(button);
        share = button;
        shareParent = button.GetParent();
        button.Reparent(screen, false);
        button.Initialize(native, paper, paper);
#else
        var button = new Button { Text = MegaCrit.Sts2.Core.Localization.LocManager.Instance.Language == "zhs" ? "分享地图" : "Share map", CustomMinimumSize = new(130, 48) };
        share = button;
        screen.AddChild(button);
        button.Pressed += () => MegaCrit.Sts2.Core.Helpers.TaskHelper.RunSafely(SharePublic());
#endif
        flagButton = graveyardFlags.CreateToolButton(flagContainer ?? tools);
        graveyardFlags.ModeChanged += OnFlagModeChanged;
        screen.TreeExiting += Dispose;
        screen.VisibilityChanged += OnScreenVisibilityChanged;
        Update(false);
    }

    private void OnFlagModeChanged()
    {
        if (!graveyardFlags.FlagMode)
            return;
        Stop();
        screen.CancelMapGesture();
    }

    private void OnScreenVisibilityChanged()
    {
        Stop();
        graveyardFlags.SetMode(false);
    }

    internal void Update(bool exploring)
    {
        tools.Visible = share.Visible = exploring;
        drawings.Visible = exploring;
        bool showFlags = exploring && screen.IsGraveyardAct;
        UpdateFlagLayout(showFlags);
        flagButton.Visible = showFlags;
        graveyardFlags.SyncMap(screen.CurrentMap, screen.CurrentAct, Time.GetTicksMsec() / 1000f);
        if (!showFlags)
            graveyardFlags.SetMode(false);
        else
            graveyardFlags.RefreshToolIcon(flagButton);
        if (!exploring)
        {
            if (IsDrawing)
                Stop();
            return;
        }
        PositionToolbar();
        share.Position = new(screen.Size.X - share.Size.X - 24, screen.Size.Y - share.Size.Y - 24);
        var nextBounds = screen.DrawingBounds.Grow(2);
        if (bounds != nextBounds)
        {
            bounds = nextBounds;
            ResizeDrawingCoordinates(bounds.Size * 64);
            ResizeLayers();
        }
        drawings.Scale = Vector2.One * screen.DrawingCell / 64;
        drawings.Position = screen.DrawingOrigin + bounds.Position * screen.DrawingCell;
    }

    private void UpdateFlagLayout(bool enabled)
    {
        if (flagLayoutExpanded == enabled)
            return;
        flagLayoutExpanded = enabled;
        float delta = enabled ? 60f : -60f;
        tools.OffsetRight += delta;
        if (flagContainer != null)
        {
            flagContainer.OffsetLeft -= delta * 0.5f;
            flagContainer.OffsetRight += delta * 0.5f;
        }
        if (toolsHotkey != null)
        {
            toolsHotkey.OffsetLeft -= delta * 0.5f;
            toolsHotkey.OffsetRight -= delta * 0.5f;
        }
    }

    private void PositionToolbar()
    {
        // The native toolbar can center its children around a zero-width holder.
        // Include the holders because the native hover tips are anchored to them.
        var bounds = new Rect2(tools.GlobalPosition, Vector2.Zero);
        foreach (var button in new Control[] { drawButton, eraseButton, clearButton })
        {
            bounds = bounds.Merge(button.GetGlobalRect());
            if (button.GetParent() is Control holder)
                bounds = bounds.Expand(holder.GlobalPosition);
        }
        var origin = tools.GlobalPosition - bounds.Position;
        tools.GlobalPosition = screen.GlobalPosition + origin + new Vector2(32, screen.Size.Y - bounds.Size.Y - 20);
        if (flagContainer == null && GodotObject.IsInstanceValid(flagButton) && flagButton.Visible)
        {
            var clearRect = clearButton.GetGlobalRect();
            flagButton.Size = new Vector2(Math.Max(40f, clearRect.Size.Y), Math.Max(40f, clearRect.Size.Y));
            flagButton.GlobalPosition = new Vector2(clearRect.End.X + 8f, clearRect.Position.Y);
        }
    }

    private void ResizeDrawingCoordinates(Vector2 size)
    {
        // Native save/load normalizes against the current layer dimensions.
        // Reproject lines loaded by NGame before this puzzle screen was opened.
        var toNet = AccessTools.Method(typeof(NMapDrawings), "ToNetPosition");
        var fromNet = AccessTools.Method(typeof(NMapDrawings), "FromNetPosition");
        var lines = drawings.GetChildren().OfType<Control>()
            .Select(owner => owner.GetNodeOrNull<SubViewport>("DrawViewport"))
            .Where(viewport => viewport != null)
            .SelectMany(viewport => viewport!.GetChildren().OfType<Line2D>())
            .Select(line => (Line: line, Points: line.Points.Select(point =>
                (Vector2)toNet.Invoke(drawings, [point])!).ToArray())).ToArray();
        drawings.Size = size;
        foreach (var (line, points) in lines)
            line.Points = points.Select(point => (Vector2)fromNet.Invoke(drawings, [point])!).ToArray();
    }

    private void ResizeLayers()
    {
        foreach (Control owner in drawings.GetChildren().OfType<Control>())
        {
            owner.Size = drawings.Size;
            if (owner.GetNodeOrNull<SubViewport>("DrawViewport") is { } viewport)
                viewport.Size = new Vector2I(Math.Max(1, (int)(drawings.Size.X / 2)), Math.Max(1, (int)(drawings.Size.Y / 2)));
            if (owner.GetNodeOrNull<TextureRect>("DrawViewportTextureRect") is { } texture)
            {
                texture.Position = Vector2.Zero;
                texture.Scale = Vector2.One;
                texture.ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize;
                texture.Size = drawings.Size;
                texture.MouseFilter = Control.MouseFilterEnum.Ignore;
            }
        }
    }

    internal static void OnPlayerLayer(NMapDrawings drawings)
    {
        if (layers.TryGetValue(drawings, out var adapter))
            adapter.ResizeLayers();
    }

    internal void Toggle(DrawingMode mode)
    {
        bool wasActive = input?.DrawingMode == mode;
        graveyardFlags.SetMode(false);
        Stop();
        if (!wasActive)
        {
            screen.CancelMapGesture();
            input = NMapDrawingInput.Create(drawings, mode);
            input.Finished += () => { input = null; UpdateButtons(); };
            screen.AddChild(input);
        }
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        drawButton.SetIsDrawing(input?.DrawingMode == DrawingMode.Drawing);
        eraseButton.SetIsErasing(input?.DrawingMode == DrawingMode.Erasing);
    }

    internal void Stop()
    {
        bool wasDrawing = input != null;
        if (input != null && GodotObject.IsInstanceValid(input))
            input.StopDrawing();
        input = null;
        if (wasDrawing)
            screen.CancelMapGesture();
    }

    internal void Clear()
    {
        Stop();
        graveyardFlags.SetMode(false);
        drawings.ClearDrawnLinesLocal();
        SfxCmd.Play("event:/sfx/ui/map/map_erase");
    }

    internal static JigsawDrawingTools? For(NMapScreen map) => maps.TryGetValue(map, out var adapter) ? adapter : null;

    private void RememberOwners(Node node)
    {
        borrowedOwners.Add((node, node.Owner));
        foreach (var child in node.GetChildren())
            RememberOwners(child);
    }

    internal void BeginShare()
    {
        Stop();
        graveyardFlags.SetMode(false);
        screen.CancelMapGesture();
        sharing = true;
        oldPaperSize = paper.Size;
        oldPaperPosition = paper.Position;
        oldNativeSize = native.Size;
        oldLeft = canvas.AnchorLeft;
        oldTop = canvas.AnchorTop;
        oldRight = canvas.AnchorRight;
        oldBottom = canvas.AnchorBottom;
        screen.BeginDrawingCapture();
        var size = screen.DrawingBounds.Grow(2).Size * 48;
        size = new Vector2(Math.Max(1280, size.X), Math.Max(720, size.Y));
        paper.Position = Vector2.Zero;
        paper.Size = size;
        native.Size = size;
        canvas.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        Update(true);
        paper.QueueRedraw();
        canvas.QueueRedraw();
    }

    internal void EndShare()
    {
        if (!sharing)
            return;
        sharing = false;
        screen.EndDrawingCapture();
        if (GodotObject.IsInstanceValid(paper))
        {
            paper.Position = oldPaperPosition;
            paper.Size = oldPaperSize;
            native.Size = oldNativeSize;
            canvas.AnchorLeft = oldLeft;
            canvas.AnchorTop = oldTop;
            canvas.AnchorRight = oldRight;
            canvas.AnchorBottom = oldBottom;
            canvas.OffsetLeft = canvas.OffsetTop = canvas.OffsetRight = canvas.OffsetBottom = 0;
            Update(true);
        }
    }

#if STS2_PUBLIC
    private async Task SharePublic()
    {
        if (sharing) return;
        using var image = await CapturePanorama();
        string path = "user://map_screenshot_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ".png";
        if (image.SavePng(path) != Error.Ok)
            throw new IOException("无法保存地图图片。");
        screen.ShowNotice(ProjectSettings.GlobalizePath(path));
    }

    internal async Task<Image> CapturePanorama()
    {
        var parent = paper.GetParent(); int index = paper.GetIndex();
        var viewport = new SubViewport { RenderTargetUpdateMode = SubViewport.UpdateMode.Once };
        BeginShare();
        viewport.Size = new((int)paper.Size.X, (int)paper.Size.Y);
        try
        {
            screen.AddChild(viewport);
            Move(paper, viewport);
            await screen.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            return viewport.GetTexture().GetImage();
        }
        finally
        {
            if (GodotObject.IsInstanceValid(paper) && GodotObject.IsInstanceValid(parent))
            { Move(paper, parent); parent.MoveChild(paper, index); }
            EndShare();
            if (GodotObject.IsInstanceValid(viewport)) viewport.QueueFree();
        }
    }
#endif

    public void Dispose()
    {
        Stop();
        graveyardFlags.ModeChanged -= OnFlagModeChanged;
        graveyardFlags.ResetAll();
        screen.TreeExiting -= Dispose;
        screen.VisibilityChanged -= OnScreenVisibilityChanged;
        if (GodotObject.IsInstanceValid(flagButton))
        {
            MegaCrit.Sts2.Core.Nodes.HoverTips.NHoverTipSet.Remove(flagButton);
            flagButton.GetParent()?.RemoveChild(flagButton);
            flagButton.QueueFree();
        }
        if (GodotObject.IsInstanceValid(drawings) && GodotObject.IsInstanceValid(drawingsParent))
            Move(drawings, drawingsParent);
        if (GodotObject.IsInstanceValid(tools) && GodotObject.IsInstanceValid(toolsParent))
        { UpdateFlagLayout(false); tools.Reparent(toolsParent, false); tools.Position = toolsPosition; }
        if (GodotObject.IsInstanceValid(share))
        {
            if (GodotObject.IsInstanceValid(shareParent))
                share.Reparent(shareParent, false);
            else
                share.QueueFree();
        }
        foreach (var (node, owner) in borrowedOwners)
            if (GodotObject.IsInstanceValid(node) && GodotObject.IsInstanceValid(owner) && owner!.IsAncestorOf(node))
                node.Owner = owner;
        layers.Remove(drawings);
        maps.Remove(native);
    }
}

[HarmonyPatch]
internal static class JigsawNativeDrawingButtons
{
    private static IEnumerable<MethodBase> TargetMethods() =>
        new[] { "OnMapDrawingButtonPressed", "OnMapErasingButtonPressed", "OnClearMapDrawingButtonPressed" }
            .Select(name => (MethodBase)AccessTools.Method(typeof(NMapScreen), name));
    private static bool Prefix(NMapScreen __instance, MethodBase __originalMethod)
    {
        if (JigsawDrawingTools.For(__instance) is not { } adapter)
            return true;
        if (__originalMethod.Name == "OnClearMapDrawingButtonPressed")
            adapter.Clear();
        else
            adapter.Toggle(__originalMethod.Name == "OnMapDrawingButtonPressed" ? DrawingMode.Drawing : DrawingMode.Erasing);
        return false;
    }
}

[HarmonyPatch(typeof(NMapDrawings), "GetDrawingStateForPlayer")]
internal static class JigsawResizeNativeDrawing
{
    private static void Postfix(NMapDrawings __instance) => JigsawDrawingTools.OnPlayerLayer(__instance);
}

[HarmonyPatch(typeof(NMouseModeMapDrawingInput), nameof(NMouseModeMapDrawingInput._Input))]
internal static class JigsawDrawingMouseCoordinates
{
    private static bool Prefix(NMouseModeMapDrawingInput __instance, NMapDrawings ____drawings, InputEvent inputEvent)
    {
        if (!JigsawDrawingTools.UsesLayer(____drawings) || !__instance.IsVisibleInTree())
            return true;
        if (JigsawDrawingTools.ShouldBlockMouseInput(____drawings, __instance))
        {
            if (____drawings.IsLocalDrawing())
                ____drawings.StopLineLocal();
            return false;
        }
        // Native mouse input uses Inverse(), which assumes an orthonormal basis.
        // Puzzle strokes need the full inverse of the scaled drawing layer.
        if (inputEvent is InputEventMouseButton { ButtonIndex: MouseButton.Left } button)
        {
            if (button.Pressed && !____drawings.IsLocalDrawing())
                ____drawings.BeginLineLocal(____drawings.GetGlobalTransformWithCanvas().AffineInverse() * button.Position, null);
            else if (!button.Pressed && ____drawings.IsLocalDrawing())
                ____drawings.StopLineLocal();
            return false;
        }
        if (inputEvent is InputEventMouseMotion motion && ____drawings.IsLocalDrawing())
        {
            ____drawings.UpdateCurrentLinePositionLocal(____drawings.GetGlobalTransformWithCanvas().AffineInverse() * motion.Position);
            return false;
        }
        return true;
    }
}

#if STS2_PUBLIC
[HarmonyPatch(typeof(NMapDrawings), "_ExitTree")]
internal static class JigsawKeepBorrowedDrawingSubscription
{
    private static bool Prefix(NMapDrawings __instance) => !JigsawDrawingTools.IsMoving(__instance);
}
#else
[HarmonyPatch(typeof(NMapShareButton), "CopyMapScreenshot")]
internal static class JigsawNativeMapShare
{
    private static void Prefix(NMapScreen ____mapScreen, out JigsawDrawingTools? __state)
    {
        __state = JigsawDrawingTools.For(____mapScreen);
        __state?.BeginShare();
    }
    private static void Postfix(ref Task __result, JigsawDrawingTools? __state)
    {
        if (__state != null)
            __result = Finish(__result, __state);
    }
    private static async Task Finish(Task original, JigsawDrawingTools adapter)
    {
        try
        { await original; }
        finally { adapter.EndShare(); }
    }
}
#endif

