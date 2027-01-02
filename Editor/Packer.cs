using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace AnyBake
{
    // The texels an object needs in a lightmap: its surface and 2 texels around it. The holes stay free for smaller objects.
    class Shape
    {
        public const int Border = 2;
        public readonly int w, h, count;           // with the border
        public readonly Vector2Int[][] runs;       // per row: first texel, how many
        public readonly int widest, longest;       // the row with the longest run, and that run

        // points: the triangles in texels, from the corner of the object's rectangle.
        public Shape(Vector2[] points, int width, int height)
        {
            w = width + 2 * Border; h = height + 2 * Border; runs = new Vector2Int[h][];
            var rows = new ulong[h][];
            for (int y = 0; y < h; y++) rows[y] = new ulong[(w + 63) / 64];
            for (int i = 0; i < points.Length; i += 3)
            {
                // From here on in texel centers of the shape. A texel is needed when a square of 2 texels around its center touches the triangle.
                Vector2 a = points[i] + Vector2.one * (Border - 0.5f), b = points[i + 1] + Vector2.one * (Border - 0.5f), c = points[i + 2] + Vector2.one * (Border - 0.5f);
                if ((b.x - a.x) * (c.y - a.y) < (b.y - a.y) * (c.x - a.x)) { var t = b; b = c; c = t; }
                float left = Mathf.Min(a.x, Mathf.Min(b.x, c.x)) - Border, right = Mathf.Max(a.x, Mathf.Max(b.x, c.x)) + Border;
                int y0 = Mathf.Max(0, Mathf.CeilToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y)) - Border)), y1 = Mathf.Min(h - 1, Mathf.FloorToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y)) + Border));
                for (int y = y0; y <= y1; y++)
                {
                    float from = left, to = right;
                    Side(a, b, y, ref from, ref to); Side(b, c, y, ref from, ref to); Side(c, a, y, ref from, ref to);
                    int x0 = Mathf.Max(0, Mathf.CeilToInt(from - 0.001f)), x1 = Mathf.Min(w - 1, Mathf.FloorToInt(to + 0.001f));
                    for (int x = x0; x <= x1; x = (x | 63) + 1)
                    {
                        int last = Mathf.Min(x1, x | 63);
                        rows[y][x >> 6] |= ~0UL >> (63 - (last - x)) << (x & 63);
                    }
                }
            }
            for (int y = 0; y < h; y++)
            {
                var found = new List<Vector2Int>(); int from = -1;
                for (int x = 0; x <= w; x++)
                {
                    bool on = x < w && (rows[y][x >> 6] >> (x & 63) & 1) != 0;
                    if (on && from < 0) from = x;
                    else if (!on && from >= 0) 
                    {
                        found.Add(new Vector2Int(from, x - from)); count += x - from;
                        if (x - from > longest) { longest = x - from; widest = y; }
                        from = -1;
                    }
                }
                runs[y] = found.ToArray();
            }
        }

        // Keeps the part of row y on the inner side of an edge, 2 texels out.
        static void Side(Vector2 u, Vector2 v, int y, ref float from, ref float to)
        {
            float nx = u.y - v.y, ny = v.x - u.x, rest = ny * (y - u.y) - nx * u.x + Border * (Mathf.Abs(nx) + Mathf.Abs(ny)); // inside: nx * x + rest >= 0
            if (nx > 1e-6f) from = Mathf.Max(from, -rest / nx);
            else if (nx < -1e-6f) to = Mathf.Min(to, -rest / nx);
            else if (rest < -1e-4f) to = float.MinValue;
        }
    }

    // One lightmap being filled. Each shape goes to the lowest free place, then the leftmost: the same shapes in the same order always give the same lightmap.
    class Page
    {
        readonly int width, height, words;
        readonly ulong[][] used, own = new ulong[3][];
        readonly int[] gap;                        // the longest free run of each row
        // Where the search ended for the last shape of about this size, and goes on for the next: from the bottom each time, 5000 different objects took minutes.
        readonly Dictionary<(int, int), int> from = new Dictionary<(int, int), int>();
        static int Step(int n) { return Mathf.FloorToInt(Mathf.Log(n, 2) * 2); } // sizes up to 41% apart are alike

        public Page(int width, int height)
        {
            this.width = width; this.height = height; words = (width + 63) / 64;
            used = new ulong[height][]; gap = new int[height];
            for (int y = 0; y < height; y++) { used[y] = new ulong[words]; gap[y] = width; }
        }

        public bool Place(Shape s, out Vector2Int at)
        {
            at = Vector2Int.zero;
            int start, rows = height - s.h + 1, bestY = int.MaxValue, bestX = 0, step = Math.Max(1, s.h / 16); // tall shapes skip rows, then go down from where they fit
            if (s.w > width || rows <= 0) return false;
            var alike = (Step(s.longest), Step(s.h));
            from.TryGetValue(alike, out start);
            var gate = new object(); var likely = new List<int>(64);
            for (int next = start; next < rows && bestY == int.MaxValue;)
            {
                likely.Clear();
                for (; next < rows && likely.Count < 64; next = next == rows - 1 ? rows : Math.Min(next + step, rows - 1)) if (gap[next + s.widest] >= s.longest) likely.Add(next);
                // Alone for the first few: most small shapes end there, and sharing the work out has a cost.
                int few = Math.Min(8, likely.Count);
                for (int i = 0; i < few && bestY == int.MaxValue; i++) if ((bestX = Try(s, likely[i], own)) >= 0) bestY = likely[i];
                if (bestY == int.MaxValue) Parallel.For(few, likely.Count, () => new ulong[3][], (i, state, bits) =>
                {
                    int y = likely[i], x = y > bestY ? -1 : Try(s, y, bits);
                    if (x >= 0) lock (gate) if (y < bestY) { bestY = y; bestX = x; }
                    return bits;
                }, bits => { });
            }
            from[alike] = Math.Min(bestY, rows);
            if (bestY == int.MaxValue) return false;
            for (int x; bestY > 0 && (x = Try(s, bestY - 1, own)) >= 0; bestY--) bestX = x;
            for (int r = 0; r < s.h; r++)
            {
                var row = used[bestY + r];
                foreach (var run in s.runs[r]) for (int x = bestX + run.x, end = x + run.y; x < end; x++) row[x >> 6] |= 1UL << (x & 63);
                int open = 0, longest = 0;
                for (int x = 0; x < width; x++)
                    if ((x & 63) == 0 && row[x >> 6] == ~0UL) { open = 0; x += 63; }
                    else if ((row[x >> 6] >> (x & 63) & 1) != 0) open = 0;
                    else if (++open > longest) longest = open;
                gap[bestY + r] = longest;
            }
            at = new Vector2Int(bestX, bestY);
            return true;
        }

        // The first x where the shape fits with its first row on y, -1 without any. All x at once, a bit each.
        int Try(Shape s, int y, ulong[][] bits)
        {
            if (bits[0] == null) for (int i = 0; i < 3; i++) bits[i] = new ulong[words];
            ulong[] bad = bits[0], hit = bits[1], more = bits[2];
            for (int i = 0; i < words; i++)
            {
                int past = width - s.w + 1 - i * 64; // from here on, the shape sticks out
                bad[i] = past <= 0 ? ~0UL : past >= 64 ? 0 : ~0UL << past;
            }
            // From the row with the longest run on: the likeliest to rule places out.
            for (int k = 0; k < s.h; k++)
            {
                int r = (s.widest + k) % s.h;
                if (gap[y + r] == width) continue;
                foreach (var run in s.runs[r])
                {
                    // hit: the x whose run of texels meets a taken one, by doubling.
                    Shift(used[y + r], run.x, hit);
                    for (int have = 1; have < run.y;)
                    {
                        int by = Math.Min(have, run.y - have);
                        Shift(hit, by, more);
                        for (int i = 0; i < words; i++) hit[i] |= more[i];
                        have += by;
                    }
                    ulong all = ~0UL;
                    for (int i = 0; i < words; i++) all &= bad[i] |= hit[i];
                    if (all == ~0UL) return -1;
                }
            }
            for (int i = 0; i < words; i++) if (bad[i] != ~0UL) for (int x = 0; ; x++) if ((bad[i] >> x & 1) == 0) return i * 64 + x;
            return -1;
        }

        static void Shift(ulong[] a, int n, ulong[] into)
        {
            int w = n >> 6, b = n & 63, L = a.Length;
            for (int i = 0; i < L; i++)
            {
                ulong low = i + w < L ? a[i + w] : ~0UL, high = i + w + 1 < L ? a[i + w + 1] : ~0UL;
                into[i] = b == 0 ? low : low >> b | high << (64 - b);
            }
        }
    }
}
