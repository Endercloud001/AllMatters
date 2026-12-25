using Godot;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Nodes.HoverTips;

namespace AllMatters.Jigsaw.Presentation;

public partial class JigsawScreen
{
    private Control? vaultTipOwner, vaultMapAnchor;
    private string? vaultTipKey;

    private void ClearVaultTip()
    {
        if (vaultTipOwner != null && GodotObject.IsInstanceValid(vaultTipOwner))
            NHoverTipSet.Remove(vaultTipOwner);
        vaultTipOwner = null;
        vaultTipKey = null;
    }

    private void ShowVaultTip(Control owner, string key, Func<HoverTip> create) =>
        ShowMapTips(owner, key, () => [create()]);

    private void ShowMapTips(Control owner, string key, Func<IEnumerable<IHoverTip>> create)
    {
        if (vaultTipOwner == owner && vaultTipKey == key)
            return;
        ClearVaultTip();
        NHoverTipSet.CreateAndShow(owner, create(), HoverTip.GetHoverTipAlignment(owner, .75f));
        vaultTipOwner = owner;
        vaultTipKey = key;
    }

    private bool TryShowVaultMapTip(Vector2 mouse)
    {
        if (Hit(mouse) is { } node)
        {
            if (map.IsVipTreasure(node.Id))
                return ShowAt(GridToCanvas(node.Center), $"VIP_{node.Id}", VipTip);
            if (node.Room == JigsawRoom.Unknown && !map.Visited.Contains(node.Id) && map.StaffPreviews.TryGetValue(node.Id, out var preview))
                return ShowAt(GridToCanvas(node.Center), $"Staff_{node.Id}_{preview}", () => StaffTip(preview));
        }
        return JigsawVaultZoneVisuals.Hit(map, mouse, GridToCanvas, Cell) is { } type &&
            ShowAt(mouse, $"Zone_{type}", () => ZoneTip(type));

        bool ShowAt(Vector2 center, string key, Func<HoverTip> create)
        {
            ShowVaultTip(MapAnchor(center), key, create);
            return true;
        }
    }

    private Control MapAnchor(Vector2 center)
    {
        if (vaultMapAnchor == null)
        {
            vaultMapAnchor = new Control { Name = "RegionMapTip", MouseFilter = MouseFilterEnum.Ignore };
            canvas.AddChild(vaultMapAnchor);
        }
        vaultMapAnchor.Size = Vector2.One * Cell;
        vaultMapAnchor.Position = center - vaultMapAnchor.Size / 2;
        return vaultMapAnchor;
    }

    private bool TryShowShameTip(Vector2 mouse, bool enabled)
    {
        var node = enabled ? Hit(mouse) : null;
        if (JigsawShameRegionVisuals.Hit(map, CanvasToGrid(mouse), enabled, node) is not { } kind)
            return false;
        string name = JigsawShameMachines.Name(kind);
        ShowMapTips(MapAnchor(node == null ? mouse : GridToCanvas(node.Center)), $"Shame_{kind}_{node?.Id}", () =>
        {
            var localized = new LocString("modifiers", JigsawShameMachines.TitleKey(kind));
            var tips = (localized.Exists() ? JigsawShameRegionNative.Tips(map, kind) : null) ??
                [new HoverTip(FallbackTitle($"{name}工业区"), $"摧毁{name}机房的设施可使本区停机，解除区域效果并削弱首领。")];
            if (node != null)
                tips.Insert(0, new HoverTip(FallbackTitle($"{name}机房"), JigsawShameMachineVisuals.Tooltip(kind)));
            return tips;
        });
        return true;
    }

    private static LocString FallbackTitle(string title)
    {
        var text = new LocString("static_hover_tips", "AM_JIGSAW_VAULT_FALLBACK.title");
        text.Add("Title", title);
        return text;
    }

    private HoverTip TollTip(JigsawSoulGate gate, bool affordable)
    {
        var title = new LocString("map", "VAULT_TOLL.title");
        var price = new LocString("map", "VAULT_TOLL.description");
        price.Add("Price", 20m);
        var status = gate.Used ? new LocString("map", "VAULT_TOLL.used") :
            !affordable ? new LocString("map", "VAULT_TOLL.locked") : null;
        var body = price.Exists() && (status == null || status.Exists())
            ? price.GetFormattedText() + (status == null ? "" : "\n" + status.GetFormattedText())
            : DescribeGate(gate, map.SoulParty, true).Description;
        return new HoverTip(title.Exists() ? title : FallbackTitle("收费通路"), body, LoadTollTag());
    }

    private static HoverTip VipTip()
    {
        const string prefix = "VAULT_ADMISSION_TICKET.tickets.VIP.";
        var title = new LocString("relics", prefix + "title");
        var body = new LocString("relics", prefix + "description");
        var icon = LoadCached(ref vipLoaded, ref vipTicket, "res://images/atlases/relic_atlas.sprites/vault_ticket_vip.tres");
        return new HoverTip(title.Exists() ? title : FallbackTitle("VIP 宝箱"),
            body.Exists() ? body.GetFormattedText() : "VIP 票将此处的普通战斗替换为宝箱。", icon);
    }

    private static HoverTip StaffTip(JigsawRoom room)
    {
        var (kind, label) = room switch
        {
            JigsawRoom.Combat => ("MONSTER", "普通战斗"),
            JigsawRoom.Shop => ("SHOP", "商店"),
            JigsawRoom.Treasure => ("TREASURE", "宝箱"),
            _ => ("EVENT", "事件")
        };
        var title = new LocString("map", "VAULT_REVEALED.title");
        var body = new LocString("map", "VAULT_REVEALED." + kind);
        return new HoverTip(title.Exists() ? title : FallbackTitle("员工预览"),
            body.Exists() ? body.GetFormattedText() : $"此处是{label}。", null);
    }

    private static HoverTip ZoneTip(JigsawVaultZoneType type)
    {
        var prefix = "VAULT_ZONE." + JigsawVaultZoneVisuals.Key(type) + ".";
        var title = new LocString("map", prefix + "title");
        var rule = new LocString("map", prefix + "rule");
        var reward = new LocString("map", prefix + "reward");
        var footer = new LocString("map", "VAULT_ZONE.footer");
        if (title.Exists() && rule.Exists() && reward.Exists() && footer.Exists())
            return new HoverTip(title, rule.GetFormattedText() + "\n" + reward.GetFormattedText() + "\n" + footer.GetFormattedText(), null);
        var fallback = JigsawVaultZoneVisuals.Description(type);
        return new HoverTip(FallbackTitle(fallback.Split('：')[0]), fallback, null);
    }
}
