// Records the import closure of the 0009 probes: every generator probe must reach the pinned
// ghc-proxy reference through a literal `ghc-proxy/src/...` import, and every document parser must
// import mdast + GFM and name its declared input files.
//
// Invocation (from anywhere, with typescript on NODE_PATH):
//   GHCP_REPO_ROOT=<this repo> NODE_PATH=<dir with typescript> bun check-generators.ts
import { createHash } from 'node:crypto'
import { readFileSync, readdirSync, writeFileSync } from 'node:fs'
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

const probes = 'docs/evidence/0009-messages-responses-translation/probes'
const root = process.env.GHCP_REPO_ROOT
if (!root) throw new Error('Set GHCP_REPO_ROOT to the target checkout.')
const directory = resolve(root, probes)

const parserImports = ['mdast-util-from-markdown', 'mdast-util-gfm']
const parserInputs: Readonly<Record<string, readonly string[]>> = {
  'parse-mutation-plan.ts': [
    'goals/0009-messages-responses-translation.md',
    'docs/evidence/0009-messages-responses-translation.md',
  ],
  'parse-mapping-tables.ts': [
    'docs/messages-routing-and-translation.md',
    'goals/0009-messages-responses-translation.md',
  ],
}

const nameOf = (node: ts.Expression): string | undefined => {
  if (ts.isIdentifier(node)) return node.text
  if (ts.isPropertyAccessExpression(node) && ts.isIdentifier(node.expression))
    return `${node.expression.text}.${node.name.text}`
  return undefined
}

// A `${run.root}/goals/x.md` template reads the same file as the literal relative path.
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
    // Line endings are a checkout artifact (`.gitattributes` keeps LF in the index, but a Windows
    // worktree can hold CRLF), so the pin covers the probe text with LF endings only.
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
          // `await import(run.ghcProxy('src/server.ts'))` reaches the pinned tree at run time.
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
    }
    else if (![...imports].some(path => path.startsWith('ghc-proxy/src/'))) {
      throw new Error(`${file}: must import the pinned ghc-proxy sources`)
    }

    return {
      file,
      kind: parser ? 'markdown' : 'reference',
      sha256: createHash('sha256').update(normalized).digest('hex'),
      imports: [...imports].sort(),
      calls: [...calls].sort(),
      inputs: [...inputs].sort(),
    }
  })

writeFileSync(join(directory, 'generators.check.json'), `${JSON.stringify(reports, null, 2)}\n`)
console.log(JSON.stringify({ script: 'check-generators.ts', probes: reports.length }))
