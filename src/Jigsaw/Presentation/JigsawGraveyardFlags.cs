using Godot;
using MegaCrit.Sts2.Core.ControllerInput;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Models;

namespace AllMatters.Jigsaw.Presentation;

/// <summary>
/// Graveyard route-flagging tool for jigsaw exploration.
/// Plans flag chains strictly along undirected JigsawRun.Edges with stable node-ID tie-breaking,
/// flips flags down when their nodes enter Completed, and isolates flagging/panning/exit input
/// from map voting and drawing strokes.
/// </summary>
internal sealed class JigsawGraveyardFlags
{
    private const string FlagToolPath = JigsawGraveyardPaperMap.PaperDir + "flag_tool.png";
    private const string FlagTexturePath = JigsawGraveyardPaperMap.PaperDir + "flag.png";
    private const string FlagFontPath = "res://themes/kreon_bold_shared.tres";
    private const float FallDuration = 0.25f;
    private const float PruneDuration = 0.30f;
    private const float PlantDuration = 0.70f;

    private static readonly Vector2 FlagPoleAnchor = new(25f, 216f);
    private static readonly Vector2 FlagClothCenter = new(64f, 52f);
    private static readonly Color ToolActive = new("57C4FFFF");
    private static readonly Color ToolIdle = new("FFFFFF80");
    private static readonly Color LightCore = new(1f, 0.95f, 0.78f, 1f);
    private static readonly Color LightMid = new(1f, 0.8f, 0.42f, 1f);
    private static readonly Color LightOuter = new(1f, 0.62f, 0.25f, 1f);
    private static readonly Color DimLight = new(0.62f, 0.22f, 0.18f, 1f);

    internal sealed record FlagRoute(
        int NodeId,
        int Order,
        int Number,
        int? ParentNodeId,
        bool Reachable,
        IReadOnlyList<int> Path);

    internal sealed record FlagSnapshot(
        int NodeId,
        int Order,
        bool Live,
        float PlantTime,
        float? FallTime);

    internal sealed record DrawnRouteSegment(Vector2 Start, Vector2 End, bool Reachable);

    internal sealed record DrawnFlag(int NodeId, Vector2 Foot, float ScaleY, bool Live, int Number, bool Flip);

    private sealed class FlagEntry
    {
        public required int NodeId { get; init; }
        public required int Order { get; init; }
        public required float PlantTime { get; init; }
        public float? FallTime { get; set; }
        public bool Live => FallTime == null;
    }

    private readonly List<FlagEntry> entries = [];
    private readonly List<FlagRoute> routes = [];
    private readonly List<DrawnRouteSegment> lastSegments = [];
    private readonly List<DrawnFlag> lastFlags = [];
    private readonly Func<string, Texture2D?> textureLoader;
    private readonly JigsawMapGesture gesture = new();

    private JigsawRun? activeMap;
    private ActModel? activeAct;
    private int nextOrder;
    private bool routesDirty = true;
    private HashSet<int> lastCompleted = [];
    private (int Id, JigsawRoom Room, GridPoint Center)[] lastNodes = [];
    private (int First, int Second)[] lastEdges = [];
    private bool flagMode;
    private bool hoveredTool;
    private bool flagTextureLoaded;
    private bool toolTextureLoaded;
    private Texture2D? flagTexture;
    private Texture2D? toolTexture;
    private Font? flagFont;
    private int? hoveredNodeId;

    internal bool Enabled => JigsawGraveyardPaperMap.IsGraveyardAct(activeAct);
    internal bool FlagMode => flagMode;
    internal bool IsPanning => gesture.IsPanning;
    internal bool HasActiveGesture => gesture.IsActive;
    internal int? HoveredNodeId => hoveredNodeId;
    internal IReadOnlyList<FlagRoute> CurrentRoutes => routes;
    internal IReadOnlyList<FlagSnapshot> Flags =>
        entries.Select(e => new FlagSnapshot(e.NodeId, e.Order, e.Live, e.PlantTime, e.FallTime)).ToArray();
    internal IReadOnlyList<DrawnRouteSegment> LastRouteSegments => lastSegments;
    internal IReadOnlyList<DrawnFlag> LastDrawnFlags => lastFlags;

    internal event Action? ModeChanged;

    internal JigsawGraveyardFlags(Func<string, Texture2D?>? textureLoader = null)
    {
        this.textureLoader = textureLoader ?? LoadMountedTexture;
    }

    internal static bool IsGraveyardAct(ActModel? act) => JigsawGraveyardPaperMap.IsGraveyardAct(act);

    internal static Dictionary<int, int[]> ComputeUndirectedShortestPaths(
        IReadOnlyList<JigsawNode> nodes,
        IReadOnlyList<JigsawEdge> edges,
        IReadOnlyCollection<int> sources)
    {
        var nodeIds = new HashSet<int>(nodes.Count);
        foreach (var node in nodes)
            nodeIds.Add(node.Id);

        var adjacency = BuildSortedAdjacency(nodeIds, edges);
        var result = new Dictionary<int, int[]>();
        var parent = new Dictionary<int, int>();
        var queue = new Queue<int>();

        foreach (int source in sources.Distinct().Order())
        {
            if (!nodeIds.Contains(source) || parent.ContainsKey(source))
                continue;
            parent[source] = source;
            queue.Enqueue(source);
        }

        while (queue.TryDequeue(out int current))
        {
            result[current] = ReconstructPath(current, parent);
            if (!adjacency.TryGetValue(current, out var neighbors))
                continue;
            foreach (int next in neighbors)
            {
                if (parent.ContainsKey(next))
                    continue;
                parent[next] = current;
                queue.Enqueue(next);
            }
        }

        return result;
    }

    private static Dictionary<int, int[]> BuildSortedAdjacency(HashSet<int> nodeIds, IReadOnlyList<JigsawEdge> edges)
    {
        var sets = new Dictionary<int, SortedSet<int>>();
        foreach (var edge in edges)
        {
            if (edge.First == edge.Second || !nodeIds.Contains(edge.First) || !nodeIds.Contains(edge.Second))
                continue;
            if (!sets.TryGetValue(edge.First, out var firstNeighbors))
                sets[edge.First] = firstNeighbors = [];
            firstNeighbors.Add(edge.Second);

            if (!sets.TryGetValue(edge.Second, out var secondNeighbors))
                sets[edge.Second] = secondNeighbors = [];
            secondNeighbors.Add(edge.First);
        }

        var result = new Dictionary<int, int[]>(sets.Count);
        foreach (var (nodeId, neighbors) in sets)
            result[nodeId] = neighbors.ToArray();
        return result;
    }

    private static int[] ReconstructPath(int target, Dictionary<int, int> parent)
    {
        var path = new List<int>();
        int current = target;
        while (true)
        {
            path.Add(current);
            int prev = parent[current];
            if (prev == current)
                break;
            current = prev;
        }
        path.Reverse();
        return path.ToArray();
    }

    internal static IReadOnlyList<FlagRoute> PlanRoutes(
        IReadOnlyList<JigsawNode> nodes,
        IReadOnlyList<JigsawEdge> edges,
        IReadOnlyCollection<int> completed,
        IReadOnlyList<FlagSnapshot> flags)
    {
        if (flags.Count == 0 || nodes.Count == 0)
            return [];

        var nodeIds = new HashSet<int>(nodes.Count);
        foreach (var node in nodes)
            nodeIds.Add(node.Id);
        var completedSet = completed.Where(nodeIds.Contains).ToHashSet();

        var live = flags
            .Where(f => f.Live && nodeIds.Contains(f.NodeId) && !completedSet.Contains(f.NodeId))
            .GroupBy(f => f.NodeId)
            .Select(g => g.OrderBy(f => f.Order).First())
            .ToArray();
        if (live.Length == 0)
            return [];

        var fromCompleted = ComputeUndirectedShortestPaths(nodes, edges, completedSet);
        var ordered = live
            .OrderBy(f => fromCompleted.TryGetValue(f.NodeId, out var path) ? path.Length - 1 : int.MaxValue)
            .ThenBy(f => f.NodeId)
            .ToArray();

        var fromFlag = new Dictionary<int, Dictionary<int, int[]>>(ordered.Length);
        var planned = new List<FlagRoute>(ordered.Length);

        foreach (var flag in ordered)
        {
            if (!fromCompleted.TryGetValue(flag.NodeId, out var completedPath))
            {
                planned.Add(new FlagRoute(flag.NodeId, flag.Order, 1, null, false, []));
                continue;
            }

            int completedDistance = completedPath.Length - 1;
            FlagRoute? bestParent = null;
            int[]? bestPath = null;
            int bestDistance = completedDistance;

            foreach (var prior in planned)
            {
                if (!prior.Reachable)
                    continue;
                if (!fromFlag.TryGetValue(prior.NodeId, out var pathsFromPrior))
                    fromFlag[prior.NodeId] = pathsFromPrior = ComputeUndirectedShortestPaths(nodes, edges, [prior.NodeId]);
                if (!pathsFromPrior.TryGetValue(flag.NodeId, out var candidate))
                    continue;
                int dist = candidate.Length - 1;
                if (dist < bestDistance || (dist == bestDistance && bestParent != null && prior.NodeId < bestParent.NodeId))
                {
                    bestDistance = dist;
                    bestParent = prior;
                    bestPath = candidate;
                }
            }

            if (bestParent != null && bestPath != null)
                planned.Add(new FlagRoute(flag.NodeId, flag.Order, bestParent.Number + 1, bestParent.NodeId, true, bestPath));
            else
                planned.Add(new FlagRoute(flag.NodeId, flag.Order, 1, null, true, completedPath));
        }

        return planned;
    }

    internal static float ComputeFallScale(FlagSnapshot flag, float now)
    {
        if (flag.Live || flag.FallTime is not float fallTime)
            return 1f;
        return Math.Max(0f, 1f - (now - fallTime) / FallDuration);
    }

    internal static float ComputePlantScale(FlagSnapshot flag, float now)
    {
        if (!flag.Live)
            return ComputeFallScale(flag, now);
        float t = Math.Clamp((now - flag.PlantTime) / PlantDuration, 0f, 1f);
        return Math.Clamp(1f - MathF.Exp(-6.5f * t) * MathF.Cos(9.5f * t), 0f, 1.3f);
    }

    internal void SetMode(bool on)
    {
        bool target = on && Enabled;
        if (!target)
        {
            CancelGesture();
            hoveredNodeId = null;
        }
        if (flagMode == target)
            return;
        flagMode = target;
        ModeChanged?.Invoke();
    }

    internal void ToggleMode() => SetMode(!flagMode);

    internal void SetToolHovered(bool hovered)
    {
        hoveredTool = hovered;
    }

    internal void CancelGesture() => gesture.Reset();

    internal void ResetAll()
    {
        entries.Clear();
        routes.Clear();
        lastSegments.Clear();
        lastFlags.Clear();
        lastCompleted.Clear();
        lastNodes = [];
        lastEdges = [];
        routesDirty = true;
        hoveredNodeId = null;
        SetMode(false);
    }

    internal void Clear(float now)
    {
        bool changed = false;
        foreach (var entry in entries)
        {
            if (entry.Live)
            {
                entry.FallTime = now;
                changed = true;
            }
        }
        if (changed)
            routesDirty = true;
    }

    internal void SyncMap(JigsawRun? map, ActModel? act, float now)
    {
        bool actChanged = !ReferenceEquals(activeAct, act);
        bool mapChanged = !ReferenceEquals(activeMap, map);
        activeAct = act;
        activeMap = map;

        if (!Enabled || map == null || map.Phase != JigsawPhase.Exploring)
        {
            if (entries.Count > 0 || flagMode || routes.Count > 0)
                ResetAll();
            else if (actChanged || mapChanged)
            {
                lastCompleted.Clear();
                lastNodes = [];
                lastEdges = [];
                routesDirty = true;
            }
            return;
        }

        if (mapChanged || actChanged)
        {
            entries.Clear();
            routes.Clear();
            lastSegments.Clear();
            lastFlags.Clear();
            lastCompleted.Clear();
            lastNodes = [];
            lastEdges = [];
            routesDirty = true;
            CancelGesture();
            hoveredNodeId = null;
            if (actChanged && !Enabled)
                SetMode(false);
        }

        var nodes = map.Nodes;
        var edges = map.Edges;
        var nodeIds = new HashSet<int>(nodes.Count);
        foreach (var node in nodes)
            nodeIds.Add(node.Id);
        var completedSet = map.Completed.ToHashSet();

        foreach (var entry in entries)
        {
            if (entry.Live && (completedSet.Contains(entry.NodeId) || !nodeIds.Contains(entry.NodeId)))
            {
                entry.FallTime = now;
                routesDirty = true;
            }
        }

        for (int i = entries.Count - 1; i >= 0; i--)
        {
            if (!entries[i].Live && entries[i].FallTime is float fallTime && now - fallTime > PruneDuration)
                entries.RemoveAt(i);
        }

        bool completedChanged = !completedSet.SetEquals(lastCompleted);
        bool topologyChanged = !NodesMatch(nodes, lastNodes) || !EdgesMatch(edges, lastEdges);
        if (routesDirty || completedChanged || topologyChanged)
        {
            routesDirty = false;
            lastCompleted = completedSet;
            lastNodes = SnapshotNodes(nodes);
            lastEdges = SnapshotEdges(edges);
            routes.Clear();
            routes.AddRange(PlanRoutes(nodes, edges, completedSet, Flags));
        }
    }

    internal bool ToggleFlag(int nodeId, JigsawRun map, float now)
    {
        if (!Enabled || map.Phase != JigsawPhase.Exploring)
            return false;
        if (!map.Nodes.Any(n => n.Id == nodeId))
            return false;

        var existing = entries.Find(e => e.Live && e.NodeId == nodeId);
        if (existing != null)
        {
            existing.FallTime = now;
            routesDirty = true;
            SyncMap(map, activeAct, now);
            return true;
        }

        if (map.Completed.Contains(nodeId))
            return false;

        entries.Add(new FlagEntry
        {
            NodeId = nodeId,
            Order = nextOrder++,
            PlantTime = now
        });
        routesDirty = true;
        SyncMap(map, activeAct, now);
        return true;
    }

    internal bool TryConsumeInput(
        InputEvent ev,
        JigsawScreen screen,
        JigsawDrawingTools tools,
        JigsawRun map,
        float now)
    {
        if (!flagMode)
            return false;
        if (!Enabled || map.Phase != JigsawPhase.Exploring)
        {
            SetMode(false);
            return false;
        }
        if (screen.IsHelpOpen || screen.IsReading)
        {
            CancelGesture();
            return false;
        }

        if (ev is InputEventKey { Pressed: true, Keycode: Key.Escape } or InputEventKey { Pressed: true, PhysicalKeycode: Key.Escape } ||
            ev.IsActionPressed(MegaInput.cancel) || ev.IsActionPressed(MegaInput.pauseAndBack) || ev.IsActionPressed(MegaInput.viewMap))
        {
            SetMode(false);
            return true;
        }

        if (ev.IsActionPressed(MegaInput.select))
        {
            if (screen.FocusedNodeId is int focusedId)
                ToggleFlag(focusedId, map, now);
            return true;
        }

        if (ev is InputEventMouseButton mouse)
        {
            if (mouse.ButtonIndex is MouseButton.Middle or MouseButton.WheelUp or MouseButton.WheelDown)
                return false;

            bool overToolbar = tools.IsOverToolbar(mouse.Position);
            if (mouse.ButtonIndex == MouseButton.Right)
            {
                if (mouse.Pressed)
                    SetMode(false);
                return true;
            }

            if (mouse.ButtonIndex == MouseButton.Left)
            {
                if (overToolbar && !gesture.IsActive)
                    return false;

                bool inMap = screen.IsInMapCanvas(mouse.Position);
                if (mouse.Pressed)
                {
                    if (!inMap || overToolbar)
                    {
                        CancelGesture();
                        return false;
                    }
                    gesture.BeginPress(mouse.Position, screen.HitNodeAtScreen(mouse.Position));
                    return true;
                }

                // Release: toggle only if still pending on the same node inside map bounds and not over toolbar.
                if (gesture.EndRelease(mouse.Position, inMap && !overToolbar, screen.HitNodeAtScreen(mouse.Position), out var toggleNodeId) &&
                    toggleNodeId is int nodeId)
                {
                    ToggleFlag(nodeId, map, now);
                }
                return true;
            }

            return false;
        }

        if (ev is InputEventMouseMotion motion)
        {
            hoveredNodeId = screen.IsInMapCanvas(motion.Position) && !tools.IsOverToolbar(motion.Position)
                ? screen.HitNodeAtScreen(motion.Position)
                : null;

            if (!gesture.IsActive)
                return false;

            if (gesture.UpdateMotion(motion.Position, out var delta))
            {
                screen.PanBy(delta);
                return true;
            }
            return false;
        }

        return false;
    }

    internal Button CreateToolButton(Control parent)
    {
        var button = new Button
        {
            Name = "GraveyardFlagButton",
            FocusMode = Control.FocusModeEnum.None,
            MouseFilter = Control.MouseFilterEnum.Stop,
            TooltipText = LocManager.Instance.Language == "zhs"
                ? "路线插旗：左键在房间插旗，右键或 Esc 退出"
                : "Route flags: Left-click a room to flag, Right-click or Esc to exit",
            Visible = false
        };
        foreach (var state in new[] { "normal", "hover", "pressed", "focus", "disabled" })
            button.AddThemeStyleboxOverride(state, new StyleBoxEmpty());

        var icon = new TextureRect
        {
            Name = "Icon",
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            SelfModulate = ToolIdle
        };
        button.AddChild(icon);
        icon.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        button.MouseEntered += () =>
        {
            SetToolHovered(true);
            RefreshToolIcon(button);
            try
            {
                NHoverTipSet.Remove(button);
                NHoverTipSet.CreateAndShow(button, new HoverTip(
                    new LocString("map", "GRAVEYARD_FLAG_TOOL.title"),
                    new LocString("map", "GRAVEYARD_FLAG_TOOL.description").GetFormattedText()),
                    (HoverTipAlignment)1);
            }
            catch { }
        };
        button.MouseExited += () =>
        {
            SetToolHovered(false);
            RefreshToolIcon(button);
            NHoverTipSet.Remove(button);
        };
        button.Pressed += () =>
        {
            ToggleMode();
            RefreshToolIcon(button);
        };
        ModeChanged += () =>
        {
            if (GodotObject.IsInstanceValid(button))
                RefreshToolIcon(button);
        };

        parent.AddChild(button);
        return button;
    }

    internal void RefreshToolIcon(Button button)
    {
        var icon = button.GetNodeOrNull<TextureRect>("Icon");
        if (icon == null)
            return;
        if (!toolTextureLoaded)
        {
            toolTextureLoaded = true;
            toolTexture = textureLoader(FlagToolPath);
        }
        if (toolTexture != null)
        {
            icon.Texture = toolTexture;
            button.Text = "";
        }
        else
        {
            icon.Texture = null;
            button.Text = "⚑";
        }
        var color = flagMode || hoveredTool ? ToolActive : ToolIdle;
        icon.SelfModulate = color;
        button.AddThemeColorOverride("font_color", color);
        button.AddThemeColorOverride("font_hover_color", ToolActive);
        button.AddThemeColorOverride("font_pressed_color", ToolActive);
    }

    internal void DrawRoutes(
        CanvasItem target,
        IReadOnlyList<JigsawNode> nodes,
        Func<GridPoint, Vector2> gridToCanvas,
        float cell,
        float now)
    {
        lastSegments.Clear();
        if (!Enabled || routes.Count == 0)
            return;

        var byId = new Dictionary<int, JigsawNode>(nodes.Count);
        foreach (var node in nodes)
            byId[node.Id] = node;

        float scale = Math.Max(0.25f, cell / 54f);
        foreach (var route in routes)
        {
            if (!route.Reachable || route.Path.Count < 2)
                continue;

            var points = new Vector2[route.Path.Count];
            bool valid = true;
            for (int i = 0; i < route.Path.Count; i++)
            {
                if (!byId.TryGetValue(route.Path[i], out var node))
                {
                    valid = false;
                    break;
                }
                points[i] = gridToCanvas(node.Center);
            }
            if (!valid)
                continue;

            for (int i = 1; i < points.Length; i++)
                lastSegments.Add(new DrawnRouteSegment(points[i - 1], points[i], true));

            float pulse = 0.72f + 0.28f * MathF.Sin(now * 3.0f + route.Order);
            var outer = LightOuter;
            outer.A = 0.20f * pulse;
            var mid = LightMid;
            mid.A = 0.48f * pulse;
            var core = LightCore;
            core.A = 0.92f * pulse;

            target.DrawPolyline(points, outer, 20f * scale, true);
            target.DrawPolyline(points, mid, 8f * scale, true);
            target.DrawPolyline(points, core, 2.8f * scale, true);
        }
    }

    internal void DrawFlags(
        CanvasItem target,
        IReadOnlyList<JigsawNode> nodes,
        IReadOnlyCollection<int> completed,
        Func<GridPoint, Vector2> gridToCanvas,
        float cell,
        float now,
        IReadOnlyList<JigsawGraveyardPaperMap.SignInstance>? signs = null)
    {
        lastFlags.Clear();
        if (!Enabled)
            return;

        if (entries.Count == 0 && !(flagMode && hoveredNodeId != null))
            return;

        if (!flagTextureLoaded)
        {
            flagTextureLoaded = true;
            flagTexture = textureLoader(FlagTexturePath);
        }
        flagFont ??= LoadFlagFont();

        var byId = new Dictionary<int, JigsawNode>(nodes.Count);
        foreach (var node in nodes)
            byId[node.Id] = node;
        var numbers = routes.ToDictionary(r => r.NodeId, r => r.Number);
        var completedSet = completed as HashSet<int> ?? completed.ToHashSet();

        var items = new List<(Vector2 Foot, int NodeId, FlagSnapshot? Snapshot, int Number, bool Flip)>(entries.Count + 1);
        foreach (var entry in entries)
        {
            if (!byId.TryGetValue(entry.NodeId, out var node))
                continue;
            var foot = FlagFoot(node, gridToCanvas(node.Center), cell, signs, out bool flip);
            var snapshot = new FlagSnapshot(entry.NodeId, entry.Order, entry.Live, entry.PlantTime, entry.FallTime);
            int number = entry.Live && numbers.TryGetValue(entry.NodeId, out int n) ? n : 0;
            items.Add((foot, entry.NodeId, snapshot, number, flip));
        }

        if (flagMode && hoveredNodeId is int hoverId && !completedSet.Contains(hoverId) &&
            !entries.Any(e => e.Live && e.NodeId == hoverId) && byId.TryGetValue(hoverId, out var hoverNode))
        {
            var foot = FlagFoot(hoverNode, gridToCanvas(hoverNode.Center), cell, signs, out bool flip);
            items.Add((foot, hoverId, null, 0, flip));
        }

        items.Sort((a, b) => a.Foot.Y.CompareTo(b.Foot.Y));
        float flagHeight = cell * 1.35f;

        foreach (var item in items)
        {
            float scaleY = 1f;
            float angle = 0f;
            float alpha = 1f;
            bool live = true;

            if (item.Snapshot is { } snap)
            {
                live = snap.Live;
                if (live)
                {
                    float t = Math.Clamp((now - snap.PlantTime) / PlantDuration, 0f, 1f);
                    scaleY = ComputePlantScale(snap, now);
                    angle = t < 1f
                        ? MathF.Sin(13f * t) * MathF.Exp(-5.5f * t) * 0.12f
                        : MathF.Sin(now * 1.7f + snap.Order) * 0.012f;
                }
                else
                {
                    scaleY = ComputeFallScale(snap, now);
                    float fallProgress = 1f - scaleY;
                    angle = (item.Flip ? -1f : 1f) * fallProgress * 1.25f;
                }
            }
            else
            {
                alpha = 0.5f;
            }

            if (scaleY <= 0.01f)
                continue;

            lastFlags.Add(new DrawnFlag(item.NodeId, item.Foot, scaleY, live, item.Number, item.Flip));

            if (flagTexture != null)
            {
                float texScale = flagHeight / Math.Max(1f, flagTexture.GetHeight());
                var rect = new Rect2(-FlagPoleAnchor.X, -FlagPoleAnchor.Y, flagTexture.GetWidth(), flagTexture.GetHeight());
                target.DrawSetTransform(item.Foot, angle, new Vector2(texScale * (item.Flip ? -1f : 1f), texScale * scaleY));
                target.DrawTextureRect(flagTexture, rect, false, new Color(1f, 1f, 1f, alpha));

                if (item.Number > 0 && flagFont != null && scaleY > 0.6f)
                {
                    target.DrawSetTransform(item.Foot, angle, new Vector2(texScale, texScale * scaleY));
                    var labelPos = new Vector2((FlagClothCenter.X - FlagPoleAnchor.X) * (item.Flip ? -1f : 1f), FlagClothCenter.Y - FlagPoleAnchor.Y);
                    float ascent = flagFont.GetAscent(46);
                    float descent = flagFont.GetDescent(46);
                    var pos = labelPos + new Vector2(-40f, (ascent - descent) * 0.5f);
                    string text = item.Number.ToString();
                    target.DrawStringOutline(flagFont, pos, text, HorizontalAlignment.Center, 80f, 46, 11, new Color(0.3f, 0.07f, 0.05f, 0.9f * scaleY));
                    target.DrawString(flagFont, pos, text, HorizontalAlignment.Center, 80f, 46, new Color(1f, 0.94f, 0.82f, scaleY));
                }
            }
            else
            {
                // Vector fallback when Graveyard.pck flag.png is not mounted.
                float dir = item.Flip ? -1f : 1f;
                float drawH = flagHeight * scaleY;
                float clothW = cell * 0.58f * dir;
                float clothH = drawH * 0.42f;
                target.DrawSetTransform(item.Foot, angle);
                target.DrawLine(Vector2.Zero, new Vector2(0f, -drawH), new Color(0.28f, 0.22f, 0.18f, alpha), Math.Max(2f, cell * 0.06f));
                Vector2[] cloth =
                [
                    new(0f, -drawH),
                    new(clothW, -drawH + clothH * 0.45f),
                    new(0f, -drawH + clothH)
                ];
                var fill = live ? new Color(0.86f, 0.24f, 0.2f, alpha) : DimLight;
                fill.A = alpha;
                target.DrawColoredPolygon(cloth, fill);
                if (item.Number > 0 && flagFont != null && scaleY > 0.6f)
                {
                    int fontSize = Math.Max(10, (int)(cell * 0.34f));
                    target.DrawString(flagFont, new Vector2(clothW * 0.32f - cell * 0.15f, -drawH + clothH * 0.65f), item.Number.ToString(), HorizontalAlignment.Center, cell * 0.3f, fontSize, new Color(1f, 0.95f, 0.82f, alpha));
                }
            }
        }
        target.DrawSetTransform(Vector2.Zero);
    }

    internal static Vector2 FlagFoot(
        JigsawNode node,
        Vector2 center,
        float cell,
        IReadOnlyList<JigsawGraveyardPaperMap.SignInstance>? signs,
        out bool flip)
    {
        float side = 1f;
        if (signs != null)
        {
            foreach (var sign in signs)
            {
                if (sign.NodeId == node.Id)
                {
                    side = sign.Side > 0f ? -1f : 1f;
                    break;
                }
            }
        }
        float offsetX = node.Room is JigsawRoom.Boss or JigsawRoom.SecondBoss
            ? 1.15f
            : node.Room == JigsawRoom.Ancient
                ? 0.85f
                : 0.48f;
        flip = side < 0f;
        return center + new Vector2(side * offsetX * cell, 0.15f * cell);
    }

    private static (int Id, JigsawRoom Room, GridPoint Center)[] SnapshotNodes(IReadOnlyList<JigsawNode> nodes)
    {
        var snapshot = new (int Id, JigsawRoom Room, GridPoint Center)[nodes.Count];
        for (int i = 0; i < nodes.Count; i++)
            snapshot[i] = (nodes[i].Id, nodes[i].Room, nodes[i].Center);
        return snapshot;
    }

    private static bool NodesMatch(IReadOnlyList<JigsawNode> nodes, (int Id, JigsawRoom Room, GridPoint Center)[] snapshot)
    {
        if (nodes.Count != snapshot.Length)
            return false;
        for (int i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].Id != snapshot[i].Id || nodes[i].Room != snapshot[i].Room || nodes[i].Center != snapshot[i].Center)
                return false;
        }
        return true;
    }

    private static (int First, int Second)[] SnapshotEdges(IReadOnlyList<JigsawEdge> edges)
    {
        var snapshot = new (int First, int Second)[edges.Count];
        for (int i = 0; i < edges.Count; i++)
            snapshot[i] = (edges[i].First, edges[i].Second);
        return snapshot;
    }

    private static bool EdgesMatch(IReadOnlyList<JigsawEdge> edges, (int First, int Second)[] snapshot)
    {
        if (edges.Count != snapshot.Length)
            return false;
        for (int i = 0; i < edges.Count; i++)
        {
            if (edges[i].First != snapshot[i].First || edges[i].Second != snapshot[i].Second)
                return false;
        }
        return true;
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

    private static Font? LoadFlagFont()
    {
        try
        {
            return ResourceLoader.Exists(FlagFontPath)
                ? ResourceLoader.Load<Font>(FlagFontPath)
                : ThemeDB.FallbackFont;
        }
        catch
        {
            return ThemeDB.FallbackFont;
        }
    }
}
