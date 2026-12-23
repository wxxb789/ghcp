namespace Ghcp.MockUpstream;

public sealed record MockNuGetRequest(long Sequence, string Path, string Method, string Host, string Scheme);
