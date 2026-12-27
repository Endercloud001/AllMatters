using System.Text.Json.Serialization;

namespace AllMatters.Jigsaw;

public readonly record struct GridPoint(int X, int Y)
{
    public static GridPoint operator +(GridPoint a, GridPoint b) => new(a.X + b.X, a.Y + b.Y);
    public GridPoint Rotate() => new(-Y, X);
    public static GridPoint Snap(double x, double y) => new((int)Math.Round(x, MidpointRounding.AwayFromZero), (int)Math.Round(y, MidpointRounding.AwayFromZero));
}
public enum JigsawRoom { Ancient, Combat, Unknown, Elite, Shop, Rest, Treasure, Boss, SecondBoss }
public enum JigsawShape { I, O, T, S, Z, J, L }
public enum JigsawPhase { Editing, Inspecting, Generating, Ancient, Exploring }
public enum EndChoice { Manual, Automatic }
public enum JigsawFailure
{
    None, RuntimeError, UnknownPlayer, PieceUnavailable, NoHeldPiece, CannotEditPaths, InternalPathFixed, ReservedPath, CannotSelectPaths, UnknownNode, EditIncomplete, InspectionUnauthorized, BossUnreachable, BossOverBudget, DisconnectedLayout, BossNotTerminal, BossBlocksOrdinaryRooms, NotEditable, NotAncient, AncientIncomplete, StaleEntry, StaleCompletion, InsufficientClearance, MissingEndpoint, MisalignedPath, InvalidInternalPath, InvalidExternalEndpoint, InvalidExternalGap, OccupiedPort, IntersectingPaths, PathThroughNode, TooManyPairPaths, ShameMachineRequirements
}
public readonly record struct JigsawResult(bool Success, string Reason = "", JigsawFailure Failure = JigsawFailure.None)
{
    public static JigsawResult Ok => new(true);
    public static JigsawResult Reject(JigsawFailure failure) => new(false, failure.ToString(), failure);
    public static JigsawResult Reject(string detail) => new(false, detail, JigsawFailure.RuntimeError);
}
[method: System.Text.Json.Serialization.JsonConstructor]
public sealed record JigsawPieceNode(int Id, GridPoint Offset, JigsawRoom Room, JigsawRoom OriginalRoom)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JigsawShameMachine? ShameMachine { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EncounterEntry { get; init; }
    public JigsawPieceNode(int id, GridPoint offset, JigsawRoom room) : this(id, offset, room, room) { }
}
public sealed record JigsawEdge(int First, int Second, bool Internal = false)
{
    public bool Connects(int a, int b) => First == a && Second == b || First == b && Second == a;
    public bool Touches(int id) => First == id || Second == id;
}
public sealed record JigsawPiece(int Id, JigsawShape Shape, IReadOnlyList<JigsawPieceNode> Nodes, IReadOnlyList<JigsawEdge> InternalEdges);
public sealed record JigsawPlacement(int PieceId, GridPoint Anchor, int Rotation);
public sealed record JigsawNode(int Id, int? PieceId, JigsawRoom Room, GridPoint Center)
{
    public JigsawShameMachine? ShameMachine { get; init; }

    public int Radius => Room is JigsawRoom.Ancient or JigsawRoom.Boss or JigsawRoom.SecondBoss ? 1 : 0;
}
public sealed record JigsawHolding(int PieceId, int Rotation);
public sealed record JigsawEnterAttempt(long Id, int NodeId)
{
    public JigsawEdge? SourceEdge { get; init; }
}
public enum JigsawGateKind { Soul, VaultToll }
public sealed record JigsawSoulGate(int First, int Second, bool Used = false, JigsawGateKind Kind = JigsawGateKind.Soul)
{
    public bool Connects(int first, int second) => First == first && Second == second || First == second && Second == first;
    public bool Touches(int id) => First == id || Second == id;
}
public sealed record JigsawSave(
    [property: JsonRequired] JigsawPiece[] Pool,
    [property: JsonRequired] JigsawPlacement[] Placements,
    [property: JsonRequired] JigsawEdge[] ExternalEdges,
    [property: JsonRequired] JigsawPhase Phase,
    [property: JsonRequired] int Budget,
    [property: JsonRequired] ulong[] Players,
    [property: JsonRequired] int Steps,
    [property: JsonRequired] int FirstProgress,
    [property: JsonRequired] int[] Visited,
    [property: JsonRequired] int[] Completed,
    [property: JsonRequired] int? CurrentNode,
    [property: JsonRequired] JigsawEnterAttempt? PendingEntry,
    [property: JsonRequired] long NextEntry,
    [property: JsonRequired] ulong[] AncientCompleted)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsShameAct { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool IsJourneyAct { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool JourneyHighAscension { get; init; }

    public int StepRelicBonus { get; init; }
    public ulong[]? OriginalPlayers { get; init; }
    public JigsawLayout? AutomaticWitness { get; init; }
    public JigsawAutomaticOperation? AutomaticOperation { get; init; }
    [JsonRequired] public ulong GenerationRandomState { get; init; } = 1;
    public ulong DestinationRandomState { get; init; } = 1;
    public Dictionary<int, JigsawRoom>? ResolvedRooms { get; init; }
    public Dictionary<string, object>? ShopStates { get; init; }
    public JigsawHuntingState? Hunting { get; init; }
    public JigsawQuestMarkers? QuestMarkers { get; init; }
    public JigsawSoulGate[]? SoulGates { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<int, JigsawShameMachine>? ShameRegions { get; init; }
    public Dictionary<int, JigsawVaultZoneType>? VaultZones { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JigsawJourneyRailwayState? JourneyRailways { get; init; }
    /// Null means VIP conversion has not run. An empty array is an applied zero-result conversion.
    public int[]? VipTreasureNodes { get; init; }
    // Deterministic previews for previously opaque Vault nodes. Unknown is an
    // intentional value here and means that the node remains an event.
    public Dictionary<int, JigsawRoom>? StaffPreviews { get; init; }
    [JsonIgnore] public Dictionary<int, JigsawRoom>? VaultStaffPreviews => StaffPreviews;
}
public sealed record JigsawAutomaticOperation(string Algorithm, int ExpansionBudget, int[] CandidateOrder, ulong RandomState);

// Shop inventory per player per node
public sealed record JigsawShopInventory(
    JigsawShopCard[] Cards,
    JigsawShopRelic[] Relics,
    int PurgeUsedCount,
    bool PurgeAvailable,
    Dictionary<string, int> OriginalPrices,
    Dictionary<string, bool> Promotions,
    HashSet<string> SoldOut)
{
    public JigsawNativeShopStock? NativeStock { get; init; }
}

public sealed record JigsawShopCard(
    string ModelId,
    int SlotIndex,
    bool IsUpgraded,
    string? EnchantmentId,
    int OriginalPrice);

public sealed record JigsawShopRelic(
    string ModelId,
    int SlotIndex,
    Dictionary<string, object>? NativeState,
    int OriginalPrice);
