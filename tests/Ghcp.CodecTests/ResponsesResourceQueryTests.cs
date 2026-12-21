using System.Globalization;
using Ghcp.Features.ResponsesResources;
using Ghcp.Kernel.JsJson;

namespace Ghcp.CodecTests;

public sealed class ResponsesResourceQueryTests
{
    [Test, Timeout(10_000)]
    public async Task RetrieveIncludeSplitsTrimsDropsEmptyAndRebuildsInOrder(CancellationToken ct)
    {
        ResponsesResourceQuery query = ResponsesResourceQuery.ParseRetrieve(
            "?include=a,b&include=c, ,d&starting_after=2&include_obfuscation=false&stream=false&foo=1");
        await Assert.That(query.Error).IsNull();
        await Assert.That(string.Join(",", query.Include)).IsEqualTo("a,b,c,d");
        await Assert.That(query.ToRetrieveQueryString())
            .IsEqualTo("include=a&include=b&include=c&include=d&starting_after=2&include_obfuscation=false&stream=false");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RetrieveStartingAfterUsesJsNumberRules(CancellationToken ct)
    {
        foreach ((string raw, string expected) in new[]
        {
            ("0", "0"),
            (" 2 ", "2"),
            ("1e2", "100"),
            ("0x10", "16"),
            ("0b11", "3"),
            ("0o10", "8"),
            ("-0", "0"),
            ("", "0"),
        })
        {
            ResponsesResourceQuery query = ResponsesResourceQuery.ParseRetrieve("starting_after=" + Uri.EscapeDataString(raw));
            await Assert.That(query.Error).IsNull().Because(raw);
            await Assert.That(query.ToRetrieveQueryString()).IsEqualTo("starting_after=" + expected).Because(raw);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RetrieveStartingAfterNonDecimalRoundsOnceToNearestEven(CancellationToken ct)
    {
        foreach ((string raw, string expected) in new[]
        {
            ("0x200000000000010", "144115188075855870"),
            ("0x200000000000011", "144115188075855900"),
            ("0x200000000000012", "144115188075855900"),
            ("0x1fffffffffffff", "9007199254740991"),
            ("0b1000000000000000000000000000000000000000000000000000000000000", "1152921504606847000"),
            ("0o1000000000000000000000000000000", "1.2379400392853803e%2B27"),
        })
        {
            ResponsesResourceQuery query = ResponsesResourceQuery.ParseRetrieve("starting_after=" + raw);
            await Assert.That(query.Error).IsNull().Because(raw);
            await Assert.That(query.ToRetrieveQueryString())
                .IsEqualTo("starting_after=" + expected)
                .Because(raw);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RetrieveStartingAfterRejectsNegativeFractionAndText(CancellationToken ct)
    {
        foreach (string raw in new[] { "-1", "1.5", "abc", "Infinity", "NaN", "0x" })
        {
            ResponsesResourceQuery query = ResponsesResourceQuery.ParseRetrieve("starting_after=" + raw);
            await Assert.That(query.Error).IsNotNull().Because(raw);
            await Assert.That(query.Error!.HttpStatus).IsEqualTo(400).Because(raw);
            await Assert.That(query.Error.Param).IsEqualTo("starting_after").Because(raw);
            await Assert.That(query.Error.Message).IsEqualTo("Query parameter starting_after must be a non-negative integer.").Because(raw);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NumericParamsRejectNulAndHugeRadixShortCircuits(CancellationToken ct)
    {
        foreach (string raw in new[] { "1%00", "%001", "1%00x" })
        {
            ResponsesResourceQuery limit = ResponsesResourceQuery.ParseInputItems("limit=" + raw);
            await Assert.That(limit.Error).IsNotNull().Because(raw);
            await Assert.That(limit.Error!.Param).IsEqualTo("limit").Because(raw);
            ResponsesResourceQuery starting = ResponsesResourceQuery.ParseRetrieve("starting_after=" + raw);
            await Assert.That(starting.Error).IsNotNull().Because(raw);
            await Assert.That(starting.Error!.Param).IsEqualTo("starting_after").Because(raw);
        }

        string hugeHex = "0x" + new string('F', 10_000);
        ResponsesResourceQuery overflow = ResponsesResourceQuery.ParseRetrieve("starting_after=" + hugeHex);
        await Assert.That(overflow.Error).IsNotNull();
        await Assert.That(overflow.Error!.Param).IsEqualTo("starting_after");
        ResponsesResourceQuery overflowBinary = ResponsesResourceQuery.ParseRetrieve("starting_after=0b" + new string('1', 10_000));
        await Assert.That(overflowBinary.Error).IsNotNull();
        ResponsesResourceQuery overflowOctal = ResponsesResourceQuery.ParseRetrieve("starting_after=0o" + new string('7', 10_000));
        await Assert.That(overflowOctal.Error).IsNotNull();

        string padded = "0x" + new string('0', 10_000) + "1";
        ResponsesResourceQuery ok = ResponsesResourceQuery.ParseRetrieve("starting_after=" + padded);
        await Assert.That(ok.Error).IsNull();
        await Assert.That(ok.ToRetrieveQueryString()).IsEqualTo("starting_after=1");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FormatJsNumberMatchesNumberPrototypeToString(CancellationToken ct)
    {
        foreach ((double value, string expected) in new (double, string)[]
        {
            (0d, "0"),
            (double.NegativeZero, "0"),
            (9007199254740991d, "9007199254740991"),
            (12345678901234567d, "12345678901234568"),
            (1e15, "1000000000000000"),
            (1.2345678901234568e21, "1.2345678901234568e+21"),
            (1e21, "1e+21"),
            (1e-6, "0.000001"),
            (1e-7, "1e-7"),
            (1.5e-7, "1.5e-7"),
            (-1.5e-7, "-1.5e-7"),
            (1.5, "1.5"),
        })
        {
            await Assert.That(JsNumberText.Format(value)).IsEqualTo(expected)
                .Because(value.ToString("R", CultureInfo.InvariantCulture));
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RetrieveBooleanFlagsValidateAndStreamTrueHasCode(CancellationToken ct)
    {
        foreach (bool value in new[] { true, false })
        {
            ResponsesResourceQuery query = ResponsesResourceQuery.ParseRetrieve(
                "include_obfuscation=" + (value ? "true" : "false"));
            await Assert.That(query.Error).IsNull();
            await Assert.That(query.IncludeObfuscation).IsEqualTo(value);
        }

        ResponsesResourceQuery bad = ResponsesResourceQuery.ParseRetrieve("include_obfuscation=TRUE");
        await Assert.That(bad.Error!.Param).IsEqualTo("include_obfuscation");
        await Assert.That(bad.Error.Message).IsEqualTo("Query parameter include_obfuscation must be true or false.");
        ResponsesResourceQuery badStream = ResponsesResourceQuery.ParseRetrieve("stream=1");
        await Assert.That(badStream.Error!.Param).IsEqualTo("stream");
        await Assert.That(badStream.Error.Message).IsEqualTo("Query parameter stream must be true or false.");
        ResponsesResourceQuery streaming = ResponsesResourceQuery.ParseRetrieve("stream=true");
        await Assert.That(streaming.Error!.Param).IsEqualTo("stream");
        await Assert.That(streaming.Error.Code).IsEqualTo("unsupported_streaming_retrieve");
        await Assert.That(streaming.Error.Message).IsEqualTo(
            "Streaming retrieval is not supported for GET /responses/{response_id}. Use POST /responses with stream=true instead.");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RetrieveUnknownParamsDropAndFirstDuplicateScalarWins(CancellationToken ct)
    {
        ResponsesResourceQuery query = ResponsesResourceQuery.ParseRetrieve(
            "stream=false&stream=true&starting_after=1&starting_after=bad&include=x&unknown=1");
        await Assert.That(query.Error).IsNull();
        await Assert.That(query.Stream).IsFalse();
        await Assert.That(query.StartingAfter).IsEqualTo(1);
        await Assert.That(query.ToRetrieveQueryString()).IsEqualTo("include=x&starting_after=1&stream=false");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RetrieveValidationOrderStartingAfterThenObfuscationThenStream(CancellationToken ct)
    {
        ResponsesResourceQuery q1 = ResponsesResourceQuery.ParseRetrieve("stream=true&include_obfuscation=bad&starting_after=-1");
        await Assert.That(q1.Error!.Param).IsEqualTo("starting_after");
        ResponsesResourceQuery q2 = ResponsesResourceQuery.ParseRetrieve("stream=true&include_obfuscation=bad");
        await Assert.That(q2.Error!.Param).IsEqualTo("include_obfuscation");
        ResponsesResourceQuery q3 = ResponsesResourceQuery.ParseRetrieve("stream=true");
        await Assert.That(q3.Error!.Param).IsEqualTo("stream");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InputItemsRebuildsIncludeAfterLimitOrder(CancellationToken ct)
    {
        ResponsesResourceQuery query = ResponsesResourceQuery.ParseInputItems(
            "order=desc&limit=50&after=cursor&include=a,b&include=c&unknown=1");
        await Assert.That(query.Error).IsNull();
        await Assert.That(query.ToInputItemsQueryString())
            .IsEqualTo("include=a&include=b&include=c&after=cursor&limit=50&order=desc");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InputItemsLimitBoundsAreAccepted(CancellationToken ct)
    {
        foreach (string raw in new[] { "1", "100", "1.0", "1e1" })
        {
            ResponsesResourceQuery query = ResponsesResourceQuery.ParseInputItems("limit=" + raw);
            await Assert.That(query.Error).IsNull().Because(raw);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InputItemsLimitRejectsOutOfRangeAndNonInteger(CancellationToken ct)
    {
        foreach (string raw in new[] { "0", "101", "x", "1.5", "-1" })
        {
            ResponsesResourceQuery query = ResponsesResourceQuery.ParseInputItems("limit=" + raw);
            await Assert.That(query.Error).IsNotNull().Because(raw);
            await Assert.That(query.Error!.Param).IsEqualTo("limit").Because(raw);
            await Assert.That(query.Error.Message).IsEqualTo("Query parameter limit must be an integer between 1 and 100.").Because(raw);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InputItemsOrderAcceptsOnlyAscOrDesc(CancellationToken ct)
    {
        await Assert.That(ResponsesResourceQuery.ParseInputItems("order=asc").Error).IsNull();
        await Assert.That(ResponsesResourceQuery.ParseInputItems("order=desc").Error).IsNull();
        ResponsesResourceQuery bad = ResponsesResourceQuery.ParseInputItems("order=ASC");
        await Assert.That(bad.Error!.Param).IsEqualTo("order");
        await Assert.That(bad.Error.Message).IsEqualTo("Query parameter order must be \"asc\" or \"desc\".");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InputItemsEmptyAfterAndIncludePreservedInOutput(CancellationToken ct)
    {
        ResponsesResourceQuery query = ResponsesResourceQuery.ParseInputItems("after=&include=");
        await Assert.That(query.Error).IsNull();
        await Assert.That(query.ToInputItemsQueryString()).IsEqualTo("after=");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EncodeComponentMatchesJsEncodeUriComponent(CancellationToken ct)
    {
        await Assert.That(ResponsesResourceQuery.EncodeComponent("resp_a/b c!~*'()")).IsEqualTo("resp_a%2Fb%20c!~*'()");
        await Assert.That(ResponsesResourceQuery.EncodeComponent("héllo")).IsEqualTo("h%C3%A9llo");
        await Assert.That(ResponsesResourceQuery.EncodeComponent("a?b&c=d")).IsEqualTo("a%3Fb%26c%3Dd");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FormEncodeMatchesUrlSearchParams(CancellationToken ct)
    {
        await Assert.That(ResponsesResourceQuery.FormEncode("a b~!*'()")).IsEqualTo("a+b%7E%21*%27%28%29");
        await Assert.That(ResponsesResourceQuery.FormEncode("a+b")).IsEqualTo("a%2Bb");
        await Assert.That(ResponsesResourceQuery.FormEncode("é")).IsEqualTo("%C3%A9");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DecodeComponentHandlesPlusAndPercentBytes(CancellationToken ct)
    {
        await Assert.That(ResponsesResourceQuery.DecodeComponent("a+b%20c", plusAsSpace: true)).IsEqualTo("a b c");
        await Assert.That(ResponsesResourceQuery.DecodeComponent("a+b%20c", plusAsSpace: false)).IsEqualTo("a+b c");
        await Assert.That(ResponsesResourceQuery.DecodeComponent("bad%ZZ%2", plusAsSpace: false)).IsEqualTo("bad%ZZ%2");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DecodePathSegmentIsStrictPercentAndUtf8(CancellationToken ct)
    {
        await Assert.That(ResponsesResourceQuery.DecodePathSegment("resp_a%2Fb")).IsEqualTo("resp_a/b");
        await Assert.That(ResponsesResourceQuery.DecodePathSegment("resp_a%252Fb")).IsEqualTo("resp_a%2Fb");
        await Assert.That(ResponsesResourceQuery.DecodePathSegment("resp_%E4%B8%AD")).IsEqualTo("resp_中");
        await Assert.That(ResponsesResourceQuery.DecodePathSegment("resp_a+b")).IsEqualTo("resp_a+b");
        await Assert.That(ResponsesResourceQuery.DecodePathSegment("resp_%00")).IsEqualTo("resp_\0");
        foreach (string bad in new[] { "resp_%FF", "resp_%C0%AF", "resp_%E2%82", "resp_%ED%A0%80", "resp_%ZZ", "resp_%2", "resp_%" })
        {
            await Assert.That(ResponsesResourceQuery.DecodePathSegment(bad)).IsNull().Because(bad);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task QueryStringLeadingQuestionMarkAndEmptyValues(CancellationToken ct)
    {
        ResponsesResourceQuery query = ResponsesResourceQuery.ParseRetrieve("?");
        await Assert.That(query.Error).IsNull();
        await Assert.That(query.ToRetrieveQueryString()).IsEqualTo(string.Empty);
        ResponsesResourceQuery noMark = ResponsesResourceQuery.ParseRetrieve("stream=false");
        await Assert.That(noMark.ToRetrieveQueryString()).IsEqualTo("stream=false");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
