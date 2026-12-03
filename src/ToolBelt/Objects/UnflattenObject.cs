// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace ToolBelt.Objects
{
    /// <summary>
    /// The inverse of <c>FlattenObject.Flatten</c>: rebuilds a nested tree from path keys such as
    /// <c>user.name</c>, <c>user.roles[0]</c>, <c>limits[max]</c>. Objects become <see cref="Dictionary{TKey,TValue}"/>
    /// (string → object?) in first-seen key order; a node whose children are all bracketed indices 0…n−1 becomes a
    /// <see cref="List{T}"/> of object?; any other bracketed key is a dictionary key. The root is always a dictionary, so
    /// a flattened root list (<c>[0]</c>, <c>[1]</c>) comes back as the keys "0", "1". The result is shaped for JSON
    /// serialization or a config binder. Conflicting paths (<c>a = 1</c> and <c>a.b = 2</c>) throw, naming both.
    /// Keys containing the separator cannot be represented — the same limit Flatten has; a bracketed key in quotes
    /// (<c>["a]b"]</c>, as Flatten writes a key holding ']', edge white space or a leading quote) runs to its closing quote,
    /// and a doubled quote inside stands for one.
    /// </summary>
    public static class UnflattenObject
    {
        private sealed class Node
        {
            public readonly Dictionary<string, Node> Children = new Dictionary<string, Node>(StringComparer.Ordinal);
            public readonly List<string> Order = new List<string>();
            public readonly List<bool> Indexed = new List<bool>();
            public bool HasValue;
            public object? Value;
            public string? ValuePath;
        }

        public static Dictionary<string, object?> Unflatten(IEnumerable<KeyValuePair<string, object?>> flat, string separator = ".")
        {
            if (flat is null) throw new ArgumentNullException(nameof(flat));
            if (string.IsNullOrEmpty(separator)) throw new ArgumentException("Separator must not be empty.", nameof(separator));
            // A '[' in the separator reads as an index: Unflatten threw FormatException on Flatten's own output.
            if (separator.IndexOf('[') >= 0) throw new ArgumentException("Separator must not contain '['.", nameof(separator));
            var root = new Node();
            foreach (var kv in flat)
            {
                if (kv.Key is null) throw new ArgumentException("A key is null.", nameof(flat));
                if (kv.Key.Length == 0) throw new FormatException("Empty path: a leaf or null root (FlattenObject.Flatten(5) gives the key \"\") has no member to rebuild a tree from.");
                Node node = root;
                foreach (var (segment, indexed) in Parse(kv.Key, separator))
                {
                    if (node.HasValue) throw new InvalidOperationException($"Path '{kv.Key}' conflicts with value at '{node.ValuePath}'.");
                    if (!node.Children.TryGetValue(segment, out Node? child))
                    {
                        child = new Node();
                        node.Children[segment] = child;
                        node.Order.Add(segment);
                        node.Indexed.Add(indexed);
                    }
                    node = child;
                }
                if (node.Children.Count > 0) throw new InvalidOperationException($"Value at '{kv.Key}' conflicts with nested paths under it.");
                if (node.HasValue) throw new InvalidOperationException($"Duplicate path '{kv.Key}'.");
                node.HasValue = true;
                node.Value = kv.Value;
                node.ValuePath = kv.Key;
            }
            var result = new Dictionary<string, object?>(StringComparer.Ordinal);
            // Containers are created top-down and filled from a work stack, so a deep path cannot overflow the call stack.
            var work = new Stack<(Node Node, object Container)>();
            work.Push((root, result));
            while (work.Count > 0)
            {
                var (node, container) = work.Pop();
                foreach (string key in node.Order)
                {
                    Node child = node.Children[key];
                    object? value = child.HasValue ? child.Value : NewContainer(child);
                    if (!child.HasValue) work.Push((child, value!));
                    if (container is List<object?> list) list[int.Parse(key, CultureInfo.InvariantCulture)] = value;
                    else ((Dictionary<string, object?>)container)[key] = value;
                }
            }
            return result;
        }

        // A list when the children are exactly the indices 0…n−1, else a dictionary; filled in later.
        private static object NewContainer(Node node)
        {
            if (node.Order.Count > 0 && node.Indexed.All(i => i) && IsDenseIndexRange(node.Order))
                return new List<object?>(new object?[node.Order.Count]);
            return new Dictionary<string, object?>(StringComparer.Ordinal);
        }

        private static bool IsDenseIndexRange(List<string> keys)
        {
            var seen = new bool[keys.Count];
            foreach (string k in keys)
            {
                if (k.Length == 0 || (k.Length > 1 && k[0] == '0') || !k.All(char.IsDigit)) return false;
                if (!int.TryParse(k, NumberStyles.None, CultureInfo.InvariantCulture, out int i) || i >= keys.Count || seen[i]) return false;
                seen[i] = true;
            }
            return true;
        }

        // The quoted key that starts with the quote at open, as Flatten writes one: it runs to the next quote of the same
        // kind that is not doubled, and a doubled one stands for itself. The index of the closing quote, or -1.
        private static int ReadQuoted(string path, int open, out string key)
        {
            char q = path[open];
            var sb = new System.Text.StringBuilder();
            for (int i = open + 1; i < path.Length; i++)
            {
                if (path[i] != q) { sb.Append(path[i]); continue; }
                if (i + 1 < path.Length && path[i + 1] == q) { sb.Append(q); i++; continue; }
                key = sb.ToString();
                return i;
            }
            key = "";
            return -1;
        }

        // "a.b[0][key].c" → (a,false) (b,false) (0,true) (key,true) (c,false)
        private static IEnumerable<(string Segment, bool Indexed)> Parse(string path, string sep)
        {
            var result = new List<(string, bool)>();
            var sb = new StringBuilder();
            int i = 0;
            bool expectName = true;
            bool afterIndex = false;   // just after "]": only a separator or another "[" may follow
            while (i < path.Length)
            {
                if (path[i] == '[')
                {
                    if (sb.Length > 0) { result.Add((sb.ToString(), false)); sb.Clear(); }
                    else if (expectName && result.Count > 0) throw new FormatException($"Empty segment in '{path}'.");
                    int close;
                    if (i + 1 < path.Length && (path[i + 1] == '"' || path[i + 1] == '\''))
                    {
                        // A quoted key (as Flatten writes one holding ']', edge white space or a leading quote) runs
                        // to its closing quote; a doubled quote inside stands for one.
                        int end = ReadQuoted(path, i + 1, out string key);
                        if (end < 0 || end + 1 >= path.Length || path[end + 1] != ']') throw new FormatException($"Unclosed quote in '{path}'.");
                        result.Add((key, true));
                        close = end + 1;
                    }
                    else
                    {
                        close = path.IndexOf(']', i + 1);
                        if (close < 0) throw new FormatException($"Unclosed '[' in '{path}'.");
                        result.Add((path.Substring(i + 1, close - i - 1), true));
                    }
                    i = close + 1;
                    expectName = false;
                    afterIndex = true;
                    continue;
                }
                if (string.CompareOrdinal(path, i, sep, 0, sep.Length) == 0)
                {
                    if (sb.Length > 0) { result.Add((sb.ToString(), false)); sb.Clear(); }
                    else if (expectName) throw new FormatException($"Empty segment in '{path}'.");
                    i += sep.Length;
                    expectName = true;
                    afterIndex = false;
                    continue;
                }
                if (path[i] == ']') throw new FormatException($"Unexpected ']' in '{path}'.");
                if (afterIndex) throw new FormatException($"Expected a separator or '[' after ']' in '{path}'.");
                sb.Append(path[i++]);
                expectName = false;
            }
            if (sb.Length > 0) result.Add((sb.ToString(), false));
            else if (expectName) throw new FormatException($"Path '{path}' ends with a separator.");
            return result;
        }
    }
}
