namespace Ghcp.Features.RequestActivity;

public sealed class RequestActivityStoreOptions
{
    public const int DefaultCapacity = RequestActivityStore.RecentRequestLimit;

    public int Capacity { get; init; } = DefaultCapacity;
}
