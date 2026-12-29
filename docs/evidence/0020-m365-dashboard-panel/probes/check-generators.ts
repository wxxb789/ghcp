import { existsSync, readFileSync, readdirSync, statSync } from 'node:fs'
import * as ts from '../../../../ui/node_modules/typescript/lib/typescript.js'
import { evidence, jsonText, oracle, probes, sha256 } from './oracle-run'

const run = oracle(import.meta.url)
const write = process.argv.includes('--write')
const fixtureRoot = 'tests/Ghcp.CodecTests/Fixtures/DashboardM365Panel'
const fixturesManifest = `${evidence}/fixtures.manifest.json`
const probesManifest = `${evidence}/probes.manifest.json`
const coverage = `${evidence}/scope-coverage.json`
const report = `${probes}/generators.check.json`
const evidenceDocument = `${evidence}.md`
const sources = ['check-generators.ts', 'oracle-run.ts', 'parse-mutation-plan.ts', 'parse-m365-panel-tables.ts']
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

const scopes = ['m365-panel', 'panel-data-loading', 'broker-contract-seam', 'e2e-evidence']
const parityTags = ['m365-in-process', 'm365-dashboard-fields', 'dashboard-ui-e2e-harness']
const mutationIds = ['u01', 'u02', 'u03', 'u04', 'u05']
type E2eCases = { schema: number, cases: string[], themes: string[], screenshots: string[] }
type Scope = { scope: string, tests: string[], vitest: string[], mutations: string[], screenshots: string[], smoke: string[] }
type ScopeCoverage = { schema: number, scopes: Scope[], parityTags: string[] }

function sameMembers(actual: string[], expected: string[], what: string) {
  const distinct = new Set(actual)
  if (actual.length !== expected.length || distinct.size !== expected.length || expected.some(item => !distinct.has(item)))
    throw new Error(`${coverage}: wrong ${what}`)
}

function validateCoverage(matrix: ScopeCoverage, suites: string[], cases: E2eCases) {
  if (matrix.schema !== 1) throw new Error(`${coverage}: expected schema 1`)
  sameMembers(matrix.scopes.map(row => row.scope), scopes, 'scopes')
  sameMembers(matrix.parityTags, parityTags, 'parity tags')
  sameMembers(readJson<{ entries: { id: string }[] }>(`${probes}/mutation-plan.json`).entries.map(row => row.id), mutationIds, 'mutation ids')
  for (const row of matrix.scopes) {
    if (row.tests.length === 0 && row.vitest.length === 0) throw new Error(`${coverage}: ${row.scope} has no tests`)
    for (const test of row.tests) {
      const [org, project, name, ...rest] = test.split('.')
      if (org !== 'Ghcp' || !['CodecTests', 'HostTests'].includes(project) || !name || rest.length ||
          name.includes('/') || name.includes('\\') || !statSync(`tests/${org}.${project}/${name}.cs`).isFile())
        throw new Error(`${coverage}: unknown test class ${test}`)
    }
    for (const [actual, expected] of [[row.vitest, suites], [row.mutations, mutationIds], [row.screenshots, cases.screenshots]] as const) {
      if (actual.some(value => !expected.includes(value))) throw new Error(`${coverage}: unknown citation in ${row.scope}`)
    }
  }
  const covered = (key: 'vitest' | 'mutations' | 'screenshots') => [...new Set(matrix.scopes.flatMap(row => row[key]))]
  sameMembers(covered('vitest'), suites, 'Vitest suite coverage')
  sameMembers(covered('mutations'), mutationIds, 'mutation coverage')
  sameMembers(covered('screenshots'), cases.screenshots, 'screenshot coverage')
}

const suites = readJson<{ suite: string }[]>(`${evidence}/ui-counts.json`).map(row => row.suite)
const cases = readJson<E2eCases>(`${fixtureRoot}/e2e-cases.json`)
if (cases.schema !== 1 || cases.cases.length !== 1 || cases.themes.join(',') !== 'dark,light' || cases.screenshots.length !== 2)
  throw new Error(`${fixtureRoot}/e2e-cases.json: wrong case, theme or screenshot set`)
const proofs = readJson<{ schema: number, test: string, mutations: { id: string, proof: string, detailSubstring: string }[] }>(
  `${fixtureRoot}/mutation-proofs.json`)
if (proofs.schema !== 2 || proofs.mutations.length !== 5)
  throw new Error(`${fixtureRoot}/mutation-proofs.json: wrong schema or mutation count`)
if (!proofs.test.startsWith('Ghcp.CodecTests.DashboardM365PanelMutationPlanTests.'))
  throw new Error(`${fixtureRoot}/mutation-proofs.json: the evidence row must cite the M365 panel mutation-plan Codec test`)
if (new Set(proofs.mutations.map(row => row.detailSubstring)).size !== 5 || new Set(proofs.mutations.map(row => row.id)).size !== 5)
  throw new Error(`${fixtureRoot}/mutation-proofs.json: ids and detail labels must be distinct`)
for (const row of proofs.mutations) {
  if (!cases.cases.includes(row.proof.replace('harness:', ''))) throw new Error(`${fixtureRoot}/mutation-proofs.json: ${row.id} names no browser case`)
}

const fixtureFiles = readdirSync(fixtureRoot, { recursive: true, withFileTypes: true })
  .filter(entry => entry.isFile()).map(entry => `${entry.parentPath}/${entry.name}`.replaceAll('\\', '/')).sort()

// --write regenerates claims after a deliberate change. Default mode verifies, so a missing or edited
// claim cannot be hidden by running the checker.
if (write) {
  if (!existsSync(coverage)) run.json(coverage, {
    schema: 1,
    scopes: [
      { scope: 'm365-panel', tests: ['Ghcp.CodecTests.DashboardM365PanelProvenanceTests'],
        vitest: ['ui/src/views/accounts-m365.test.ts'], mutations: ['u02', 'u03', 'u04', 'u05'],
        screenshots: ['accounts-m365-dark.png', 'accounts-m365-light.png'], smoke: [] },
      { scope: 'panel-data-loading', tests: ['Ghcp.CodecTests.DashboardM365PanelProvenanceTests'],
        vitest: ['ui/src/lib/m365-load.test.ts', 'ui/src/lib/m365-actions.test.ts'],
        mutations: ['u01'], screenshots: [], smoke: [] },
      { scope: 'broker-contract-seam', tests: ['Ghcp.CodecTests.DashboardM365PanelMatrixCoverageTests'],
        vitest: [], mutations: [], screenshots: [], smoke: [] },
      { scope: 'e2e-evidence', tests: ['Ghcp.CodecTests.DashboardM365PanelThresholdsTests',
        'Ghcp.CodecTests.DashboardM365PanelMutationPlanTests', 'Ghcp.CodecTests.DashboardM365PanelProvenanceTests',
        'Ghcp.CodecTests.DashboardM365PanelMatrixCoverageTests'],
        vitest: ['ui/e2e/dashboard.spec.ts'], mutations: mutationIds, screenshots: [], smoke: [] },
    ],
    parityTags,
  } satisfies ScopeCoverage)
}
manifest(fixturesManifest, fixtureFiles)
validateCoverage(readJson<ScopeCoverage>(coverage), suites, cases)
if (!write) {
  manifest(probesManifest, probeFiles)
  if (readFileSync(report, 'utf8') !== jsonText(reports)) throw new Error(`${report}: stale AST report`)
}
run.json(report, reports)
if (write) manifest(probesManifest, probeFiles)
run.finish()
