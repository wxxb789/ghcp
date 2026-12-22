using System.Net;
using System.Text;
using Ghcp.Features.StartCommand;
using Ghcp.Platform;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class EditorVersionResolverTests
{
    private const string RemoteUrl = "https://editor.test/cgit/PKGBUILD";

    [Test]
    public async Task RemoteWinsOverLocal(CancellationToken ct)
    {
        var resolver = CreateResolver(
            Respond(pkgver: "9.8.7"),
            new EditorVersionProbeDouble { VersionCommands = ["code"] },
            CommandResponds("1.2.3"));

        await Assert.That(await resolver.ResolveAsync(CancellationToken.None)).IsEqualTo("9.8.7");
    }

    [Test]
    public async Task TheLocalCommandWinsOverPackageJson(CancellationToken ct)
    {
        string packageJson = NewPackageJson("""{"version":"4.0.0"}""");
        try
        {
            var resolver = CreateResolver(
                url: "off",
                probe: new EditorVersionProbeDouble
                {
                    VersionCommands = ["code", "code-insiders"],
                    PackageJsonCandidates = [packageJson],
                },
                launcher: CommandResponds("1.2.3"));

            await Assert.That(await resolver.ResolveAsync(CancellationToken.None)).IsEqualTo("1.2.3");
        }
        finally
        {
            DeleteDirectory(packageJson);
        }
    }

    [Test]
    public async Task TheFirstCommandFailsAndTheSecondWinsInProbeOrder(CancellationToken ct)
    {
        var launcher = new EditorVersionLauncherDouble(fileName => Task.FromResult(
            fileName == "code"
                ? new ExternalProcessResult(string.Empty, 1, TimedOut: false)
                : new ExternalProcessResult("2.0.0\n", 0, TimedOut: false)));

        var resolver = CreateResolver(
            url: "off",
            probe: new EditorVersionProbeDouble { VersionCommands = ["code", "code-insiders"] },
            launcher: launcher);

        await Assert.That(await resolver.ResolveAsync(CancellationToken.None)).IsEqualTo("2.0.0");
        await Assert.That(string.Join(",", launcher.Commands)).IsEqualTo("code,code-insiders");
    }

    [Test]
    public async Task EveryProbeFailsGivesTheConstant(CancellationToken ct)
    {
        string packageJson = NewPackageJson("<html>not json</html>");
        try
        {
            var resolver = CreateResolver(
                Respond(pkgver: null),
                new EditorVersionProbeDouble
                {
                    VersionCommands = ["code"],
                    PackageJsonCandidates = [packageJson],
                },
                CommandResponds("not a version"));

            await Assert.That(await resolver.ResolveAsync(CancellationToken.None)).IsEqualTo("1.104.3");
        }
        finally
        {
            DeleteDirectory(packageJson);
        }
    }

    [Test]
    public async Task RemoteOffKeepsTheLocalValue(CancellationToken ct)
    {
        var handler = new EditorVersionDelegateHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        var resolver = new EditorVersionResolver(
            "off",
            localProbeEnabled: true,
            new EditorVersionHttpFactory(handler),
            new EditorVersionProbeDouble { VersionCommands = ["code"] },
            CommandResponds("1.2.3"),
            TimeProvider.System);

        await Assert.That(await resolver.ResolveAsync(CancellationToken.None)).IsEqualTo("1.2.3");
        await Assert.That(handler.Calls).IsEqualTo(0);
    }

    [Test]
    public async Task LocalProbeOffKeepsTheRemoteValue(CancellationToken ct)
    {
        var launcher = CommandResponds("1.2.3");
        var handler = Respond(pkgver: "9.8.7");
        var resolver = CreateResolver(
            handler: handler,
            new EditorVersionProbeDouble { VersionCommands = ["code"] },
            launcher,
            localProbe: false);

        await Assert.That(await resolver.ResolveAsync(CancellationToken.None)).IsEqualTo("9.8.7");
        await Assert.That(launcher.CallCount).IsEqualTo(0);
    }

    [Test]
    public async Task BothOffGivesTheConstant(CancellationToken ct)
    {
        var handler = Respond(pkgver: "9.8.7");
        var resolver = CreateResolver(handler, new EditorVersionProbeDouble(), localProbe: false, url: "off");

        await Assert.That(await resolver.ResolveAsync(CancellationToken.None)).IsEqualTo("1.104.3");
        await Assert.That(handler.Calls).IsEqualTo(0);
    }

    [Test]
    public async Task TheRemoteBodyIsUsedWhateverTheHttpStatus(CancellationToken ct)
    {
        var resolver = CreateResolver(
            new EditorVersionDelegateHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent("pkgver=1.2.3\n"),
            })),
            new EditorVersionProbeDouble { VersionCommands = ["code"] },
            CommandResponds("7.7.7"));

        await Assert.That(await resolver.ResolveAsync(CancellationToken.None)).IsEqualTo("1.2.3");
    }

    [Test]
    public async Task A404WithoutAPkgverFallsBackToTheLocalProbe(CancellationToken ct)
    {
        var resolver = CreateResolver(
            new EditorVersionDelegateHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent("<html>404</html>"),
            })),
            new EditorVersionProbeDouble { VersionCommands = ["code"] },
            CommandResponds("7.7.7"));

        await Assert.That(await resolver.ResolveAsync(CancellationToken.None)).IsEqualTo("7.7.7");
    }

    [Test]
    public async Task ATransportErrorFallsBackToTheLocalProbe(CancellationToken ct)
    {
        var resolver = CreateResolver(
            new EditorVersionDelegateHandler((_, _) =>
                Task.FromException<HttpResponseMessage>(new HttpRequestException("connection refused"))),
            new EditorVersionProbeDouble { VersionCommands = ["code"] },
            CommandResponds("7.7.7"));

        await Assert.That(await resolver.ResolveAsync(CancellationToken.None)).IsEqualTo("7.7.7");
    }

    [Test, Timeout(10_000)]
    public async Task TheRemoteDeadlineAtFiveSecondsFallsBackToTheLocalProbe(CancellationToken ct)
    {
        var clock = new TimerObservingFakeTimeProvider();
        var handler = new EditorVersionDelegateHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, clock, cancellationToken);
            throw new InvalidOperationException("unreachable");
        });
        var resolver = CreateResolver(
            handler,
            new EditorVersionProbeDouble { VersionCommands = ["code"] },
            CommandResponds("7.7.7"),
            clock);

        Task<string> resolution = resolver.ResolveAsync(ct);
        await Assert.That(clock.CreatedTimerCount).IsGreaterThan(0);

        clock.Advance(TimeSpan.FromSeconds(5));

        await Assert.That(await resolution).IsEqualTo("7.7.7");
    }

    [Test]
    public async Task ATwoMebibyteBodyIsReadOnlyUpToTheCap(CancellationToken ct)
    {
        byte[] body = new byte[2 * 1024 * 1024];
        "pkgver=4.5.6\n"u8.CopyTo(body);
        body.AsSpan("pkgver=4.5.6\n".Length).Fill((byte)'x');
        var content = new EditorVersionCountingContent(body);

        var resolver = CreateResolver(
            new EditorVersionDelegateHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = content,
            })),
            new EditorVersionProbeDouble(),
            launcher: null,
            localProbe: false);

        await Assert.That(await resolver.ResolveAsync(CancellationToken.None)).IsEqualTo("4.5.6");
        await Assert.That(content.BytesRead).IsEqualTo(EditorVersionResolver.MaximumRemoteBodyBytes);
    }

    [Test, Timeout(10_000)]
    public async Task TheRemoteProbeStartsBeforeTheLocalProbeFinishes(CancellationToken ct)
    {
        var localStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new EditorVersionDelegateHandler(async (_, cancellationToken) =>
        {
            await localStarted.Task.WaitAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("pkgver=9.8.7") };
        });
        var launcher = new EditorVersionLauncherDouble(_ =>
        {
            localStarted.TrySetResult();
            return Task.FromResult(new ExternalProcessResult("1.2.3\n", 0, TimedOut: false));
        });

        var resolver = CreateResolver(
            handler,
            new EditorVersionProbeDouble { VersionCommands = ["code"] },
            launcher);

        await Assert.That(await resolver.ResolveAsync(ct)).IsEqualTo("9.8.7");
    }

    [Test]
    public async Task TenConcurrentFirstRequestsResolveOnce(CancellationToken ct)
    {
        var handler = Respond(pkgver: "9.8.7");
        var launcher = CommandResponds("1.2.3");
        var resolver = CreateResolver(handler, new EditorVersionProbeDouble { VersionCommands = ["code"] }, launcher);

        Task<string>[] calls = Enumerable.Range(0, 10)
            .Select(_ => resolver.ResolveAsync(CancellationToken.None))
            .ToArray();
        string[] values = await Task.WhenAll(calls);

        await Assert.That(values.All(value => value == "9.8.7")).IsTrue();
        await Assert.That(handler.Calls).IsEqualTo(1);
        await Assert.That(launcher.CallCount).IsEqualTo(1);
    }

    [Test]
    public async Task ABannerLineBeforeTheVersionIsSkippedAndTheLineIsTrimmed(CancellationToken ct)
    {
        var resolver = CreateResolver(
            url: "off",
            probe: new EditorVersionProbeDouble { VersionCommands = ["code"] },
            launcher: CommandResponds("code 1.149.1\r\n  1.149.1  \r\nx64\r\n"));

        await Assert.That(await resolver.ResolveAsync(CancellationToken.None)).IsEqualTo("1.149.1");
    }

    [Test]
    public async Task ANonSemverLineIsSkipped(CancellationToken ct)
    {
        var resolver = CreateResolver(
            url: "off",
            probe: new EditorVersionProbeDouble { VersionCommands = ["code"] },
            launcher: CommandResponds("1.2\n1.2.3\n"));

        await Assert.That(await resolver.ResolveAsync(CancellationToken.None)).IsEqualTo("1.2.3");
        await Assert.That(EditorVersionResolver.ExtractVersion("1.2.3-beta\n")).IsNull();
    }

    [Test, Timeout(10_000)]
    public async Task PkgverExtractionMatchesRegexOracle(CancellationToken ct) =>
        await RegexOracle.VerifyGroup1Async(RegexOracle.PkgverRegex, EditorVersionResolver.ExtractPkgver, ct);

    [Test, Timeout(10_000)]
    public async Task SemverValidationMatchesRegexOracleExceptNonAsciiDigits(CancellationToken ct) =>
        await RegexOracle.VerifyBoolAsync(
            RegexOracle.SemverRegex,
            EditorVersionResolver.IsSemver,
            ct,
            (input, expected) => expected && !ContainsNonAscii(input));

    [Test, Timeout(10_000)]
    [Arguments("١.٢.٣")]
    [Arguments("１.２.３")]
    [Arguments("1.2")]
    public async Task RejectsNonAsciiDigitVersions(string version, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await Assert.That(EditorVersionResolver.ExtractVersion(version)).IsNull();
        await Assert.That(EditorVersionResolver.IsSemver(version)).IsFalse();
    }

    [Test]
    public async Task ANonZeroExitCodeContributesNoVersion(CancellationToken ct)
    {
        var launcher = new EditorVersionLauncherDouble(fileName => Task.FromResult(
            fileName == "code"
                ? new ExternalProcessResult("1.2.3\n", 1, TimedOut: false)
                : new ExternalProcessResult("2.0.0\n", 0, TimedOut: false)));

        var resolver = CreateResolver(
            url: "off",
            probe: new EditorVersionProbeDouble { VersionCommands = ["code", "code-insiders"] },
            launcher: launcher);

        await Assert.That(await resolver.ResolveAsync(CancellationToken.None)).IsEqualTo("2.0.0");
    }

    [Test]
    public async Task ATimedOutCommandMovesToTheNextCommand(CancellationToken ct)
    {
        var launcher = new EditorVersionLauncherDouble(fileName => Task.FromResult(
            fileName == "code"
                ? new ExternalProcessResult("1.2.3\n", 0, TimedOut: true)
                : new ExternalProcessResult("2.0.0\n", 0, TimedOut: false)));

        var resolver = CreateResolver(
            url: "off",
            probe: new EditorVersionProbeDouble { VersionCommands = ["code", "code-insiders"] },
            launcher: launcher);

        await Assert.That(await resolver.ResolveAsync(CancellationToken.None)).IsEqualTo("2.0.0");
    }

    [Test]
    public async Task AMalformedPackageJsonIsSkipped(CancellationToken ct)
    {
        string malformed = NewPackageJson("{\"version\":");
        string valid = NewPackageJson("""{"version":"3.2.1"}""");
        try
        {
            var resolver = CreateResolver(
                url: "off",
                probe: new EditorVersionProbeDouble { PackageJsonCandidates = [malformed, valid] });

            await Assert.That(await resolver.ResolveAsync(CancellationToken.None)).IsEqualTo("3.2.1");
        }
        finally
        {
            DeleteDirectory(malformed);
            DeleteDirectory(valid);
        }
    }

    [Test]
    [Arguments("\"\"")]
    [Arguments("123")]
    [Arguments("\"1.2.3\\n\"")]
    [Arguments("null")]
    public async Task APackageJsonVersionThatIsNotAPlainStringIsSkipped(string versionJson, CancellationToken ct)
    {
        string skipped = NewPackageJson("{\"version\":" + versionJson + "}");
        string valid = NewPackageJson("""{"version":"3.2.1"}""");
        try
        {
            var resolver = CreateResolver(
                url: "off",
                probe: new EditorVersionProbeDouble { PackageJsonCandidates = [skipped, valid] });

            await Assert.That(await resolver.ResolveAsync(CancellationToken.None)).IsEqualTo("3.2.1");
        }
        finally
        {
            DeleteDirectory(skipped);
            DeleteDirectory(valid);
        }
    }

    [Test]
    public async Task PackageJsonCandidatesAreReadInOrder(CancellationToken ct)
    {
        string first = NewPackageJson("""{"version":"1.0.0"}""");
        string second = NewPackageJson("""{"version":"2.0.0"}""");
        try
        {
            var resolver = CreateResolver(
                url: "off",
                probe: new EditorVersionProbeDouble { PackageJsonCandidates = [first, second] });

            await Assert.That(await resolver.ResolveAsync(CancellationToken.None)).IsEqualTo("1.0.0");
        }
        finally
        {
            DeleteDirectory(first);
            DeleteDirectory(second);
        }
    }

    [Test]
    [Arguments("\"1.2.3\u00e9\"")]
    [Arguments("\"1.2.3\u2028\"")]
    public async Task APackageJsonVersionWithANonAsciiCharacterIsSkipped(string versionJson, CancellationToken ct)
    {
        // A non-ASCII value would make HttpClient reject the editor-version header on every request;
        // the file is skipped at read time instead, so the next candidate or the constant wins.
        string skipped = NewPackageJson("{\"version\":" + versionJson + "}");
        string valid = NewPackageJson("""{"version":"3.2.1"}""");
        try
        {
            var resolver = CreateResolver(
                url: "off",
                probe: new EditorVersionProbeDouble { PackageJsonCandidates = [skipped, valid] });

            await Assert.That(await resolver.ResolveAsync(CancellationToken.None)).IsEqualTo("3.2.1");
        }
        finally
        {
            DeleteDirectory(skipped);
            DeleteDirectory(valid);
        }
    }

    private static EditorVersionDelegateHandler Respond(string? pkgver) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(pkgver is null ? "<html>no version</html>" : "pkgver=" + pkgver),
        }));

    private static bool ContainsNonAscii(string value)
    {
        foreach (char c in value)
        {
            if (c >= 0x80)
            {
                return true;
            }
        }

        return false;
    }

    private static EditorVersionLauncherDouble CommandResponds(string stdout) =>
        new(_ => Task.FromResult(new ExternalProcessResult(stdout, 0, TimedOut: false)));

    private static EditorVersionResolver CreateResolver(
        EditorVersionDelegateHandler? handler = null,
        EditorVersionProbeDouble? probe = null,
        EditorVersionLauncherDouble? launcher = null,
        TimeProvider? timeProvider = null,
        string url = RemoteUrl,
        bool localProbe = true)
    {
        return new EditorVersionResolver(
            url,
            localProbe,
            new EditorVersionHttpFactory(handler ?? Respond("1.0.0")),
            probe ?? new EditorVersionProbeDouble(),
            launcher ?? new EditorVersionLauncherDouble(_ => throw new InvalidOperationException("no command expected")),
            timeProvider ?? TimeProvider.System);
    }

    private static string NewPackageJson(string json)
    {
        string directory = Path.Combine(Path.GetTempPath(), "ghcp-editor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "package.json");
        File.WriteAllText(path, json);
        return path;
    }

    private static void DeleteDirectory(string packageJsonPath)
    {
        string? directory = Path.GetDirectoryName(packageJsonPath);
        if (directory is not null && Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class EditorVersionCountingContent : HttpContent
    {
        private readonly byte[] _body;
        private EditorVersionCountingStream? _stream;

        public EditorVersionCountingContent(byte[] body)
        {
            _body = body;
        }

        public long BytesRead => _stream?.BytesRead ?? 0;

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            throw new NotSupportedException();

        protected override bool TryComputeLength(out long length)
        {
            length = _body.Length;
            return true;
        }

        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken)
        {
            _stream = new EditorVersionCountingStream(_body);
            return Task.FromResult<Stream>(_stream);
        }
    }

    private sealed class EditorVersionCountingStream : Stream
    {
        private readonly byte[] _body;
        private int _offset;

        public EditorVersionCountingStream(byte[] body)
        {
            _body = body;
        }

        public long BytesRead => _offset;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => _body.Length;

        public override long Position
        {
            get => _offset;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = Math.Min(count, _body.Length - _offset);
            Array.Copy(_body, _offset, buffer, offset, read);
            _offset += read;
            return read;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = Math.Min(buffer.Length, _body.Length - _offset);
            _body.AsSpan(_offset, read).CopyTo(buffer.Span);
            _offset += read;
            return ValueTask.FromResult(read);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
