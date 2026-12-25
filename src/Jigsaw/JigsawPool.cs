namespace AllMatters.Jigsaw;

internal static class JigsawPool
{
    public static IReadOnlyList<JigsawPiece> Create(int seed, bool doubleBoss, bool directRest = false, bool isShameAct = false, IReadOnlyList<string>? firstEncounters = null)
    {
        if (firstEncounters != null && (doubleBoss || firstEncounters.Count is not (1 or 2)))
            throw new ArgumentException("Expected one or two alternative first encounters.", nameof(firstEncounters));
        bool pair = firstEncounters?.Count == 2;
        bool twoSlots = doubleBoss || pair;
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
        var random = new Random(seed);
        var counts = new[] { 20, 16, 6, 4, 6, 4 };
        JigsawRoom[] kinds = [JigsawRoom.Combat, JigsawRoom.Unknown, JigsawRoom.Elite, JigsawRoom.Shop, JigsawRoom.Rest, JigsawRoom.Treasure];
        var rooms = new JigsawRoom[56];
        var edges = new List<(int A, int B)>[14];
        for (int p = 0; p < 14; p++)
        {
            var s = shapes[p / 2];
            edges[p] = [];
            for (int a = 0; a < 4; a++)
                for (int b = a + 1; b < 4; b++)
                    if (Math.Abs(s[a].X - s[b].X) + Math.Abs(s[a].Y - s[b].Y) == 1)
                        edges[p].Add((a, b));
        }
        bool swap = directRest && !twoSlots;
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
                // accompanying six-piece spatial witness uses these identities.
                if ((p < 6 && n == (p == 0 ? 1 : 0)) != (room == JigsawRoom.Rest))
                    continue;
                if (p == 0 && n >= (twoSlots ? 2 : 3) && room is JigsawRoom.Shop or JigsawRoom.Rest or JigsawRoom.Treasure)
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
            int spacing = p == 0 ? twoSlots ? 4 : 3 : 2;
            var nodes = shapes[p / 2].Select((v, n) =>
            {
                var offset = new GridPoint((v.X - shapes[p / 2][0].X) * spacing, (v.Y - shapes[p / 2][0].Y) * spacing);
                // Ordinary paths advance two cells, but a boss approach needs
                // three. Shift both bosses together to keep external ports reachable.
                if (pair && p == 0 && n >= 2)
                    offset = new(offset.X - 1, offset.Y);
                var original = rooms[p * 4 + n];
                int slot = n - (twoSlots ? 2 : 3);
                var room = p != 0 || slot < 0 ? original : doubleBoss && slot == 1 ? JigsawRoom.SecondBoss : JigsawRoom.Boss;
                return new JigsawPieceNode(p * 4 + n + 1, offset, room, original)
                {
                    EncounterEntry = room == JigsawRoom.Boss ? firstEncounters?[slot] : null
                };
            }).ToArray();
            result.Add(new(p, (JigsawShape)(p / 2), Array.AsReadOnly(nodes), Array.AsReadOnly(edges[p].Select(e => new JigsawEdge(nodes[e.A].Id, nodes[e.B].Id, true)).ToArray())));
        }
        return isShameAct ? JigsawShameMachines.Mark(result) : result.AsReadOnly();
    }
}
