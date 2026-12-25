using Godot;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Nodes.HoverTips;

namespace AllMatters.Jigsaw.Presentation;

public partial class JigsawScreen
{
    internal event Action<CanvasItem>? SoulPricesDrawn;
    private readonly Dictionary<string, Control> soulGateTags = [];

    private static Texture2D? LoadSoulGateTexture(bool open)
    {
        var path = open
            ? "res://Graveyard/images/map/paper/soul_gate_open.png"
            : "res://Graveyard/images/map/paper/soul_gate_closed.png";
        try
        { return ResourceLoader.Exists(path) ? ResourceLoader.Load<Texture2D>(path) : null; }
        catch { return null; }
    }

    private static Texture2D? LoadSoulJar()
    {
        const string path = "res://Graveyard/images/atlases/relic_atlas.sprites/soul_jar.tres";
        try
        { return ResourceLoader.Exists(path) ? ResourceLoader.Load<Texture2D>(path) : null; }
        catch { return null; }
    }

    private static Rect2 SoulGateTextureBounds(Rect2 centerBounds, Texture2D texture, float cell)
    {
        float height = cell * 1.35f;
        float width = height * texture.GetWidth() / Math.Max(1f, texture.GetHeight());
        var center = centerBounds.GetCenter();
        return new Rect2(center - new Vector2(width, height) / 2, new Vector2(width, height));
    }

    private void SyncSoulGateTag(JigsawSoulGate gate, Rect2 box)
    {
        string key = $"{gate.First}_{gate.Second}";
        if (!soulGateTags.TryGetValue(key, out var tag) || !GodotObject.IsInstanceValid(tag))
        {
            tag = new Control { Name = "GraveyardSoulGate_" + key, MouseFilter = Control.MouseFilterEnum.Pass };
            tag.MouseEntered += () =>
            {
                try
                {
                    NHoverTipSet.Remove(tag);
                    var text = new LocString("map", "GRAVEYARD_SOUL_GATE.price");
                    text.Add("Souls", 3m);
                    text.Add("Hp", 10m);
                    var current = map.SoulGates.FirstOrDefault(g => $"{g.First}_{g.Second}" == key);
                    if (current == null)
                        return;
                    bool affordable = current.Used || (map.SoulParty?.CanPay() ?? false);
                    var description = text.GetFormattedText() + "\n" +
                        new LocString("map", current.Used ? "GRAVEYARD_SOUL_GATE.used" : "GRAVEYARD_SOUL_GATE.once").GetFormattedText() + "\n" +
                        new LocString("map", "GRAVEYARD_SOUL_GATE.revisit").GetFormattedText();
                    if (!current.Used && !affordable)
                    {
                        var locked = new LocString("map", "GRAVEYARD_SOUL_GATE.locked");
                        locked.Add("Souls", 3m);
                        locked.Add("Hp", 10m);
                        description += "\n" + locked.GetFormattedText();
                    }
                    NHoverTipSet.CreateAndShow(tag, new HoverTip(
                        new LocString("map", "GRAVEYARD_SOUL_GATE.title"), description, LoadSoulJar()),
                        (HoverTipAlignment)2);
                }
                catch { }
            };
            tag.MouseExited += () => NHoverTipSet.Remove(tag);
            canvas.AddChild(tag);
            soulGateTags[key] = tag;
        }
        tag.Position = box.Position;
        tag.Size = box.Size;
        tag.Visible = !drawingCapture && !Reading && drawingTools?.IsDrawing != true &&
            drawingTools?.IsSharing != true && drawingTools?.GraveyardFlags.FlagMode != true &&
            !mapGesture.IsPanning && !IsBlockedByForegroundUi();
        if (!tag.Visible)
            NHoverTipSet.Remove(tag);
    }

    private Rect2 SoulPriceBounds(JigsawSoulGate gate) => SoulPriceBounds(
        GridToCanvas(map.Nodes.Single(n => n.Id == gate.First).Center),
        GridToCanvas(map.Nodes.Single(n => n.Id == gate.Second).Center), Cell);

    private bool HitSoulPrice(Vector2 point) => map.SoulGates.Any(gate => SoulPriceBounds(gate).HasPoint(point));

    internal static Rect2 SoulPriceBounds(Vector2 first, Vector2 second, float cell)
    {
        var size = new Vector2(1.1f, .78f) * cell;
        return new((first + second - size) / 2, size);
    }

    internal static (string[] Lines, string Description) DescribeGate(JigsawSoulGate gate, IJigsawSoulParty? party = null, bool checkMismatch = false)
    {
        (string[] Lines, string Description) result = gate.Kind switch
        {
            JigsawGateKind.VaultToll => gate.Used
                ? (new[] { "已开" }, "收费通路已开，通行免费")
                : (new[] { "20", "金币" }, "每人支付 20 金币，账本 +0.5。免费入口优先。"),
            _ => gate.Used
                ? (new[] { "已开" }, "灵魂门已开，通行免费")
                : (new[] { "3魂", "10血" }, "每人支付 3 灵魂和 10 生命，须有至少 11 生命。免费入口优先。")
        };
        if (checkMismatch && !gate.Used && (party == null || party.GateKind != gate.Kind))
            return (result.Lines, result.Description + "（当前幕支付方式不匹配，无法通过。）");
        return result;
    }

    private void DrawSoulPrices(CanvasItem target)
    {
        if (map.SoulGates.Count == 0)
        {
            foreach (var tag in soulGateTags.Values)
            {
                NHoverTipSet.Remove(tag);
                tag.QueueFree();
            }
            soulGateTags.Clear();
            return;
        }
        var mouse = canvas.GetLocalMousePosition();
        bool hover = !drawingCapture && !Reading && drawingTools?.IsDrawing != true &&
            drawingTools?.IsSharing != true && drawingTools?.GraveyardFlags.FlagMode != true &&
            drawingTools?.IsOverToolbar(GetViewport().GetMousePosition()) != true &&
            !mapGesture.IsPanning && !IsBlockedByForegroundUi() && canvas.GetRect().HasPoint(canvas.Position + mouse);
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
            var (lines, hintText) = DescribeGate(gate, map.SoulParty, checkMismatch: true);
            bool affordable = gate.Used || (map.SoulParty?.CanPay() ?? false);
            if (gate.Kind == JigsawGateKind.Soul)
            {
                var texture = LoadSoulGateTexture(gate.Used);
                if (texture != null)
                {
                    var textureBox = SoulGateTextureBounds(box, texture, cell);
                    SyncSoulGateTag(gate, textureBox);
                    var tint = affordable ? Colors.White : new Color(0.55f, 0.55f, 0.58f, 0.9f);
                    target.DrawTextureRect(texture, textureBox, false, tint);
                    continue;
                }
            }
            var ink = gate.Used
                ? new Color("9edbc5")
                : mismatched || gate.Kind == JigsawGateKind.VaultToll && !map.SoulParty!.CanPay()
                    ? new Color("ff5a4e")
                    : new Color("ffdb91");
            target.DrawRect(box, new Color("251e29"));
            target.DrawRect(box, active ? Colors.White : ink, false, Math.Max(1, cell * .035f));
            void Line(string text, float baseline) => target.DrawString(font, box.Position + new Vector2(0, baseline * cell),
                text, HorizontalAlignment.Center, box.Size.X, pixels, ink);
            if (lines.Length == 1)
                Line(lines[0], .5f);
            else
            {
                Line(lines[0], .33f);
                Line(lines[1], .68f);
            }
            if (active)
            {
                hint = box;
                description = hintText;
            }
        }
        foreach (var (key, tag) in soulGateTags.ToArray())
        {
            if (!map.SoulGates.Any(g => $"{g.First}_{g.Second}" == key))
            {
                NHoverTipSet.Remove(tag);
                tag.QueueFree();
                soulGateTags.Remove(key);
            }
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
