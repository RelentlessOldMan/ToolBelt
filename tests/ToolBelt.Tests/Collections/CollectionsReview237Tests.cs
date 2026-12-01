using System;
using System.Collections.Generic;
using ToolBelt.Collections;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Collections
{
    // Round 237 (collections, seventeenth pass): each regression failed on the code before its fix.
    public sealed class CollectionsReview237Tests
    {
        // A value type whose hash runs a hook: a value type is hashed on every call, so it runs user code mid-change.
        private struct Hooked : IEquatable<Hooked>
        {
            public static Action? Hook;
            public readonly int Id;
            public Hooked(int id) => Id = id;
            public bool Equals(Hooked other) => other.Id == Id;
            public override bool Equals(object? obj) => obj is Hooked other && Equals(other);
            public override int GetHashCode() { Hook?.Invoke(); return Id; }
        }

        private static string Copy(string s) => new string(s.ToCharArray());

        // Round 235's seal compared the pinned key by reference for every lookup, a read from inside the change too: an
        // equal copy of a stored key was missed while the same instance was found. (Only a stored, sealed key can show it:
        // the value side is removed first and inserted last, so it is never stored and sealed while user code runs.)
        public void BiMap_ReadFromInsideAChange_FindsAnEqualCopy()
        {
            var seen = new List<string>();
            foreach (string op in new[] { "add", "removeByKey", "removeByValue" })
            {
                var map = new BiMap<string, Hooked>();
                map.Add("other", new Hooked(99));   // an empty map hashes nothing in its lookups, so nothing is sealed
                string key = Copy("abc");
                if (op != "add") map.Add(key, new Hooked(1));
                Hooked.Hook = () =>
                {
                    // The copy first: a read must not depend on an earlier one having lifted the seal.
                    bool copy = map.ContainsKey(Copy("abc"));
                    if (map.ContainsKey(key) && !copy) seen.Add(op + ": ContainsKey");
                    copy = map.TryGetByKey(Copy("abc"), out _);
                    if (map.TryGetByKey(key, out _) && !copy) seen.Add(op + ": TryGetByKey");
                };
                try
                {
                    if (op == "add") map.Add(key, new Hooked(1));
                    else if (op == "removeByKey") map.RemoveByKey(Copy("abc"));
                    else map.RemoveByValue(new Hooked(1));
                }
                finally { Hooked.Hook = null; }
                Check.Equal(op == "add" ? 2 : 1, map.Count);
            }
            Check.True(seen.Count == 0, string.Join(", ", seen));   // was add, removeByKey and removeByValue
        }
    }
}
