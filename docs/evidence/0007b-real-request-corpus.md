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
- `CodecTests CorpusTests` 75 passed. `CorpusLayoutTests` 3, `CorpusProvenanceTests` 3,
  `TranslationOracleProvenanceTests` 3, `CountThresholdsTests` 1, `FidelityListsTests` 13,
  `RedactorStructureTests` 3, `SelfTestCoverageTests` 1.
- `HostTests CaptureMockExceptionTests` 15, `CaptureWorkflowTests` 1.
- `self-test` PASS; `selftest.json` is the JSON of the full run and `selftest-expected.json` is the
  hand-committed list of names the contract requires.
- `source-literal-guard.clean` PASS over 432 scoped files.
- Pre-existing, unrelated: `CodecTests` 45 `MsalRuntime` failures (the host has no
  `artifacts/msalruntime` package) and one `HostTests` failure of the same cause.

## Mutation proofs

Each pair is one changed physical line, restored byte-for-byte (sha256 compared) before the green
rerun. TUnit rows use a class-scoped `--treenode-filter` with `--output detailed`; harness rows run
`dotnet fsi build.fsx self-test --filter-prefix <case>`. Logs are in
`docs/evidence/0007b-real-request-corpus/mutations/`.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| m001 | [real minimum lowered](../.harness/CorpusGuard.fs#L162 "`.harness/CorpusGuard.fs:162`") | `corpus-guard.minimum.39-real` | [red](0007b-real-request-corpus/mutations/m001.red.txt) | [green](0007b-real-request-corpus/mutations/m001.green.txt) | red |
| m002 | [distinct bodies counted as files](../.harness/CorpusGuard.fs#L160 "`.harness/CorpusGuard.fs:160`") | `corpus-guard.minimum.duplicates` | [red](0007b-real-request-corpus/mutations/m002.red.txt) | [green](0007b-real-request-corpus/mutations/m002.green.txt) | red |
| m003 | [`HEAD` branch removed from the served rule](../tools/Ghcp.MockUpstream/MockMessagesScript.cs#L51 "`tools/Ghcp.MockUpstream/MockMessagesScript.cs:51`") | `Ghcp.HostTests.CaptureMockExceptionTests.HeadRootIsServedAndCountedSeparatelyButNotRecorded` | [red](0007b-real-request-corpus/mutations/m003.red.txt) | [green](0007b-real-request-corpus/mutations/m003.green.txt) | red |
| m004 | [path compare made a length compare](../tools/Ghcp.MockUpstream/MockMessagesScript.cs#L52 "`tools/Ghcp.MockUpstream/MockMessagesScript.cs:52`") | `Ghcp.HostTests.CaptureMockExceptionTests.UnlistedRequestsAreRecordedUnservedAndNotCounted(GET, //, //)` and `(HEAD, /x, /x)` | [red](0007b-real-request-corpus/mutations/m004.red.txt) | [green](0007b-real-request-corpus/mutations/m004.green.txt) | red |
| m005 | [`workflowRunId` check removed](../.harness/CorpusGuard.Manifest.fs#L108 "`.harness/CorpusGuard.Manifest.fs:108`") | `corpus-guard.manifest.workflowRunId` | [red](0007b-real-request-corpus/mutations/m005.red.txt) | [green](0007b-real-request-corpus/mutations/m005.green.txt) | red |
| m006 | [address scan disabled](../.harness/CorpusGuard.Content.fs#L205 "`.harness/CorpusGuard.Content.fs:205`") | `corpus-guard.email` | [red](0007b-real-request-corpus/mutations/m006.red.txt) | [green](0007b-real-request-corpus/mutations/m006.green.txt) | red |
| m007 | [JSON unescaping skipped](../.harness/CorpusGuard.Content.fs#L186 "`.harness/CorpusGuard.Content.fs:186`") | `corpus-guard.email-escaped-nested` | [red](0007b-real-request-corpus/mutations/m007.red.txt) | [green](0007b-real-request-corpus/mutations/m007.green.txt) | red |
| m008 | [user-text length floor reintroduced](../.harness/CorpusGuard.Prose.fs#L92 "`.harness/CorpusGuard.Prose.fs:92`") | `corpus-guard.prose-user-text-40` | [red](0007b-real-request-corpus/mutations/m008.red.txt) | [green](0007b-real-request-corpus/mutations/m008.green.txt) | red |
| m009 | [`cache_control` dropped by the redactor](../.harness/CorpusRedaction.fs#L170 "`.harness/CorpusRedaction.fs:170`") | `Ghcp.CodecTests.RedactorStructureTests.CleanBodyRedactsToIdenticalBytes` | [red](0007b-real-request-corpus/mutations/m009.red.txt) | [green](0007b-real-request-corpus/mutations/m009.green.txt) | red |
| m010 | [`scratchDeleted` check removed](../.harness/CorpusGuard.Manifest.fs#L52 "`.harness/CorpusGuard.Manifest.fs:52`") | `corpus-guard.manifest.scratchDeleted` | [red](0007b-real-request-corpus/mutations/m010.red.txt) | [green](0007b-real-request-corpus/mutations/m010.green.txt) | red |
| m011 | [workflow contents permission widened](../.github/workflows/corpus-capture.yml#L12 "`.github/workflows/corpus-capture.yml:12`") | `Ghcp.HostTests.CaptureWorkflowTests.WorkflowShapeMatchesTheContract` | [red](0007b-real-request-corpus/mutations/m011.red.txt) | [green](0007b-real-request-corpus/mutations/m011.green.txt) | red |
| m012 | [expected Chat body stream flag flipped](../../tests/Ghcp.CodecTests/Fixtures/Corpus/messages/claude-code/read-two-1.out.chat.json#L1 "`tests/Ghcp.CodecTests/Fixtures/Corpus/messages/claude-code/read-two-1.out.chat.json:1`") | `Ghcp.CodecTests.CorpusTests.RequestMatchesOracle(claude-code, read-two-1)` | [red](0007b-real-request-corpus/mutations/m012.red.txt) | [green](0007b-real-request-corpus/mutations/m012.green.txt) | red |
| m013 | [`HEAD` counted under `GET`](../tools/Ghcp.MockUpstream/MockIgnoredWriter.cs#L54 "`tools/Ghcp.MockUpstream/MockIgnoredWriter.cs:54`") | `Ghcp.HostTests.CaptureMockExceptionTests.HeadRootIsServedAndCountedSeparatelyButNotRecorded` | [red](0007b-real-request-corpus/mutations/m013.red.txt) | [green](0007b-real-request-corpus/mutations/m013.green.txt) | red |
| m014 | [at-most-once check removed](../.harness/CorpusGuard.Manifest.fs#L189 "`.harness/CorpusGuard.Manifest.fs:189`") | `corpus-guard.manifest.ignoredRequests-duplicate` | [red](0007b-real-request-corpus/mutations/m014.red.txt) | [green](0007b-real-request-corpus/mutations/m014.green.txt) | red |
| m015 | [any method accepted on `/`](../.harness/CorpusGuard.Manifest.fs#L137 "`.harness/CorpusGuard.Manifest.fs:137`") | `corpus-guard.manifest.ignoredRequests-method` | [red](0007b-real-request-corpus/mutations/m015.red.txt) | [green](0007b-real-request-corpus/mutations/m015.green.txt) | red |
| m016 | [filler exemption removed from the 200-byte branch](../.harness/CorpusGuard.Prose.fs#L123 "`.harness/CorpusGuard.Prose.fs:123`") | `corpus-guard.filler-long` | [red](0007b-real-request-corpus/mutations/m016.red.txt) | [green](0007b-real-request-corpus/mutations/m016.green.txt) | red |
| m017 | [raw-target compare removed](../tools/Ghcp.MockUpstream/MockMessagesScript.cs#L53 "`tools/Ghcp.MockUpstream/MockMessagesScript.cs:53`") | `Ghcp.HostTests.CaptureMockExceptionTests.UnlistedRequestsAreRecordedUnservedAndNotCounted(GET, /·/, /·/)` and `(HEAD, /x/··, /x/··)` | [red](0007b-real-request-corpus/mutations/m017.red.txt) | [green](0007b-real-request-corpus/mutations/m017.green.txt) | red |
| m018 | [zero probe count accepted](../.harness/CorpusGuard.Manifest.fs#L163 "`.harness/CorpusGuard.Manifest.fs:163`") | `corpus-guard.manifest.ignoredRequests-count` | [red](0007b-real-request-corpus/mutations/m018.red.txt) | [green](0007b-real-request-corpus/mutations/m018.green.txt) | red |
| m019 | [driver keeps served lines](../.harness/CorpusCapture.fs#L50 "`.harness/CorpusCapture.fs:50`") | `corpus-capture.only-get-root` | [red](0007b-real-request-corpus/mutations/m019.red.txt) | [green](0007b-real-request-corpus/mutations/m019.green.txt) | red |
| m020 | [root-probe class removed](../tools/Ghcp.MockUpstream/MockMessagesScript.cs#L51 "`tools/Ghcp.MockUpstream/MockMessagesScript.cs:51`") | `Ghcp.HostTests.CaptureMockExceptionTests.GetRootIsServedAndCountedButNotRecorded` and `HeadRootIsServedAndCountedSeparatelyButNotRecorded` | [red](0007b-real-request-corpus/mutations/m020.red.txt) | [green](0007b-real-request-corpus/mutations/m020.green.txt) | red |

## Artifacts

`candidates.json`, `cli-install.json`, `capture-record.json`, `artifact-listing.json`,
`corpus-capture.log`, `count-thresholds.json`, `allowed-packages.json`, `selftest.json` and
`selftest-expected.json` sit next to this file; `probes/` holds the oracle generator that drove the
pinned reference.
