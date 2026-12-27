using System.Text.Json.Serialization;

namespace Ghcp.Features.RequestActivity;

[JsonConverter(typeof(JsonStringEnumConverter<ObservedRequestState>))]
public enum ObservedRequestState
{
    [JsonStringEnumMemberName("in_flight")]
    InFlight,

    [JsonStringEnumMemberName("streaming")]
    Streaming,

    [JsonStringEnumMemberName("completed")]
    Completed,

    [JsonStringEnumMemberName("failed")]
    Failed,

    [JsonStringEnumMemberName("aborted")]
    Aborted,
}
