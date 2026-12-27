using Ghcp.Features.RequestCorrelation;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class RequestCorrelationTests
{
    [Test]
    public async Task GeneratedRequestIdIsResponseIdWhenHeaderAbsent(CancellationToken ct)
    {
        RequestCorrelation correlation = RequestCorrelation.Create(null);
        await Assert.That(Guid.TryParse(correlation.RequestId, out _)).IsTrue();
        await Assert.That(correlation.ResponseRequestId).IsEqualTo(correlation.RequestId);
        await Assert.That(correlation.CallerRequestId).IsNull();
    }

    [Test]
    public async Task CallerRequestIdPreservedAndInternalDistinct(CancellationToken ct)
    {
        RequestCorrelation correlation = RequestCorrelation.Create("caller-123");
        await Assert.That(correlation.CallerRequestId).IsEqualTo("caller-123");
        await Assert.That(correlation.ResponseRequestId).IsEqualTo("caller-123");
        await Assert.That(correlation.RequestId).IsNotEqualTo("caller-123");
        await Assert.That(Guid.TryParse(correlation.RequestId, out _)).IsTrue();
    }

    [Test]
    public async Task SameCallerIdTwoRequestsHaveDistinctInternalIds(CancellationToken ct)
    {
        RequestCorrelation first = RequestCorrelation.Create("same-caller");
        RequestCorrelation second = RequestCorrelation.Create("same-caller");
        await Assert.That(first.RequestId).IsNotEqualTo(second.RequestId);
        await Assert.That(first.CallerRequestId).IsEqualTo(second.CallerRequestId);
        await Assert.That(first.ResponseRequestId).IsEqualTo(second.ResponseRequestId);
    }

    [Test]
    public async Task PresentEmptyHeaderYieldsEmptyResponseIdAndNullCaller(CancellationToken ct)
    {
        RequestCorrelation correlation = RequestCorrelation.Create(string.Empty);
        await Assert.That(correlation.CallerRequestId).IsNull();
        await Assert.That(correlation.ResponseRequestId).IsEqualTo(string.Empty);
        await Assert.That(Guid.TryParse(correlation.RequestId, out _)).IsTrue();
    }

    [Test]
    public async Task CallerSanitizerReplacesUnsafeCharactersAndCapsLength(CancellationToken ct)
    {
        await Assert.That(RequestCorrelation.SanitizeCallerRequestId("abc def\tghi")).IsEqualTo("abc_def_ghi");
        await Assert.That(RequestCorrelation.SanitizeCallerRequestId("safe.:@/-_AZ09")).IsEqualTo("safe.:@/-_AZ09");
        await Assert.That(RequestCorrelation.SanitizeCallerRequestId(new string('a', 140))).IsEqualTo(new string('a', 128));
        await Assert.That(RequestCorrelation.SanitizeCallerRequestId(null)).IsNull();
        await Assert.That(RequestCorrelation.SanitizeCallerRequestId(string.Empty)).IsNull();
    }

    [Test]
    public async Task AccountSanitizerReplacesUnsafeCharactersAndCapsLength(CancellationToken ct)
    {
        await Assert.That(RequestCorrelation.SanitizeAccountName("team one/acct@home")).IsEqualTo("team_one_acct_home");
        await Assert.That(RequestCorrelation.SanitizeAccountName("safe_name-1")).IsEqualTo("safe_name-1");
        await Assert.That(RequestCorrelation.SanitizeAccountName(new string('a', 80))).IsEqualTo(new string('a', 64));
        await Assert.That(RequestCorrelation.SanitizeAccountName(null)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task GeneratedIdIsUuidVersion4(CancellationToken ct)
    {
        string id = RequestCorrelation.Create(null).RequestId;
        await Assert.That(id.Length).IsEqualTo(36);
        await Assert.That(id[14]).IsEqualTo('4');
        await Assert.That("89ab".Contains(id[19], StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task AccessorRecordsAreIndependentPerAsyncContext(CancellationToken ct)
    {
        var accessor = new RequestCorrelationAccessor();
        RequestCorrelation first = RequestCorrelation.Create("first");
        RequestCorrelation second = RequestCorrelation.Create("second");
        using IDisposable outer = accessor.Bind(first);
        await Assert.That(accessor.Current).IsEqualTo(first);
        string? seenInTask = null;
        await Task.Run(async () =>
        {
            using IDisposable inner = accessor.Bind(second);
            await Task.Yield();
            seenInTask = accessor.Current?.CallerRequestId;
        }, ct);
        await Assert.That(seenInTask).IsEqualTo("second");
        await Assert.That(accessor.Current).IsEqualTo(first);
    }
}
