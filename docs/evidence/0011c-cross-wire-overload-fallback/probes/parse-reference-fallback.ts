import type * as TypeScript from 'typescript'
// Reads ghc-proxy's pinned fallback eligibility and runner sources with the TypeScript compiler API,
// verifies the pinned commit/file hashes and emits probes/reference-fallback.oracle.json.
// Invocation: bun parse-reference-fallback.ts (NODE_PATH or the pinned checkout supplies typescript).
import { createHash } from 'node:crypto'
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'

const script = fileURLToPath(import.meta.url)
const root = resolve(dirname(script), '../../../..')
const proxy = resolve(process.env.GHCP_PROXY_ROOT ?? 'Q:/.tools/temp/ghc-proxy-ee0b3d56')
const probes = 'docs/evidence/0011c-cross-wire-overload-fallback/probes'
const pinnedCommit = 'ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f'
const require = createRequire(join(proxy, 'package.json'))
const ts = (await import(pathToFileURL(require.resolve('typescript')).href)) as typeof TypeScript

const pinnedFiles: Record<string, string> = {
  'src/pipeline/runner.ts': '6f9e0a746154a9da08079150eef67c2bde056a1a51425bb223cefcd4692766c5',
  'src/pipeline/fallback-eligibility.ts': '993ea39d66982a94ecea336917a5216d38aba80e50f5e172fd7ae37ae5944048',
  'src/routes/chat-completions/fallback-eligibility.ts': '02942f88871001d6a5130567b548fc24dde31daa02a3dda7a58ba097f4b4adf0',
  'src/routes/chat-completions/strategy-registry.ts': '15e01299c26f98a898d2f44acbefe1544ac4a2dfce340c6f8f5b67a02cd3e7a0',
  'src/routes/messages/fallback-eligibility.ts': '2691d7d6f2b3fdb2b8d0761be26f9530c1751b751a6ee18296bbb3b561979120',
  'src/routes/messages/strategy-registry.ts': '27643afa9ba0c7271684a4f268dd093842f128235dd2e0eab2180ff9d1688f86',
  'src/routes/responses/fallback-eligibility.ts': '20eddd3e7b367b73349aea0694b7ad744606b816602a9137340817912fd98393',
  'src/routes/responses/capabilities.ts': 'e3c694c5e9864fb9ea4a51161592bf08beeee8d0a3511e40aca8159f0fa37f55',
  'src/routes/responses/strategy-registry.ts': '3638cd63b281f5fbaa01974be145f9e9f2a678ef04032691f43eed1e5307a2fb',
}

const git = (...args: string[]) => {
  const result = Bun.spawnSync(['git', '-C', proxy, ...args])
  if (result.exitCode !== 0) throw new Error(result.stderr.toString())
  return result.stdout.toString()
}
const ghcProxyCommit = git('rev-parse', 'HEAD').trimEnd()
const ghcProxyClean = git('status', '--porcelain', '-z') === ''
if (!ghcProxyClean || ghcProxyCommit !== pinnedCommit)
  throw new Error(`Reference checkout must be clean at ${pinnedCommit}; found ${ghcProxyCommit}, clean=${ghcProxyClean}`)

const source: Record<string, string> = {}
const pinned: { path: string, sha256: string }[] = []
for (const [relative, expected] of Object.entries(pinnedFiles)) {
  const bytes = readFileSync(join(proxy, relative))
  const sha256 = createHash('sha256').update(bytes).digest('hex')
  if (sha256 !== expected) throw new Error(`${relative} sha256 ${sha256} != pinned ${expected}`)
  pinned.push({ path: relative, sha256 })
  source[relative] = bytes.toString('utf8')
}

const parsed = new Map<string, TypeScript.SourceFile>()
for (const [relative, text] of Object.entries(source)) {
  parsed.set(relative, ts.createSourceFile(relative, text, ts.ScriptTarget.Latest, true, ts.ScriptKind.TS))
}

const walk = (node: TypeScript.Node, visit: (node: TypeScript.Node) => void) => {
  visit(node)
  ts.forEachChild(node, child => walk(child, visit))
}

const expressionName = (node: TypeScript.Expression): string | undefined => {
  if (ts.isIdentifier(node)) return node.text
  if (ts.isPropertyAccessExpression(node)) {
    const left = expressionName(node.expression)
    return left ? `${left}.${node.name.text}` : node.name.text
  }
  return undefined
}

const facts = new Map<string, {
  calls: Set<string>
  identifiers: Set<string>
  properties: Set<string>
  strings: Set<string>
  assignments: Set<string>
}>()
for (const [relative, file] of parsed) {
  const calls = new Set<string>()
  const identifiers = new Set<string>()
  const properties = new Set<string>()
  const strings = new Set<string>()
  const assignments = new Set<string>()
  walk(file, node => {
    if (ts.isCallExpression(node) || ts.isNewExpression(node)) {
      const call = expressionName(node.expression)
      if (call) calls.add(call)
    }
    if (ts.isIdentifier(node)) identifiers.add(node.text)
    if (ts.isPropertyAccessExpression(node)) {
      const property = expressionName(node)
      if (property) properties.add(property)
    }
    if (ts.isStringLiteralLike(node)) strings.add(node.text)
    if (ts.isBinaryExpression(node) && node.operatorToken.kind === ts.SyntaxKind.EqualsToken) {
      const left = expressionName(node.left)
      const right = expressionName(node.right)
      if (left && right) assignments.add(`${left}=${right}`)
    }
  })
  facts.set(relative, { calls, identifiers, properties, strings, assignments })
}

const allStrings = new Set<string>()
for (const entry of facts.values()) for (const value of entry.strings) allStrings.add(value)
const reasons = [...allStrings].filter(value => value.startsWith('unsupported-')).sort()
const requiredReasons = [
  'unsupported-endpoint',
  'unsupported-parallel-tools',
  'unsupported-reasoning',
  'unsupported-streaming',
  'unsupported-structured-output',
  'unsupported-thinking',
  'unsupported-tools',
  'unsupported-vision',
]
for (const reason of requiredReasons) {
  if (!reasons.includes(reason)) throw new Error(`Missing eligibility reason ${reason}`)
}

const messagesFallback = facts.get('src/routes/messages/fallback-eligibility.ts')!
if (!messagesFallback.strings.has('chat-completions') || !messagesFallback.strings.has('unsupported-structured-output'))
  throw new Error('Messages fallback eligibility does not pin the format-on-Chat rejection')

const responsesFallback = facts.get('src/routes/responses/fallback-eligibility.ts')!
const responsesCapabilities = facts.get('src/routes/responses/capabilities.ts')!
const structuredOutputRejection = responsesFallback.strings.has('unsupported-structured-output')
const responsesJsonObjectBridgeExemption = responsesFallback.strings.has('json_object')
  && responsesFallback.strings.has('responses-chat-completions')
  && structuredOutputRejection
if (!responsesCapabilities.strings.has('responses-chat-completions'))
  throw new Error('Responses capabilities does not name the responses-chat-completions strategy')

const runner = facts.get('src/pipeline/runner.ts')!
const hasCall = (suffix: string) =>
  [...runner.calls].some(name => name === suffix || name.endsWith('.' + suffix))
const appendsOverloadFallbackStep = runner.strings.has('OVERLOAD_FALLBACK')
  && runner.calls.has('appendModelStepInPlace')
const retryLimitPinned = runner.assignments.has('error.recovery.retryLimit=error.recovery.retryCount')
const singleFallbackDispatch = hasCall('prepareAttempt')
  && hasCall('claimFallback')
  && runner.identifiers.has('fallbackAttempt')
const targetExactLookup = hasCall('validateFallback')
  && hasCall('findById')
  && hasCall('checkFallbackTarget')
const disclosureFields = ['message', 'model', 'response'].filter(field =>
  runner.strings.has(field) || runner.identifiers.has(field))
const disclosesActualModel = hasCall('discloseActualModel')
  && hasCall('replaceKnownModelIdentity')
  && disclosureFields.length === 3
if (!appendsOverloadFallbackStep || !retryLimitPinned || !singleFallbackDispatch
  || !targetExactLookup || !disclosesActualModel || !responsesJsonObjectBridgeExemption) {
  throw new Error(JSON.stringify({
    appendsOverloadFallbackStep,
    retryLimitPinned,
    singleFallbackDispatch,
    targetExactLookup,
    disclosesActualModel,
    responsesJsonObjectBridgeExemption,
  }))
}

const oracle = {
  ghcProxyCommit,
  pinnedCommit,
  eligibility: {
    reasons,
    messagesFormatOnChatReason: 'unsupported-structured-output',
    unavailableStrategyReason: 'unsupported-endpoint',
    responsesJsonObjectBridgeExemption,
    responsesJsonObjectBridgeStrategy: 'responses-chat-completions',
  },
  fallback: {
    appendsOverloadFallbackStep,
    singleFallbackDispatch,
    retryLimitPinned,
    targetExactLookup,
    disclosesActualModel,
    disclosureFields,
  },
}

const wrote: string[] = []
const files: { path: string, sha256: string }[] = []
const save = (path: string, text: string) => {
  const target = resolve(root, path)
  mkdirSync(dirname(target), { recursive: true })
  const bytes = Buffer.from(text, 'utf8')
  writeFileSync(target, bytes)
  wrote.push(`wrote ${path}`)
  files.push({ path, sha256: createHash('sha256').update(bytes).digest('hex') })
}
const oraclePath = `${probes}/reference-fallback.oracle.json`
save(oraclePath, `${JSON.stringify(oracle, null, 2)}\n`)
const outPath = `${probes}/parse-reference-fallback.out.txt`
save(outPath, `wrote ${oraclePath}\n`)
save(`${probes}/parse-reference-fallback.manifest.json`, `${JSON.stringify({
  ghcProxyCommit,
  ghcProxyClean,
  bunVersion: Bun.version,
  pinned,
  files,
  inputs: [],
}, null, 2)}\n`)
console.log(JSON.stringify({
  script: 'parse-reference-fallback.ts',
  pinned: pinned.length,
  reasons: reasons.length,
  rules: Object.keys(oracle.fallback).length,
}))
