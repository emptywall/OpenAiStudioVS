using System;
using System.Collections.Generic;

namespace OpenAiStudioVS.Completion
{
    internal sealed class CompletionCache
    {
        private readonly int _capacity;
        private readonly object _lock = new object();
        private readonly Dictionary<string, LinkedListNode<CacheEntry>> _map;
        private readonly LinkedList<CacheEntry> _lru;

        private sealed class CacheEntry
        {
            public string Key;
            public string Value;
        }

        public CompletionCache(int capacity = 64)
        {
            _capacity = Math.Max(8, capacity);
            _map = new Dictionary<string, LinkedListNode<CacheEntry>>(StringComparer.Ordinal);
            _lru = new LinkedList<CacheEntry>();
        }

        public bool TryGet(string profileId, string model, string prefix, string suffix, out string value)
        {
            string key = BuildKey(profileId, model, prefix, suffix);
            lock (_lock)
            {
                if (_map.TryGetValue(key, out LinkedListNode<CacheEntry> node))
                {
                    _lru.Remove(node);
                    _lru.AddFirst(node);
                    value = node.Value.Value;
                    return true;
                }
            }

            value = null;
            return false;
        }

        public void Store(string profileId, string model, string prefix, string suffix, string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            string key = BuildKey(profileId, model, prefix, suffix);
            lock (_lock)
            {
                if (_map.TryGetValue(key, out LinkedListNode<CacheEntry> existing))
                {
                    existing.Value.Value = value;
                    _lru.Remove(existing);
                    _lru.AddFirst(existing);
                    return;
                }

                var node = new LinkedListNode<CacheEntry>(new CacheEntry { Key = key, Value = value });
                _lru.AddFirst(node);
                _map[key] = node;

                while (_lru.Count > _capacity)
                {
                    LinkedListNode<CacheEntry> tail = _lru.Last;
                    _lru.RemoveLast();
                    _map.Remove(tail.Value.Key);
                }
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                _map.Clear();
                _lru.Clear();
            }
        }

        private static string BuildKey(string profileId, string model, string prefix, string suffix)
        {
            string p = prefix ?? string.Empty;
            string s = suffix ?? string.Empty;
            string pTail = p.Length > 256 ? p.Substring(p.Length - 256) : p;
            string sHead = s.Length > 128 ? s.Substring(0, 128) : s;
            return (profileId ?? string.Empty) + "|" + (model ?? string.Empty) + "|" + pTail + "\u0001" + sHead;
        }
    }
}
