using System.Collections.Concurrent;

namespace Ghcp.Platform.Windows;

internal sealed class BrokerAccountCache(Action<nint>? retain, Action<nint> release) : IDisposable
{
    private readonly ConcurrentDictionary<string, AccountEntry> entries = new(StringComparer.Ordinal);

    internal AccountEntry? Find(string key) => entries.GetValueOrDefault(key);

    internal void Remember(string key, nint handle)
    {
        // Without a retain operation the caller transfers ownership to the cache.
        retain?.Invoke(handle);
        var entry = new AccountEntry(handle, retain, release);
        while (true)
        {
            if (entries.TryAdd(key, entry))
            {
                return;
            }

            if (Find(key) is { } existing)
            {
                if (!existing.Evicted)
                {
                    entry.Drop();
                    return;
                }

                if (entries.TryUpdate(key, entry, existing))
                {
                    return;
                }
            }
        }
    }

    internal Borrow? TryBorrow(string key) => Find(key)?.TryBorrow();

    internal void Evict(string key, AccountEntry entry, Action? afterMark = null)
    {
        if (entry.MarkEvicted())
        {
            afterMark?.Invoke();
            entries.TryRemove(new KeyValuePair<string, AccountEntry>(key, entry));
            entry.Drop();
        }
    }

    internal void RetainOnly(IReadOnlySet<string> keys)
    {
        foreach ((string key, AccountEntry entry) in entries)
        {
            if (!keys.Contains(key))
            {
                Evict(key, entry);
            }
        }
    }

    public void Dispose()
    {
        foreach ((string key, AccountEntry entry) in entries)
        {
            Evict(key, entry);
        }
    }

    internal sealed class AccountEntry(nint handle, Action<nint>? retain, Action<nint> release)
    {
        private int count = 1;
        private int evicted;
        internal bool Evicted => Volatile.Read(ref evicted) != 0;

        internal Borrow? TryBorrow(Action? afterIncrement = null)
        {
            int existing = Volatile.Read(ref count);
            while (existing > 0)
            {
                int observed = Interlocked.CompareExchange(ref count, existing + 1, existing);
                if (observed == existing)
                {
                    afterIncrement?.Invoke();
                    retain?.Invoke(handle);
                    var borrow = new Borrow(this, handle, retain is null ? null : release);
                    if (!Evicted)
                    {
                        return borrow;
                    }

                    borrow.Dispose();
                    return null;
                }

                existing = observed;
            }

            return null;
        }

        internal bool MarkEvicted() => Interlocked.CompareExchange(ref evicted, 1, 0) == 0;

        internal void Drop()
        {
            if (Interlocked.Decrement(ref count) == 0)
            {
                release(handle);
            }
        }
    }

    internal sealed class Borrow(AccountEntry entry, nint handle, Action<nint>? release) : IDisposable
    {
        private AccountEntry? owner = entry;
        internal nint Handle { get; } = handle;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref owner, null) is { } current)
            {
                release?.Invoke(Handle);
                current.Drop();
            }
        }
    }
}
