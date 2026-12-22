using System.Collections.Generic;
using UnityEngine;

namespace AnyBake
{
    // Binned-SAH BVH built on the CPU, traversed in AnyBake.compute.
    public static class Bvh
    {
        // Must match struct Node in AnyBake.compute (32 bytes). count > 0: leaf, leftFirst = first triangle slot.
        public struct Node { public Vector3 min; public int leftFirst; public Vector3 max; public int count; }

        const int Bins = 8, LeafSize = 4;
        const int MaxDepth = 48; // STACK in AnyBakeCore.hlsl: a deeper tree would lose triangles there without a word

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

            var nodes = new List<Node>(2 * n) { new Node() };
            // The top of the tree on one thread, then its branches in parallel, each in a list of its own (its root first).
            var branches = new List<Job>();
            Split(nodes, new Job { count = n }, order, lo, hi, cen, Mathf.Max(n / 16, 4096), branches);
            var built = new List<Node>[branches.Count];
            var slots = order;
            System.Threading.Tasks.Parallel.For(0, built.Length, i =>
            {
                var job = branches[i];
                built[i] = new List<Node>(2 * job.count) { new Node() };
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
            return nodes.ToArray();
        }

        // Splits a node down to leaves, or down to `small` triangles, left in `rest`.
        static void Split(List<Node> nodes, Job root, int[] order, Vector3[] lo, Vector3[] hi, Vector3[] cen, int small, List<Job> rest)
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
                var node = new Node { min = bl, max = bh, leftFirst = first, count = count };

                if (count > LeafSize)
                {
                    int mid = first + count / 2; // fallback: median split, valid because bounds are recomputed per node
                    Vector3 e = ch - cl;
                    int ax = e.x > e.y ? (e.x > e.z ? 0 : 2) : (e.y > e.z ? 1 : 2);
                    if (e[ax] > 0 && job.depth + Mathf.Ceil(Mathf.Log(count, 2)) < MaxDepth) // else halving: it reaches the leaves in time
                    {
                        float k = Bins / e[ax], c0 = cl[ax];
                        for (int b = 0; b < Bins; b++) { binN[b] = 0; binLo[b] = inf; binHi[b] = -inf; }
                        for (int i = first; i < end; i++)
                        {
                            int t = order[i];
                            int b = Mathf.Min(Bins - 1, (int)((cen[t][ax] - c0) * k));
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
                        int split = -1; float best = float.MaxValue;
                        for (int b = 0; b < Bins - 1; b++)
                        {
                            sl = Vector3.Min(sl, binLo[b]); sh = Vector3.Max(sh, binHi[b]); sn += binN[b];
                            if (sn == 0 || rightCost[b + 1] == float.MaxValue) continue;
                            float cost = sn * HalfArea(sl, sh) + rightCost[b + 1];
                            if (cost < best) { best = cost; split = b + 1; }
                        }
                        if (split > 0)
                        {
                            int i = first, j = end - 1;
                            while (i <= j)
                            {
                                int t = order[i];
                                if (Mathf.Min(Bins - 1, (int)((cen[t][ax] - c0) * k)) < split) i++;
                                else { order[i] = order[j]; order[j] = t; j--; }
                            }
                            if (i > first && i < end) mid = i;
                        }
                    }
                    node.leftFirst = nodes.Count; node.count = 0;
                    nodes.Add(new Node()); nodes.Add(new Node());
                    todo.Push(new Job { node = node.leftFirst, first = first, count = mid - first, depth = job.depth + 1 });
                    todo.Push(new Job { node = node.leftFirst + 1, first = mid, count = end - mid, depth = job.depth + 1 });
                }
                nodes[job.node] = node;
            }
        }
    }
}
