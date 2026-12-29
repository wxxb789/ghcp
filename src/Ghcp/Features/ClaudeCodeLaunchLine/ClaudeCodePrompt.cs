using System.Globalization;

namespace Ghcp.Features.ClaudeCodeLaunchLine;

internal sealed class ClaudeCodePrompt(TextReader input, TextWriter output)
{
    internal (string SelectedModel, string SelectedSmallModel) SelectModels(IReadOnlyList<string> ids) =>
        (Select("Select a model to use with Claude Code", ids),
         Select("Select a small model to use with Claude Code", ids));

    private string Select(string question, IReadOnlyList<string> ids)
    {
        while (true)
        {
            output.WriteLine(question);
            for (int index = 0; index < ids.Count; index++)
            {
                output.WriteLine($"  {index + 1}) {ids[index]}");
            }

            output.Write("> ");
            output.Flush();

            string line = input.ReadLine() ?? throw new ClaudeCodeCancelledException();
            ReadOnlySpan<char> selection = line.AsSpan().Trim();
            if (int.TryParse(selection, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int choice) &&
                choice >= 1 && choice <= ids.Count)
            {
                return ids[choice - 1];
            }

            foreach (string id in ids)
            {
                if (selection.SequenceEqual(id))
                {
                    return id;
                }
            }

            output.WriteLine("Invalid selection.");
        }
    }
}
