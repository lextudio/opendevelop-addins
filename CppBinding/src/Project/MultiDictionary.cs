// Replacement for the NRefactory MultiDictionary used by the legacy C++ project model: a dictionary that maps one key
// to a set of values and enumerates as key groups.
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace ICSharpCode.CppBinding.Project
{
	public sealed class MultiDictionary<TKey, TValue> : IEnumerable<IGrouping<TKey, TValue>> where TKey : notnull
	{
		readonly Dictionary<TKey, HashSet<TValue>> map = new();

		public void Add(TKey key, TValue value)
		{
			if (!map.TryGetValue(key, out var set))
				map[key] = set = new HashSet<TValue>();
			set.Add(value);
		}

		public bool Remove(TKey key, TValue value)
		{
			if (!map.TryGetValue(key, out var set) || !set.Remove(value))
				return false;
			if (set.Count == 0)
				map.Remove(key);
			return true;
		}

		public IReadOnlyList<TValue> this[TKey key]
			=> map.TryGetValue(key, out var set) ? set.ToArray() : System.Array.Empty<TValue>();

		public IEnumerator<IGrouping<TKey, TValue>> GetEnumerator()
			=> map.Select(kv => (IGrouping<TKey, TValue>)new Group(kv.Key, kv.Value)).GetEnumerator();

		IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

		sealed class Group : IGrouping<TKey, TValue>
		{
			readonly IEnumerable<TValue> values;
			public Group(TKey key, IEnumerable<TValue> values) { Key = key; this.values = values; }
			public TKey Key { get; }
			public IEnumerator<TValue> GetEnumerator() => values.GetEnumerator();
			IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
		}
	}
}
