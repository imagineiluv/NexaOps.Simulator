using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace NexaTestBench
{
    /// <summary>넣은 순서를 지키는 사전. .NET Framework 4.8에는 형식을 정해 쓰는 것이 없다.</summary>
    public sealed class OrderedDictionary<TKey, TValue> : IReadOnlyDictionary<TKey, TValue>
        where TKey : notnull
    {
        private readonly Dictionary<TKey, int> _places = new();
        private readonly List<KeyValuePair<TKey, TValue>> _items = new();
        private bool _frozen;
        internal void Freeze()=>_frozen=true;
        private void EnsureWritable(){if(_frozen)throw new InvalidOperationException("Native MAP derived dictionary is immutable.");}

        public int Count => _items.Count;
        public IEnumerable<TKey> Keys => _items.Select(item => item.Key);
        public IEnumerable<TValue> Values => _items.Select(item => item.Value);

        /// <summary>없는 이름에 넣으면 끝에 더하고, 있는 이름이면 자리를 지킨 채 값만 바꾼다.</summary>
        public TValue this[TKey key]
        {
            get => _places.TryGetValue(key, out int place) ? _items[place].Value : throw new KeyNotFoundException($"사전에 없는 이름입니다({key}).");
            set
            {
                EnsureWritable();
                if (_places.TryGetValue(key, out int place)) _items[place] = new KeyValuePair<TKey, TValue>(_items[place].Key, value);
                else Add(key, value);
            }
        }

        public void Add(TKey key, TValue value)
        {
            EnsureWritable();
            _places.Add(key, _items.Count);
            _items.Add(new KeyValuePair<TKey, TValue>(key, value));
        }

        public bool TryAdd(TKey key, TValue value)
        {
            if (_places.ContainsKey(key)) return false;
            Add(key, value);
            return true;
        }

        public bool ContainsKey(TKey key) => _places.ContainsKey(key);

        public bool TryGetValue(TKey key, out TValue value)
        {
            bool found = _places.TryGetValue(key, out int place);
            value = found ? _items[place].Value : default!;
            return found;
        }

        public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() => _items.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
