import { existsSync, readFileSync, readdirSync, statSync } from 'node:fs'
import * as ts from '../../../../ui/node_modules/typescript/lib/typescript.js'
import { evidence, jsonText, oracle, probes, sha256 } from './oracle-run'

const run = oracle(import.meta.url)
const write = process.argv.includes('--write')
const fixtureRoot = 'tests/Ghcp.CodecTests/Fixtures/DashboardShell'
const bundle = 'artifacts/ui'
const fixturesManifest = `${evidence}/fixtures.manifest.json`
const probesManifest = `${evidence}/probes.manifest.json`
const assetSize = `${evidence}/asset-size.json`
const binarySize = `${evidence}/binary-size.json`
const coverage = `${evidence}/scope-coverage.json`
const report = `${probes}/generators.check.json`
const evidenceDocument = `${evidence}.md`
const sources = ['check-generators.ts', 'oracle-run.ts', 'parse-dashboard-tables.ts', 'parse-mutation-plan.ts']
const probeFiles = [
  ...sources, 'count-thresholds.oracle.json', 'generators.check.json', 'mutation-plan.json', 'ui-counts.oracle.json',
].sort().map(name => `${probes}/${name}`)

function readJson<T>(path: string): T {
  return JSON.parse(readFileSync(path, 'utf8')) as T
}

function claim(path: string) {
  return { path, sha256: sha256(readFileSync(path)) }
}

function manifest(path: string, paths: string[]) {
  const files = paths.map(claim)
  if (write) {
    run.json(path, { files })
    return
  }
  const actual = readJson<{ files: typeof files }>(path).files
  const byPath = new Map(actual.map(file => [file.path, file.sha256]))
  if (actual.length !== files.length || byPath.size !== files.length) throw new Error(`${path}: wrong file set`)
  for (const file of files) {
    if (byPath.get(file.path) !== file.sha256) throw new Error(`${path}: missing or mismatched SHA-256 for ${file.path}`)
  }
}

const reports = sources.map(file => {
  const bytes = readFileSync(`${probes}/${file}`)
  const source = bytes.toString('utf8').replaceAll('\r\n', '\n')
  const tree = ts.createSourceFile(file, source, ts.ScriptTarget.Latest, true, ts.ScriptKind.TS)
  const imports = new Set<string>()
  const calls = new Set<string>()
  const inputs = new Set<string>()
  const nameOf = (node: ts.Expression): string | undefined => {
    if (ts.isIdentifier(node)) return node.text
    if (ts.isPropertyAccessExpression(node) && ts.isIdentifier(node.expression))
      return `${node.expression.text}.${node.name.text}`
  }
  const visit = (node: ts.Node) => {
    if (ts.isImportDeclaration(node) && ts.isStringLiteralLike(node.moduleSpecifier))
      imports.add(node.moduleSpecifier.text)
    if (ts.isCallExpression(node) || ts.isNewExpression(node)) {
      const call = nameOf(node.expression)
      if (call) calls.add(call)
      const first = node.arguments?.[0]
      if (node.expression.kind === ts.SyntaxKind.ImportKeyword && first && ts.isCallExpression(first) &&
          nameOf(first.expression) === 'run.module' && ts.isStringLiteralLike(first.arguments[0]))
        imports.add(first.arguments[0].text)
      if ((call === 'readFileSync' || call === 'Bun.file' || call === 'readJson') && first && ts.isStringLiteralLike(first))
        inputs.add(first.text)
    }
    ts.forEachChild(node, visit)
  }
  visit(tree)
  const parser = file.startsWith('parse-')
  if (parser && (!imports.has('mdast-util-from-markdown') || !imports.has('mdast-util-gfm') ||
      !imports.has('micromark-extension-gfm') || inputs.size !== 1 || !inputs.has(evidenceDocument)))
    throw new Error(`${file}: expected the declared evidence input parsed with mdast + GFM`)
  return {
    file,
    kind: parser ? 'markdown' : file === 'oracle-run.ts' ? 'runner' : 'checker',
    sha256: sha256(Buffer.from(source)),
    imports: [...imports].sort(),
    calls: [...calls].sort(),
    inputs: [...inputs].sort(),
  }
})

const assets = [
  ['index.html', 'text/html; charset=utf-8'],
  ['assets/app.js', 'text/javascript; charset=utf-8'],
  ['assets/app.css', 'text/css; charset=utf-8'],
  ['theme-init.js', 'text/javascript; charset=utf-8'],
] as const
const variants = [['raw', ''], ['br', '.br'], ['gzip', '.gz']] as const
type Asset = { path: string; contentType: string } &
  Record<`${typeof variants[number][0]}Bytes`, number> & Record<`${typeof variants[number][0]}Sha256`, string>
type AssetSize = { files: Asset[]; totals: Pick<Asset, 'rawBytes' | 'brBytes' | 'gzipBytes'> }
const hex = (hash: string) => typeof hash === 'string' && hash.length === 64 &&
  [...hash].every(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))

function assetEvidence(): AssetSize {
  if (!existsSync(bundle)) throw new Error(`Missing ${bundle}; run dotnet fsi build.fsx -- ui`)
  const { files } = readJson<{ files: Asset[] }>(`${bundle}/manifest.json`)
  const totals = { rawBytes: 0, brBytes: 0, gzipBytes: 0 }
  for (const row of files) for (const [kind] of variants) totals[`${kind}Bytes`] += row[`${kind}Bytes`]
  return { files, totals }
}

function validateAssets({ files, totals }: AssetSize) {
  if (files.length !== assets.length) throw new Error(`${assetSize}: expected ${assets.length} assets`)
  const built = existsSync(bundle)
  for (const [i, [local, contentType]] of assets.entries()) {
    const row = files[i]
    if (row.path !== `/dashboard/${local}` || row.contentType !== contentType)
      throw new Error(`${assetSize}: unexpected path or content type for ${local}`)
    for (const [kind, suffix] of variants) {
      const size = row[`${kind}Bytes`]
      const hash = row[`${kind}Sha256`]
      if (!Number.isSafeInteger(size) || size < 1 || !hex(hash)) throw new Error(`${assetSize}: invalid ${kind} for ${local}`)
      if (built) {
        const bytes = readFileSync(`${bundle}/${local}${suffix}`)
        if (size !== bytes.length || hash !== sha256(bytes)) throw new Error(`${assetSize}: stale ${kind} for ${local}`)
      }
    }
  }
  for (const [kind] of variants) {
    const field = `${kind}Bytes` as const
    if (totals[field] !== files.reduce((sum, row) => sum + row[field], 0)) throw new Error(`${assetSize}: wrong ${field} total`)
  }
}

const scopes = ['serving', 'tooling-contract-ts', 'shell-overview', 'ci-evidence']
const parityTags = ['dashboard-ui-tooling', 'dashboard-ui-embedded-build', 'dashboard-ui-brand', 'dashboard-ui-e2e-harness']
const smokeNames = ['Goal 0017a dashboard UI shell and assets', 'Goal 0017a dashboard access guard on shell and assets']
type Scope = { scope: string; tests: string[]; vitest: string[]; mutations: string[]; smoke: string[] }
type ScopeCoverage = { schema: number; scopes: Scope[]; parityTags: string[] }

function sameMembers(actual: string[], expected: string[], what: string) {
  const distinct = new Set(actual)
  if (actual.length !== expected.length || distinct.size !== expected.length || expected.some(item => !distinct.has(item)))
    throw new Error(`${coverage}: wrong ${what}`)
}

function validateCoverage(matrix: ScopeCoverage, suites: string[]) {
  if (matrix.schema !== 1) throw new Error(`${coverage}: expected schema 1`)
  sameMembers(matrix.scopes.map(row => row.scope), scopes, 'scopes')
  sameMembers(matrix.parityTags, parityTags, 'parity tags')
  const mutations = readJson<{ entries: { id: string }[] }>(`${probes}/mutation-plan.json`).entries.map(row => row.id)
  for (const row of matrix.scopes) {
    if (row.tests.length === 0 && row.vitest.length === 0) throw new Error(`${coverage}: ${row.scope} has no tests`)
    for (const test of row.tests) {
      const [org, project, name, ...rest] = test.split('.')
      if (org !== 'Ghcp' || !['CodecTests', 'HostTests'].includes(project) || !name || rest.length ||
          name.includes('/') || name.includes('\\') || !statSync(`tests/${org}.${project}/${name}.cs`).isFile())
        throw new Error(`${coverage}: unknown test class ${test}`)
    }
    for (const [actual, expected] of [[row.vitest, suites], [row.mutations, mutations], [row.smoke, smokeNames]]) {
      if (actual.some(value => !expected.includes(value))) throw new Error(`${coverage}: unknown citation in ${row.scope}`)
    }
  }
  const covered = (key: 'vitest' | 'mutations' | 'smoke') => [...new Set(matrix.scopes.flatMap(row => row[key]))]
  sameMembers(covered('vitest'), suites, 'Vitest suite coverage')
  sameMembers(covered('mutations'), mutations, 'mutation coverage')
  sameMembers(covered('smoke'), smokeNames, 'smoke coverage')
}

const suites = readJson<{ suite: string }[]>(`${evidence}/ui-counts.json`).map(row => row.suite)
const fixtureFiles = readdirSync(fixtureRoot, { recursive: true, withFileTypes: true })
  .filter(entry => entry.isFile()).map(entry => `${entry.parentPath}/${entry.name}`.replaceAll('\\', '/')).sort()

// --write regenerates claims after a deliberate source or bundle change. Default mode verifies,
// so a missing or edited claim cannot be hidden by running the checker.
const size = write ? assetEvidence() : readJson<AssetSize>(assetSize)
validateAssets(size)
if (write) {
  if (!existsSync(binarySize)) run.json(binarySize, {
    schema: 1,
    rows: ['win-x64', 'linux-x64'].map(rid => ({
      rid, baseBytes: null, headNoUiBytes: null, headBytes: null, delta: null, measured: false,
    })),
  })
  if (!existsSync(coverage)) run.json(coverage, {
    schema: 1,
    scopes: [
      { scope: 'serving', tests: ['Ghcp.CodecTests.DashboardAssetIndexTests', 'Ghcp.HostTests.DashboardShellRouteTests',
        'Ghcp.HostTests.DashboardStartupBannerTests', 'Ghcp.CodecTests.StartupBannerTests', 'Ghcp.HostTests.BannerDrainTests'],
        vitest: [], mutations: ['s01', 's02', 's03', 's05'], smoke: smokeNames },
      { scope: 'tooling-contract-ts', tests: ['Ghcp.CodecTests.DashboardContractExportTests', 'Ghcp.CodecTests.DashboardShellProvenanceTests'],
        vitest: ['ui/scripts/build-policy.test.ts'], mutations: ['s04'], smoke: [] },
      { scope: 'shell-overview', tests: ['Ghcp.HostTests.DashboardShellRouteTests'],
        vitest: suites.filter(suite => suite !== 'ui/scripts/build-policy.test.ts'), mutations: ['s02'], smoke: [smokeNames[0]] },
      { scope: 'ci-evidence', tests: ['Ghcp.CodecTests.DashboardShellThresholdsTests', 'Ghcp.CodecTests.DashboardShellMutationPlanTests',
        'Ghcp.CodecTests.DashboardShellProvenanceTests', 'Ghcp.CodecTests.DashboardShellMatrixCoverageTests'],
        vitest: [], mutations: ['s01', 's02', 's03', 's04', 's05'], smoke: smokeNames },
    ],
    parityTags,
  } satisfies ScopeCoverage)
}
manifest(fixturesManifest, fixtureFiles)
validateCoverage(readJson<ScopeCoverage>(coverage), suites)
if (!write) {
  manifest(probesManifest, probeFiles)
  if (readFileSync(report, 'utf8') !== jsonText(reports)) throw new Error(`${report}: stale AST report`)
}
run.json(report, reports)
if (write) manifest(probesManifest, probeFiles)
if (write) run.json(assetSize, size)
run.finish()
