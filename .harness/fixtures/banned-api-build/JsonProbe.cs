using System.Text.Json.Serialization;

[JsonSerializable(typeof(int))]
internal partial class JsonProbe : JsonSerializerContext
{
}
