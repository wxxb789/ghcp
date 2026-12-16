namespace Ghcp.Platform;

public sealed class M365BrokerResult<T> where T : class
{
    internal M365BrokerResult(T? value, M365BrokerFailure? failure)
    {
        Value = value;
        Failure = failure;
    }

    public T? Value { get; }
    public M365BrokerFailure? Failure { get; }
}
