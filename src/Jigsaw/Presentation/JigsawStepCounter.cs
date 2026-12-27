using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes.CommonUi;

namespace AllMatters.Jigsaw.Presentation;

public partial class JigsawStepCounter : HBoxContainer
{
    private Control anchor = null!;
    private Label? floorNumber;
    private Control? potionRow;
    private bool hovering;
    private Func<JigsawRun?> current = () => JigsawNativeSession.Current?.Map;
    private readonly Label number = new() { VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore };
    internal static JigsawStepCounter Attach(Control bar, Control boss, Func<JigsawRun?>? source = null, Label? floor = null, Control? potions = null)
    {
        if (bar.GetNodeOrNull<JigsawStepCounter>("AllMattersSteps") is { } existing)
            return existing;
        var counter = new JigsawStepCounter { Name = "AllMattersSteps", anchor = boss, floorNumber = floor, potionRow = potions, MouseFilter = MouseFilterEnum.Stop, ProcessMode = ProcessModeEnum.Always };
        if (source != null)
            counter.current = source;
        counter.AddThemeConstantOverride("separation", 6);
        counter.AddChild(new TextureRect { Texture = ModelDb.Relic<WingedBoots>().Icon, CustomMinimumSize = new(36, 36), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = MouseFilterEnum.Ignore });
        counter.number.AddThemeFontSizeOverride("font_size", 22);
        counter.AddChild(counter.number);
        counter.MouseEntered += counter.ShowTip;
        counter.MouseExited += counter.HideTip;
        counter.TreeExiting += counter.HideTip;
        bar.AddChild(counter);
        counter.UpdateCounter();
        return counter;
    }
    private void UpdateCounter()
    {
        var map = current();
        Visible = map?.Phase is JigsawPhase.Ancient or JigsawPhase.Exploring;
        if (!Visible)
        { if (hovering) HideTip(); return; }
        string value = map!.RemainingSteps.ToString();
        bool changed = number.Text != value;
        number.Text = value;
        if (changed && hovering)
            ShowTip();
        MatchFloorText();
        var bar = (Control)GetParent();
        var rect = VisibleBounds(anchor);
        float right = rect.End.X;
        if (potionRow is { } potions)
            right = Math.Max(right, VisibleBounds(potions).End.X);
        right = Math.Max(right, LeftTopBarRightEdge(bar, right));
        Position = bar.GetGlobalTransformWithCanvas().AffineInverse() * new Vector2(right, rect.Position.Y) + new Vector2(12, 0);
        Size = new(Math.Max(72, GetCombinedMinimumSize().X), Math.Max(36, anchor.Size.Y));
    }
    private static Rect2 VisibleBounds(Control control)
    {
        var bounds = control.GetGlobalRect();
        foreach (var child in control.FindChildren("*", "Control", true, false).OfType<Control>())
            if (child.IsVisibleInTree())
                bounds = bounds.Merge(child.GetGlobalRect());
        return bounds;
    }
    private float LeftTopBarRightEdge(Control bar, float currentRight)
    {
        float left = bar.GetGlobalRect().Position.X;
        float width = bar.GetGlobalRect().Size.X;
        float rightSideStart = left + width * .65f;
        foreach (var control in bar.FindChildren("*", "Control", true, false).OfType<Control>())
        {
            if (IsIgnoredTopBarControl(control))
                continue;
            var bounds = control.GetGlobalRect();
            if (bounds.Size.X <= 0 || bounds.Size.Y <= 0 || bounds.Size.X >= width * .45f || bounds.Position.X >= rightSideStart || IsRightTopBarControl(control))
                continue;
            if (bounds.End.X > currentRight && bounds.Position.X < rightSideStart)
                currentRight = bounds.End.X;
        }
        return currentRight;
    }
    private bool IsIgnoredTopBarControl(Control control) =>
        control == this || IsAncestorOf(control) || control.IsAncestorOf(this) ||
        control.IsAncestorOf(anchor) || (potionRow != null && control.IsAncestorOf(potionRow)) ||
        !control.IsVisibleInTree() || control is Container ||
        control.SizeFlagsHorizontal.HasFlag(SizeFlags.Expand);
    private static bool IsRightTopBarControl(Control control)
    {
        var name = control.Name.ToString();
        return name.Contains("map", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("deck", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("pause", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("setting", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("option", StringComparison.OrdinalIgnoreCase);
    }
    private void MatchFloorText()
    {
        if (floorNumber is not { } floor)
            return;
        var font = floor.GetThemeFont("font");
        if (number.GetThemeFont("font") != font)
            number.AddThemeFontOverride("font", font);
        int size = floor.GetThemeFontSize("font_size");
        if (number.GetThemeFontSize("font_size") != size)
            number.AddThemeFontSizeOverride("font_size", size);
        int outline = floor.GetThemeConstant("outline_size");
        if (number.GetThemeConstant("outline_size") != outline)
            number.AddThemeConstantOverride("outline_size", outline);
        foreach (var key in new[] { "font_color", "font_outline_color" })
            if (number.GetThemeColor(key) != floor.GetThemeColor(key))
                number.AddThemeColorOverride(key, floor.GetThemeColor(key));
    }
    internal static string DescriptionKey(JigsawRun map) => map.RemainingSteps switch
    { 0 when map.HuntingActive || !map.BossReachedOnTime && !map.IsEndgame => "AM_JIGSAW_EXHAUSTED", 1 => "AM_JIGSAW_LAST_STEP", _ => "AM_JIGSAW_STEPS.description" };
    private void ShowTip()
    {
        var map = current();
        if (!Visible || map == null)
            return;
        hovering = true;
        NHoverTipSet.Remove(this);
        var description = new LocString("static_hover_tips", DescriptionKey(map));
        description.Add("Remaining", map.RemainingSteps);
        description.Add("Budget", map.Budget);
        var tip = new HoverTip(new LocString("static_hover_tips", "AM_JIGSAW_STEPS.title"), description);
        float bottom = GetGlobalRect().End.Y;
        if (GetParent() is Control bar)
            bottom = Math.Max(bottom, LeftTopBarBottom(bar, bottom));
        NHoverTipSet.CreateAndShow(this, tip)?.SetGlobalPosition(new Vector2(GlobalPosition.X, bottom + 20));
    }
    private float LeftTopBarBottom(Control bar, float currentBottom)
    {
        float left = bar.GetGlobalRect().Position.X;
        float width = bar.GetGlobalRect().Size.X;
        float rightSideStart = left + width * .65f;
        foreach (var control in bar.FindChildren("*", "Control", true, false).OfType<Control>())
        {
            if (IsIgnoredTopBarControl(control))
                continue;
            var bounds = control.GetGlobalRect();
            if (bounds.Size.X <= 0 || bounds.Size.Y <= 0 || bounds.Size.X >= width * .45f || bounds.Position.X >= rightSideStart || IsRightTopBarControl(control))
                continue;
            currentBottom = Math.Max(currentBottom, bounds.End.Y);
        }
        return currentBottom;
    }
    private void HideTip() { hovering = false; NHoverTipSet.Remove(this); }
    public override void _Process(double delta) => UpdateCounter();
}

[HarmonyPatch(typeof(NTopBar), nameof(NTopBar._Ready))]
internal static class JigsawTopBarPatch
{
    private static void Postfix(NTopBar __instance)
    {
        JigsawStepCounter.Attach(__instance, __instance.BossIcon, floor: __instance.FloorIcon?.GetNodeOrNull<Label>("FloorNumLabel"), potions: __instance.PotionContainer);
        JigsawGraveyardTimeSlip.Attach(__instance);
    }
}
