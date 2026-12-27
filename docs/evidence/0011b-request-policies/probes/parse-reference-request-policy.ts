import type * as TypeScript from 'typescript'
// Reads ghc-proxy's pinned request-policy sources with the TypeScript compiler API, verifies the
// pinned commit/file hashes and emits probes/reference-policy.oracle.json.
// Invocation: bun parse-reference-request-policy.ts (the pinned checkout supplies typescript).
import { createHash } from 'node:crypto'
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'

const script = fileURLToPath(import.meta.url)
const root = resolve(dirname(script), '../../../..')
const proxy = resolve(process.env.GHCP_PROXY_ROOT ?? 'Q:/.tools/temp/ghc-proxy-ee0b3d56')
const probes = 'docs/evidence/0011b-request-policies/probes'
const pinnedCommit = 'ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f'
const require = createRequire(join(existsSync(join(proxy, 'package.json')) ? proxy : root, 'package.json'))
const ts = (await import(pathToFileURL(require.resolve('typescript')).href)) as typeof TypeScript

const pinnedPaths = [
  'src/transform/parameter-filter.ts',
  'src/transform/context-management.ts',
  'src/transform/responses-input.ts',
  'src/transform/responses-upstream.ts',
  'src/translator/responses/anthropic-to-responses.ts',
  'src/state/config-store.ts',
  'src/ingest/validation/anthropic-messages.ts',
  'src/routes/messages/count-tokens-handler.ts',
]
const pinnedHashes = [
  'e7f23588099ef28c85f3826a4acddfd050d2c383fd33057f0591ed8eb71c6b7f',
  'e1151d70b04941b0840590e126be71427f0fa21a2d2d661d9519d343b42c5313',
  'b3afa813a9f31471277004f0392a07bfbe3a0e7cf188d85afa3c5cb8263761df',
  'fc42ea92965b05a8466b3feef1f0dd35cbb91dd56355502baa9cf356dfdced00',
  'b42efbb464c7405c4ff05b6978d18799deaa3824322b7faf642d3fc64f16cb60',
  '0920e68f17427a862580b2ce0ba2e099899bbb2b817ab8a4c5cf5a59a6c709f0',
  'b9971abd7dae7496c358068a5e74734fb50f3aaf39a3d038fb8a01068a01e313',
  '153505dbb4336f77b21e37470108c612b0b164d7b47eb1f9c28c148a79531dd1',
]
const pinnedFiles = Object.fromEntries(pinnedPaths.map((path, index) => [path, pinnedHashes[index]!]))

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

const functionNode = (file: string, name: string): TypeScript.FunctionDeclaration => {
  const tree = parsed.get(file)!
  let found: TypeScript.FunctionDeclaration | undefined
  walk(tree, node => {
    if (ts.isFunctionDeclaration(node) && node.name?.text === name) found = node
  })
  if (!found) throw new Error(`${file}: function ${name} missing`)
  return found
}

const variableInitializer = (file: string, name: string): TypeScript.Expression => {
  const tree = parsed.get(file)!
  let found: TypeScript.Expression | undefined
  walk(tree, node => {
    if (!ts.isVariableDeclaration(node) || !ts.isIdentifier(node.name) || node.name.text !== name) return
    if (!node.initializer) throw new Error(`${file}: ${name} has no initializer`)
    found = node.initializer
  })
  if (!found) throw new Error(`${file}: variable ${name} missing`)
  return found
}

const stringLiterals = (node: TypeScript.Node): string[] => {
  const values: string[] = []
  walk(node, child => {
    if (ts.isStringLiteral(child) || ts.isNoSubstitutionTemplateLiteral(child)) values.push(child.text)
  })
  return values
}

const uniqueInOrder = (values: string[]): string[] => [...new Set(values)]

const numberLiteral = (node: TypeScript.Node): number => {
  if (!ts.isNumericLiteral(node)) throw new Error(`expected numeric literal, got ${node.getText()}`)
  return Number(node.text)
}

const callName = (node: TypeScript.Expression): string | undefined => {
  if (ts.isIdentifier(node)) return node.text
  if (ts.isPropertyAccessExpression(node)) return `${node.expression.getText()}.${node.name.text}`
  return undefined
}

const callNames = (node: TypeScript.Node): string[] => {
  const names: string[] = []
  walk(node, child => {
    if (ts.isCallExpression(child)) {
      const name = callName(child.expression)
      if (name) names.push(name)
    }
  })
  return names
}

// ---- context-management.ts ----
const defaultCompactThreshold = numberLiteral(variableInitializer('src/transform/context-management.ts', 'DEFAULT_COMPACT_THRESHOLD'))
const compactThresholdRatio = numberLiteral(variableInitializer('src/transform/context-management.ts', 'COMPACT_THRESHOLD_RATIO'))
if (defaultCompactThreshold !== 50_000 || compactThresholdRatio !== 0.9)
  throw new Error(`Unexpected thresholds ${defaultCompactThreshold}/${compactThresholdRatio}`)
const compactionItemStrings = stringLiterals(functionNode('src/transform/context-management.ts', 'isCompactionInputItem'))
if (!compactionItemStrings.includes('compaction')) throw new Error('compaction item matcher missing')

// ---- responses-upstream.ts ----
const shapeBody = functionNode('src/transform/responses-upstream.ts', 'shapeResponsesUpstreamPayload')
const shapeCalls = uniqueInOrder(callNames(shapeBody)).filter(name =>
  ['compactInputByLatestCompaction', 'stripPhaseFromInputMessages', 'applyContextManagement',
   'applyResponsesParameterFilters', 'clampResponsesOutputTokens'].includes(name))
const expectedShapeCalls = [
  'compactInputByLatestCompaction',
  'stripPhaseFromInputMessages',
  'applyContextManagement',
  'applyResponsesParameterFilters',
  'clampResponsesOutputTokens',
]
if (shapeCalls.join(',') !== expectedShapeCalls.join(','))
  throw new Error(`Unexpected shape order ${shapeCalls.join(',')}`)
const shapeEffects = uniqueInOrder(stringLiterals(shapeBody).filter(value => value.startsWith('responses.')))
const expectedShapeEffects = [
  'responses.input_compacted',
  'responses.phase_filtered',
  'responses.context_management',
  'responses.parameter_filter',
  'responses.output_tokens_raised',
]
if (shapeEffects.join(',') !== expectedShapeEffects.join(','))
  throw new Error(`Unexpected shape effects ${shapeEffects.join(',')}`)
let deletesStream = false
walk(shapeBody, node => {
  if (ts.isDeleteExpression(node) && node.expression.getText(parsed.get('src/transform/responses-upstream.ts')!).includes('stream'))
    deletesStream = true
})
if (!deletesStream) throw new Error('stream null removal missing')

// ---- parameter-filter.ts ----
const defaultReasoningParams = stringLiterals(
  variableInitializer('src/transform/parameter-filter.ts', 'DEFAULT_REASONING_UNSUPPORTED_PARAMS'))
if (defaultReasoningParams.join(',') !== 'temperature,top_p')
  throw new Error(`Unexpected default params ${defaultReasoningParams.join(',')}`)
const exemptionStrings = stringLiterals(
  variableInitializer('src/transform/parameter-filter.ts', 'REASONING_PARAM_EXEMPTIONS'))
const resolveParamsCalls = uniqueInOrder(callNames(
  functionNode('src/transform/parameter-filter.ts', 'resolveStrippedResponsesParams')))

// ---- anthropic-messages.ts ----
const validationTree = parsed.get('src/ingest/validation/anthropic-messages.ts')!
const toolReferenceMessage = uniqueInOrder(stringLiterals(validationTree))
  .find(value => value.includes('acceptToolReference'))
if (toolReferenceMessage !== 'tool_reference blocks require acceptToolReference in config.json')
  throw new Error(`Unexpected tool_reference message: ${toolReferenceMessage}`)
if (!stringLiterals(validationTree).includes('tool_reference'))
  throw new Error('tool_reference type literal missing')

// ---- anthropic-to-responses.ts ----
const effortCandidate = functionNode('src/translator/responses/anthropic-to-responses.ts', 'resolveEffortCandidate')
const effortLiterals = uniqueInOrder(stringLiterals(effortCandidate))
// Includes the type-level indexed accesses ResponsesPayload['reasoning'] and ['effort'].
const expectedEffortLiterals = ['reasoning', 'effort', 'disabled', 'none', 'adaptive', 'medium', 'enabled']
if (effortLiterals.join(',') !== expectedEffortLiterals.join(','))
  throw new Error(`Unexpected effort candidate literals ${effortLiterals.join(',')}`)
const reasoningConfigCalls = uniqueInOrder(callNames(
  functionNode('src/translator/responses/anthropic-to-responses.ts', 'resolveResponsesReasoningConfig')))
if (!reasoningConfigCalls.includes('clampResponsesEffort'))
  throw new Error('clampResponsesEffort call missing')

// ---- config-store.ts ----
const storeTree = parsed.get('src/state/config-store.ts')!
const storeMethods: string[] = []
const storeIdentifiers: string[] = []
walk(storeTree, node => {
  if (ts.isMethodDeclaration(node) && ts.isIdentifier(node.name)) storeMethods.push(node.name.text)
  if (ts.isIdentifier(node) && node.text.startsWith('DEFAULT_')) storeIdentifiers.push(node.text)
})
const requiredMethods = [
  'getReasoningEffort',
  'isToolReferenceAccepted',
  'isAutoCompactResponsesInputEnabled',
  'isContextManagementEnabled',
  'isContextManagementModel',
  'getResponsesParameterFilters',
  'shouldReplaceDefaultParameterFilters',
]
for (const method of requiredMethods) {
  if (!storeMethods.includes(method)) throw new Error(`config-store method ${method} missing`)
}
const storeDefaults = uniqueInOrder(storeIdentifiers).sort()

// ---- responses-input.ts ----
const phaseStrings = uniqueInOrder(stringLiterals(
  functionNode('src/transform/responses-input.ts', 'stripPhaseFromInputMessages')))
if (!phaseStrings.includes('message') || !phaseStrings.includes('phase'))
  throw new Error(`Unexpected phase strip literals ${phaseStrings.join(',')}`)

// ---- count-tokens-handler.ts ----
const countTokensStrings = stringLiterals(parsed.get('src/routes/messages/count-tokens-handler.ts')!)
if (!countTokensStrings.includes('anthropic-count-tokens'))
  throw new Error('anthropic-count-tokens ingest missing')

const oracle = {
  ghcProxyCommit,
  ghcProxyClean,
  bunVersion: Bun.version,
  pinned,
  compactThreshold: { default: defaultCompactThreshold, ratio: compactThresholdRatio },
  compactionItemType: 'compaction',
  shapeOrder: expectedShapeCalls.map(name => name.replace('compactInputByLatestCompaction', 'compaction')),
  shapeCalls,
  shapeEffects,
  parameterFilter: {
    defaultParams: defaultReasoningParams,
    exemptionStrings,
    resolveCalls: resolveParamsCalls,
    ghcpDelta: 'the *-codex top_p exemption is deleted (decision 16)',
  },
  toolReference: {
    message: toolReferenceMessage,
    type: 'tool_reference',
  },
  reasoningEffort: {
    candidateLiterals: effortLiterals,
    clampsInTranslator: true,
  },
  configStore: {
    methods: [...storeMethods].sort(),
    defaults: storeDefaults,
  },
  phaseStripLiterals: phaseStrings,
  countTokensIngestProtocol: 'anthropic-count-tokens',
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
const oraclePath = `${probes}/reference-policy.oracle.json`
save(oraclePath, `${JSON.stringify(oracle, null, 2)}\n`)
const outPath = `${probes}/parse-reference-request-policy.out.txt`
save(outPath, `wrote ${oraclePath}\n`)
save(`${probes}/parse-reference-request-policy.manifest.json`, `${JSON.stringify({
  ghcProxyCommit,
  ghcProxyClean,
  bunVersion: Bun.version,
  pinned,
  files,
  inputs: [],
}, null, 2)}\n`)
console.log(JSON.stringify({ script: 'parse-reference-request-policy.ts', pinned: pinned.length, shapeChecks: shapeCalls.length }))
