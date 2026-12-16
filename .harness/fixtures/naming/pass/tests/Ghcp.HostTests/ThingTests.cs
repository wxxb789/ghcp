using TUnit.Core;

namespace Ghcp.HostTests;

public sealed class ThingTests
{
    [Test]
    public async Task ThingWorks()
    {
        await Assert.That(1).IsEqualTo(1);
    }
}
