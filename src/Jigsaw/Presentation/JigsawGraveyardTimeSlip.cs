using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.Capstones;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Runs;

namespace AllMatters.Jigsaw.Presentation;

public partial class JigsawGraveyardTimeSlip : Control
{
    private sealed record Ui(Type Act, Func<IRunState, string> Period, Func<IRunState, int> Left,
        Func<string, string> After, Func<string, string> NameOf, Func<string, string> Rule,
        Func<Control, Control> Build, Func<string, Texture2D?> Icon, Action<Label, int, int> Fit);

    private static readonly FieldInfo LegendField =
        AccessTools.Field(typeof(NMapScreen), "_mapLegend")
        ?? throw new MissingFieldException(typeof(NMapScreen).FullName, "_mapLegend");
    private static readonly FieldInfo RunField =
        AccessTools.Field(typeof(NMapScreen), "_runState")
        ?? throw new MissingFieldException(typeof(NMapScreen).FullName, "_runState");
    private static Ui? ui;
    private static JigsawGraveyardTimeSlip? active;
    private Control? row;
    private (string Period, int Left, string Language) displayed;

    internal static void Install(Type act, Type clock, Func<IRunState, string> period)
    {
        try
        {
            var time = act.Assembly.GetType("Graveyard.Core.GraveyardTimeUi", true)!;
            var souls = act.Assembly.GetType("Graveyard.Core.Souls.GraveyardSoulUi", true)!;
            static MethodInfo Find(Type type, string name, params Type[] args) =>
                type.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.ExactBinding, args)
                ?? throw new MissingMethodException(type.FullName, name);
            var binding = new Ui(act, period,
                Find(clock, "RoomsLeft", typeof(IRunState)).CreateDelegate<Func<IRunState, int>>(),
                Find(clock, "After", typeof(string)).CreateDelegate<Func<string, string>>(),
                Find(time, "Name", typeof(string)).CreateDelegate<Func<string, string>>(),
                Find(time, "Rule", typeof(string)).CreateDelegate<Func<string, string>>(),
                Find(time, "BuildRow", typeof(Control)).CreateDelegate<Func<Control, Control>>(),
                Find(time, "Icon", typeof(string)).CreateDelegate<Func<string, Texture2D?>>(),
                Find(time, "Fit", typeof(Label), typeof(int), typeof(int)).CreateDelegate<Action<Label, int, int>>());
            var refresh = Find(souls, "Refresh", typeof(NMapScreen));
            new Harmony(ModEntry.ModId + ".GraveyardSlip").Patch(refresh,
                postfix: new HarmonyMethod(typeof(JigsawGraveyardTimeSlip), nameof(HideLegacyTimeRow)));
            ui = binding;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Jigsaw retaining the Graveyard legend: {error}");
        }
    }

    private static bool Applies(RunState native) => ui != null &&
        native.Acts.ElementAtOrDefault(native.CurrentActIndex)?.GetType() == ui.Act &&
        JigsawNativeSession.TryGet(native)?.Map != null;

    private static void HideLegacyTimeRow(NMapScreen screen)
    {
        var run = RunField.GetValue(screen) as RunState;
        if (run is null || run.Map == null || JigsawNativeSession.Current == null)
            return;
        (LegendField.GetValue(screen) as Control)?.GetNodeOrNull<Control>("GraveyardTimeRow")?.Hide();
    }

    internal static void Attach(NTopBar bar)
    {
        if (bar.GetNodeOrNull<JigsawGraveyardTimeSlip>("AllMattersGraveyardTime") == null)
            bar.AddChild(new JigsawGraveyardTimeSlip
            {
                Name = "AllMattersGraveyardTime",
                Visible = false,
                MouseFilter = MouseFilterEnum.Pass,
                ProcessMode = ProcessModeEnum.Always
            });
    }

    internal static bool IsOverVisibleSlip(Vector2 viewportPosition)
    {
        var slip = active;
        if (slip == null || !GodotObject.IsInstanceValid(slip) || !slip.Visible || !slip.IsVisibleInTree())
            return false;
        var local = slip.GetGlobalTransformWithCanvas().AffineInverse() * viewportPosition;
        return new Rect2(Vector2.Zero, slip.Size).HasPoint(local);
    }

    internal readonly record struct UiState(
        bool CapstoneInUse = false,
        bool SubmenuOpen = false,
        bool ModalOpen = false,
        bool InspectRelicVisible = false,
        bool InspectCardVisible = false,
        bool MapOpen = false,
        bool EventRoomVisible = false,
        bool EventRoomInEmbeddedCombat = false,
        bool OverlayVisible = false);

    internal Func<UiState>? UiStateProvider { get; set; }

    internal static bool ShouldHideForUiState(in UiState state)
    {
        if (state.CapstoneInUse || state.SubmenuOpen || state.ModalOpen ||
            state.InspectRelicVisible || state.InspectCardVisible)
            return true;
        if (state.MapOpen)
            return false;
        if (state.EventRoomVisible && !state.EventRoomInEmbeddedCombat)
            return true;
        return state.OverlayVisible;
    }

    internal static UiState CaptureUiState()
    {
        var game = NGame.Instance;
        var run = NRun.Instance;
        var global = run?.GlobalUi;
        var eventRoom = run?.EventRoom;
        var overlay = NOverlayStack.Instance?.Peek();
        return new UiState(
            CapstoneInUse: NCapstoneContainer.Instance?.InUse == true,
            SubmenuOpen: global?.SubmenuStack?.Stack?.SubmenusOpen == true,
            ModalOpen: NModalContainer.Instance?.OpenModal != null,
            InspectRelicVisible: VisibleInTree(game?.InspectRelicScreen),
            InspectCardVisible: VisibleInTree(game?.InspectCardScreen),
            MapOpen: global?.MapScreen?.IsOpen == true,
            EventRoomVisible: VisibleInTree(eventRoom),
            EventRoomInEmbeddedCombat: eventRoom?.EmbeddedCombatRoom != null,
            OverlayVisible: overlay is Control overlayControl && VisibleInTree(overlayControl));
    }

    private static bool VisibleInTree(CanvasItem? node) =>
        node is { } value && GodotObject.IsInstanceValid(value) && value.IsVisibleInTree();

    public override void _ExitTree()
    {
        if (ReferenceEquals(active, this))
            active = null;
        if (GodotObject.IsInstanceValid(row))
            NHoverTipSet.Remove(row);
        base._ExitTree();
    }

    public override void _Process(double delta)
    {
        active = this;
        if (ui == null || JigsawNativeSession.Current is not { Map.Phase: JigsawPhase.Ancient or JigsawPhase.Exploring } session ||
            !Applies(session.Native) || GetParent() is not NTopBar bar ||
            bar.Map == null || bar.Deck == null || bar.Pause == null)
        {
            Visible = false;
            if (GodotObject.IsInstanceValid(row))
                NHoverTipSet.Remove(row);
            return;
        }

        if (ShouldHideForUiState(UiStateProvider?.Invoke() ?? CaptureUiState()))
        {
            Visible = false;
            if (GodotObject.IsInstanceValid(row))
                NHoverTipSet.Remove(row);
            return;
        }

        var buttons = bar.Map.GetGlobalRect().Merge(bar.Deck.GetGlobalRect()).Merge(bar.Pause.GetGlobalRect());
        var local = bar.GetGlobalTransform().AffineInverse() * buttons;
        var period = ui.Period(session.Native);
        int left = ui.Left(session.Native);
        var state = (period, left, LocManager.Instance.Language);
        if (row == null)
        {
            row = ui.Build(this);
            row.ShowBehindParent = false;
            row.MouseFilter = MouseFilterEnum.Pass;
            row.Position = new(22, 38);
            Size = new(334, 152);
            if (row.GetNodeOrNull<TextureRect>("Paper") is { Texture: { } texture } paper)
            {
                paper.Position = -row.Position;
                Size = paper.Size = texture.GetSize();
            }
        }
        if (displayed != state)
        {
            row.GetNode<TextureRect>("Icon").Texture = ui.Icon(period);
            row.GetNode<Label>("Title").Text = ui.NameOf(period);
            var rule = row.GetNode<Label>("Rule");
            rule.Text = string.Empty;
            rule.Hide();
            var icon = row.GetNode<Control>("Icon");
            icon.Position = new(icon.Position.X, 18);
            var title = row.GetNode<Label>("Title");
            title.Position = new(title.Position.X, 14);
            var next = row.GetNode<Label>("Next");
            next.Position = new(next.Position.X, 52);
            next.Visible = left > 0;
            if (left > 0)
            {
                var text = new LocString("map", left == 1 ? "GRAVEYARD_TIME.next_one" : "GRAVEYARD_TIME.next");
                text.Add("Rooms", (decimal)left);
                text.Add("Next", ui.NameOf(ui.After(period)));
                next.Text = text.GetFormattedText();
                ui.Fit(next, 17, 12);
            }
            displayed = state;
        }
        float rightEdge = bar.Size.X > 0 ? bar.Size.X : local.End.X;
        Position = new(Math.Max(0, rightEdge - Size.X - 4), local.End.Y + 88);
        Visible = true;
    }
}
