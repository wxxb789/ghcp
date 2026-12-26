# Goal 0007b evidence - recorded Claude Code request corpus

Base: `914a49234840dc725a54b7c38fd35922e6766c8a`. Reference: clean `ghc-proxy`
`ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`, run with Bun 1.4.5 for the oracle sidecars only.
Capture: GitHub Actions run [51577962229](https://github.com/wxxb789/ghcp/actions/runs/51577962229),
workflow `corpus-capture.yml`, pinned CLI `@anthropic-ai/claude-code 2.1.100`.

## Implementation choices

- The corpus is the redacted `<case>.json` bodies the pinned CLI sent, one file per distinct request,
  with three derived sidecars per case (`.meta.json`, `.oracle.json`, `.out.chat.json`). The request
  files are the corpus; the sidecars are replay inputs and are excluded from `files`, `counts`,
  `realUnique` and `allUnique`, so the manifest's `counts["messages/claude-code"]` is exactly the
  number of cases `CorpusTests` replays.
- Prose is never committed. `corpus-redact` replaces system text, tool descriptions, `input_schema`
  descriptions, non-scripted user-turn text and non-vocabulary `tool_result` text with
  `ghcp-filler` filler of the same UTF-8 byte length and records each replacement in `prose`.
  Structure, block order and `cache_control` placement survive, which `RedactorStructureTests` pins.
- The capture mock lists exactly two request shapes. The root probe is `GET /` or `HEAD /` whose
  `Path.Value` *and* `IHttpRequestFeature.RawTarget` are the one-character string `/`, with no query
  string: Kestrel removes dot-segments before the app sees the path, so `GET /./` and `HEAD /x/..`
  reach it as `/` and must stay unlisted. Each probe is counted per method and the mock rejects a
  served request whose method is outside that class.
- `ignoredRequests` copies the run's `ignored.json` counters instead of a constant, and the guard
  requires a positive integer `count` per entry, at most one entry per method, and no method other
  than `GET`/`HEAD` on `/`.
- The manifest's `files`/`counts` and the guard's prose scan run over request files only. Scanning
  sidecars duplicated every filler leaf and produced 2,910 `prose-unlisted` findings on this head.
- Everything is parsed: the workflow with YamlDotNet, the manifest and capture record with STJ, the
  goal with mdast (`parse-mutation-plan.ts`). No console text is read.
- `probes/parse-mutation-plan.ts` extracts the 34-row mutation plan and the R-COUNTS list from the
  goal's mdast into `probes/mutation-plan.json` and `probes/count-thresholds.oracle.json`;
  `MutationPlanTests` checks both goals' plans, and `CorpusCountThresholdsTests` compares the
  committed thresholds to the oracle.
- The goal's `Capture Goal 0007b filtered test counts` CI step applies
  `count-thresholds.json`; `counts.json` records the current local filtered counts.
- `clauses.json` maps every Done-when area to a test or command, and the local
  `clauses.check.json` receipt records the same mappings with the run's check results.
- `SyntheticCorpusLayoutTests` stays alongside `CorpusLayoutTests` with two tests scoped to the synthetic
  tree (every synthetic `meta.json` declares `source: "synthetic"`, and only `messages/synthetic/` cases do)
  so 0007a's frozen `SyntheticCorpusLayout*` count threshold of 2 stays valid; `CorpusLayoutTests` adds the
  layout-folder, claude-code-source and manifest-count checks.

## Corpus summary

| Field | Value |
|---|---|
| `producer` | `@anthropic-ai/claude-code@2.1.100` |
| `enforcement.method` | `unshare-net` |
| `workflowRunId` | 51577962229 |
| recorded request files | 46 |
| `realUnique` / `allUnique` | 46 / 74 (minimum 40 / 50) |
| `counts` | `messages/claude-code` 46, `count_tokens/claude-code` 0 |
| `ignoredRequests` | `[{HEAD, /, 24}]` |
| prose entries | 4,923 |
| guard findings | 0 (`corpus-guard` PASS) |

## Verification status

Run on this head, Windows 11, `win-x64`, .NET SDK 11.0.101:

- `dotnet build` of `Ghcp.CodecTests` and `Ghcp.HostTests` Release: 0 warnings, 0 errors.
- `corpus-guard` PASS: `realUnique` 46, `allUnique` 74, 297 files, no findings.
- `CodecTests` filtered runs: `CorpusTests` 75, `CorpusLayoutTests` 3, `SyntheticCorpusLayoutTests` 2,
  `CorpusProvenanceTests` 4, `TranslationOracleProvenanceTests` 3, `CountThresholdsTests` 1,
  `CorpusCountThresholdsTests` 1, `FidelityListsTests` 13, `RedactorStructureTests` 3, `MutationPlanTests` 2,
  `SelfTestCoverageTests` 1, `CorpusSelfTestCoverageTests` 1, `CorpusClausesTests` 1; all passed.
- `HostTests` filtered runs: `CaptureMockExceptionTests` 16, `CaptureWorkflowTests` 1; all passed.
- `self-test` PASS: 888 passed, 3 not run (the known host `dependency-guard.CL-7` cache cases), 891 cases;
  `selftest.json` is the fresh full-run JSON and all 120 names in `selftest-expected.json` pass.
- Guards: `evidence-guard` PASS (0 findings vs base `914a4923`), `scrape-guard` PASS, `loc-guard` PASS,
  `naming-guard` PASS, `corpus-guard` PASS, `source-literal-guard` PASS over 463 scoped files.
- Probe regeneration: `generate-corpus-oracles.ts` and `parse-mutation-plan.ts` regenerate byte-identically.
  `parse-aot-rows.ts` stops on main's duplicate `Microsoft.CodeAnalysis.BannedApiAnalyzers` row (restored
  per P2-1); `aot-rows.json` remains the byte-identical package list from `cb61d6c`.
- Pre-existing, unrelated: `CodecTests` 46 `MsalRuntime` failures (the host has no
  `artifacts/msalruntime` package) and one `HostTests` failure of the same cause.

## Mutation proofs

Every pair is one changed physical line, restored byte-for-byte (sha256 compared) before the green run, and
every pair carries a `mutations/<id>.json` descriptor (schema 2) with the commit, the exact command, the
replaced line and the restored line. The commits are ancestors of the head; TUnit rows log the TRX of a
class-scoped `--treenode-filter` run (with `--output detailed`), and harness rows log the JSON of
`dotnet fsi build.fsx self-test --filter`. Logs are in `docs/evidence/0007b-real-request-corpus/mutations/`.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| m001 | `.harness/CorpusGuard.fs:162` the threshold compare changed from >= to > | `harness:corpus-guard.minimum.at-threshold` | [red](0007b-real-request-corpus/mutations/m001.red.json) | [green](0007b-real-request-corpus/mutations/m001.green.json) | red |
| m002 | `.harness/CorpusGuard.fs:160` allUnique computed over files, not sha256 | `harness:corpus-guard.minimum.duplicates` | [red](0007b-real-request-corpus/mutations/m002.red.json) | [green](0007b-real-request-corpus/mutations/m002.green.json) | red |
| m003 | `.harness/CorpusGuard.fs:157` synthetic counted as real | `harness:corpus-guard.minimum.39-real` | [red](0007b-real-request-corpus/mutations/m003.red.json) | [green](0007b-real-request-corpus/mutations/m003.green.json) | red |
| m004 | `tools/Ghcp.MockUpstream/MockMessagesScript.cs:51` exception removed (the r5 served rule, the item 3 red log) | `Ghcp.HostTests.CaptureMockExceptionTests.GetRootIsServedAndCountedButNotRecorded` | [red](0007b-real-request-corpus/mutations/m004.red.trx) | [green](0007b-real-request-corpus/mutations/m004.green.trx) | red |
| m005 | `tools/Ghcp.MockUpstream/MockMessagesScript.cs:51` the HEAD branch removed on its own | `Ghcp.HostTests.CaptureMockExceptionTests.HeadRootIsServedAndCountedSeparatelyButNotRecorded` | [red](0007b-real-request-corpus/mutations/m005.red.trx) | [green](0007b-real-request-corpus/mutations/m005.green.trx) | red |
| m006 | `tools/Ghcp.MockUpstream/MockMessagesScript.cs:51` method compare made case-insensitive | `Ghcp.HostTests.CaptureMockExceptionTests.UnlistedRequestsAreRecordedUnservedAndNotCounted(get, /, /)` | [red](0007b-real-request-corpus/mutations/m006.red.trx) | [green](0007b-real-request-corpus/mutations/m006.green.trx) | red |
| m007 | `tools/Ghcp.MockUpstream/MockMessagesScript.cs:54` query-string check removed | `Ghcp.HostTests.CaptureMockExceptionTests.RootProbeRequiresNoQueryAndExactRootPathAndRawTarget` | [red](0007b-real-request-corpus/mutations/m007.red.trx) | [green](0007b-real-request-corpus/mutations/m007.green.trx) | red |
| m008 | `tools/Ghcp.MockUpstream/MockMessagesScript.cs:52` HEAD /x accepted | `Ghcp.HostTests.CaptureMockExceptionTests.RootProbeRequiresNoQueryAndExactRootPathAndRawTarget` | [red](0007b-real-request-corpus/mutations/m008.red.trx) | [green](0007b-real-request-corpus/mutations/m008.green.trx) | red |
| m009 | `tools/Ghcp.MockUpstream/MockMessagesScript.cs:53` the raw-target compare removed (so GET /./ and HEAD /x/.. are accepted) | `Ghcp.HostTests.CaptureMockExceptionTests.UnlistedRequestsAreRecordedUnservedAndNotCounted(GET, /·/, /·/)` | [red](0007b-real-request-corpus/mutations/m009.red.trx) | [green](0007b-real-request-corpus/mutations/m009.green.trx) | red |
| m010 | `tools/Ghcp.MockUpstream/MockMessagesScript.cs:115` the exception written to the JSONL | `Ghcp.HostTests.CaptureMockExceptionTests.GetRootIsServedAndCountedButNotRecorded` | [red](0007b-real-request-corpus/mutations/m010.red.trx) | [green](0007b-real-request-corpus/mutations/m010.green.trx) | red |
| m011 | `tools/Ghcp.MockUpstream/MockIgnoredWriter.cs:54` HEAD counted under GET's counter or one probe counted twice | `Ghcp.HostTests.CaptureMockExceptionTests.HeadRootIsServedAndCountedSeparatelyButNotRecorded` | [red](0007b-real-request-corpus/mutations/m011.red.trx) | [green](0007b-real-request-corpus/mutations/m011.green.trx) | red |
| m012 | `.harness/CorpusCapture.fs:64` driver abort on served: false removed | `harness:corpus-capture.unlisted.get-subpath` | [red](0007b-real-request-corpus/mutations/m012.red.json) | [green](0007b-real-request-corpus/mutations/m012.green.json) | red |
| m013 | `.harness/CorpusGuard.Manifest.fs:83` enforcement.method check removed | `harness:corpus-guard.manifest.enforcement.method` | [red](0007b-real-request-corpus/mutations/m013.red.json) | [green](0007b-real-request-corpus/mutations/m013.green.json) | red |
| m014 | `.harness/CorpusGuard.Manifest.fs:113` workflowRunId null accepted | `harness:corpus-guard.manifest.workflowRunId` | [red](0007b-real-request-corpus/mutations/m014.red.json) | [green](0007b-real-request-corpus/mutations/m014.green.json) | red |
| m015 | `.harness/CorpusGuard.Manifest.fs:67` cliPackage.version vs cli-pin.json check removed | `harness:corpus-guard.manifest.cliPackage.version` | [red](0007b-real-request-corpus/mutations/m015.red.json) | [green](0007b-real-request-corpus/mutations/m015.green.json) | red |
| m016 | `.harness/CorpusGuard.Manifest.fs:194` the ignoredRequests at-most-once check removed | `harness:corpus-guard.manifest.ignoredRequests-duplicate` | [red](0007b-real-request-corpus/mutations/m016.red.json) | [green](0007b-real-request-corpus/mutations/m016.green.json) | red |
| m017 | `.harness/CorpusGuard.Manifest.fs:142` any method accepted on / | `harness:corpus-guard.manifest.ignoredRequests-method` | [red](0007b-real-request-corpus/mutations/m017.red.json) | [green](0007b-real-request-corpus/mutations/m017.green.json) | red |
| m018 | `.harness/CorpusGuard.Prose.fs:126` the filler exemption on the 200-byte branch removed | `harness:corpus-guard.filler-long` | [red](0007b-real-request-corpus/mutations/m018.red.json) | [green](0007b-real-request-corpus/mutations/m018.green.json) | red |
| m019 | `.harness/CorpusGuard.Content.fs:257` one class removed (its plant passes) | `harness:corpus-guard.email` | [red](0007b-real-request-corpus/mutations/m019.red.json) | [green](0007b-real-request-corpus/mutations/m019.green.json) | red |
| m020 | `.harness/CorpusGuard.Content.fs:228` JSON unescaping skipped (an escaped plant passes) | `harness:corpus-guard.email-escaped-nested` | [red](0007b-real-request-corpus/mutations/m020.red.json) | [green](0007b-real-request-corpus/mutations/m020.green.json) | red |
| m021 | `.harness/CorpusRedaction.fs:178` filler length off by one | `Ghcp.CodecTests.RedactorStructureTests.ProseFillKeepsStructureBlockOrderAndCacheControl` | [red](0007b-real-request-corpus/mutations/m021.red.trx) | [green](0007b-real-request-corpus/mutations/m021.green.trx) | red |
| m022 | `.harness/CorpusRedaction.fs:172` cache_control dropped from a replaced block | `Ghcp.CodecTests.RedactorStructureTests.ProseFillKeepsStructureBlockOrderAndCacheControl` | [red](0007b-real-request-corpus/mutations/m022.red.trx) | [green](0007b-real-request-corpus/mutations/m022.green.trx) | red |
| m023 | `.harness/CorpusRedaction.fs:173` block order changed | `Ghcp.CodecTests.RedactorStructureTests.ProseFillKeepsStructureBlockOrderAndCacheControl` | [red](0007b-real-request-corpus/mutations/m023.red.trx) | [green](0007b-real-request-corpus/mutations/m023.green.trx) | red |
| m024 | `.harness/CorpusRedaction.fs:117` a tool description left verbatim | `Ghcp.CodecTests.RedactorStructureTests.ProseFillKeepsStructureBlockOrderAndCacheControl` | [red](0007b-real-request-corpus/mutations/m024.red.trx) | [green](0007b-real-request-corpus/mutations/m024.green.trx) | red |
| m025 | `.harness/CorpusGuard.Prose.fs:126` the prose-unlisted threshold check removed | `harness:corpus-guard.prose-unlisted` | [red](0007b-real-request-corpus/mutations/m025.red.json) | [green](0007b-real-request-corpus/mutations/m025.green.json) | red |
| m026 | `.harness/CorpusGuard.Prose.fs:96` a length floor reintroduced on user-turn/tool_result text (the 40-byte plant passes) | `harness:corpus-guard.prose-user-text-40` | [red](0007b-real-request-corpus/mutations/m026.red.json) | [green](0007b-real-request-corpus/mutations/m026.green.json) | red |
| m027 | `.harness/CorpusRedaction.fs:161` the structural raw-vs-redacted check removed | `Ghcp.CodecTests.RedactorStructureTests.ProseFillKeepsStructureBlockOrderAndCacheControl` | [red](0007b-real-request-corpus/mutations/m027.red.trx) | [green](0007b-real-request-corpus/mutations/m027.green.trx) | red |
| m028 | `.harness/CorpusGuard.Manifest.fs:52` scratchDeleted check removed | `harness:corpus-guard.manifest.scratchDeleted` | [red](0007b-real-request-corpus/mutations/m028.red.json) | [green](0007b-real-request-corpus/mutations/m028.green.json) | red |
| m029 | `tests/Ghcp.CodecTests/CorpusProvenanceTests.cs:21` an artifact entry outside the layout accepted | `Ghcp.CodecTests.CorpusProvenanceTests.ArtifactsAreExactlyTheThreeExpected` | [red](0007b-real-request-corpus/mutations/m029.red.trx) | [green](0007b-real-request-corpus/mutations/m029.green.trx) | red |
| m030 | `tests/Ghcp.CodecTests/CorpusProvenanceTests.cs:18` an extra artifact name accepted | `Ghcp.CodecTests.CorpusProvenanceTests.ArtifactsAreExactlyTheThreeExpected` | [red](0007b-real-request-corpus/mutations/m030.red.trx) | [green](0007b-real-request-corpus/mutations/m030.green.trx) | red |
| m031 | `tests/Ghcp.CodecTests/CorpusProvenanceTests.cs:27` package.json version compare removed | `Ghcp.CodecTests.CorpusProvenanceTests.InstallMetadataMatchesThePinnedCorpus` | [red](0007b-real-request-corpus/mutations/m031.red.trx) | [green](0007b-real-request-corpus/mutations/m031.green.trx) | red |
| m032 | `tests/Ghcp.CodecTests/CorpusCountThresholdsTests.cs:28` a threshold lowered in count-thresholds.json | `Ghcp.CodecTests.CorpusCountThresholdsTests.ThresholdsMatchTheGoalLiterals` | [red](0007b-real-request-corpus/mutations/m032.red.trx) | [green](0007b-real-request-corpus/mutations/m032.green.trx) | red |
| m033 | `tests/Ghcp.CodecTests/Fixtures/Corpus/messages/claude-code/read-two-1.oracle.json:2` a corpus oracle byte edited | `Ghcp.CodecTests.CorpusProvenanceTests.OracleManifestCoversTheGeneratedSidecars` | [red](0007b-real-request-corpus/mutations/m033.red.trx) | [green](0007b-real-request-corpus/mutations/m033.green.trx) | red |
| m034 | `tests/Ghcp.CodecTests/Fixtures/Corpus/messages/claude-code/subagent-2.json:1` a capture byte edited (manifest sha) | `Ghcp.CodecTests.CorpusProvenanceTests.CaptureRecordMatchesTheCommittedCorpus` | [red](0007b-real-request-corpus/mutations/m034.red.trx) | [green](0007b-real-request-corpus/mutations/m034.green.trx) | red |

## Artifacts

`candidates.json`, `cli-install.json`, `capture-record.json`, `artifact-listing.json`,
`corpus-capture.log`, `clauses.json`, `clauses.check.json`, `counts.json`, `count-thresholds.json`,
`allowed-packages.json`, `selftest.json`, `selftest-expected.json` and `selftest-parsers-only.json`
sit next to this file;
`probes/` holds the oracle generator that drove the pinned reference, the mutation-plan parser,
`mutation-plan.json` and `count-thresholds.oracle.json`.
