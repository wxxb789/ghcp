// Records the import closure of the 0016c probes: every document parser must import mdast + GFM and
// name its declared input files; fixture manifests pin the reference commit/clean flag; and
// fixtures.manifest.json / schemas.manifest.json list every fixture and schema snapshot with SHA-256.
//
// Invocation (from anywhere, with typescript on NODE_PATH):
//   GHCP_REPO_ROOT=<this repo> NODE_PATH=<dir with typescript> bun check-generators.ts
import { createHash } from 'node:crypto'
import { existsSync, readFileSync, readdirSync, writeFileSync } from 'node:fs'
import { join, resolve } from 'node:path'
import * as ts from 'typescript'

interface Report {
  file: string
  kind: string
  sha256: string
  imports: string[]
  calls: string[]
  inputs: string[]
}

const probes = 'docs/evidence/0016c-dashboard-refresh-contract/probes'
const goal = 'goals/0016c-dashboard-refresh-contract.md'
const evidence = 'docs/evidence/0016c-dashboard-refresh-contract.md'
const fixtureRoots = [
  'tests/Ghcp.CodecTests/Fixtures/DashboardRefresh',
  'tests/Ghcp.CodecTests/Fixtures/DashboardContract',
]
const schemaRoot = 'contract/dashboard'
const proxyCommit = 'ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f'
const proxy = resolve(process.env.GHCP_PROXY_ROOT ?? 'Q:/.tools/temp/ghc-proxy-ee0b3d56')
const root = process.env.GHCP_REPO_ROOT
if (!root) throw new Error('Set GHCP_REPO_ROOT to the target checkout.')
const directory = resolve(root, probes)
const sha256 = (bytes: Buffer) => createHash('sha256').update(bytes).digest('hex')

function git(...args: string[]) {
  const result = Bun.spawnSync(['git', '-C', proxy, ...args])
  if (result.exitCode !== 0) throw new Error(result.stderr.toString())
  return result.stdout.toString()
}

const checkout = git('rev-parse', 'HEAD').trimEnd()
const clean = git('status', '--porcelain', '-z') === ''
if (!clean || checkout !== proxyCommit)
  throw new Error(`Reference checkout must be clean at ${proxyCommit}; found ${checkout}, clean=${clean}`)

const parserImports = ['mdast-util-from-markdown', 'mdast-util-gfm']
const parserInputs: Readonly<Record<string, readonly string[]>> = {
  'parse-count-thresholds.ts': [goal, evidence],
  'parse-mutation-plan.ts': [goal, evidence],
}

const nameOf = (node: ts.Expression): string | undefined => {
  if (ts.isIdentifier(node)) return node.text
  if (ts.isPropertyAccessExpression(node) && ts.isIdentifier(node.expression))
    return `${node.expression.text}.${node.name.text}`
  return undefined
}

const inputSpecifier = (node: ts.Node | undefined, context: string): string => {
  if (node && ts.isStringLiteralLike(node)) return node.text
  if (node && ts.isTemplateExpression(node)) {
    const parts = [node.head.text, ...node.templateSpans.map(span => span.literal.text)].join('')
    return parts.replace(/^\/+/, '')
  }

  throw new Error(`${context} must use a string-literal specifier`)
}

const literal = (node: ts.Node | undefined, context: string): string => {
  if (node && ts.isStringLiteralLike(node)) return node.text
  throw new Error(`${context} must use a string-literal specifier`)
}

const reports: Report[] = readdirSync(directory)
  .filter(name => name.endsWith('.ts') && (name.startsWith('generate-') || name.startsWith('parse-')))
  .sort()
  .map(file => {
    const bytes = readFileSync(join(directory, file))
    const normalized = Buffer.from(bytes.toString('utf8').replaceAll('\r\n', '\n'), 'utf8')
    const tree = ts.createSourceFile(file, bytes.toString('utf8'), ts.ScriptTarget.Latest, true, ts.ScriptKind.TS)
    const imports = new Set<string>()
    const calls = new Set<string>()
    const inputs = new Set<string>()
    const visit = (node: ts.Node) => {
      if (ts.isImportDeclaration(node)) imports.add(literal(node.moduleSpecifier, file))
      if (ts.isCallExpression(node) || ts.isNewExpression(node)) {
        const call = nameOf(node.expression)
        if (call) calls.add(call)
        const argument = node.arguments[0]
        if (node.expression.kind === ts.SyntaxKind.ImportKeyword) {
          if (argument && ts.isCallExpression(argument) && ts.isPropertyAccessExpression(argument.expression)) {
            const resolver = argument.expression.name.text
            const specifier = literal(argument.arguments[0], `${file}: import`)
            if (resolver === 'ghcProxy') imports.add(`ghc-proxy/${specifier}`)
            else if (resolver === 'module') imports.add(specifier)
            else throw new Error(`${file}: unknown import resolver ${resolver}`)
          } else if (argument) imports.add(literal(argument, `${file}: import`))
        }

        if (file.startsWith('parse-') && (call === 'readFileSync' || call === 'Bun.file'))
          inputs.add(inputSpecifier(argument, `${file}: file input`))
      }

      ts.forEachChild(node, visit)
    }

    visit(tree)
    const parser = file.startsWith('parse-')
    if (parser) {
      const expected = parserInputs[file]
      if (!expected) throw new Error(`${file}: no declared inputs in the contract`)
      if (!parserImports.every(imported => imports.has(imported)))
        throw new Error(`${file}: must import ${parserImports.join(' and ')}`)
      if (expected.length !== inputs.size || !expected.every(input => inputs.has(input)))
        throw new Error(`${file}: inputs ${[...inputs].join(', ')} do not match the contract`)
    } else if (![...imports].some(path => path.startsWith('ghc-proxy/src/'))) {
      throw new Error(`${file}: must import the pinned ghc-proxy sources`)
    }

    return {
      file,
      kind: parser ? 'markdown' : 'reference',
      sha256: sha256(normalized),
      imports: [...imports].sort(),
      calls: [...calls].sort(),
      inputs: [...inputs].sort(),
    }
  })

const reportPath = `${probes}/generators.check.json`
const reportBytes = Buffer.from(`${JSON.stringify(reports, null, 2)}\n`)
writeFileSync(join(root, reportPath), reportBytes)

const allFixtureFiles: { path: string; sha256: string }[] = []
const roots: { root: string; files: { path: string; sha256: string }[] }[] = []
for (const fixtureRoot of fixtureRoots) {
  const manifestPath = join(root, fixtureRoot, 'manifest.json')
  if (!existsSync(manifestPath)) throw new Error(`Missing fixture manifest ${manifestPath}`)
  const fixtureManifest = JSON.parse(readFileSync(manifestPath, 'utf8')) as {
    ghcProxyCommit?: string
    ghcProxyClean?: boolean
    files?: { path: string; sha256: string }[]
  }
  if (fixtureManifest.ghcProxyCommit !== proxyCommit || fixtureManifest.ghcProxyClean !== true)
    throw new Error('Fixture manifest must pin the reference commit and clean checkout')
  const files = readdirSync(join(root, fixtureRoot))
    .filter(name => name !== 'manifest.json' && name !== 'fixtures.manifest.json')
    .sort()
    .map(name => {
      const relative = `${fixtureRoot}/${name}`
      const bytes = readFileSync(join(root, relative))
      return { path: relative, sha256: sha256(bytes) }
    })
  const claimed = fixtureManifest.files ?? []
  if (files.length !== claimed.length || !files.every(file =>
    claimed.some(entry => entry.path === file.path && entry.sha256 === file.sha256)))
    throw new Error(`Fixture manifest ${fixtureRoot}/manifest.json does not match the fixture files`)
  allFixtureFiles.push(...files)
  roots.push({ root: fixtureRoot, files })
}

const inputs = [goal, evidence]
const fixturesManifestPath = `${probes}/fixtures.manifest.json`
const fixturesManifestBytes = Buffer.from(`${JSON.stringify({
  ghcProxyCommit: proxyCommit,
  ghcProxyClean: true,
  inputs,
  files: allFixtureFiles,
  roots,
}, null, 2)}\n`)
writeFileSync(join(root, fixturesManifestPath), fixturesManifestBytes)

const schemaFiles = readdirSync(join(root, schemaRoot))
  .filter(name => name.endsWith('.schema.json'))
  .sort()
  .map(name => {
    const relative = `${schemaRoot}/${name}`
    const bytes = readFileSync(join(root, relative))
    return { path: relative, sha256: sha256(bytes) }
  })
if (schemaFiles.length !== 10) throw new Error(`Expected 10 schema files, found ${schemaFiles.length}`)
const schemasManifestPath = `${probes}/schemas.manifest.json`
const schemasManifestBytes = Buffer.from(`${JSON.stringify({
  ghcProxyCommit: proxyCommit,
  ghcProxyClean: true,
  inputs,
  files: schemaFiles,
}, null, 2)}\n`)
writeFileSync(join(root, schemasManifestPath), schemasManifestBytes)

for (const input of inputs) {
  if (!readFileSync(join(root, input)).length) throw new Error(`empty input ${input}`)
}
const manifest = {
  ghcProxyCommit: proxyCommit,
  ghcProxyClean: true,
  inputs,
  files: [
    { path: reportPath, sha256: sha256(reportBytes) },
    { path: fixturesManifestPath, sha256: sha256(fixturesManifestBytes) },
    { path: schemasManifestPath, sha256: sha256(schemasManifestBytes) },
  ],
}
writeFileSync(join(directory, 'check-generators.manifest.json'), `${JSON.stringify(manifest, null, 2)}\n`)
console.log(JSON.stringify({ script: 'check-generators.ts', probes: reports.length }))
