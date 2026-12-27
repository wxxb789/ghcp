namespace Ghcp.Features.RequestActivity;

public sealed record ObservedModelMapping(string? OriginalModel, IReadOnlyList<ObservedModelTransform> Steps);
