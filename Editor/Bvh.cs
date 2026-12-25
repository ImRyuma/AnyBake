using System.Collections.Generic;
using UnityEngine;

namespace AnyBake
{
    // Binned-SAH BVH built on the CPU, with four children per node, traversed in AnyBakeCore.hlsl.
    public static class Bvh
    {
        // Must match struct Node in AnyBakeCore.hlsl. The boxes of the four children, one per component; child: above 0 a node, below 0 the
        // leaf ~(first triangle slot * 4 + its triangles - 1), 0 none.
        public struct Node { public Vector4 minX, minY, minZ, maxX, maxY, maxZ; public Int4 child; }
        public struct Int4 { public int a, b, c, d; public int this[int i] { get { return i == 0 ? a : i == 1 ? b : i == 2 ? c : d; } set { if (i == 0) a = value; else if (i == 1) b = value; else if (i == 2) c = value; else d = value; } } }
        public const int Stride = 112;

        // Two children per node, while building. count > 0: leaf, leftFirst = first triangle slot.
        struct Node2 { public Vector3 min; public int leftFirst; public Vector3 max; public int count; }

        const int Bins = 16, LeafSize = 4; // a leaf's count takes 2 bits
        // A node of four takes two levels and leaves at most three children on the path tracer's stack (STACK in AnyBakeCore.hlsl): a
        // deeper tree would lose triangles there without a word.
        const int MaxDepth = 42;

        struct Job { public int node, first, count, depth; }

        static float HalfArea(Vector3 lo, Vector3 hi)
        {
            Vector3 e = hi - lo;
            return e.x * e.y + e.y * e.z + e.z * e.x;
        }

        // v: 3 world-space vertices per triangle. order[slot] = source triangle index.
        public static Node[] Build(List<Vector3> v, out int[] order)
        {
            int n = v.Count / 3;
            var lo = new Vector3[n]; var hi = new Vector3[n]; var cen = new Vector3[n];
            order = new int[n];
            for (int i = 0; i < n; i++)
            {
                Vector3 a = v[i * 3], b = v[i * 3 + 1], c = v[i * 3 + 2];
                lo[i] = Vector3.Min(a, Vector3.Min(b, c));
                hi[i] = Vector3.Max(a, Vector3.Max(b, c));
                cen[i] = (lo[i] + hi[i]) * 0.5f;
                order[i] = i;
            }

            var nodes = new List<Node2>(2 * n) { new Node2() };
            // The top of the tree on one thread, then its branches in parallel, each in a list of its own (its root first).
            var branches = new List<Job>();
            Split(nodes, new Job { count = n }, order, lo, hi, cen, Mathf.Max(n / 16, 4096), branches);
            var built = new List<Node2>[branches.Count];
            var slots = order;
            System.Threading.Tasks.Parallel.For(0, built.Length, i =>
            {
                var job = branches[i];
                built[i] = new List<Node2>(2 * job.count) { new Node2() };
                Split(built[i], new Job { first = job.first, count = job.count, depth = job.depth }, slots, lo, hi, cen, 0, null);
            });
            for (int i = 0; i < built.Length; i++)
            {
                int offset = nodes.Count - 1;
                for (int k = 0; k < built[i].Count; k++)
                {
                    var node = built[i][k];
                    if (node.count == 0) node.leftFirst += offset;
                    if (k == 0) nodes[branches[i].node] = node; else nodes.Add(node);
                }
            }
            return Widen(nodes);
        }

        // Every other level is taken out: a node gets its grandchildren as children.
        static Node[] Widen(List<Node2> two)
        {
            var wide = new List<Node>(two.Count / 3 + 1) { new Node() };
            var from = new List<int> { 0 }; // the node of two each one stands for
            var kids = new List<int>(4);
            for (int i = 0; i < wide.Count; i++)
            {
                var n = two[from[i]];
                kids.Clear();
                if (n.count > 0) kids.Add(from[i]); // a tree of one leaf
                else for (int k = n.leftFirst; k < n.leftFirst + 2; k++)
                    if (two[k].count > 0) kids.Add(k); else { kids.Add(two[k].leftFirst); kids.Add(two[k].leftFirst + 1); }
                var w = new Node();
                for (int k = 0; k < kids.Count; k++)
                {
                    var c = two[kids[k]];
                    w.minX[k] = c.min.x; w.minY[k] = c.min.y; w.minZ[k] = c.min.z; w.maxX[k] = c.max.x; w.maxY[k] = c.max.y; w.maxZ[k] = c.max.z;
                    if (c.count > 0) { w.child[k] = ~(c.leftFirst * 4 + c.count - 1); continue; }
                    w.child[k] = wide.Count;
                    wide.Add(new Node()); from.Add(kids[k]);
                }
                wide[i] = w;
            }
            return wide.ToArray();
        }

        // Splits a node down to leaves, or down to `small` triangles, left in `rest`.
        static void Split(List<Node2> nodes, Job root, int[] order, Vector3[] lo, Vector3[] hi, Vector3[] cen, int small, List<Job> rest)
        {
            Vector3 inf = Vector3.positiveInfinity;
            var todo = new Stack<Job>();
            todo.Push(root);
            var binLo = new Vector3[Bins]; var binHi = new Vector3[Bins];
            var binN = new int[Bins]; var rightCost = new float[Bins];

            while (todo.Count > 0)
            {
                var job = todo.Pop();
                if (job.count <= small) { rest.Add(job); continue; }
                int first = job.first, count = job.count, end = first + count;
                Vector3 bl = inf, bh = -inf, cl = inf, ch = -inf;
                for (int i = first; i < end; i++)
                {
                    int t = order[i];
                    bl = Vector3.Min(bl, lo[t]); bh = Vector3.Max(bh, hi[t]);
                    cl = Vector3.Min(cl, cen[t]); ch = Vector3.Max(ch, cen[t]);
                }
                var node = new Node2 { min = bl, max = bh, leftFirst = first, count = count };

                if (count > LeafSize)
                {
                    int mid = first + count / 2; // fallback: median split, valid because bounds are recomputed per node
                    Vector3 e = ch - cl;
                    int ax = 0, split = -1; float best = float.MaxValue;
                    // Too deep: halving reaches the leaves in time.
                    for (int a = 0; a < 3 && job.depth + Mathf.Ceil(Mathf.Log(count, 2)) < MaxDepth; a++)
                    {
                        if (!(e[a] > 0)) continue;
                        float k = Bins / e[a], c0 = cl[a];
                        for (int b = 0; b < Bins; b++) { binN[b] = 0; binLo[b] = inf; binHi[b] = -inf; }
                        for (int i = first; i < end; i++)
                        {
                            int t = order[i];
                            int b = Mathf.Min(Bins - 1, (int)((cen[t][a] - c0) * k));
                            binN[b]++;
                            binLo[b] = Vector3.Min(binLo[b], lo[t]); binHi[b] = Vector3.Max(binHi[b], hi[t]);
                        }
                        Vector3 sl = inf, sh = -inf; int sn = 0;
                        for (int b = Bins - 1; b > 0; b--)
                        {
                            sl = Vector3.Min(sl, binLo[b]); sh = Vector3.Max(sh, binHi[b]); sn += binN[b];
                            rightCost[b] = sn > 0 ? sn * HalfArea(sl, sh) : float.MaxValue;
                        }
                        sl = inf; sh = -inf; sn = 0;
                        for (int b = 0; b < Bins - 1; b++)
                        {
                            sl = Vector3.Min(sl, binLo[b]); sh = Vector3.Max(sh, binHi[b]); sn += binN[b];
                            if (sn == 0 || rightCost[b + 1] == float.MaxValue) continue;
                            float cost = sn * HalfArea(sl, sh) + rightCost[b + 1];
                            if (cost < best) { best = cost; split = b + 1; ax = a; }
                        }
                    }
                    if (split > 0)
                    {
                        float k = Bins / e[ax], c0 = cl[ax];
                        int i = first, j = end - 1;
                        while (i <= j)
                        {
                            int t = order[i];
                            if (Mathf.Min(Bins - 1, (int)((cen[t][ax] - c0) * k)) < split) i++;
                            else { order[i] = order[j]; order[j] = t; j--; }
                        }
                        if (i > first && i < end) mid = i;
                    }
                    node.leftFirst = nodes.Count; node.count = 0;
                    nodes.Add(new Node2()); nodes.Add(new Node2());
                    todo.Push(new Job { node = node.leftFirst, first = first, count = mid - first, depth = job.depth + 1 });
                    todo.Push(new Job { node = node.leftFirst + 1, first = mid, count = end - mid, depth = job.depth + 1 });
                }
                nodes[job.node] = node;
            }
        }
    }
}
