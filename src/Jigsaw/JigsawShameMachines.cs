namespace AllMatters.Jigsaw;

public enum JigsawShameMachine { Furnace = 1, Traction = 2, Archive = 3 }

internal static class JigsawShameMachines
{
    private const string ActType = "TheShame.Core.ShameAct";
    private const int RequiredNeighbors = 9;
    internal static readonly IReadOnlyList<JigsawShameMachine> Kinds = Array.AsReadOnly(Enum.GetValues<JigsawShameMachine>());

    internal static bool IsShameAct(Type? actType) => actType?.FullName == ActType;

    internal static string Name(JigsawShameMachine kind) => kind switch
    {
        JigsawShameMachine.Furnace => "熔炉",
        JigsawShameMachine.Traction => "牵引",
        JigsawShameMachine.Archive => "档案",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    internal static string TitleKey(JigsawShameMachine kind) => $"SHAME_{kind.ToString().ToUpperInvariant()}.title";

    internal static bool InWitnessPiece(int pieceId) => pieceId is >= 1 and <= 5;

    internal static IReadOnlyList<JigsawPiece> Mark(IReadOnlyList<JigsawPiece> pool)
    {
        var candidates = pool.Where(piece => InWitnessPiece(piece.Id))
            .SelectMany(piece => piece.Nodes.Where(node => node.OriginalRoom == JigsawRoom.Combat)
                .Select((node, index) => (Node: node, Index: index)))
            .OrderBy(candidate => candidate.Index).Take(Kinds.Count).Select(candidate => candidate.Node.Id);
        var markers = candidates.Zip(Kinds).ToDictionary(pair => pair.First, pair => pair.Second);
        return Array.AsReadOnly(pool.Select(piece => piece with
        {
            Nodes = Array.AsReadOnly(piece.Nodes.Select(node => markers.TryGetValue(node.Id, out var kind)
                ? node with { ShameMachine = kind } : node).ToArray())
        }).ToArray());
    }

    internal static bool ValidPool(IEnumerable<JigsawPiece> pool, bool isShameAct)
    {
        var marked = pool.SelectMany(piece => piece.Nodes.Where(node => node.ShameMachine != null)
            .Select(node => (PieceId: piece.Id, Node: node))).ToArray();
        if (!isShameAct)
            return marked.Length == 0;
        return marked.Length == Kinds.Count && marked.All(entry => InWitnessPiece(entry.PieceId) &&
            entry.Node.OriginalRoom == JigsawRoom.Combat && entry.Node.Room == JigsawRoom.Combat) &&
            Kinds.All(kind => marked.Count(entry => entry.Node.ShameMachine == kind) == 1);
    }

    internal static JigsawResult Inspect(IReadOnlyList<JigsawNode> nodes)
    {
        var missing = Kinds.Where(kind => nodes.All(node => node.ShameMachine != kind)).Select(Name).ToArray();
        if (missing.Length > 0)
            return new(false, $"缺少机房：{string.Join("、", missing)}。", JigsawFailure.ShameMachineRequirements);
        if (nodes.Count(node => node.ShameMachine != null) != Kinds.Count)
            return new(false, "机房标记重复。", JigsawFailure.ShameMachineRequirements);
        int eligible = nodes.Count(node => node.ShameMachine == null &&
            node.Room is not (JigsawRoom.Ancient or JigsawRoom.Boss or JigsawRoom.SecondBoss or JigsawRoom.Treasure));
        return eligible < RequiredNeighbors
            ? new(false, $"机房邻居还差 {RequiredNeighbors - eligible} 个。", JigsawFailure.ShameMachineRequirements)
            : JigsawResult.Ok;
    }
}

public sealed partial class JigsawRun
{
    public bool IsShameAct { get; internal init; }
}
