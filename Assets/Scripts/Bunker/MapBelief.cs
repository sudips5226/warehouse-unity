using System;
using System.Collections.Generic;

namespace Bunker
{
    /// What one bot believes about the bunker's layout. It starts from the bot's own (partial, sometimes wrong)
    /// memory of the 10-second map, fades with time unless refreshed, and becomes certain for rooms it has
    /// actually stood in. The bot plans routes on this belief, never on the true map, so a bot with a poor
    /// memory really does take wrong turns and has to explore.
    public sealed class MapBelief
    {
        public const int Dirs = 6;        // 0 east, 1 north, 2 west, 3 south, 4 up a stair, 5 down a stair
        const int N = MazeLayout.Levels * MazeLayout.Size * MazeLayout.Size;

        readonly MazeLayout truth;        // only used when the bot sees a room for itself, or at the preview
        readonly float[] conf = new float[N * Dirs];   // > 0: believes there's a way through; < 0: believes it's a wall
        readonly bool[] firsthand = new bool[N * Dirs];
        public readonly float[] visitedAt = new float[N];
        public readonly float[] danger = new float[N];
        public CellId exitGuess;
        public float exitConf;
        public CellId keyGuess;
        public float keyConf;

        public MapBelief(MazeLayout truth)
        {
            this.truth = truth;
            for (int i = 0; i < N; i++) visitedAt[i] = -1f;
        }

        public static CellId FromIndex(int i)
        {
            int s = MazeLayout.Size;
            return new CellId(i / (s * s), i % s, (i / s) % s);
        }

        public static bool Neighbour(CellId c, int d, out CellId n)
        {
            if (d < 4) n = MazeLayout.Step(c, d);
            else n = new CellId(c.l + (d == 4 ? 1 : -1), c.x, c.y);
            return n.l >= 0 && n.l < MazeLayout.Levels && MazeLayout.Inside(n.x, n.y);
        }

        static int Opp(int d) => d < 4 ? (d + 2) % 4 : 9 - d;

        /// The truth for one way out of a room.
        public bool TrulyOpen(CellId c, int d)
        {
            if (d < 4) return truth.LinkTo(c, d) != Link.Wall;
            if (d == 4) return truth.StairBottomAt(c, out _);
            return truth.StairTopAt(c, out _);
        }

        public float Get(CellId c, int d) => conf[c.Index * Dirs + d];

        void Set(CellId c, int d, float v, bool seen)
        {
            int i = c.Index * Dirs + d;
            conf[i] = v;
            firsthand[i] = firsthand[i] || seen;
            if (Neighbour(c, d, out var n))
            {
                int j = n.Index * Dirs + Opp(d);
                conf[j] = v;
                firsthand[j] = firsthand[j] || seen;
            }
        }

        /// Looking at the map for 10 seconds before the match: what this bot takes in depends on its memory,
        /// what it cares about (the key area, the exit, stairs to escape the water) and how far things are
        /// from where its squad starts. A few things it remembers wrong.
        public void Memorize(Personality p, CellId start, Random r)
        {
            for (int i = 0; i < N; i++)
            {
                var c = FromIndex(i);
                for (int d = 0; d < Dirs; d++)
                {
                    if (!Neighbour(c, d, out var n) || n.Index < c.Index) continue;   // each link once
                    bool open = TrulyOpen(c, d);
                    float dist = Math.Abs(c.x - start.x) + Math.Abs(c.y - start.y) + Math.Abs(c.l - start.l) * 3;
                    float attention = 0.15f + p.memory * 0.75f - dist * 0.035f;
                    if (d >= 4 && open) attention += 0.25f + p.caution * 0.15f;              // stairs stand out on the map
                    if (c.l == 1 && c.x >= 2 && c.x <= 4 && c.y >= 2 && c.y <= 4) attention += p.greed * 0.2f;
                    if (c.l == MazeLayout.Levels - 1) attention += p.greed * 0.1f;
                    attention += (float)(r.NextDouble() - 0.5) * 0.25f;
                    if (r.NextDouble() > attention) continue;
                    bool right = r.NextDouble() > (1f - p.memory) * 0.15f;
                    float strength = 0.45f + p.memory * 0.45f + (float)(r.NextDouble() - 0.5) * 0.1f;
                    Set(c, d, (open == right ? 1f : -1f) * strength, false);
                }
            }
            // the exit is marked big on the map; most remember it, some only roughly
            if (r.NextDouble() < 0.55 + 0.45 * p.memory)
            {
                exitGuess = truth.exitCell;
                exitConf = 0.7f + 0.3f * p.memory;
            }
            else
            {
                var e = truth.exitCell;
                int nx = Math.Max(0, Math.Min(MazeLayout.Size - 1, e.x + r.Next(-2, 3)));
                int ny = Math.Max(0, Math.Min(MazeLayout.Size - 1, e.y + r.Next(-2, 3)));
                exitGuess = new CellId(e.l, nx, ny);
                exitConf = 0.3f;
            }
            // the key isn't on the map; everyone knows only "somewhere on level 2", so each bot has its own
            // first hunch of where to look
            keyGuess = new CellId(1, r.Next(1, MazeLayout.Size - 1), r.Next(1, MazeLayout.Size - 1));
            keyConf = 0.3f;
        }

        /// Standing in a room: the bot sees its doorways, open sides and any stair for itself.
        public void Observe(CellId c, float now)
        {
            visitedAt[c.Index] = now;
            for (int d = 0; d < Dirs; d++)
                if (Neighbour(c, d, out _)) Set(c, d, TrulyOpen(c, d) ? 1f : -1f, true);
            if (c == truth.exitCell) { exitGuess = c; exitConf = 1f; }
            else if (c == exitGuess && exitConf < 1f) exitConf = 0f;     // it isn't here after all
        }

        /// Memories fade: second-hand ones (the preview, a squadmate's call) quickly for a bot with a poor
        /// memory, first-hand ones slowly.
        public void Fade(float dt, float memory)
        {
            float rate = (1f - memory) * 0.004f * dt;
            for (int i = 0; i < conf.Length; i++)
            {
                float v = conf[i];
                if (v == 0f) continue;
                float r = firsthand[i] ? rate * 0.2f : rate;
                conf[i] = v > 0 ? Math.Max(0f, v - r) : Math.Min(0f, v + r);
            }
            for (int i = 0; i < N; i++) if (danger[i] > 0) danger[i] = Math.Max(0, danger[i] - dt * 0.01f);
            if (exitConf < 1f) exitConf = Math.Max(0.05f, exitConf - rate * 0.5f);
        }

        /// A squadmate's call-out or something seen through a doorway: belief that a room connects.
        public void Hint(CellId c, int d, bool open, float strength)
        {
            if (!Neighbour(c, d, out _)) return;
            float cur = Get(c, d);
            if (Math.Abs(cur) >= strength) return;
            Set(c, d, open ? strength : -strength, false);
        }

        public struct Costs
        {
            public float unknown;              // cost of a way the bot isn't sure about (a risk-taker guesses it's open)
            public float stair;
            public Func<CellId, float> extra;  // per-room extra cost: danger, enemies, water...
        }

        /// The cheapest route the bot believes in, as a list of rooms (first = `from`). Empty when it knows
        /// no way at all.
        public List<CellId> Plan(CellId from, CellId to, Costs k)
        {
            var dist = Search(from, k, out var prev, to.Index);
            return PathTo(dist, prev, to);
        }

        /// Route lengths from `from` to every room the bot believes it can reach (float.MaxValue where it can't).
        public float[] Search(CellId from, Costs k, out int[] prev, int stopAt = -1)
        {
            var dist = new float[N];
            prev = new int[N];
            var done = new bool[N];
            for (int i = 0; i < N; i++) { dist[i] = float.MaxValue; prev[i] = -1; }
            dist[from.Index] = 0;
            for (int iter = 0; iter < N; iter++)
            {
                int u = -1;
                float best = float.MaxValue;
                for (int i = 0; i < N; i++) if (!done[i] && dist[i] < best) { best = dist[i]; u = i; }
                if (u < 0) break;
                if (u == stopAt) break;
                done[u] = true;
                var cu = FromIndex(u);
                for (int d = 0; d < Dirs; d++)
                {
                    if (!Neighbour(cu, d, out var n) || done[n.Index]) continue;
                    float v = Get(cu, d);
                    float cost;
                    if (v > 0.25f) cost = 1f + (1f - v) * 0.6f;
                    else if (v < -0.25f) continue;
                    else cost = k.unknown;
                    if (d >= 4) cost += k.stair;
                    cost += danger[n.Index];
                    if (k.extra != null) cost += k.extra(n);
                    float nd = dist[u] + cost;
                    if (nd < dist[n.Index]) { dist[n.Index] = nd; prev[n.Index] = u; }
                }
            }
            return dist;
        }

        public static List<CellId> PathTo(float[] dist, int[] prev, CellId to)
        {
            var path = new List<CellId>();
            if (dist[to.Index] == float.MaxValue) return path;
            for (int i = to.Index; i >= 0; i = prev[i]) path.Add(FromIndex(i));
            path.Reverse();
            return path;
        }

        /// The direction (0..5) from one room to the next in a route.
        public static int DirTo(CellId a, CellId b)
        {
            if (b.l > a.l) return 4;
            if (b.l < a.l) return 5;
            for (int d = 0; d < 4; d++) if (a.x + MazeLayout.DX[d] == b.x && a.y + MazeLayout.DY[d] == b.y) return d;
            return -1;
        }

        public bool Visited(CellId c) => visitedAt[c.Index] >= 0f;

        /// How much of the bunker's layout it still holds in its head (0..1): links it's sure about.
        public float Known()
        {
            int n = 0, k = 0;
            for (int i = 0; i < conf.Length; i++)
            {
                if (!Neighbour(FromIndex(i / Dirs), i % Dirs, out _)) continue;
                n++;
                if (Math.Abs(conf[i]) > 0.25f) k++;
            }
            return n > 0 ? k / (float)n : 0f;
        }

        public int VisitedCount()
        {
            int n = 0;
            for (int i = 0; i < N; i++) if (visitedAt[i] >= 0f) n++;
            return n;
        }
    }
}
