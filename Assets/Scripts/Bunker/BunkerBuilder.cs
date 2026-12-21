using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bunker
{
    /// Everything that was built for one match, so the match and the bots can find it.
    public sealed class BunkerWorld
    {
        public MazeLayout layout;
        public Transform root;
        public readonly Transform[] levelRoots = new Transform[MazeLayout.Levels];
        public readonly List<Light>[] levelLights = new List<Light>[MazeLayout.Levels];
        public Transform water;
        public BlastDoor door;
        public KeyItem key;
        public readonly List<Trap> traps = new List<Trap>();
        public readonly List<Medkit> medkits = new List<Medkit>();
        public readonly List<GunCase> guns = new List<GunCase>();
        public readonly List<(CellId cell, Vector3 pos)> cover = new List<(CellId, Vector3)>();

        public static Vector3 At(CellId c, float lx, float lz, float up = 0f)
        {
            var (x, y, z) = MazeLayout.Centre(c);
            return new Vector3(x + lx, y + up, z + lz);
        }

        public static Vector3 Centre(CellId c) => At(c, 0, 0);

        /// Where you stand to go through the doorway (or open side) from a room in direction d.
        public static Vector3 DoorPoint(MazeLayout m, CellId c, int d)
        {
            float off = m.DoorOff(c, d);
            float half = MazeLayout.Cell * 0.5f;
            switch (d)
            {
                case 0: return At(c, half, off);
                case 1: return At(c, off, half);
                case 2: return At(c, -half, off);
                default: return At(c, off, -half);
            }
        }

        /// The foot and the top of a stair (both on walkable floor).
        public static Vector3 StairFoot(Stair s) => At(s.bottom, -s.dir * (MazeLayout.StairLow + 0.2f), 0);
        public static Vector3 StairHead(Stair s) => At(s.Top, s.dir * (MazeLayout.StairHigh + 1.0f), 0);
    }

    /// Builds the bunker for a layout while the game runs: concrete floors and ceilings, block walls with a
    /// painted band, steel door frames, stairs with railings, cover, lamps, traps, the key, the blast door
    /// and the flood water. Collision is plain boxes; what you see is merged into a few meshes per level.
    public static class BunkerBuilder
    {
        const float H = MazeLayout.LevelHeight, Slab = MazeLayout.SlabThick, T = MazeLayout.WallThick, C = MazeLayout.Cell;
        const float Clear = H - Slab;           // floor to ceiling

        static BunkerKit kit;
        static MeshKit mk;
        static Transform solids;
        static System.Random rng;

        public static BunkerWorld Build(MazeLayout m, BunkerKit k, Transform parent)
        {
            kit = k;
            rng = new System.Random(MazeLayout.Mix(m.seed * 31 + 7));
            var w = new BunkerWorld { layout = m };
            w.root = new GameObject("Bunker " + m.seed).transform;
            w.root.SetParent(parent, false);
            mk = new MeshKit();
            for (int l = 0; l < MazeLayout.Levels; l++)
            {
                var lr = new GameObject("Level " + (l + 1)).transform;
                lr.SetParent(w.root, false);
                w.levelRoots[l] = lr;
                w.levelLights[l] = new List<Light>();
                solids = new GameObject("Collision").transform;
                solids.SetParent(lr, false);
                BuildLevel(m, w, l);
                mk.Flush(lr, "L" + (l + 1));
            }
            // the roof over the top level
            solids = w.levelRoots[MazeLayout.Levels - 1].Find("Collision");
            float top = MazeLayout.Levels * H;
            float half = MazeLayout.Size * C * 0.5f + T;
            SolidVis(kit.ceiling, new Vector3(-half, top - Slab, -half), new Vector3(half, top, half), 4f);
            mk.Flush(w.levelRoots[MazeLayout.Levels - 1], "roof");

            Water(w);
            Key(m, w);
            Door(m, w);
            foreach (var t in m.traps) w.traps.Add(TrapAt(m, w, t));
            foreach (var med in m.medkits) w.medkits.Add(MedkitAt(w, med.cell, med.lx, med.lz));
            foreach (var g in m.guns) w.guns.Add(GunCaseAt(w, g.cell, g.lx, g.lz, (Soldier.Gun)g.gun));
            return w;
        }

        // ------------------------------------------------------------------ helpers

        static GameObject Solid(Vector3 min, Vector3 max)
        {
            var go = new GameObject("box");
            go.transform.SetParent(solids, false);
            go.transform.position = (min + max) * 0.5f;
            go.AddComponent<BoxCollider>().size = max - min;
            go.isStatic = true;
            return go;
        }

        static void SolidVis(Material mat, Vector3 min, Vector3 max, float tile = 2f)
        {
            Solid(min, max);
            mk.Span(mat, min, max, tile);
        }

        static Light Lamp(BunkerWorld w, int l, Vector3 at, Color color, float intensity, float range, LightType type = LightType.Point)
        {
            var go = new GameObject("lamp");
            go.transform.SetParent(w.levelRoots[l], false);
            go.transform.position = at;
            var li = go.AddComponent<Light>();
            li.type = type;
            li.color = color;
            li.intensity = intensity;
            li.range = range;
            li.shadows = LightShadows.None;
            li.renderMode = LightRenderMode.ForcePixel;
            if (type == LightType.Spot)
            {
                go.transform.rotation = Quaternion.Euler(90, 0, 0);
                li.spotAngle = 130f;
                li.innerSpotAngle = 60f;
            }
            w.levelLights[l].Add(li);
            return li;
        }

        // ------------------------------------------------------------------ one level

        static void BuildLevel(MazeLayout m, BunkerWorld w, int l)
        {
            float y0 = l * H;
            int n = MazeLayout.Size;
            // floors (with openings over stairs and under hatches); the slab's underside is the ceiling below
            for (int x = 0; x < n; x++)
                for (int y = 0; y < n; y++)
                {
                    var c = new CellId(l, x, y);
                    foreach (var r in FloorRects(m.FloorHoles(c, true)))
                    {
                        var a = BunkerWorld.At(c, r.x0, r.z0, y0 - Slab - y0);
                        var b = BunkerWorld.At(c, r.x1, r.z1, 0);
                        Solid(a, b);
                        mk.Span(kit.floor, new Vector3(a.x, y0 - 0.06f, a.z), b, 4f);
                        mk.Span(kit.ceiling, a, new Vector3(b.x, y0 - 0.06f, b.z), 4f);
                    }
                }

            // walls on the east/west lines, then the north/south lines
            float half = n * C * 0.5f;
            for (int bx = 0; bx <= n; bx++)
                for (int y = 0; y < n; y++)
                {
                    Link link = (bx == 0 || bx == n) ? Link.Wall : m.east[l, bx - 1, y];
                    float wx = -half + bx * C, cz = -half + (y + 0.5f) * C;
                    bool exit = l == m.exitCell.l && m.exitCell.y == y && ((bx == n && m.exitSide == 0 && m.exitCell.x == n - 1) || (bx == 0 && m.exitSide == 2 && m.exitCell.x == 0));
                    WallRun(w, l, new Vector3(wx, y0, cz), true, link, exit, (bx == 0 || bx == n) ? 0f : m.eastOff[l, bx - 1, y]);
                }
            for (int by = 0; by <= n; by++)
                for (int x = 0; x < n; x++)
                {
                    Link link = (by == 0 || by == n) ? Link.Wall : m.north[l, x, by - 1];
                    float wz = -half + by * C, cx = -half + (x + 0.5f) * C;
                    bool exit = l == m.exitCell.l && m.exitCell.x == x && ((by == n && m.exitSide == 1 && m.exitCell.y == n - 1) || (by == 0 && m.exitSide == 3 && m.exitCell.y == 0));
                    WallRun(w, l, new Vector3(cx, y0, wz), false, link, exit, (by == 0 || by == n) ? 0f : m.northOff[l, x, by - 1]);
                }

            foreach (var s in m.stairs)
            {
                if (s.bottom.l == l) StairUp(s);
                if (s.Top.l == l) Railings(s);
            }

            // rooms: lamps, pipes, cover
            for (int x = 0; x < n; x++)
                for (int y = 0; y < n; y++)
                {
                    var c = new CellId(l, x, y);
                    if (rng.NextDouble() < 0.45) Pipes(c);
                    if (rng.NextDouble() < 0.25) Cables(c);
                    Debris(c);
                    if (rng.NextDouble() < 0.35) WallBox(m, c);
                }
            foreach (var lamp in m.lamps)
                if (lamp.cell.l == l) LampFixture(w, lamp.cell, lamp.lx, lamp.lz, lamp.kind);
            foreach (var p in m.props)
                if (p.cell.l == l) Prop(w, p.cell, p.lx, p.lz, p.yaw, p.kind);
            foreach (var s in m.starts)
                if (s.l == l) StartMarkings(s);
        }

        /// The floor of a room minus its holes, as rectangles (room-local metres).
        public static List<(float x0, float z0, float x1, float z1)> FloorRects(List<(float x0, float z0, float x1, float z1)> holes)
        {
            float h = C * 0.5f;
            var xs = new List<float> { -h, h };
            var zs = new List<float> { -h, h };
            foreach (var o in holes) { xs.Add(o.x0); xs.Add(o.x1); zs.Add(o.z0); zs.Add(o.z1); }
            xs.Sort(); zs.Sort();
            var rects = new List<(float, float, float, float)>();
            for (int j = 0; j < zs.Count - 1; j++)
            {
                float z0 = zs[j], z1 = zs[j + 1];
                if (z1 - z0 < 0.01f) continue;
                float runStart = float.NaN, runEnd = 0;
                for (int i = 0; i < xs.Count - 1; i++)
                {
                    float x0 = xs[i], x1 = xs[i + 1];
                    if (x1 - x0 < 0.01f) continue;
                    float mx = (x0 + x1) * 0.5f, mz = (z0 + z1) * 0.5f;
                    bool hole = false;
                    foreach (var o in holes) if (mx > o.x0 && mx < o.x1 && mz > o.z0 && mz < o.z1) hole = true;
                    if (hole)
                    {
                        if (!float.IsNaN(runStart)) { rects.Add((runStart, z0, runEnd, z1)); runStart = float.NaN; }
                        continue;
                    }
                    if (float.IsNaN(runStart)) runStart = x0;
                    runEnd = x1;
                }
                if (!float.IsNaN(runStart)) rects.Add((runStart, z0, runEnd, z1));
            }
            return rects;
        }

        /// One 10 m stretch of wall between two rooms (or the outside), centred at `mid` on the floor.
        /// alongZ: the wall runs north-south (it sits on an east-west boundary line).
        static void WallRun(BunkerWorld w, int l, Vector3 mid, bool alongZ, Link link, bool exit, float doorOff)
        {
            if (link == Link.Open)
            {
                // an open side: just a concrete pillar at each end, like a wide archway
                for (int e = -1; e <= 1; e += 2)
                {
                    Vector3 p = mid + (alongZ ? Vector3.forward : Vector3.right) * (e * C * 0.5f);
                    Piece(p + Vector3.up * (Clear * 0.5f), new Vector3(0.8f, Clear, 0.8f), alongZ);
                }
                // a beam across the top
                Piece(mid + Vector3.up * (Clear - 0.3f), new Vector3(T, 0.6f, C), alongZ, true);
                return;
            }
            float len = C + T;
            if (link == Link.Wall && !exit)
            {
                Piece(mid + Vector3.up * (Clear * 0.5f), new Vector3(T, Clear, len), alongZ);
                return;
            }
            float off = exit ? 0f : doorOff;
            float dw = exit ? 3.4f : MazeLayout.DoorWidth, dh = exit ? 3.4f : MazeLayout.DoorHeight;
            // left and right of the doorway, and above it
            float a0 = -len * 0.5f, a1 = off - dw * 0.5f, b0 = off + dw * 0.5f, b1 = len * 0.5f;
            Vector3 along = alongZ ? Vector3.forward : Vector3.right;
            Piece(mid + along * ((a0 + a1) * 0.5f) + Vector3.up * (Clear * 0.5f), new Vector3(T, Clear, a1 - a0), alongZ);
            Piece(mid + along * ((b0 + b1) * 0.5f) + Vector3.up * (Clear * 0.5f), new Vector3(T, Clear, b1 - b0), alongZ);
            Piece(mid + along * off + Vector3.up * ((dh + Clear) * 0.5f), new Vector3(T, Clear - dh, dw), alongZ, true);
            // a steel frame round the doorway
            Vector3 across = alongZ ? Vector3.right : Vector3.forward;
            Vector3 dc = mid + along * off;
            for (int e = -1; e <= 1; e += 2)
                mk.Box(kit.steel, dc + along * (e * (dw * 0.5f + 0.06f)) + Vector3.up * (dh * 0.5f), Swap(new Vector3(T + 0.12f, dh, 0.12f), alongZ));
            mk.Box(kit.steel, dc + Vector3.up * (dh + 0.06f), Swap(new Vector3(T + 0.12f, 0.12f, dw + 0.24f), alongZ));
            if (!exit && rng.NextDouble() < 0.45)
            {
                // an old steel door leaf, swung open flat against the wall on one side
                float side = rng.NextDouble() < 0.5 ? -1 : 1;
                float hinge = rng.NextDouble() < 0.5 ? -1 : 1;
                Vector3 leafC = dc + along * (hinge * (dw * 0.5f + 0.55f)) + across * (side * (T * 0.5f + 0.06f)) + Vector3.up * (dh * 0.5f - 0.02f);
                var leaf = Swap(new Vector3(0.08f, dh - 0.06f, 1.05f), alongZ);
                Solid(leafC - leaf * 0.5f, leafC + leaf * 0.5f);
                mk.Box(kit.rust, leafC, leaf, 1f);
            }
            if (exit)
            {
                // a short tunnel outside the blast door, lit by daylight at its end
                Vector3 outDir = Mathf.Abs(mid.x) > Mathf.Abs(mid.z) ? new Vector3(Mathf.Sign(mid.x), 0, 0) : new Vector3(0, 0, Mathf.Sign(mid.z));
                for (int s = 0; s < 3; s++)
                {
                    Vector3 c0 = dc + outDir * (1.5f + s * 2.4f);
                    mk.Box(kit.floor, c0 + Vector3.down * 0.2f, Swap(new Vector3(2.4f, 0.4f, 4.2f), alongZ), 4f);
                    mk.Box(kit.ceiling, c0 + Vector3.up * 3.7f, Swap(new Vector3(2.4f, 0.4f, 4.2f), alongZ), 4f);
                    for (int e = -1; e <= 1; e += 2)
                        mk.Box(kit.wall, c0 + along * (e * 2.0f) + Vector3.up * 1.75f, Swap(new Vector3(2.4f, 3.5f, 0.4f), alongZ), 2f);
                }
                var day = Lamp(w, l, dc + outDir * 7f + Vector3.up * 2.5f, new Color(0.85f, 0.92f, 1f), 0f, 14f);
                day.name = "daylight";
                w.door = BlastDoorAt(w, l, dc, along, outDir, dw, dh, day);
            }
        }

        static Vector3 Swap(Vector3 s, bool alongZ) => alongZ ? s : new Vector3(s.z, s.y, s.x);

        /// A wall piece: collision, plus a darker painted band at the bottom (lintels and beams get none).
        static void Piece(Vector3 centre, Vector3 sizeAlongZ, bool alongZ, bool noBand = false)
        {
            Vector3 size = Swap(sizeAlongZ, alongZ);
            Solid(centre - size * 0.5f, centre + size * 0.5f);
            float bottom = centre.y - size.y * 0.5f;
            const float band = 1.1f;
            float floorY = Mathf.Floor((bottom + 0.5f) / H) * H;
            if (noBand || bottom > floorY + 0.2f)
            {
                mk.Box(kit.wall, centre, size, 2f);
                return;
            }
            var bandSize = new Vector3(size.x + 0.02f, band, size.z + 0.02f);
            mk.Box(kit.wallBand, new Vector3(centre.x, bottom + band * 0.5f, centre.z), bandSize, 2f);
            var upper = new Vector3(size.x, size.y - band, size.z);
            mk.Box(kit.wall, new Vector3(centre.x, bottom + band + upper.y * 0.5f, centre.z), upper, 2f);
        }

        // ------------------------------------------------------------------ stairs

        /// One bunker stair on its own (the movement lab walks a soldier up and down it).
        public static void LabStair(BunkerKit k, Transform parent, Stair s)
        {
            kit = k;
            mk = new MeshKit();
            solids = new GameObject("Collision").transform;
            solids.SetParent(parent, false);
            StairUp(s);
            mk.Flush(parent, "stair");
        }

        static void StairUp(Stair s)
        {
            int steps = 18;
            float x0 = -s.dir * MazeLayout.StairLow, x1 = s.dir * MazeLayout.StairHigh;
            float run = Mathf.Abs(x1 - x0) / steps, rise = H / steps;
            float hw = MazeLayout.StairHalfWidth;
            for (int i = 0; i < steps; i++)
            {
                float xa = x0 + s.dir * i * run, xb = xa + s.dir * run;
                var a = BunkerWorld.At(s.bottom, Mathf.Min(xa, xb), -hw, 0);
                var b = BunkerWorld.At(s.bottom, Mathf.Max(xa, xb), hw, (i + 1) * rise);
                mk.Span(kit.stairs, a, b, 2f);
                // a steel nosing on each step
                mk.Span(kit.steel, new Vector3(s.dir > 0 ? a.x : b.x - 0.05f, b.y - 0.03f, a.z), new Vector3(s.dir > 0 ? a.x + 0.05f : b.x, b.y + 0.005f, b.z), 1f);
                // the step's top for the feet only (SoldierLegs): a thin trigger on its own layer that only the foot rays
                // see; the capsule walks the smooth ramp below, and bullets, eyes and the camera ignore triggers
                var top = new GameObject("step top");
                top.layer = SoldierLegs.FootLayer;
                top.transform.SetParent(solids, false);
                top.transform.SetPositionAndRotation(new Vector3((a.x + b.x) * 0.5f, b.y - 0.025f, (a.z + b.z) * 0.5f), Quaternion.identity);
                var stepTop = top.AddComponent<BoxCollider>();
                stepTop.isTrigger = true;
                stepTop.size = new Vector3(Mathf.Abs(b.x - a.x), 0.05f, Mathf.Abs(b.z - a.z));
            }
            // walk on a smooth slope (feet don't catch on the steps), solid underneath
            Vector3 lowP = BunkerWorld.At(s.bottom, x0, 0, 0), highP = BunkerWorld.At(s.bottom, x1, 0, H);
            Vector3 dir = highP - lowP;
            float length = dir.magnitude;
            var ramp = new GameObject("ramp");
            ramp.transform.SetParent(solids, false);
            Vector3 up = Vector3.Cross(dir.normalized, Vector3.Cross(Vector3.up, dir.normalized)).normalized;
            if (up.y < 0) up = -up;
            ramp.transform.SetPositionAndRotation((lowP + highP) * 0.5f - up * 0.15f, Quaternion.LookRotation(dir.normalized, up));
            ramp.AddComponent<BoxCollider>().size = new Vector3(hw * 2f, 0.3f, length);
            for (int k = 0; k < 4; k++)
            {
                float fa = k / 4f, fb = (k + 1) / 4f;
                float xa = Mathf.Lerp(x0, x1, fa), xb = Mathf.Lerp(x0, x1, fb);
                float hgt = Mathf.Max(0.05f, H * fa - 0.25f);
                Solid(BunkerWorld.At(s.bottom, Mathf.Min(xa, xb), -hw, 0), BunkerWorld.At(s.bottom, Mathf.Max(xa, xb), hw, hgt));
            }
            // handrails along both sides
            for (int e = -1; e <= 1; e += 2)
            {
                Vector3 r0 = lowP + new Vector3(0, 0.95f, e * (hw - 0.05f)), r1 = highP + new Vector3(0, 0.95f, e * (hw - 0.05f));
                mk.Cylinder(kit.steel, (r0 + r1) * 0.5f, 0.025f, (r1 - r0).magnitude, r1 - r0, 6);
                for (int p = 1; p < 4; p++)
                {
                    Vector3 post = Vector3.Lerp(lowP, highP, p / 4f) + new Vector3(0, 0.48f, e * (hw - 0.05f));
                    mk.Box(kit.steel, post, new Vector3(0.04f, 0.95f, 0.04f));
                }
            }
        }

        /// Railings round the opening in the floor above a stair: on its two long sides and its low end.
        static void Railings(Stair s)
        {
            var (x0, z0, x1, z1) = MazeLayout.StairHole(s);
            CellId c = s.Top;
            float lowEnd = s.dir > 0 ? x0 : x1;
            void Rail(float ax, float az, float bx, float bz)
            {
                var a = BunkerWorld.At(c, ax, az, 0);
                var b = BunkerWorld.At(c, bx, bz, 0);
                var min = Vector3.Min(a, b) - new Vector3(0.05f, 0, 0.05f);
                var max = Vector3.Max(a, b) + new Vector3(0.05f, 1.1f, 0.05f);
                Solid(min, max);
                Vector3 mid = (a + b) * 0.5f;
                Vector3 d = b - a;
                mk.Cylinder(kit.hazard, mid + Vector3.up * 1.05f, 0.03f, d.magnitude, d, 6, 0.4f);
                mk.Cylinder(kit.steel, mid + Vector3.up * 0.55f, 0.02f, d.magnitude, d, 6);
                int posts = Mathf.Max(2, Mathf.RoundToInt(d.magnitude / 1.5f) + 1);
                for (int p = 0; p < posts; p++)
                    mk.Box(kit.steel, Vector3.Lerp(a, b, p / (float)(posts - 1)) + Vector3.up * 0.55f, new Vector3(0.05f, 1.1f, 0.05f));
            }
            Rail(x0, z0, x1, z0);
            Rail(x0, z1, x1, z1);
            Rail(lowEnd, z0, lowEnd, z1);
        }

        // ------------------------------------------------------------------ dressing

        static void Pipes(CellId c)
        {
            // a pair of pipes along the south wall, under the ceiling, with brackets
            float y = Clear - 0.35f;
            float r = 0.09f + (float)rng.NextDouble() * 0.06f;
            Vector3 a = BunkerWorld.At(c, -C * 0.5f, -C * 0.5f + T * 0.5f + 0.25f, y);
            Vector3 b = BunkerWorld.At(c, C * 0.5f, -C * 0.5f + T * 0.5f + 0.25f, y);
            mk.Cylinder(kit.pipe, (a + b) * 0.5f, r, C, Vector3.right, 10, 1f);
            mk.Cylinder(kit.pipe, (a + b) * 0.5f + new Vector3(0, -0.3f, 0.05f), r * 0.6f, C, Vector3.right, 8, 1f);
            for (int i = -1; i <= 1; i++)
                mk.Box(kit.steel, BunkerWorld.At(c, i * 3.3f, -C * 0.5f + T * 0.5f + 0.12f, y + 0.18f), new Vector3(0.06f, 0.5f, 0.3f));
        }

        /// Bits of concrete, a few loose bricks and old papers on the floor (looks only, nothing to trip on).
        static void Debris(CellId c)
        {
            int n = rng.Next(2, 7);
            for (int i = 0; i < n; i++)
            {
                float x = (float)(rng.NextDouble() * 8 - 4), z = (float)(rng.NextDouble() * 8 - 4);
                if (Mathf.Abs(z) < MazeLayout.StairHalfWidth + 0.3f && rng.NextDouble() < 0.7) continue;
                var p = BunkerWorld.At(c, x, z, 0.04f);
                var rot = Quaternion.Euler((float)rng.NextDouble() * 20, (float)rng.NextDouble() * 360, (float)rng.NextDouble() * 20);
                float s = 0.08f + (float)rng.NextDouble() * 0.18f;
                if (rng.NextDouble() < 0.3) mk.Box(kit.medkit, p - Vector3.up * 0.035f, new Vector3(0.21f, 0.004f, 0.3f), Quaternion.Euler(0, (float)rng.NextDouble() * 360, 0), 1f);   // paper
                else mk.Box(kit.ceiling, p, new Vector3(s, s * 0.6f, s * 0.9f), rot, 1f);
            }
        }

        /// A junction box or fuse panel on a wall, with a conduit running up to the ceiling.
        static void WallBox(MazeLayout m, CellId c)
        {
            float h = C * 0.5f - T * 0.5f - 0.1f;
            float along = (float)(rng.NextDouble() * 6 - 3);
            int side = rng.Next(4);
            float lx = side == 0 ? h : side == 2 ? -h : along, lz = side == 1 ? h : side == 3 ? -h : along;
            if (m.NearDoor(c, lx, lz, 0.4f)) return;
            Vector3 p, size, conduit;
            switch (side)
            {
                case 0: p = BunkerWorld.At(c, h, along, 1.5f); size = new Vector3(0.18f, 0.6f, 0.45f); break;
                case 1: p = BunkerWorld.At(c, along, h, 1.5f); size = new Vector3(0.45f, 0.6f, 0.18f); break;
                case 2: p = BunkerWorld.At(c, -h, along, 1.5f); size = new Vector3(0.18f, 0.6f, 0.45f); break;
                default: p = BunkerWorld.At(c, along, -h, 1.5f); size = new Vector3(0.45f, 0.6f, 0.18f); break;
            }
            mk.Box(kit.locker, p, size, 1f);
            mk.Box(kit.hazard, p + Vector3.up * 0.18f, size * 0.5f + new Vector3(0.02f, -0.24f, 0.02f), 0.3f);
            conduit = p + Vector3.up * ((Clear - 1.8f) * 0.5f + 0.3f);
            mk.Cylinder(kit.pipe, conduit, 0.03f, Clear - 1.8f, Vector3.up, 6);
        }

        static void Cables(CellId c)
        {
            float y = Clear - 0.12f;
            Vector3 a = BunkerWorld.At(c, -C * 0.5f + T * 0.5f + 0.15f, -C * 0.5f, y);
            Vector3 b = BunkerWorld.At(c, -C * 0.5f + T * 0.5f + 0.15f, C * 0.5f, y);
            mk.Box(kit.steel, (a + b) * 0.5f, new Vector3(0.3f, 0.05f, C), 1f);
            mk.Cylinder(kit.wire, (a + b) * 0.5f + new Vector3(-0.05f, -0.05f, 0), 0.025f, C, Vector3.forward, 5);
            mk.Cylinder(kit.wire, (a + b) * 0.5f + new Vector3(0.06f, -0.05f, 0), 0.02f, C, Vector3.forward, 5);
        }

        static void LampFixture(BunkerWorld w, CellId c, float lx, float lz, int kind)
        {
            if (kind == 0)
            {
                // red emergency light on the wall
                var p = BunkerWorld.At(c, lx, C * 0.5f - T * 0.5f - 0.08f, 2.9f);
                if (lx == 0 && lz == 0) p = BunkerWorld.At(c, -C * 0.5f + T * 0.5f + 0.08f, -1.5f, 2.9f);
                mk.Box(kit.lampHousing, p, new Vector3(0.3f, 0.2f, 0.16f));
                mk.Box(kit.redLamp, p + new Vector3(0, -0.02f, 0), new Vector3(0.2f, 0.12f, 0.18f));
                var li = Lamp(w, c.l, p + new Vector3(0, -0.1f, 0), new Color(1f, 0.18f, 0.08f), 6f, 9f);
                if (rng.NextDouble() < 0.4) li.gameObject.AddComponent<Flicker>().mode = 1;
            }
            else
            {
                // a fluorescent tube fitting on the ceiling
                var p = BunkerWorld.At(c, lx, lz, Clear - 0.12f);
                mk.Box(kit.lampHousing, p + Vector3.up * 0.06f, new Vector3(1.3f, 0.08f, 0.3f));
                mk.Box(kit.whiteLamp, p - Vector3.up * 0.02f, new Vector3(1.2f, 0.06f, 0.12f));
                var li = Lamp(w, c.l, p + Vector3.down * 0.25f, new Color(0.85f, 0.95f, 1f), 22f, 13f);
                if (kind == 2) li.gameObject.AddComponent<Flicker>().mode = 0;
            }
        }

        static void Prop(BunkerWorld w, CellId c, float lx, float lz, float yaw, int kind)
        {
            Vector3 g = BunkerWorld.At(c, lx, lz, 0);
            Quaternion rot = Quaternion.Euler(0, yaw, 0);
            void Block(Material mat, Vector3 localCentre, Vector3 size, float tile = 1.2f)
            {
                Vector3 centre = g + rot * localCentre;
                mk.Box(mat, centre, size, rot, tile);
                var go = new GameObject("prop");
                go.transform.SetParent(solids, false);
                go.transform.SetPositionAndRotation(centre, rot);
                go.AddComponent<BoxCollider>().size = size;
                go.isStatic = true;
            }
            switch (kind)
            {
                case 0: Block(kit.crate, new Vector3(0, 0.6f, 0), Vector3.one * 1.2f); break;
                case 1:
                    Block(kit.crate, new Vector3(0, 0.6f, 0), new Vector3(1.2f, 1.2f, 1.2f));
                    Block(kit.crate, new Vector3(1.25f, 0.6f, 0.1f), new Vector3(1.2f, 1.2f, 1.2f));
                    Block(kit.crate, new Vector3(0.3f, 1.6f, 0), new Vector3(0.8f, 0.8f, 0.8f));
                    break;
                case 2:
                    for (int i = 0; i < 3; i++)
                    {
                        Vector3 p = g + rot * new Vector3((i % 2) * 0.65f, 0.45f, (i / 2) * 0.65f);
                        mk.Cylinder(kit.barrel, p, 0.3f, 0.9f, Vector3.up, 14, 1f);
                        var go = new GameObject("barrel");
                        go.transform.SetParent(solids, false);
                        go.transform.position = p;
                        var cap = go.AddComponent<CapsuleCollider>();
                        cap.radius = 0.3f;
                        cap.height = 0.9f;
                        go.isStatic = true;
                    }
                    break;
                case 3:
                    Block(kit.locker, new Vector3(0, 1.0f, 0), new Vector3(0.9f, 2.0f, 0.5f), 1f);
                    Block(kit.locker, new Vector3(0.95f, 1.0f, 0), new Vector3(0.9f, 2.0f, 0.5f), 1f);
                    break;
                default:
                    Block(kit.barrier, new Vector3(0, 0.45f, 0), new Vector3(2.0f, 0.9f, 0.6f), 2f);
                    break;
            }
            w.cover.Add((c, g));
        }

        static void StartMarkings(CellId c)
        {
            // stencilled arrows and a painted square on the floor of a start room
            mk.Box(kit.hazard, BunkerWorld.At(c, 0, 0, 0.005f), new Vector3(3.2f, 0.01f, 0.12f), 0.4f);
            mk.Box(kit.hazard, BunkerWorld.At(c, 0, 0, 0.005f), new Vector3(0.12f, 0.01f, 3.2f), 0.4f);
        }

        // ------------------------------------------------------------------ water, key, door, traps, medkits

        static void Water(BunkerWorld w)
        {
            var root = new GameObject("Flood water").transform;
            root.SetParent(w.root, false);
            float s = MazeLayout.Size * C + 2f;
            var k = new MeshKit();
            for (int i = 0; i < 4; i++)
                for (int j = 0; j < 4; j++)
                {
                    float q = s / 4f;
                    k.Quad(kit.water, new Vector3(-s * 0.5f + q * (i + 0.5f), 0, -s * 0.5f + q * (j + 0.5f)), Vector3.up, Vector3.forward, q, q);
                }
            k.Flush(root, "water", false);
            root.position = new Vector3(0, -1f, 0);
            w.water = root;
        }

        static void Key(MazeLayout m, BunkerWorld w)
        {
            Vector3 g = BunkerWorld.At(m.keyCell, m.keyLx, m.keyLz, 0);
            var k = new MeshKit();
            var stand = new GameObject("Key stand").transform;
            stand.SetParent(w.levelRoots[m.keyCell.l], false);
            k.Box(kit.steel, g + Vector3.up * 0.45f, new Vector3(0.6f, 0.9f, 0.6f));
            k.Box(kit.hazard, g + Vector3.up * 0.905f, new Vector3(0.62f, 0.02f, 0.62f), 0.4f);
            k.Flush(stand, "stand");
            var sc = stand.gameObject.AddComponent<BoxCollider>();
            sc.center = g + Vector3.up * 0.45f;
            sc.size = new Vector3(0.6f, 0.9f, 0.6f);

            var keyGo = new GameObject("Key");
            keyGo.transform.SetParent(w.root, false);
            keyGo.transform.position = g + Vector3.up * 1.05f;
            var vis = new MeshKit();
            vis.Box(kit.keyGlow, new Vector3(0, 0, 0.06f), new Vector3(0.05f, 0.03f, 0.22f), 0.2f);
            vis.Cylinder(kit.keyGlow, new Vector3(0, 0, -0.1f), 0.07f, 0.03f, Vector3.up, 12, 0.2f);
            vis.Box(kit.keyGlow, new Vector3(0.04f, 0, 0.14f), new Vector3(0.06f, 0.03f, 0.03f), 0.2f);
            vis.Flush(keyGo.transform, "key", false);
            var light = new GameObject("key light").AddComponent<Light>();
            light.transform.SetParent(keyGo.transform, false);
            light.transform.localPosition = Vector3.up * 0.3f;
            light.type = LightType.Point;
            light.color = new Color(1f, 0.75f, 0.25f);
            light.intensity = 2.5f;
            light.range = 4.5f;
            light.shadows = LightShadows.None;
            var key = keyGo.AddComponent<KeyItem>();
            key.glow = light;
            key.home = keyGo.transform.position;
            w.key = key;
        }

        static BlastDoor BlastDoorAt(BunkerWorld w, int l, Vector3 doorCentre, Vector3 along, Vector3 outDir, float dw, float dh, Light day)
        {
            var go = new GameObject("Blast door");
            go.transform.SetParent(w.levelRoots[l], false);
            go.transform.position = doorCentre + Vector3.up * (dh * 0.5f);
            var k = new MeshKit();
            Vector3 size = (Mathf.Abs(along.z) > 0.5f) ? new Vector3(0.45f, dh + 0.1f, dw + 0.3f) : new Vector3(dw + 0.3f, dh + 0.1f, 0.45f);
            k.Box(kit.steel, Vector3.zero, size, 1f);
            // yellow and black stripes on the inside face, and a wheel
            Vector3 face = -outDir * (0.24f);
            for (int i = -3; i <= 3; i++)
            {
                Vector3 stripe = along * (i * 0.45f) + face;
                k.Box(i % 2 == 0 ? kit.hazard : kit.rust, stripe + Vector3.down * (dh * 0.5f - 0.3f), (Mathf.Abs(along.z) > 0.5f) ? new Vector3(0.04f, 0.5f, 0.44f) : new Vector3(0.44f, 0.5f, 0.04f), 0.4f);
            }
            k.Cylinder(kit.rust, face * 1.2f, 0.45f, 0.08f, -outDir, 16, 0.5f);
            k.Flush(go.transform, "door");
            var col = go.AddComponent<BoxCollider>();
            col.size = size;
            // green light and an EXIT sign over the door
            var signPos = doorCentre + Vector3.up * (dh + 0.35f) - outDir * (T * 0.5f + 0.05f);
            var sk = new MeshKit();
            sk.Box(kit.exitGlow, signPos, (Mathf.Abs(along.z) > 0.5f) ? new Vector3(0.06f, 0.3f, 0.9f) : new Vector3(0.9f, 0.3f, 0.06f), 0.9f);
            sk.Flush(w.levelRoots[l], "exit sign", false);
            var green = Lamp(w, l, signPos - outDir * 0.3f, new Color(0.2f, 1f, 0.35f), 7f, 10f);
            var door = go.AddComponent<BlastDoor>();
            door.leaf = go.transform;
            door.daylight = day;
            door.outward = outDir;
            door.inside = doorCentre - outDir * 1.6f;
            door.lamp = green;
            return door;
        }

        static void Door(MazeLayout m, BunkerWorld w) { }

        static Trap TrapAt(MazeLayout m, BunkerWorld w, TrapSpot t)
        {
            int l = t.cell.l;
            var go = new GameObject("Trap " + t.kind);
            go.transform.SetParent(w.levelRoots[l], false);
            var trap = go.AddComponent<Trap>();
            trap.kind = t.kind;
            trap.cell = t.cell;
            var k = new MeshKit();
            switch (t.kind)
            {
                case TrapKind.Hatch:
                {
                    // a rusted steel hatch in the floor; two of its bolts are loose and stick up
                    Vector3 c = BunkerWorld.At(t.cell, t.lx, t.lz, 0);
                    go.transform.position = c;
                    float hs = MazeLayout.HatchHalf;
                    k.Box(kit.rust, new Vector3(0, -0.04f, 0), new Vector3(hs * 2f, 0.08f, hs * 2f), 1f);
                    k.Box(kit.steel, new Vector3(0, 0.004f, 0), new Vector3(hs * 2f - 0.2f, 0.01f, 0.08f), 1f);
                    for (int i = 0; i < 4; i++)
                    {
                        float bx = (i % 2 == 0 ? -1 : 1) * (hs - 0.1f), bz = (i < 2 ? -1 : 1) * (hs - 0.1f);
                        float up = i == 1 || i == 2 ? 0.05f : 0.01f;
                        k.Cylinder(kit.steel, new Vector3(bx, up * 0.5f, bz), 0.035f, up + 0.02f, i == 2 ? new Vector3(0.3f, 1, 0) : Vector3.up, 6);
                    }
                    k.Flush(go.transform, "hatch");
                    var col = go.AddComponent<BoxCollider>();
                    col.center = new Vector3(0, -0.2f, 0);
                    col.size = new Vector3(hs * 2f, 0.4f, hs * 2f);
                    trap.centre = c;
                    trap.radius = hs * 0.9f;
                    break;
                }
                case TrapKind.Ceiling:
                {
                    Vector3 c = BunkerWorld.At(t.cell, t.lx, t.lz, Clear);
                    go.transform.position = c;
                    // cracks and a sagging patch of ceiling with a few hanging chunks
                    k.Quad(kit.crack, new Vector3(0, -0.07f, 0), Vector3.down, Vector3.forward, 3.4f, 3.4f);
                    for (int i = 0; i < 5; i++)
                    {
                        float a = i * 1.26f;
                        k.Box(kit.ceiling, new Vector3(Mathf.Cos(a) * 0.9f, -0.12f - (i % 3) * 0.05f, Mathf.Sin(a) * 0.9f), new Vector3(0.35f, 0.14f, 0.3f), Quaternion.Euler(i * 11, i * 40, i * 7), 1f);
                    }
                    k.Flush(go.transform, "crack", false);
                    var col = go.AddComponent<BoxCollider>();
                    col.center = new Vector3(0, -0.1f, 0);
                    col.size = new Vector3(2.4f, 0.2f, 2.4f);
                    trap.centre = c - Vector3.up * Clear;
                    trap.radius = 1.4f;
                    trap.debrisMat = kit.ceiling;
                    break;
                }
                case TrapKind.Gas:
                {
                    Vector3 c = BunkerWorld.At(t.cell, t.lx, t.lz, 0);
                    go.transform.position = c;
                    // a broken valve on a pipe; the green haze is made by the trap itself
                    k.Cylinder(kit.pipe, new Vector3(0, 0.25f, 0), 0.12f, 0.5f, Vector3.up, 10);
                    k.Cylinder(kit.rust, new Vector3(0, 0.55f, 0), 0.2f, 0.05f, Vector3.up, 12);
                    k.Box(kit.hazard, new Vector3(0, 0.02f, 0), new Vector3(0.8f, 0.03f, 0.8f), 0.4f);
                    k.Flush(go.transform, "valve");
                    trap.centre = c;
                    trap.radius = 3.2f;
                    trap.gasMat = kit.gas;
                    break;
                }
                default:
                {
                    // a wire across a doorway at ankle height, a small charge on each side
                    int d = t.side;   // 0 east doorway, 1 north doorway
                    Vector3 door = BunkerWorld.DoorPoint(m, t.cell, d);
                    Vector3 along = d == 0 ? Vector3.forward : Vector3.right;
                    Vector3 inward = d == 0 ? Vector3.left : Vector3.back;
                    Vector3 c = door + inward * 0.5f;
                    go.transform.position = c;
                    float hw = MazeLayout.DoorWidth * 0.5f;
                    for (int e = -1; e <= 1; e += 2)
                        k.Box(kit.rust, along * (e * (hw - 0.05f)) + Vector3.up * 0.12f, new Vector3(0.12f, 0.16f, 0.12f), 0.5f);
                    k.Flush(go.transform, "charges");
                    var lr = go.AddComponent<LineRenderer>();
                    lr.useWorldSpace = true;
                    lr.positionCount = 2;
                    lr.SetPosition(0, c + along * (hw - 0.1f) + Vector3.up * 0.14f);
                    lr.SetPosition(1, c - along * (hw - 0.1f) + Vector3.up * 0.14f);
                    lr.widthMultiplier = 0.006f;
                    lr.sharedMaterial = kit.wire;
                    lr.shadowCastingMode = ShadowCastingMode.Off;
                    var col = go.AddComponent<BoxCollider>();
                    col.center = along * (hw - 0.05f) + Vector3.up * 0.12f;
                    col.size = new Vector3(0.14f, 0.18f, 0.14f);
                    trap.centre = c;
                    trap.wireA = lr.GetPosition(0);
                    trap.wireB = lr.GetPosition(1);
                    trap.radius = hw;
                    break;
                }
            }
            return trap;
        }

        /// An open steel case with a gun lying on it (the gun is a simple stand-in shape for now).
        static GunCase GunCaseAt(BunkerWorld w, CellId c, float lx, float lz, Soldier.Gun kind)
        {
            var go = new GameObject("Gun case");
            go.transform.SetParent(w.levelRoots[c.l], false);
            go.transform.position = BunkerWorld.At(c, lx, lz, 0);
            var k = new MeshKit();
            k.Box(kit.locker, new Vector3(0, 0.2f, 0), new Vector3(1.1f, 0.4f, 0.5f), 1f);
            k.Box(kit.hazard, new Vector3(0, 0.405f, -0.22f), new Vector3(1.1f, 0.01f, 0.05f), 0.4f);
            k.Flush(go.transform, "case");
            var gunRoot = new GameObject("gun").transform;
            gunRoot.SetParent(go.transform, false);
            var gk = new MeshKit();
            float len = kind == Soldier.Gun.Smg ? 0.6f : kind == Soldier.Gun.Marksman ? 1.05f : 0.9f;
            gk.Box(kit.lampHousing, new Vector3(0, 0.46f, 0), new Vector3(len, 0.07f, 0.06f), 0.5f);
            gk.Box(kit.lampHousing, new Vector3(-len * 0.3f, 0.45f, 0), new Vector3(0.25f, 0.1f, 0.05f), 0.5f);
            gk.Box(kit.lampHousing, new Vector3(len * 0.05f, 0.42f, 0), new Vector3(0.05f, 0.12f, 0.04f), 0.5f);
            if (kind == Soldier.Gun.Marksman) gk.Cylinder(kit.steel, new Vector3(0.05f, 0.53f, 0), 0.03f, 0.3f, Vector3.right, 8);
            if (kind == Soldier.Gun.Shotgun) gk.Cylinder(kit.rust, new Vector3(len * 0.2f, 0.45f, 0), 0.03f, len * 0.5f, Vector3.right, 8);
            gk.Flush(gunRoot, "gun");
            var col = go.AddComponent<BoxCollider>();
            col.center = new Vector3(0, 0.2f, 0);
            col.size = new Vector3(1.1f, 0.4f, 0.5f);
            var gc = go.AddComponent<GunCase>();
            gc.kind = kind;
            gc.cell = c;
            return gc;
        }

        static Medkit MedkitAt(BunkerWorld w, CellId c, float lx, float lz)
        {
            var go = new GameObject("Medkit");
            go.transform.SetParent(w.levelRoots[c.l], false);
            go.transform.position = BunkerWorld.At(c, lx, lz, 0);
            var k = new MeshKit();
            k.Box(kit.medkit, new Vector3(0, 0.12f, 0), new Vector3(0.5f, 0.24f, 0.34f), 0.5f);
            k.Box(kit.steel, new Vector3(0, 0.25f, 0), new Vector3(0.16f, 0.03f, 0.04f), 0.5f);
            k.Flush(go.transform, "medkit");
            return go.AddComponent<Medkit>();
        }
    }
}
