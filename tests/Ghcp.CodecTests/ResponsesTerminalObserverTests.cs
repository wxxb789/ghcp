using System.Text;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Wire;

namespace Ghcp.CodecTests;

public sealed class ResponsesTerminalObserverTests
{
    private static JsonRewriteNode Parse(string json) =>
        JsonRewriteParser.Parse(Encoding.UTF8.GetBytes(json), rejectDuplicateKeys: false).Root!;

    [Test, Timeout(10_000)]
    public async Task CompletedAndIncompleteTerminalEventsReturnNone(CancellationToken ct)
    {
        foreach (string type in new[] { "response.completed", "response.incomplete" })
        {
            var observer = new ResponsesTerminalObserver();
            observer.Observe(Parse("""{"type":""" + "\"" + type + "\",\"response\":{\"id\":\"r\",\"status\":\"completed\"}}"));
            await Assert.That(observer.HasTerminal).IsTrue().Because(type);
            await Assert.That(observer.Failed).IsFalse().Because(type);
            await Assert.That(observer.Complete(clientAborted: false)).IsEqualTo(PatchTerminal.None).Because(type);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FailedStatusOrTruthyErrorReturnsResponseFailed(CancellationToken ct)
    {
        foreach (string body in new[]
        {
            """{"type":"response.failed","response":{"id":"r","status":"failed"}}""",
            """{"type":"response.completed","response":{"id":"r","status":"completed","error":{"message":"boom"}}}""",
            """{"type":"response.incomplete","response":{"id":"r","status":"failed"}}""",
            """{"type":"response.completed","response":{"id":"r","error":[]}}""",
            """{"type":"response.completed","response":{"id":"r","error":1}}""",
        })
        {
            var observer = new ResponsesTerminalObserver();
            observer.Observe(Parse(body));
            await Assert.That(observer.Complete(clientAborted: false)).IsEqualTo(PatchTerminal.ResponseFailed).Because(body);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FailedEventWithoutStatusOrErrorIsNotAFailure(CancellationToken ct)
    {
        var observer = new ResponsesTerminalObserver();
        observer.Observe(Parse("""{"type":"response.failed","response":{"id":"r","status":"in_progress"}}"""));
        await Assert.That(observer.HasTerminal).IsTrue();
        await Assert.That(observer.Failed).IsFalse();
        await Assert.That(observer.Complete(clientAborted: false)).IsEqualTo(PatchTerminal.None);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task TerminalEventWithoutResponseObjectIsIgnored(CancellationToken ct)
    {
        var observer = new ResponsesTerminalObserver();
        foreach (string body in new[]
        {
            """{"type":"response.completed"}""",
            """{"type":"response.completed","response":null}""",
            """{"type":"response.completed","response":[]}""",
            """{"type":"response.created","response":{"id":"r"}}""",
        })
        {
            observer.Observe(Parse(body));
        }

        await Assert.That(observer.HasTerminal).IsFalse();
        await Assert.That(observer.Complete(clientAborted: false)).IsEqualTo(PatchTerminal.ResponseStreamEof);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EofWithoutTerminalReturnsStreamEofUnlessClientAborted(CancellationToken ct)
    {
        var eof = new ResponsesTerminalObserver();
        eof.Observe(Parse("""{"type":"response.created","response":{"id":"r"}}"""));
        await Assert.That(eof.Complete(clientAborted: false)).IsEqualTo(PatchTerminal.ResponseStreamEof);

        var aborted = new ResponsesTerminalObserver();
        aborted.Observe(Parse("""{"type":"response.created","response":{"id":"r"}}"""));
        await Assert.That(aborted.Complete(clientAborted: true)).IsEqualTo(PatchTerminal.None);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FailedTerminalStillWinsWhenClientAbortsLater(CancellationToken ct)
    {
        var observer = new ResponsesTerminalObserver();
        observer.Observe(Parse("""{"type":"response.failed","response":{"status":"failed"}}"""));
        await Assert.That(observer.Complete(clientAborted: true)).IsEqualTo(PatchTerminal.ResponseFailed);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NonStreamObservationDetectsFailedStatusAndTruthyError(CancellationToken ct)
    {
        await Assert.That(ResponsesTerminalObserver.ObserveNonStream(Parse("""{"id":"r","status":"failed"}""")))
            .IsEqualTo(PatchTerminal.ResponseFailed);
        await Assert.That(ResponsesTerminalObserver.ObserveNonStream(Parse("""{"id":"r","error":{"message":"x"}}""")))
            .IsEqualTo(PatchTerminal.ResponseFailed);
        await Assert.That(ResponsesTerminalObserver.ObserveNonStream(Parse("""{"id":"r","error":{}}""")))
            .IsEqualTo(PatchTerminal.ResponseFailed);
        await Assert.That(ResponsesTerminalObserver.ObserveNonStream(Parse("""{"id":"r","status":"completed"}""")))
            .IsEqualTo(PatchTerminal.None);
        await Assert.That(ResponsesTerminalObserver.ObserveNonStream(Parse("""[]""")))
            .IsEqualTo(PatchTerminal.None);
        await Assert.That(ResponsesTerminalObserver.ObserveNonStream(null))
            .IsEqualTo(PatchTerminal.None);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FalsyErrorValuesDoNotFail(CancellationToken ct)
    {
        foreach (string body in new[]
        {
            """{"type":"response.completed","response":{"status":"completed","error":null}}""",
            """{"type":"response.completed","response":{"status":"completed","error":false}}""",
            """{"type":"response.completed","response":{"status":"completed","error":""}}""",
            """{"type":"response.completed","response":{"status":"completed","error":0}}""",
        })
        {
            var observer = new ResponsesTerminalObserver();
            observer.Observe(Parse(body));
            await Assert.That(observer.Failed).IsFalse().Because(body);
            await Assert.That(observer.Complete(clientAborted: false)).IsEqualTo(PatchTerminal.None).Because(body);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DuplicateTerminalFieldsUseLastKey(CancellationToken ct)
    {
        var emerging = new ResponsesTerminalObserver();
        emerging.Observe(Parse("""{"type":"response.created","type":"response.completed","response":{"id":"r"}}"""));
        await Assert.That(emerging.HasTerminal).IsTrue();

        var replacedType = new ResponsesTerminalObserver();
        replacedType.Observe(Parse("""{"type":"response.completed","type":"response.created","response":{"id":"r"}}"""));
        await Assert.That(replacedType.HasTerminal).IsFalse();

        var replacedResponse = new ResponsesTerminalObserver();
        replacedResponse.Observe(Parse("""{"type":"response.completed","response":{"id":"r"},"response":null}"""));
        await Assert.That(replacedResponse.HasTerminal).IsFalse();

        var lastStatus = new ResponsesTerminalObserver();
        lastStatus.Observe(Parse("""{"type":"response.completed","response":{"status":"completed","status":"failed"}}"""));
        await Assert.That(lastStatus.Failed).IsTrue();

        var clearedError = new ResponsesTerminalObserver();
        clearedError.Observe(Parse("""{"type":"response.completed","response":{"error":{"x":1},"error":null}}"""));
        await Assert.That(clearedError.Failed).IsFalse();

        var truthyError = new ResponsesTerminalObserver();
        truthyError.Observe(Parse("""{"type":"response.completed","response":{"error":null,"error":{"x":1}}}"""));
        await Assert.That(truthyError.Failed).IsTrue();

        await Assert.That(ResponsesTerminalObserver.ObserveNonStream(
            Parse("""{"status":"completed","status":"failed"}"""))).IsEqualTo(PatchTerminal.ResponseFailed);
        await Assert.That(ResponsesTerminalObserver.ObserveNonStream(
            Parse("""{"error":{"x":1},"error":null}"""))).IsEqualTo(PatchTerminal.None);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
