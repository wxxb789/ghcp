using System.Diagnostics.CodeAnalysis;

namespace Ghcp.Features.Probe;

internal static class ProductionWaiver
{
    [SuppressMessage("ApiDesign", "RS0030", Justification = "a waiver cannot authorize production code")]
    internal static void Suppressed() { }
}
