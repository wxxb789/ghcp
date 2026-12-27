using System.Text.Json.Serialization;

namespace Ghcp.Features.RequestActivity;

/// <summary>The ghcp-only wire selection tier recorded on generative dashboard requests.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ObservedRequestPath>))]
public enum ObservedRequestPath
{
    [JsonStringEnumMemberName("forward-raw")]
    ForwardRaw,

    [JsonStringEnumMemberName("passthrough-patched")]
    PassthroughPatched,

    [JsonStringEnumMemberName("translated")]
    Translated,
}
