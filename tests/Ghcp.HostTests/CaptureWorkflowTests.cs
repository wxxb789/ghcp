using System.Text.Json;
using System.Xml.Linq;
using YamlDotNet.RepresentationModel;

namespace Ghcp.HostTests;

/// <summary>
/// The capture workflow's shape, parsed with YamlDotNet's representation model rather than scraped: the contract
/// fixes the trigger, permissions, input default, the install dependency, the CLI artifact paths, and the
/// test-only YamlDotNet pin.
/// </summary>
public sealed class CaptureWorkflowTests
{
    private static readonly string[] ExpectedTriggers = ["workflow_dispatch"];

    [Test, Timeout(20_000)]
    public async Task WorkflowShapeMatchesTheContract(CancellationToken ct)
    {
        await Task.CompletedTask;
        string root = RepoRoot();
        var stream = new YamlStream();
        using (var reader = new StreamReader(Path.Combine(root, ".github", "workflows", "corpus-capture.yml")))
        {
            stream.Load(reader);
        }

        await Assert.That(stream.Documents.Count).IsEqualTo(1);
        var workflow = (YamlMappingNode)stream.Documents[0].RootNode;

        YamlMappingNode on = Mapping(workflow, "on");
        string[] triggers = on.Children.Keys.Select(static key => Scalar(key)).ToArray();
        await Assert.That(triggers).IsEquivalentTo(ExpectedTriggers);

        YamlMappingNode dispatch = (YamlMappingNode)on.Children[new YamlScalarNode("workflow_dispatch")];
        YamlMappingNode input = (YamlMappingNode)((YamlMappingNode)dispatch.Children[new YamlScalarNode("inputs")])
            .Children[new YamlScalarNode("cli-version")];
        await Assert.That(input.Children.ContainsKey(new YamlScalarNode("default"))).IsFalse().Because("cli-version must have no default");
        await Assert.That(Scalar(input.Children[new YamlScalarNode("required")])).IsEqualTo("true");

        YamlMappingNode permissions = Mapping(workflow, "permissions");
        await Assert.That(permissions.Children.Count).IsEqualTo(1);
        await Assert.That(Scalar(permissions.Children[new YamlScalarNode("contents")])).IsEqualTo("read");

        YamlMappingNode jobs = Mapping(workflow, "jobs");
        YamlMappingNode capture = (YamlMappingNode)jobs.Children[new YamlScalarNode("capture")];
        await Assert.That(Scalar(capture.Children[new YamlScalarNode("needs")])).IsEqualTo("install");

        YamlMappingNode install = (YamlMappingNode)jobs.Children[new YamlScalarNode("install")];
        YamlSequenceNode installSteps = (YamlSequenceNode)install.Children[new YamlScalarNode("steps")];
        var cliUpload = installSteps.Children
            .OfType<YamlMappingNode>()
            .Single(step =>
                step.Children.TryGetValue(new YamlScalarNode("uses"), out YamlNode? uses)
                && Scalar(uses).StartsWith("actions/upload-artifact@", StringComparison.Ordinal)
                && step.Children.TryGetValue(new YamlScalarNode("with"), out YamlNode? withNode)
                && withNode is YamlMappingNode inputs
                && inputs.Children.TryGetValue(new YamlScalarNode("name"), out YamlNode? name)
                && Scalar(name) == "corpus-capture-cli");

        var with = (YamlMappingNode)cliUpload.Children[new YamlScalarNode("with")];
        string[] paths = ((YamlScalarNode)with.Children[new YamlScalarNode("path")]).Value!
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToArray();
        await Assert.That(paths.Any(path => path.EndsWith("cli.tar", StringComparison.Ordinal))).IsTrue();
        await Assert.That(paths.Any(path => path.EndsWith("cli-install.json", StringComparison.Ordinal))).IsTrue();

        // YamlDotNet is a test-only package: one central pin, and never inside the AOT codec test lock file.
        XDocument props = XDocument.Load(Path.Combine(root, "Directory.Packages.props"));
        XNamespace ns = props.Root!.Name.Namespace;
        int pins = props.Descendants(ns + "PackageVersion")
            .Count(item => (string?)item.Attribute("Include") == "YamlDotNet");
        await Assert.That(pins).IsEqualTo(1);

        using JsonDocument codecLock = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "tests", "Ghcp.CodecTests", "packages.lock.json")));
        bool codecHasYaml = codecLock.RootElement.GetProperty("dependencies")
            .EnumerateObject()
            .Any(target => target.Value.EnumerateObject()
                .Any(package => package.Name.Equals("YamlDotNet", StringComparison.OrdinalIgnoreCase)));
        await Assert.That(codecHasYaml).IsFalse();
    }

    private static YamlMappingNode Mapping(YamlMappingNode node, string key) =>
        (YamlMappingNode)node.Children[new YamlScalarNode(key)];

    private static string Scalar(YamlNode node) => ((YamlScalarNode)node).Value ?? "";

    private static string RepoRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Ghcp.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Repository root not found above the test output.");
    }
}
