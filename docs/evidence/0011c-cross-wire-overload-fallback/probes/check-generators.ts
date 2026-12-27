import type * as TypeScript from 'typescript'
// Records the import/call closure and sha256 of the Goal 0011c probe scripts in
// probes/generators.check.json. No ghc-proxy checkout is required beyond the typescript package.
// Invocation: NODE_PATH=<typescript package> bun check-generators.ts
import { createHash } from 'node:crypto'
import { existsSync, readFileSync, writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'

const script = fileURLToPath(import.meta.url)
const root = resolve(dirname(script), '../../../..')
const proxy = resolve(process.env.GHCP_PROXY_ROOT ?? 'Q:/.tools/temp/ghc-proxy-ee0b3d56')
const probes = 'docs/evidence/0011c-cross-wire-overload-fallback/probes'
const require = createRequire(join(existsSync(join(proxy, 'package.json')) ? proxy : root, 'package.json'))
const ts = (await import(pathToFileURL(require.resolve('typescript')).href)) as typeof TypeScript
const files = [
  'parse-cross-wire-fallback-tables.ts',
  'parse-reference-fallback.ts',
  'claim-fixtures.ts',
  'check-generators.ts',
]

const nameOf = (node: TypeScript.Expression): string | undefined => {
  if (ts.isIdentifier(node)) return node.text
  if (ts.isPropertyAccessExpression(node) && ts.isIdentifier(node.expression)) {
    return `${node.expression.text}.${node.name.text}`
  }
  return undefined
}

const generators = files.map(file => {
  const path = `${probes}/${file}`
  const bytes = readFileSync(resolve(root, path))
  const tree = ts.createSourceFile(file, bytes.toString('utf8'), ts.ScriptTarget.Latest, true, ts.ScriptKind.TS)
  const imports = new Set<string>()
  const calls = new Set<string>()
  const visit = (node: TypeScript.Node) => {
    if (ts.isImportDeclaration(node) && ts.isStringLiteralLike(node.moduleSpecifier)) {
      imports.add(node.moduleSpecifier.text)
    }
    if (ts.isCallExpression(node) || ts.isNewExpression(node)) {
      const call = nameOf(node.expression)
      if (call) calls.add(call)
    }
    ts.forEachChild(node, visit)
  }
  visit(tree)
  return {
    path,
    sha256: createHash('sha256').update(bytes).digest('hex'),
    imports: [...imports].sort(),
    calls: [...calls].sort(),
  }
})

const target = resolve(root, probes, 'generators.check.json')
writeFileSync(target, `${JSON.stringify({ schema: 1, generators }, null, 2)}\n`)
console.log(JSON.stringify({ script: 'check-generators.ts', generators: generators.length }))
