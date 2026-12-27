using System.Runtime.Loader;
using AllMatters.Jigsaw;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;
using Ticket = AllMatters.Jigsaw.JigsawVaultTicketFlags;

internal static class JigsawVaultDualTicketTests
{
    private static readonly (Ticket Flags, int Bits, bool Vip, bool Night, bool Staff)[] CasesByTicket =
    [
        (Ticket.None, 0, false, false, false),
        (Ticket.Night, 2, false, true, false),
        (Ticket.Staff | Ticket.Night, 6, false, true, true),
        (Ticket.Vip | Ticket.Staff, 5, true, false, true),
        (Ticket.Vip | Ticket.Night, 3, true, true, false)
    ];

    internal static IEnumerable<(string Name, Func<Task> Test)> Cases()
    {
        yield return ("Jigsaw Vault night adds events monotonically for staff and announcements", NightRoll);
        yield return ("Jigsaw Vault blank, night and dual tickets preserve previews, shops, VIP, tolls and zones", RestoreTickets);
        if (Environment.GetEnvironmentVariable("ALLMATTERS_VAULT_DLL") is { Length: > 0 } path && File.Exists(path))
            yield return ("Jigsaw Vault Workshop ticket bits, encounter multipliers, opening bell and master key", () => Workshop(path));
    }

    private static Task NightRoll()
    {
        var nodes = Enumerable.Range(1, 128).Select(id => new JigsawNode(id, 1, JigsawRoom.Unknown, new(id, 0))).ToArray();
        var edges = nodes.Select(n => new JigsawEdge(0, n.Id)).ToArray();
        var basic = JigsawVaultStaff.BuildPreviews(nodes, true, 17);
        var night = JigsawVaultStaff.BuildPreviews(nodes, true, 17, night: true);
        Check(basic.All(p => night[p.Key] == p.Value || night[p.Key] == JigsawRoom.Unknown) &&
            night.Values.Count(r => r == JigsawRoom.Unknown) > basic.Values.Count(r => r == JigsawRoom.Unknown),
            "Night must add events without changing any other outcome.");
        Check(night.SequenceEqual(JigsawVaultStaff.BuildPreviews(nodes.Reverse(), true, 17, night: true)),
            "Night rolls must be stable across enumeration order.");
        Check(night.SequenceEqual(JigsawVaultStaff.BuildPreviews(nodes, edges, false, 1, 17, night: true)),
            "A one-hop announcement must use the same night rolls.");
        return Task.CompletedTask;
    }

    private static Task RestoreTickets()
    {
        var original = JigsawVaultVipTests.RealRun(fullLayout: true);
        var blank = original.CreateSave();
        var unknown = original.Nodes.Where(n => n.Room == JigsawRoom.Unknown).Select(n => n.Id).ToHashSet();
        int shop = original.Nodes.First(n => n.Room == JigsawRoom.Shop).Id;
        Check(original.Placements.Count == 14 && unknown.Count > 0, "Expected a real 14-piece vault with question marks.");
        foreach (var (flags, bits, vip, night, staff) in CasesByTicket)
        {
            Check((int)flags == bits, $"Unexpected bit layout for {flags}.");
            var run = JigsawRun.Restore(blank);
            run.Settlement = JigsawSettlement.Vault;
            run.SyncVaultTickets(Ticket.None, 0);
            Check(!run.VipTreasureApplied && run.StaffPreviews.Count == 0, "Blank admission must leave choices open.");
            run.SyncVaultTickets(flags, 0);
            Check(run.VipTreasureApplied == vip && (run.VipTreasureNodes.Count > 0) == vip &&
                run.VipTreasureNodes.All(id => run.VaultPreviewRoom(id) == JigsawRoom.Treasure), $"VIP conversion for {flags}.");
            Check(staff ? unknown.SetEquals(run.StaffPreviews.Keys) : run.StaffPreviews.Count == 0, $"Reveal scope for {flags}.");
            int reveal = !staff && night ? run.Nodes.Count : 0;
            run.SyncVaultTickets(flags, reveal);
            var expected = JigsawVaultStaff.BuildPreviews(run.Nodes, run.Edges, staff, reveal, blank.GenerationRandomState, night);
            Check(run.StaffPreviews.OrderBy(p => p.Key).SequenceEqual(expected.OrderBy(p => p.Key)), $"Ticket rolls for {flags}.");

            var card = new JigsawNativeShopCard(0, 50, false, new(), new(), [], [], null, null);
            var stock = new JigsawNativeShopStock([card], [card], [new(0, 100, new())], [new(0, 20, new())], new(30, true));
            var filtered = JigsawVaultStaff.FilterStock(stock, flags);
            run.RecordShopInventory(shop, 1, new([], [], 1, false, [], [], []) { NativeStock = filtered });
            var save = run.CreateSave();
            var restored = JigsawRun.Restore(save);
            restored.Settlement = JigsawSettlement.Vault;
            Check(restored.VipTreasureApplied == vip && restored.VipTreasureNodes.SetEquals(run.VipTreasureNodes) &&
                restored.StaffPreviews.SequenceEqual(run.StaffPreviews), $"Saved effects missing for {flags}.");
            restored.SyncVaultTickets(flags, reveal);
            restored.EnsureVaultPreviews(staff, reveal, seed: 919, night: night);
            Check(restored.VipTreasureApplied == vip && restored.VipTreasureNodes.SetEquals(run.VipTreasureNodes) &&
                restored.StaffPreviews.SequenceEqual(run.StaffPreviews) && restored.SoulGates.SequenceEqual(original.SoulGates) &&
                restored.VaultZones.OrderBy(p => p.Key).SequenceEqual(original.VaultZones.OrderBy(p => p.Key)),
                $"Resync changed saved choices, tolls or zones for {flags}.");
            var saved = restored.GetShopInventory(shop, 1)!.NativeStock!;
            Check((saved.CharacterCards.Single().Original == null) == staff && (saved.ColorlessCards.Single().Modified == null) == staff &&
                (saved.Relics.Single().Model == null) == staff && saved.Potions.Single().Model != null && saved.Removal == stock.Removal,
                $"Shop restrictions or purchases changed for {flags}.");
        }
        return Task.CompletedTask;
    }

    private static Task Workshop(string path)
    {
        var assembly = AssemblyLoadContext.GetLoadContext(typeof(RunState).Assembly)!.LoadFromAssemblyPath(Path.GetFullPath(path));
        Type Vault(string name) => assembly.GetType("TreasureVault." + name, true)!;
        var act = Vault("Core.Acts.TreasureVault");
        var ticket = Vault("Core.VaultAdmissionTicket");
        var key = Vault("Relics.Ancient.VaultMasterKey");
        using var models = JigsawVaultGateTests.InjectModels(assembly, act.FullName!, ticket.FullName!, key.FullName!);
        var player = Player.CreateForNewRun(ModelDb.Character<Ironclad>(), UnlockState.all, 1);
        var run = RunState.CreateForTest([player], acts: [ModelDb.GetById<ActModel>(ModelDb.GetId(act))], seed: "VAULT_DUAL");
        RelicModel Mutable(Type type) => ModelDb.GetById<RelicModel>(ModelDb.GetId(type)).ToMutable();
        var admission = Mutable(ticket);
        player.AddRelicInternal(admission);
        var picks = key.GetMethod("TicketPicks")!;
        Check((int)picks.Invoke(null, [player])! == 1, "Without a key only one pick is allowed.");
        player.AddRelicInternal(Mutable(key));
        Check((int)picks.Invoke(null, [player])! == 2, "The master key grants a second pick.");
        var bell = Vault("Core.Keywords.OpeningBellPower").GetMethod("BellRound", [typeof(IRunState)])!;
        var selector = Vault("Monsters.Encounters.VaultEncounterSelector");
        var weight = selector.GetMethod("Weight")!;
        var nature = Enum.Parse(weight.GetParameters()[1].ParameterType, "Nature");
        var property = ticket.GetProperty("VaultTicketFlags")!;
        int previous = (int)property.GetValue(admission)!;
        try
        {
            foreach (var (flags, bits, vip, night, staff) in CasesByTicket)
            {
                property.SetValue(admission, bits);
                Check(JigsawVaultTickets.ReadFlags(player) == flags && JigsawVaultTickets.TeamFlags(run.Players) == flags &&
                    JigsawVaultStaff.HasStaffTicket(player) == staff, $"Admission flags for {flags}.");
                Check((int)bell.Invoke(null, [run])! == (night ? 1 : 2), $"Opening bell for {flags}.");
                var native = selector.GetMethod("Tickets")!.Invoke(null, [run])!;
                Check(Convert.ToInt32(native) == bits, $"Workshop team flags for {flags}.");
                void Verify(string name, float expected)
                {
                    var encounter = Activator.CreateInstance(Vault("Monsters.Encounters." + name))!;
                    float actual = (float)weight.Invoke(null, [encounter, nature, native])!;
                    Check(actual == expected, $"{name} with {flags} weighed {actual}, expected {expected}.");
                }
                Verify("RaiderCrewElite", vip ? 1.5f : 1f);
                Verify("RatAndMytesWeak", night ? 1.5f : 1f);
                Verify("GlassCaseNormal", staff ? 1.5f : 1f);
                Verify("VaultGuardElite", (vip ? 1.5f : 1f) * (staff ? 1.5f : 1f));
            }
        }
        finally
        {
            property.SetValue(admission, previous);
        }
        return Task.CompletedTask;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }
}
