namespace Ghcp.Harness

module Plants =
    open System.Collections.Immutable
    open System.IO
    open System.Text.Json
    open Microsoft.CodeAnalysis
    open Microsoft.CodeAnalysis.CSharp

    type Case = { Name: string; Passed: bool; Detail: string }

    type private ThrowingGenerator() =
        interface ISourceGenerator with
            member _.Initialize _ = ()
            member _.Execute _ = failwith "planted generator failure"

    let check name passed detail = { Name = name; Passed = passed; Detail = detail }

    let run root (project: ProjectPlan) (product: CSharpCompilation) (testBuilds: (CSharpCompilation * (string * SyntaxTree) array) array) rules =
        let runPlants () =
            let options = ProjectCompilation.parseOptions project
            let syntax path (text: string) = path, CSharpSyntaxTree.ParseText(text, options, Path.Combine(root, path))
            let result caseName passed detail = check ("source-literal-guard." + caseName) passed detail
            let only name = rules |> Array.filter (fun (rule: SourceRules.Rule) -> rule.Id = name)
            let plain = product.RemoveAllSyntaxTrees().WithOptions(product.Options.WithOutputKind(OutputKind.DynamicallyLinkedLibrary))

            let inspect rule (trees: (string * SyntaxTree) array) =
                SourceRules.scan (plain.AddSyntaxTrees(trees |> Seq.map snd)) trees (only rule)
            let scan rule trees = (inspect rule trees).Findings

            let matches rule (findings: SourceRules.Finding array) =
                findings |> Array.filter (fun finding -> finding.Rule = rule && not finding.Allowed)
            let plant rule caseName path code predicate =
                let tree = syntax path code
                let audit = scan rule [| tree |]
                result caseName (predicate audit) (sprintf "%d matching findings" (matches rule audit).Length)

            let has rule = matches rule >> Array.isEmpty >> not
            let no rule = matches rule >> Array.isEmpty
            let wire = "src/Ghcp/Features/CopilotChatWire/Plant.cs"
            let protocol = "src/Ghcp/Features/OpenAiChatProtocol/Plant.cs"
            let outside = "src/Ghcp/Hosting/Plant.cs"
            use plantedVersion = JsonDocument.Parse "\"99.0\""
            let behind = ProjectCompilation.roslynBehindFindings [ { project with Properties = project.Properties.Add("MaxSupportedLangVersion", plantedVersion.RootElement) } ]
            let generatorDiagnostics =
                let _, diagnostics =
                    ProjectCompilation.runGenerators plain options ImmutableArray<AdditionalText>.Empty null (GeneratorDriverOptions()) [ ThrowingGenerator() ]
                ProjectCompilation.generatorFailures diagnostics |> Seq.toArray
            let interfaces =
                syntax "src/Ghcp/Kernel/Conversation/Plant.cs"
                    "namespace Ghcp.Kernel.Conversation; public interface IInboundConversationAdapter {} public interface IOutboundConversationWire {}"
            let adapter name slice contract =
                syntax (sprintf "src/Ghcp/Features/%s/%s.cs" slice name)
                    (sprintf "namespace Planted; public class %s : Ghcp.Kernel.Conversation.%s {}" name contract)
            let adapterTrees =
                [| interfaces
                   adapter "OpenAi" "OpenAiChatProtocol" "IInboundConversationAdapter"
                   adapter "Anthropic" "AnthropicMessagesProtocol" "IInboundConversationAdapter"
                   adapter "Responses" "OpenAiResponsesProtocol" "IInboundConversationAdapter"
                   adapter "Chat" "CopilotChatWire" "IOutboundConversationWire"
                   adapter "Messages" "CopilotMessagesWire" "IOutboundConversationWire"
                   adapter "ResponsesWire" "CopilotResponsesWire" "IOutboundConversationWire" |]
            let duplicate = adapter "Duplicate" "CopilotChatWire" "IOutboundConversationWire"
            let repeated = scan "adapter-count" (Array.append adapterTrees [| duplicate |]) |> matches "adapter-count"
            let clean = scan "adapter-count" adapterTrees |> no "adapter-count"
            let tests, testTrees = testBuilds |> Array.find (fun (compilation, _) -> compilation.AssemblyName = "Ghcp.CodecTests")
            let timeoutCases =
                let testsOnly = only "test-timeout"
                let testOptions = (snd testTrees[0]).Options :?> CSharpParseOptions
                let testLibrary = tests.RemoveAllSyntaxTrees().WithOptions(tests.Options.WithOutputKind(OutputKind.DynamicallyLinkedLibrary))
                let testCase name attribute body expected =
                    let path = "tests/Ghcp.CodecTests/TimeoutPlant.cs"
                    let text = "public class TimeoutPlant { [TUnit.Core.Test] " + attribute + " public void F() { " + body + " } }"
                    let tree = CSharpSyntaxTree.ParseText(text, testOptions, Path.Combine(root, path))
                    let compiled = testLibrary.AddSyntaxTrees tree
                    let errors = compiled.GetDiagnostics() |> Seq.filter (fun d -> d.Severity = DiagnosticSeverity.Error) |> Seq.toArray
                    let findings = (SourceRules.scan compiled [| path, tree |] testsOnly).Findings
                    let actual = findings |> Array.map (fun f -> f.Rule, f.Message)
                    let expected = expected |> Array.map (fun kind -> "test-timeout", kind)
                    check ("test-timeout." + name) (errors.Length = 0 && actual = expected)
                        (if errors.Length = 0 then sprintf "%A" actual else errors |> Seq.map string |> String.concat "; ")
                let valid = "[TUnit.Core.Timeout(10_000)]"
                let missing = testCase "planted-missing" "" "" [| "missing" |]
                let over = testCase "planted-over" "[TUnit.Core.Timeout(30_000)]" "" [| "over" |]
                let sleep = testCase "planted-sleep" valid "System.Threading.Thread.Sleep(1); _ = System.Threading.Tasks.Task.Delay(System.TimeSpan.Zero);" [| "sleep"; "sleep" |]
                let exempt = testCase "planted-delay-exempt" valid ("_ = System.Threading.Tasks.Task.Delay(System.TimeSpan.Zero, "
                                  + "System.TimeProvider.System, System.Threading.CancellationToken.None); "
                                  + "_ = System.Threading.Tasks.Task.Delay(System.Threading.Timeout.Infinite, System.Threading.CancellationToken.None);") [||]
                let original = SourceRules.scan tests testTrees testsOnly
                let docsOnly = check "test-timeout.docs-only"
                                   (original.Counts.Length = 1 && original.Counts[0].Files > 0 && (original.Findings |> Array.forall (fun f -> f.Rule <> "empty-scope")))
                                   (sprintf "%d pre-existing scope files, no added test files" testTrees.Length)
                [| missing; over; sleep; exempt; docsOnly
                   result "test-timeout" ([| missing; over; sleep; exempt |] |> Array.forall (fun case -> case.Passed)) "bound TUnit attributes and BCL overloads" |]

            [| yield result "roslyn-behind" (behind |> List.exists (fun finding -> finding.Rule = "SCAN.roslyn-behind"))
                      (behind |> List.map _.Message |> String.concat "; ")
               yield result "generator-failed" (generatorDiagnostics.Length = 1) (sprintf "%d generator warnings" generatorDiagnostics.Length)
               yield result "parse"
                      (let _, tree = syntax outside "class Plant { string Broken => ; }"
                       ProjectCompilation.parseErrors (plain.AddSyntaxTrees tree) |> Seq.isEmpty |> not)
                      "Roslyn diagnosed the planted syntax error"
               yield result "adapter-count" (clean && repeated.Length = 1 && repeated[0].Path = "src/Ghcp/Features/CopilotChatWire")
                      (sprintf "%d findings for one duplicated implementation" repeated.Length)
               yield check "adapter-count.second-adapter" (repeated.Length = 1 && repeated[0].Path = "src/Ghcp/Features/CopilotChatWire") "second adapter in the planted slice"
               yield! timeoutCases
               let exact = inspect "chatwire-max-tokens"
                               [| syntax wire "class WirePlant { string[] F() => [\"max_\\u0074okens\", \"x_max_tokens\", \"MAX_TOKENS\"]; }"
                                  syntax outside "class OutsidePlant { string[] F() => [\"max_tokens\", \"x_max_tokens\", \"MAX_TOKENS\"]; }" |]
               let exactMessages = matches "chatwire-max-tokens" exact.Findings |> Array.map _.Message
               yield result "chatwire-max-tokens" (exactMessages = [| "max_tokens" |] && exact.Counts[0].Witness = 1)
                         (sprintf "ordinal exact findings %A; %d excluded witnesses" exactMessages exact.Counts[0].Witness)
               yield plant "chat-extension-literal" "chat-extension-literal" outside
                         "class Plant { string[] F(int n) => [$\"thinking_b\\u0075dget={n}\", \"x_copilot_cache_control\", \"THINKING_BUDGET\"]; }"
                         (matches "chat-extension-literal" >> Array.map _.Message >> (=) [| "thinking_budget="; "x_copilot_cache_control" |])
               let gpt5 = inspect "gpt5-literal"
                              [| syntax outside "class Plant { string[] F() => [@\"x-gpt-5-y\", \"x-gpt\\u0035-y\", \"x-GPT5-y\", \"x-gpt\\u00ad5-y\"]; }" |]
               let gpt5Messages = matches "gpt5-literal" gpt5.Findings |> Array.map _.Message
               yield result "gpt5-literal" (gpt5Messages = [| "x-gpt-5-y"; "x-gpt5-y" |] && gpt5.Counts[0].Witness = 3)
                         (sprintf "ordinal substring findings %A; %d ordinal-ignore-case witnesses" gpt5Messages gpt5.Counts[0].Witness)
               yield plant "gpt5-literal" "gpt5-identifier" outside "class gpt_5 {}" (has "gpt5-literal")
               yield plant "pending-text" "pending-text" outside
                         "class Plant { string[] F() => [\"\"\"Wait until the Chat and Responses paths exist.\"\"\", \"until the chat and responses paths exist\"]; }"
                         (matches "pending-text" >> Array.map _.Message >> (=) [| "Wait until the Chat and Responses paths exist." |])
               yield plant "removed-symbol" "removed-symbol" outside
                         "namespace Ghcp.Features.GenerativePipeline; class PassthroughDecision { const string NonNativePendingMessage = \"obsolete\"; string F() => NonNativePendingMessage; }"
                         (matches "removed-symbol" >> Array.length >> (=) 2)
               yield plant "issue-path-root" "issue-path-root" protocol
                         "class Plant { void Issue(object[] path) {} void F(string name) { Issue(path: [name]); } }" (has "issue-path-root")
               yield plant "issue-path-root" "issue-path-root.array" protocol
                         "class Plant { void Issue(string[] path) {} void F(string name) { Issue(new[] { name }); } }" (has "issue-path-root")
               yield plant "issue-path-root" "issue-path-root.constant" protocol
                         "class Plant { const string Key = \"x\"; void Issue(object[] path) {} void F() { Issue([Key]); } }" (no "issue-path-root")
               yield plant "issue-path-root" "issue-path-root.appended-path" protocol
                         "class Plant { void Issue(object[] path) {} void F(object[] path, string name) { Issue([.. path, name]); } }" (no "issue-path-root")
               yield plant "chatwire-max-tokens" "comment" wire "// max_tokens\nclass Plant {}" (no "chatwire-max-tokens")
               yield plant "chatwire-max-tokens" "identifier" wire "class Plant { int max_tokens => 0; }" (no "chatwire-max-tokens")
               yield plant "chatwire-max-tokens" "empty-scope" outside "class Plant {}" (has "empty-scope")
               yield plant "chatwire-max-tokens" "empty-witness" wire "class Plant {}" (has "empty-scope")
               yield plant "number-format" "unbound" outside "class Plant { string F() => Missing.Value.ToString(\"R\"); }" (has "unbound")
               for caseName, expression, expected in
                   [ "append", "new System.Text.StringBuilder().Append(d)", "floating-point argument to text sink"
                     "interpolation", "$\"{d}\"", "floating-point interpolation"
                     "concatenation", "\"x\" + d", "floating-point string concatenation"
                     "format", "string.Format(\"{0}\", d)", "floating-point argument to text sink"
                     "convert", "System.Convert.ToString(d)", "floating-point argument to text sink"
                     "receiver", "d.ToString(\"R\")", "floating-point receiver"
                     "nullable", "((double?)d)?.ToString(\"R\") ?? \"none\"", "floating-point receiver"
                     "boxing", "d", "implicit floating-point boxing" ] do
                   let code = sprintf "class Plant { object F(double d) => %s; }" expression
                   let detects = matches "number-format" >> Array.exists (fun finding -> finding.Message = expected)
                   let case = plant "number-format" ("number-format." + caseName) outside code detects
                   yield { case with Name = "number-format." + caseName }
                   if caseName = "append" then yield { case with Name = "source-literal-guard.number-format" } |]
        runPlants ()
