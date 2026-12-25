using Godot;
using MegaCrit.Sts2.Core.Localization;

namespace AllMatters.Jigsaw.Presentation;

internal static class JigsawShameMachineVisuals
{
    private static readonly Color Ink = new("241d2a");
    private static readonly Color Paper = new("fff1d2");
    private static readonly Vector2[] Gear = Enumerable.Range(0, 32).Select(vertex =>
    {
        float angle = vertex * Mathf.Tau / 32;
        float radius = vertex % 4 is 1 or 2 ? 1f : .77f;
        return new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
    }).ToArray();

    internal static Color Tint(JigsawShameMachine kind) => kind switch
    {
        JigsawShameMachine.Furnace => new(.82f, .46f, .20f),
        JigsawShameMachine.Traction => new(.26f, .58f, .52f),
        JigsawShameMachine.Archive => new(.44f, .36f, .66f),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    internal static string Tooltip(JigsawShameMachine kind)
    {
        var name = $"{JigsawShameMachines.Name(kind)}机房";
        var region = new LocString("modifiers", JigsawShameMachines.TitleKey(kind));
        return region.Exists() ? $"{name} · {region.GetFormattedText()}" : name;
    }

    internal static void Draw(CanvasItem canvas, Vector2 center, float cell, JigsawShameMachine kind, Font font)
    {
        var at = center + new Vector2(.48f, -.44f) * cell;
        canvas.DrawColoredPolygon(Gear.Select(point => at + point * (.40f * cell)).ToArray(), Ink);
        canvas.DrawColoredPolygon(Gear.Select(point => at + point * (.35f * cell)).ToArray(), Tint(kind));
        canvas.DrawCircle(at, .247f * cell, Ink, antialiased: true);

        string name = JigsawShameMachines.Name(kind);
        int size = Math.Max(7, (int)(.235f * cell));
        float width = font.GetStringSize(name, fontSize: size).X;
        float baseline = (font.GetAscent(size) - font.GetDescent(size)) / 2;
        canvas.DrawString(font, at + new Vector2(-width / 2, baseline), name, fontSize: size, modulate: Paper);
    }
}
