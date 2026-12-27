using Godot;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Bindings.MegaSpine;

namespace AllMatters.Jigsaw.Presentation;

// References game-owned resources; no extracted game art is shipped in the mod.
internal sealed class JigsawNativeArt(ActModel? act, JigsawRun? map = null)
{
    private static bool Journey(ActModel? model) => JigsawJourneyBosses.IsJourneyAct(model?.GetType());

    private static Texture2D? Mounted(ActModel? model, string path)
    {
        if (!Journey(model) || !ResourceLoader.Exists(path))
            return null;
        var texture = ResourceLoader.Load<Texture2D>(path);
        return GodotObject.IsInstanceValid(texture) && !texture.ResourcePath.Contains("missing_", StringComparison.OrdinalIgnoreCase)
            ? texture : null;
    }

    private static Texture2D Background(ActModel? model, string section)
    {
        // The Shame can supply paper scenery without the vanilla three-part background.
        if (model != null && JigsawShamePaperMap.IsShameAct(model))
        {
            var path = section switch { "top" => model.MapTopBgPath, "middle" => model.MapMidBgPath, _ => model.MapBotBgPath };
            if (!ResourceLoader.Exists(path))
                return Load($"packed/map/map_bgs/overgrowth/map_{section}_overgrowth.png");
        }
        var texture = Journey(model)
            ? Mounted(model, $"res://images/packed/map/map_bgs/things_journey/map_{section}_things_journey.png")
            : section switch { "top" => model?.MapTopBg, "middle" => model?.MapMidBg, _ => model?.MapBotBg };
        return texture ?? Load($"packed/map/map_bgs/overgrowth/map_{section}_overgrowth.png");
    }

    private const string JourneyIcons = "res://images/packed/map/icons/things_journey/";
    private readonly Texture2D paperTop = Background(act, "top");
    private readonly Texture2D paperMiddle = Background(act, "middle");
    private readonly Texture2D paperBottom = Background(act, "bottom");
    private readonly Texture2D? rest = Mounted(act, JourneyIcons + "map_rest_things_journey.png");
    private readonly Texture2D? restOutline = Mounted(act, JourneyIcons + "map_rest_things_journey_outline.png");
    private readonly Texture2D? question = Mounted(act, JourneyIcons + "map_unknown_things_journey.png");
    private readonly Texture2D? questionOutline = Mounted(act, JourneyIcons + "map_unknown_things_journey_outline.png");
    internal Texture2D? JourneyCorridorPath { get; } = Mounted(act, JourneyIcons + "map_dot_things_journey.png");

    internal Texture2D? JourneyNodeOutline(JigsawRoom room, JigsawRoom? resolved = null) =>
        room == JigsawRoom.Rest && rest != null ? restOutline :
        room == JigsawRoom.Unknown && resolved is null or JigsawRoom.Unknown && question != null ? questionOutline :
        null;

    internal Texture2D Icon(JigsawRoom room, JigsawRoom? resolved = null) =>
        room == JigsawRoom.Rest && rest != null ? rest :
        room == JigsawRoom.Unknown && resolved is null or JigsawRoom.Unknown && question != null ? question :
        room == JigsawRoom.Unknown && resolved is JigsawRoom.Combat or JigsawRoom.Elite or JigsawRoom.Shop or JigsawRoom.Treasure
     ? Load("atlases/ui_atlas.sprites/map/icons/map_unknown_" + (resolved switch
     {
         JigsawRoom.Combat => "monster",
         JigsawRoom.Elite => "elite",
         JigsawRoom.Shop => "shop",
         _ => "chest"
     }) + ".tres")
     : room == JigsawRoom.Ancient && act != null ? act.Ancient.MapIcon : Load(room == JigsawRoom.Ancient
     ? "atlases/ui_atlas.sprites/map/ancients/ancient_node_neow.tres"
     : "atlases/ui_atlas.sprites/map/icons/" + (room switch
     {
         JigsawRoom.Combat => "map_monster",
         JigsawRoom.Elite => "map_elite",
         JigsawRoom.Shop => "map_shop",
         JigsawRoom.Rest => "map_rest",
         JigsawRoom.Treasure => "map_chest",
         JigsawRoom.Boss or JigsawRoom.SecondBoss => "map_chest_boss",
         _ => "map_unknown"
     }) + ".tres");
    internal static Texture2D Load(string path) => ResourceLoader.Load<Texture2D>("res://images/" + path);
    private static Texture2D? questMarker;
    internal static Texture2D QuestMarker()
    {
        if (questMarker != null)
            return questMarker;
        var scene = ResourceLoader.Load<PackedScene>(MegaCrit.Sts2.Core.Helpers.SceneHelper.GetScenePath("/ui/normal_map_point"));
        var state = scene.GetState();
        for (int node = 0; node < state.GetNodeCount(); node++)
        {
            if (state.GetNodeName(node) != "QuestIcon")
                continue;
            for (int property = 0; property < state.GetNodePropertyCount(node); property++)
                if (state.GetNodePropertyName(node, property) == "texture" &&
                    state.GetNodePropertyValue(node, property).AsGodotObject() is Texture2D texture)
                    return questMarker = texture;
        }
        throw new InvalidOperationException("The native map point scene has no QuestIcon texture.");
    }
    internal static Texture2D MapDecoration(string name) => Load(
#if STS2_PUBLIC
        "atlases/compressed.sprites/map/"
#else
        "atlases/compressed_atlas.sprites/"
#endif
        + name + ".tres");
    internal static StyleBoxTexture Panel(string path, int margin = 16) => new()
    {
        Texture = Load(path),
        TextureMarginLeft = margin,
        TextureMarginRight = margin,
        TextureMarginTop = margin,
        TextureMarginBottom = margin,
        ContentMarginLeft = margin,
        ContentMarginRight = margin,
        ContentMarginTop = margin,
        ContentMarginBottom = margin
    };
    internal static void DrawPath(CanvasItem target, Vector2 start, Vector2 end, float cell, Color color, Texture2D? dot = null)
    {
        var delta = end - start;
        if (delta.Length() < 1)
            return;
        var texture = dot ?? MapDecoration("map_dot");
        int count = Math.Max(2, (int)Math.Ceiling(delta.Length() / (cell * .26f)));
        var size = new Vector2(cell * .14f, cell * .25f);
        for (int i = 1; i < count; i++)
        {
            target.DrawSetTransform(start.Lerp(end, (float)i / count), delta.Angle() - Mathf.Pi / 2);
            target.DrawTextureRect(texture, new Rect2(-size / 2, size), false, color);
        }
        target.DrawSetTransform(Vector2.Zero);
    }
    internal static Rect2 BossBounds(Node2D visual)
    {
        var sprite = visual.GetChild<Node2D>(0);
        return sprite is Sprite2D image ? image.GetRect() : new MegaSprite(sprite!).GetSkeleton()!.GetBounds();
    }
    internal static void FitBoss(Node2D visual, Vector2 center, float side)
    {
        var bounds = BossBounds(visual);
        float extent = Math.Max(bounds.Size.X, bounds.Size.Y);
        if (extent <= 0)
        { visual.Hide(); return; }
        visual.Show();
        float scale = side * .86f / extent;
        visual.Scale = Vector2.One * scale;
        visual.Position = center - bounds.GetCenter() * scale;
    }
    private readonly Dictionary<Texture2D, Rect2> paperRegions = [];

    private Rect2 PaperRegion(Texture2D texture)
    {
        if (paperRegions.TryGetValue(texture, out var cached))
            return cached;
        var size = texture.GetSize();
        var source = new Rect2(size.X * .15f, 0, size.X * .7f, size.Y);
        try
        {
            using var image = texture.GetImage();
            if (image != null && !image.IsEmpty() && (!image.IsCompressed() || image.Decompress() == Error.Ok))
            {
                int width = image.GetWidth();
                int height = image.GetHeight();
                int left = width;
                int right = -1;
                foreach (float ratio in new[] { .2f, .35f, .5f, .65f, .8f })
                {
                    int y = Math.Clamp((int)(height * ratio), 0, height - 1);
                    for (int x = 0; x < width; x++)
                    {
                        if (image.GetPixel(x, y).A < .5f)
                            continue;
                        if (x < left)
                            left = x;
                        if (x > right)
                            right = x;
                    }
                }
                if (right > left)
                {
                    float pad = width * .015f;
                    float x0 = Math.Max(0f, left - pad);
                    float x1 = Math.Min(width, right + 1 + pad);
                    float scale = size.X / width;
                    source = new Rect2(x0 * scale, 0, (x1 - x0) * scale, size.Y);
                }
                else
                {
                    var used = image.GetUsedRect();
                    float scale = size.X / width;
                    if (used.Size.X > 0)
                        source = new Rect2(used.Position.X * scale, 0, used.Size.X * scale, size.Y);
                }
            }
        }
        catch (Exception) { /* GPU readback unavailable. Keep the fallback inset. */ }
        paperRegions[texture] = source;
        return source;
    }

    private void DrawSection(CanvasItem target, Texture2D texture, Rect2 destination)
    {
        if (JigsawSettlement.ForAct(act?.GetType()) != JigsawSettlement.Vault)
        {
            target.DrawTextureRect(texture, destination, false);
            return;
        }
        target.DrawTextureRectRegion(texture, destination, PaperRegion(texture));
    }

    // Preserve Journey's side borders, corner ornaments, ruler ticks, and center sun/moon crest
    // at natural aspect ratio while stretching only the plain interior parchment to fill the width.
    private static void DrawJourneySection(CanvasItem target, Texture2D texture, Rect2 source, Rect2 destination, float uniformScale, bool preserveCenterCrest)
    {
        float sideSrc = source.Size.X * .18f;
        float sideDest = Math.Min(destination.Size.X * .28f, sideSrc * uniformScale);
        float srcLeftEnd = source.Position.X + sideSrc;
        float srcRightStart = source.End.X - sideSrc;
        float dstLeftEnd = destination.Position.X + sideDest;
        float dstRightStart = destination.End.X - sideDest;

        target.DrawTextureRectRegion(texture,
            new Rect2(destination.Position.X, destination.Position.Y, sideDest, destination.Size.Y),
            new Rect2(source.Position.X, source.Position.Y, sideSrc, source.Size.Y));
        target.DrawTextureRectRegion(texture,
            new Rect2(dstRightStart, destination.Position.Y, sideDest, destination.Size.Y),
            new Rect2(srcRightStart, source.Position.Y, sideSrc, source.Size.Y));

        float innerDstW = dstRightStart - dstLeftEnd;
        if (innerDstW <= .5f)
            return;
        if (preserveCenterCrest)
        {
            float crestSrc = source.Size.X * .22f;
            float crestDest = Math.Min(innerDstW * .42f, crestSrc * uniformScale);
            float srcMid = source.Position.X + source.Size.X * .5f;
            float srcCrestStart = srcMid - crestSrc * .5f;
            float srcCrestEnd = srcMid + crestSrc * .5f;
            float dstMid = destination.Position.X + destination.Size.X * .5f;
            float dstCrestStart = dstMid - crestDest * .5f;
            float dstCrestEnd = dstMid + crestDest * .5f;

            if (dstCrestStart > dstLeftEnd + .5f)
                target.DrawTextureRectRegion(texture,
                    new Rect2(dstLeftEnd, destination.Position.Y, dstCrestStart - dstLeftEnd, destination.Size.Y),
                    new Rect2(srcLeftEnd, source.Position.Y, srcCrestStart - srcLeftEnd, source.Size.Y));
            target.DrawTextureRectRegion(texture,
                new Rect2(dstCrestStart, destination.Position.Y, crestDest, destination.Size.Y),
                new Rect2(srcCrestStart, source.Position.Y, crestSrc, source.Size.Y));
            if (dstRightStart > dstCrestEnd + .5f)
                target.DrawTextureRectRegion(texture,
                    new Rect2(dstCrestEnd, destination.Position.Y, dstRightStart - dstCrestEnd, destination.Size.Y),
                    new Rect2(srcCrestEnd, source.Position.Y, srcRightStart - srcCrestEnd, source.Size.Y));
            return;
        }
        target.DrawTextureRectRegion(texture,
            new Rect2(dstLeftEnd, destination.Position.Y, innerDstW, destination.Size.Y),
            new Rect2(srcLeftEnd, source.Position.Y, srcRightStart - srcLeftEnd, source.Size.Y));
    }

    internal void DrawPaper(CanvasItem target, Vector2 size)
    {
        float cap = size.Y * .38f;
        if (Journey(act))
        {
            var topRegion = PaperRegion(paperTop);
            var midRegion = PaperRegion(paperMiddle);
            var botRegion = PaperRegion(paperBottom);
            float uniformScale = cap / Math.Max(1f, topRegion.Size.Y);
            DrawJourneySection(target, paperTop, topRegion, new Rect2(0, 0, size.X, cap), uniformScale, preserveCenterCrest: true);
            DrawJourneySection(target, paperMiddle, midRegion, new Rect2(0, cap, size.X, size.Y * .24f), uniformScale, preserveCenterCrest: false);
            DrawJourneySection(target, paperBottom, botRegion, new Rect2(0, size.Y - cap, size.X, cap), uniformScale, preserveCenterCrest: true);
            return;
        }
        DrawSection(target, paperTop, new Rect2(0, 0, size.X, cap));
        DrawSection(target, paperMiddle, new Rect2(0, cap, size.X, size.Y * .24f));
        DrawSection(target, paperBottom, new Rect2(0, size.Y - cap, size.X, cap));
    }
    internal static string? GraveyardEmblemBase(string? bossNodePath) =>
        JigsawGraveyardPaperMap.GraveyardEmblemBase(bossNodePath);
    private Node2D? TryCreateGraveyardBossEmblem(EncounterModel encounter)
    {
        if (act == null || !JigsawGraveyardPaperMap.IsGraveyardAct(act))
            return null;
        if (GraveyardEmblemBase(encounter.BossNodePath) is not { } emblemBase)
            return null;
        if (JigsawGraveyardPaperMap.TryLoadBossTexture(emblemBase + ".png") is { } cutout)
        {
            var visual = new Node2D();
            var main = new Sprite2D { Name = "GraveyardBossEmblem", Texture = cutout };
            if (JigsawGraveyardPaperMap.TryLoadBossTexture(emblemBase + "_shadow.png") is { } shadow)
                main.AddChild(new Sprite2D { Name = "EmblemShadow", Texture = shadow, ShowBehindParent = true, Modulate = new Color(0f, 0f, 0f, 0.4f) });
            visual.AddChild(main);
            return visual;
        }
        if (JigsawGraveyardPaperMap.TryLoadBossTexture(emblemBase + "_flat.png") is { } flat)
        {
            var visual = new Node2D();
            var main = new Sprite2D { Name = "GraveyardBossEmblemFlat", Texture = flat };
            if (JigsawGraveyardPaperMap.TryLoadBossTexture(emblemBase + "_flat_outline.png") is { } outline)
                main.AddChild(new Sprite2D { Name = "EmblemOutline", Texture = outline, ShowBehindParent = true, Modulate = act.MapBgColor });
            visual.AddChild(main);
            return visual;
        }
        return null;
    }
    internal static EncounterModel BossEncounter(ActModel act, JigsawRun? map, JigsawRoom room, int node) =>
        map?.BoundBosses.GetValueOrDefault(node) ??
        (room == JigsawRoom.SecondBoss ? act.SecondBossEncounter : act.BossEncounter) ??
        throw new InvalidOperationException("The active native act has no selected boss.");

    internal Node2D? Boss(JigsawRoom room, int node = 0)
    {
        if (act == null)
            return null;
        if (Journey(act))
        {
            string name = room == JigsawRoom.SecondBoss ? "sun_and_moon" : "imagination_beast";
            string path = $"res://images/map/{name}_boss_icon";
            if (Mounted(act, path + ".png") is not { } texture)
                return null;
            var emblem = new Node2D();
            var sprite = new Sprite2D { Texture = texture, SelfModulate = MapInkColor };
            if (Mounted(act, path + "_outline.png") is { } outline)
                sprite.AddChild(new Sprite2D { Texture = outline, ShowBehindParent = true, SelfModulate = MapBgColor });
            emblem.AddChild(sprite);
            return emblem;
        }
        var encounter = BossEncounter(act, map, room, node);
        if (TryCreateGraveyardBossEmblem(encounter) is { } graveyardEmblem)
            return graveyardEmblem;
        var visual = new Node2D();
        if (encounter.BossNodeSpineResource != null)
        {
            // Copy the authored visual node, without instantiating the native vertical-map input controller.
            var state = ResourceLoader.Load<PackedScene>("res://scenes/ui/boss_map_point.tscn").GetState();
            int index = Enumerable.Range(0, state.GetNodeCount()).Single(i => state.GetNodeName(i) == "SpineSprite");
            var sprite = (Node2D)ClassDB.Instantiate(state.GetNodeType(index)).AsGodotObject();
            for (int i = 0; i < state.GetNodePropertyCount(index); i++)
            {
                var name = state.GetNodePropertyName(index, i);
                if (name != "script")
                    sprite.Set(name, state.GetNodePropertyValue(index, i));
            }
            // FitBoss works in raw skeleton coordinates and owns the complete scale.
            visual.AddChild(sprite);
            sprite.Position = Vector2.Zero;
            sprite.Scale = Vector2.One;
            sprite.Show();
            var animation = new MegaSprite(sprite);
            animation.SetSkeletonDataRes(encounter.BossNodeSpineResource);
            animation.GetAnimationState().AddAnimation("animation");
        }
        else
        {
            var main = new Sprite2D
            {
                Texture = ResourceLoader.Load<Texture2D>(encounter.BossNodePath + ".png"),
                SelfModulate = JigsawShamePaperMap.IsShameAct(act) ? MapInkColor : Colors.White
            };
            visual.AddChild(main);
            var outlinePath = encounter.BossNodePath + "_outline.png";
            if (JigsawShamePaperMap.IsShameAct(act) && ResourceLoader.Exists(outlinePath))
                main.AddChild(new Sprite2D
                {
                    Name = "BossOutline",
                    Texture = ResourceLoader.Load<Texture2D>(outlinePath),
                    ShowBehindParent = true,
                    SelfModulate = MapBgColor
                });
        }
        return visual;
    }

    internal Texture2D? AncientOutline() => act?.Ancient?.MapIconOutline;
    internal Color MapBgColor => act?.MapBgColor ?? Colors.White;
    internal Color MapInkColor => act?.MapUntraveledColor ?? Colors.White;
    internal Color MapTraveledColor => act?.MapTraveledColor ?? new Color("241d2a");
}
