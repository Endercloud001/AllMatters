namespace AllMatters.Jigsaw;

internal static class JigsawSaveValidation
{
    internal static void ValidateShameRegions(JigsawSave save, IReadOnlyList<JigsawNode> nodes)
    {
        var regions = save.ShameRegions;
        if (!save.IsShameAct || save.Phase is not (JigsawPhase.Ancient or JigsawPhase.Exploring))
        {
            if (regions != null)
                throw new ArgumentException("Unexpected Shame regions.", nameof(save));
            return;
        }
        int neighbors = Math.Min(12, nodes.Count(JigsawShameRegions.Eligible));
        if (regions == null || regions.Count != neighbors + 3 ||
            nodes.Any(n => n.ShameMachine is { } machine && regions.GetValueOrDefault(n.Id) != machine) ||
            nodes.Count(n => JigsawShameRegions.Eligible(n) && regions.ContainsKey(n.Id)) != neighbors ||
            JigsawShameMachines.Kinds.Any(kind => regions.Values.Count(value => value == kind) !=
                1 + neighbors / 3 + ((int)kind <= neighbors % 3 ? 1 : 0)))
            throw new ArgumentException("Invalid Shame regions.", nameof(save));
    }

    public static void Validate(JigsawSave save)
    {
        void Require(bool condition, string reason)
        { if (!condition) throw new ArgumentException(reason, nameof(save)); }
        Require(save.StepRelicBonus is 0 or 3 && save.Budget >= save.StepRelicBonus, "Invalid step relic bonus.");
        Require(Enum.IsDefined(save.Phase), "Unknown phase.");
        Require(save.Hunting is { RemainingSteps: >= 0 }, "Missing or invalid hunting state.");
        Require(save.Hunting!.RootHunted == false || save.CurrentNode != null, "Punished root requires a current room.");
        Require(!save.Hunting.BossOnTime || save.Hunting.BossChecked, "Invalid on-time Boss result.");
        Require(save.DestinationRandomState != 0, "Invalid destination random state.");
        if (save.AutomaticOperation != null || save.Phase == JigsawPhase.Generating)
            Require(save.GenerationRandomState != 0 && save.AutomaticOperation is { Algorithm: JigsawAutomatic.Algorithm, ExpansionBudget: >= 0, RandomState: > 0 } operation && operation.CandidateOrder.Order().SequenceEqual(save.Pool.Select(p => p.Id).Order()), "Unsupported or incomplete authorized generation input.");
        Require(save.Pool.Length == 14 && Enum.GetValues<JigsawShape>().All(s => save.Pool.Count(p => p.Shape == s) == 2), "Checkpoint must preserve the fourteen-piece pool.");
        Require(save.Pool.All(p => p.Nodes.Count == 4), "Each piece must have four nodes.");
        var all = save.Pool.SelectMany(p => p.Nodes).ToArray();
        if (save.QuestMarkers is { } markers)
        {
            var placed = save.Placements.Select(p => p.PieceId).ToHashSet();
            var nodes = save.Pool.Where(p => placed.Contains(p.Id)).SelectMany(p => p.Nodes).ToArray();
            Require(markers.SpoilsNode == null || markers.SpoilsFinalized && nodes.Any(n => n.Id == markers.SpoilsNode && n.Room == JigsawRoom.Treasure), "Invalid shared Spoils marker.");
            Require(!markers.NoChestRemovalPending || markers.SpoilsFinalized && markers.SpoilsNode == null && save.Phase == JigsawPhase.Ancient, "Invalid pending Spoils removal.");
            Require(markers.FurNodes == null || markers.FurNodes.Length <= 8 && markers.FurNodes.Distinct().Count() == markers.FurNodes.Length && markers.FurNodes.All(id => nodes.Any(n => n.Id == id && n.Room is JigsawRoom.Combat or JigsawRoom.Elite)), "Invalid shared FurCoat markers.");
            Require(markers.PaidOwners != null && markers.PaidOwners.Distinct().Count() == markers.PaidOwners.Length && markers.PaidOwners.All(id => (save.OriginalPlayers ?? save.Players).Contains(id)) && (markers.PaidOwners.Length == 0 || markers.SpoilsNode != null), "Invalid shared Spoils settlement.");
        }
        Require(save.Pool.Select(p => p.Id).Distinct().Count() == 14 && all.Select(n => n.Id).Distinct().Count() == 56 && all.All(n => n.Id != 0), "Piece and node IDs must be unique.");
        var quota = new Dictionary<JigsawRoom, int> { [JigsawRoom.Combat] = 20, [JigsawRoom.Unknown] = 16, [JigsawRoom.Elite] = 6, [JigsawRoom.Shop] = 4, [JigsawRoom.Rest] = 6, [JigsawRoom.Treasure] = 4 };
        Require(all.All(n => quota.ContainsKey(n.OriginalRoom)) && quota.All(q => all.Count(n => n.OriginalRoom == q.Key) == q.Value), "Original room quota is invalid.");
        Require(JigsawShameMachines.ValidPool(save.Pool, save.IsShameAct), "Invalid Shame machine rooms.");
        Require(save.IsJourneyAct || !save.JourneyHighAscension, "Journey high ascension flag requires a Journey act.");
        var placedIds = save.Pool.Where(p => save.Placements.Any(v => v.PieceId == p.Id)).SelectMany(p => p.Nodes).Select(n => n.Id).Append(0).ToHashSet();
        var bosses = new JigsawBossPlan(all, save.IsJourneyAct, save.JourneyHighAscension);
        if (save.IsJourneyAct)
        {
            Require(bosses.First.Count == 1 && bosses.Second.Count == 1, "Journey requires two independent Boss nodes.");
            Require(bosses.Encounters.Count == 2 && bosses.Encounters.Values.Distinct().Count() == 2, "Journey Boss encounters must be bound independently.");
            if (save.Phase is JigsawPhase.Ancient or JigsawPhase.Exploring)
            {
                var rails = save.JourneyRailways ?? throw new ArgumentException("Missing finalized Journey railway.", nameof(save));
                var placedPieces = save.Pool.Where(piece => save.Placements.Any(placement => placement.PieceId == piece.Id));
                var placedEdges = placedPieces.SelectMany(piece => piece.InternalEdges).Concat(save.ExternalEdges).ToArray();
                Require(bosses.HasIndependentRoutes(placedEdges) && bosses.IndependentRoutesWithin(placedEdges, save.Budget), "Journey Boss routes must be independently reachable within budget.");
                int target = bosses.Second.Single();
                Require(rails.Branches is { Length: 2 } && rails.Branches.All(path =>
                    path is { Length: >= 2 } && path[0] != 0 && path[^1] == target &&
                    path.Distinct().Count() == path.Length && path.All(id => placedIds.Contains(id) && !bosses.First.Contains(id))) &&
                    rails.Branches[0][0] != rails.Branches[1][0], "Invalid Journey railway branches.");
                var expected = JigsawJourneyRailways.Describe(rails.Branches[0], rails.Branches[1]);
                Require(rails.RailEdges != null && rails.RailEdges.Length == expected.RailEdges.Length &&
                    expected.RailEdges.All(e => placedEdges.Any(link => link.Connects(e.First, e.Second)) &&
                        rails.RailEdges.Any(link => link != null && link.Connects(e.First, e.Second))), "Invalid Journey railway edges.");
                Require(rails.Stations != null && rails.Stations.SequenceEqual(expected.Stations), "Invalid Journey railway stations.");
                Require(rails.Junctions != null && rails.Junctions.SequenceEqual(expected.Junctions), "Invalid Journey railway junctions.");
            }
        }
        Require(save.JourneyRailways == null || save.IsJourneyAct && save.Phase is JigsawPhase.Ancient or JigsawPhase.Exploring,
            "Unexpected railway state.");
        Require(save.IsJourneyAct || bosses.First.Count == 1 && bosses.Second.Count <= 1 ||
            bosses.First.Count == 2 && bosses.Second.Count == 0 ||
            bosses.First.Count is 2 or 3 && bosses.First.Count + bosses.Second.Count == 4, "Invalid Boss count.");
        if (bosses.Parallel || bosses.Encounters.Count > 0)
        {
            var slots = bosses.First.Concat(bosses.Second).ToHashSet();
            Require((save.IsJourneyAct || bosses.Second.Count == 0 || bosses.Cross) && slots.SetEquals(bosses.Encounters.Keys) && bosses.Encounters.Values.All(id => !string.IsNullOrWhiteSpace(id)) &&
                bosses.Encounters.Values.Distinct().Count() == slots.Count, "Invalid Boss encounter bindings.");
            if (bosses.Cross && !save.IsJourneyAct)
            {
                Require(save.Hunting.BossChecked == bosses.First.Overlaps(save.Visited) &&
                    save.Visited.Count(bosses.Second.Contains) <= 1 &&
                    (!bosses.Second.Overlaps(save.Visited) || bosses.First.Overlaps(save.Completed)) &&
                    slots.Where(save.Visited.Contains).All(id => save.Completed.Contains(id) != (save.CurrentNode == id)) &&
                    (!bosses.First.Overlaps(save.Completed) || save.CurrentNode == null || bosses.Second.Contains(save.CurrentNode.Value)),
                    "Invalid four-boss victory sequence.");
            }
            if (save.IsJourneyAct)
                Require(save.Hunting.BossChecked == bosses.All.Any(save.Visited.Contains) &&
                    save.Visited.Count(bosses.All.Contains) <= (save.JourneyHighAscension ? 2 : 1) &&
                    save.Completed.Count(bosses.All.Contains) <= (save.JourneyHighAscension ? 2 : 1) &&
                    bosses.All.Where(save.Visited.Contains).All(id => save.Completed.Contains(id) != (save.CurrentNode == id)) &&
                    (!save.JourneyHighAscension || save.CurrentNode == null || !bosses.IsBoss(save.CurrentNode.Value) || save.Completed.Count(bosses.All.Contains) <= 1),
                    "Invalid Journey Boss victory progress.");
            Require(save.Visited.Count(bosses.First.Contains) <= 1 && save.SoulGates is not { Length: > 0 }, "Invalid parallel Boss progress.");
        }
        foreach (var piece in save.Pool)
        {
            var ids = piece.Nodes.Select(n => n.Id).ToHashSet();
            Require(piece.Nodes[0].Offset == new GridPoint(0, 0), "Rotation anchor must be the first fixed node.");
            Require(piece.Nodes.Count(n => n.OriginalRoom == JigsawRoom.Rest) <= 1 && piece.Nodes.Select(n => n.OriginalRoom).Distinct().Count() > 1, "Invalid original piece room allocation.");
            Require(piece.Nodes.All(n => n.Room == n.OriginalRoom || n.Room is JigsawRoom.Boss or JigsawRoom.SecondBoss && n.OriginalRoom is JigsawRoom.Combat or JigsawRoom.Unknown or JigsawRoom.Elite), "Illegal Boss replacement.");
            Require(piece.InternalEdges.All(e => e.Internal && ids.Contains(e.First) && ids.Contains(e.Second) && e.First != e.Second), "Invalid internal edge.");
            Require(piece.InternalEdges.Select(e => (Math.Min(e.First, e.Second), Math.Max(e.First, e.Second))).Distinct().Count() == piece.InternalEdges.Count, "Duplicate internal edge.");
            foreach (var edge in piece.InternalEdges)
            {
                var a = piece.Nodes.Single(n => n.Id == edge.First).OriginalRoom;
                var b = piece.Nodes.Single(n => n.Id == edge.Second).OriginalRoom;
                Require(a != b || a is not (JigsawRoom.Elite or JigsawRoom.Shop or JigsawRoom.Rest or JigsawRoom.Treasure), "Forbidden original internal neighbors.");
            }
            var seen = new HashSet<int> { piece.Nodes[0].Id };
            for (int i = 0; i < 4; i++)
                foreach (var e in piece.InternalEdges)
                    if (seen.Contains(e.First) || seen.Contains(e.Second))
                    { seen.Add(e.First); seen.Add(e.Second); }
            Require(seen.Count == 4, "Piece internal paths must be connected.");
            var geometry = JigsawGeometry.Validate(piece.Nodes.Select(n => new JigsawNode(n.Id, piece.Id, n.Room, n.Offset)).ToArray(), piece.InternalEdges);
            Require(geometry.Success, geometry.Reason);
            int bossCount = piece.Nodes.Count(n => n.Room is JigsawRoom.Boss or JigsawRoom.SecondBoss);
            int spacing = bossCount == 0 ? 2 : bossCount == 1 ? 3 : 4;
            Require(piece.InternalEdges.All(e =>
            {
                var a = piece.Nodes.Single(n => n.Id == e.First).Offset;
                var b = piece.Nodes.Single(n => n.Id == e.Second).Offset;
                int gap = bossCount == 2 && bosses.Parallel && bosses.First.Contains(e.First) != bosses.First.Contains(e.Second) ? 3 : spacing;
                return (a.X == b.X || a.Y == b.Y) && Math.Abs((long)a.X - b.X) + Math.Abs((long)a.Y - b.Y) == gap;
            }), "Internal paths must follow adjacent skeleton cells at the required room spacing.");
        }
        if (bosses.Cross && !save.IsJourneyAct)
        {
            var piece = save.Pool.SingleOrDefault(p => p.Id == 0);
            bool funnel = bosses.First.Count == 3;
            GridPoint[] expected = funnel
                ? [new(0, 0), new(4, 4), new(8, 0), new(4, 0)]
                : [new(0, 0), new(4, 0), new(0, 4), new(4, 4)];
            Require(piece != null && piece.Shape == (funnel ? JigsawShape.T : JigsawShape.O) &&
                piece.Nodes.Select(n => n.Id).SequenceEqual([1, 2, 3, 4]) &&
                piece.Nodes.Select(n => n.Offset).SequenceEqual(expected) &&
                bosses.First.SetEquals(Enumerable.Range(1, funnel ? 3 : 2)) &&
                bosses.Second.SetEquals(funnel ? [4] : [3, 4]) && piece.InternalEdges.Count == (funnel ? 3 : 4),
                "Invalid four-boss piece.");
        }
        else if (bosses.Parallel)
        {
            var pair = save.Pool.FirstOrDefault(p => p.Id == 0);
            Require(pair != null && pair.Shape == JigsawShape.I && bosses.First.SetEquals([3, 4]) &&
                pair.Nodes.Select(n => n.Id).SequenceEqual([1, 2, 3, 4]) &&
                pair.InternalEdges.Any(e => e.Connects(2, 3)) && pair.InternalEdges.Any(e => e.Connects(3, 4)),
                "Parallel first bosses must occupy the two end slots.");
        }
        else
        {
            var firstBoss = all.Single(n => n.Room == JigsawRoom.Boss);
            var bossPiece = save.Pool.Single(p => p.Nodes.Any(n => n.Id == firstBoss.Id));
            var secondBoss = all.SingleOrDefault(n => n.Room == JigsawRoom.SecondBoss);
            var bossEdges = bossPiece.InternalEdges.Where(e => e.Touches(firstBoss.Id)).ToArray();
            if (save.IsJourneyAct)
            {
                Require(secondBoss != null && bossEdges.Length == 1 && bossEdges.All(e => e.Internal) &&
                    save.Pool.Single(p => p.Nodes.Any(n => n.Id == secondBoss.Id)).Id != bossPiece.Id &&
                    save.Pool.Single(p => p.Nodes.Any(n => n.Id == secondBoss.Id)).InternalEdges.Count(e => e.Touches(secondBoss.Id)) == 1,
                    "Journey Bosses must be terminal nodes in separate pieces.");
            }
            else
                Require(secondBoss == null ? bossEdges.Length == 1 : bossPiece.Nodes.Contains(secondBoss) && bossEdges.Length == 2 && bossEdges.Any(e => e.Touches(secondBoss.Id)) && bossPiece.InternalEdges.Count(e => e.Touches(secondBoss.Id)) == 1, "Boss pool must retain a terminal chain.");
        }
        Require(save.Placements.All(p => save.Pool.Any(piece => piece.Id == p.PieceId) && p.Rotation >= 0 && p.Rotation < 4) && save.Placements.Select(p => p.PieceId).Distinct().Count() == save.Placements.Length, "Invalid placement.");
        Require(save.Steps >= 0 && save.FirstProgress >= 0 && save.FirstProgress <= save.Steps && save.NextEntry >= save.Steps, "Invalid exploration progress.");
        Require(save.Visited.Contains(0) && save.Completed.Contains(0) && save.Visited.All(placedIds.Contains) && save.Completed.All(save.Visited.Contains), "Invalid explored node IDs.");
        Require(save.Visited.Distinct().Count() == save.Visited.Length && save.Completed.Distinct().Count() == save.Completed.Length && save.FirstProgress == save.Visited.Length - 1, "Invalid first-entry progress.");
        Require(save.ResolvedRooms == null || save.ResolvedRooms.All(entry => save.Visited.Contains(entry.Key) && entry.Key != 0 && Enum.IsDefined(entry.Value) && entry.Value != JigsawRoom.Ancient), "Invalid resolved room.");
        Require(save.StaffPreviews == null || save.StaffPreviews.All(entry =>
            placedIds.Contains(entry.Key) && entry.Key != 0 &&
            all.Any(n => n.Id == entry.Key && n.OriginalRoom == JigsawRoom.Unknown) &&
            entry.Value is JigsawRoom.Unknown or JigsawRoom.Combat or JigsawRoom.Shop or JigsawRoom.Treasure), "Invalid Vault staff preview.");
        Require(save.ExternalEdges.All(e => !e.Internal), "External edge collection cannot contain internal paths.");
        var originals = save.OriginalPlayers ?? save.Players;
        Require(originals.Distinct().Count() == originals.Length && save.Players.Distinct().Count() == save.Players.Length && save.Players.All(originals.Contains) && save.AncientCompleted.All(originals.Contains), "Invalid player completion.");
        Require(save.CurrentNode == null || save.Phase == JigsawPhase.Exploring && save.Visited.Contains(save.CurrentNode.Value) && save.CurrentNode != 0, "Invalid active room.");
        Require(save.PendingEntry == null || save.Phase == JigsawPhase.Exploring && save.CurrentNode == null && placedIds.Contains(save.PendingEntry.NodeId) && save.PendingEntry.NodeId != 0 && save.PendingEntry.Id > 0 && save.PendingEntry.Id == save.NextEntry, "Invalid pending entry.");
        if (save.Phase == JigsawPhase.Exploring)
            Require(save.Players.All(save.AncientCompleted.Contains), "Exploration requires complete Ancient rewards.");
        if (save.Phase is JigsawPhase.Editing or JigsawPhase.Inspecting or JigsawPhase.Generating or JigsawPhase.Ancient)
            Require(save.Steps == 0 && save.CurrentNode == null && save.PendingEntry == null, "Pre-exploration phase contains exploration state.");
    }
}
