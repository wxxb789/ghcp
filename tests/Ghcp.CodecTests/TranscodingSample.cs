namespace Ghcp.CodecTests;

/// <summary>One budgeted row: the stage over the fixture and over its grown, escaped variant.</summary>
internal readonly record struct TranscodingSample(long SmallBytes, long LargeBytes, int AddedInputBytes)
{
    public double Slope => (double)(LargeBytes - SmallBytes) / AddedInputBytes;
}
