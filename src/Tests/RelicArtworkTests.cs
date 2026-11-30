using Godot;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Nodes.Relics;
using MegaCrit.Sts2.Core.TestSupport;

internal static class RelicArtworkTests
{
    internal static async Task Inventory()
    {
        JigsawHuntingNativeTests.RegisterScripts();
        using var atlases = HeadlessTestSetup.LoadAtlases("relic_atlas", "relic_outline_atlas");
        HeadlessUiHost.EnsureInputActions();
        var mod = typeof(AllMatters.Relics.MiniLeftHand).Assembly;
        var nativeNames = new[] { "BurningBlood", "RingOfTheSnake", "WingedBoots", "BoneFlute", "FuneraryMask", "BoundPhylactery", "Bookmark", "TungstenRod", "BigHat",
            "Anchor", "BagOfPreparation", "Orichalcum", "Toolbox", "BagOfMarbles", "HappyFlower", "SneckoEye", "GoldenCompass" };
        var models = ModelDb.AllRelics.Where(r => r.GetType().Assembly == mod || nativeNames.Contains(r.GetType().Name)
            || r is SymbioticVirus).OrderBy(r => r.Id.Entry).ToArray();
        var holders = models.Select(CreateHolder).ToArray();
        try
        {
            await HeadlessUiHost.Mount(holders);
            var original = holders.Single(holder => holder.Relic.Model is RingOfTheSnake);
            var hand = holders.Single(holder => holder.Relic.Model is AllMatters.Relics.MiniLeftHand);
            float nativeExtent = LongestEdge(VisibleBounds(original.Relic.Icon).Size);
            foreach (var holder in holders)
            {
                var relic = holder.Relic;
                var icon = VisibleBounds(relic.Icon);
                var outline = VisibleBounds(relic.Outline);
                Console.WriteLine($"RELIC_GEOMETRY {relic.Model.Id.Entry} slot={holder.Size} rect={relic.Icon.Size} icon_canvas={relic.Icon.Texture.GetSize()} icon={icon} outline={outline}");
                if (!nativeNames.Contains(relic.Model.GetType().Name))
                    CheckArtwork(holder, original, nativeExtent, icon, outline);
            }
            await CheckHover(original, hand);
        }
        finally
        {
            foreach (var holder in holders)
                holder.QueueFree();
        }
    }

    private static void CheckArtwork(NRelicInventoryHolder holder, NRelicInventoryHolder original, float nativeExtent, Rect2 icon, Rect2 outline)
    {
        var relic = holder.Relic;
        string name = relic.Model.Id.Entry;
        float extent = LongestEdge(icon.Size);
        NativeEventTests.Check(holder.Size == original.Size && relic.Icon.Size == original.Relic.Icon.Size
            && relic.Icon.StretchMode == TextureRect.StretchModeEnum.KeepAspect
            && relic.Outline.StretchMode == relic.Icon.StretchMode && relic.Icon.Scale == Vector2.One
            && relic.Icon.Position == original.Relic.Icon.Position && relic.Outline.Position == original.Relic.Outline.Position,
            $"{name} uses the native inventory slot and aspect-preserving layout.");
        NativeEventTests.Check(extent >= nativeExtent - 4 && extent <= nativeExtent + 1,
            $"{name} should read at the scale of native icons at rest. Visible art: {icon.Size}, Ring of the Snake: {nativeExtent}.");
        NativeEventTests.Check(relic.Outline.Visible && relic.Outline.GetParent() == relic.Icon && relic.Outline.Texture.GetSize() == relic.Icon.Texture.GetSize()
            && outline.Encloses(icon) && outline.GetCenter().DistanceTo(icon.GetCenter()) < 1.5f
            && (outline.Size - icon.Size).X is >= 2 and <= 6 && (outline.Size - icon.Size).Y is >= 2 and <= 6,
            $"{name} uses a registered shadow that follows the icon: {icon} / {outline}.");
        NativeEventTests.Check(relic.Model.BigIcon.GetWidth() > 0, $"{name} compendium texture loads.");
    }

    private static async Task CheckHover(params NRelicInventoryHolder[] holders)
    {
        // The native tooltip overlay needs a live NGame. The holder's tween runs without it.
        bool blockTips = NHoverTipSet.shouldBlockHoverTips;
        NHoverTipSet.shouldBlockHoverTips = true;
        try
        {
            foreach (var holder in holders)
            {
                holder.CallDeferred("OnFocus");
                await HuntingLayoutNativeHost.Until(() => holder.Relic.Icon.Scale.IsEqualApprox(Vector2.One * 1.25f),
                    "The inventory holder applies the game's 1.25x hover scale.");
                NativeEventTests.Check(holder.Relic.Outline.GetGlobalTransform().Scale.IsEqualApprox(holder.Relic.Icon.GetGlobalTransform().Scale),
                    "The outline inherits the icon's hover transform.");
                Console.WriteLine($"RELIC_HOVER {holder.Relic.Model.Id.Entry} icon={holder.Relic.Icon.Scale} outline={holder.Relic.Outline.GetGlobalTransform().Scale}");
                holder.CallDeferred("OnUnfocus");
                await HuntingLayoutNativeHost.Until(() => holder.Relic.Icon.Scale.IsEqualApprox(Vector2.One),
                    "The inventory holder returns the icon to normal scale.");
            }
        }
        finally
        {
            NHoverTipSet.shouldBlockHoverTips = blockTips;
        }
    }

    private static NRelicInventoryHolder CreateHolder(RelicModel model)
    {
        bool testMode = TestMode.IsOn;
        try
        {
            TestMode.IsOn = false;
            return NRelicInventoryHolder.Create(model)!;
        }
        finally { TestMode.IsOn = testMode; }
    }

    private static float LongestEdge(Vector2 size) => Math.Max(size.X, size.Y);

    private static Rect2 VisibleBounds(TextureRect rect)
    {
        var texture = rect.Texture;
        var atlas = texture as AtlasTexture;
        using var image = (atlas?.Atlas ?? texture).GetImage();
        // Godot cannot crop an AtlasTexture from a compressed image.
        if (image.IsCompressed())
            NativeEventTests.Check(image.Decompress() == Error.Ok, $"Cannot decode {texture.ResourcePath}.");
        using var region = atlas == null ? null : image.GetRegion(new Rect2I((Vector2I)atlas.Region.Position, (Vector2I)atlas.Region.Size));
        var bounds = AlphaBounds(region ?? image);
        if (atlas != null) bounds.Position += (Vector2I)atlas.Margin.Position;
        var factor = Math.Min(rect.Size.X / texture.GetWidth(), rect.Size.Y / texture.GetHeight());
        return new((Vector2)bounds.Position * factor, (Vector2)bounds.Size * factor);
    }

    private static Rect2I AlphaBounds(Image image)
    {
        var min = image.GetSize();
        var max = -Vector2I.One;
        for (int y = 0; y < image.GetHeight(); y++)
        for (int x = 0; x < image.GetWidth(); x++)
        {
            if (image.GetPixel(x, y).A < 0.5f)
                continue;
            min = new(Math.Min(min.X, x), Math.Min(min.Y, y));
            max = new(Math.Max(max.X, x), Math.Max(max.Y, y));
        }
        return new(min, max - min + Vector2I.One);
    }
}
