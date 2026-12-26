# Goal 0007b evidence - recorded Claude Code request corpus

Base: `cb61d6c305f7fc39dc241fe0fead8cd6b378501b`. Reference: clean `ghc-proxy`
`ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`, run with Bun 1.4.5 for the oracle sidecars only.
Capture: GitHub Actions run [51577962229](https://github.com/lhan/ghcp/actions/runs/51577962229),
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

- `corpus-guard` PASS: `realUnique` 46, `allUnique` 74, 296 files, no findings.
- `CodecTests CorpusTests` 75 passed. `CorpusLayoutTests` 3, `SyntheticCorpusLayoutTests` 2, `CorpusProvenanceTests` 3,
  `TranslationOracleProvenanceTests` 3, `CountThresholdsTests` 1, `FidelityListsTests` 13,
  `RedactorStructureTests` 3, `SelfTestCoverageTests` 1.
- `HostTests CaptureMockExceptionTests` 15, `CaptureWorkflowTests` 1.
- `self-test` PASS; `selftest.json` is the JSON of the full run and `selftest-expected.json` is the
  hand-committed list of names the contract requires.
- `source-literal-guard.clean` PASS over 432 scoped files.
- Pre-existing, unrelated: `CodecTests` 45 `MsalRuntime` failures (the host has no
  `artifacts/msalruntime` package) and one `HostTests` failure of the same cause.

## Mutation proofs

Every pair is one changed physical line, restored byte-for-byte (sha256 compared) before the green run, and
every pair carries a `mutations/<id>.json` descriptor (schema 2) with the commit, the exact command, the
replaced line and the restored line. TUnit rows log the TRX of a class-scoped `--treenode-filter` run; harness
rows log the JSON of `dotnet fsi build.fsx self-test --filter-prefix`. Logs are in
`docs/evidence/0007b-real-request-corpus/mutations/`.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| m001 | `.harness/CorpusGuard.fs:162` real minimum lowered | `harness:corpus-guard.minimum.39-real` | [red](0007b-real-request-corpus/mutations/m001.red.json) | [green](0007b-real-request-corpus/mutations/m001.green.json) | red |
| m002 | `.harness/CorpusGuard.fs:157` distinct bodies counted as files | `harness:corpus-guard.minimum.duplicates` | [red](0007b-real-request-corpus/mutations/m002.red.json) | [green](0007b-real-request-corpus/mutations/m002.green.json) | red |
| m003 | `tools/Ghcp.MockUpstream/MockMessagesScript.cs:51` `HEAD` branch removed from the served rule | `Ghcp.HostTests.CaptureMockExceptionTests.HeadRootIsServedAndCountedSeparatelyButNotRecorded` | [red](0007b-real-request-corpus/mutations/m003.red.trx) | [green](0007b-real-request-corpus/mutations/m003.green.trx) | red |
| m005 | `.harness/CorpusGuard.Manifest.fs:113` `workflowRunId` check removed | `harness:corpus-guard.manifest.workflowRunId` | [red](0007b-real-request-corpus/mutations/m005.red.json) | [green](0007b-real-request-corpus/mutations/m005.green.json) | red |
| m006 | `.harness/CorpusGuard.Content.fs:255` address scan disabled | `harness:corpus-guard.email` | [red](0007b-real-request-corpus/mutations/m006.red.json) | [green](0007b-real-request-corpus/mutations/m006.green.json) | red |
| m007 | `.harness/CorpusGuard.Content.fs:231` JSON unescaping skipped | `harness:corpus-guard.email-escaped-nested` | [red](0007b-real-request-corpus/mutations/m007.red.json) | [green](0007b-real-request-corpus/mutations/m007.green.json) | red |
| m008 | `.harness/CorpusGuard.Prose.fs:96` user-text length floor reintroduced | `harness:corpus-guard.prose-user-text-40` | [red](0007b-real-request-corpus/mutations/m008.red.json) | [green](0007b-real-request-corpus/mutations/m008.green.json) | red |
| m009 | `.harness/CorpusRedaction.fs:155` run-time substitution disabled | `Ghcp.CodecTests.RedactorStructureTests.RunTimeValuesAreSubstitutedAndNeverLeak` | [red](0007b-real-request-corpus/mutations/m009.red.trx) | [green](0007b-real-request-corpus/mutations/m009.green.trx) | red |
| m010 | `.harness/CorpusGuard.Manifest.fs:52` `scratchDeleted` check removed | `harness:corpus-guard.manifest.scratchDeleted` | [red](0007b-real-request-corpus/mutations/m010.red.json) | [green](0007b-real-request-corpus/mutations/m010.green.json) | red |
| m012 | `tests/Ghcp.CodecTests/Fixtures/Corpus/messages/claude-code/read-two-1.out.chat.json:42` expected Chat body stream flag flipped | `Ghcp.CodecTests.CorpusTests.RequestMatchesOracle(claude-code, read-two-1)` | [red](0007b-real-request-corpus/mutations/m012.red.trx) | [green](0007b-real-request-corpus/mutations/m012.green.trx) | red |
| m013 | `tools/Ghcp.MockUpstream/MockIgnoredWriter.cs:54` `HEAD` counted under `GET` | `Ghcp.HostTests.CaptureMockExceptionTests.HeadRootIsServedAndCountedSeparatelyButNotRecorded` | [red](0007b-real-request-corpus/mutations/m013.red.trx) | [green](0007b-real-request-corpus/mutations/m013.green.trx) | red |
| m014 | `.harness/CorpusGuard.Manifest.fs:194` at-most-once check removed | `harness:corpus-guard.manifest.ignoredRequests-duplicate` | [red](0007b-real-request-corpus/mutations/m014.red.json) | [green](0007b-real-request-corpus/mutations/m014.green.json) | red |
| m015 | `.harness/CorpusGuard.Manifest.fs:142` any method accepted on `/` | `harness:corpus-guard.manifest.ignoredRequests-method` | [red](0007b-real-request-corpus/mutations/m015.red.json) | [green](0007b-real-request-corpus/mutations/m015.green.json) | red |
| m016 | `.harness/CorpusGuard.Prose.fs:126` filler exemption removed from the 200-byte branch | `harness:corpus-guard.filler-long` | [red](0007b-real-request-corpus/mutations/m016.red.json) | [green](0007b-real-request-corpus/mutations/m016.green.json) | red |
| m017 | `tools/Ghcp.MockUpstream/MockMessagesScript.cs:53` raw-target compare removed | `Ghcp.HostTests.CaptureMockExceptionTests.UnlistedRequestsAreRecordedUnservedAndNotCounted(GET, /·/, /·/)` | [red](0007b-real-request-corpus/mutations/m017.red.trx) | [green](0007b-real-request-corpus/mutations/m017.green.trx) | red |
| m018 | `.harness/CorpusGuard.Manifest.fs:168` zero probe count accepted | `harness:corpus-guard.manifest.ignoredRequests-count` | [red](0007b-real-request-corpus/mutations/m018.red.json) | [green](0007b-real-request-corpus/mutations/m018.green.json) | red |
| m019 | `.harness/CorpusCapture.fs:64` driver keeps served lines | `harness:corpus-capture.only-get-root` | [red](0007b-real-request-corpus/mutations/m019.red.json) | [green](0007b-real-request-corpus/mutations/m019.green.json) | red |
| m020 | `tools/Ghcp.MockUpstream/MockMessagesScript.cs:51` root-probe class removed | `Ghcp.HostTests.CaptureMockExceptionTests.GetRootIsServedAndCountedButNotRecorded` | [red](0007b-real-request-corpus/mutations/m020.red.trx) | [green](0007b-real-request-corpus/mutations/m020.green.trx) | red |

## Artifacts

`candidates.json`, `cli-install.json`, `capture-record.json`, `artifact-listing.json`,
`corpus-capture.log`, `count-thresholds.json`, `allowed-packages.json`, `selftest.json` and
`selftest-expected.json` sit next to this file; `probes/` holds the oracle generator that drove the
pinned reference.
