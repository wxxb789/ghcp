# 0002d - Parser rule: analyzer host, scrape meta-guard, security guards on Roslyn and XML, banned regex APIs

Status: Ready (contract r7 approved by Opus 2026-12-19; operator decisions Q1-Q7 of 2026-12-19)
Priority: top. Merges before every other lane.
Prerequisites: 0002c Done (fa6bfe1), 0006 merged (a276373). Branch from main at or after a2763737.

This file is self-contained. "Shared part" below is identical in goals 0002d, 0002e and 0002f; the goal's own
section follows it. Line numbers refer to `a2763737`.

## Shared part (0002d, 0002e, 0002f)

### Owner rules (binding, 2026-12-19, retroactive)

- **Parser rule.** Every guard, checker, validator and verification step is built on a real parser or analyzer:
  - Roslyn for C#, FSharp.Compiler.Service (FCS) for F#, both the copies shipped in the selected SDK;
  - ast-grep for structural patterns in other languages (bash, C, C++);
  - real parsers for JSON, YAML, XML, csproj/props, lock and workflow files;
  - Markdig for Markdown;
  - structured tool output: TRX, `--json`, binlog, SARIF, `git -z`.
  - Mutation evidence is parsed from TRX/JSON, not grepped from logs.
  - String work is allowed only for trivial exact equality or path handling. A regex is allowed only where it
    is clearly simpler and obviously complete, with a comment saying why.
- **Verifiable completion.** Each goal has a self-contained "Done when" that a script can check from commands,
  exit codes and JSON fields, and at least one must-fail check: a command that demonstrably fails on the old
  behaviour (observed on `a2763737` or the goal's base) and passes on the goal's head.

### Why

- 11 of the 13 guards on `main` read their inputs with regex, substring tests or a hand-written lexer or YAML
  reader. `filetype-guard` (`git ls-files -z` paths) and `secrets` (gitleaks exit code) do not.
- Observed bypasses on `a2763737` (author, 2026-12-19; each input passes `main`'s guard):
  1. `egress-guard`: `<PackageReference Include='TUnit' />` in single quotes hides a TUnit project, so a missing
     detector reference passes.
  2. `lockfile-guard` feeds: a second `<add value='https://evil.example/...'/>` in single quotes; a commented-out
     `<packageSources>` block placed before the real one.
  3. `lockfile-guard` IL suppression: `&#73;L2026` (XML entity); `$(_X)` property indirection; lowercase
     `il2026` (Roslyn and ILLink match warning ids case-insensitively).
  4. `trust-guard` `TRUST.allowlist-missing` is satisfied by a comment.
  5. `workflow-guard`: a flow-mapping step `- {uses: actions/checkout@v4}` is not seen as unpinned.
- One false positive (not a bypass): `naming-guard` R6 reads `GhcpEndpointMap.cs` raw, so a comment naming
  `Ghcp.Features.Ghost` demands a `GhostEndpoint.cs`.
- The 762-line C# lexer (`CSharpDeclarations.fs`) and the line-model YAML reader (`WorkflowGuard.fs:40-170`)
  re-implement grammars that Roslyn and YamlDotNet implement completely. The evidence guard proves a test failed
  by pattern-matching TUnit's console layout; TRX records the outcome as data.
- Production parity bug: `EditorVersionResolver.SemverRegex` (`^\d+\.\d+\.\d+$`) accepts Unicode `Nd` digits.
  Observed: `EditorVersionResolver.ExtractVersion("١.٢.٣")` returns `"١.٢.٣"` and `ExtractVersion("１.２.３")`
  returns `"１.２.３"`; ghc-proxy's JS regex accepts ASCII digits only.

### Architecture decisions (all three goals)

1. **Analyzer host (one mechanism; Goal 0007 adopts it).**
   - Every parser-backed guard runs in one child `dotnet fsi` started by the main harness:
     - the main harness runs `dotnet restore <proj> --locked-mode` (honouring the harness `--configfile` option
       and `NuGetAudit` from the environment);
       - the host restores, once per gate invocation and in reference order, every C# project it scans, plus
         `.harness/analyzers/Ghcp.HarnessAnalyzers.fsproj` and `.harness/Ghcp.Harness.fsproj`, before any MSBuild
         evaluation in the gate. That includes `lockfile-guard`'s evaluated check and `scrape-guard`'s FCS options
         query;
       - the CI `guards` job therefore needs no restore step. It has network, and `NuGetAudit` stays on there;
       - a non-zero restore exit is `SCAN.restore`, reported with the project path and exit code. The NuGet error
         text is displayed, never parsed;
     - then it runs
       `dotnet msbuild <proj> -nologo -nr:false -t:ResolveReferences;FindReferenceAssembliesForReferences;GenerateGlobalUsings;GenerateMSBuildEditorConfigFile -getItem:Compile,ReferencePathWithRefAssemblies,Analyzer,EditorConfigFiles -getProperty:DefineConstants,LangVersion,MaxSupportedLangVersion,Features,InterceptorsPreviewNamespaces,Nullable,AllowUnsafeBlocks,TreatWarningsAsErrors,WarningsAsErrors,NoWarn,RoslynTargetsPath,NETCoreSdkVersion -p:BuildProjectReferences=false`,
       and reads the JSON it prints with STJ. Every `ReferencePathWithRefAssemblies` item whose
       `ReferenceSourceTarget` is `ProjectReference` is dropped from the metadata references and replaced by a
       `CompilationReference` to the in-memory compilation of its `MSBuildSourceProjectFile` (decision 2). An item of
       that kind with no scanned compilation is `SCAN.host`. The host never writes under `bin/` or `obj/` except
       restore and MSBuild-generated files (`GlobalUsings.g.cs`, editorconfig);
     - it writes a loader `.fsx` into a fresh OS temp dir that `#r`s
       `<RoslynTargetsPath>/bincore/Microsoft.CodeAnalysis.dll` and `.../Microsoft.CodeAnalysis.CSharp.dll` by
       absolute path (emitted as F# string literals through `JsonSerializer.Serialize`), `#r "FSharp.Compiler.Service"`
       (resolved by `dotnet fsi` to `<sdk>/FSharp/FSharp.Compiler.Service.dll`), the absolute paths of the
       third-party parser assemblies (below), and `#load`s the sources under `.harness/analyzers/`;
     - it runs `dotnet fsi <loader> <repo> <msbuild.json> <rules.json> <out.json>` with
       `WorkingDirectory = <repo root>`, so `global.json` selects the same SDK as the MSBuild query;
     - generators run through `CSharpGeneratorDriver`, each analyzer directory in its own `AssemblyLoadContext`.
   - **SDK identity check.** The child writes into `out.json` the loaded `Microsoft.CodeAnalysis`,
     `Microsoft.CodeAnalysis.CSharp` and FCS assembly paths and versions and `RuntimeEnvironment.GetRuntimeDirectory()`.
     The host fails with `SCAN.sdk-mismatch` unless the FCS path is `<sdk>/FSharp/FSharp.Compiler.Service.dll` and
     both Roslyn paths are `<sdk>/Roslyn/bincore/...`, where `<sdk>` is the parent of the reported
     `RoslynTargetsPath` and its directory name equals `NETCoreSdkVersion`. Paths are compared after
     `Path.GetFullPath`, case-insensitively on Windows and macOS.
   - Neither Roslyn nor FCS is a package. There is no NuGet scan tool, no `.harness/Scan/` project, no
     `MSBuild.StructuredLogger` binlog compile-input reader and no `dotnet build` for scanning.
   - Compile check: `.harness/analyzers/Ghcp.HarnessAnalyzers.fsproj` (`net11.0`, not shipped, not in
     `Ghcp.slnx`) references Roslyn, FCS and FSharp.Core by `HintPath` into the SDK (`$(RoslynTargetsPath)/bincore/...`,
     `$(MSBuildExtensionsPath)/FSharp/...`, `Private=false`) with `DisableImplicitFSharpCoreReference=true`.
     `harness-compile` builds it beside `Ghcp.Harness.fsproj`, and its drift check compares the project's `Compile`
     items with the loader's `#load` list.
   - `.harness/ParsedText.fs` is compiled by both projects: `Ghcp.Harness.fsproj` (`net10.0`, LangVersion 10,
     FSharp.Core 10.1.404) and `Ghcp.HarnessAnalyzers.fsproj` (`net11.0`, SDK FSharp.Core), where it is a linked
     `Compile` item `../ParsedText.fs`. The loader `#load` drift check treats that one path as expected. The file
     uses no API newer than net10.0 and no language feature newer than F# 10; `harness-compile` builds it under
     both and fails on either error.
   - Third-party parsers are `PackageReference`s of that project, with central versions, a committed
     `packages.lock.json` and one aot-and-dependencies row each: Markdig (0002d), YamlDotNet,
     MSBuild.StructuredLogger and Microsoft.Extensions.Configuration.Ini (0002f). The loader `#r`s their absolute
     paths from that project's `obj/project.assets.json`, read with STJ.
   - `build.fsx`, `.harness/All.fsx` and `Ghcp.Harness.fsproj` stay free of Roslyn, FCS and every package
     (`fsion`'s daemon compiler is not the SDK's).
   - Output: `{schema:1, findings:[{rule,path,line,message}], host:{roslyn,roslynPath,fcs,fcsPath,sdk,runtimeDir}}`,
     mapped 1:1 by `GuardRegistry`. A non-zero child exit or a missing `out.json` is `SCAN.host`.
   - Goal 0007 rebases onto this host and adds its `source-literal-guard` rules as files in `.harness/analyzers/`;
     its host-level ids (`source-literal-guard.host/sdk-mismatch/roslyn-behind/parse/unbound/generator-failed`)
     become the `SCAN.*` ids below. That edit belongs to 0007's rebase.
2. **Fail-closed rules (every C# scan).**
   - `SCAN.compilation-error`: any error, or any generator diagnostic at warning or above, in a scanned
     compilation. The project's `TreatWarningsAsErrors` and `WarningsAsErrors` are applied.
   - `SCAN.inactive-code`: any `DisabledTextTrivia` in `src`, `tools`, `tests` or `bench` (0 `#if` there today).
   - `SCAN.roslyn-behind`: `LanguageVersionFacts.MapSpecifiedToEffectiveVersion(Latest)` is below the MSBuild
     `MaxSupportedLangVersion`.
   - Projects are scanned in reference order; a `ProjectReference` becomes a `CompilationReference` to the
     in-memory compilation of the referenced project, so no build is needed.
   - A fixture file compiles with the options of the real project that owns the same repo-relative path
     (`src/Ghcp/**` uses `Ghcp`, `tests/Ghcp.HostTests/**` uses `Ghcp.HostTests`, and so on). A fixture path with
     no owning project is `SCAN.fixture-owner`.
3. **One lexical rule for parser output (Goal 0007 uses the same rule).**
   - Parsed leaves are typed `ParsedText`, a single-case struct DU with a private constructor. `ParsedText` lives in
     `.harness/ParsedText.fs`. It is BCL-only, compiled into `Ghcp.Harness.fsproj` and `#load`ed by both `All.fsx`
     and the analyzer loader. It is the single definition, and `SCRAPE.unchecked-file` covers it. `SecretValue` and
     `RuleText` live in the same file.
   - Producers: `JsonElement.GetString`, `SyntaxToken.ValueText`, Markdig `LiteralInline.Content`, YamlDotNet scalar
     `Value`, `XAttribute`/`XElement` `Value`, `Uri` components, `SseItem<string>.Data`, `HttpResponseHeaders`
     values, and `LineText.lines` over a `ProcCapture`.
   - Each producer is one named factory binding in `.harness/ParsedText.fs`, or for package-typed parameters in
     `.harness/analyzers/ParsedTextProducers.fs`: `ParsedText.ofJsonString`, `ofXmlValue`, `ofUriComponent`,
     `ofSseData`, `ofHeaderValue`, `ofCapturedLine` (BCL file); `ofSyntaxValueText`, `ofMarkdigLiteral` (analyzer
     file, 0002d); `ofYamlScalar` (analyzer file, planned for 0002f, when YamlDotNet arrives). Each takes the parser's own typed value (`JsonElement`, `SyntaxToken`,
     `LiteralInline`, `YamlScalarNode`, `XAttribute`/`XElement`, `Uri` + `UriComponents`, `SseItem<string>`,
     `HttpResponseHeaders` + header name, `ProcCapture` line). None takes a `string`. Factories whose parameter types
     live in a package (Roslyn and Markdig in 0002d; YamlDotNet in 0002f) are declared in the analyzer-only companion file
     `.harness/analyzers/ParsedTextProducers.fs`, which calls the private constructor through the one
     binding `ParsedText.Unsafe.wrap`; that binding is itself a primitive
     whose `callers` list is exactly the package factories: `ofSyntaxValueText` and `ofMarkdigLiteral` at 0002d;
     `ofYamlScalar` is added in 0002f through the planned file's `addCallers`.
   - `SecretValue` and `RuleText` have the same form: `RuleText.ofRuleTable` takes typed rule-table records, and
     `SecretValue.ofPlantedFixture` is a single binding.
   - The factories are entries in `parser-primitives.json` with `kind:"producer"` and a `callers` list
     (`SCRAPE.primitive-caller`). Their bodies obey `SCRAPE.primitive-body`.
   - Planted self-test `scrape.parsedtext-mint`: a guard binding calls a factory it is not listed for, or constructs
     `ParsedText` from a `string` through any path (including `ParsedText.Unsafe.wrap`). It must report
     `SCRAPE.primitive-caller` or `SCRAPE.use`.
   - No second definition exists.
   - `ParsedText.equals`/`startsWith`/`contains`/`tokens` are the only lexical operations allowed on parser output,
     and they take a typed second argument: a rule-table value (`RuleText`, constructed only from the typed rule
     tables under `.harness/analyzers/Rules*.fs` and `.harness/*-rules.json`) or a `SecretValue` (constructed only by
     the smoke fixture that plants the secret, and by its derived forms: UTF-8 Base64 and `user:password`
     userinfo). Goal 0007's `parsers-only` self-test is subsumed by `scrape-guard` when 0007 rebases.
4. **Primitives are not waivers (operator Q7, 2026-12-19).** The allowed string work is a closed, typed
   **primitive list**, `.harness/parser-primitives.json` (STJ):
   `{schema:1, primitives:[{binding, signature, callers:[...], kind:"exact"|"path"|"producer", delimiters?, reason, decision, mustFail}]}`.
   - Every primitive is one fully qualified binding (no `*`). Its signature takes a nominal input type that only
     its producer can construct: `ProcCapture` (from `Proc.run*`), `ParsedText`, `SecretValue`, `RepoPath`
     (from `Repo.enumerate*`), `HarnessListFile`, `GitZOutput`.
   - Seed list (each with a row in harness-and-ci.md `#parser-rule`; `HarnessList.read` reads one exact entry per
     line, see the list-format rule below): `PathText.isUnder`, `PathText.segments`,
     `PathText.relative`, `LineText.lines`, `LineText.single`, `HarnessList.read`, `GitZ.records`,
     `MsBuildList.items`, `GoalStatus.firstWord`, `SquashTitle.parse`, `Identifier.words`, `Identifier.hasSuffix`,
     `Display.truncate`, `Cli.splitList`, `Repo.lineCount`,
     `ParsedText.equals`, `ParsedText.startsWith`, `ParsedText.contains`, `ParsedText.tokens` (19).
   - Reflection loading is an API exception, not string work, and is not a primitive: section C names the child
     binding that loads analyzer directories (`ProjectCompilation.loadAnalyzerDirectory`) and the loader-writing
     binding (`AnalyzerHost.writeLoader`).
   - **Design-doc row.** Each primitive has exactly one row in harness-and-ci.md `#parser-rule` (its `decision`
     anchor) stating why it is trivially complete: the grammar it handles, and why ordinal exact equality or path
     algebra covers that grammar with no interpretation step.
   - **Body rule (`SCRAPE.primitive-body`, FCS typed tree; Roslyn for any C# primitive).** A primitive's body may
     use only ordinal exact equality (`=`/`<>`, `String.Equals` ordinal, `ParsedText.equals`), `.Length`,
     `System.IO.Path.*`, BCL parsers (`Version`/`Int32`/`Guid`/... `TryParse`, `Convert.FromHexString`,
     `JsonNamingPolicy.SnakeCaseLower.ConvertName`, `System.Reflection.Metadata.TypeName.TryParse`) and split on a
     single fixed delimiter **only** where every resulting piece is compared by exact equality or handed to a BCL
     parser or `Path.*`. Any `System.Text.RegularExpressions` use, `Contains`, `IndexOf*`, `LastIndexOf*`,
     `StartsWith`/`EndsWith` on a free string, `Substring`/slicing, `get_Chars`, char iteration, or a split whose
     pieces are interpreted (indexed by position and re-split, trimmed, prefix-tested, or concatenated back) is a
     finding. `ParsedText.startsWith`/`contains`/`tokens` are the only exceptions, because their second argument is a
     typed rule-table value and they are the lexical rule of decision 3. No primitive is exempt from this rule.
   - A primitive may also return the **count** of pieces of a single-delimiter split, and `Array.truncate`/
     `List.truncate` of a `string[]` or `string list` (whole elements, never characters or bytes).
   - **Closed multi-delimiter form.** A primitive of `kind:"exact"` may split with
     `String.Split(char[], StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries)` or
     `String.Split(string[], options)`, where the array is a literal of fixed characters or strings recorded in the
     primitive's `parser-primitives.json` entry as `delimiters`. `SCRAPE.primitive-body` checks the literal array
     against that field (a non-literal or differing array is a finding). `TrimEntries` trims only
     `Char.IsWhiteSpace`, which is the grammar's own separator; it is not interpretation. The pieces are consumed
     as in the single-delimiter case.
   - **Path separator conversion.** A `kind:"path"` primitive may additionally `String.Join('/', pieces)` the pieces
     of a split on `Path.DirectorySeparatorChar` / `Path.AltDirectorySeparatorChar`. That is separator conversion,
     not interpretation.
   - **The seed list is defined to fit the body rule exactly** (self-test `scrape.primitive-body-seed` runs
     `SCRAPE.primitive-body` over the seed list and expects 0 findings):
     - `MsBuildList.items` = `Split([|';'; ','; ' '; '\t'; '\r'; '\n'|], RemoveEmptyEntries ||| TrimEntries)`,
       `delimiters` recorded. This is MSBuild's item-list grammar; each piece is consumed by `ILWarningIds`
       membership or `Int32.TryParse`. MSBuild keeps element whitespace in raw and evaluated values (a multi-line
       `NoWarn` evaluates to `"  1701;1702;\n  IL2026\n"`, observed 2026-12-19), so the whitespace delimiters are required.
     - `LineText.lines` = `text.Split([|"\r\n"; "\n"|], StringSplitOptions.None)`, `delimiters` recorded, with a
       trailing empty piece dropped by `String.IsNullOrEmpty`. Windows processes write `\r\n`. `LineText.single` =
       `LineText.lines`, which must yield exactly one piece, otherwise an error. Self-test `linetext.crlf`.
     - `PathText.relative` = `Path.GetRelativePath(root, p)` split on both separator characters, then joined with
       `/`; `PathText.segments` = pieces of a `'/'` split of a repo path. Self-test `pathtext.windows-separator`.
     - `Identifier.words` = `JsonNamingPolicy.SnakeCaseLower.ConvertName` then pieces of a `'_'` split, consumed by
       exact equality (observed: `AccessTokens` -> `access_tokens`, `HTTPClientUtils` -> `http_client_utils`);
       `Identifier.hasSuffix` = the last piece compared exactly.
     - `Repo.lineCount` = count of pieces of `File.ReadAllText(p).Split('\n')`, minus one when the last piece is
       empty (`String.IsNullOrEmpty`).
     - `SquashTitle.parse` = split on `' '`; piece 0 is in the closed set
       `{feat:, fix:, docs:, chore:, refactor:, test:, perf:}` (AGENTS.md title has no scope; `main`'s first-parent
       history uses only `feat:`, `fix:`, `docs:`, `chore:`); piece 1 = `Goal`; piece 2 is in the set of goal ids
       at the evidence base, where goal ids are piece 0 of `Path.GetFileNameWithoutExtension(f).Split('-')` for each
       `goals/*.md`, compared exactly. `0002d-1` is not in that set, so it is rejected. No per-character check;
       `(#N)` is not inspected.
     - `GoalStatus.firstWord` = piece 0 of the `Status:` paragraph text split on `' '`. The `(;,.` punctuation strip
       in harness-and-ci.md "Goal lifecycle" is deleted; `Done,` is then not `Done` and fails closed as a lifecycle
       mismatch (no goal file or design.md row on `a2763737` has punctuation after its first status word).
     - `HarnessList.read` = pieces of a `'\n'` split, each consumed by exact equality or a BCL parser; comment
       lines per the list-format rule.
     - `Display.truncate` = `Array.truncate n` over `LineText.lines`; smoke details stop truncating bytes.
     - `GhExpression.spans` and `SecretLeak.absent` are **not** primitives. Both checks become
       `ParsedText.contains` over parser leaves (decision 3): `WF.run-expression` and the smoke leak check (0002f).
   - **New primitive = reviewed allowlist entry.** The base's `parser-primitives.json` is the reviewed allowlist.
     0002d also commits `.harness/parser-primitives-planned.json`:
     `{schema:1, planned:[{binding, goal:"0002e"|"0002f", addCallers?:[...], delimiters?:[...]}]}`; it lists at least
     `{binding:"ParsedText.ofYamlScalar", goal:"0002f"}` and
     `{binding:"ParsedText.Unsafe.wrap", goal:"0002f", addCallers:["ParsedText.ofYamlScalar"]}`. It is
     reviewed with 0002d. The implementer lists every primitive that 0002e and 0002f scope needs (for example
     `GitZ.records` consumers or JSON list readers); the 0002d Opus review approves that list.
     - `SCRAPE.primitive-new`: a binding absent from the base's `parser-primitives.json` is a finding unless it is in
       the base's `planned` list, has its doc row, and has a `mustFail` case present as a case name in the `self-test --json` output
       (a planted input that the primitive's consumer must reject, run red with the primitive mutated). A planned
       entry is removed when its primitive lands. A widen-only planned entry (`addCallers`/`delimiters` on an
       existing binding) is removed in the PR that applies the change.
     - `SCRAPE.primitive-planned`: the planned file grows, or keeps an entry whose goal is `Done`.
     - `SCRAPE.primitive-widened`: for a binding present at the base, any of the following differs from the base's
       `parser-primitives.json` entry: its `callers` list gains an entry; its `delimiters` array changes; its
       `signature` changes; its `kind` changes. The exception is a `planned` entry in the base's planned file that
       names the change (`addCallers`, `delimiters`). Shrinking `callers` is always allowed. The 0002d PR has no
       base file, so it is exempt, as for `SCRAPE.waiver-new`. Self-test `scrape.primitive-widened-callers`: the
       base's `ParsedText.Unsafe.wrap` entry lists the two factories, the head adds `TrustRules.scan`, and the result
       must be `SCRAPE.primitive-widened`.
     - **First-class references count as calls.** `SCRAPE.primitive-caller` treats any typed-tree `Value` reference
       to a primitive as a use: `List.map ParsedText.Unsafe.wrap`, `let w = ParsedText.Unsafe.wrap`, partial
       application, or a lambda capturing it. `SCRAPE.primitive-body` also fails a primitive whose body returns a
       function value whose type contains a primitive's parameter or result type (so a listed factory cannot hand
       out `string -> ParsedText`). The binding's own declared curried parameters (outer `Lambda` nodes in FCS) are
       excluded; only a returned closure counts. Self-test `scrape.parsedtext-mint-function-value`.
     - `SCRAPE.primitive-removed-doc`: a doc row without a primitive.
   - Cap: the base's primitive count plus the base's planned entries (never a fixed number). At 0002d: 19 seed
     entries of kind `exact`/`path`, plus 11 of kind `producer` (8 `ParsedText` factories, `ParsedText.Unsafe.wrap`,
     `RuleText.ofRuleTable`, `SecretValue.ofPlantedFixture`), for 30 primitives total.
   - **List-format rule (Q7).** A `.harness/*.txt` list may hold only one exact entry per non-comment line
     (`dotnet10-sdk.txt`, `evidence-frozen.txt`). A list that needs more than one field or a pattern per line moves
     to JSON, never a smarter reader: `loc-ratchet.txt` (path + count) -> `.harness/loc-ratchet.json`
     `{schema:1, files:{"<path>": <lines>}}`; `slice-dependencies.txt` (`A -> B`, `*` patterns) ->
     `.harness/slice-dependencies.json` `{schema:1, edges:[{consumer, dependency, match:"exact"|"prefix"|"suffix"}]}`;
     `evidence-legacy.txt` (`<file> # note`) -> `.harness/evidence-legacy.json`; `ast-grep.txt` is born as
     `.harness/ast-grep.json`. Comment lines and historical bases:
     - `.harness/*.txt` lists hold no comment lines. 0002d deletes the header line of `evidence-frozen.txt` (and of
       the fixture `fixtures/evidence-guard/fail-lifecycle-0001-missing/.harness/evidence-frozen.txt`); its text
       moves to the `HarnessList.read` design row.
     - At a base that still has it, a piece ordinal-equal to the one recorded header
       `# Frozen goal stems, read at the merge base (Goal 0002c).` is dropped. That closed set has 1 entry (the only
       header in the file's history on `a2763737`), held in `HarnessList.historicalHeaders`.
     - At a base without `evidence-legacy.json`, the legacy baseline is the exact name set committed in
       `EvidenceLifecycle.legacyBaseline`: the six `a2763737` entries `0001-walking-skeleton.md`,
       `0002-harness-completion.md`, `0002b-test-egress-guard.md`, `0003-github-auth-token-lifecycle.md`,
       `0019-m365-broker-chain-winrt.md`, `m365-auth-aot-spike.md`, recorded by probe from
       `git show a2763737:.harness/evidence-legacy.txt` in the 0002f evidence. It is never re-parsed.
     - Same for `loc-ratchet.txt` and `slice-dependencies.txt`: their readers read only the head (no historical
       base), so they switch to JSON with no dual reader.
     - `SCRAPE.list-format` (in `scrape-guard`) validates each piece with its list's validator instead of scanning
       characters: `dotnet10-sdk.txt`: `Version.TryParse` and `v.ToString() = piece`; `evidence-frozen.txt`:
       `goals/<piece>.md` exists. Any other `.harness/*.txt` file is a finding. Until 0002f moves the three lists,
       `loc-ratchet.txt`, `slice-dependencies.txt` and `evidence-legacy.txt` are listed in `scrape-waivers.json` as
       `{kind:"temporary", channel:"list-format", file, until:"0002f", reason, decision}` (`SCRAPE.waiver-reason`
       applies). For `channel:"list-format"`: `waiver-stale` = the file no longer exists; `waiver-new` = a file not
       waived at the base; `waiver-grew`/`waiver-slack` do not apply; `waiver-until`/`waiver-expired` apply as for
       every entry.
5. **Temporary waivers are ratcheted against the base.**
   - Schema: `.harness/scrape-waivers.json` = `{schema:1, waivers:[{module, kind:"temporary", until:"<goal id>", reason, decision, uses:{"<api>": <count>}}]}`
     plus, for the one product-test RS0030 suppression, `{kind:"temporary", channel:"rs0030", member:"<FQN>", until, reason, decision}`.
   - `uses` is the exact per-API count of banned uses in that module at the 0002d head, recorded by
     `dotnet fsi build.fsx scrape-guard --baseline` and committed.
   - Rules, all read against the evidence base (`GHCP_EVIDENCE_BASE` / merge-base;
     `git show <base>:.harness/scrape-waivers.json`):
     - `SCRAPE.waiver-grew`: a module's banned-use count for an API exceeds its `uses` entry. Counts only fall; a
       PR that removes uses lowers the entry in the same PR.
     - `SCRAPE.waiver-new`: a temporary entry, module or API absent at the base. The only exception is the 0002d
       PR, whose base has no waiver file.
     - `SCRAPE.waiver-until`: `until` differs from the base value, or names no existing `goals/<id>-*.md`.
     - `SCRAPE.waiver-expired`: the `until` goal's file `Status:` first word is `Done`, checked on the head. The
       PR that marks a goal Done therefore fails while any of its waivers remain.
     - `SCRAPE.waiver-stale`: an entry whose module has 0 banned uses (delete it).
     - `SCRAPE.waiver-slack`: a `uses` entry above the module's real count for that API, or an API entry with count
       0. `scrape-guard --baseline` lowers counts and never raises them; it fails if a count would rise.
   - No cut line retargets an `until`. A part that does not fit is not merged; its goal stays open and its
     waivers do not expire.
   - Schedule: until `"0002e"`: `EvidenceGuard`, `EvidenceLog`, `EvidenceLifecycle`, `DotNet`, `TestEgress`,
     `AotTests`, `SelfTestEvidence`. Until `"0002f"`: `NamingGuard`, `SliceDepsGuard`, `CSharpDeclarations`,
     `WorkflowGuard`, `HarnessCompile`, `Publish`, `Smoke`, `SmokeSupport`, `SmokeChat`, `LocGuard`, `Repo`,
     `Output`, `SelfTest`, `FileTypeGuard`, `Cli`, `BenchReport`, `BenchMacro`, `BenchMicro`, `MsBuild`, `Proc`,
     the `.npmrc` half of `LockfileGuard` (binding-level entry), the three `list-format` entries
     (`loc-ratchet.txt`, `slice-dependencies.txt`, `evidence-legacy.txt`), and the RS0030 entry for
     `Ghcp.CodecTests.Platform.WinRtAbiTests.ReadInterop`.
   - **Zero by the end of 0002f:** after 0002f `.harness/scrape-waivers.json` has 0 entries of any kind and the
     repo has 0 RS0030 suppressions anywhere.
6. **In-flight lanes after 0002d.** 0005b (`DeprecatedFieldGuard.fs`, `MockCaptures.fs`, `SelfTestBench.fs`, edits
   to `SelfTest.fs`/`Gate.fs`), 0019a (`DependencyGuard.fs` binary half) and 0008 rebase onto 0002d. Their new
   harness code passes `scrape-guard` with no new waiver and no grown count (`SCRAPE.waiver-new`/`-grew`). 0019a's
   binary half reads PE import and export tables with `System.Reflection.PortableExecutable` (operator Q6); a
   byte search remains only where an image has no metadata, as a primitive with a written reason.

## 0002d goal

### Intended advance

The security-relevant guards (trust, platform, secret-log, dependency source half, lockfile, egress) read C# with
the SDK's Roslyn and MSBuild/NuGet files with `XDocument` plus MSBuild evaluation, so the seven observed bypasses
close. A meta-guard on the FCS typed tree stops new scraping in harness F#, and an in-build analyzer stops regex in
C#. Every module not yet migrated is frozen by a per-use count that can only fall.

### Starting point (`a2763737`)

- 12 guards in `GuardRegistry.names` plus `secrets` (13); `self-test` runs each guard's `fixtures/<guard>/{pass,fail-*}`
  and the evidence, scanner, harness-compile and bench cases. `self-test` has no `--json` output.
- `CSharpDeclarations.codeOnly`/`stringLiterals`/`scanFile` feed six guards; after 0002d only naming and
  slice-deps use them, under a temporary waiver.
- `SelfTest.fs` is 797 lines, `SelfTestEvidence.fs` 551: new self-test code goes in new files.
- Production regex: 10 `[GeneratedRegex]` members in 7 files: `EditorVersionResolver.PkgverRegex`,
  `EditorVersionResolver.SemverRegex` (`src/Ghcp/Features/CopilotRequestHeaders/`); `AccountRoutingName.Pattern`,
  `DnsHostname.DigitsOnly`, `DnsHostname.HexNumber`, `DnsHostname.Label`, `IntegerArguments.DigitsOnly`,
  `M365EndpointSchema.TrailingSlashes` (`src/Ghcp/Features/GhcpConfiguration/`); `GitHubAccountName.Pattern`,
  `GitHubTokenCodec.Base64Pattern` (`src/Ghcp/Features/GitHubTokenStore/`). Test regex:
  `UpstreamTrustWiringTests.cs:69,71`, `WinRtAbiTests.cs:83,85,87`.
- `dotnet msbuild src/Ghcp/Ghcp.csproj -getProperty:NoWarn` returns `1701;1702;IL2121` after restore and
  `1701;1702` unrestored (observed 2026-12-19). The SDK injects `IL2121`
  (`Microsoft.NET.ILLink.targets`, condition `'$(_TrimmerShowRedundantSuppressions)' != 'true' And '$(PublishTrimmed)' == 'true'`).
- Last green `main` CI run: `50319203918` (head `a2763737`).

### Scope

#### A. Analyzer host (decisions 1 and 2)

- `.harness/AnalyzerHost.fs` (main harness: restore, MSBuild query, loader generation, child start, `out.json` read)
  and `.harness/analyzers/` (child side): `HostMain.fs`, `ProjectCompilation.fs` (MSBuild JSON to
  `CSharpCompilation` + generators, reference order), `FixtureCompilation.fs`, `FindingJson.fs` (with `.harness/ParsedText.fs` `#load`ed),
  and one rules file per guard: `TrustRules.fs`, `PlatformRules.fs`, `SecretLogRules.fs`, `DependencyRules.fs`,
  `ScrapeRules.fs`, `BannedRules.fs`.
- `SCAN.host`, `SCAN.restore`, `SCAN.sdk-mismatch`, `SCAN.compilation-error`, `SCAN.inactive-code`, `SCAN.roslyn-behind` and
  `SCAN.fixture-owner` run on every C# scan, reported under the guard that scanned.
- `gate --group guards` builds nothing (`-p:BuildProjectReferences=false`); the host restores both harness fsproj
  files and every evaluated project first (decision 1). The CI `guards` job gains no restore step.
- New command `dotnet fsi build.fsx scan-host --json <path>`: host restore + MSBuild query + child load + `SCAN.*`
  on `src/Ghcp`, writing `{schema:1, rid, host:{roslyn,roslynPath,fcs,fcsPath,sdk,runtimeDir}, findings:[...]}`.
  Each tier-1 matrix job (win-x64, linux-x64, osx-arm64) gains one step,
  `dotnet fsi build.fsx scan-host --json artifacts/scan-host/<rid>.json`, uploaded as artifact `scan-host-<rid>`.

#### B. Security guards: same rule ids, same fixtures, real parsers

Each existing `fail-*` fixture still produces its rule id and each `pass` tree still passes. A fixture may be
edited only to make it compile (`SCAN.compilation-error`); its planted violation stays, and the evidence lists
every edited fixture with a diff.

- **`trust-guard`** (Roslyn semantic model):
  - `TRUST.banned-store-access`: `IObjectCreationOperation` of `X509Store`; invocations of
    `X509Store.Open/Add/AddRange/Remove/RemoveRange`; assignments to `X509ChainPolicy` members
    (`ISimpleAssignmentOperation`, `ICoalesceAssignmentOperation`) and to
    `SslClientAuthenticationOptions.CertificateChainPolicy`. The read-only snapshot file is excluded.
  - `TRUST.banned-certificate-context`, `TRUST.banned-verification-flags`, `TRUST.macos-key-storage`: symbol
    references.
  - `TRUST.snapshot-allowlist`: in the snapshot file, every statement that references an `X509Store` or
    `OpenFlags` symbol or a local named `store` is `SyntaxFactory.AreEquivalent` to one of the three parsed
    template statements.
  - `TRUST.unicode-escape`: any identifier or keyword token whose `Text != ValueText`.
  - `TRUST.shadow-trust-type`: declared types named `OpenFlags`/`X509Store`/`StoreName`/`StoreLocation`;
    extension methods named `Open`.
  - `TRUST.remote-callback-allowlist`, `TRUST.handler-factory-allowlist`: references to
    `RemoteCertificateValidationCallback`; creation of `SocketsHttpHandler`/`HttpClientHandler`; any
    `AddHttpClient` overload.
  - `TRUST.allowlist-missing`: the allowlisted file contains a code reference to the symbol. A comment no longer
    satisfies it (bypass 4).
  - **New** `TRUST.banned-name-literal`: a string literal or interpolated-text `Token.ValueText` containing a
    banned trust type or member name (`X509Store`, `SslStreamCertificateContext`, `X509VerificationFlags`,
    `RemoteCertificateValidationCallback`, `ServerCertificateCustomValidationCallback`,
    `DangerousAcceptAnyServerCertificateValidator`, `PersistKeySet`, `MachineKeySet`), compared with
    `ParsedText.contains` against the rule table. This keeps the 0004c reflection-by-name coverage
    (`TrustGuard.fs:66-75`); comment matches are dropped, with a decision-log line in harness-and-ci.md citing
    0004c.
  - **New** `TRUST.create-client-constant`: every `IHttpClientFactory.CreateClient(string)` argument outside tests
    is a `const` field of `CopilotHttpClientSetup` (`IFieldReferenceOperation`, `IsConst`). It replaces the regex in
    `UpstreamTrustWiringTests.ScanClientNames`; the test keeps its reflection half.
- **`platform-guard`** (semantic model):
  - `R9.os-check-outside-platform`: any reference to a `System.OperatingSystem` member whose name starts `Is`, or
    to `RuntimeInformation.IsOSPlatform`, `.OSDescription`, `.OSArchitecture` or `.RuntimeIdentifier`, or to
    `Environment.OSVersion`. Aliases and `using static` bind to the same symbols (`fail-static-import`,
    `fail-using-alias` keep their id).
  - `R9.platform-directive`: an `#if`/`#elif` condition identifier in the OS symbol set.
  - `R9.interop-outside-platform`: attributes bound to `LibraryImport`/`DllImport`/`UnmanagedCallersOnly`, any
    `NativeLibrary` member, or `FunctionPointerTypeSyntax`.
  - `R9.broker-type`, `R9.broker-seam`: named-type references.
- **`secret-log-guard`** (semantic model):
  - methods with an attribute bound to `LoggerMessageAttribute`: parameter names split by `Identifier.words`
    against the banned words and the counter allowlist; the counter allowlist is re-keyed as word sequences held in
    `SecretLogRules.fs`: `[input;tokens]`, `[output;tokens]`, `[prompt;tokens]`, `[token;count]`, `[body;bytes]`
    (on `main`, `counterPlaceholders` holds lowercased whole names compared with `name.ToLowerInvariant()`); the
    `Message` template from
    `SemanticModel.GetConstantValue` (resolves `const string` across classes).
  - Word splitting changes from "cut at every capital" (`HTTPClient` -> `h,t,t,p,client`) to
    `SnakeCaseLower` (`http_client`). For banned-word and banned-suffix rules the new form is at least as precise;
    D11 lists any moved or dropped secret-log finding, and `secret-log-guard.pass-acronym`/`fail-acronym-token` pin
    the difference.
  - The logging generator (SYSLIB1014/1015 as errors) makes placeholders and parameters the same set, and
    `SCAN.compilation-error` applies the project's `TreatWarningsAsErrors` in scan compilations, so the guard
    checks parameter names and never parses templates.
  - `T:Microsoft.Extensions.Logging.LoggerExtensions`, `M:Microsoft.Extensions.Logging.LoggerMessage.Define*` and
    ``M:Microsoft.Extensions.Logging.ILogger.Log``1(...)`` are banned in **both** `BannedSymbols.txt` files (0 uses
    repo-wide). The one fixture with a `.Log*(` call, `fail-prompt`, moves to `banned-api.log-extension`; the `pass`
    fixture's `logger.LogInformation(...)` is removed. The evidence lists both edits.
- **`dependency-guard`**, source half: `UsingDirectiveSyntax`/`QualifiedNameSyntax`/string literals, XML values
  (`XDocument`, line info) and lock JSON ids (STJ): dotted segments `Microsoft`.`Identity` then a third segment with
  `ParsedText.startsWith "Client"` (keeps `Microsoft.Identity.ClientX...`), case-insensitive.
- **`lockfile-guard`**:
  - `XDocument.Load(..., SetLineInfo)` for every `nuget.config` and project/props/targets file; entities decoded,
    comments are not elements.
  - `LOCK.feed`: `<clear/>` is the first child of `packageSources`; the `add/@value` list equals exactly the
    nuget.org v3 URL; no `disabledPackageSources` or `packageSourceMapping` entry names another feed (bypass 2).
  - `LOCK.il-nowarn`, two independent checks, both always on:
    - **(raw)** every `NoWarn`/`WarningsNotAsErrors` element in every repo props/targets/proj file, under any
      `Condition`, read with `XDocument`; its `MsBuildList.items` (decision 4: `;`, `,`, space, tab, CR, LF, trimmed) compared
      case-insensitively. No exemption in raw.
    - **(evaluated)** per real project and per `Configuration` in {Debug, Release} x tier-1 RID:
      `dotnet msbuild <proj> -p:Configuration=<c> -p:RuntimeIdentifier=<rid> -getProperty:NoWarn,WarningsNotAsErrors,SuppressTrimAnalysisWarnings,IlcTreatWarningsAsErrors`.
    - A hit is an item `x` where `x` is in the generated set `ILWarningIds = { "IL2000" .. "IL3999" }` under
      `StringComparer.OrdinalIgnoreCase`, or `Int32.TryParse(x)` succeeds with a value in 2000-3999 if P9 shows that
      ILLink or ILC honour bare numbers. No character inspection is involved. `il2026` is a hit.
    - Exactly one evaluated item is exempt: `IL2121` (ILLink "redundant suppression"), and only when the raw check
      finds no `IL2121` in any repo-owned file. The SDK's `Microsoft.NET.ILLink.targets` (a package import, present
      only after restore) injects it when `PublishTrimmed=true`; P9 records that per tier-1 RID on a restored empty
      `PublishAot` project in the OS temp dir. The guard itself never restores a scratch project.
    - Every evaluated query runs after the host's locked restore of that project (decision 1). An evaluation of an
      unrestored project is `LOCK.unrestored`, never a pass.
    - Fixture trees are evaluated the same way with `global.json` copied in (0.5 s per evaluation, observed).
    - Stated limit: a conditional element whose value is a property indirection, under a condition false in every
      queried configuration, is not seen.
  - `SuppressTrimAnalysisWarnings=true` / `IlcTreatWarningsAsErrors=false`: evaluated property equality.
  - `LOCK.testhost-codec`: evaluated `-getItem:PackageReference,ProjectReference` for `Ghcp.CodecTests` by exact
    identity; lock JSON keys by exact id (STJ).
  - `LOCK.missing-lockfile`, `LOCK.ui-lockfile`: file existence (unchanged).
  - `.npmrc` keeps its current code under a binding-level temporary waiver until `"0002f"` (dormant until `ui/`).
- **`egress-guard`**: `XDocument` and evaluated items. A TUnit `PackageReference`, any quoting, requires a
  `ProjectReference` whose full path equals `tests/Ghcp.TestEgress/Ghcp.TestEgress.csproj`, or the fallback
  `Compile` item in `tests/Directory.Build.targets` resolving under `tests/Ghcp.TestEgress/` (bypass 1).

#### C. Meta-guard `scrape-guard` (FCS typed tree, in the analyzer child)

- **Scope:** every tracked `*.fs`/`*.fsx` file outside `.harness/fixtures/`. Each must be a `Compile` item of
  `.harness/Ghcp.Harness.fsproj` or `.harness/analyzers/Ghcp.HarnessAnalyzers.fsproj`, or be `build.fsx`,
  `.harness/All.fsx` or the generated loader; otherwise `SCRAPE.unchecked-file`. `#r "nuget:"` and `#r` of any path
  outside the SDK and the analyzers' `project.assets.json` are findings (`ParsedHashDirective`).
- Project options from `dotnet msbuild <fsproj> -t:ResolveAssemblyReferences -getItem:Compile,ReferencePath` (JSON)
  into `FSharpChecker.GetProjectOptionsFromCommandLineArgs`; `ParseAndCheckProject` with `keepAssemblyContents=true`.
- Detection walks the typed tree (`ImplementationFiles`, `FSharpExpr` `Call`/`Value`/`Application`/`ILFieldGet`),
  so lowered forms are seen (slices, `for c in s`, indexers, pipelines). Wrapper functions are caught because the
  wrapper's body holds the banned leaf.
- **Banned** (`SCRAPE.use`), outside a primitive binding:
  - any entity or member in `System.Text.RegularExpressions`, including through type abbreviations;
  - `System.String` members `Contains`, `StartsWith`, `EndsWith`, `IndexOf`, `IndexOfAny`, `LastIndexOf`,
    `LastIndexOfAny`, `Split`, `Replace`, `ReplaceLineEndings`, `Trim`, `TrimStart`, `TrimEnd`, `Substring`,
    `Remove`, `GetEnumerator`, `EnumerateRunes`, `ToCharArray`, `CopyTo`; `get_Chars` matched on
    `DeclaringEntity.FullName = "System.String"` and `CompiledName = "get_Chars"`; `GetStringSlice`/`GetSubstring`;
  - `MemoryExtensions.AsSpan`/`AsMemory` on `string`, the implicit `string -> ReadOnlySpan<char>` conversion, any
    `MemoryExtensions` method instantiated at `char` or `byte`, `Span<char>`/`ReadOnlySpan<char>` indexers;
  - any FSharp.Core `Seq`, `Array`, `List`, `Option` or `Map` function instantiated at element type `char`, `byte`
    or `ReadOnlyMemory<char>`, from any source; `Array.get`/`GetValue` on `char[]`; `Array.IndexOf<byte>`;
  - any FSharp.Core `String` module function except `concat`, `length`, `replicate`, `init`; `sscanf` and Printf
    scan functions;
  - `StringBuilder.Chars`/`ToString(int,int)`; `StringReader`/`StringBuilder` enumeration;
    `File.ReadAllLines`/`ReadLines`/`ReadAllLinesAsync`/`ReadLinesAsync`; `TextReader.ReadLine`/`ReadLineAsync` and
    any override of them (`FSharpMemberOrFunctionOrValue.Overrides`);
  - `Encoding.*.GetBytes` whose result flows to a banned byte operation, `File.ReadAllBytes` likewise;
  - `System.Type.GetType(string...)`, `Assembly.Load*`, `Activator.CreateInstance(string...)`,
    `AppDomain`/`AssemblyLoadContext.LoadFrom*`, except in `ProjectCompilation.loadAnalyzerDirectory` (child) and
    `AnalyzerHost.writeLoader` (main harness), named as API exceptions in `scrape-guard`'s rule table.
- `String.ToLower`/`ToUpper`/`ToLowerInvariant`/`ToUpperInvariant` are **banned** outside primitives
  (`SCRAPE.use`): `Identifier.words` (`SnakeCaseLower`) already lowercases, and case-insensitive comparison uses
  `StringComparer.OrdinalIgnoreCase`.
- **Allowed:** `=`/`<>`; `String.Equals`; `String.Compare`/`CompareOrdinal` without index/length overloads;
  `String.IsNullOrEmpty`/`IsNullOrWhiteSpace`/`Concat`/`Join`/`Format`; `sprintf`/`printf`; `.Length`;
  `System.IO.Path.*`; `Int32`/`Int64`/`Double`/`Version`/`Guid`/`DateTimeOffset` `TryParse`/`Parse`;
  `Convert.FromHexString`; the primitives (decision 4) from their listed callers.
- **Rules:** `SCRAPE.use`; `SCRAPE.process`; `SCRAPE.unchecked-file`; `SCRAPE.hash-directive`;
  `SCRAPE.primitive-signature` (declared parameter types from the typed tree match `signature`);
  `SCRAPE.primitive-caller` (a primitive called from a binding not in `callers`); `SCRAPE.primitive-body`,
  `SCRAPE.primitive-new`, `SCRAPE.primitive-removed-doc`, `SCRAPE.list-format` (decision 4); `SCRAPE.primitive-doc` (Markdig:
  rows of harness-and-ci.md `#parser-rule` and primitives are 1:1); `SCRAPE.regex-comment` (a primitive that uses
  `System.Text.RegularExpressions` has no `//` comment inside its range, from `ParsedImplFileInput` trivia);
  `SCRAPE.rule-doc` (AGENTS.md has a Markdig `LinkInline` to `docs/design/harness-and-ci.md#parser-rule`);
  `SCRAPE.waiver-reason` (a primitive or temporary entry without `reason`, or whose `decision` names no row anchor
  under `#parser-rule`); the waiver rules of decision 5.
- `SCRAPE.process`: every `Proc.*` call's executable argument is a compile-time constant from
  `{dotnet, git, gitleaks, ast-grep, <product binaries>}`; anything else, a non-constant executable included, is a
  finding. For `git`, the first constant argument is not `grep`, and no argument is `-G`, `-S`, `--grep` or
  `--pickaxe-regex`. Shells (`bash`, `sh`, `pwsh`, `powershell`, `cmd`) and `rg`, `grep`, `sed`, `awk`, `findstr`,
  `perl`, `Select-String`, `jq` are findings outright.
- New command `dotnet fsi build.fsx scrape-guard [--baseline]`; `--baseline` rewrites the `uses` counts and is
  only used by the 0002d PR and by PRs that lower counts.

#### D. BannedApiAnalyzers and production regex removal

- `Microsoft.CodeAnalysis.BannedApiAnalyzers`, central version, `PrivateAssets=all`, on every C# project through
  `Directory.Build.props`; `BannedSymbols.txt` (production: `src`, `tools`, `bench`) and `tests/BannedSymbols.txt`.
- Banned in both files: every public `Regex` constructor and static `IsMatch`/`Match`/`Matches`/`Replace`/`Split`/
  `Escape`/`EnumerateMatches`/`Count`; `T:System.Text.RegularExpressions.GeneratedRegexAttribute`; the logging
  members of section B; `M:System.Char.IsDigit(System.Char)`, `M:System.Char.IsDigit(System.String,System.Int32)`,
  `M:System.Char.IsLetterOrDigit(System.Char)`, `M:System.Char.IsLetterOrDigit(System.String,System.Int32)`,
  `M:System.Char.IsNumber(System.Char)`, `M:System.Char.IsNumber(System.String,System.Int32)`,
  `M:System.Char.GetNumericValue(System.Char)`, `M:System.Globalization.CharUnicodeInfo.GetDecimalDigitValue(System.Char)`.
- `BannedRules.fs` in the analyzer host:
  - `BANNED.suppression`: every `#pragma warning disable RS0030`, every assembly-level `SuppressMessage` for RS0030,
    every `AnalyzerConfigOptions` severity entry for RS0030, and every evaluated `NoWarn`/`WarningsNotAsErrors`
    item `RS0030` (via the section B evaluation).
  - `BANNED.justification`: member-level `[SuppressMessage("ApiDesign","RS0030", Justification=...)]` is the only
    allowed form, and each must match a temporary entry (`channel:"rs0030"`, `member:<FQN>`). Cap: 0 in
    `src`/`tools`/`bench`, 1 in `tests` (the WinRT entry below).
  - `BANNED.symbols`: each line of both `BannedSymbols.txt` files resolves through
    `DocumentationCommentId.GetSymbolsForDeclarationId` to at least one symbol in the scanned compilations, and the
    line set contains the base's line set.
- The four `banned-api.*` self-test cases (`regex-ctor`, `generated-regex`, `char-isdigit`, `log-extension`) run the
  restored analyzer from the project's `Analyzer` items through `CompilationWithAnalyzers` on a planted fixture: no
  fixture `dotnet build`, no restore.
- **All 10 `[GeneratedRegex]` members become BCL code** (0 RS0030 suppressions in `src` after 0002d):
  - `EditorVersionResolver.SemverRegex`: exactly three non-empty runs of `char.IsAsciiDigit` separated by `.`, whole
    string. **ASCII parity fix (operator).**
  - `EditorVersionResolver.PkgverRegex` (`pkgver=([0-9.]+)`, first match anywhere): ordinal scan for `pkgver=`
    followed by a non-empty run of `char.IsAsciiDigit`/`.`, continuing to the next occurrence when a run is empty,
    exactly as the regex does.
  - `IntegerArguments.DigitsOnly`, `DnsHostname.DigitsOnly`/`HexNumber`: `char.IsAsciiDigit`/`IsAsciiHexDigit`
    loops, with the `$` (before a final `\n`) or `\z` semantics of each original pattern preserved.
  - `DnsHostname.Label`: length 1-63, `[a-z0-9-]` via `SearchValues<char>`, no leading or trailing `-`.
  - `AccountRoutingName.Pattern`, `GitHubAccountName.Pattern`: first char ASCII alphanumeric, rest in
    `SearchValues` `[A-Za-z0-9_.-]`, length <= 64, end semantics as the original.
  - `M365EndpointSchema.TrailingSlashes`: `TrimEnd('/')` with the original `$` semantics.
  - `GitHubTokenCodec.Base64Pattern`: `Convert.TryFromBase64String` plus re-encode equality (the canonical-Base64
    definition in AGENTS.md).
  - **Differential oracle:** before the rewrite, `probes/regex-oracle.json` records each original pattern's verdict
    over a generated corpus: every string of length <= 3 over `{0-9, a, z, A, -, _, ., /, \n, ١, ０}` plus the
    boundary cases (length 63/64/65, `-` edges, `0x`, trailing `\n`, non-canonical Base64, `//` runs, `pkgver=`
    with empty and later runs). Each new validator's test reads the file and asserts identical verdicts, except
    the `SemverRegex` rows with non-ASCII digits, which flip by decision.
- Tests: `UpstreamTrustWiringTests` moves its source scan to `TRUST.create-client-constant`.
  `WinRtAbiTests.ReadInterop` (operator Q3) keeps its regex in 0002d behind
  `[SuppressMessage("ApiDesign","RS0030", Justification="temporary until 0002f: WinRT interop header parse moves to ast-grep")]`,
  registered as `{kind:"temporary", channel:"rs0030", member:"Ghcp.CodecTests.Platform.WinRtAbiTests.ReadInterop", until:"0002f"}`.
- Probe P4: the `[GeneratedRegex]` generator's output does not raise RS0030 (it uses protected `Regex` members).
  With all members removed this only matters for 0007 and later lanes; record the result.

#### E. Self-test structured output

- `dotnet fsi build.fsx self-test [--filter <case>] --json <path>` writes `{schema:1, cases:[{name, passed, rule, detail}]}`
  with STJ. Console output is unchanged.
- **Zero-match filters fail.** `self-test --filter`, `test --filter` (exit code 8 from MTP is no longer
  `acceptable`) and `bench micro --filter` exit 1 with `0 cases matched filter '<value>'` when nothing matches.
  Every filtered harness run added later inherits this (one shared `FilterOutcome` in `Cli.fs`). Mutation-evidence
  commands therefore cannot pass vacuously on a mistyped `--filter`. Detection is structural: `self-test` counts
  matched cases; `test` reads MTP exit code 8; `bench micro` finds no `*-report-full-compressed.json` under the
  BenchmarkDotNet results directory (JSON exporter on), never console text. `test --aot` with `--filter` exits 2
  (unsupported) until AOT filtering exists (on `a2763737` `Cli.runTests` passes no filter to `AotTests.run`).
- The base count is measured by running `self-test --json` in a `git worktree` at the base SHA after
  cherry-picking only the `--json` writer commit (command in the evidence).

#### F. The rule in docs

- `docs/design/harness-and-ci.md`: section `## Parser rule (0002d)` (anchor `parser-rule`) with the owner rules
  verbatim, the parser per input kind, the primitive table (one row per primitive, anchors referenced by
  `decision`), the temporary-waiver schedule and ratchet, `scrape-guard` rules and limits, the analyzer host
  (decision 1), and a `### Worker guidance (paste verbatim)` block of at most 15 lines; guard table rows for
  every rewritten guard; `.harness/` modules table plus `.harness/analyzers/`; the `scrape-guard` command row.
- AGENTS.md: one "Non-negotiable rules" bullet (guards, checkers and verification steps use real parsers; no regex
  or string scraping outside the primitives; `scrape-guard`; link to `#parser-rule`); "Automation is F# only"
  becomes `build.fsx` + `.harness/*.fs` + `.harness/analyzers/*.fs`.
- `aot-and-dependencies.md`: rows for `Markdig` and `Microsoft.CodeAnalysis.BannedApiAnalyzers`; a note that
  Roslyn and FCS are the SDK's own copies (decision 1), not packages; "Not used": "runtime `Regex` in product code".
- design.md goal table: rows 0002d (top priority), 0002e, 0002f. parity-matrix.md: an editor-version ASCII note
  (restores ghc-proxy behaviour; not a delta).
- The worker block in harness-and-ci.md is the single source; dispatch prompts quote it from there.

### Activation (probes first; outputs under `docs/evidence/0002d-parser-rule-security-guards/probes/`)

- **P1 (host).** On win-x64, linux-x64 and osx-arm64 (CI): Roslyn, FCS and Markdig load in one child; loaded
  versions and paths printed; `SCAN.sdk-mismatch` passes; 0 parse and 0 bind errors on every scanned project;
  `Ghcp.HarnessAnalyzers.fsproj` builds with 0 warnings under central package management.
- **P4.** As section D.
- **P5 (bypass matrix).** The must-fail commands M1-M7 below, old and new, with `commit:` headers.
- **P6.** `guards` job wall time of run `50319203918`: `gh run view 50319203918 --json jobs`, `completedAt - startedAt`
  of the `guards` job, read with STJ.
- **P8.** `EditorVersionResolverTests.RejectsNonAsciiDigitVersions` run on the base (red) and the head (green).
- **P9.** Per tier-1 RID and per `PublishAot`/`PublishTrimmed` combination used in the repo: the evaluated `NoWarn`
  of an empty `PublishAot` project **after `dotnet restore`**, and also unrestored, to record the difference; and which IL id spellings (`IL2026`, `il2026`, `2026`) ILLink and ILC
  honour.
- **P10.** `regex-oracle.json` generated from the original patterns before any validator changes.

### Done when

The goal is done when every item below holds on the PR's final head. Each item names the command that shows it;
`docs/evidence/0002d-parser-rule-security-guards/done-when.json` lists them as
`{schema:1, items:[{id, command, expectExit, expectJson?:{file, path, op, value}, evidence}]}` so a script can
replay them.

#### End state and how the run shows it

| Id | End state | Command | Expected |
|---|---|---|---|
| D1 | Every guard green with 0 findings, `scrape-guard` included | `dotnet fsi build.fsx gate --json` | exit 0; every group `pass`; every guard `findings.length = 0` |
| D2 | PR CI green | the PR CI run on the final head | tier-1 win-x64, linux-x64, osx-arm64, `guards`, `egress-deny` all `success` |
| D3 | The analyzer host is the SDK's on every tier-1 RID | `gh run download <PR run id> -p "scan-host-*"`, each `scan-host-<rid>.json` read with STJ | three files (win-x64, linux-x64, osx-arm64); each `roslynPath` under `<sdk>/Roslyn/bincore/`, `fcsPath` = `<sdk>/FSharp/FSharp.Compiler.Service.dll`, `findings` empty |
| D4 | Seven bypasses closed | must-fail M1-M7 | each old run exit 0 with `<GUARD>: PASS`; each new run exit 1 with the named rule |
| D5 | SDK-injected `IL2121` does not trip; explicit IL ids do in any case | `self-test --json` cases `lockfile-guard.pass-nowarn-sdk-il2121`, `lockfile-guard.fail-nowarn-il2121-raw`, `lockfile-guard.fail-nowarn-lowercase`, `lockfile-guard.fail-nowarn-multiline`, `lockfile-guard.fail-unrestored` | all `passed=true`; `fail-nowarn-multiline` plants `<NoWarn>\n  $(NoWarn);\n  IL2026\n</NoWarn>` and is a hit in both the raw and evaluated checks (parity: `main` catches it today, so it is not a must-fail); `pass-nowarn-sdk-il2121` feeds a committed MSBuild `-getProperty` JSON document (`{"Properties":{"NoWarn":"1701;1702;IL2121",...}}`, recorded from the restored `src/Ghcp` on the base) to the classifier, so it needs no restore; `fail-nowarn-il2121-raw` stays a fixture tree; `dotnet fsi build.fsx lockfile-guard` on the head exits 0 while the restored `src/Ghcp` evaluates `NoWarn` = `1701;1702;IL2121` |
| D6 | SemverRegex ASCII-only (operator parity fix) | `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release -- --treenode-filter "/*/Ghcp.CodecTests/EditorVersionResolverTests/*" --output detailed` | exit 0; `RejectsNonAsciiDigitVersions` cases `١.٢.٣`, `１.２.３` and `1.2` passed; must-fail M8 |
| D7 | 0 `[GeneratedRegex]`, 0 `Regex` use and 0 RS0030 suppressions in `src`/`tools`/`bench` | `scrape-guard` + `BANNED.*` inside D1 | `BANNED.justification` count 0 in production, exactly 1 in `tests` (the WinRT entry) |
| D8 | Validators equal the regex verdicts | CodecTests classes `DnsHostnameTests`, `IntegerArgumentsTests`, `AccountRoutingNameTests`, `M365EndpointSchemaTests` (new files under `tests/Ghcp.CodecTests/`), each filtered by `"/*/*/<Class>/*"`; `GitHubAccountName` and `GitHubTokenCodec` cases in `GitHubTokenCodecTests` filtered by method | each exit 0 and >= 2 passed; each reads `regex-oracle.json` and asserts identical verdicts except the SemverRegex non-ASCII rows |
| D9 | Waivers ratcheted | `scrape-guard --json` and `.harness/scrape-waivers.json` | temporary entries exactly the decision-5 schedule; every `uses` count equals the head's count; 0 `SCRAPE.waiver-stale`; `TrustGuard.fs`, `PlatformGuard.fs`, `SecretLogGuard.fs`, the non-npm part of `LockfileGuard.fs`, `EgressGuard.fs`, `DependencyGuard.fs` and every `.harness/analyzers/*.fs` covered by no entry |
| D10 | Primitives closed, typed, documented, exact-only | `scrape-guard --json` | `parser-primitives.json` entries <= the cap of decision 4 (19 `exact`/`path` + 11 `producer` + approved planned entries), each with a `#parser-rule` row and a passing `mustFail` case; 0 `SCRAPE.primitive-*` findings (`scrape.primitive-body-seed` passes); 0 `SCRAPE.list-format` findings beyond the three waived lists; must-fail M10 |
| D11 | Strictness parity (incl. the secret-log `pass` fixture's `{InputTokens}`/`{BodyBytes}` counter cases, which must still pass) | `dotnet fsi build.fsx scan-parity --old <json> --new <json>` over (a) the repo at the head, (b) every `fixtures/<guard>/*` tree, (c) the bypass fixtures; the old side runs from a `git worktree` at the base SHA | exit 0: new `(rule, path, line)` multiset contains the old one; each old finding not matched at the same line is listed with its new line or with reason "inside a comment"; nothing else; `parity.json` committed |
| D12 | New self-test cases present and passing | `dotnet fsi build.fsx self-test --json <p>` | every name in the list below has `passed=true`; every base case name is present or listed as renamed in the evidence |
| D13 | AOT intact | `dotnet fsi build.fsx test --aot` per tier-1 RID (CI) | 0 IL2xxx/IL3xxx; AOT counts equal JIT |
| D14 | Wall time | `gh run view <PR run id> --json jobs`, `guards` job `completedAt - startedAt` | <= P6 baseline + 6 min |
| D15 | Size | `loc-guard` inside D1 | no file over 800 lines; no new `loc-ratchet` row; `CSharpDeclarations.fs` unchanged or smaller |
| D16 | A filtered harness run that matches nothing fails | `dotnet fsi build.fsx self-test --filter no-such-case`; `dotnet fsi build.fsx test --filter "/*/*/NoSuchClassZz/*"`; `dotnet fsi build.fsx bench micro --filter NoSuchBenchZz --job dry` | each exits non-zero and prints `0 cases matched filter '<value>'`; `dotnet fsi build.fsx test --aot --filter X` exits 2; self-test case `cli.zero-match-filter` covers all four; must-fail M9, M9b |

Self-test case names required by D12:

- bypass: `bypass.egress-guard/fail-single-quote-tunit`, `bypass.lockfile-guard/fail-feed-single-quote`,
  `bypass.lockfile-guard/fail-feed-commented-block`, `bypass.lockfile-guard/fail-nowarn-entity`,
  `bypass.lockfile-guard/fail-nowarn-indirection`, `bypass.lockfile-guard/fail-nowarn-lowercase`,
  `bypass.trust-guard/fail-allowlist-comment`;
- lockfile: `lockfile-guard.pass-nowarn-sdk-il2121`, `lockfile-guard.fail-nowarn-il2121-raw`,
  `lockfile-guard.fail-nowarn-multiline`, `linetext.crlf`, `pathtext.windows-separator`,
  `secret-log-guard.pass-acronym` (`{HTTPStatus}` passes), `secret-log-guard.fail-acronym-token` (`{JWTToken}` fails),
  `lockfile-guard.fail-feed-no-clear`, `lockfile-guard.fail-feed-source-mapping`;
- trust: `trust-guard.fail-create-client-literal`, `trust-guard.fail-banned-name-literal`;
- host: `scan.host-missing-out`, `scan.restore`, `scan.sdk-mismatch`, `scan.compilation-error`, `scan.inactive-code`,
  `scan.roslyn-behind`, `scan.fixture-owner`;
- `scrape.use.*`, one per planted shape: `regex-ctor`, `regex-abbrev`, `string-contains`, `string-index`,
  `string-slice`, `for-char`, `seq-filter-char`, `tochararray`, `string-module-exists`, `read-all-lines`, `sscanf`,
  `span-endswith`, `bytes-indexof`, `type-gettype`, `wrapper-function`;
- `scrape.process-grep`, `scrape.process-nonconstant`, `scrape.process-git-grep`, `scrape.unchecked-file`,
  `scrape.hash-directive`, `scrape.primitive-signature`, `scrape.primitive-caller`, `scrape.primitive-doc`,
  `scrape.regex-comment`, `scrape.rule-doc`, `scrape.waiver-reason`, `scrape.primitive-body-contains`,
  `scrape.primitive-body-substring`, `scrape.parsedtext-mint`, `scrape.parsedtext-mint-function-value`, `scrape.primitive-widened-callers`, `scrape.use-tolowerinvariant`, `scrape.primitive-body-split-interpret`, `scrape.primitive-body-regex`,
  `scrape.primitive-new-no-doc`, `scrape.primitive-new-no-mustfail`, `scrape.primitive-new-lane`,
  `scrape.list-format`, `cli.zero-match-filter`, `scrape.waiver-grew`, `scrape.waiver-new`,
  `scrape.waiver-until`, `scrape.waiver-expired`, `scrape.waiver-stale`;
- banned: `banned-api.regex-ctor`, `banned-api.generated-regex`, `banned-api.char-isdigit`,
  `banned-api.log-extension`, `banned.suppression-pragma`, `banned.suppression-assembly`,
  `banned.suppression-editorconfig`, `banned.suppression-nowarn`, `banned.justification-missing`,
  `banned.symbols-unresolved`, `banned.symbols-removed`.

#### Must-fail checks (observed by the author on `a2763737`, 2026-12-19)

Old side: `git worktree add --detach <tmp> a2763737eb3eae0fd5d37dea5a2f3daf9fe44102`, apply the overlay to the
worktree, run the command from the worktree root. New side: the same overlay on a worktree of the PR head. The
overlays are committed as fixture trees; P5 records both runs with `commit:` headers.

| Id | Overlay (repo-relative) | Command | Observed on `a2763737` | Required on head |
|---|---|---|---|---|
| M1 | add `tests/Bypass/Bypass.csproj` with `<PackageReference Include='TUnit' />` and no detector reference | `dotnet fsi build.fsx egress-guard` | exit 0, `EGRESS-GUARD: PASS` | exit 1, `EGRESS.detector-missing tests/Bypass/Bypass.csproj` |
| M2 | `nuget.config`: after the nuget.org `add`, `<add key="x" value='https://evil.example/v3/index.json' />` | `dotnet fsi build.fsx lockfile-guard` | exit 0, `LOCKFILE-GUARD: PASS` | exit 1, `LOCK.feed nuget.config` |
| M3 | `nuget.config`: a commented `<packageSources>` holding only nuget.org placed first; the real block lists only `https://evil.example/v3/index.json` | `dotnet fsi build.fsx lockfile-guard` | exit 0, `LOCKFILE-GUARD: PASS` | exit 1, `LOCK.feed nuget.config` |
| M4 | `Directory.Build.props`: `<NoWarn>$(NoWarn);&#73;L2026</NoWarn>` in the first `PropertyGroup` | `dotnet fsi build.fsx lockfile-guard` | exit 0, `LOCKFILE-GUARD: PASS` | exit 1, `LOCK.il-nowarn Directory.Build.props` |
| M5 | `Directory.Build.props`: `<_X>IL2026</_X>` and `<NoWarn>$(NoWarn);$(_X)</NoWarn>` | `dotnet fsi build.fsx lockfile-guard` | exit 0, `LOCKFILE-GUARD: PASS` | exit 1, `LOCK.il-nowarn` (evaluated) |
| M6 | `Directory.Build.props`: `<NoWarn>$(NoWarn);il2026</NoWarn>` | `dotnet fsi build.fsx lockfile-guard` | exit 0, `LOCKFILE-GUARD: PASS` | exit 1, `LOCK.il-nowarn` |
| M7 | `src/Ghcp/Features/UpstreamDispatch/UpstreamTrustAnchors.cs:97`: the callback assignment moved into a `//` comment (`_ =` keeps it compiling) | `dotnet fsi build.fsx trust-guard` | exit 0, `TRUST-GUARD: PASS` | exit 1, `TRUST.allowlist-missing src/Ghcp/Features/UpstreamDispatch/UpstreamTrustAnchors.cs` |
| M9 | none | `dotnet fsi build.fsx self-test --filter no-such-case` | exit 0, last line `SELF-TEST: PASS (0 cases)` (author, 2026-12-19; `Cli.fs:456-477` filters by exact case name and reports `failed = 0`) | exit 1, `0 cases matched filter 'no-such-case'` |
| M9b | none | `NuGetAudit=false dotnet fsi build.fsx test --filter "/*/*/NoSuchClassZz/*"` (host audit setting per AGENTS.md) | exit 0, `codec: no tests matched the filter`, `host: no tests matched the filter` (author, 2026-12-19; MTP exit 8 is `acceptable` at `Cli.fs:230`) | exit 1, `0 cases matched filter` |
| M10 | `.harness/scrape-waivers.json` unchanged; add primitive `Ghcp.Harness.PathText.hasExtension` to `parser-primitives.json` with doc row and `mustFail`, whose body is `path.EndsWith(".cs", StringComparison.Ordinal)` | `dotnet fsi build.fsx scrape-guard` | exit 2, usage text: `scrape-guard` is not a command on `a2763737`, so nothing checks primitive bodies (author, 2026-12-19) | exit 1; findings include `SCRAPE.primitive-body .harness/PathText.fs` naming `String.EndsWith` |
| M8 | the new `RejectsNonAsciiDigitVersions` test method added to `tests/Ghcp.CodecTests/EditorVersionResolverTests.cs` on the base worktree | the D6 `dotnet test` command | on `a2763737`, `ExtractVersion("١.٢.٣")` = `"١.٢.٣"` and `ExtractVersion("１.２.３")` = `"１.２.３"` (observed through the `a2763737` Release `ghcp.dll`); the new test is red there (P8 log) | exit 0, all `RejectsNonAsciiDigitVersions` cases passed |

Control (also observed): the same overlay as M4 with a literal `IL2026` makes `main`'s guard exit 1 with
`LOCK.il-nowarn Directory.Build.props:21`, so the overlays reach the guard. The fixture-tree form of M1-M7, run
through `GuardRegistry.scan` from `a2763737`'s `.harness/All.fsx`, returned 0 findings for all seven.

#### Constraints that must hold

- AGENTS.md non-negotiables: zero IL2xxx/IL3xxx, never suppressed; no new package outside the listed rows; lockfiles
  committed; automation F# only; tests never leave loopback.
- No rule falls back to text matching. No `#r "nuget:"`. No NuGet Roslyn or FCS.
- No temporary waiver outside the decision-5 schedule; no `uses` count above the head's real count.
- No product route or wire change. The only behaviour change in product code is the ASCII-only editor version.

#### Stop and report

- At the start: if P1 fails on any tier-1 RID (SDK layout without `bincore` or `<sdk>/FSharp`, or the compile-check
  project needs a FSharp.Core other than the SDK's), stop and report before writing guard code.
- A rule that cannot be expressed on the semantic model or typed tree: stop and report; never regex it.
- A fixture that cannot compile without losing its violation: report it.
- P9 shows the SDK injects an IL id other than `IL2121`, or a spelling that ILC honours and this contract does not
  list: stop and report.
- **Cut line (decided before the first push).** Part A = sections A, C, D, E and F plus trust, lockfile and egress.
  Part B = platform, secret-log and the dependency-guard source half. If Part B is cut, its three modules join the
  schedule with `until:"0002f"` in the same PR, D9's module list is amended in the goal file, and both edits are
  listed in the evidence. Part A has no inner cut.
- Reversible defaults are taken and reported; nothing irreversible is done without the operator.

#### Evidence and final report

- 0002c v1 format (0002e freezes it). Commit first, then record: each mutation on a committed clean SHA, one per
  run; after any rebase every `MUT.commit-unknown`/`MUT.old-text` row is re-recorded on the rebased head.
- Harness rows: `dotnet fsi build.fsx self-test --filter <case>`, cited `harness:<case>`. Product rows: the
  class-scoped TUnit command of 0002c.
- MUT ids, one per row: each migrated rule id (trust 12 incl. 2 new, platform 5, secret-log 1, dependency 1,
  lockfile 5 non-npm, egress 1); each `SCAN.*` (6); each `SCRAPE.*` rule (22: `use`, `process`, `unchecked-file`, `hash-directive`,
  `primitive-signature`, `primitive-caller`, `primitive-body`, `primitive-new`, `primitive-planned`,
  `primitive-widened`, `primitive-removed-doc`, `primitive-doc`, `list-format`, `regex-comment`, `rule-doc`,
  `waiver-reason`, `waiver-grew`, `waiver-new`, `waiver-until`, `waiver-expired`, `waiver-stale`,
  `waiver-slack`); each `BANNED.*` rule (3); each
  bypass fixture (7, each a one-line mutation of the new rule that makes `bypass.<fixture>` red); the zero-match
  filter rule (1); each primitive's `mustFail` case (one row per primitive of every kind: 19 + 11 = 30); the IL2121
  exemption (1); each validator rewrite (8 classes incl. `RejectsNonAsciiDigitVersions`); the
  `UpstreamTrustWiringTests` reflection half (1). Total 25 + 6 + 22 + 3 + 7 + 1 + 1 + 8 + 1 = 74, plus 30
  primitive rows = 104.
- `docs/evidence/0002d-parser-rule-security-guards.md` with the folder holding `mutations/`, `probes/` (P1, P4, P5,
  P6, P8, P9, P10), `parity.json`, `done-when.json`, the fixture-edit diff list and the base/head `self-test --json`.
- **Final report:** a table with one row per D1-D16 and M1-M10 (with M9b): id, command, observed exit/field, evidence path.
- Squash title `feat: Goal 0002d <title> (#N)`; the merging PR sets `Done` first in the goal file `Status:` and the
  design.md row and appends the stem to `.harness/evidence-frozen.txt`.
- Size (host 4, trust 3, platform/secret-log/dependency 3, lockfile/egress 2.5, scrape-guard 4.5,
  BannedApi + 10 rewrites + oracle 3, docs 1, 104 MUT ids 3.5; about 24 h).

### Out of scope

Every 0002e and 0002f item; the 0019a binary half (operator Q6, done in 0019a); analyzers for product behaviour
beyond section D; product parsers that are not regex.

### Design-doc edits (in the goal that makes them)

- 0002d: harness-and-ci.md `## Parser rule (0002d)`, worker block, guard rows, modules table, `scrape-guard` and
  `scan-parity` command rows; AGENTS.md two bullets; aot-and-dependencies.md rows (Markdig, BannedApiAnalyzers) and
  the SDK-copy note; design.md rows 0002d/0002e/0002f; parity-matrix.md editor-version ASCII note.
- 0002e: harness-and-ci.md "Evidence v2" section succeeding the 0002c log-format bullets; AGENTS.md "Mutation
  evidence" bullet rewritten for v2.
- 0002f: harness-and-ci.md `tools-fetch` and `winrt-abi` rows and the `workflow-guard` row; aot-and-dependencies.md
  rows for YamlDotNet, MSBuild.StructuredLogger, Microsoft.Extensions.Configuration.Ini and the ast-grep tool row.

### Operator decisions

- Q1-Q6: answered by the operator 2026-12-19. Q1: three goals, now ids 0002d/0002e/0002f. Q2
  (`VersionOverride` for FSharp.Core in the scan tool) is **moot**: there is no scan tool; Roslyn, FCS and
  FSharp.Core are the SDK's own copies. Q3: ast-grep (section 0002f `winrt-abi`). Q4: Ini. Q5: hash manifest
  (0002e). Q6: `System.Reflection.PortableExecutable` in 0019a.
- **Q7 (answered 2026-12-19).** Primitives are not waivers, under the conditions
  in decision 4: closed typed set, one "trivially complete" doc row each, `SCRAPE.primitive-body` on the FCS/Roslyn
  tree, new primitives only with a doc row and a must-fail test against the base's reviewed allowlist, and the
  list-format rule. The product `PkgverRegex` exception is removed in 0002d, so no product exception remains.

- **Option A reconciliation (approved 2026-12-21).** The seed contains 19 exact/path and 11 producer entries
  (30 primitives), for 104 MUT ids. EvidenceLog v1 accepts slash-containing case citations
  (`harness:bypass.<guard>/<fixture>`) for the seven D12 bypass cases.
