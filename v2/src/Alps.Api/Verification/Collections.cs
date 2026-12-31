using System;
using System.Collections;
using System.Collections.Generic;

namespace Alps.Api.Verification
{
    /// <summary>
    /// A set that keeps the order in which its elements were added, like Java's class of this name. The order decides
    /// which finding or example run comes first, so it must not depend on hash codes.
    /// </summary>
    internal sealed class LinkedHashSet<T> : IReadOnlyCollection<T>
    {
        private readonly HashSet<T> known = new HashSet<T>();
        private readonly List<T> order = new List<T>();

        public LinkedHashSet()
        {
        }

        public LinkedHashSet(IEnumerable<T> elements) => AddAll(elements);

        public int Count => order.Count;

        /// <summary>Adds an element at the end; false if the set already has it.</summary>
        public bool Add(T element)
        {
            if (!known.Add(element)) return false;
            order.Add(element);
            return true;
        }

        public void AddAll(IEnumerable<T> elements)
        {
            foreach (var e in elements) Add(e);
        }

        public bool Contains(T element) => known.Contains(element);

        public bool Remove(T element)
        {
            if (!known.Remove(element)) return false;
            order.RemoveAt(order.FindIndex(e => EqualityComparer<T>.Default.Equals(e, element)));
            return true;
        }

        public void RemoveWhere(Predicate<T> unwanted)
        {
            known.RemoveWhere(unwanted);
            order.RemoveAll(e => !known.Contains(e));
        }

        public IEnumerator<T> GetEnumerator() => order.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>A map that keeps the order in which its keys were added, like Java's class of this name.</summary>
    internal sealed class LinkedHashMap<TKey, TValue> : IEnumerable<KeyValuePair<TKey, TValue>> where TKey : notnull
    {
        private readonly Dictionary<TKey, TValue> values = new Dictionary<TKey, TValue>();
        private readonly List<TKey> keys = new List<TKey>();

        public int Count => keys.Count;

        /// <summary>The keys in their order.</summary>
        public IReadOnlyList<TKey> Keys => keys;

        /// <summary>The values in the order of their keys.</summary>
        public IEnumerable<TValue> Values
        {
            get
            {
                foreach (var k in keys) yield return values[k];
            }
        }

        public TValue this[TKey key]
        {
            get => values[key];
            set
            {
                if (!values.ContainsKey(key)) keys.Add(key);
                values[key] = value;
            }
        }

        public bool ContainsKey(TKey key) => values.ContainsKey(key);

        /// <summary>The value of a key, or the default value (null for objects).</summary>
        public TValue? Get(TKey key) => values.TryGetValue(key, out var value) ? value : default;

        public TValue GetOr(TKey key, TValue otherwise) => values.TryGetValue(key, out var value) ? value : otherwise;

        public TValue ComputeIfAbsent(TKey key, Func<TValue> create)
        {
            if (!values.TryGetValue(key, out var value)) this[key] = value = create();
            return value;
        }

        public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator()
        {
            foreach (var k in keys) yield return new KeyValuePair<TKey, TValue>(k, values[k]);
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal static class DictionaryExtensions
    {
        /// <summary>The value of a key, or another one if the key is not there.</summary>
        public static TValue GetOr<TKey, TValue>(this Dictionary<TKey, TValue> map, TKey key, TValue otherwise) where TKey : notnull =>
            map.TryGetValue(key, out var value) ? value : otherwise;

        public static TValue ComputeIfAbsent<TKey, TValue>(this Dictionary<TKey, TValue> map, TKey key, Func<TValue> create) where TKey : notnull
        {
            if (!map.TryGetValue(key, out var value)) map[key] = value = create();
            return value;
        }
    }
}
