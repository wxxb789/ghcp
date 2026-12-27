// Parses Goal 0011c's R-COUNTS and mutation-plan tables with mdast + GFM and the parity rows
// tagged 0011c, then verifies the removed cross-wire-pending delta row is gone.
// Writes probes/matrix-rows.oracle.json, probes/count-thresholds.oracle.json,
// probes/mutation-plan.json and docs/evidence/0011c-cross-wire-overload-fallback/count-thresholds.json.
// Invocation: bun docs/evidence/0011c-cross-wire-overload-fallback/probes/parse-cross-wire-fallback-tables.ts
import { createHash } from 'node:crypto'
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'

interface MarkdownNode {
  type: string
  value?: string
  children?: MarkdownNode[]
}

const script = fileURLToPath(import.meta.url)
const root = resolve(dirname(script), '../../../..')
const proxy = resolve(process.env.GHCP_PROXY_ROOT ?? 'Q:/.tools/temp/ghc-proxy-ee0b3d56')
const probes = 'docs/evidence/0011c-cross-wire-overload-fallback/probes'
const goalPath = 'goals/0011c-cross-wire-overload-fallback.md'
const parityPath = 'docs/design/parity-matrix.md'
const require = createRequire(join(existsSync(join(proxy, 'package.json')) ? proxy : root, 'package.json'))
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

const walk = function* (node: MarkdownNode): Generator<MarkdownNode> {
  yield node
  for (const child of node.children ?? []) yield* walk(child)
}

const allTables = (doc: MarkdownNode): { section: string, rows: string[][] }[] => {
  const result: { section: string, rows: string[][] }[] = []
  let section = ''
  const visit = (node: MarkdownNode) => {
    if (node.type === 'heading') section = textOf(node).trim()
    if (node.type === 'table') result.push({ section, rows: tableRows(node) })
    for (const child of node.children ?? []) visit(child)
  }
  visit(doc)
  return result
}

const wrote: string[] = []
const files: { path: string, sha256: string }[] = []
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
const parityBytes = readFileSync(join(root, parityPath))
const goalText = goalBytes.toString('utf8')
const parityText = parityBytes.toString('utf8')
const goal = parse(goalText)
const parity = parse(parityText)
const goalTextJoined = [...walk(goal)].map(textOf).join('\n')
const tables = allTables(goal)

const countTable = tables.find(table => table.rows[0]?.join('|') === 'Class|Project|Threshold|Composition')
if (!countTable) throw new Error('Missing R-COUNTS table')
const thresholds: { class: string, project: string, threshold: number }[] = []
const classes: { class: string, project: string, threshold: number, composition: string[] }[] = []
for (const [name, project, threshold, composition] of countTable.rows.slice(1)) {
  const parsed = Number(threshold)
  if (!name || !project || !Number.isInteger(parsed) || parsed <= 0)
    throw new Error(`Unrecognized count row: ${name} / ${project} / ${threshold}`)
  thresholds.push({ class: name, project, threshold: parsed })
  classes.push({
    class: name,
    project,
    threshold: parsed,
    composition: (composition ?? '').split(';').map(item => item.trim()).filter(item => item.length > 0),
  })
}
if (thresholds.length !== 7) throw new Error(`Expected 7 count rows, found ${thresholds.length}`)
const codecTotal = thresholds.filter(row => row.project === 'Ghcp.CodecTests').reduce((sum, row) => sum + row.threshold, 0)
const hostTotal = thresholds.filter(row => row.project === 'Ghcp.HostTests').reduce((sum, row) => sum + row.threshold, 0)
if (codecTotal !== 21 || hostTotal !== 12) throw new Error(`Count totals ${codecTotal}+${hostTotal} != 21+12`)

const mutationTable = tables.find(table => table.rows[0]?.[0] === 'Id' && (table.rows[0]?.[1] ?? '').startsWith('Planned mutation'))
if (!mutationTable) throw new Error('Missing mutation plan table')
const mutations: { id: string, area: string, entry: string, proof: string, result: string }[] = []
const matrixMutations: { id: string, proofTest: string }[] = []
for (const cells of mutationTable.rows.slice(1)) {
  const id = cells[0]
  const planned = cells[1]
  const change = cells.slice(2, -1).join(' | ')
  const proof = cells[cells.length - 1]
  if (!/^x\d{2}$/.test(id ?? '')) throw new Error(`Unrecognized mutation id ${id}`)
  if (!proof || !planned || !change) throw new Error(`Incomplete mutation row ${id}`)
  if (mutations.some(item => item.id === id)) throw new Error(`Duplicate mutation id ${id}`)
  mutations.push({
    id,
    area: 'Cross-wire overload fallback',
    entry: `${id}: ${planned} - ${change}`,
    proof,
    result: 'caught',
  })
  matrixMutations.push({ id, proofTest: proof })
}
if (mutations.length !== 9) throw new Error(`Expected 9 mutations, found ${mutations.length}`)

const deltaId = 'overload-fallback-cross-wire-pending'
if (!goalTextJoined.includes(deltaId)) throw new Error(`Goal contract does not mention the removed delta ${deltaId}`)
if (parityText.includes('`' + deltaId + '`')) throw new Error(`Delta row ${deltaId} is still present in parity-matrix.md`)

const parityRows: { table: string, surface: string }[] = []
for (const table of allTables(parity)) {
  const header = table.rows[0] ?? []
  for (const row of table.rows.slice(1)) {
    if (!row.some(cell => cell.includes('0011c'))) continue
    parityRows.push({ table: (header[0] ?? '').trim(), surface: (row[0] ?? '').trim() })
  }
}
if (parityRows.length < 1) throw new Error('Expected at least one parity row tagged 0011c')

json(`${probes}/count-thresholds.oracle.json`, thresholds)
json('docs/evidence/0011c-cross-wire-overload-fallback/count-thresholds.json', thresholds)
json(`${probes}/mutation-plan.json`, mutations)
json(`${probes}/matrix-rows.oracle.json`, {
  classes,
  parityRows,
  deltaRemoval: deltaId,
  mutations: matrixMutations,
})
save(`${probes}/parse-cross-wire-fallback-tables.out.txt`, `${wrote.join('\n')}\n`)
save(`${probes}/parse-cross-wire-fallback-tables.manifest.json`, `${JSON.stringify({
  files,
  inputs: [
    { path: goalPath, sha256: createHash('sha256').update(goalBytes).digest('hex') },
    { path: parityPath, sha256: createHash('sha256').update(parityBytes).digest('hex') },
  ],
}, null, 2)}\n`)
console.log(JSON.stringify({
  script: 'parse-cross-wire-fallback-tables.ts',
  thresholds: thresholds.length,
  mutations: mutations.length,
  parityRows: parityRows.length,
}))
