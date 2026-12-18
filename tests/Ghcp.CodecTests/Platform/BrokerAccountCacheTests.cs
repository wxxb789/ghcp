using Ghcp.Platform.Windows;

namespace Ghcp.CodecTests.Platform;

public sealed class BrokerAccountCacheTests
{
    [Test, Timeout(10_000)]
    public async Task CountOnlyBorrowReleasesTransferredHandleOnce(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int releases = 0;
        using var cache = new BrokerAccountCache(null, _ => releases++);
        cache.Remember("id", 1);
        BrokerAccountCache.AccountEntry entry = cache.Find("id")!;
        using BrokerAccountCache.Borrow borrowed = entry.TryBorrow()!;
        cache.Evict("id", entry);
        await Assert.That(releases).IsEqualTo(0);
        borrowed.Dispose();
        await Assert.That(releases).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task EvictionWhileBorrowIsBetweenLookupAndCasOrAfterCasReturnsAMiss(bool afterCas, CancellationToken ct)
    {
        int references = 0;
        int finalReleases = 0;
        using var cache = new BrokerAccountCache(_ => Interlocked.Increment(ref references), _ =>
        {
            if (Interlocked.Decrement(ref references) == 0)
            {
                Interlocked.Increment(ref finalReleases);
            }
        });
        using var arrived = new ManualResetEventSlim();
        using var proceed = new ManualResetEventSlim();
        cache.Remember("id", 1);
        BrokerAccountCache.AccountEntry entry = cache.Find("id")!;
        Task<BrokerAccountCache.Borrow?> attempt = Task.Run(() =>
        {
            if (!afterCas)
            {
                Hold();
            }

            return entry.TryBorrow(afterCas ? Hold : null);
        }, ct);
        try
        {
            arrived.Wait(ct);
            cache.Evict("id", entry);
            await Assert.That(finalReleases).IsEqualTo(afterCas ? 0 : 1);
        }
        finally
        {
            proceed.Set();
        }

        using BrokerAccountCache.Borrow? result = await attempt.WaitAsync(ct);
        await Assert.That(result).IsNull();
        await Assert.That(finalReleases).IsEqualTo(1);
        await Assert.That(references).IsEqualTo(0);
        await Assert.That(cache.Find("id")).IsNull();
        cache.Remember("id", 2);
        using BrokerAccountCache.Borrow? resolved = cache.TryBorrow("id");
        await Assert.That(resolved?.Handle).IsEqualTo((nint)2);

        void Hold()
        {
            arrived.Set();
            proceed.Wait(ct);
        }
    }

    [Test, Timeout(10_000)]
    public async Task ConcurrentEvictorsDropCacheReferenceExactlyOnce(CancellationToken ct)
    {
        int releases = 0;
        using var cache = new BrokerAccountCache(_ => { }, _ => Interlocked.Increment(ref releases));
        cache.Remember("id", 1);
        BrokerAccountCache.AccountEntry old = cache.Find("id")!;
        using BrokerAccountCache.Borrow? borrowed = old.TryBorrow();
        using var toEvict = new Barrier(3);
        Task first = Task.Run(Evict, ct);
        Task second = Task.Run(Evict, ct);
        toEvict.SignalAndWait(ct);
        await Task.WhenAll(first, second).WaitAsync(ct);
        await Assert.That(releases).IsEqualTo(0);
        borrowed!.Dispose();
        await Assert.That(releases).IsEqualTo(2);

        void Evict()
        {
            toEvict.SignalAndWait(ct);
            cache.Evict("id", old);
        }
    }

    [Test, Timeout(10_000)]
    public async Task MarkedEvictionDoesNotRemoveNewEntryInsertedUnderSameKey(CancellationToken ct)
    {
        int oldReleases = 0;
        int newReleases = 0;
        using var cache = new BrokerAccountCache(_ => { }, handle =>
        {
            if (handle == 1)
            {
                Interlocked.Increment(ref oldReleases);
            }
            else
            {
                Interlocked.Increment(ref newReleases);
            }
        });
        using var marked = new ManualResetEventSlim();
        using var proceed = new ManualResetEventSlim();
        cache.Remember("id", 1);
        BrokerAccountCache.AccountEntry old = cache.Find("id")!;
        Task evict = Task.Run(() => cache.Evict("id", old, () =>
        {
            marked.Set();
            proceed.Wait(ct);
        }), ct);

        try
        {
            marked.Wait(ct);
            cache.Remember("id", 2);
        }
        finally
        {
            proceed.Set();
        }

        await evict.WaitAsync(ct);
        using BrokerAccountCache.Borrow? updated = cache.TryBorrow("id");
        await Assert.That(updated?.Handle).IsEqualTo((nint)2);
        await Assert.That(oldReleases).IsEqualTo(1);
        await Assert.That(newReleases).IsEqualTo(0);
    }
}
