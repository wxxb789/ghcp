using YamlDotNet.RepresentationModel;

namespace Ghcp.HostTests;

public sealed class ReleaseWorkflowTests
{
    private const string HasUi = "hashFiles('ui/package.json') != ''";
    private const string NoUi = "hashFiles('ui/package.json') == ''";
    private const string GateBuild = "dotnet fsi build.fsx gate --group build";
    private const string Tag = "${{ github.ref_name }}";

    private static readonly string[] PushTrigger = ["push"];
    private static readonly string[] TagsKey = ["tags"];
    private static readonly string[] VersionTags = ["v*"];
    private static readonly string[] ContentsOnly = ["contents"];
    private static readonly string[] TelemetryKeys =
    [
        "DOTNET_CLI_TELEMETRY_OPTOUT", "TESTINGPLATFORM_TELEMETRY_OPTOUT",
        "DOTNET_NOLOGO", "DOTNET_SKIP_FIRST_TIME_EXPERIENCE",
    ];
    private static readonly (string Os, string Rid)[] ArmRunners =
        [("ubuntu-24.04-arm", "linux-arm64"), ("windows-11-arm", "win-arm64")];
    private static readonly string[] ReleaseNeeds = ["guards", "tier1", "tier2"];
    private static readonly string[] PackagingNeeds = ["guards", "ui"];

    [Test, Timeout(10_000)]
    public async Task OnlyVersionTagPushesTriggerTheReadOnlyWorkflow(CancellationToken ct)
    {
        YamlMappingNode release = ReadWorkflow("release.yml", ct);
        YamlMappingNode on = Mapping(release, "on");
        await Assert.That(Keys(on)).IsEquivalentTo(PushTrigger);
        YamlMappingNode push = Mapping(on, "push");
        await Assert.That(Keys(push)).IsEquivalentTo(TagsKey);
        await Assert.That(Sequence(push, "tags")).IsEquivalentTo(VersionTags);

        YamlMappingNode permissions = Mapping(release, "permissions");
        await Assert.That(Keys(permissions)).IsEquivalentTo(ContentsOnly);
        await Assert.That(Value(permissions, "contents")).IsEqualTo("read");

        YamlMappingNode env = Mapping(release, "env");
        await Assert.That(Keys(env)).IsEquivalentTo(TelemetryKeys);
        foreach (string key in Keys(env))
        {
            await Assert.That(Value(env, key)).IsEqualTo("1").Because(key);
        }

        YamlMappingNode concurrency = Mapping(release, "concurrency");
        await Assert.That(Value(concurrency, "group")).IsEqualTo("release-${{ github.ref }}");
        await Assert.That(Value(concurrency, "cancel-in-progress")).IsEqualTo("false");
    }

    [Test, Timeout(10_000)]
    public async Task ActionsUseCiCommitPinsAndEachJobInstallsBothSdks(CancellationToken ct)
    {
        YamlMappingNode release = ReadWorkflow("release.yml", ct);
        YamlMappingNode ci = ReadWorkflow("ci.yml", ct);
        var ciPins = Jobs(ci).SelectMany(Steps)
            .Select(step => Value(step, "uses"))
            .ToHashSet(StringComparer.Ordinal);

        // WorkflowGuard also checks the inline version comments, which the YAML model does not retain.
        foreach (YamlMappingNode job in Jobs(release))
        {
            YamlMappingNode[] steps = Steps(job);
            foreach (string action in steps.Where(step => HasKey(step, "uses")).Select(step => Value(step, "uses")))
            {
                int separator = action.IndexOf('@', StringComparison.Ordinal);
                string commit = action[(separator + 1)..];
                await Assert.That(separator > 0 && commit.Length == 40 && commit.All(char.IsAsciiHexDigitLower))
                    .IsTrue().Because(action);
                await Assert.That(ciPins.Contains(action)).IsTrue().Because(action);
            }

            YamlMappingNode setup = Mapping(ActionStep(steps, "actions/setup-dotnet"), "with");
            await Assert.That(Value(setup, "global-json-file")).IsEqualTo("global.json");
            await Assert.That(Value(setup, "dotnet-version")).IsEqualTo("10.0.405");
        }
    }

    [Test, Timeout(10_000)]
    public async Task GuardsRunTheFullGuardGateOnTheTaggedTree(CancellationToken ct)
    {
        YamlMappingNode job = Job(ReadWorkflow("release.yml", ct), "guards");
        await Assert.That(Value(job, "runs-on")).IsEqualTo("ubuntu-latest");
        await Assert.That(Value(job, "timeout-minutes")).IsEqualTo("30");
        YamlMappingNode[] steps = Steps(job);
        YamlMappingNode checkout = ActionStep(steps, "actions/checkout");
        await Assert.That(Value(Mapping(checkout, "with"), "fetch-depth")).IsEqualTo("0");
        YamlMappingNode gate = RunStep(steps, "dotnet fsi build.fsx gate --group guards --json");
        await Assert.That(HasKey(gate, "if")).IsFalse();
        await AssertOrder(steps, checkout, ActionStep(steps, "actions/setup-dotnet"), gate);
    }

    [Test, Timeout(10_000)]
    public async Task DashboardUiBuildAndUploadAreSkippedWithoutAManifest(CancellationToken ct)
    {
        YamlMappingNode job = Job(ReadWorkflow("release.yml", ct), "ui");
        await Assert.That(Value(job, "runs-on")).IsEqualTo("ubuntu-latest");
        await Assert.That(HasKey(job, "if")).IsFalse();
        YamlMappingNode[] steps = Steps(job);
        await Assert.That(IsAction(steps[0], "actions/checkout")).IsTrue();
        await Assert.That(HasKey(steps[0], "if")).IsFalse();
        foreach (YamlMappingNode step in steps.Skip(1))
        {
            await Assert.That(Value(step, "if")).IsEqualTo(HasUi);
        }

        YamlMappingNode upload = ActionStep(steps, "actions/upload-artifact");
        await Assert.That(Value(Mapping(upload, "with"), "name")).IsEqualTo("ui");
        await Assert.That(Value(Mapping(upload, "with"), "path")).IsEqualTo("artifacts/ui/");
        await AssertOrder(steps, steps[0], ActionStep(steps, "actions/setup-node"), ActionStep(steps, "pnpm/action-setup"),
            RunStep(steps, "dotnet fsi build.fsx -- ui"), RunStep(steps, "dotnet fsi build.fsx -- ui-contract --check"), upload);
    }

    [Test, Timeout(10_000)]
    public async Task Tier1MatrixMatchesTheEnabledCiRunners(CancellationToken ct)
    {
        YamlMappingNode tier1 = Job(ReadWorkflow("release.yml", ct), "tier1");
        YamlMappingNode ci = Job(ReadWorkflow("ci.yml", ct), "tier1");
        await Assert.That(Matrix(tier1).SequenceEqual(Matrix(ci))).IsTrue();
        await Assert.That(Value(tier1, "continue-on-error") == "true").IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task Tier1GatesBuildBeforePublishingAndUploadFollowsStagedVerification(CancellationToken ct)
    {
        YamlMappingNode job = Job(ReadWorkflow("release.yml", ct), "tier1");
        await AssertPackagingPipeline(job, gateBuild: true);
    }

    [Test, Timeout(10_000)]
    public async Task Tier2PackagesOnBothArmRunnersButDoesNotBlockRelease(CancellationToken ct)
    {
        YamlMappingNode tier2 = Job(ReadWorkflow("release.yml", ct), "tier2");
        await Assert.That(Matrix(tier2).SequenceEqual(ArmRunners)).IsTrue();
        await Assert.That(Value(tier2, "continue-on-error")).IsEqualTo("true");
        await AssertPackagingPipeline(tier2, gateBuild: false);
    }

    [Test, Timeout(10_000)]
    public async Task ReleaseReverifiesAndPublishesArchivesOnlyAfterGuardsAndTier1Succeed(CancellationToken ct)
    {
        YamlMappingNode workflow = ReadWorkflow("release.yml", ct);
        YamlMappingNode release = Job(workflow, "release");
        await Assert.That(Value(release, "runs-on")).IsEqualTo("ubuntu-latest");
        await Assert.That(Sequence(release, "needs")).IsEquivalentTo(ReleaseNeeds);
        await Assert.That(Value(release, "if"))
            .IsEqualTo("${{ !cancelled() && needs.guards.result == 'success' && needs.tier1.result == 'success' }}");
        YamlMappingNode permissions = Mapping(release, "permissions");
        await Assert.That(Keys(permissions)).IsEquivalentTo(ContentsOnly);
        await Assert.That(Value(permissions, "contents")).IsEqualTo("write");
        await Assert.That(Value(Mapping(release, "env"), "RELEASE_TAG")).IsEqualTo(Tag);

        YamlMappingNode[] steps = Steps(release);
        YamlMappingNode download = ActionStep(steps, "actions/download-artifact");
        YamlMappingNode inputs = Mapping(download, "with");
        await Assert.That(Value(inputs, "pattern")).IsEqualTo("release-*");
        await Assert.That(Value(inputs, "merge-multiple")).IsEqualTo("true");
        await Assert.That(Value(inputs, "path")).IsEqualTo("release-download");

        YamlMappingNode verify = RunContaining(steps, "dotnet fsi build.fsx dependency-guard --binaries");
        string verification = Value(verify, "run");
        await Assert.That(verification.Contains("release-staged/", StringComparison.Ordinal)
            && verification.Contains("unzip ", StringComparison.Ordinal)
            && verification.Contains("tar -xzf ", StringComparison.Ordinal)).IsTrue();
        YamlMappingNode checksums = RunContaining(steps,
            "dotnet fsi build.fsx release-checksums --dir release-download --out release-upload/SHA256SUMS");
        await Assert.That(Value(checksums, "run").Contains(
            "cp -- release-download/*.zip release-download/*.tar.gz release-upload/", StringComparison.Ordinal)).IsTrue();
        YamlMappingNode create = RunStep(steps,
            "gh release create \"$RELEASE_TAG\" release-upload/* --verify-tag --title \"$RELEASE_TAG\" --generate-notes");
        await Assert.That(Value(Mapping(create, "env"), "GH_TOKEN")).IsEqualTo("${{ secrets.GITHUB_TOKEN }}");
        await AssertOrder(steps, ActionStep(steps, "actions/checkout"), ActionStep(steps, "actions/setup-dotnet"),
            download, verify, checksums, create);

        string[] packageCommands =
        [
            "npm publish", "pnpm publish", "yarn publish", "yarn npm publish", "dotnet nuget push",
            "docker push", "docker buildx build", "podman push",
        ];
        foreach (YamlMappingNode job in Jobs(workflow))
        {
            if (!ReferenceEquals(job, release) && HasKey(job, "permissions"))
            {
                YamlMappingNode jobPermissions = Mapping(job, "permissions");
                await Assert.That(Keys(jobPermissions)).IsEquivalentTo(ContentsOnly);
                await Assert.That(Value(jobPermissions, "contents")).IsEqualTo("read");
            }

            foreach (YamlMappingNode step in Steps(job))
            {
                string command = Value(step, "run");
                await Assert.That(packageCommands.Any(package => command.Contains(package, StringComparison.Ordinal))).IsFalse();
                await Assert.That(IsAction(step, "docker/build-push-action")).IsFalse();
                if (!ReferenceEquals(step, create))
                {
                    await Assert.That(command.Contains("gh release create", StringComparison.Ordinal)).IsFalse();
                }
            }
        }
    }

    private static async Task AssertPackagingPipeline(YamlMappingNode job, bool gateBuild)
    {
        await Assert.That(Sequence(job, "needs")).IsEquivalentTo(PackagingNeeds);
        await Assert.That(Value(job, "runs-on")).IsEqualTo("${{ matrix.os }}");
        await Assert.That(Value(job, "timeout-minutes")).IsEqualTo("90");
        await Assert.That(Value(Mapping(job, "strategy"), "fail-fast")).IsEqualTo("false");
        await Assert.That(Value(Mapping(job, "env"), "RELEASE_TAG")).IsEqualTo(Tag);
        YamlMappingNode[] steps = Steps(job);
        YamlMappingNode checkout = ActionStep(steps, "actions/checkout");
        await Assert.That(Value(Mapping(checkout, "with"), "fetch-depth")).IsEqualTo("0");
        YamlMappingNode download = ActionStep(steps, "actions/download-artifact");
        await Assert.That(Value(download, "if")).IsEqualTo(HasUi);
        await Assert.That(Value(Mapping(download, "with"), "name")).IsEqualTo("ui");
        await Assert.That(Value(Mapping(download, "with"), "path")).IsEqualTo("artifacts/ui");

        YamlMappingNode publish = RunStep(steps, "dotnet fsi build.fsx publish");
        if (gateBuild)
        {
            await AssertOrder(steps, download, RunStep(steps, GateBuild), publish);
        }
        else
        {
            await Assert.That(steps.Any(step => Value(step, "run") == GateBuild)).IsFalse();
        }

        YamlMappingNode publishedGuard = RunStep(steps, "dotnet fsi build.fsx dependency-guard --binaries");
        YamlMappingNode smokeUi = RunStep(steps, "dotnet fsi build.fsx smoke --no-publish --require-ui");
        YamlMappingNode smokeNoUi = RunStep(steps, "dotnet fsi build.fsx smoke --no-publish");
        await Assert.That(Value(smokeUi, "if")).IsEqualTo(HasUi);
        await Assert.That(Value(smokeNoUi, "if")).IsEqualTo(NoUi);
        YamlMappingNode package = RunStep(steps, "dotnet fsi build.fsx release-assets --rid ${{ matrix.rid }} --tag \"$RELEASE_TAG\" "
            + "--input artifacts/publish/${{ matrix.rid }} --notices THIRD_PARTY_NOTICES.md --out artifacts/release/${{ matrix.rid }}");
        YamlMappingNode extractZip = RunContaining(steps, "Expand-Archive ");
        YamlMappingNode extractTar = RunContaining(steps, "tar -xzf ");
        await Assert.That(Value(extractZip, "if")).IsEqualTo("startsWith(matrix.rid, 'win-')");
        await Assert.That(Value(extractTar, "if")).IsEqualTo("${{ !startsWith(matrix.rid, 'win-') }}");
        YamlMappingNode stagedGuard = RunStep(steps,
            "dotnet fsi build.fsx dependency-guard --binaries artifacts/release-staged/${{ matrix.rid }}");
        YamlMappingNode upload = ActionStep(steps, "actions/upload-artifact");
        YamlMappingNode inputs = Mapping(upload, "with");
        await Assert.That(Value(inputs, "name")).IsEqualTo("release-${{ matrix.rid }}");
        await Assert.That(Value(inputs, "path")).IsEqualTo("artifacts/release/${{ matrix.rid }}/*");
        await Assert.That(Value(inputs, "if-no-files-found")).IsEqualTo("error");
        await AssertOrder(steps, checkout, ActionStep(steps, "actions/setup-dotnet"), download, publish, publishedGuard,
            smokeUi, smokeNoUi, package, extractZip, extractTar, stagedGuard, upload);
    }

    private static async Task AssertOrder(YamlMappingNode[] steps, params YamlMappingNode[] expected)
    {
        int[] positions = expected.Select(step => Array.IndexOf(steps, step)).ToArray();
        await Assert.That(positions.SequenceEqual(positions.Distinct().Order())).IsTrue()
            .Because($"expected steps in order, got positions {string.Join(", ", positions)}");
    }

    private static (string Os, string Rid)[] Matrix(YamlMappingNode job) =>
        Mappings(Mapping(Mapping(job, "strategy"), "matrix"), "include")
            .Select(entry => (Value(entry, "os"), Value(entry, "rid"))).ToArray();

    private static YamlMappingNode ReadWorkflow(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var stream = new YamlStream();
        using var reader = new StreamReader(Path.Combine(RepoRoot(), ".github", "workflows", path));
        stream.Load(reader);
        return (YamlMappingNode)stream.Documents.Single().RootNode;
    }

    private static YamlMappingNode Job(YamlMappingNode workflow, string id) => Mapping(Mapping(workflow, "jobs"), id);
    private static IEnumerable<YamlMappingNode> Jobs(YamlMappingNode workflow) => Mapping(workflow, "jobs").Children.Values.Cast<YamlMappingNode>();
    private static YamlMappingNode[] Steps(YamlMappingNode job) => Mappings(job, "steps").ToArray();
    private static YamlMappingNode ActionStep(YamlMappingNode[] steps, string action) => steps.Single(step => IsAction(step, action));
    private static bool IsAction(YamlMappingNode step, string action) => Value(step, "uses").StartsWith(action + "@", StringComparison.Ordinal);
    private static YamlMappingNode RunStep(YamlMappingNode[] steps, string command) => steps.Single(step => Value(step, "run") == command);
    private static YamlMappingNode RunContaining(YamlMappingNode[] steps, string command) =>
        steps.Single(step => Value(step, "run").Contains(command, StringComparison.Ordinal));

    private static bool HasKey(YamlMappingNode node, string key) => node.Children.ContainsKey(new YamlScalarNode(key));
    private static string Scalar(YamlNode node) => ((YamlScalarNode)node).Value ?? "";
    private static string Value(YamlMappingNode node, string key) =>
        node.Children.TryGetValue(new YamlScalarNode(key), out YamlNode? child) ? Scalar(child) : "";
    private static string[] Keys(YamlMappingNode node) => node.Children.Keys.Select(Scalar).ToArray();
    private static YamlMappingNode Mapping(YamlMappingNode node, string key) => (YamlMappingNode)node.Children[new YamlScalarNode(key)];
    private static YamlSequenceNode List(YamlMappingNode node, string key) => (YamlSequenceNode)node.Children[new YamlScalarNode(key)];
    private static string[] Sequence(YamlMappingNode node, string key) => List(node, key).Children.Select(Scalar).ToArray();
    private static IEnumerable<YamlMappingNode> Mappings(YamlMappingNode node, string key) => List(node, key).Children.Cast<YamlMappingNode>();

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
