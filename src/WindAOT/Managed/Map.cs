namespace WindAOT.Managed;

// These types are compiled like application IL by WindAOT. Keep the implementation
// within the supported subset. The target never loads this assembly.
internal readonly struct Pair<TKey, TValue>(TKey key, TValue value)
{
    public TKey Key { get; } = key;
    public TValue Value { get; } = value;
    public void Deconstruct(out TKey key, out TValue value) { key = Key; value = Value; }
}

internal sealed class Map<TKey, TValue> where TKey : notnull
{
    private struct Entry
    {
        internal TKey Key;
        internal TValue Value;
        internal uint Hash;
        internal int Next;
        internal bool Used;
    }

    private int[] buckets;
    private Entry[] entries;
    private int slots;
    private int free = -1;
    private int version;
    public int Count { get; private set; }

    public Map() : this(0) { }

    public Map(int capacity)
    {
        if (capacity < 0) throw new ArgumentOutOfRangeException();
        int length = 4;
        while (length < capacity) length = checked(length * 2);
        buckets = new int[length];
        entries = new Entry[length];
    }

    // The compiler specializes these two operations for each supported key type.
    private static uint KeyHash(TKey key) => (uint)key.GetHashCode();
    private static bool SameKey(TKey x, TKey y) => EqualityComparer<TKey>.Default.Equals(x, y);

    private int Bucket(uint hash) => (int)(hash & (uint)(buckets.Length - 1));
    private void Grow()
    {
        var next = new Entry[checked(slots * 2)];
        var indices = new int[next.Length];
        for (int i = 0; i < slots; ++i)
        {
            next[i] = entries[i];
            int bucket = (int)(entries[i].Hash & (uint)(indices.Length - 1));
            next[i].Next = indices[bucket] - 1;
            indices[bucket] = i + 1;
        }
        buckets = indices;
        entries = next;
    }

    private int Find(TKey key, uint hash)
    {
        for (int i = buckets[Bucket(hash)] - 1; i >= 0; i = entries[i].Next)
        {
            ref var entry = ref entries[i];
            if (entry.Hash == hash && SameKey(entry.Key, key)) return i;
        }
        return -1;
    }

    private bool Put(TKey key, TValue value, bool replace)
    {
        uint hash = KeyHash(key);
        int i = Find(key, hash);
        if (i >= 0)
        {
            if (replace) entries[i].Value = value;
            return false;
        }
        if (free >= 0)
        {
            i = free;
            free = entries[i].Next;
        }
        else
        {
            if (slots == entries.Length) Grow();
            i = slots++;
        }
        int bucket = Bucket(hash);
        ref var e = ref entries[i];
        e.Key = key;
        e.Value = value;
        e.Hash = hash;
        e.Used = true;
        e.Next = buckets[bucket] - 1;
        buckets[bucket] = i + 1;
        ++Count;
        ++version;
        return true;
    }

    public void Add(TKey key, TValue value)
    {
        if (!Put(key, value, false)) throw new ArgumentException();
    }

    public bool TryAdd(TKey key, TValue value) => Put(key, value, false);
    public bool ContainsKey(TKey key) => Find(key, KeyHash(key)) >= 0;

    public bool TryGetValue(TKey key, out TValue value)
    {
        int i = Find(key, KeyHash(key));
        value = i >= 0 ? entries[i].Value : default!;
        return i >= 0;
    }

    public TValue this[TKey key]
    {
        get
        {
            if (TryGetValue(key, out var value)) return value;
            throw new KeyNotFoundException();
        }
        set => Put(key, value, true);
    }

    public bool Remove(TKey key) => Remove(key, out _);

    public bool Remove(TKey key, out TValue value)
    {
        uint hash = KeyHash(key);
        int bucket = Bucket(hash);
        int previous = -1;
        for (int i = buckets[bucket] - 1; i >= 0; i = entries[i].Next)
        {
            ref var entry = ref entries[i];
            if (entry.Hash == hash && SameKey(entry.Key, key))
            {
                if (previous == -1) buckets[bucket] = entry.Next + 1;
                else entries[previous].Next = entry.Next;
                value = entry.Value;
                entry = default;
                entry.Next = free;
                free = i;
                --Count;
                return true;
            }
            previous = i;
        }
        value = default!;
        return false;
    }

    public void Clear()
    {
        for (int i = 0; i < slots; ++i) entries[i] = default;
        for (int i = 0; i < buckets.Length; ++i) buckets[i] = 0;
        free = -1;
        slots = Count = 0;
    }

    public Enumerator GetEnumerator() => new(this);

    public struct Enumerator
    {
        private readonly Map<TKey, TValue> owner;
        private readonly int version;
        private int index;
        public Pair<TKey, TValue> Current { get; private set; }

        public Enumerator(Map<TKey, TValue> owner)
        {
            this.owner = owner;
            version = owner.version;
            index = 0;
            Current = default;
        }

        public bool MoveNext()
        {
            if (version != owner.version) throw new InvalidOperationException();
            while (index < owner.slots)
            {
                ref var e = ref owner.entries[index++];
                if (!e.Used) continue;
                Current = new Pair<TKey, TValue>(e.Key, e.Value);
                return true;
            }
            Current = default;
            return false;
        }

        public void Dispose() { }
    }
}
