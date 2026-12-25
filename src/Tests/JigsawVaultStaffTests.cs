using AllMatters.Jigsaw;

internal static class JigsawVaultStaffTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        yield return ("Jigsaw Vault staff node previews are stable and preserve events", StablePreviews);
        yield return ("Jigsaw Vault staff blank channel has no previews", BlankChannel);
        yield return ("Jigsaw Vault staff stock clears cards and relics only", StaffStock);
        yield return ("Jigsaw Vault staff closing announcement uses BFS distance", ClosingAnnouncementBfs);
        yield return ("Jigsaw Vault staff resolved room wins over question mark", ResolvedRoomPreview);
        yield return ("Jigsaw Vault staff save round trip validates previews", SaveRoundTrip);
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

    private static Task ClosingAnnouncementBfs()
    {
        var nodes = new[] { new JigsawNode(1, 1, JigsawRoom.Unknown, new(0, 0)), new JigsawNode(2, 1, JigsawRoom.Unknown, new(0, 0)), new JigsawNode(3, 1, JigsawRoom.Unknown, new(0, 0)) };
        var edges = new[] { new JigsawEdge(0, 1), new JigsawEdge(1, 2), new JigsawEdge(2, 3) };
        var previews = JigsawVaultStaff.BuildPreviews(nodes, edges, false, 2, 7);
        Check(previews.ContainsKey(1) && previews.ContainsKey(2) && !previews.ContainsKey(3), "Closing announcement must reveal only nodes within BFS distance.");
        return Task.CompletedTask;
    }

    private static Task ResolvedRoomPreview()
    {
        var previews = new Dictionary<int, JigsawRoom> { [4] = JigsawRoom.Shop };
        Check(JigsawVaultStaff.PreviewRoom(JigsawRoom.Unknown, previews, 4) == JigsawRoom.Shop, "A resolved room must retain its concrete room icon.");
        return Task.CompletedTask;
    }

    private static Task SaveRoundTrip()
    {
        var run = JigsawRun.Create(31);
        run.Settlement = JigsawSettlement.Vault;
        Check(run.ChooseEnd(1, EndChoice.Automatic).Success, "Automatic generation must authorize.");
        var operation = run.AutomaticOperation!;
        var witness = JigsawAutomatic.Solve(run, 0)!;
        Check(run.FinishAutomatic(operation, witness).Success, "Automatic generation must finish.");
        run.EnsureVaultPreviews(true);
        Check(run.CompleteAncient(1).Success && run.Continue(1).Success, "Generated run must enter exploration.");
        if (run.AvailableDestinations.FirstOrDefault(id => run.Nodes.Single(n => n.Id == id).Room == JigsawRoom.Unknown) is int unknown && unknown != 0)
        {
            var entry = run.BeginEnter(unknown)!;
            Check(run.ConfirmEnter(entry.Id).Success, "Unknown node must be enterable.");
            Check(run.RecordResolvedRoom(unknown, JigsawRoom.Shop).Success && run.ResolvedRoom(unknown) == JigsawRoom.Shop,
                "ResolvedRoom must retain the actual room after entry.");
        }
        var save = run.CreateSave();
        var restored = JigsawRun.Restore(save);
        Check(restored.CreateSave().StaffPreviews?.SequenceEqual(save.StaffPreviews!) == true, "Staff previews must survive save restore.");
        var legacy = save with { StaffPreviews = null };
        Check(JigsawRun.Restore(legacy).CreateSave().StaffPreviews == null, "Old saves without previews must remain valid.");
        var invalid = save with { StaffPreviews = new Dictionary<int, JigsawRoom> { [0] = JigsawRoom.Shop } };
        try
        { _ = JigsawRun.Restore(invalid); throw new Exception("Invalid preview node must be rejected."); }
        catch (ArgumentException) { }
        return Task.CompletedTask;
    }

    private static void Check(bool condition, string reason)
    {
        if (!condition)
            throw new Exception(reason);
    }
}
