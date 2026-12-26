# 0007b - Recorded Claude Code request corpus

Status: Done (PR #28; r4 2026-12-24, Opus; r3 2026-12-19).
- Split from the r5 contract of Goal 0007 section H, after 0007a.
- Applies operator decisions Q1, Q3 and Q4, the corpus-blocker decision (a)+(b), and audit R-SELFTEST and R-COUNTS.
- r2 applies split review r1. r3 applies split review r2 and the operator decision on YamlDotNet (2026-12-19).
- r4 applies the operator decision of 2026-12-24: `HEAD /` joins `GET /` in the single listed root-probe exception,
  because the only cleanly installing CLI (2.1.100) probes with `HEAD /`. Nothing else is widened.
- There are no open operator questions.
Prerequisites:
- [0007a](0007a-canonical-ir-chat-translation.md) merged. It provides the Messages decoder, `WireSelector`, the Chat
  encoder, `Fixtures/Corpus/messages/synthetic/` with 28 synthetic cases, `CorpusTests`, `TrxCounters.fs`,
  `trx-counts`, `self-test --json`, `SelfTestCoverageTests`, `evidence-clauses --verify` and the J.10
  `parsers-only` rule.
- The **precursor PR** `chore: add corpus capture workflow` merged on `main`. It adds only
  `.github/workflows/corpus-capture.yml` (`workflow_dispatch`).
  - GitHub offers `workflow_dispatch` only for workflows on the default branch, so the workflow must exist on `main`.
  - The run is dispatched with `ref: <this goal's branch>`. GitHub then uses the workflow file and
    `build.fsx corpus-capture` from this branch, so the precursor only needs a valid skeleton.
  - **Precursor PR content.**
    - The workflow is triggered by `on: workflow_dispatch` only, with input `cli-version` (string, required, no
      default).
    - `permissions: contents: read`.
    - No `push`, `pull_request` or `schedule` trigger.
    - The `install` job has network. The `capture` job (`needs: install`) runs the driver under
      `unshare --net` + `setpriv`.
    - It passes `workflow-guard`: actions pinned by SHA, telemetry off, setup-dotnet pinned.
    - It must not carry the snapshot's two defects: the `2.1.100` input default, and the description "must start with
      --ignore-scripts".
    - The precursor's `capture` job may call `build.fsx corpus-capture`, which does not exist on `main`. This is
      expected; its PR body says so.

Branch from `main` after both prerequisites merge.
Design: [canonical-ir](../docs/design/canonical-ir.md) section 4 (fidelity rule 6; the field lists are checked against
real traffic), [harness-and-ci](../docs/design/harness-and-ci.md), AGENTS.md (security, egress, parsers-only automation,
no `.sh`/`.ps1`).
Starting implementation: snapshot `refs/wip/g0007-sol-1` (`eb4bd07`; the ref is local to the implementer host). It
has not been accepted. No pass condition refers to it. The split note names the files
that belong here: capture driver, environment checks, redactor, `corpus-guard` and its self-test, the mock
`--messages-script` mode, capture prompts and response script, scratch vocabulary, and the corpus-oracle generator.

## Why

0007a proves Messages -> Chat translation against ghc-proxy oracles over **synthetic** inputs only. A synthetic corpus
tests our own assumptions against themselves. This goal records what Claude Code actually sends and replays it offline.
That checks two things:
- the field lists (`SemanticFieldList`, `IgnoredFieldList`) against real traffic;
- the translated upstream body against ghc-proxy's, for every recorded request.

The first capture attempt (2026-12-19, WSL, `unshare --net`, non-root) produced nothing usable:
- Claude Code 2.1.352 did not start after an `--ignore-scripts` install (`claude --version` exited 126).
- Claude Code 2.1.100 ran and probed the capture mock with `GET /` (WSL attempt) and `HEAD /` (the workflow run), so
  the root-probe class below covers both methods. The driver correctly aborted on what was then unlisted and deleted
  the scratch tree.
- The tree was left with 28 synthetic and 0 real requests.

This goal fixes both causes and then records the corpus.

## Fixed decisions (operator, binding)

- **Q1.** There is no human capture. Claude Code runs headless (`claude -p`, scripted prompts) against a loopback-only
  mock. Tests replay the committed corpus offline.
- **Q3.**
  - Install and capture are separate steps. Install has network. Capture runs on Linux, as non-root, with networking
    denied (`unshare --net` with only `lo` up, or a `--network none` container).
  - Never record on Windows or macOS, and never with only environment-variable safeguards.
  - Registry changes are never committed.
  - The manifest records the CLI version and the enforcement method, and the guard parses the manifest.
- **Q4.**
  - Anthropic-authored prose is never committed: system text, tool descriptions and `input_schema` property
    descriptions.
  - Inside the sandbox, each prose leaf is replaced with deterministic filler of identical UTF-8 byte length. JSON
    shape, block count and `cache_control` placement stay as captured.
  - The manifest records each original leaf's sha256 and byte length.
  - Structural fields stay as captured: tool names, `input_schema` keywords and types, property names, `required`
    lists, and message and content block structure.
  - The unredacted capture never leaves the sandbox.
- **Blocker decision (a), extended 2026-12-24.** The capture mock answers the root probe `GET /` or `HEAD /` (Scope 2,
  exact) with a fixed response and never records it. This root-probe class is the only listed exception. Any other
  unlisted request still aborts the capture.
- **Blocker decision (b).** Capture runs through the `workflow_dispatch` job of `corpus-capture.yml`. The manifest
  records the pinned CLI version.

## Scope

### 1. Pinned CLI

- **Clean install.** A version installs cleanly when both of these hold in the workflow's `install` job (network on):
  - `npm install --global --ignore-scripts --prefix <job-local prefix> @anthropic-ai/claude-code@<version>` against
    the default public registry exits 0;
  - the installed `<prefix>/lib/node_modules/@anthropic-ai/claude-code/package.json`, parsed with STJ, has `name`
    equal to `@anthropic-ai/claude-code` and `version` equal to `<version>` (ordinal equality);
  - `<prefix>/bin/claude --version` exits 0. Its output is only a liveness check: it is recorded as `versionLine` and
    compared by exact string equality between install and capture, never tokenized.

  Install scripts are never enabled.
- **Choosing the pin.**
  - The implementer dispatches the workflow for candidate versions, newest published first, and pins the first that
    installs cleanly and completes a capture.
  - 2.1.352 is known to fail the clean-install test. 2.1.100 is known to install and run.
  - The pin goes in `tests/Ghcp.CodecTests/Fixtures/Corpus/capture/cli-pin.json` as `{name, version}`.
  - Each candidate tried is recorded in the evidence as `{version, installExit, versionExit, outcome}`, read from the
    job's `cli-install.json` artifacts.
- **What the install job writes.** `cli-install.json` holds:
  - `name` and `version`, copied from the installed `package.json` (STJ);
  - `integrity`: npm's `integrity` for the installed tarball, read from the installed package's lockfile metadata with
    STJ;
  - `versionLine`: the `claude --version` output;
  - `installExit` and `versionExit`.
  The job uploads the prefix plus that file as an artifact.

### 2. Capture mock (`tools/Ghcp.MockUpstream --messages-script <file>`)

- **Binding and serving.**
  - It binds `127.0.0.1` only.
  - It answers `POST /v1/messages` (stream and non-stream, Anthropic SSE) and `POST /v1/messages/count_tokens` from the
    committed `capture/response-script.json`: tool_use turns for the scripted tool steps, then `end_turn` text.
  - It writes each served request's method, path and body as one JSONL line through `MockCaptureWriter`, with
    `served: true`.
- **The root-probe exception, exact.** It applies only when all four hold:
  - the request method is `GET` or `HEAD` (ordinal, case-sensitive; `head /` is not listed);
  - `HttpRequest.Path.Value` is the one-character string `/`;
  - `IHttpRequestFeature.RawTarget` is the one-character string `/` as well, because Kestrel removes dot-segments
    before `Path.Value`: `GET /./`, `GET /.`, `GET /x/..` and `HEAD /x/..` reach the app as `/` and stay unlisted;
  - `HttpRequest.QueryString.HasValue` is false.

  Operator decision (2026-12-24): `HEAD /` joins `GET /` in this single class, because the pinned CLI probes with it.
  Nothing else about the exception changes.

  Such a request gets `200`, `content-type: text/plain; charset=utf-8` and the empty body. It is **not** written to
  the capture JSONL, so it never enters the corpus and never counts toward the `realUnique`/`allUnique` minimums. On
  each such request the mock increments that method's counter and rewrites `capture/ignored.json` atomically (temp
  file + `File.Move` overwrite) as
  `{schema:1, ignored:[{method:"GET", path:"/", count:n}, {method:"HEAD", path:"/", count:m}]}`, with one entry per
  method that was probed, in that order. The file is never written on shutdown, so its content does not depend on how
  the process ends. A served request outside those two methods is a programmer error and the mock throws.
- **Everything else is unlisted.** That includes `HEAD /x`, `GET /x`, `POST /`, `GET /?x=1`, `HEAD /?x=1`, `GET //`,
  `GET /./`, `HEAD /x/..`, `get /`, `head /`, `GET /v1/models`, any other path, and a non-POST to a served path. An
  unlisted request gets `404` and is written to the JSONL with `served: false`, its method and its raw target as sent.
  The body is not written.
- **Driver rule.** The capture driver parses the JSONL with STJ. It aborts the run (exit 1, nothing published) if any
  line has `served: false`, and it lists each such method and path.
- **Manifest.** The driver copies `ignored.json` into the manifest's `ignoredRequests` field, counts included: each
  entry carries a positive integer `count`, and the array equals the `ignored` array of the `ignored.json` that
  `capture-record.json` lists by sha256.

### 3. Capture driver (`dotnet fsi build.fsx corpus-capture --cli <path> --out <dir> --method <m>`)

- **Workflow.** The `capture` job runs the driver as in `corpus-capture.yml`:
  - `sudo unshare --net -- sh -ec 'ip link set lo up; exec setpriv --reuid=<uid> --regid=<gid> --init-groups -- env -i
    PATH=... HOME=<scratch> USER=user LOGNAME=user ... dotnet fsi build.fsx corpus-capture ...'`;
  - `needs: install`; the CLI prefix arrives as an artifact;
  - the mock is restored and built with network **before** the namespace is entered.
- **Preconditions.** The driver refuses to capture unless all of these hold. Each is checked through an API, never by
  parsing command output:
  - `OperatingSystem.IsLinux()`;
  - `Environment.IsPrivilegedProcess` is false;
  - `NetworkInterface.GetAllNetworkInterfaces()` lists only loopback interfaces in the `Up` state;
  - a TCP connect to `192.0.2.1:9` fails within 500 ms.

  It writes the enforcement record `{method, uid, interfacesUp, egressProbe: {target, result, elapsedMs}}`.
- **Run environment.**
  - Scratch project and a fresh Claude config directory, in the OS temp dir, with synthetic files only. The files are
    generated from `capture/scratch-vocabulary.json`.
  - The scratch repo has `user.name=user`, `user.email=user@example.invalid` and no remote.
  - `USER` and `LOGNAME` are `user` in the `env -i` environment.
  - `ANTHROPIC_BASE_URL=http://127.0.0.1:<port>`.
  - A dummy API key value generated at run time and never written.
  - `CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC=1`, `DISABLE_TELEMETRY=1`, `DISABLE_AUTOUPDATER=1`.
  - No proxy variables.
  - Each scripted prompt runs as `claude -p <prompt> --output-format json`.
- **Version checks.** The driver checks that the `claude --version` line equals `cli-install.json`'s `versionLine`,
  and that `cli-install.json`'s `version` equals `cli-pin.json`'s `version`.
- **Prompts** (`capture/prompts.json`, non-sensitive text). They cover at least:
  - a plain question;
  - tool use (Read, Write, Edit, Bash, Grep, Glob; single and multi-step);
  - parallel tool calls;
  - tool error results;
  - thinking (`MAX_THINKING_TOKENS`, and a "think hard" prompt);
  - images (a synthetic PNG read through the Read tool, and one passed in the prompt);
  - long context (a file of at least 200 KB read in chunks);
  - a subagent (Task/Agent);
  - the default family model ids Claude Code sends, and the explicit `--model` ids `claude-sonnet-5` (chat-only) and
    `claude-opus-5.5`;
  - whatever startup, quota and `count_tokens` calls Claude Code makes on its own.
- **Redaction (Q4, inside the sandbox, before anything is written to `--out`).** The F# redactor streams each body
  through `Utf8JsonReader` -> `Utf8JsonWriter` (`JavaScriptEncoder.UnsafeRelaxedJsonEscaping`) and copies untouched
  tokens with `WriteRawValue`. It changes values in these ways and no other:
  - **Run-time values.** An ordinal substitution replaces each run-time value: scratch root, temp root, real home, real
    user name, machine name, the dummy key, and the scratch-repo git SHAs. The SHAs come from `git rev-list --all`,
    one per line, validated with `Convert.FromHexString`. The replacements are `/workspace/project`, `/home/user`,
    `user`, `host.invalid`, `REDACTED` and one fixed 40-hex value.
  - **Image data.** Each image `source.data` becomes the fixed 1x1 PNG.
  - **Prose.** Each leaf at `/system` (string form), `/system/<i>/text` and `/tools/<i>/description`, and each
    `description` member under `/tools/<i>/input_schema`, becomes filler. The filler is the ASCII sequence
    `ghcp-filler ` repeated and truncated to the leaf's original UTF-8 byte length.
  - **Client-injected text, at any length.** These also become filler with a `prose` entry:
    - every user-turn text leaf that is not exactly a scripted prompt;
    - every `tool_result` text leaf with a token that fails the guard's token rule (below).

    Before the first capture, check the Read tool-result format. Line-number prefixes (`<n>` plus an arrow) can make
    every Read result fail the token rule. That is safe but loses real samples. If it happens, add the prefix form to
    the token rule as a number, record the change, and record `proseBlocksReplaced`.
  - JSON shape, block count, **block order** and `cache_control` placement are unchanged.
  - **Structural check (in the sandbox).** Before any write, the redactor parses the raw and the redacted body with
    `JsonDocument`. It asserts that the two trees have identical structure: the same property names in the same order,
    the same array lengths and the same value kinds. Every leaf that is not a prose pointer and not a run-time
    substitution must be byte-equal. A mismatch fails the run.
  - **Checks.**
    - A capture-time `JsonDocument` pass fails the run if any decoded string still contains a run-time value.
    - A redactor unit test asserts that a body with no run-time value and no prose pointer comes out byte-identical.
  - **Raw data stays in the sandbox.**
    - The scratch root holds the raw bodies. The driver deletes it with `Directory.Delete(recursive: true)`, then
      writes `capture-record.json` into `--out` as `{schema:1, scratchDeleted, rawFilesWritten:0, outFiles:[{path,
      sha256}]}`. `scratchDeleted` is the result of `!Directory.Exists(scratchRoot)`. `outFiles` lists every file the
      driver wrote under `--out`.
    - The manifest copies `scratchDeleted`.
    - The capture job uploads only `--out` (`corpus-capture-redacted`: `messages/`, `count_tokens/`, `ignored.json`,
      `capture-record.json`) and the log (`corpus-capture-log`). The install job uploads `corpus-capture-cli` (`cli.tar` + `cli-install.json`).
- **Layout** (all under `tests/Ghcp.CodecTests/Fixtures/Corpus/`):
  - `capture/{prompts,response-script,scratch-vocabulary,cli-pin}.json`;
  - `messages/claude-code/<case>.json` with `<case>.meta.json`, `<case>.oracle.json` and `<case>.out.chat.json`;
  - `count_tokens/claude-code/<case>.json` (input for 0007d);
  - the 0007a `messages/synthetic/` tree, unchanged;
  - `corpus-manifest.json`.

  The manifest is the single home of provenance. Its fields:
  - `producer`;
  - `cliPackage: {name, version, integrity}`;
  - `captureDate`;
  - `os: "linux"` and `rid`;
  - `enforcement` (the record above);
  - `workflowRunId` (non-null);
  - `promptsSha256`;
  - `redactionRules`;
  - `prose: [{file, pointer, originalSha256, originalBytes}]`;
  - `proseBlocksReplaced: {<file>: n}`;
  - `ignoredRequests`;
  - `counts: {<folder>: n}`;
  - `files: [{path, sha256}]`;
  - `scratchDeleted`.

  There is no README.

### 4. `corpus-guard` (`.harness/CorpusGuard.fs`, group `guards`)

`dotnet fsi build.fsx corpus-guard --json <path>` writes `{schema:1, realUnique, allUnique, files, findings:[{rule,
path, pointer, message}]}`. `gate --json` embeds the same object in the guard's entry. The guard runs four checks.

1. **Manifest** (`corpus-guard.manifest.<field>`). The guard parses the manifest with STJ and requires all of these:
   - `producer` equals the string `cliPackage.name + "@" + cliPackage.version` (ordinal equality);
   - `scratchDeleted` is `true`;
   - `cliPackage.version` equals `cli-pin.json`'s `version`;
   - `os` is `linux` and `rid` starts with `linux-`;
   - `enforcement.method` is in {`unshare-net`, `container-network-none`};
   - `enforcement.uid` is a positive integer;
   - `enforcement.interfacesUp` is exactly `["lo"]`;
   - `egressProbe.target` is `192.0.2.1:9`, with `result` in {`unreachable`, `timeout`, `refused`};
   - `workflowRunId` is a positive integer;
   - `ignoredRequests` lists only `{method:"GET", path:"/"}` and `{method:"HEAD", path:"/"}`, each at most once (the
     listed root-probe class of Scope 2), each with a positive integer `count`, and the array equals the `ignored`
     array of the `ignored.json` that `capture-record.json` lists by sha256;
   - `promptsSha256` matches `capture/prompts.json`;
   - `files` names every **request** file under `**/claude-code/` exactly once, with a matching sha256. Request files
     are the recorded bodies; the `.meta.json`, `.oracle.json` and `.out.chat.json` sidecars are derived from them and
     are not listed — the same rule `realUnique` already follows;
   - `counts` equals the per-folder **request**-file counts, so `counts["messages/claude-code"]` is the corpus case
     count that `CorpusTests` replays;
   - `prose` is non-empty when any `claude-code/` file has `system` or `tools`.
2. **Prose** (`corpus-guard.prose`, `.prose-unlisted`, `.prose-tool-result`).
   - Every leaf at a prose pointer is pure filler. It has a `prose` entry with that `file` and `pointer`, and its byte
     length equals the entry's `originalBytes`.
   - Every `prose` entry points at an existing leaf.
   - **No length floor for the two client-text classes** (`corpus-guard.prose-user-text`,
     `.prose-tool-result`). The guard mirrors the redactor:
     - every user-turn text leaf either equals a `prompts.json` string or is filler with a `prose` entry;
     - every `tool_result` text leaf either passes the token rule or is filler with a `prose` entry.
   - Any other string leaf over 200 UTF-8 bytes in a `claude-code/` file is a finding unless one of these holds:
     - it is filler;
     - it equals a string in `prompts.json` or `response-script.json`;
     - it is `tool_result` content whose every token passes the token rule.
   - **Token rule.** A token passes if it is a vocabulary word (ordinal), a number (`Double.TryParse`, invariant), a
     path whose segments start with `/workspace/project`, or filler.
3. **Content.** The guard reads every file under `tests/*/Fixtures/Corpus/`.
   - A file that is not JSON fails (`non-json`).
   - **Walk.** The guard walks every property name and string leaf with its JSON Pointer, after unescaping. A decoded
     leaf that parses as a JSON object or array is walked recursively.
   - **Tokens.** Each leaf is split into tokens by an F# `Rune` scanner, at Unicode whitespace and the delimiters
     ``"'`()<>[]{},;=|``. Trailing `.`, `:`, `!` and `?` are trimmed from each token.
   - **Classes.** Every token, and each of its `@`-split and `:`-split parts, goes through all of these classes:
     - `host`: `Uri.TryCreate`, plus the `ssh://` form for scp-style tokens. A non-empty host must be `localhost`, a
       loopback literal, `host.invalid` or `example.com|org|net|invalid`, and `userinfo` must be empty, `user` or `git`.
     - `email`: `MailAddress.TryCreate`; the only allowed address is `user@example.invalid`.
     - `home-path`: a path segment sequence `[<drive>:] Users <x>`, `home <x>` with `x != user`, or `root` at the start.
     - `key-prefix`: credential prefixes from a typed table built by concatenation, so no credential-shaped literal is
       committed.
     - `jwt`: three base64url parts whose first part decodes to JSON with `alg`.
     - `auth-header`: an `authorization` or `x-api-key` member whose value is not `REDACTED`.
     - `blob`: a base64 or hex token of 32 or more characters, except the fixed PNG at `/source/data`.
4. **Minimum** (`corpus-guard.minimum`).
   - `realUnique` is the number of distinct SHA-256 values over the committed bytes of
     `messages/claude-code/*.json` request files (sidecars excluded).
   - `allUnique` is the same over `messages/claude-code/` and `messages/synthetic/` together.
   - The guard fails unless `realUnique >= 40` **and** `allUnique >= 50`.
   - A missing manifest or a missing `messages/claude-code/` directory is a `minimum` finding as well as a `manifest`
     finding, so the 0007a state can never pass.

The guard uses no regex and no gitleaks.

### 5. Replay and field lists

- **Replay.** `CorpusTests` (from 0007a) also enumerates `messages/claude-code/`. For each case it checks three things:
  - (a) 0 unexpected 400s; each expected 400 is listed in `meta.json` with its `SemanticFieldList` entry;
  - (b) every dropped field is counted as `lossy_field_ignored:<path>` or a named lossy effect;
  - (c) the encoded upstream body equals the oracle modulo listed deltas. The oracle is generated by
    `probes/generate-corpus-oracles.ts` from the committed redacted body, by driving ghc-proxy.

  The display name carries `claude-code` or `synthetic`.
- **Field lists.** Every key that occurs in a recorded body and is on neither list is added to `IgnoredFieldList` or
  `SemanticFieldList`, with a reason and a ghc-proxy file:line. The 0007a completeness test fails until that is done.
- **Layout test.** `CorpusLayoutTests` asserts:
  - every file sits in a layout folder;
  - every `synthetic/` `meta.json` has `source: "synthetic"`;
  - every `claude-code/` `meta.json` has `source: "claude-code"`.

  `SyntheticCorpusLayoutTests` stays alongside it with two tests scoped to the synthetic tree (every synthetic
  `meta.json` declares `source: "synthetic"`, and only cases under `messages/synthetic/` do) so 0007a's frozen
  `SyntheticCorpusLayout*` count threshold of 2 keeps matching a real class. 0007b's own item 6 list and
  `count-thresholds.json` are unchanged.
- **Provenance.** `TranslationOracleProvenanceTests` covers the new oracle files and the `generate-corpus-oracles`
  manifest. It pins the same ghc-proxy commit as 0007a (`ee0b3d5`).

## Done when

**Shared clauses.** These are 0007a's, unchanged:
- **R-COUNTS.** TRX `Counters/@passed` is read with `XDocument` by `TrxCounters.fs`, and `trx-counts` applies the
  thresholds file `docs/evidence/0007b-real-request-corpus/count-thresholds.json`.
  - The item fails on a missing TRX, `@failed` > 0, a count below its threshold, or a filter that matches 0 tests.
  - `CountThresholdsTests` asserts that the file equals the item 6 list. That list is extracted from this goal file by
    `parse-mutation-plan.ts` through mdast, into `count-thresholds.oracle.json`.
  - 0007b parameterizes the goal path of `parse-mutation-plan.ts` and `MutationPlanTests`, which 0007a hard-wires to
    its own file, so both goals' plans are checked.
- **R-SELFTEST.** `self-test --json <path>` is parsed with STJ, every named case must be `pass`, and a zero-match
  filter exits 1.
- Console text is never parsed.

1. **Gate and CI.**
   - `gate --json` exits 0, and every check has `status` `pass`.
   - In `corpus-guard`'s embedded object, `findings` is empty, `realUnique >= 40` and `allUnique >= 50`. The evidence
     records both numbers, copied from that JSON.
   - PR CI on the final head has `conclusion` `success` for every job, read with `gh run view <id> --json
     jobs,conclusion`.
   - The capture `workflow_dispatch` run is read with `gh run view <workflowRunId> --json conclusion,headSha,event`
     and parsed with STJ. It has `event` `workflow_dispatch`, `conclusion` `success`, and a run id equal to the
     manifest's `workflowRunId`.
   - That run's `headSha` must be an ancestor of the PR head (`git merge-base --is-ancestor`, exit code).
   - **After a rebase** that makes `headSha` a non-ancestor, the capture is re-run. There is no exemption.
   - **Precursor PR (mechanical).** `gh pr view <precursor#> --json files,baseRefName,mergedAt` is parsed with STJ and
     must have all of these:
     - `files[].path` is exactly `[".github/workflows/corpus-capture.yml"]`;
     - `baseRefName` is `main`;
     - `mergedAt` is non-null.
   - **Workflow shape.** `CaptureWorkflowTests` (HostTests, JIT) parses `corpus-capture.yml` on the PR head with
     `YamlDotNet`'s representation model. **Operator decision (2026-12-19).** `YamlDotNet` is allowed as a
     test-only package in `tests/Ghcp.HostTests`. It is never referenced by an AOT executable or by CodecTests;
     HostTests run JIT only. Goal 0002f, which is pending the merge of 0002d (its goal file exists only on branch
     `feat/0002d-structured-guards`, `b3c4e83`), also plans `YamlDotNet` for the harness.
     - Whichever of 0007b and 0002f lands first adds the `Directory.Packages.props` `PackageVersion` entry and the
       `aot-and-dependencies.md` row (consumers: HostTests and/or harness).
     - The other goal reuses that exact version and extends the row's consumer list. It never adds a second entry.
     - Lockfiles are regenerated with `dotnet restore --force-evaluate`.
     - 0007b extends `HarnessBaselineTests`' allowlist: its `allowed-packages.json` is `["YamlDotNet"]`, unless 0002f
       landed first, in which case it is `[]`. It never deletes the test.
     - `CaptureWorkflowTests` parses `Directory.Packages.props` with `XDocument`, and asserts there is exactly one
       `PackageVersion Include="YamlDotNet"`. It also parses `tests/Ghcp.CodecTests/packages.lock.json` with STJ and
       asserts it has no `YamlDotNet` key.

     The test asserts:
     - `on` has the single key `workflow_dispatch`;
     - `permissions` equals `{contents: read}`;
     - the `cli-version` input has no `default`;
     - `capture.needs` is `install`;
     - the `install` job's `upload-artifact` step named `corpus-capture-cli` has a `path` list containing both
       `cli.tar` and `cli-install.json`, so they are uploaded together.
   - **Artifact scope.** `docs/evidence/0007b-real-request-corpus/artifact-listing.json` records the entries of the
     capture run's artifacts. The run has exactly three artifact names, and any other name fails:
     - `corpus-capture-cli`: built by the `install` job before capture, so it carries no capture data. Its entries must
       be exactly `cli.tar` and `cli-install.json`. The workflow uploads `cli-install.json` beside `cli.tar` rather than
       inside it.
     - `corpus-capture-redacted`: the redacted `--out` tree.
     - `corpus-capture-log`: the capture log.

     The listing is written by `dotnet fsi build.fsx corpus-capture --list-artifacts <runId>`. That command reads
     `gh api repos/{owner}/{repo}/actions/runs/<id>/artifacts` (STJ), downloads each zip and enumerates it with
     `ZipArchive`.

     `CorpusProvenanceTests` asserts:
     - the artifact names are exactly those three;
     - every entry of `corpus-capture-redacted` is under the Scope 3 layout paths, is `capture-record.json` or is
       `ignored.json`;
     - `corpus-capture-log` holds exactly one file, the log;
     - `corpus-capture-cli` holds exactly `cli.tar` and `cli-install.json`;
     - `capture-record.json` has `scratchDeleted: true` and `rawFilesWritten: 0`;
     - its `outFiles` sha256 values equal the committed files.
2. **The minimum must-fail (the operator's check).** Each self-test case below runs `corpus-guard` on a temp copy of
   the corpus tree and reads its `--json` output.

   | Self-test case | Corpus tree in the temp copy | Expected guard result |
   |---|---|---|
   | `corpus-guard.minimum.synthetic-only` | the 0007a state: no `claude-code/`, no manifest, 28 synthetic | fails; `realUnique` 0, `allUnique` 28, `minimum` finding |
   | `corpus-guard.minimum.39-real` | 39 distinct recorded bodies plus the 28 synthetic | fails on `minimum` |
   | `corpus-guard.minimum.40-real-49-unique` | 40 distinct recorded bodies plus 9 synthetic | fails on `minimum` |
   | `corpus-guard.minimum.duplicates` | 41 recorded files with only 39 distinct sha256 | fails on `minimum` |
   | `corpus-guard.minimum.at-threshold` | 40 distinct recorded plus 10 synthetic, consistent manifest | passes; `realUnique` 40, `allUnique` 50 |

   Each of these cases has `status` `pass` in `selftest.json`.
3. **The root-probe must-fail.**
   - **HostTests `CaptureMockExceptionTests`.** These start the mock's `--messages-script` mode on loopback with a
     temp capture dir, then parse the capture JSONL and `ignored.json` with STJ.
     - `GET /` returns 200 with an empty body. No JSONL line is written, and `ignored.json` counts 1 for `GET`.
     - `HEAD /` returns 200 with an empty body. No JSONL line is written, and `ignored.json` counts `HEAD` separately;
       after one `GET /` and two `HEAD /` probes the file holds exactly `[{GET,1},{HEAD,2}]`.
     - Each of `HEAD /x`, `GET /x`, `POST /`, `GET /?x=1`, `HEAD /?x=1`, `GET //`, `GET /./`, `HEAD /x/..`, `get /`,
       `head /`, `GET /v1/models` and `PUT /v1/messages` writes exactly one `served: false` line with that method and
       its raw target, and leaves `ignored.json` unchanged. It is one test case per request, at least 12.
     - `HEAD /` passes only while the listed exception exists: removing the `HEAD` branch from `Serves` makes that
       case fail with `404`, which is the red log below.
   - **Driver self-test.** The cases `corpus-capture.unlisted.<name>` feed the driver's JSONL check one `served: false`
     line per request above and expect abort with that method and path listed: `head-subpath`, `get-subpath`,
     `post-root`, `get-root-query`, `head-root-query`, `double-slash`, `dot-segment`, `dot-dot-segment`,
     `lowercase-get`, `lowercase-head`, `models`, `put-messages`. `corpus-capture.only-get-root` feeds only served
     lines and expects no abort. All are `pass`.
   - **Red log (0002c mutation on this goal's head).** The mutation changes the served predicate in
     `tools/Ghcp.MockUpstream/MockMessagesScript.cs` back to `post && path is MessagesPath or CountPath` (no root-probe
     exception). This is the r5 rule; on the snapshot it is line 50.
     - Red: the `GET /` and `HEAD /` cases of `CaptureMockExceptionTests` fail.
     - Green: restored.

     This is the item 7 row "the exception removed". The local-only snapshot ref plays no part in it.
4. **Capture provenance.**
   - **Install.** `docs/evidence/0007b-real-request-corpus/cli-install.json` is the capture run's artifact. It parses
     with `installExit` 0 and `versionExit` 0, and its `version` equals the manifest's `cliPackage.version` and
     `cli-pin.json`'s `version`. Checked by `CorpusProvenanceTests` (STJ).
   - **Capture log.** The capture log from the same run is committed for humans; no check reads it. The four
     precondition results are in the manifest's `enforcement` record, checked by `corpus-guard` check 1 (Manifest).
   - **Candidates.** `candidates.json` lists every version tried, with the fields of Scope 1. Checked by
     `CorpusProvenanceTests`.
5. **Self-test cases at `pass`** (R-SELFTEST). `docs/evidence/0007b-real-request-corpus/selftest-expected.json` is a
   **hand-committed contract literal** containing the exact names listed below. It is never generated from the
   harness.
   - The `parsers-only.<file>` set uses the same rule as 0007a: `git diff --name-only -z --diff-filter=AM
     <merge-base> C` (NUL-split), restricted to `.harness/`, `tests/` and `tools/`. Added files are checked whole;
     modified files are checked for their added or changed members.
   - `SelfTestCoverageTests` asserts that every literal name is present with `pass`, and that the floors hold:
     - 8 content classes + 2 escaped variants;
     - >= 9 manifest cases;
     - the 5 minimum cases by exact name;
     - >= 12 `corpus-capture.unlisted.*` cases.
   - Mutation row: removing a class from `CorpusGuard.fs` makes `SelfTestCoverageTests` fail.
   - `corpus-guard.<class>` for `non-json`, `host`, `email`, `home-path`, `key-prefix`, `jwt`, `auth-header` and
     `blob`, plus 2 JSON-escaped variants (`\u0040`, `\\Users\\`).
   - One `corpus-guard.manifest.<field>` per planted manifest field, at least 11:
     - `enforcement.method` = `env-flags`;
     - `os` = `windows`;
     - `uid` = 0;
     - `interfacesUp` with `eth0`;
     - `producer` not equal to `name@version`;
     - `scratchDeleted` false;
     - `workflowRunId` null;
     - `ignoredRequests` with `HEAD /x` (an unlisted path), `corpus-guard.manifest.ignoredRequests-method`
       (`POST /`), a `count` of 0 (`corpus-guard.manifest.ignoredRequests-count`), and a second entry duplicating
       `GET /` (`corpus-guard.manifest.ignoredRequests-duplicate`), on top of the clean case
       `corpus-guard.manifest.root-probes` (`GET /` + `HEAD /`, no finding);
     - a capture byte edited.
   - `corpus-guard.clean`.
   - `corpus-guard.filler-long`: a clean 40-case tree whose every body carries one >200-byte pure-filler leaf outside
     the prose pointers, and no finding, so the 200-byte branch keeps its filler exemption.
   - The five separator plants: a backtick-quoted home path, a `url=` host, an email followed by `.`, a
     `git@<host>:` form, and a doubly escaped email inside nested JSON.
   - The four prose plants: one filler character changed, a `prose` entry removed, a 201-byte unlisted leaf, and an
     `originalBytes` mismatch.
   - `corpus-guard.prose-tool-result` (201-byte and 40-byte non-vocabulary `tool_result`),
     `corpus-guard.prose-user-text` (40-byte non-prompt user-turn text), `corpus-guard.scratch-deleted` (`false`
     planted), and `corpus-guard.machine-name`.
   - The five `minimum` cases of item 2.
   - The `corpus-capture.*` cases of item 3.
   - `parsers-only.<file>` for every new or changed harness, test and tool file.
6. **Filtered counts (R-COUNTS; each at least):**
   - CodecTests `CorpusTests` **75**, where `@passed` counts both kinds. `CorpusTests` also asserts that its
     `claude-code` case count equals `counts["messages/claude-code"]` in the manifest.
   - CodecTests `CorpusLayout*` **3**.
   - CodecTests `CorpusProvenance*` **3**.
   - CodecTests `TranslationOracleProvenance*` **3**.
   - CodecTests `FidelityLists*` **6**.
   - HostTests `CaptureMockException*` **15**.
   - HostTests `CaptureWorkflow*` **1**.
   - CodecTests `CorpusCountThresholds*` **1**.
   - CodecTests `CorpusSelfTestCoverage*` **1**.
   - CodecTests `CorpusClauses*` **1**.
   - CodecTests `RedactorStructure*` **3**: identity on a clean body, structural equality after prose fill, and
     run-time value substitution.

   The minimum itself is enforced by the guard's `realUnique` and `allUnique` (item 1), not by these test counts.
7. **Test quality.** One mutation id per entry. `MutationPlanTests` (from 0007a) parses the plan, and every result is
   `caught`.

   | Area | Mutation each must catch |
   |---|---|
   | Minimum | the threshold compare changed from `>=` to `>`; `allUnique` computed over files, not sha256; synthetic counted as real |
   | Root-probe exception | exception removed (the r5 served rule, the item 3 red log); the `HEAD` branch removed on its own; method compare made case-insensitive; query-string check removed; `HEAD /x` accepted; the raw-target compare removed (so `GET /./` and `HEAD /x/..` are accepted); the exception written to the JSONL; `HEAD` counted under `GET`'s counter or one probe counted twice; driver abort on `served: false` removed |
   | Manifest | `enforcement.method` check removed; `workflowRunId` null accepted; `cliPackage.version` vs `cli-pin.json` check removed; the `ignoredRequests` at-most-once check removed; any method accepted on `/`; the filler exemption on the 200-byte branch removed |
   | Content | one class removed (its plant passes); JSON unescaping skipped (an escaped plant passes) |
   | Prose | filler length off by one; `cache_control` dropped from a replaced block; block order changed; a tool `description` left verbatim; the `prose-unlisted` threshold check removed; a length floor reintroduced on user-turn/`tool_result` text (the 40-byte plant passes); the structural raw-vs-redacted check removed |
   | Provenance | `scratchDeleted` check removed; an artifact entry outside the layout accepted; an extra artifact name accepted; `package.json` version compare removed; a threshold lowered in `count-thresholds.json` |
   | Replay | a corpus oracle byte edited; a capture byte edited (manifest sha) |

8. **Evidence.** `docs/evidence/0007b-real-request-corpus.md` plus its directory, in the 0002c layout. `evidence-guard`
   passes.
   - The corpus summary is generated from the manifest and the guard JSON: counts per kind, expected 400s, lossy paths
     seen, `producer`, `enforcement.method`, `workflowRunId` and `ignoredRequests`.
   - `clauses.json` and `clauses.check.json` (a local receipt: `runId` null, no fabricated run id) follow 0007a's
     shape; `CorpusClausesTests` validates the map and the receipt (the shared `evidence-clauses --verify` harness
     is 0007a-only). The allowed paths are `docs/evidence/`, `goals/0007b-real-request-corpus.md`,
     `docs/design.md` and `.harness/evidence-frozen.txt`.
   - Merge: the squash title is `feat: Goal 0007b <title> (#N)`; `Done` becomes the first word of `Status:` and of
     the goal-table cell; `0007b-real-request-corpus` is appended to `.harness/evidence-frozen.txt`.
9. **Design edits (same PR).**
   - harness-and-ci.md: `corpus-capture`, `corpus-guard` (with `--json`), and `corpus-capture.yml`
     (`workflow_dispatch` only; install job with network, capture job in `unshare --net` + `setpriv`; the root-probe
     exception for the `GET /`/`HEAD /` root probe).
   - canonical-ir.md section 4: the corpus is the recorded Claude Code corpus at the pinned version, plus 0007a's
     synthetic cases.
   - design.md: the goal-table cell is updated at merge.
10. **Failure control.**
    - **Stop at the start** and report if any of these holds:
      - either prerequisite has not merged;
      - `workflow_dispatch` is not offered for `corpus-capture.yml`;
      - the repository cannot run Actions jobs.
    - **No clean version.** If no candidate version installs cleanly, stop and report the candidates table. Whether to
      allow install scripts is an operator decision.
    - **Other unlisted requests.** If the pinned CLI makes an unlisted request other than a listed root probe (`GET /` or `HEAD /`), the run aborts.
      Report the method and path, and do not widen the exception: only the operator can add an entry.
    - **Short corpus.** If the run yields fewer than 40 distinct recorded bodies, extend `prompts.json` (non-sensitive
      text) and re-run. Never add synthetic requests to `claude-code/`, and never lower the thresholds.
    - **Enforcement.** If an enforcement precondition fails, nothing is recorded, and there is no fallback to
      environment-variable isolation or to a non-Linux host. A local Linux run may be used for development, but the
      committed corpus must come from the workflow run (`workflowRunId` non-null).
    - **Prose.** If the redactor's prose classification fills most `tool_result` blocks, it is still safe. Record the
      per-file `proseBlocksReplaced` counts, and continue only if the 40/50 minimum still holds.
    - After the start, take and record reversible defaults. End with a report that pairs each item above with its
      evidence.
11. **Size.** About 10-12 h, after review r1 added the structural checks. The snapshot's driver, redactor, guard and mock mode exist. The new work is:
    - the `GET /` exception and its tests (1 h);
    - the minimum rule and its plants (1 h);
    - pin selection and workflow runs (1-2 h, not counting wait);
    - fixing the redactor and vocabulary against the first real capture (2 h);
    - corpus oracles and field-list completion (1.5 h);
    - artifact listing, workflow test and structural redactor check (2 h);
    - mutations and evidence (2 h).

## Change log

- **r7 (2026-12-26, PR #28 fix round 4).**
  - P1-2: `CorpusSelfTestCoverageTests` no longer compares the frozen `parsers-only.*` literal to the live
    `git diff merge-base..HEAD` set (that check only held on the open PR branch and would fail every later PR
    after the squash merge). It now asserts that `selftest-parsers-only.json` equals the literal and that every
    listed file exists; the self-test cases prove each file is an enumerated parser-rule source.
  - P2-1: item 8 records the 0007b clause receipt mechanism (`clauses.check.json` local receipt +
    `CorpusClausesTests`); the shared `evidence-clauses --verify` harness covers 0007a only.
  - P1-1: `using` order in `CorpusCountThresholdsTests.cs` fixed for `dotnet format --verify-no-changes`.
- **r6 (2026-12-26, PR #28 fix round 3).** Completed Done-when items 5-8 and cleared the r2 review blockers:
  - P1-B: restored 0007a's `CountThresholdsTests.ThresholdsMatchContract` unchanged and added the separate
    `CorpusCountThresholdsTests` with its own `CorpusCountThresholds` row, comparing 0007b's
    `count-thresholds.json` to the mdast-extracted `probes/count-thresholds.oracle.json`.
  - P1-A item 5: `selftest-expected.json` lists `parsers-only.<file>` for every changed harness, test and tool
    file; `CorpusSelfTestCoverageTests` checks 0007b's literal and its changed-source set; `selftest.json` is
    regenerated from the full passing run. `corpus-json.pointer-escapes` joins `SelfTestCorpus.caseNames`.
  - P1-A item 6: `.github/workflows/ci.yml` has the `Capture Goal 0007b filtered test counts` step; the oracle
    and local `counts.json` are committed.
  - P1-A item 7: `probes/parse-mutation-plan.ts` emits `mutation-plan.json` with all 34 goal rows; the evidence
    table records all 34 ids with red/green logs and descriptors, and `MutationPlanTests` checks both goals' plans.
  - P1-A item 8: `clauses.json` and the local `clauses.check.json` receipt are committed; `CorpusClausesTests`
    checks the map and receipt.
  - P2-1 disclosure: the 0007a probe files `probes/aot-rows.json` (adding `YamlDotNet`) and
    `parse-aot-rows.manifest.json` changed vs `fa372972` through the documented package mechanism in `cb61d6c`;
    `cb61d6c` regenerated `aot-rows.json` byte-identically and the manifest differs only in the host `bunVersion`
    field. `YamlDotNet` is documented in `docs/design/aot-and-dependencies.md`; no unrelated row was removed.
    Because this round restored main's duplicate `Microsoft.CodeAnalysis.BannedApiAnalyzers` row (P2-1), the
    stock `parse-aot-rows.ts` now stops on that pre-existing duplicate ID; `parse-mutation-plan.ts` and
    `generate-corpus-oracles.ts` regenerate byte-identically.
  - P2-2: `ProjectCompilation.fs` retains the recorded primitive digests; the two added digests need the #29
    authorizer's acknowledgement.
  - P3: abort-path scratch cleanup, malformed `ignored.json` as a guard finding, per-leaf unescape, and the
    redactor's per-proof failure report are fixed and covered. 0007a's frozen clause/test name
    `SyntheticCorpusLayoutTests.FilesAreOnlyUnderMessagesSynthetic` no longer applies to a real corpus; the
    frozen name is left with its 0007d precedent note, and `SyntheticCorpusLayoutTests` keeps two tests (the
    duplicate `EveryMetadataFileDeclaresSyntheticSource` is retained so 0007a's frozen threshold of 2 holds).
  - The evidence document is refreshed to base `fa372972`, repo `github.com/wxxb789/ghcp`, and the current run
    numbers; the local host still cannot fetch `MsalRuntime`, so the full Codec run has the 46 pre-existing
    `MsalRuntime` failures noted there.
- **r5 (2026-12-26, operator Option A after PR #28 CI).** 0007a's frozen `SyntheticCorpusLayout*` count threshold
  (2) stays enforced in CI, so `SyntheticCorpusLayoutTests` is restored alongside `CorpusLayoutTests` (2 tests
  scoped to the synthetic tree and its delegation) instead of being replaced; `CorpusLayoutTests` keeps its 3
  tests and this goal's item 6 list and `count-thresholds.json` stay unchanged. 0007a's frozen evidence, goal,
  thresholds, oracle and mutation logs are untouched. The branch also merges `origin/main` at `fa372972`
  (Goals 0007d and 0009) so the PR head includes the current base.
- **r4 (2026-12-24, operator decision).** The pinned CLI 2.1.100 is the only candidate that installs cleanly and it
  probes the mock with `HEAD /`, which the r3 text listed as unlisted; the capture aborted with nothing published.
  `HEAD /` now belongs to the same single listed root-probe exception as `GET /`: answered `200` with an empty body,
  counted separately in `ignored.json`, never recorded, never counted toward `realUnique`/`allUnique`. Nothing else is
  widened: `HEAD /x`, `GET /x`, `POST /`, `GET /?x=1`, `HEAD /?x=1`, `GET //`, `get /`, `head /`, `GET /v1/models`
  and a non-`POST` to a served path still abort. The must-fail tests, the `ignoredRequests` check, the self-test case
  names and the counts of items 3, 5 and 6 are updated; the CLI pin stays `2.1.100`.
- **r3 (2026-12-19, Opus).** Split reviews r2 and r3.
  - r3 P3-4: `--list-artifacts` sentence moved; `CaptureWorkflowTests` asserts the CLI artifact paths.
  - r3 P3-5: Status revision.
  - P1-1: the operator's YamlDotNet coordination with 0002f; `HarnessBaselineTests` allowlist.
  - P2-3: `parsers-only` uses `AM` with a member scope, the same as 0007a.
  - P2-4: exact artifact names and entries.
  - P3-1 and P3-2: the decision is recorded in Status; 0002f is named as pending the merge of 0002d.
- **r2 (2026-12-19, Opus).** Split review r1.
  - P2-3: the `GET /` must-fail is a 0002c mutation on this head.
  - P2-4: no length floor for user-turn and `tool_result` text; 40-byte plants added.
  - P2-5: `capture-record.json` and `artifact-listing.json` (ZipArchive).
  - P2-6: the precursor PR is checked through `gh pr view --json`; workflow clauses restored with `CaptureWorkflowTests`.
  - P2-7: version read from `package.json`; `producer` checked by exact equality.
  - P2-9: thresholds tied to this file.
  - P1-2: the self-test list is a literal.
  - P3-2: check reference corrected.
  - P3-5 e-h: block order, structural raw-vs-redacted check, scratch-repo identity, `--model` ids, Read-prefix note.
  - P3-6: `ignored.json` written per request.
  - P3-7: goal path parameterized.
  - P3-8: the snapshot is not part of any pass condition.
  - P3-9: a rebase forces a re-capture.

## Out of scope

- Translation behavior (0007a).
- count_tokens counting over the recorded `count_tokens/` inputs (0007d).
- Codex, Cursor and `ghc-search` captures (0009/0010).
- Rewriting existing regex-based guards.
