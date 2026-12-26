import { readdirSync, readFileSync, writeFileSync } from 'node:fs'
import { join } from 'node:path'
import type * as typescript from 'typescript'
import { probes, oracle } from './oracle-run'

/**
 * Compiler-API import closure for every oracle probe: each `generate-*`/`parse-*` entry point must reach the
 * pinned ghc-proxy checkout or `gpt-tokenizer` through its local imports, and a doc parser or merge-time
 * checker may import only `node:` builtins. Writes `probes/generators.check.json`.
 */
const run = oracle(import.meta.url)
const { default: ts } = await import(run.module('typescript')) as { default: typeof typescript }

const directory = join(run.root, probes)
const entries = readdirSync(directory)
  .filter(name => /^(generate|parse|check)-.*\.ts$/.test(name) && name !== 'check-generators.ts')
  .sort()

const toolchain = (specifier: string) =>
  specifier.startsWith('node:') || specifier === 'typescript' || specifier.startsWith('mdast-')
  || specifier.startsWith('micromark-') || specifier === 'bun:test' || specifier === 'consola'

function closure(file: string, seen = new Set<string>()): { imports: Set<string>, reference: boolean } {
  const imports = new Set<string>()
  let reference = false
  if (seen.has(file)) return { imports, reference }
  seen.add(file)
  const source = ts.createSourceFile(file, readFileSync(join(directory, file), 'utf8'), ts.ScriptTarget.Latest, true, ts.ScriptKind.TS)

  const visit = (node: typescript.Node) => {
    if (ts.isImportDeclaration(node)) {
      const specifier = (node.moduleSpecifier as typescript.StringLiteral).text
      imports.add(specifier)
      if (specifier.startsWith('./')) {
        const nested = closure(`${specifier.slice(2)}.ts`, seen)
        nested.imports.forEach(item => imports.add(item))
        reference ||= nested.reference
      } else if (specifier.startsWith('gpt-tokenizer')) {
        reference = true
      } else if (!toolchain(specifier)) {
        imports.add(`unexpected:${specifier}`)
      }
    } else if (ts.isCallExpression(node) && node.expression.kind === ts.SyntaxKind.ImportKeyword) {
      const argument = node.arguments[0]
      if (argument && ts.isCallExpression(argument)) {
        const name = ts.isPropertyAccessExpression(argument.expression) ? argument.expression.name.text : ''
        const specifier = (argument.arguments[0] as typescript.StringLiteral | undefined)?.text ?? ''
        imports.add(specifier)
        if (name === 'ghcProxy' || name === 'module' || specifier.startsWith('gpt-tokenizer')) reference = true
        else if (!toolchain(specifier) && !specifier.startsWith('./')) imports.add(`unexpected:${specifier}`)
      } else if (argument && ts.isStringLiteralLike(argument)) {
        imports.add(argument.text)
        if (argument.text.startsWith('gpt-tokenizer')) reference = true
        else if (!toolchain(argument.text)) imports.add(`unexpected:${argument.text}`)
      }
    }

    ts.forEachChild(node, visit)
  }

  visit(source)
  return { imports, reference }
}

const report = entries.map(file => {
  const found = closure(file)
  const imports = [...found.imports].sort()
  return {
    file,
    imports,
    reachesReference: found.reference,
    nodeOnly: imports.filter(item => !item.startsWith('./')).every(item => item.startsWith('node:')),
  }
})

for (const entry of report) {
  if (entry.imports.some(item => item.startsWith('unexpected:')))
    throw new Error(`${entry.file} imports a module outside the allowed toolchain: ${entry.imports.join(', ')}`)
  if (entry.file.startsWith('generate-') && !entry.reachesReference)
    throw new Error(`${entry.file} does not reach the pinned reference or gpt-tokenizer`)
  if (entry.file.startsWith('parse-') && !entry.reachesReference && !entry.nodeOnly)
    throw new Error(`${entry.file} reaches neither the reference nor only node: imports`)
}

writeFileSync(join(directory, 'generators.check.json'), `${JSON.stringify({ schema: 1, probes: report }, null, 2)}\n`)
console.log(`checked ${report.length} probes`)
