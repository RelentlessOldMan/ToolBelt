// ToolBelt drop-in — also copy Graphs/Graph.cs and Collections/DisjointSet.cs.
using System;
using System.Collections.Generic;
using System.Numerics;
using ToolBelt.Collections;

namespace ToolBelt.Graphs
{
    /// <summary>The result of a minimum-spanning-tree/forest computation.</summary>
    public sealed class MinimumSpanningTreeResult<T>
    {
        internal MinimumSpanningTreeResult(IReadOnlyList<Edge<T>> edges, double totalWeight, int componentCount)
        {
            Edges = edges;
            TotalWeight = totalWeight;
            ComponentCount = componentCount;
        }

        /// <summary>The chosen edges, in ascending weight order.</summary>
        public IReadOnlyList<Edge<T>> Edges { get; }

        /// <summary>Sum of the chosen edge weights, rounded once from the exact sum (a −∞ weight makes it −∞).</summary>
        public double TotalWeight { get; }

        /// <summary>Number of connected components spanned (1 means the result is a single tree).</summary>
        public int ComponentCount { get; }

        /// <summary>True if the graph is connected, so the result spans every vertex as one tree.</summary>
        public bool IsSpanningTree => ComponentCount <= 1;
    }

    /// <summary>
    /// Minimum spanning tree (or forest, if the graph is disconnected) of an undirected graph by Kruskal's
    /// algorithm — a weight sort plus the shared <see cref="DisjointSet"/> union-find. Negative weights are
    /// allowed. An edge of weight +∞ counts as no edge, as it does for <c>ShortestPath</c> (an infinite edge beside a
    /// −∞ one made the total NaN). Directed graphs are rejected.
    /// </summary>
    public static class MinimumSpanningTree
    {
        public static MinimumSpanningTreeResult<T> Kruskal<T>(Graph<T> graph) where T : notnull
        {
            if (graph is null) throw new ArgumentNullException(nameof(graph));
            if (graph.IsDirected)
                throw new ArgumentException("Minimum spanning tree requires an undirected graph.", nameof(graph));

            // Map vertices to dense indices for the union-find.
            var index = new Dictionary<T, int>(graph.Comparer);
            foreach (T v in graph.Vertices)
                index[v] = index.Count;

            var sorted = new List<Edge<T>>(graph.Edges);
            sorted.Sort((a, b) => a.Weight.CompareTo(b.Weight));

            var forest = new DisjointSet(index.Count);
            var chosen = new List<Edge<T>>();
            double total = 0.0;

            foreach (Edge<T> e in sorted)
            {
                if (double.IsPositiveInfinity(e.Weight)) break; // sorted last: no edge
                if (forest.Union(index[e.From], index[e.To]))
                {
                    chosen.Add(e);
                    total += e.Weight;
                }
            }

            // Summed in ascending order, large weights cancelled a representable total: 1e308, -1e308 and 3 gave 0.
            total = ExactTotal(chosen, total);

            // SetCount counts remaining disjoint sets; that is the number of connected components.
            int components = index.Count == 0 ? 0 : forest.SetCount;
            return new MinimumSpanningTreeResult<T>(chosen, total, components);
        }

        // The weights' exact sum rounded once to the nearest double (ties to even). A −∞ weight (+∞ is no edge) leaves the
        // plain sum, −∞.
        private static double ExactTotal<T>(List<Edge<T>> edges, double plain)
        {
            BigInteger sum = BigInteger.Zero;
            // Each weight is m·2^e with e ≥ -1074, so all are integers scaled by 2^-1074.
            foreach (Edge<T> e in edges)
            {
                if (double.IsInfinity(e.Weight)) return plain;
                Split(e.Weight, out long m, out int exp);
                if (m != 0) sum += (BigInteger)m << (exp + 1074);
            }
            return RoundToDouble(sum, -1074);
        }

        // x = mantissa·2^exponent exactly.
        private static void Split(double x, out long mantissa, out int exponent)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int be = (int)((bits >> 52) & 0x7FF);
            long m = bits & 0xFFFFFFFFFFFFFL;
            if (be == 0) be = 1; else m |= 1L << 52;
            exponent = be - 1075;
            mantissa = bits < 0 ? -m : m;
        }

        // m·2^e rounded once to the nearest double (ties to even), subnormals and overflow included.
        private static double RoundToDouble(BigInteger m, long e)
        {
            bool neg = m.Sign < 0;
            if (neg) m = -m;
            long top = BitLength(m) - 1 + e;               // floor(log2 |m·2^e|)
            if (top > 1023) return neg ? double.NegativeInfinity : double.PositiveInfinity;
            long q = Math.Max(top - 52, -1074);            // the result's ulp
            long shift = q - e;
            BigInteger kept;
            if (shift <= 0) kept = m << (int)-shift;
            else
            {
                kept = m >> (int)shift;
                BigInteger rest = m - (kept << (int)shift), half = BigInteger.One << (int)(shift - 1);
                if (rest > half || (rest == half && !kept.IsEven)) kept += 1;
            }
            double r = (long)kept;                         // at most 2^53, so exact; 2^53·2^971 overflows to ∞
            r = q >= -1022 ? r * Pow2((int)q) : r * Pow2(-1022) * Pow2((int)(q + 1022));
            return neg ? -r : r;
        }

        private static long BitLength(BigInteger m)
        {
            byte[] bytes = m.ToByteArray();
            int i = bytes.Length - 1;
            while (i > 0 && bytes[i] == 0) i--;
            long n = 8L * i;
            for (int t = bytes[i]; t != 0; t >>= 1) n++;
            return n;
        }

        private static double Pow2(int k) => BitConverter.Int64BitsToDouble((long)(k + 1023) << 52);
    }
}
