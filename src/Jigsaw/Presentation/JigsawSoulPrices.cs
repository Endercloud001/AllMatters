using Godot;

namespace AllMatters.Jigsaw.Presentation;

public partial class JigsawScreen
{
    internal event Action<CanvasItem>? SoulPricesDrawn;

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
            return;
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
        SoulPricesDrawn?.Invoke(target);
        if (hint is not { } tag)
            return;
        var size = font.GetStringSize(description, fontSize: 16) + new Vector2(20, 12);
        var at = new Vector2(tag.GetCenter().X - size.X / 2, tag.Position.Y > size.Y + 6 ? tag.Position.Y - size.Y - 6 : tag.End.Y + 6);
        at.X = Math.Clamp(at.X, 0, Math.Max(0, canvas.Size.X - size.X));
        target.DrawRect(new Rect2(at, size), new Color("18131ff5"));
        target.DrawString(font, at + new Vector2(10, 6 + font.GetAscent(16)), description, fontSize: 16, modulate: Colors.White);
    }
}
