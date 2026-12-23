import { readFileSync, readdirSync } from 'node:fs'
import { resolve } from 'node:path'
import ts from 'Q:/repos/ghc-proxy/node_modules/typescript/lib/typescript.js'
import { digest, evidence, oracleFiles } from './oracle-files'

const legacy = 'docs/evidence/0008-responses-passthrough/probes'
const files = oracleFiles(import.meta.url)
const pinNames = ['Math.random', 'performance.now', 'Date.now', 'globalThis.setTimeout', 'globalThis.clearTimeout', 'crypto.randomUUID']
const sourcePath = (specifier: string) => specifier.includes('ghc-proxy/src/')

function bindings(pattern: ts.BindingName): ts.Identifier[] {
  return ts.isIdentifier(pattern) ? [pattern] : pattern.elements.flatMap(e => ts.isBindingElement(e) ? bindings(e.name) : [])
}

function analyze(path: string) {
  const bytes = readFileSync(resolve(files.root, path))
  const source = ts.createSourceFile(path, bytes.toString('utf8'), ts.ScriptTarget.ESNext, true, ts.ScriptKind.TS)
  const options: ts.CompilerOptions = { noLib: true, noResolve: true }
  const host = ts.createCompilerHost(options)
  host.getSourceFile = name => name === path ? source : undefined
  const checker = ts.createProgram([path], options, host).getTypeChecker()
  const symbols = new Set<ts.Symbol>()
  const imports: { kind: string, specifier: string, bindings: string[], position: number }[] = []
  const callIdentifiers = new Set<string>()
  const calledBindings = new Set<string>()
  const pins: Record<string, number[]> = {}
  let firstSourceImport: number | null = null

  function addImport(kind: string, specifier: string, ids: ts.Identifier[], position: number) {
    imports.push({ kind, specifier, bindings: ids.map(id => id.text), position })
    if (!sourcePath(specifier)) return
    if (kind === 'ImportCall') firstSourceImport ??= position
    for (const id of ids) {
      const symbol = checker.getSymbolAtLocation(id)
      if (symbol) symbols.add(symbol)
    }
  }

  function recordImports(node: ts.Node) {
    if (ts.isImportDeclaration(node) && ts.isStringLiteralLike(node.moduleSpecifier)) {
      const ids: ts.Identifier[] = []
      const clause = node.importClause
      if (clause?.name) ids.push(clause.name)
      const named = clause?.namedBindings
      if (named) ids.push(...(ts.isNamespaceImport(named) ? [named.name] : named.elements.map(e => e.name)))
      addImport('ImportDeclaration', node.moduleSpecifier.text, ids, node.getStart(source))
    }
    if (ts.isCallExpression(node) && node.expression.kind === ts.SyntaxKind.ImportKeyword) {
      let parent = node.parent
      while (ts.isParenthesizedExpression(parent) || ts.isAwaitExpression(parent)) parent = parent.parent
      const ids = ts.isVariableDeclaration(parent) ? bindings(parent.name) : []
      const spec = node.arguments[0]
      addImport('ImportCall', ts.isStringLiteralLike(spec) ? spec.text : spec.getText(source), ids, node.getStart(source))
    }
    if (ts.isBinaryExpression(node) && node.operatorToken.kind === ts.SyntaxKind.EqualsToken) {
      const lhs = node.left.getText(source)
      if (pinNames.includes(lhs)) (pins[lhs] ??= []).push(node.getStart(source))
    }
    ts.forEachChild(node, recordImports)
  }

  function recordCalls(node: ts.Node) {
    if (ts.isCallExpression(node) || ts.isNewExpression(node)) {
      const path: ts.Identifier[] = []
      let target = node.expression
      while (ts.isPropertyAccessExpression(target) || ts.isElementAccessExpression(target)) {
        if (ts.isPropertyAccessExpression(target) && ts.isIdentifier(target.name)) path.push(target.name)
        target = target.expression
      }
      if (ts.isIdentifier(target)) path.push(target)
      for (const name of path) callIdentifiers.add(name.text)
      if (ts.isIdentifier(target)) {
        const symbol = checker.getSymbolAtLocation(target)
        if (symbol && symbols.has(symbol)) calledBindings.add(target.text)
      }
    }
    ts.forEachChild(node, recordCalls)
  }

  recordImports(source)
  recordCalls(source)
  return { path, sha256: digest(bytes), imports, callIdentifiers: [...callIdentifiers].sort(), calledBindings: [...calledBindings].sort(), pins, firstSourceImport }
}

const generators = [legacy, evidence].flatMap(dir => readdirSync(resolve(files.root, dir))
  .filter(name => name.startsWith('generate-') && name.endsWith('.ts')).sort().map(name => `${dir}/${name}`))
files.writeRecords(`${evidence}/provenance.json`, generators.map(analyze))
console.log(JSON.stringify({ typescript: ts.version, generators: generators.length }))
