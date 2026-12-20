using System;
using System.Collections.Generic;

namespace Bunker
{
    /// What sits between two neighbouring rooms on one level.
    public enum Link : byte { Wall, Door, Open }

    public enum TrapKind : byte { Ceiling, Hatch, Gas, Tripwire }

    /// A room: level, column (x, west to east), row (y, south to north).
    public struct CellId : IEquatable<CellId>
    {
        public int l, x, y;
        public CellId(int l, int x, int y) { this.l = l; this.x = x; this.y = y; }
        public bool Equals(CellId o) => l == o.l && x == o.x && y == o.y;
        public override bool Equals(object o) => o is CellId c && Equals(c);
        public override int GetHashCode() => (l * 64 + x) * 64 + y;
        public static bool operator ==(CellId a, CellId b) => a.Equals(b);
        public static bool operator !=(CellId a, CellId b) => !a.Equals(b);
        public int Index => (l * MazeLayout.Size + y) * MazeLayout.Size + x;
        public override string ToString() => $"L{l + 1} ({x},{y})";
    }

    /// A ramp with steps from a room up to the room straight above it. dir = +1 climbs towards east (+x).
    public struct Stair
    {
        public CellId bottom;
        public int dir;
        public CellId Top => new CellId(bottom.l + 1, bottom.x, bottom.y);
    }

    public struct TrapSpot
    {
        public TrapKind kind;
        public CellId cell;
        public float lx, lz;          // place in the room, metres from its centre
        public int side;              // tripwires: 0 = across the east doorway, 1 = across the north doorway
    }

    /// One edge of the room graph: a doorway or open side between rooms on a level, or a stair between levels.
    public struct Edge
    {
        public CellId a, b;
        public bool stair;
        public int Key => a.Index < b.Index ? a.Index * 1000 + b.Index : b.Index * 1000 + a.Index;
    }

    /// The bunker's layout: 3 levels of 7 x 7 rooms, 10 m each. Pure data with no Unity types, so it can be
    /// made the same way from a seed anywhere (and tested without Unity). A new seed every match.
    public sealed class MazeLayout
    {
        public const int Levels = 3, Size = 7, Squads = 4;
        public const float Cell = 10f, LevelHeight = 4.5f, SlabThick = 0.4f, WallThick = 0.4f;
        public const float DoorOffset = 3f, DoorWidth = 2.2f, DoorHeight = 2.4f;
        // stairs: a ramp in the middle strip of the room, 3 m wide, from 3.5 m on one side of the centre to 3 m on the other
        public const float StairHalfWidth = 1.5f, StairLow = 3.5f, StairHigh = 3f;

        public readonly int seed;
        // east[l, x, y]: between (x, y) and (x + 1, y); north[l, x, y]: between (x, y) and (x, y + 1)
        public readonly Link[,,] east = new Link[Levels, Size, Size];
        public readonly Link[,,] north = new Link[Levels, Size, Size];
        // where each doorway sits along its wall: -3, 0 or +3 m from the middle (so doorways don't line up into long sightlines)
        public readonly float[,,] eastOff = new float[Levels, Size, Size];
        public readonly float[,,] northOff = new float[Levels, Size, Size];
        public readonly List<Stair> stairs = new List<Stair>();
        public readonly CellId[] starts = new CellId[Squads];
        public CellId keyCell;
        public float keyLx, keyLz;
        public CellId exitCell;
        public int exitSide;          // 0 east, 1 north, 2 west, 3 south: the outer wall with the blast door
        public readonly List<TrapSpot> traps = new List<TrapSpot>();
        public readonly List<(CellId cell, float lx, float lz)> medkits = new List<(CellId, float, float)>();
        public readonly List<(CellId cell, float lx, float lz, int gun)> guns = new List<(CellId, float, float, int)>();   // gun: 1 SMG, 2 marksman, 3 shotgun
        public readonly List<(CellId cell, float lx, float lz, int kind)> lamps = new List<(CellId, float, float, int)>();   // kind 0 red emergency, 1 working white, 2 flickering white
        public readonly List<(CellId cell, float lx, float lz, float yaw, int kind)> props = new List<(CellId, float, float, float, int)>();   // kind 0 crate, 1 crate stack, 2 barrel, 3 locker, 4 barrier

        readonly Random rng;

        public MazeLayout(int seed)
        {
            this.seed = seed;
            rng = new Random(Mix(seed));
            for (int l = 0; l < Levels; l++) CarveLevel(l);
            for (int l = 0; l < Levels; l++)
                for (int x = 0; x < Size; x++)
                    for (int y = 0; y < Size; y++)
                    {
                        eastOff[l, x, y] = (rng.Next(3) - 1) * DoorOffset;
                        northOff[l, x, y] = (rng.Next(3) - 1) * DoorOffset;
                    }
            PlaceStarts();
            PlaceStairs();
            PlaceKeyAndExit();
            PlaceTraps();
            PlaceMedkits();
            PlaceGuns();
            PlaceLamps();
            PlaceProps();
        }

        // ------------------------------------------------------------------ queries

        public static bool Inside(int x, int y) => x >= 0 && y >= 0 && x < Size && y < Size;

        /// Centre of a room on the floor, in metres (bunker centred on 0, 0).
        public static (float x, float y, float z) Centre(CellId c) => ((c.x - (Size - 1) * 0.5f) * Cell, c.l * LevelHeight, (c.y - (Size - 1) * 0.5f) * Cell);

        public static CellId CellAt(float x, float y, float z)
        {
            int cx = (int)Math.Floor(x / Cell + Size * 0.5f), cy = (int)Math.Floor(z / Cell + Size * 0.5f);
            int l = (int)Math.Floor((y + 1.2f) / LevelHeight);
            return new CellId(Clamp(l, 0, Levels - 1), Clamp(cx, 0, Size - 1), Clamp(cy, 0, Size - 1));
        }

        static int Clamp(int v, int a, int b) => v < a ? a : v > b ? b : v;

        /// What's between a room and its neighbour in direction d (0 east, 1 north, 2 west, 3 south). Outside walls are Wall.
        public Link LinkTo(CellId c, int d)
        {
            switch (d)
            {
                case 0: return c.x < Size - 1 ? east[c.l, c.x, c.y] : Link.Wall;
                case 1: return c.y < Size - 1 ? north[c.l, c.x, c.y] : Link.Wall;
                case 2: return c.x > 0 ? east[c.l, c.x - 1, c.y] : Link.Wall;
                default: return c.y > 0 ? north[c.l, c.x, c.y - 1] : Link.Wall;
            }
        }

        /// Where the doorway in a room's wall (direction d) sits along that wall, in metres from its middle
        /// (along z for east/west walls, along x for north/south walls). Open sides: 0.
        public float DoorOff(CellId c, int d)
        {
            if (LinkTo(c, d) != Link.Door) return 0f;
            switch (d)
            {
                case 0: return eastOff[c.l, c.x, c.y];
                case 1: return northOff[c.l, c.x, c.y];
                case 2: return eastOff[c.l, c.x - 1, c.y];
                default: return northOff[c.l, c.x, c.y - 1];
            }
        }

        /// True if something of radius r at (sx, sz) in the room would stand in front of one of its doorways.
        public bool NearDoor(CellId c, float sx, float sz, float r)
        {
            float h = Cell * 0.5f;
            for (int d = 0; d < 4; d++)
            {
                var link = LinkTo(c, d);
                if (link == Link.Wall) continue;
                float off = DoorOff(c, d);
                float wallDist = d == 0 ? h - sx : d == 1 ? h - sz : d == 2 ? sx + h : sz + h;
                float along = d == 0 || d == 2 ? sz : sx;
                if (link == Link.Open) { if (wallDist < r + 1.2f) return true; continue; }
                if (wallDist < r + 2.0f && Math.Abs(along - off) < r + DoorWidth * 0.5f + 0.6f) return true;
            }
            return false;
        }

        public static readonly int[] DX = { 1, 0, -1, 0 }, DY = { 0, 1, 0, -1 };

        public static CellId Step(CellId c, int d) => new CellId(c.l, c.x + DX[d], c.y + DY[d]);

        public bool StairBottomAt(CellId c, out Stair s)
        {
            foreach (var st in stairs) if (st.bottom == c) { s = st; return true; }
            s = default; return false;
        }

        public bool StairTopAt(CellId c, out Stair s)
        {
            foreach (var st in stairs) if (st.Top == c) { s = st; return true; }
            s = default; return false;
        }

        /// Every way out of a room: neighbours through doorways or open sides, and stairs up or down.
        public IEnumerable<Edge> EdgesOf(CellId c)
        {
            for (int d = 0; d < 4; d++)
                if (LinkTo(c, d) != Link.Wall) yield return new Edge { a = c, b = Step(c, d) };
            if (StairBottomAt(c, out var up)) yield return new Edge { a = c, b = up.Top, stair = true };
            if (StairTopAt(c, out var down)) yield return new Edge { a = c, b = down.bottom, stair = true };
        }

        /// All edges in the bunker (each once).
        public List<Edge> AllEdges()
        {
            var list = new List<Edge>();
            for (int l = 0; l < Levels; l++)
                for (int x = 0; x < Size; x++)
                    for (int y = 0; y < Size; y++)
                    {
                        var c = new CellId(l, x, y);
                        if (x < Size - 1 && east[l, x, y] != Link.Wall) list.Add(new Edge { a = c, b = Step(c, 0) });
                        if (y < Size - 1 && north[l, x, y] != Link.Wall) list.Add(new Edge { a = c, b = Step(c, 1) });
                    }
            foreach (var s in stairs) list.Add(new Edge { a = s.bottom, b = s.Top, stair = true });
            return list;
        }

        /// Rooms you can reach from a room (breadth first), counting steps. Used for checks and spacing.
        public Dictionary<CellId, int> Distances(CellId from)
        {
            var dist = new Dictionary<CellId, int> { [from] = 0 };
            var q = new Queue<CellId>();
            q.Enqueue(from);
            while (q.Count > 0)
            {
                var c = q.Dequeue();
                foreach (var e in EdgesOf(c))
                    if (!dist.ContainsKey(e.b)) { dist[e.b] = dist[c] + 1; q.Enqueue(e.b); }
            }
            return dist;
        }

        /// Areas of a room's floor that are holes: the stair opening (room above a stair) and a floor hatch.
        public List<(float x0, float z0, float x1, float z1)> FloorHoles(CellId c, bool includeHatch)
        {
            var holes = new List<(float, float, float, float)>();
            if (c.l > 0 && StairTopAt(c, out var s)) holes.Add(StairHole(s));
            if (includeHatch)
                foreach (var t in traps)
                    if (t.kind == TrapKind.Hatch && t.cell == c) holes.Add((t.lx - HatchHalf, t.lz - HatchHalf, t.lx + HatchHalf, t.lz + HatchHalf));
            return holes;
        }

        public const float HatchHalf = 0.8f;

        /// The opening in the upper floor over a stair, in the room's local metres.
        public static (float x0, float z0, float x1, float z1) StairHole(Stair s)
        {
            float lowX = -s.dir * StairLow, highX = s.dir * StairHigh;
            return (Math.Min(lowX, highX), -StairHalfWidth, Math.Max(lowX, highX), StairHalfWidth);
        }

        // ------------------------------------------------------------------ making it

        /// A maze that reaches every room (randomised depth-first), then extra doorways so there are loops
        /// (no single corridor can be held by one squad), then a few walls taken out to make bigger halls.
        void CarveLevel(int l)
        {
            var seen = new bool[Size, Size];
            var stack = new Stack<(int x, int y)>();
            int sx = rng.Next(Size), sy = rng.Next(Size);
            seen[sx, sy] = true;
            stack.Push((sx, sy));
            var dirs = new List<int>(4);
            while (stack.Count > 0)
            {
                var (x, y) = stack.Peek();
                dirs.Clear();
                for (int d = 0; d < 4; d++)
                {
                    int nx = x + DX[d], ny = y + DY[d];
                    if (Inside(nx, ny) && !seen[nx, ny]) dirs.Add(d);
                }
                if (dirs.Count == 0) { stack.Pop(); continue; }
                int pick = dirs[rng.Next(dirs.Count)];
                SetLink(l, x, y, pick, Link.Door);
                seen[x + DX[pick], y + DY[pick]] = true;
                stack.Push((x + DX[pick], y + DY[pick]));
            }
            for (int x = 0; x < Size; x++)
                for (int y = 0; y < Size; y++)
                {
                    if (x < Size - 1 && east[l, x, y] == Link.Wall && rng.NextDouble() < 0.2) east[l, x, y] = Link.Door;
                    if (y < Size - 1 && north[l, x, y] == Link.Wall && rng.NextDouble() < 0.2) north[l, x, y] = Link.Door;
                }
            for (int x = 0; x < Size; x++)
                for (int y = 0; y < Size; y++)
                {
                    if (x < Size - 1 && east[l, x, y] == Link.Door && rng.NextDouble() < 0.1) east[l, x, y] = Link.Open;
                    if (y < Size - 1 && north[l, x, y] == Link.Door && rng.NextDouble() < 0.1) north[l, x, y] = Link.Open;
                }
        }

        void SetLink(int l, int x, int y, int d, Link v)
        {
            switch (d)
            {
                case 0: east[l, x, y] = v; break;
                case 1: north[l, x, y] = v; break;
                case 2: east[l, x - 1, y] = v; break;
                default: north[l, x, y - 1] = v; break;
            }
        }

        void PlaceStarts()
        {
            // the four corners of the lowest level, in a random order so squads don't always start in the same one
            var corners = new List<CellId> { new CellId(0, 0, 0), new CellId(0, Size - 1, 0), new CellId(0, 0, Size - 1), new CellId(0, Size - 1, Size - 1) };
            for (int i = 0; i < Squads; i++)
            {
                int k = rng.Next(corners.Count);
                starts[i] = corners[k];
                corners.RemoveAt(k);
            }
        }

        /// Scrambles a seed. Random() with seeds close together (two matches started a minute apart)
        /// gives similar first numbers, so similar bunkers; mixing the seed first spreads them out.
        public static int Mix(int seed)
        {
            uint h = (uint)seed;
            h ^= h >> 16; h *= 0x7feb352d;
            h ^= h >> 15; h *= 0x846ca68b;
            h ^= h >> 16;
            return (int)(h & 0x7fffffff);
        }

        bool IsStart(CellId c)
        {
            foreach (var s in starts) if (s == c) return true;
            return false;
        }

        bool HasStair(CellId c) => StairBottomAt(c, out _) || StairTopAt(c, out _);

        /// Two or three stairs from each level to the next, in different quarters of the bunker, never in a
        /// start room, never one straight above another (the upper floor has the opening there).
        void PlaceStairs()
        {
            for (int l = 0; l < Levels - 1; l++)
            {
                int want = 2 + (rng.NextDouble() < 0.5 ? 1 : 0);
                var quarters = new List<int> { 0, 1, 2, 3 };
                Shuffle(quarters);
                int made = 0;
                foreach (int q in quarters)
                {
                    if (made >= want) break;
                    for (int tries = 0; tries < 40; tries++)
                    {
                        int x = (q & 1) == 0 ? rng.Next(0, 3) : rng.Next(4, Size);
                        int y = (q & 2) == 0 ? rng.Next(0, 3) : rng.Next(4, Size);
                        if (tries > 20) { x = rng.Next(Size); y = rng.Next(Size); }
                        var c = new CellId(l, x, y);
                        var above = new CellId(l + 1, x, y);
                        if (IsStart(c) || HasStair(c) || HasStair(above)) continue;
                        bool near = false;
                        foreach (var s in stairs)
                            if (s.bottom.l == l && Math.Abs(s.bottom.x - x) + Math.Abs(s.bottom.y - y) < 3) near = true;
                        if (near) continue;
                        stairs.Add(new Stair { bottom = c, dir = rng.NextDouble() < 0.5 ? 1 : -1 });
                        made++;
                        break;
                    }
                }
            }
        }

        void PlaceKeyAndExit()
        {
            // the key: any room of the middle level that isn't a stair room and is at least two rooms from
            // where the stairs from level 1 come up, so nobody can grab it the moment they climb
            for (int tries = 0; tries < 200; tries++)
            {
                var c = new CellId(1, rng.Next(0, Size), rng.Next(0, Size));
                if (HasStair(c)) continue;
                bool nearStairTop = false;
                foreach (var st in stairs)
                    if (st.bottom.l == 0 && Math.Abs(st.bottom.x - c.x) + Math.Abs(st.bottom.y - c.y) < 2) nearStairTop = true;
                if (nearStairTop && tries < 150) continue;
                keyCell = c;
                break;
            }
            keyLx = -2.5f; keyLz = -2.5f;      // a corner away from the doorway lanes and the stair strip
            // the blast door: an outer wall of a room on the top level, not a corner room, not over a stair
            for (int tries = 0; tries < 80; tries++)
            {
                int side = rng.Next(4);
                int along = rng.Next(1, Size - 1);
                int x = side == 0 ? Size - 1 : side == 2 ? 0 : along;
                int y = side == 1 ? Size - 1 : side == 3 ? 0 : along;
                var c = new CellId(Levels - 1, x, y);
                if (HasStair(c) && tries < 70) continue;
                exitCell = c;
                exitSide = side;
                break;
            }
        }

        void PlaceTraps()
        {
            // few and spread out: one or two of each kind
            var kinds = new List<TrapKind> { TrapKind.Ceiling, TrapKind.Ceiling, TrapKind.Hatch, TrapKind.Hatch, TrapKind.Gas, TrapKind.Tripwire, TrapKind.Tripwire };
            foreach (var k in kinds)
            {
                for (int tries = 0; tries < 60; tries++)
                {
                    int l = k == TrapKind.Hatch ? rng.Next(1, Levels) : rng.Next(Levels);
                    var c = new CellId(l, rng.Next(Size), rng.Next(Size));
                    if (IsStart(c) || c == keyCell || c == exitCell || HasStair(c)) continue;
                    bool taken = false;
                    foreach (var t in traps) if (t.cell == c || (t.cell.l == c.l && Math.Abs(t.cell.x - c.x) + Math.Abs(t.cell.y - c.y) < 2)) taken = true;
                    if (taken) continue;
                    var spot = new TrapSpot { kind = k, cell = c };
                    if (k == TrapKind.Tripwire)
                    {
                        // across a real doorway out of this room (east or north side)
                        var sides = new List<int>();
                        if (c.x < Size - 1 && east[l, c.x, c.y] == Link.Door) sides.Add(0);
                        if (c.y < Size - 1 && north[l, c.x, c.y] == Link.Door) sides.Add(1);
                        if (sides.Count == 0) continue;
                        spot.side = sides[rng.Next(sides.Count)];
                    }
                    else if (k == TrapKind.Hatch)
                    {
                        spot.lx = rng.NextDouble() < 0.5 ? -2.6f : 0.6f;
                        spot.lz = rng.NextDouble() < 0.5 ? -3.2f : 3.2f;
                        if (spot.lz > 0) spot.lx = -2.6f;    // keep it out of the north doorway lane (x = +3)
                    }
                    else
                    {
                        spot.lx = (float)(rng.NextDouble() * 4 - 2);
                        spot.lz = (float)(rng.NextDouble() * 4 - 2);
                    }
                    traps.Add(spot);
                    break;
                }
            }
        }

        void PlaceMedkits()
        {
            for (int i = 0; i < 7; i++)
            {
                for (int tries = 0; tries < 30; tries++)
                {
                    var c = new CellId(rng.Next(Levels), rng.Next(Size), rng.Next(Size));
                    if (IsStart(c) || c == keyCell || HasStair(c)) continue;
                    bool dup = false;
                    foreach (var m in medkits) if (m.cell == c) dup = true;
                    foreach (var t in traps) if (t.cell == c) dup = true;
                    if (dup) continue;
                    if (!FreeCorner(c, out var mx, out var mz)) continue;
                    medkits.Add((c, mx, mz));
                    break;
                }
            }
        }

        /// A few gun cases to swap your gun for another kind: two of each of SMG, marksman rifle, shotgun.
        void PlaceGuns()
        {
            for (int i = 0; i < 6; i++)
            {
                for (int tries = 0; tries < 30; tries++)
                {
                    var c = new CellId(rng.Next(Levels), rng.Next(Size), rng.Next(Size));
                    if (IsStart(c) || c == keyCell || HasStair(c)) continue;
                    bool dup = false;
                    foreach (var g in guns) if (g.cell == c) dup = true;
                    foreach (var m in medkits) if (m.cell == c) dup = true;
                    foreach (var t in traps) if (t.cell == c) dup = true;
                    if (dup) continue;
                    if (!FreeCorner(c, out var gx, out var gz)) continue;
                    guns.Add((c, gx, gz, 1 + i % 3));
                    break;
                }
            }
        }

        /// A corner of the room clear of its doorways.
        bool FreeCorner(CellId c, out float x, out float z)
        {
            int start = rng.Next(4);
            for (int k = 0; k < 4; k++)
            {
                int q = (start + k) % 4;
                x = (q & 1) == 0 ? -3.9f : 3.9f;
                z = (q & 2) == 0 ? -3.9f : 3.9f;
                if (!NearDoor(c, x, z, 0.6f)) return true;
            }
            x = z = 0;
            return false;
        }

        void PlaceLamps()
        {
            for (int l = 0; l < Levels; l++)
                for (int x = 0; x < Size; x++)
                    for (int y = 0; y < Size; y++)
                    {
                        var c = new CellId(l, x, y);
                        double r = rng.NextDouble();
                        if (c == exitCell || c == keyCell) { lamps.Add((c, 0, 0, 0)); continue; }
                        if (r < 0.3) lamps.Add((c, -1.5f, 3.5f, 0));
                        else if (r < 0.38) lamps.Add((c, 0, 0, 1));
                        else if (r < 0.46) lamps.Add((c, 0, 0, 2));
                    }
        }

        /// Cover in the rooms: crates, barrels, lockers and concrete barriers, kept out of the doorway lanes
        /// (doorways sit 3 m east or north of a wall's middle), the stair strip, hatches and the key.
        void PlaceProps()
        {
            var slots = new (float x, float z)[] { (-3.6f, -3.6f), (-3.6f, 0.2f), (0.2f, -3.6f), (-1.0f, 1.0f), (1.2f, 1.2f), (-3.6f, 3.6f), (3.6f, -0.6f), (0.3f, 3.7f) };
            for (int l = 0; l < Levels; l++)
                for (int x = 0; x < Size; x++)
                    for (int y = 0; y < Size; y++)
                    {
                        var c = new CellId(l, x, y);
                        int n = rng.Next(1, 6);
                        bool stairHere = HasStair(c);
                        var used = new List<int>();
                        for (int i = 0; i < n; i++)
                        {
                            int k = rng.Next(slots.Length);
                            if (used.Contains(k)) continue;
                            var (sx, sz) = slots[k];
                            if (stairHere && Math.Abs(sz) < StairHalfWidth + 1.2f) continue;
                            if (NearDoor(c, sx, sz, 1.0f)) continue;
                            if (c == keyCell && Math.Abs(sx - keyLx) < 1.5f && Math.Abs(sz - keyLz) < 1.5f) continue;
                            bool clash = false;
                            foreach (var t in traps)
                                if (t.cell == c && Math.Abs(t.lx - sx) < 2f && Math.Abs(t.lz - sz) < 2f) clash = true;
                            foreach (var m in medkits)
                                if (m.cell == c && Math.Abs(m.lx - sx) < 1.5f && Math.Abs(m.lz - sz) < 1.5f) clash = true;
                            if (clash) continue;
                            used.Add(k);
                            int kind = rng.Next(5);
                            float yaw = (float)(rng.NextDouble() * 30 - 15) + 90 * rng.Next(4);
                            props.Add((c, sx, sz, yaw, kind));
                        }
                    }
        }

        void Shuffle<T>(List<T> list)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }
        }

        /// A seeded random number source for the rest of the match set-up (bots' personalities and so on).
        public Random Rng => rng;
    }
}
