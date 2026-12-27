using Godot;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Nodes.HoverTips;

namespace AllMatters.Jigsaw.Presentation;

public partial class JigsawScreen
{
    internal event Action<CanvasItem>? SoulPricesDrawn;
    private readonly Dictionary<string, Control> soulGateTags = [];
    private static bool soulGateClosedLoaded, soulGateOpenLoaded, soulJarLoaded;
    private static Texture2D? soulGateClosed, soulGateOpen, soulJar;

    private static Texture2D? LoadCached(ref bool loaded, ref Texture2D? cache, string path)
    {
        if (loaded)
            return cache;
        loaded = true;
        try
        { cache = ResourceLoader.Exists(path) ? ResourceLoader.Load<Texture2D>(path) : null; }
        catch { cache = null; }
        return cache;
    }
    private static bool tagLoaded, dotLoaded, lockedDotLoaded, vipLoaded;
    private static Texture2D? tollTag, tollDot, lockedDot, vipTicket;
    private static Texture2D? LoadTollTag() => LoadCached(ref tagLoaded, ref tollTag, "res://images/map/toll_tag.png");
    private static Texture2D? LoadTollDot(bool affordable) => affordable
        ? LoadCached(ref dotLoaded, ref tollDot, "res://images/map/toll_path_dot.png")
        : LoadCached(ref lockedDotLoaded, ref lockedDot, "res://images/map/toll_path_dot_locked.png");
    private bool CanPassToll(JigsawSoulGate gate) => gate.Used || map.CanPayGate(gate);

    private static Texture2D? LoadSoulGateTexture(bool open) => open
        ? LoadCached(ref soulGateOpenLoaded, ref soulGateOpen, "res://Graveyard/images/map/paper/soul_gate_open.png")
        : LoadCached(ref soulGateClosedLoaded, ref soulGateClosed, "res://Graveyard/images/map/paper/soul_gate_closed.png");
    private static Texture2D? LoadSoulJar() => LoadCached(ref soulJarLoaded, ref soulJar,
        "res://Graveyard/images/atlases/relic_atlas.sprites/soul_jar.tres");

    internal static Rect2 SoulGateTextureBounds(Rect2 centerBounds, Texture2D texture, float cell)
    {
        float height = cell * 1.08f;
        float width = height * texture.GetWidth() / Math.Max(1f, texture.GetHeight());
        var center = centerBounds.GetCenter();
        return new Rect2(center - new Vector2(width, height) / 2, new Vector2(width, height));
    }

    private bool HoverTipsReady => MegaCrit.Sts2.Core.Nodes.NGame.Instance?.HoverTipsContainer is { } container &&
        GodotObject.IsInstanceValid(container);

    private void ClearSoulGateTags()
    {
        ClearVaultTip();
        foreach (var tag in soulGateTags.Values)
        {
            NHoverTipSet.Remove(tag);
            if (GodotObject.IsInstanceValid(tag))
                tag.QueueFree();
        }
        soulGateTags.Clear();
    }

    internal void SyncSoulGateTags()
    {
        if (!IsInsideTree() || !IsVisibleInTree() || !canvas.IsInsideTree())
        {
            ClearSoulGateTags();
            return;
        }
        var soulGates = map.SoulGates.Where(g => g.Kind == JigsawGateKind.VaultToll || IsGraveyardAct && g.Kind == JigsawGateKind.Soul).ToArray();
        if (soulGates.Length == 0 && map.Settlement != JigsawSettlement.Vault && !map.IsShameAct)
        {
            ClearSoulGateTags();
            return;
        }
        bool interactable = !drawingCapture && !Reading && drawingTools?.IsDrawing != true &&
            drawingTools?.IsSharing != true && drawingTools?.GraveyardFlags.FlagMode != true &&
            drawingTools?.IsOverToolbar(GetViewport().GetMousePosition()) != true &&
            !mapGesture.IsPanning && !IsBlockedByForegroundUi();
        var current = new HashSet<string>();
        var mouse = canvas.GetLocalMousePosition();
        bool vaultHover = interactable && !tutorialPaused && HoverTipsReady && new Rect2(Vector2.Zero, canvas.Size).HasPoint(mouse);
        bool onToll = false;
        foreach (var gate in soulGates)
        {
            string key = $"{gate.First}_{gate.Second}";
            if (gate.Kind == JigsawGateKind.VaultToll)
            {
                key = "VaultTollGate_" + key;
                current.Add(key);
                if (!soulGateTags.TryGetValue(key, out var marker))
                {
                    marker = new Control { Name = key, MouseFilter = MouseFilterEnum.Ignore };
                    canvas.AddChild(marker);
                    soulGateTags[key] = marker;
                }
                var bounds = SoulPriceBounds(gate);
                marker.Position = bounds.Position;
                marker.Size = bounds.Size;
                marker.Visible = interactable;
                if (vaultHover && !onToll && bounds.HasPoint(mouse))
                {
                    bool affordable = CanPassToll(gate);
                    ShowVaultTip(marker, $"{key}_{gate.Used}_{affordable}", () => TollTip(gate, affordable));
                    onToll = true;
                }
                continue;
            }
            current.Add(key);
            var texture = LoadSoulGateTexture(gate.Used);
            if (texture == null || !map.Nodes.Any(n => n.Id == gate.First) || !map.Nodes.Any(n => n.Id == gate.Second))
                continue;
            var box = SoulGateTextureBounds(SoulPriceBounds(gate), texture, Cell);
            if (!soulGateTags.TryGetValue(key, out var tag) || !GodotObject.IsInstanceValid(tag))
            {
                tag = new Control { Name = "GraveyardSoulGate_" + key, MouseFilter = Control.MouseFilterEnum.Pass };
                var captured = tag;
                tag.MouseEntered += () =>
                {
                    NHoverTipSet.Remove(captured);
                    if (!HoverTipsReady)
                        return;
                    var currentGate = map.SoulGates.FirstOrDefault(g => $"{g.First}_{g.Second}" == key);
                    if (currentGate == null)
                        return;
                    var text = new LocString("map", "GRAVEYARD_SOUL_GATE.price");
                    text.Add("Souls", 3m);
                    text.Add("Hp", 10m);
                    bool affordable = currentGate.Used || (map.SoulParty?.CanPay() ?? false);
                    var description = text.GetFormattedText() + "\n" + new LocString("map", currentGate.Used ? "GRAVEYARD_SOUL_GATE.used" : "GRAVEYARD_SOUL_GATE.once").GetFormattedText() + "\n" + new LocString("map", "GRAVEYARD_SOUL_GATE.revisit").GetFormattedText();
                    if (!currentGate.Used && !affordable)
                    { var locked = new LocString("map", "GRAVEYARD_SOUL_GATE.locked"); locked.Add("Souls", 3m); locked.Add("Hp", 10m); description += "\n" + locked.GetFormattedText(); }
                    if (!currentGate.Used && (map.SoulParty == null || map.SoulParty.GateKind != currentGate.Kind))
                        description += "\n当前幕支付方式不匹配，无法通过。";
                    NHoverTipSet.CreateAndShow(captured, new HoverTip(new LocString("map", "GRAVEYARD_SOUL_GATE.title"), description, LoadSoulJar()), (HoverTipAlignment)2);
                };
                tag.MouseExited += () => NHoverTipSet.Remove(captured);
                canvas.AddChild(tag);
                soulGateTags[key] = tag;
            }
            tag.Position = box.Position;
            tag.Size = box.Size;
            tag.Visible = interactable;
            if (!tag.Visible)
                NHoverTipSet.Remove(tag);
        }
        if (!onToll && !(map.IsShameAct ? TryShowShameTip(mouse, vaultHover) :
            vaultHover && map.Phase == JigsawPhase.Exploring && map.Settlement == JigsawSettlement.Vault && TryShowVaultMapTip(mouse)))
            ClearVaultTip();
        foreach (var (key, tag) in soulGateTags.ToArray())
            if (!current.Contains(key))
            { NHoverTipSet.Remove(tag); tag.QueueFree(); soulGateTags.Remove(key); }
    }

    private Rect2 SoulPriceBounds(JigsawSoulGate gate) => SoulPriceBounds(
        GridToCanvas(map.Nodes.Single(n => n.Id == gate.First).Center),
        GridToCanvas(map.Nodes.Single(n => n.Id == gate.Second).Center), Cell);
    private bool HitSoulPrice(Vector2 point) => map.SoulGates.Any(gate =>
    {
        if (IsGraveyardAct && gate.Kind == JigsawGateKind.Soul && LoadSoulGateTexture(gate.Used) is { } texture)
            return SoulGateTextureBounds(SoulPriceBounds(gate), texture, Cell).HasPoint(point);
        return SoulPriceBounds(gate).HasPoint(point);
    });
    internal static Rect2 SoulPriceBounds(Vector2 first, Vector2 second, float cell)
    {
        var size = new Vector2(1.1f, .78f) * cell;
        return new((first + second - size) / 2, size);
    }
    internal static (string[] Lines, string Description) DescribeGate(JigsawSoulGate gate, IJigsawSoulParty? party = null, bool checkMismatch = false)
    {
        (string[] Lines, string Description) result = gate.Kind switch
        {
            JigsawGateKind.VaultToll => gate.Used ? (new[] { "已开" }, "收费通路已开，通行免费") : (new[] { "20", "金币" }, "每人支付 20 金币，账本 +0.5。免费入口优先。"),
            _ => gate.Used ? (new[] { "已开" }, "灵魂门已开，通行免费") : (new[] { "3魂", "10血" }, "每人支付 3 灵魂和 10 生命，须有至少 11 生命。免费入口优先。")
        };
        if (checkMismatch && !gate.Used && (party == null || party.GateKind != gate.Kind))
            return (result.Lines, result.Description + "（当前幕支付方式不匹配，无法通过。）");
        return result;
    }

    private void DrawSoulPrices(CanvasItem target)
    {
        var mouse = canvas.GetLocalMousePosition();
        bool hover = !drawingCapture && !Reading && drawingTools?.IsDrawing != true && drawingTools?.IsSharing != true && drawingTools?.GraveyardFlags.FlagMode != true && drawingTools?.IsOverToolbar(GetViewport().GetMousePosition()) != true && !mapGesture.IsPanning && !IsBlockedByForegroundUi() && canvas.GetRect().HasPoint(canvas.Position + mouse);
        var font = canvas.GetThemeDefaultFont();
        float cell = Cell;
        int pixels = Math.Max(1, (int)(cell * .32f));
        Rect2? hint = null;
        string description = "";
        foreach (var gate in map.SoulGates)
        {
            var box = SoulPriceBounds(gate);
            bool active = hover && box.HasPoint(mouse);
            bool mismatched = !gate.Used && (map.SoulParty == null || map.SoulParty.GateKind != gate.Kind);
            var (lines, hintText) = DescribeGate(gate, map.SoulParty, true);
            bool affordable = gate.Kind == JigsawGateKind.VaultToll ? CanPassToll(gate) : gate.Used || (map.SoulParty?.CanPay() ?? false);
            if (IsGraveyardAct && gate.Kind == JigsawGateKind.Soul && LoadSoulGateTexture(gate.Used) is { } texture)
            { var textureBox = SoulGateTextureBounds(box, texture, cell); var tint = affordable ? Colors.White : new Color(.55f, .55f, .58f, .9f); target.DrawTextureRect(texture, textureBox, false, tint); continue; }
            if (gate.Kind == JigsawGateKind.VaultToll && LoadTollTag() is { } tag)
            {
                target.DrawTextureRect(tag, box, false, new Color(1, 1, 1, gate.Used ? .72f : 1));
                var priceColor = affordable ? new Color("ffe08a") : new Color("ff5a4e");
                float baseline = (box.Size.Y + font.GetAscent(pixels) - font.GetDescent(pixels)) / 2;
                target.DrawString(font, box.Position + new Vector2(0, baseline), lines[0], HorizontalAlignment.Center, box.Size.X, pixels, priceColor);
                continue;
            }
            var ink = gate.Used ? new Color("9edbc5") : mismatched || gate.Kind == JigsawGateKind.VaultToll && !affordable ? new Color("ff5a4e") : new Color("ffdb91");
            target.DrawRect(box, new Color("251e29"));
            target.DrawRect(box, active ? Colors.White : ink, false, Math.Max(1, cell * .035f));
            void Line(string text, float baseline) => target.DrawString(font, box.Position + new Vector2(0, baseline * cell), text, HorizontalAlignment.Center, box.Size.X, pixels, ink);
            if (lines.Length == 1)
                Line(lines[0], .5f);
            else
            { Line(lines[0], .33f); Line(lines[1], .68f); }
            if (active && (gate.Kind != JigsawGateKind.VaultToll || vaultTipOwner == null))
            { hint = box; description = hintText; }
        }
        SoulPricesDrawn?.Invoke(target);
        if (hint is not { } hintRect)
            return;
        var size = font.GetStringSize(description, fontSize: 16) + new Vector2(20, 12);
        var at = new Vector2(hintRect.GetCenter().X - size.X / 2, hintRect.Position.Y > size.Y + 6 ? hintRect.Position.Y - size.Y - 6 : hintRect.End.Y + 6);
        at.X = Math.Clamp(at.X, 0, Math.Max(0, canvas.Size.X - size.X));
        target.DrawRect(new Rect2(at, size), new Color("18131ff5"));
        target.DrawString(font, at + new Vector2(10, 6 + font.GetAscent(16)), description, fontSize: 16, modulate: Colors.White);
    }
}
