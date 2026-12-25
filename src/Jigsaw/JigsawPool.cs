namespace AllMatters.Jigsaw;

internal static class JigsawPool
{
    public static IReadOnlyList<JigsawPiece> Create(int seed, bool doubleBoss, bool directRest = false, bool isShameAct = false, IReadOnlyList<string>? firstEncounters = null, IReadOnlyList<string>? secondEncounters = null)
    {
        bool cross = secondEncounters != null;
        bool funnel = cross && firstEncounters?.Count == 3;
        if (cross ? !doubleBoss || firstEncounters?.Count is not (2 or 3) || firstEncounters.Count + secondEncounters!.Count != 4
            : firstEncounters != null && (doubleBoss || firstEncounters.Count is not (1 or 2)))
            throw new ArgumentException("Invalid first and second boss encounter counts.", nameof(firstEncounters));
        bool pair = !cross && firstEncounters?.Count == 2;
        int firstSlot = cross ? 0 : doubleBoss || pair ? 2 : 3;
        GridPoint[][] shapes =
        [
            [new(0,0), new(1,0), new(2,0), new(3,0)],
            [new(0,0), new(1,0), new(0,1), new(1,1)],
            [new(0,0), new(1,0), new(2,0), new(1,1)],
            [new(0,0), new(1,0), new(1,1), new(2,1)],
            [new(0,1), new(1,1), new(1,0), new(2,0)],
            [new(0,0), new(0,1), new(1,1), new(2,1)],
            [new(0,0), new(1,0), new(2,0), new(2,1)]
        ];
        var shapeIds = Enumerable.Range(0, 14).Select(p => p / 2).ToArray();
        if (cross)
        {
            // Trade an ordinary O/T for the boss I, retaining two of each shape.
            int donor = funnel ? 5 : 3;
            (shapeIds[0], shapeIds[donor]) = (shapeIds[donor], shapeIds[0]);
        }
        GridPoint[] Cells(int p) => p == 0 && funnel
            ? [new(0, 0), new(1, 1), new(2, 0), new(1, 0)] // Three leaves in Order, then the center.
            : shapes[shapeIds[p]];
        var random = new Random(seed);
        var counts = new[] { 20, 16, 6, 4, 6, 4 };
        JigsawRoom[] kinds = [JigsawRoom.Combat, JigsawRoom.Unknown, JigsawRoom.Elite, JigsawRoom.Shop, JigsawRoom.Rest, JigsawRoom.Treasure];
        var rooms = new JigsawRoom[56];
        var edges = new List<(int A, int B)>[14];
        for (int p = 0; p < 14; p++)
        {
            var s = Cells(p);
            edges[p] = [];
            for (int a = 0; a < 4; a++)
                for (int b = a + 1; b < 4; b++)
                    if (Math.Abs(s[a].X - s[b].X) + Math.Abs(s[a].Y - s[b].Y) == 1)
                        edges[p].Add((a, b));
        }
        bool swap = directRest && firstSlot == 3;
        bool Fill(int index, int machineCandidates)
        {
            // Pieces 1–5 reserve node zero for Rest and supply the machines in the fixed witness.
            if (isShameAct && machineCandidates < JigsawShameMachines.Kinds.Count &&
                machineCandidates + Enumerable.Range(1, 5).Sum(piece =>
                Math.Clamp(piece * 4 + 4 - index, 0, 3)) < JigsawShameMachines.Kinds.Count)
                return false;
            if (index == 56)
                return true;
            int p = index / 4, n = index % 4;
            foreach (int k in Enumerable.Range(0, 6).OrderBy(_ => random.Next()))
            {
                if (counts[k] == 0)
                    continue;
                var room = kinds[k];
                // Construct the pool with six distinct rest-bearing pieces. The
                // automatic witness uses these identities.
                bool rest = cross ? p is >= 1 and <= 6 && n == 0 : p < 6 && n == (p == 0 ? 1 : 0);
                if (rest != (room == JigsawRoom.Rest))
                    continue;
                if (p == 0 && n >= firstSlot && room is JigsawRoom.Shop or JigsawRoom.Rest or JigsawRoom.Treasure)
                    continue;
                if (room == JigsawRoom.Rest && Enumerable.Range(p * 4, n).Any(i => rooms[i] == room))
                    continue;
                if (n == 3 && Enumerable.Range(p * 4, 3).All(i => rooms[i] == room))
                    continue;
                if (room is JigsawRoom.Elite or JigsawRoom.Shop or JigsawRoom.Rest or JigsawRoom.Treasure)
                    if (edges[p].Any(e => e.B == n && rooms[p * 4 + e.A] == room))
                        continue;
                // After moving the rest, the old first and third rooms become neighbors.
                if (swap && index == 2 && room == rooms[0] && room is JigsawRoom.Elite or JigsawRoom.Shop or JigsawRoom.Treasure)
                    continue;
                rooms[index] = room;
                counts[k]--;
                if (Fill(index + 1, machineCandidates + (JigsawShameMachines.InWitnessPiece(p) && room == JigsawRoom.Combat ? 1 : 0)))
                    return true;
                counts[k]++;
            }
            return false;
        }
        if (!Fill(0, 0))
            throw new InvalidOperationException("Room allocation failed.");
        if (swap)
            (rooms[1], rooms[2]) = (rooms[2], rooms[1]);
        var result = new List<JigsawPiece>();
        for (int p = 0; p < 14; p++)
        {
            int spacing = p == 0 ? firstSlot == 3 ? 3 : 4 : 2;
            var cells = Cells(p);
            var nodes = cells.Select((v, n) =>
            {
                var offset = new GridPoint((v.X - cells[0].X) * spacing, (v.Y - cells[0].Y) * spacing);
                // Ordinary paths advance two cells, but a boss approach needs
                // three. Shift both bosses together to keep external ports reachable.
                if (pair && p == 0 && n >= 2)
                    offset = new(offset.X - 1, offset.Y);
                var original = rooms[p * 4 + n];
                int slot = n - firstSlot;
                int firstCount = firstEncounters?.Count ?? 1;
                var room = p != 0 || slot < 0 ? original : doubleBoss && slot >= firstCount ? JigsawRoom.SecondBoss : JigsawRoom.Boss;
                return new JigsawPieceNode(p * 4 + n + 1, offset, room, original)
                {
                    EncounterEntry = room == JigsawRoom.Boss ? firstEncounters?[slot] :
                        room == JigsawRoom.SecondBoss ? secondEncounters?[slot - firstCount] : null
                };
            }).ToArray();
            result.Add(new(p, (JigsawShape)shapeIds[p], Array.AsReadOnly(nodes), Array.AsReadOnly(edges[p].Select(e => new JigsawEdge(nodes[e.A].Id, nodes[e.B].Id, true)).ToArray())));
        }
        return isShameAct ? JigsawShameMachines.Mark(result) : result.AsReadOnly();
    }
}
