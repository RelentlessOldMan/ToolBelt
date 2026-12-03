// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Globalization;

namespace ToolBelt.Graphs
{
    /// <summary>
    /// A directed or undirected edge with a weight (default 1 for unweighted use). Two edges are equal if their endpoints
    /// are (by the default comparer) and their weights are (-0.0 equals 0.0, and NaN equals NaN).
    /// </summary>
    public readonly struct Edge<T> : IEquatable<Edge<T>>
    {
        public T From { get; }
        public T To { get; }
        public double Weight { get; }

        public Edge(T from, T to, double weight)
        {
            From = from;
            To = to;
            Weight = weight;
        }

        /// <summary>"From -> To (weight)", in the invariant culture (the current one printed 1.5 as "1,5").</summary>
        public override string ToString() => string.Format(CultureInfo.InvariantCulture, "{0} -> {1} ({2})", From, To, Weight);

        // Field by field, on every framework: .NET Framework compared an Edge<int>'s bits, so a weight of -0.0 did not
        // equal 0.0 there (nor hash alike), though it did for an Edge<string> and on .NET.
        public bool Equals(Edge<T> other) => EqualityComparer<T>.Default.Equals(From, other.From)
            && EqualityComparer<T>.Default.Equals(To, other.To) && Weight.Equals(other.Weight);

        public override bool Equals(object? obj) => obj is Edge<T> other && Equals(other);

        public override int GetHashCode()
        {
            // Equal weights hash alike: .NET Framework hashed the bits of -0.0 and of each NaN.
            double w = Weight == 0 || double.IsNaN(Weight) ? 0.0 : Weight;
            unchecked
            {
                return ((EqualityComparer<T>.Default.GetHashCode(From!) * 31) + EqualityComparer<T>.Default.GetHashCode(To!)) * 31 + w.GetHashCode();
            }
        }
    }

    /// <summary>
    /// A light adjacency-list graph, directed or undirected and optionally weighted. Vertices are values
    /// of <typeparamref name="T"/> compared with the supplied (or default) equality comparer; adding an
    /// edge implicitly adds its endpoints. The graph algorithms in this namespace operate on this type;
    /// several also offer delegate-based overloads for callers with their own structure. Not thread-safe.
    /// </summary>
    public sealed class Graph<T> where T : notnull
    {
        private readonly Dictionary<T, List<(T To, double Weight)>> _adjacency;
        private readonly List<Edge<T>> _edges = new List<Edge<T>>();
        private readonly System.Collections.ObjectModel.ReadOnlyCollection<Edge<T>> _edgesView;

        public Graph(bool directed = true, IEqualityComparer<T>? comparer = null)
        {
            IsDirected = directed;
            Comparer = comparer ?? EqualityComparer<T>.Default;
            _adjacency = new Dictionary<T, List<(T, double)>>(Comparer);
            _edgesView = _edges.AsReadOnly();
        }

        public bool IsDirected { get; }
        public IEqualityComparer<T> Comparer { get; }

        public int VertexCount => _adjacency.Count;
        public int EdgeCount => _edges.Count;
        public IEnumerable<T> Vertices => _adjacency.Keys;
        // Read-only views: the lists themselves could be cast back and changed, putting Edges, EdgeCount and the
        // adjacency lists out of step.
        public IReadOnlyList<Edge<T>> Edges => _edgesView;

        /// <summary>Adds an isolated vertex. Returns false if it was already present.</summary>
        public bool AddVertex(T vertex)
        {
            if (vertex is null) throw new ArgumentNullException(nameof(vertex));
            if (_adjacency.ContainsKey(vertex)) return false;
            _adjacency[vertex] = new List<(T, double)>();
            return true;
        }

        /// <summary>
        /// Adds an edge (creating endpoints as needed). For undirected graphs both directions are traversable. A NaN
        /// weight is rejected: it would make every shortest-path and spanning-tree comparison meaningless.
        /// </summary>
        public void AddEdge(T from, T to, double weight = 1.0)
        {
            // Checked before anything is added: a null `to` left `from` added, and was reported as "vertex".
            if (from is null) throw new ArgumentNullException(nameof(from));
            if (to is null) throw new ArgumentNullException(nameof(to));
            if (double.IsNaN(weight)) throw new ArgumentException("Edge weight must not be NaN.", nameof(weight));
            // A comparer that throws (hashing `to`, or comparing the endpoints) left `from` added, or half the edge listed;
            // the vertices added here are removed again.
            bool addedFrom = AddVertex(from), addedTo = false;
            List<(T, double)> fromList, toList;
            bool selfLoop;
            try
            {
                addedTo = AddVertex(to);
                fromList = _adjacency[from];
                toList = _adjacency[to];
                selfLoop = Comparer.Equals(from, to);
            }
            catch
            {
                if (addedTo) _adjacency.Remove(to);
                if (addedFrom) _adjacency.Remove(from);
                throw;
            }
            fromList.Add((to, weight));
            if (!IsDirected && !selfLoop) // avoid double-listing a self loop
                toList.Add((from, weight));
            _edges.Add(new Edge<T>(from, to, weight));
        }

        public bool ContainsVertex(T vertex) => !(vertex is null) && _adjacency.ContainsKey(vertex);

        /// <summary>The outgoing neighbors of <paramref name="vertex"/> (both directions for undirected graphs).</summary>
        public IEnumerable<(T To, double Weight)> Neighbors(T vertex)
        {
            if (vertex is null) throw new ArgumentNullException(nameof(vertex));
            if (!_adjacency.TryGetValue(vertex, out var list))
                throw new KeyNotFoundException($"Vertex '{vertex}' is not in the graph.");
            return list.AsReadOnly();
        }

        public int OutDegree(T vertex)
        {
            if (vertex is null) throw new ArgumentNullException(nameof(vertex));
            if (!_adjacency.TryGetValue(vertex, out var list))
                throw new KeyNotFoundException($"Vertex '{vertex}' is not in the graph.");
            return list.Count;
        }

        /// <summary>Breadth-first vertex order from <paramref name="start"/> (start included).</summary>
        public IEnumerable<T> BreadthFirst(T start)
        {
            if (start is null) throw new ArgumentNullException(nameof(start));
            if (!_adjacency.ContainsKey(start))
                throw new KeyNotFoundException($"Vertex '{start}' is not in the graph.");
            return BreadthFirstIterator(start);
        }

        private IEnumerable<T> BreadthFirstIterator(T start)
        {
            var seen = new HashSet<T>(Comparer) { start };
            var queue = new Queue<T>();
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                T v = queue.Dequeue();
                yield return v;
                foreach (var (to, _) in _adjacency[v])
                    if (seen.Add(to))
                        queue.Enqueue(to);
            }
        }

        /// <summary>Depth-first vertex order from <paramref name="start"/> (start included, pre-order).</summary>
        public IEnumerable<T> DepthFirst(T start)
        {
            if (start is null) throw new ArgumentNullException(nameof(start));
            if (!_adjacency.ContainsKey(start))
                throw new KeyNotFoundException($"Vertex '{start}' is not in the graph.");
            return DepthFirstIterator(start);
        }

        private IEnumerable<T> DepthFirstIterator(T start)
        {
            var seen = new HashSet<T>(Comparer);
            var stack = new Stack<T>();
            stack.Push(start);
            while (stack.Count > 0)
            {
                T v = stack.Pop();
                if (!seen.Add(v)) continue;
                yield return v;
                // Push neighbors in reverse so the first listed neighbor is visited first.
                var list = _adjacency[v];
                for (int i = list.Count - 1; i >= 0; i--)
                    if (!seen.Contains(list[i].To))
                        stack.Push(list[i].To);
            }
        }
    }
}
