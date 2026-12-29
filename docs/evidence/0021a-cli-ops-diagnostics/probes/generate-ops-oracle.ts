import { createHash } from 'node:crypto'
import { mkdirSync, writeFileSync } from 'node:fs'
import { join, resolve } from 'node:path'
import type * as AST from 'typescript'
import { importLocal, json } from './parse-count-thresholds'

export const referenceCommit = 'ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f'
export const sources = [
  'src/debug.ts',
  'src/selfcheck.ts',
  'src/routes/responses/strategy.ts',
  'tests/responses-input-sanitization.test.ts',
] as const
export const oracleFiles = ['debug-oracle.json', 'dump-oracle.json'] as const

export function sha256(bytes: Uint8Array | string): string {
  return createHash('sha256').update(bytes).digest('hex')
}

function one<T>(nodes: T[], what: string): T {
  if (nodes.length !== 1) throw new Error(`Expected one ${what}, found ${nodes.length}`)
  return nodes[0]
}

async function generate(out: string) {
  const ts: typeof AST = await importLocal('typescript')
  const proxy = resolve(process.env.GHCP_PROXY_ROOT ?? 'Q:/.tools/temp/ghc-proxy-ee0b3d56')
  const git = (...args: string[]) => {
    const result = Bun.spawnSync(['git', '-C', proxy, ...args], { env: { ...process.env, GIT_OPTIONAL_LOCKS: '0' } })
    if (result.exitCode !== 0) throw new Error(result.stderr.toString())
    return result.stdout
  }

  const commit = git('rev-parse', 'HEAD').toString().trim()
  const clean = git('status', '--porcelain', '-z').length === 0
  if (!clean || commit !== referenceCommit) throw new Error(`Expected clean reference ${referenceCommit}; got ${commit}, clean=${clean}`)

  const bytes = sources.map(path => git('show', `${commit}:${path}`))
  const parseSource = (index: number) =>
    ts.createSourceFile(sources[index], bytes[index].toString(), ts.ScriptTarget.Latest, true)
  const [debug, selfcheck, strategy] = [parseSource(0), parseSource(1), parseSource(2)]

  function nodes<T extends AST.Node>(root: AST.Node, predicate: (node: AST.Node) => node is T): T[] {
    const matches: T[] = []
    function walk(node: AST.Node) {
      if (predicate(node)) matches.push(node)
      ts.forEachChild(node, walk)
    }
    walk(root)
    return matches
  }

  function named<T extends AST.NamedDeclaration>(
    scope: AST.Node, predicate: (node: AST.Node) => node is T, name: string,
  ): T {
    return one(nodes(scope, predicate).filter(node => node.name?.getText() === name), name)
  }
  const properties = (type: AST.TypeLiteralNode | AST.InterfaceDeclaration) => type.members
    .filter(ts.isPropertySignature).map(node => ({ name: node.name.getText(), optional: !!node.questionToken }))

  const debugInfo = named(debug, ts.isInterfaceDeclaration, 'DebugInfo')
  const nestedDebug = (name: string) => {
    const type = one(debugInfo.members.filter(ts.isPropertySignature).filter(node => node.name.getText() === name), name).type
    if (!type || !ts.isTypeLiteralNode(type)) throw new Error(`Expected literal type for DebugInfo.${name}`)
    return properties(type)
  }

  const calls = (root: AST.Node, name: string) =>
    nodes(root, ts.isCallExpression).filter(node => node.expression.getText() === name)
  const object = (node: AST.Node | undefined, name: string) => {
    if (!node || !ts.isObjectLiteralExpression(node)) throw new Error(`Expected object for ${name}`)
    return node
  }
  const keys = (node: AST.ObjectLiteralExpression) => node.properties.map(property => property.name!.getText())
  const runSelfcheck = named(selfcheck, ts.isFunctionDeclaration, 'runSelfCheck')
  const resultName = one(calls(runSelfcheck, 'JSON.stringify'), 'selfcheck JSON.stringify').arguments[0].getText()
  const selfcheckResult = object(named(runSelfcheck, ts.isVariableDeclaration, resultName).initializer, 'selfcheck result')

  const writeDump = named(strategy, ts.isFunctionDeclaration, 'dumpFailedPayload')
  const dumpObject = object(one(calls(writeDump, 'JSON.stringify'), 'dump JSON.stringify').arguments[0], 'dump')
  const errorObject = object(one(dumpObject.properties.filter(ts.isPropertyAssignment)
    .filter(property => property.name.getText() === 'error'), 'dump error').initializer, 'dump error')
  const constant = (name: string) => named(strategy, ts.isVariableDeclaration, name).initializer!.getText()
  const status = one(nodes(strategy, ts.isBinaryExpression).filter(node =>
    node.operatorToken.kind === ts.SyntaxKind.EqualsEqualsEqualsToken && node.left.getText() === 'error.status'), 'dump status')
  const dumpPayload = one(calls(strategy, 'dumpFailedPayload'), 'dump call').arguments[0].getText()
  const sentPayload = one(calls(strategy, 'copilotClient.createResponses'), 'upstream Responses call').arguments[0].getText()
  if (sentPayload !== dumpPayload) throw new Error('The dump no longer uses the upstream request payload')

  const [debugOracle, dumpOracle] = oracleFiles
  const outputs = {
    [debugOracle]: json({
      reference: {
        debug: { root: properties(debugInfo), runtime: nestedDebug('runtime'), paths: nestedDebug('paths') },
        selfcheck: {
          root: keys(selfcheckResult),
          tokenProbe: properties(named(selfcheck, ts.isInterfaceDeclaration, 'EncodingProbe')),
          runtimeProbe: properties(named(selfcheck, ts.isInterfaceDeclaration, 'RuntimeProbe')),
        },
      },
      adaptations: {
        runtime: ['name', 'version', 'rid'],
        removedPath: 'CONFIG_MIGRATION_BACKUP_PATH',
        credentialMigrationPending: false,
        addedBlock: 'm365',
      },
    }),
    [dumpOracle]: json({
      status: Number(status.right.getText()),
      keys: keys(dumpObject),
      errorKeys: keys(errorObject),
      retention: Number(constant('MAX_DUMPS')),
      filenamePattern: constant('DUMP_FILE_RE'),
      timestampCharactersReplacedWithDash: constant('TIMESTAMP_CHARS_RE'),
      payload: { reference: dumpPayload, ghcp: 'UpstreamAttempt.Body', stage: 'shaped upstream request' },
    }),
  }

  mkdirSync(out, { recursive: true })
  for (const [file, content] of Object.entries(outputs)) writeFileSync(join(out, file), content)
  writeFileSync(join(out, 'ops-oracle.manifest.json'), json({
    commit,
    clean,
    sources: Object.fromEntries(sources.map((path, index) => [path, { sha256: sha256(bytes[index]) }])),
    files: Object.fromEntries(oracleFiles.map(file => [file, { sha256: sha256(outputs[file]) }])),
  }))
}

if (import.meta.main) {
  const out = process.argv[2]
  if (!out) throw new Error('Usage: bun generate-ops-oracle.ts <output-directory>')
  await generate(out)
}
