using AllMatters.Jigsaw;

internal static class JigsawVaultStaffTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        yield return ("Jigsaw Vault staff node previews are stable and preserve events", StablePreviews);
        yield return ("Jigsaw Vault staff blank channel has no previews", BlankChannel);
        yield return ("Jigsaw Vault staff stock clears cards and relics only", StaffStock);
    }

    private static Task StablePreviews()
    {
        var nodes = Enumerable.Range(1, 32).Select(id => new JigsawNode(id, 1, JigsawRoom.Unknown, new GridPoint(id, 0))).ToArray();
        var first = JigsawVaultStaff.BuildPreviews(nodes, true, 17);
        var second = JigsawVaultStaff.BuildPreviews(nodes, true, 17);
        Check(first.SequenceEqual(second), "Preview assignment must be deterministic by node ID and seed.");
        Check(first.Values.Contains(JigsawRoom.Treasure) && first.Values.Contains(JigsawRoom.Shop) &&
            first.Values.Contains(JigsawRoom.Combat) && first.Values.Contains(JigsawRoom.Unknown), "The preview domain must include all four outcomes.");
        Check(JigsawVaultStaff.PreviewRoom(JigsawRoom.Unknown, first, 1) == first[1], "Preview lookup must use the stable node ID.");
        return Task.CompletedTask;
    }

    private static Task BlankChannel()
    {
        var node = new JigsawNode(7, 1, JigsawRoom.Unknown, new(0, 0));
        Check(JigsawVaultStaff.BuildPreviews([node], false, 1).Count == 0, "A blank ticket must not reveal staff previews.");
        Check(JigsawVaultStaff.PreviewRoom(JigsawRoom.Unknown, null, 7) == JigsawRoom.Unknown, "Without a preview, an event remains a question mark.");
        return Task.CompletedTask;
    }

    private static Task StaffStock()
    {
        var card = new JigsawNativeShopCard(0, 50, false, null, null, [], [], null, null);
        var relic = new JigsawNativeShopRelic(0, 100, null);
        var potion = new JigsawNativeShopPotion(0, 20, null);
        var stock = new JigsawNativeShopStock([card], [card], [relic], [potion], new(30, false));
        var staff = JigsawVaultStaff.RestrictStaffStock(stock);
        Check(staff.CharacterCards[0].Original == null && staff.ColorlessCards[0].Modified == null && staff.Relics[0].Model == null,
            "Staff stock must clear card and relic offers.");
        Check(staff.Potions.Length == 1 && staff.Removal?.Cost == 30, "Staff stock must retain potion and removal offers.");
        return Task.CompletedTask;
    }

    private static void Check(bool condition, string reason)
    {
        if (!condition)
            throw new Exception(reason);
    }
}
