using Godot;
using MegaCrit.Sts2.Core.Localization;

namespace AllMatters.Jigsaw.Presentation;

internal static class JigsawShameMachineVisuals
{
    internal const string GearTexturePath = "res://TheShame/images/stage/clock/gear_0.png";
    private static readonly Color Shadow = new(0.12f, 0.1f, 0.1f, 0.45f);
    private static bool gearLoaded;
    private static Texture2D? gearTexture;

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

    private static Texture2D? GearTexture()
    {
        if (gearLoaded)
            return gearTexture;
        gearLoaded = true;
        try
        {
            if (ResourceLoader.Exists(GearTexturePath))
                gearTexture = ResourceLoader.Load<Texture2D>(GearTexturePath);
        }
        catch
        {
            gearTexture = null;
        }
        return gearTexture;
    }

    internal static Texture2D? GearTextureForIcon => GearTexture();

    internal static void Draw(CanvasItem canvas, Vector2 center, float cell, JigsawShameMachine kind, Font font)
    {
        _ = font;
        var at = center;
        var tint = Tint(kind);
        if (GearTexture() is { } texture)
        {
            float side = cell * .82f;
            var rect = new Rect2(at - Vector2.One * (side * .5f), Vector2.One * side);
            var shadowRect = new Rect2(rect.Position + new Vector2(1.5f, 2f), rect.Size);
            canvas.DrawTextureRect(texture, shadowRect, false, Shadow);
            canvas.DrawTextureRect(texture, rect, false, new Color(
                Mathf.Lerp(tint.R, 1f, .22f),
                Mathf.Lerp(tint.G, 1f, .22f),
                Mathf.Lerp(tint.B, 1f, .22f),
                1f));
            return;
        }

        // Fallback matching TheShame.Core.ShameRegionMapBadgePatch.DrawMachine when PCK is not mounted.
        float scale = cell / 90f;
        canvas.DrawArc(at, 21f * scale, 0f, Mathf.Tau, 32, Shadow, 13f * scale, antialiased: true);
        for (int i = 0; i < 8; i++)
        {
            var dir = Vector2.FromAngle(i * Mathf.Tau / 8f);
            canvas.DrawLine(at + dir * (18f * scale), at + dir * (33f * scale), Shadow, 13f * scale, antialiased: true);
        }
        canvas.DrawArc(at, 21f * scale, 0f, Mathf.Tau, 32, tint, 7f * scale, antialiased: true);
        for (int i = 0; i < 8; i++)
        {
            var dir = Vector2.FromAngle(i * Mathf.Tau / 8f);
            canvas.DrawLine(at + dir * (20f * scale), at + dir * (30f * scale), tint, 7.5f * scale, antialiased: true);
        }
        canvas.DrawCircle(at, 7f * scale, tint, antialiased: true);
    }
}
