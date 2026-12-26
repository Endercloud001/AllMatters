using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Events;

namespace AllMatters.Events;

// The native event layout sizes its portrait for an ultrawide 3440x1616 source.
// The 16:9 event portraits from this mod would be scaled to 2218x1248 there, so
// fit only those three events to the layout instead of changing every event.
[HarmonyPatch(typeof(NEventLayout), nameof(NEventLayout.SetPortrait))]
internal static class EventPortraitScaling
{
    internal const string BackdropName = "AllMattersEventPortraitBackdrop";
    private const float DefaultAspect = 16f / 9f;
    private const float AspectTolerance = 0.01f;

    private sealed class ResizeBinding
    {
        internal TextureRect? Portrait;
        internal Texture2D? Texture;
    }

    private static readonly ConditionalWeakTable<Control, ResizeBinding> Bindings = new();

    private static void Postfix(NEventLayout __instance, Texture2D portrait, Texture2D? phobiaModePortrait,
        EventModel ____event, TextureRect? ____portrait)
    {
        if (____portrait is not { } portraitRect || !Affects(____event))
            return;
        Apply(__instance, portraitRect, portrait);
    }

    internal static bool Affects(EventModel? eventModel) =>
        eventModel is KnowingSkull or SensoryStone or Vampires;

    internal static void ApplyForEvent(EventModel? eventModel, Control layout, TextureRect portraitRect,
        Texture2D? texture)
    {
        if (!Affects(eventModel))
            return;
        Apply(layout, portraitRect, texture);
    }

    internal static void Apply(Control layout, TextureRect portraitRect, Texture2D? texture)
    {
        ApplyFit(layout, portraitRect, texture);
        if (Bindings.TryGetValue(layout, out var binding))
        {
            binding.Portrait = portraitRect;
            binding.Texture = texture;
            return;
        }
        binding = new ResizeBinding { Portrait = portraitRect, Texture = texture };
        Bindings.Add(layout, binding);
        layout.Resized += () =>
        {
            if (!GodotObject.IsInstanceValid(layout))
                return;
            if (binding.Portrait is { } portrait && GodotObject.IsInstanceValid(portrait))
                ApplyFit(layout, portrait, binding.Texture);
        };
    }

    private static void ApplyFit(Control layout, TextureRect portraitRect, Texture2D? texture)
    {
        portraitRect.AnchorLeft = 0f;
        portraitRect.AnchorTop = 0f;
        portraitRect.AnchorRight = 1f;
        portraitRect.AnchorBottom = 1f;
        portraitRect.OffsetLeft = 0f;
        portraitRect.OffsetTop = 0f;
        portraitRect.OffsetRight = 0f;
        portraitRect.OffsetBottom = 0f;
        portraitRect.Scale = Vector2.One;
        portraitRect.PivotOffset = Vector2.Zero;
        portraitRect.ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize;

        Vector2 layoutSize = layout.Size;
        if (layoutSize.X <= 0f || layoutSize.Y <= 0f)
            layoutSize = layout.GetViewportRect().Size;
        if (layoutSize.X <= 0f || layoutSize.Y <= 0f)
            layoutSize = new Vector2(16f, 9f);
        float layoutAspect = layoutSize.X / layoutSize.Y;
        float textureAspect = DefaultAspect;
        if (texture is { } validTexture && GodotObject.IsInstanceValid(validTexture) &&
            validTexture.GetWidth() > 0 && validTexture.GetHeight() > 0)
            textureAspect = validTexture.GetWidth() / (float)validTexture.GetHeight();

        if (layoutAspect > textureAspect + AspectTolerance)
        {
            portraitRect.StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered;
            EnsureBackdrop(layout, portraitRect);
        }
        else
        {
            portraitRect.StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered;
            if (portraitRect.GetParent() is { } parent && FindBackdrop(parent) is { } backdrop)
                backdrop.Visible = false;
        }
    }

    private static void EnsureBackdrop(Control layout, TextureRect portraitRect)
    {
        if (portraitRect.GetParent() is not { } parent)
            return;
        var backdrop = FindBackdrop(parent);
        if (backdrop == null)
        {
            backdrop = new ColorRect
            {
                Name = BackdropName,
                Color = Colors.Black,
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            parent.AddChild(backdrop);
        }
        else
        {
            backdrop.Color = Colors.Black;
            backdrop.MouseFilter = Control.MouseFilterEnum.Ignore;
        }
        PlaceBefore(backdrop, portraitRect);
        backdrop.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        backdrop.Visible = true;
    }

    private static void PlaceBefore(Node child, Node anchor)
    {
        var parent = anchor.GetParent();
        if (parent == null || !ReferenceEquals(child.GetParent(), parent))
            return;
        int anchorIndex = anchor.GetIndex();
        int childIndex = child.GetIndex();
        if (childIndex == anchorIndex - 1)
            return;
        parent.MoveChild(child, childIndex < anchorIndex ? anchorIndex - 1 : anchorIndex);
    }

    private static ColorRect? FindBackdrop(Node parent)
    {
        foreach (var child in parent.GetChildren())
            if (child.Name.ToString() == BackdropName && child is ColorRect rect)
                return rect;
        return null;
    }
}
