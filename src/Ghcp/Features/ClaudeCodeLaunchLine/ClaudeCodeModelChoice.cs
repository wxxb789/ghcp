using System.Text.Json;
using Ghcp.Features.ModelCatalog;

namespace Ghcp.Features.ClaudeCodeLaunchLine;

internal static class ClaudeCodeModelChoice
{
    internal static IReadOnlyList<string> SelectableModelIds(IReadOnlyList<CopilotModel>? models)
    {
        if (models is null || models.Count == 0)
        {
            return [];
        }

        var ids = new List<string>();
        bool hasPickerModels = false;
        foreach (CopilotModel model in models)
        {
            bool pickerEnabled = model.PickerEnabled.ValueKind == JsonValueKind.True;
            if ((hasPickerModels && !pickerEnabled) ||
                model.Id.ValueKind != JsonValueKind.String || model.Id.GetString() is not { Length: > 0 } id)
            {
                continue;
            }

            if (pickerEnabled && !hasPickerModels)
            {
                ids.Clear();
                hasPickerModels = true;
            }

            ids.Add(id);
        }

        return ids;
    }
}
