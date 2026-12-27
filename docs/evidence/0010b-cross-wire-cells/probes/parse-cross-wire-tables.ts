// Parses Goal 0010b's filtered-counts table and the Chat -> Responses, Chat -> Messages and
// Responses -> Messages row tables with mdast + GFM. Writes the matrix-row and threshold oracles.
// Invocation: NODE_PATH=<mdast packages> bun parse-cross-wire-tables.ts
import { createHash } from 'node:crypto'
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'

interface MarkdownNode {
  type: string
  value?: string
  children?: MarkdownNode[]
}

const script = fileURLToPath(import.meta.url)
const probes = 'docs/evidence/0010b-cross-wire-cells/probes'
const root = resolve(dirname(script), '../../../..')
const goalPath = 'goals/0010b-cross-wire-cells.md'
const require = createRequire(join(root, 'package.json'))
const load = async (specifier: string) => await import(pathToFileURL(require.resolve(specifier)).href)
const { fromMarkdown } = await load('mdast-util-from-markdown')
const { gfmFromMarkdown } = await load('mdast-util-gfm')
const { gfm } = await load('micromark-extension-gfm')

const parse = (source: string): MarkdownNode =>
  fromMarkdown(source, { extensions: [gfm()], mdastExtensions: [gfmFromMarkdown()] }) as MarkdownNode

const textOf = (node: MarkdownNode): string =>
  node.type === 'text' || node.type === 'inlineCode' ? (node.value ?? '') : (node.children ?? []).map(textOf).join('')

const tableRows = (table: MarkdownNode): string[][] =>
  (table.children ?? []).map(row => (row.children ?? []).map(cell => textOf(cell).trim()))

const wrote: string[] = []
const files: { path: string; sha256: string }[] = []
const save = (path: string, text: string) => {
  const target = resolve(root, path)
  mkdirSync(dirname(target), { recursive: true })
  const bytes = Buffer.from(text, 'utf8')
  writeFileSync(target, bytes)
  wrote.push(`wrote ${path}`)
  files.push({ path, sha256: createHash('sha256').update(bytes).digest('hex') })
}
const json = (path: string, value: unknown) => save(path, `${JSON.stringify(value, null, 2)}\n`)

const goalBytes = readFileSync(join(root, goalPath))
const goal = parse(goalBytes.toString('utf8'))

const sections: Record<string, string> = { C: 'ChatToResponses', D: 'ChatToMessages', E: 'ResponsesToMessages' }
const groupNames: Record<string, string> = { Request: 'request', Response: 'response', Stream: 'stream' }
const rows: Record<string, string[]> = {}
let section: string | null = null
let group: string | null = null
let thresholds: { class: string; project: string; threshold: number }[] | null = null

const walk = function* (node: MarkdownNode): Generator<MarkdownNode> {
  yield node
  for (const child of node.children ?? []) yield* walk(child)
}

for (const node of walk(goal)) {
  if (node.type === 'heading') {
    const text = textOf(node).trim()
    const match = /^([CDE])\./.exec(text)
    if (match) section = sections[match[1]!] ?? null
    else if (/^[A-Z]\./.test(text) || /^\d+\./.test(text)) section = null
    continue
  }

  if (node.type === 'paragraph') {
    const text = textOf(node).trim()
    const match = /^(Request|Response|Stream) rows/.exec(text)
    if (match) group = groupNames[match[1]!] ?? null
    continue
  }

  if (node.type !== 'table') continue
  const table = tableRows(node)
  const header = table[0] ?? []
  if (header[0] === 'Class' && header[1] === 'Project' && header[2] === 'Threshold' && header[3] === 'Composition') {
    if (thresholds) throw new Error('Duplicate filtered-counts table')
    thresholds = table.slice(1).map(([name, project, threshold]) => {
      const parsed = Number(threshold)
      if (!name || !project || !Number.isInteger(parsed) || parsed <= 0)
        throw new Error(`Unrecognized count row: ${name} / ${project} / ${threshold}`)
      return { class: name, project, threshold: parsed }
    })
    continue
  }

  if (section && group && header[0] === '#') {
    const names = table.slice(1).map(cells => (cells[1] ?? '').replace(/`/g, '').trim())
    if (names.some(name => !name)) throw new Error(`Empty case name in ${section}-${group}`)
    if (new Set(names).size !== names.length) throw new Error(`Duplicate case name in ${section}-${group}`)
    const key = `${section}-${group}`
    if (rows[key]) throw new Error(`Duplicate table ${key}`)
    rows[key] = names
  }
}

const expected: Record<string, number> = {
  'ChatToResponses-request': 27,
  'ChatToResponses-response': 12,
  'ChatToResponses-stream': 10,
  'ChatToMessages-request': 28,
  'ChatToMessages-response': 5,
  'ChatToMessages-stream': 5,
  'ResponsesToMessages-request': 21,
  'ResponsesToMessages-response': 5,
  'ResponsesToMessages-stream': 5,
}
for (const [key, count] of Object.entries(expected)) {
  if ((rows[key]?.length ?? 0) !== count)
    throw new Error(`${key}: parsed ${rows[key]?.length ?? 0} rows, expected ${count}`)
}
if (!thresholds) throw new Error('Missing filtered-counts table')
if (thresholds.length !== 18) throw new Error(`Expected 18 threshold rows, found ${thresholds.length}`)

json(`${probes}/matrix-rows.oracle.json`, rows)
json(`${probes}/count-thresholds.oracle.json`, thresholds)
json('docs/evidence/0010b-cross-wire-cells/count-thresholds.json', thresholds)
save(`${probes}/parse-cross-wire-tables.out.txt`, `${wrote.join('\n')}\n`)
save(`${probes}/parse-cross-wire-tables.manifest.json`, `${JSON.stringify({
  files,
  inputs: [{ path: goalPath, sha256: createHash('sha256').update(goalBytes).digest('hex') }],
}, null, 2)}\n`)
console.log(JSON.stringify({ script: 'parse-cross-wire-tables.ts', rows: Object.keys(rows).length, thresholds: thresholds.length }))
