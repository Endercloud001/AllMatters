using AllMatters.Events;
using Godot;
using MegaCrit.Sts2.Core.Models;

internal static class EventPortraitScalingTests
{
    public static readonly (string Name, Func<Task> Test)[] Cases =
    [
        ("Event portrait scaling fits the three 16:9 events on standard and ultrawide layouts", Geometry),
        ("Event portrait scaling leaves unrelated events untouched", Unrelated),
        ("Event portrait scaling PCK portraits use the fade-black artwork", PckArtwork),
    ];

    private static void Check(bool condition, string message) => NativeEventTests.Check(condition, message);

    private static ImageTexture MakeTexture(int width, int height) =>
        ImageTexture.CreateFromImage(Image.CreateEmpty(width, height, false, Image.Format.Rgba8));

    private static void CheckFitted(TextureRect portrait)
    {
        Check(portrait.Scale == Vector2.One, "The 16:9 portrait must not retain the native 1.04 scale.");
        Check(portrait.PivotOffset == Vector2.Zero, "The 16:9 portrait anchor pivot must be reset.");
        Check(portrait.AnchorLeft == 0f && portrait.AnchorTop == 0f &&
            portrait.AnchorRight == 1f && portrait.AnchorBottom == 1f,
            "The 16:9 portrait must fill its parent layout.");
        Check(portrait.OffsetLeft == 0f && portrait.OffsetTop == 0f &&
            portrait.OffsetRight == 0f && portrait.OffsetBottom == 0f,
            "The 16:9 portrait offsets must be reset to zero.");
        Check(portrait.ExpandMode == TextureRect.ExpandModeEnum.IgnoreSize,
            "The 16:9 portrait must ignore texture size expansion.");
    }

    private static Task Geometry()
    {
        var events = new (string Name, EventModel Event, int Width, int Height)[]
        {
            ("KnowingSkull", ModelDb.Event<KnowingSkull>(), 1672, 941),
            ("SensoryStone", ModelDb.Event<SensoryStone>(), 1600, 901),
            ("Vampires", ModelDb.Event<Vampires>(), 1672, 941),
        };
        foreach (var (name, model, textureWidth, textureHeight) in events)
        foreach (var (layoutWidth, layoutHeight, ultrawide) in new[]
        {
            (1680, 1080, false), (1920, 1080, false), (2560, 1080, true),
        })
        {
            using var texture = MakeTexture(textureWidth, textureHeight);
            var layout = new Control { Size = new Vector2(layoutWidth, layoutHeight) };
            var portrait = new TextureRect
            {
                Name = "Portrait",
                AnchorLeft = .5f,
                AnchorTop = .5f,
                AnchorRight = .5f,
                AnchorBottom = .5f,
                OffsetLeft = -1280f,
                OffsetTop = -556f,
                OffsetRight = 1280f,
                OffsetBottom = 644f,
                Scale = new Vector2(1.04f, 1.04f),
                PivotOffset = new Vector2(1280f, 556f),
                ExpandMode = TextureRect.ExpandModeEnum.KeepSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            };
            layout.AddChild(portrait);
            EventPortraitScaling.ApplyForEvent(model, layout, portrait, texture);
            CheckFitted(portrait);
            var backdrop = layout.GetNodeOrNull<ColorRect>(EventPortraitScaling.BackdropName);
            string context = $"{name} at {layoutWidth}x{layoutHeight}";
            if (ultrawide)
            {
                Check(portrait.StretchMode == TextureRect.StretchModeEnum.KeepAspectCentered,
                    $"{context} keeps the portrait centered over a black backdrop instead of upscaling it.");
                Check(backdrop is { Visible: true }, $"{context} must show the full-screen black backdrop.");
                Check(backdrop!.Color == Colors.Black && backdrop.MouseFilter == Control.MouseFilterEnum.Ignore,
                    $"{context} backdrop must be pure black and ignore mouse input.");
                Check(backdrop.AnchorLeft == 0f && backdrop.AnchorTop == 0f &&
                    backdrop.AnchorRight == 1f && backdrop.AnchorBottom == 1f,
                    $"{context} backdrop must cover the full parent layout.");
                Check(backdrop.GetIndex() < portrait.GetIndex() && backdrop.GetIndex() == portrait.GetIndex() - 1,
                    $"{context} backdrop must be drawn directly below the portrait.");
            }
            else
            {
                Check(portrait.StretchMode == TextureRect.StretchModeEnum.KeepAspectCovered,
                    $"{context} covers the layout at its native height without black edges.");
                Check(backdrop == null || !backdrop.Visible,
                    $"{context} must not draw a black backdrop on a standard screen.");
            }
            EventPortraitScaling.ApplyForEvent(model, layout, portrait, texture);
            Check(layout.GetChildren().OfType<ColorRect>()
                    .Count(child => child.Name.ToString() == EventPortraitScaling.BackdropName) <= 1,
                $"{context} must keep at most one black backdrop across repeated SetPortrait calls.");
            Check(layout.GetSignalConnectionList(Control.SignalName.Resized).Count == 1,
                $"{context} must bind the Resized callback exactly once.");
            layout.Free();
        }

        using var resizeTexture = MakeTexture(1672, 941);
        var resizing = new Control { Size = new Vector2(2560, 1080) };
        var resizingPortrait = new TextureRect { Name = "Portrait" };
        resizing.AddChild(resizingPortrait);
        var knowingSkull = ModelDb.Event<KnowingSkull>();
        EventPortraitScaling.ApplyForEvent(knowingSkull, resizing, resizingPortrait, resizeTexture);
        var resizingBackdrop = resizing.GetNode<ColorRect>(EventPortraitScaling.BackdropName);
        Check(resizingPortrait.StretchMode == TextureRect.StretchModeEnum.KeepAspectCentered && resizingBackdrop.Visible,
            "An ultrawide layout starts centered over the black backdrop.");
        resizing.Size = new Vector2(1920, 1080);
        resizing.EmitSignal(Control.SignalName.Resized);
        Check(resizingPortrait.StretchMode == TextureRect.StretchModeEnum.KeepAspectCovered && !resizingBackdrop.Visible,
            "Resizing to a standard screen switches to covered and hides the black backdrop.");
        EventPortraitScaling.ApplyForEvent(knowingSkull, resizing, resizingPortrait, resizeTexture);
        Check(resizing.GetSignalConnectionList(Control.SignalName.Resized).Count == 1,
            "Repeated SetPortrait calls keep a single Resized callback.");
        resizing.Size = new Vector2(2560, 1080);
        resizing.EmitSignal(Control.SignalName.Resized);
        Check(resizingPortrait.StretchMode == TextureRect.StretchModeEnum.KeepAspectCentered && resizingBackdrop.Visible &&
            resizing.GetChildren().OfType<ColorRect>()
                .Count(child => child.Name.ToString() == EventPortraitScaling.BackdropName) == 1,
            "Resizing back to ultrawide reuses the single black backdrop below the portrait.");
        Check(resizingBackdrop.GetIndex() == resizingPortrait.GetIndex() - 1,
            "The reused black backdrop stays directly below the portrait.");
        resizing.Free();
        return Task.CompletedTask;
    }

    private static Task Unrelated()
    {
        using var texture = MakeTexture(1672, 941);
        var cleric = ModelDb.Event<Cleric>();
        Check(!EventPortraitScaling.Affects(cleric), "Cleric is not an oversized 16:9 event portrait.");
        Check(ModelDb.AllEvents.Concat(ModelDb.AllSharedEvents)
                .Where(model => model is not (KnowingSkull or SensoryStone or Vampires))
                .All(model => !EventPortraitScaling.Affects(model)),
            "Every other native and mod event must be excluded from the portrait scaling patch.");
        var layout = new Control { Size = new Vector2(2560, 1080) };
        var portrait = new TextureRect
        {
            Name = "Portrait",
            AnchorLeft = .5f,
            AnchorTop = .5f,
            AnchorRight = .5f,
            AnchorBottom = .5f,
            OffsetLeft = -1280f,
            OffsetTop = -556f,
            OffsetRight = 1280f,
            OffsetBottom = 644f,
            Scale = new Vector2(1.04f, 1.04f),
            PivotOffset = new Vector2(1280f, 556f),
            ExpandMode = TextureRect.ExpandModeEnum.KeepSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        };
        layout.AddChild(portrait);
        EventPortraitScaling.ApplyForEvent(cleric, layout, portrait, texture);
        Check(portrait.Scale == new Vector2(1.04f, 1.04f) &&
            portrait.AnchorLeft == .5f && portrait.AnchorRight == .5f &&
            portrait.OffsetLeft == -1280f && portrait.OffsetRight == 1280f &&
            portrait.ExpandMode == TextureRect.ExpandModeEnum.KeepSize &&
            portrait.StretchMode == TextureRect.StretchModeEnum.KeepAspectCentered,
            "Another event layout must keep the native portrait properties unchanged.");
        Check(!layout.GetChildren().OfType<ColorRect>()
                .Any(child => child.Name.ToString() == EventPortraitScaling.BackdropName),
            "Another event must not receive the black backdrop.");
        Check(layout.GetSignalConnectionList(Control.SignalName.Resized).Count == 0,
            "Another event must not subscribe to layout resizing.");
        layout.Free();
        return Task.CompletedTask;
    }

    private static Task PckArtwork()
    {
        foreach (var (path, width, height) in new[]
        {
            ("res://AllMatters/images/events/knowing_skull.png", 1672, 941),
            ("res://AllMatters/images/events/sensory_stone.png", 1600, 901),
        })
        {
            var texture = GD.Load<Texture2D>(path);
            Check(texture != null, $"The exported PCK must contain {path}.");
            Check(texture!.GetWidth() == width && texture.GetHeight() == height,
                $"{path} must keep its expected dimensions {width}x{height}.");
            using var image = texture.GetImage();
            if (image.IsCompressed())
                Check(image.Decompress() == Error.Ok, $"The compressed event portrait must decode: {path}.");
            int left = (int)(image.GetWidth() * .9f);
            int top = (int)(image.GetHeight() * .2f);
            int bottom = (int)(image.GetHeight() * .8f);
            double sum = 0;
            int samples = 0;
            float brightest = 0f;
            for (int x = left; x < image.GetWidth(); x += 4)
            for (int y = top; y < bottom; y += 4)
            {
                var pixel = image.GetPixel(x, y);
                float luminance = .299f * pixel.R + .587f * pixel.G + .114f * pixel.B;
                sum += luminance;
                brightest = Math.Max(brightest, luminance);
                samples++;
            }
            float average = (float)(sum / samples);
            Check(samples > 0 && average < .05f && brightest < .15f,
                $"{path} must load the fade-black artwork with a dark right edge, but its rightmost region average was {average:F4} and maximum {brightest:F4}.");
        }
        return Task.CompletedTask;
    }
}
