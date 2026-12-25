namespace AllMatters.Jigsaw;

internal static class JigsawShameRegions
{
    internal static bool Eligible(JigsawNode node) => node.ShameMachine == null &&
        node.Room is not (JigsawRoom.Ancient or JigsawRoom.Boss or JigsawRoom.SecondBoss or JigsawRoom.Treasure);

    internal static Dictionary<int, JigsawShameMachine> Assign(IReadOnlyList<JigsawNode> nodes)
    {
        var machines = nodes.Where(n => n.ShameMachine.HasValue).OrderBy(n => n.ShameMachine).ToArray();
        var result = machines.ToDictionary(n => n.Id, n => n.ShameMachine!.Value);
        // Keep each industrial zone as a compact Manhattan cluster.  Ownership is
        // assigned in deterministic machine/id order, while round-robin turns keep
        // the three groups balanced for every remaining-node count.
        var remaining = nodes.Where(Eligible).OrderBy(n => n.Id).ToList();
        var members = machines.ToDictionary(n => n.ShameMachine!.Value, n => new List<JigsawNode> { n });
        for (int round = 0; round < 4; round++)
            foreach (var machine in machines)
            {
                if (remaining.Count == 0)
                    return result;
                var owned = members[machine.ShameMachine!.Value];
                var next = remaining
                    .OrderBy(candidate => owned.Min(member => Distance(member.Center, candidate.Center)))
                    .ThenBy(candidate => candidate.Id)
                    .First();
                result.Add(next.Id, machine.ShameMachine!.Value);
                owned.Add(next);
                remaining.Remove(next);
            }
        return result;
    }

    internal static long Distance(GridPoint a, GridPoint b) =>
        Math.Abs((long)a.X - b.X) + Math.Abs((long)a.Y - b.Y);
}

public sealed partial class JigsawRun
{
    public IReadOnlyDictionary<int, JigsawShameMachine> ShameRegions { get; private set; } =
        System.Collections.ObjectModel.ReadOnlyDictionary<int, JigsawShameMachine>.Empty;

    private void ConfigureShameRegions()
    {
        if (IsShameAct)
            ShameRegions = JigsawShameRegions.Assign(Nodes).AsReadOnly();
    }
}
