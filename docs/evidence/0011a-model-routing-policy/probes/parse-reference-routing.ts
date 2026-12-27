import type * as TypeScript from 'typescript'
// Reads ghc-proxy's pinned model routing sources with the TypeScript compiler API, verifies the
// pinned commit/file hashes and emits probes/reference-routing.oracle.json.
// Invocation: bun parse-reference-routing.ts (NODE_PATH or the pinned checkout supplies typescript).
import { createHash } from 'node:crypto'
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'

// typescript lives in the ghc-proxy checkout's node_modules, selected at runtime by GHCP_PROXY_ROOT.
const typescriptRequire = createRequire(import.meta.url)
const script = fileURLToPath(import.meta.url)
const root = resolve(dirname(script), '../../../..')
const proxy = resolve(process.env.GHCP_PROXY_ROOT ?? 'Q:/.tools/temp/ghc-proxy-ee0b3d56')
const probes = 'docs/evidence/0011a-model-routing-policy/probes'
const pinnedCommit = 'ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f'
const require = createRequire(join(proxy, 'package.json'))
const ts = (await import(pathToFileURL(require.resolve('typescript')).href)) as typeof TypeScript
void typescriptRequire

const pinnedFiles: Record<string, string> = {
  'src/transform/model-rewrite.ts': 'ffc2cfba3b40a1782ba933ceb15859764becc7be0c352f7c0f346ddca1994126',
  'src/transform/request-model-policy.ts': '96b9eac5605a55a6718d5d56ad4836c379851ff0cab332189b51621f2a2d5cd8',
  'src/transform/resolve-model.ts': '5ad785cea024f9d82eaf25093426ab0394c5a6567c3451147786becffb05622a',
  'src/transform/constants.ts': 'ef34876a59b29c8cff4ea5c6e5dae8a9a2d3ac4a59bc9b9a19c050c6dafb178c',
  'src/lib/model-resolver.ts': 'd84a32023e1cfdc4a0a5747a02eb1a377c845f1e6db8bceeb3fba6c016d2c30a',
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

const variableInitializer = (file: string, name: string) => {
  const tree = parsed.get(file)!
  let found: TypeScript.Node | undefined
  walk(tree, node => {
    if (ts.isVariableDeclaration(node) && ts.isIdentifier(node.name) && node.name.text === name) {
      found = node.initializer
    }
  })
  return found
}

const literalText = (node: TypeScript.Node | undefined): string => {
  if (!node) throw new Error('Missing literal node')
  if (ts.isStringLiteral(node) || ts.isNoSubstitutionTemplateLiteral(node)) return node.text
  return node.getText()
}

// ---- request-model-policy.ts: compact prefix + check order ----
const compactPrefix = literalText(variableInitializer('src/transform/request-model-policy.ts', 'COMPACT_SYSTEM_PROMPT_START'))
if (compactPrefix !== 'You are a helpful AI assistant tasked with summarizing conversations')
  throw new Error(`Unexpected compact prefix: ${compactPrefix}`)

const policyTree = parsed.get('src/transform/request-model-policy.ts')!
let canRouteBody: TypeScript.Block | undefined
walk(policyTree, node => {
  if (ts.isFunctionDeclaration(node) && node.name?.text === 'canRouteToSmallModel') canRouteBody = node.body
})
if (!canRouteBody) throw new Error('canRouteToSmallModel function missing')
const compactChecks: string[] = []
walk(canRouteBody, node => {
  if (ts.isForOfStatement(node) && node.expression.getText(policyTree).includes('originalEndpoints')) {
    compactChecks.push('endpoints')
  }
  if (ts.isIfStatement(node)) {
    const condition = node.expression.getText(policyTree)
    if (condition.includes('payload.tools?.length')) compactChecks.push('tools')
    if (condition.includes('payload.thinking')) compactChecks.push('thinking')
    if (condition.includes('hasVisionInput(payload)')) compactChecks.push('vision')
  }
})
const expectedChecks = ['endpoints', 'tools', 'thinking', 'vision']
if (compactChecks.join(',') !== expectedChecks.join(','))
  throw new Error(`Compact check order ${compactChecks.join(',')} != ${expectedChecks.join(',')}`)

// ---- constants.ts: context beta regex ----
const betaRegexLiteral = variableInitializer('src/transform/constants.ts', 'CONTEXT_BETA_RE')
if (!betaRegexLiteral || !ts.isRegularExpressionLiteral(betaRegexLiteral))
  throw new Error('CONTEXT_BETA_RE regex literal missing')
const betaRegexText = betaRegexLiteral.text
if (!betaRegexText.startsWith('/') || !betaRegexText.endsWith('/')) throw new Error(`Unexpected regex literal ${betaRegexText}`)
const contextBetaRegex = betaRegexText.slice(1, -1)
if (contextBetaRegex !== '^context-\\d+[km]-') throw new Error(`Unexpected context beta regex ${contextBetaRegex}`)

// ---- model-rewrite.ts: glob semantics ----
const rewriteTree = parsed.get('src/transform/model-rewrite.ts')!
let globTemplate = ''
const globRegexes: string[] = []
walk(rewriteTree, node => {
  if (ts.isRegularExpressionLiteral(node)) globRegexes.push(node.text)
  if (ts.isTemplateExpression(node)) globTemplate = node.getText(rewriteTree)
})
const globSource = source['src/transform/model-rewrite.ts']
const glob = {
  anchored: globTemplate.startsWith('`^') && globTemplate.endsWith('$`'),
  starReplacement: globTemplate.includes('.*'),
  metacharactersLiteral: globSource.includes('GLOB_SPECIAL_RE')
    && globSource.includes("replace(GLOB_SPECIAL_RE, '\\\\$&')")
    && globRegexes.some(text => text.includes('[') && text.includes('\\\\')),
  noStarExact: globSource.includes('pattern === value'),
}
if (!glob.anchored || !glob.starReplacement || !glob.metacharactersLiteral || !glob.noStarExact)
  throw new Error(`Unexpected glob semantics: ${JSON.stringify(glob)}`)

// ---- resolve-model.ts: transform order ----
const resolveSource = source['src/transform/resolve-model.ts']
const rewriteIndex = resolveSource.indexOf('applyModelRewrite(')
const policyIndex = resolveSource.indexOf('applyMessagesModelPolicy(')
const lookupIndex = resolveSource.indexOf('modelCache.findById(')
if (rewriteIndex < 0 || policyIndex < 0 || lookupIndex < 0 || !(rewriteIndex < policyIndex && policyIndex < lookupIndex))
  throw new Error('Unexpected resolve-model transform order')
const routeOrder = ['rewrite', 'compact', 'lookup']
const modelTransformTags = ['AUTO_CORRECT', 'CONFIG_REWRITE', 'COMPACT', 'MODEL_RESOLVE', 'OVERLOAD_FALLBACK']

// ---- model-resolver.ts: fallback defaults/env/legacy ----
const readObjectStrings = (file: string, name: string): Record<string, string> => {
  const initializer = variableInitializer(file, name)
  if (!initializer || !ts.isObjectLiteralExpression(initializer)) throw new Error(`${name} object literal missing`)
  const result: Record<string, string> = {}
  for (const property of initializer.properties) {
    if (!ts.isPropertyAssignment(property) || !ts.isIdentifier(property.name) && !ts.isStringLiteral(property.name))
      continue
    const key = ts.isIdentifier(property.name) ? property.name.text : property.name.text
    if (ts.isStringLiteral(property.initializer) || ts.isNoSubstitutionTemplateLiteral(property.initializer))
      result[key] = property.initializer.text
  }
  return result
}
const fallbackDefaults = readObjectStrings('src/lib/model-resolver.ts', 'DEFAULT_FALLBACKS')
const legacyFallbacks = readObjectStrings('src/lib/model-resolver.ts', 'LEGACY_FALLBACKS')
const fallbackEnvVars = readObjectStrings('src/lib/model-resolver.ts', 'FALLBACK_ENV_VARS')
const resolverSource = source['src/lib/model-resolver.ts']
const envIndex = resolverSource.indexOf('process.env[FALLBACK_ENV_VARS[family]]')
const fileIndex = resolverSource.indexOf('cachedConfig.modelFallback?.[family]')
const defaultIndex = resolverSource.indexOf('DEFAULT_FALLBACKS[family]')
if (envIndex < 0 || fileIndex < 0 || defaultIndex < 0 || !(envIndex < fileIndex && fileIndex < defaultIndex))
  throw new Error('Unexpected fallback precedence in model-resolver.ts')
const legacyRule = resolverSource.includes('!knownModelIds.has(current)') && resolverSource.includes('knownModelIds.has(legacy)')
if (!legacyRule) throw new Error('Legacy fallback rule missing')
if (Object.keys(fallbackEnvVars).join(',') !== 'claudeOpus,claudeSonnet,claudeHaiku')
  throw new Error(`Unexpected fallback env map keys ${Object.keys(fallbackEnvVars).join(',')}`)

const oracle = {
  ghcProxyCommit,
  ghcProxyClean,
  bunVersion: Bun.version,
  pinned,
  glob,
  compactPrefix,
  contextBetaRegex,
  compactChecks,
  routeOrder,
  modelTransformTags,
  fallbackEnvVars,
  fallbackDefaults,
  legacyFallbacks,
  fallbackPrecedence: ['env', 'file', 'default'],
  legacyRule: 'current default replaced by legacy only when the current id is absent and the legacy id is present',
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
const oraclePath = `${probes}/reference-routing.oracle.json`
save(oraclePath, `${JSON.stringify(oracle, null, 2)}\n`)
const outPath = `${probes}/parse-reference-routing.out.txt`
save(outPath, `wrote ${oraclePath}\n`)
save(`${probes}/parse-reference-routing.manifest.json`, `${JSON.stringify({
  ghcProxyCommit,
  ghcProxyClean,
  bunVersion: Bun.version,
  pinned,
  files,
  inputs: [],
}, null, 2)}\n`)
console.log(JSON.stringify({ script: 'parse-reference-routing.ts', pinned: pinned.length, checks: compactChecks }))
