namespace EFMapper.Execution;

// A process-wide number for each requested type pair: the index into every PlanCache. The counter is in this
// non-generic class; a field of PairId<,> would exist once for each closed type.
internal static class PairId
{
    private static int Last = -1;

    public static int Next() => Interlocked.Increment(ref Last);
}

internal static class PairId<TSource, TDestination>
{
    public static readonly int Value = PairId.Next();
}

// The compiled plans of one configuration, found by (requested pair, runtime types) without hashing a MapRequest.
// It never creates a plan: it only holds delegates that the plan dictionary has returned.
internal sealed class PlanCache
{
    // Ids are process-wide, so without a limit one late id would size the table. Higher ids use the dictionary.
    private const int MaxPairs = 8192;
    // Input data chooses runtime types, mainly for (object, object). A full pair uses the dictionary.
    private const int MaxEntries = 4;

    private readonly record struct Entry(Type Source, Type Destination, Delegate Plan);

    private readonly object _lock = new();
    // Readers take no lock. Writers hold _lock, and an array of entries is never changed after it is published.
    private Entry[][] _table = [];

    public Delegate Find(int pairId, Type sourceType, Type destinationType)
    {
        var entries = Published(pairId);
        if (entries != null)
        {
            foreach (var entry in entries)
            {
                // by reference: no user code of a Type subclass runs here or under the lock
                if (ReferenceEquals(entry.Source, sourceType) && ReferenceEquals(entry.Destination, destinationType))
                {
                    return entry.Plan;
                }
            }
        }
        return null;
    }

    public void Add(int pairId, Type sourceType, Type destinationType, Delegate plan)
    {
        // Before the lock and without an allocation: a call for a full or uncached pair must never wait here.
        if (pairId >= MaxPairs || Published(pairId)?.Length >= MaxEntries)
        {
            return;
        }
        // A leaf lock: nothing called while it is held compiles a plan or takes another lock.
        lock (_lock)
        {
            var table = _table;
            if (pairId >= table.Length)
            {
                var larger = new Entry[Math.Min(Math.Max(pairId + 1, 2 * table.Length), MaxPairs)][];
                table.CopyTo(larger, 0);
                Volatile.Write(ref _table, table = larger);
            }
            var entries = table[pairId] ?? [];
            // another thread may have added this key or filled the pair since the checks above
            if (entries.Length >= MaxEntries || Find(pairId, sourceType, destinationType) != null)
            {
                return;
            }
            // the new array is complete before a reader can see it
            Volatile.Write(ref table[pairId], [.. entries, new Entry(sourceType, destinationType, plan)]);
        }
    }

    // The one read of a pair: the table once, then its element once.
    private Entry[] Published(int pairId)
    {
        var table = Volatile.Read(ref _table);
        return (uint)pairId < (uint)table.Length ? Volatile.Read(ref table[pairId]) : null;
    }
}
