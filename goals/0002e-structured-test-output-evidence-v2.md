# 0002e - Structured test output and evidence v2 (TRX, harness JSON, Markdig)

Status: Done
Prerequisites: 0002d Done (analyzer host with Markdig, self-test --json, scrape-guard). Independent of 0002f.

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
     `ParsedText.equals`, `ParsedText.startsWith`, `ParsedText.contains`, `ParsedText.tokens` (21).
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
   - Cap: the base's primitive count plus the base's planned entries (never a fixed number). At 0002d: 21 seed
     entries of kind `exact`/`path`, plus 11 of kind `producer` (8 `ParsedText` factories, `ParsedText.Unsafe.wrap`,
     `RuleText.ofRuleTable`, `SecretValue.ofPlantedFixture`), counted separately so the 21 figure keeps its meaning.
   - **List-format rule (Q7).** A `.harness/*.txt` list may hold only one exact entry per non-comment line
     (`dotnet10-sdk.txt`, `evidence-frozen.txt`). A list that needs more than one field or a pattern per line moves
     to JSON, never a smarter reader: `loc-ratchet.txt` (path + count) -> `.harness/loc-ratchet.json`
     `{schema:1, files:{"<path>": <lines>}}`; `slice-dependencies.txt` (`A -> B`, `*` patterns) ->
     `.harness/slice-dependencies.json` `{schema:1, edges:[{consumer, dependency, match:"exact"|"prefix"|"suffix"}]}`;
     `evidence-legacy.txt` (`<file> # note`) -> `.harness/evidence-legacy.json`; `ast-grep.txt` is born as
     `.harness/ast-grep.json`. 0002e performs the `evidence-legacy.json` migration itself: its reader was
     `Microsoft.VisualBasic.FileIO.TextFieldParser`, 0002e removes and bans that API, and the JSON schema
     carries each entry's `rejected` rule ids so no reason text is parsed. Comment lines and historical bases:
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

## 0002e goal

### Intended advance

Test outcomes and mutation evidence are read as data (TRX, harness JSON, Markdig) instead of console text. The 786
v1 logs are frozen by a hash manifest the guard verifies, and goal ids are parsed by exactly the AGENTS.md grammar.
All temporary waivers with `until:"0002e"` reach zero.

### Scope

- **Test runners.** `DotNet.test`, `AotTests`, `Gate` (`test`) and `TestEgress` pass
  `--report-trx --report-trx-filename <suite>.trx --results-directory artifacts/test-results/<check>/<suite>`.
  Totals and per-test outcomes come from TRX via `XDocument` (`ResultSummary/Counters/@total,@executed,@passed,@failed`;
  `Results/UnitTestResult/@testName,@outcome,@testId`; `TestDefinitions/UnitTest/@id` + `TestMethod/@className,@name`).
  JIT/AOT equality compares `total` from the two TRX files. A missing or unparsable TRX is a check failure.
  `DotNet.summaryTotals`, `failedTestNamesFromText` and `stripAnsi` are deleted.
- **Egress canary.** `TestEgressReportWriter` (STJ) gains `blind`, `sealViolations:[{test, address, completed}]` and
  `printed:[string]`. `TestEgress.fs` compares fields; the one stderr line is checked once by whole-line equality
  through `LineText`. `test --aot` stays green (AOT project).
- **Probe P2 (first).** The NativeAOT `Ghcp.CodecTests` binary writes TRX with
  `Microsoft.Testing.Extensions.TrxReport` (already locked). TRX `testName` equals TUnit's display name for a
  parameterized case, checked on 3 parameterized tests. If AOT TRX fails, per-test outcomes come from a TUnit
  `[After(Test)]` hook in `tests/Ghcp.TestEgress`, written into the egress JSON report; either way structured.
- **Evidence v2.** Per mutation id under `docs/evidence/<goal>/mutations/`: `<id>.json`
  (`{schema:2, commit, command, mutation:{path,line,old,new}, restored:{path,line}}`); `<id>.red.trx`/`.green.trx`
  for TUnit; `<id>.red.json`/`.green.json` for harness cases (`self-test --filter <case> --json <path>`).
  `MUT.red-not-failed`, `MUT.green-not-passed`, `MUT.test-name` (`className + "." + testName` from TRX),
  `MUT.duplicate-output` (sorted `(className, testName, outcome, ErrorInfo/Message)`), `MUT.size` (256 KiB per file),
  `MUT.format` (schema) keep their ids on data. `MUT.commit-unknown`, `MUT.old-text`, `MUT.single-change` and
  lifecycle read `<id>.json` and `git show`. `EvidenceLog.fs` becomes `EvidenceResults.fs`.
- **Markdown** via Markdig (`UsePipeTables`, `UsePreciseSourceLocation`): evidence tables, log links,
  `## Mutation proofs`, the design.md goal table and goal `Status:` (`Table`/`TableCell`, `LinkInline`,
  `AutolinkInline`, `LinkReferenceDefinition`, `HeadingBlock`); the first status word through `GoalStatus.firstWord`.
- **Git and ids.** `git log --first-parent --format=%s` with `LineText.lines` (subjects contain no LF; avoids
  `GitZ.records` removing empty subjects and keeps `SquashTitle.parse` on `ParsedText` leaves); titles through `SquashTitle.parse`
  (decision 4: piece 2 must be an exact goal id of a `goals/*.md` at the base, so `0002d-1` is rejected); `stemId`
  = piece 0 of the stem split on `'-'`, and a stem whose piece 0 is not a goal id is a lifecycle finding.
- **v1 freeze (operator Q5).**
  - `docs/evidence/v1-manifest.json` = `{schema:1, files:{"<repo path>": "<sha256 of the file bytes>"}}`, covering
    every `docs/evidence/*/mutations/*.{red,green}.txt` listed by `git ls-files -z` at the 0002e base (786 on
    `a2763737`, plus any lane merged before 0002e).
  - `MUT.v1-tampered`: for a listed file, either the SHA-256 of its working-tree bytes (`File.ReadAllBytes`) or of
    its HEAD blob (`git cat-file blob HEAD:<path>`) differs from the manifest, or the file is missing in either
    place. Both are checked, so an uncommitted edit (local gate, M1) and a committed one (CI) both fail.
    (`.gitattributes` `* text=auto eol=lf` checks these LF files out byte-identical to their blobs on every OS.)
  - `MUT.v1-new`: an unlisted `.red.txt`/`.green.txt` appears.
  - `MUT.v1-manifest`: the manifest differs from its base copy; immutable after 0002e merges.
  - Frozen goals keep being skipped by the per-row checks (`frozenSet`); only links and hashes are checked.
  - A lane open when 0002e merges re-records **all** its own mutation rows in v2 (every unmerged v1 log is
    `MUT.v1-new`).

### Done when

`docs/evidence/0002e-structured-test-output-evidence-v2/done-when.json` lists every item (schema as 0002d).

| Id | End state | Command | Expected |
|---|---|---|---|
| E1 | All guards green | `dotnet fsi build.fsx gate --json` | exit 0, 0 findings |
| E2 | CI green | PR run on the final head | tier-1 x3, `guards`, `egress-deny` `success` |
| E3 | Waivers until `"0002e"` gone | `.harness/scrape-waivers.json` | 0 entries with `until:"0002e"`; the goal file's `Status:` first word `Done` passes `SCRAPE.waiver-expired` |
| E4 | TRX everywhere | `gate --group tests` on each tier-1 RID and `egress-deny` | one `artifacts/test-results/**/<suite>.trx` per suite run, each parsed with `failed=0`; AOT `total` = JIT `total` |
| E5 | No console scraping left in test runners | `scrape-guard --json` | 0 uses in `DotNet`, `AotTests`, `TestEgress`, `EvidenceResults`, `EvidenceGuard`, `EvidenceLifecycle`, `SelfTestEvidence` |
| E6 | Every 0002c evidence fixture re-expressed in v2 | `self-test --json` | every `evidence-guard.fail-*` case keeps its rule id and passes |
| E7 | New cases | `self-test --json` | `evidence-guard.fail-v1-tampered`, `evidence-guard.fail-v1-new`, `evidence-guard.fail-v1-manifest`, `evidence-guard.fail-trx-missing`, `evidence-guard.fail-trx-test-name`, `squash-title.rejects-hyphen-suffix`, `squash-title.accepts-letter-suffix`, `test-egress.report-fields` all `passed=true` |
| E8 | Egress canary unchanged | `dotnet fsi build.fsx test-egress` | the same 30/34 cases as the base |
| E9 | First v2 dogfood | `evidence-guard` on the head | this goal's own rows are `.json` + `.trx`/`.json`, 0 findings |

#### Must-fail checks

| Id | Overlay | Command | Observed on `a2763737` | Required on head |
|---|---|---|---|---|
| M1 | append the line `tampered` to `docs/evidence/0006-messages-native-passthrough/mutations/c-case-insensitive-prefix.red.txt` | `GHCP_EVIDENCE_BASE=<base SHA> dotnet fsi build.fsx evidence-guard` | exit 0, `EVIDENCE-GUARD: PASS` (author, base `a2763737`) | exit 1, `MUT.v1-tampered docs/evidence/0006-messages-native-passthrough/mutations/c-case-insensitive-prefix.red.txt` |
| M2 | a commit titled `feat: Goal 0099z-1 Parser rule (#17)` that adds `goals/0099z-2-x.md` containing `Status: Ready` (an unused id, so the overlay works on both sides) | `GHCP_EVIDENCE_BASE=HEAD dotnet fsi build.fsx evidence-guard` | exit 1, `MUT.lifecycle goals/0099z-2-x.md:1 goal 0099z-2-x is merged at the base but is not Done in goal-table, goal-file and frozen list` (author, `a2763737`, 2026-12-19) | exit 0, `EVIDENCE-GUARD: PASS`: `0099z-1` is not a goal id at the base, so no merge is recorded |

#### Constraints, stop and report, final report

- Constraints: as 0002d. No console text is parsed for outcomes; the one stderr line is whole-line equality.
- Stop and report: P2 fails on AOT and the hook fallback also cannot carry the display name; a v1 log would need
  editing to pass; the manifest base differs from the 786-file set plus merged lanes.
- **Cut line:** Part A = test runners + egress report; Part B = evidence v2 + Markdig + v1 freeze. Part B never
  ships without Part A. If Part B does not fit, the goal is not marked Done and its waivers stay; there is no
  retarget.
- Evidence: v2, commit first, then record. MUT ids: each MUT rule on v2 (19), TRX count paths (3), egress fields
  (3), v1 rules (3), squash-title (2): 30.
- Final report: one row per E1-E9 and M1-M2 with command, observed result and evidence path.
- Squash title `feat: Goal 0002e <title> (#N)`. Size about 14 h.

### Out of scope

0002f items; product code.
