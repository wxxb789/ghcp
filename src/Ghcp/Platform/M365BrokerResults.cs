namespace Ghcp.Platform;

public static class M365BrokerResults
{
    public static M365BrokerResult<T> Success<T>(T value) where T : class => new(value, null);
    public static M365BrokerResult<T> Fail<T>(M365BrokerFailure failure) where T : class => new(null, failure);
    public static M365BrokerResult<T> Fail<T>(M365FailureClass kind, string cause, int? code = null) where T : class =>
        Fail<T>(new M365BrokerFailure(kind, code, cause));
}
