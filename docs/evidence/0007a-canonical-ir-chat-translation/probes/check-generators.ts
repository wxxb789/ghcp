import { createHash } from 'node:crypto'
import { readFileSync, readdirSync } from 'node:fs'
import { join } from 'node:path'
import type * as typescript from 'typescript'
import { oracle, probes, proxySource } from './oracle-run'

const run = oracle(import.meta.url)
// Use the compiler resolved from the selected reference's package tree.
const { default: ts } = await import(run.module('typescript')) as { default: typeof typescript }
const directory = join(run.root, probes)
const isGenerator = (name: string) => name.startsWith('generate-') && name.endsWith('.ts')
const isDocParser = (name: string) => name.startsWith('parse-') && name.endsWith('.ts')
const parserImports = ['mdast-util-from-markdown', 'mdast-util-gfm']
const parserInputs: Readonly<Record<string, readonly string[]>> = {
  'parse-aot-rows.ts': ['docs/design/aot-and-dependencies.md'],
  'parse-matrix-rows.ts': ['docs/anthropic-translation-matrix.md'],
  'parse-mutation-plan.ts': ['goals/0007a-canonical-ir-chat-translation.md', 'docs/evidence/0007a-canonical-ir-chat-translation.md'],
}
const entryPoints = ['createServer', 'createMessagesViaChatCompletionsStrategy', 'AnthropicStreamTranslator', 'parseAnthropicMessagesPayload']

function nameOf(node: typescript.Expression): string | undefined {
  if (ts.isIdentifier(node)) return node.text
  if (ts.isPropertyAccessExpression(node) && ts.isIdentifier(node.expression)) return `${node.expression.text}.${node.name.text}`
}
function requireLiteral(node: typescript.Node | undefined, context: string): string {
  if (node && ts.isStringLiteralLike(node)) return node.text
  throw new Error(`${context} must use a string-literal specifier`)
}

const reports = readdirSync(directory).filter(name => isGenerator(name) || isDocParser(name)).sort().map(file => {
  const bytes = readFileSync(join(directory, file))
  // The pin covers the probe text with LF endings: `.gitattributes` normalizes the index to LF, but a
  // Windows worktree can hold CRLF, and a raw-byte hash would then only match the machine that wrote it.
  const normalized = Buffer.from(bytes.toString('utf8').replaceAll('\r\n', '\n'), 'utf8')
  const tree = ts.createSourceFile(file, bytes.toString('utf8'), ts.ScriptTarget.Latest, true, ts.ScriptKind.TS)
  const imports = new Set<string>()
  const calls = new Set<string>()
  const inputs = new Set<string>()
  function visit(node: typescript.Node) {
    if (ts.isImportDeclaration(node)) imports.add(requireLiteral(node.moduleSpecifier, file))
    if (ts.isCallExpression(node) || ts.isNewExpression(node)) {
      const call = nameOf(node.expression)
      const arg = node.arguments?.[0]
      if (call) calls.add(call)
      if (node.expression.kind === ts.SyntaxKind.ImportKeyword) {
        if (arg && ts.isCallExpression(arg) && ts.isPropertyAccessExpression(arg.expression)) {
          const resolver = arg.expression.name.text
          const specifier = requireLiteral(arg.arguments[0], `${file}: import`)
          if (resolver === 'ghcProxy') imports.add(`ghc-proxy/${specifier}`)
          else if (resolver === 'module') imports.add(specifier)
          else throw new Error(`${file}: unknown import resolver ${resolver}`)
        } else imports.add(requireLiteral(arg, `${file}: import`))
      }
      if (isDocParser(file) && (call === 'readFileSync' || call === 'Bun.file')) inputs.add(requireLiteral(arg, `${file}: file input`))
    }
    ts.forEachChild(node, visit)
  }
  visit(tree)
  const kind = isDocParser(file) ? 'markdown' : file === 'generate-js-json.ts' ? 'bun-js' : 'reference'
  switch (kind) {
    case 'markdown': {
      const expected = parserInputs[file]
      if (!parserImports.every(imported => imports.has(imported)) || expected?.length !== inputs.size || !expected.every(input => inputs.has(input)))
        throw new Error(`${file}: Markdown dependencies or input paths did not match the contract`)
      break
    }
    case 'reference':
      if (![...imports].some(path => path.startsWith(proxySource)) || !entryPoints.some(entry => calls.has(entry)))
        throw new Error(`${file}: does not import and call ghc-proxy`)
      break
    case 'bun-js':
      if (!calls.has('String') || !calls.has('JSON.stringify')) throw new Error(`${file}: must evaluate Bun's JS serialization`)
      break
  }
  return { file, kind, sha256: createHash('sha256').update(normalized).digest('hex'), imports: [...imports].sort(), calls: [...calls].sort(), inputs: [...inputs].sort() }
})
run.json(`${probes}/generators.check.json`, reports)
run.finish()
