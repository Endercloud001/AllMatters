namespace AllMatters.Jigsaw;

internal interface IJigsawSoulParty
{
    bool CanPay();
    Task<Action?> TryPay();
}

public sealed partial class JigsawRun
{
    private readonly List<JigsawSoulGate> soulGates = [];
    internal IReadOnlyList<JigsawSoulGate> SoulGates => soulGates.AsReadOnly();
    internal IJigsawSoulParty? SoulParty { get; set; }
    internal bool PaymentPending => PendingEntry?.SourceEdge is { } edge && ClosedGate(edge) != null;

    private static int Other(JigsawEdge edge, int node) => edge.First == node ? edge.Second : edge.First;
    private JigsawSoulGate? ClosedGate(JigsawEdge edge) =>
        soulGates.Find(g => !g.Used && g.Connects(edge.First, edge.Second));

    private void ConfigureSoulGates()
    {
        if (SoulParty != null)
            soulGates.AddRange(SelectSoulGates(Nodes, Edges, Budget));
    }

    internal static IEnumerable<JigsawSoulGate> SelectSoulGates(IReadOnlyList<JigsawNode> nodes,
        IReadOnlyList<JigsawEdge> edges, int budget, JigsawSoulGate[]? saved = null)
    {
        int boss = nodes.Single(n => n.Room == JigsawRoom.Boss).Id;
        var distances = nodes.ToDictionary(n => n.Id, n => Distance(0, n.Id, edges));
        var targets = nodes.Where(n => n.Room == JigsawRoom.Rest && distances[n.Id] >= 5)
            .Select(n => n.Id).Order().ToArray();
        var free = edges.ToList();
        var occupied = new HashSet<int>();
        int count = 0;
        foreach (int rest in targets)
        {
            if (count == 4)
                break;
            var adjacent = edges.Where(e => e.Touches(rest)).ToArray();
            foreach (var edge in adjacent.OrderBy(e => Other(e, rest)))
            {
                int next = Other(edge, rest);
                if (adjacent.Length > 1 && distances[next] <= distances[rest] ||
                    occupied.Contains(rest) || occupied.Contains(next))
                    continue;
                var gate = saved?.SingleOrDefault(g => g.Connects(rest, next));
                if (saved != null && gate == null)
                    continue;
                free.Remove(edge);
                int cost = Distance(0, boss, free);
                if (cost == int.MaxValue || cost > budget)
                {
                    free.Add(edge);
                    continue;
                }
                occupied.Add(rest);
                if (targets.Contains(next))
                    occupied.Add(next);
                count++;
                yield return gate ?? new(Math.Min(rest, next), Math.Max(rest, next));
                break;
            }
        }
    }

    private void RestoreSoulGates(JigsawSoulGate[]? saved)
    {
        if (saved is not { Length: > 0 })
            return;
        if (Phase is not (JigsawPhase.Ancient or JigsawPhase.Exploring) || saved.Length > 4 ||
            saved.Any(g => g == null || g.Used && (!visited.Contains(g.First) || !visited.Contains(g.Second))) ||
            saved.DistinctBy(g => (Math.Min(g.First, g.Second), Math.Max(g.First, g.Second))).Count() != saved.Length)
            throw new ArgumentException("Invalid soul gates.");
        soulGates.AddRange(SelectSoulGates(Nodes, Edges, Budget, saved));
        if (soulGates.Count != saved.Length)
            throw new ArgumentException("Invalid soul gate layout.");
        if (PendingEntry is { } pending)
        {
            var approaches = Edges.Where(e => e.Touches(pending.NodeId) && completed.Contains(Other(e, pending.NodeId)))
                .OrderBy(e => ClosedGate(e) != null).ThenBy(e => Other(e, pending.NodeId));
            if (pending.SourceEdge == null || approaches.FirstOrDefault() != pending.SourceEdge)
                throw new ArgumentException("Invalid soul gate approach.");
        }
    }

    private Action? undoPayment;
    internal bool PaymentStarted { get; private set; }
    internal bool PaymentReady => undoPayment != null;

    internal async Task<bool> PayForEntry(long attempt)
    {
        if (PaymentStarted || PendingEntry?.Id != attempt || !PaymentPending || SoulParty == null || HasDeferredAncient)
            return false;
        PaymentStarted = true;
        var undo = await SoulParty.TryPay();
        if (!PaymentStarted || PendingEntry?.Id != attempt || HasDeferredAncient)
        {
            undo?.Invoke();
            return false;
        }
        undoPayment = undo;
        return undo != null;
    }

    internal void RollbackPayment()
    {
        PaymentStarted = false;
        var undo = undoPayment;
        undoPayment = null;
        undo?.Invoke();
    }

    private bool OpenSoulGate(JigsawEnterAttempt pending)
    {
        if (pending.SourceEdge is not { } edge || ClosedGate(edge) is not { } gate)
            return true;
        if (!PaymentReady)
            return false;
        soulGates[soulGates.IndexOf(gate)] = gate with { Used = true };
        undoPayment = null;
        PaymentStarted = false;
        return true;
    }
}
