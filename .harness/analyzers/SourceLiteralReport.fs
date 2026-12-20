namespace Ghcp.Harness

open System
open System.Collections.Generic
open System.IO
open Microsoft.CodeAnalysis
open Microsoft.CodeAnalysis.CSharp

module SourceLiteralReport =

    let private unionMembers (compilation: CSharpCompilation) =
        let unions = SortedDictionary<string, string array>(StringComparer.Ordinal)
        let rec find (current: INamespaceSymbol) names =
            match names with
            | [] -> Some current
            | name :: remaining ->
                current.GetNamespaceMembers() |> Seq.tryFind (fun ns -> ns.Name = name) |> Option.bind (fun ns -> find ns remaining)
        match find compilation.Assembly.GlobalNamespace [ "Ghcp"; "Kernel"; "Conversation" ] with
        | None -> ()
        | Some namespaceSymbol ->
            for container in namespaceSymbol.GetTypeMembers() do
                let members =
                    container.GetTypeMembers()
                    |> Seq.filter (fun memberType ->
                        memberType.IsRecord && not memberType.IsAbstract &&
                            // The packed stream-event struct declares its typed alternatives as
                            // nested record structs, not descendants of the packed representation.
                            (SymbolEqualityComparer.Default.Equals(memberType.BaseType, container) ||
                             (container.Name = "ConversationStreamEvent" && memberType.TypeKind = TypeKind.Struct)))
                    |> Seq.map (fun memberType -> memberType.Name)
                    |> Seq.sort
                    |> Seq.toArray
                if members.Length > 0 then unions.Add(container.Name, members)
        unions

    let run (plan: ScanPlan) (compiled: CompilationSet) (host: HostInfo) plants =
        let root = plan.ScanRoot
        let rules = SourceRules.read (Path.Combine(plan.RepoRoot, ".harness", "source-literal-rules.json"))
        let productRules, testRules = rules |> Array.partition (fun rule -> rule.Scope <> SourceRules.Tests)
        let trees =
            compiled.Sources
            |> List.groupBy _.Compilation
            |> List.map (fun (compilation, sources) -> compilation, [| for source in sources -> source.File.RelativePath, source.Tree |])
            |> dict
        let scope compilation =
            match trees.TryGetValue compilation with
            | true, scoped -> scoped
            | _ -> [||]
        let project, product, _ = compiled.Projects |> List.find (fun (project, _, _) -> project.RelativePath = "src/Ghcp/Ghcp.csproj")
        let productScope = scope product
        let tests =
            [| for project, compilation, _ in compiled.Projects do
                   if SourceRules.inTests project.RelativePath then yield compilation, scope compilation |]
        let productScan = SourceRules.scan product productScope productRules
        let testScan = SourceRules.scanProjects tests testRules
        let stats (compilation: CSharpCompilation) (trees: (string * SyntaxTree) array) =
            let metrics = compiled.Metrics[compilation]
            {| Compile = metrics.Compile; References = compilation.References |> Seq.length; Analyzers = metrics.Analyzers
               Generators = metrics.Generators; GeneratedTrees = metrics.GeneratedTrees; GeneratorDiagnostics = metrics.GeneratorDiagnostics
               ScopedFiles = trees.Length; ScopedSha256 = SourceRules.scopedDigest trees |}
        let testStats = SortedDictionary<string, _>(StringComparer.Ordinal)
        for compilation, trees in tests do testStats.Add(compilation.AssemblyName, stats compilation trees)
        {| Host = {| Roslyn = {| Path = host.RoslynPath; Version = host.Roslyn |}
                     RoslynCSharp = {| Path = host.RoslynCSharpPath; Version = host.RoslynCSharp |}
                     Fcs = {| Path = host.FcsPath; Version = host.Fcs |}
                     Runtime = host.RuntimeDir |}
           Stats = stats product productScope
           TestProjects = testStats
           Findings = Array.append productScan.Findings testScan.Findings
           Rules = Array.append productScan.Counts testScan.Counts
           Cases = if plants then Plants.run root project product tests rules else [||]
           Unions = unionMembers product |}
