using System.Text.Json;

namespace Ghcp.Features.GhcpConfiguration;

/// <summary>One `config.json` top-level key: name, consuming goal, validation and normalization.</summary>
public sealed record GhcpConfigKey(string Name, string OwnerGoal, bool AppliedInThisBuild, Func<JsonElement, object> Parse);
