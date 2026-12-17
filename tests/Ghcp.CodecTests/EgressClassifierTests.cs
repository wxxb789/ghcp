using Ghcp.TestEgress;

namespace Ghcp.CodecTests;

public sealed class EgressClassifierTests
{
    [Test]
    [Arguments("127.0.0.1")]
    [Arguments("127.5.6.7")]
    [Arguments("::1")]
    [Arguments("::ffff:127.0.0.1")]
    public async Task ConnectIsAllowed(string address)
    {
        await Assert.That(EgressClassifier.Connect(Probe.Test, "tcp", address, 443, null, 0)).IsNull();
    }

    [Test]
    public async Task UnixConnectIsAllowed()
    {
        await Assert.That(EgressClassifier.Connect(Probe.Test, "unix", "/run/ghcp.sock", 0, null, 0)).IsNull();
    }

    [Test]
    [Arguments("0.0.0.0")]
    [Arguments("::")]
    [Arguments("192.0.2.1")]
    [Arguments("::ffff:192.0.2.1")]
    [Arguments("10.0.0.1")]
    [Arguments("fe80::1")]
    [Arguments("not-an-address")]
    public async Task ConnectIsViolation(string address)
    {
        var violation = EgressClassifier.Connect(Probe.Test, "tcp", address, 9, "connection_refused", 12.5);

        await Assert.That(violation).IsNotNull();
        await Assert.That(violation!.Kind).IsEqualTo(EgressKind.Connect);
        await Assert.That(violation.Test).IsEqualTo(Probe.Test);
        await Assert.That(violation.Port).IsEqualTo(9);
        await Assert.That(violation.Error).IsEqualTo("connection_refused");
    }

    [Test]
    public async Task MappedViolationIsReportedAsIpv4()
    {
        var violation = EgressClassifier.Connect(Probe.Test, "tcp", "::ffff:192.0.2.1", 9, null, 0);

        await Assert.That(violation).IsNotNull();
        await Assert.That(violation!.Address).IsEqualTo("192.0.2.1");
    }

    [Test]
    public async Task MissingAddressIsViolation()
    {
        var violation = EgressClassifier.Connect(Probe.Test, "tcp", null, 9, null, 0);

        await Assert.That(violation).IsNotNull();
        await Assert.That(violation!.Address).IsNull();
    }

    [Test]
    [Arguments("localhost")]
    [Arguments("LOCALHOST")]
    [Arguments("a.localhost")]
    [Arguments("127.0.0.1")]
    [Arguments("::1")]
    public async Task DnsIsAllowed(string name)
    {
        await Assert.That(EgressClassifier.Dns(Probe.Test, name, null, 0)).IsNull();
    }

    [Test]
    [Arguments("8.8.8.8")]
    [Arguments("192.0.2.1")]
    [Arguments("github.api.test")]
    [Arguments("aur.archlinux.org")]
    [Arguments("localhost.evil.test")]
    [Arguments("notlocalhost")]
    public async Task DnsIsViolation(string name)
    {
        var violation = EgressClassifier.Dns(Probe.Test, name, null, 3.5);

        await Assert.That(violation).IsNotNull();
        await Assert.That(violation!.Kind).IsEqualTo(EgressKind.Dns);
        await Assert.That(violation.Name).IsEqualTo(name);
        await Assert.That(violation.Kind).IsEqualTo(EgressKind.Dns);
    }

    [Test]
    public async Task DescribeNamesTheTestAndTarget()
    {
        var violation = EgressClassifier.Connect(Probe.Test, "tcp", "192.0.2.1", 9, "_OTHER", 500);

        await Assert
            .That(violation!.Describe())
            .IsEqualTo("EGRESS " + Probe.Test + " -> tcp 192.0.2.1:9 (_OTHER)");
    }

    private static class Probe
    {
        public const string Test = "Ghcp.CodecTests.EgressClassifierTests.Probe";
    }
}
