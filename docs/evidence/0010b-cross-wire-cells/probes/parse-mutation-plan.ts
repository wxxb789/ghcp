// Parses Goal 0010b's mutation table and the evidence mutation table with mdast + GFM and writes
// probes/mutation-plan.json. Invocation: NODE_PATH=<mdast packages> bun parse-mutation-plan.ts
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
const evidencePath = 'docs/evidence/0010b-cross-wire-cells.md'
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

const allTables = (rootNode: MarkdownNode): string[][][] => {
  const result: string[][][] = []
  const visit = (node: MarkdownNode) => {
    if (node.type === 'table') result.push(tableRows(node))
    for (const child of node.children ?? []) visit(child)
  }

  visit(rootNode)
  return result
}

const goalBytes = readFileSync(join(root, goalPath))
const evidenceBytes = readFileSync(join(root, evidencePath))
const goalTables = allTables(parse(goalBytes.toString('utf8')))
const evidenceTables = allTables(parse(evidenceBytes.toString('utf8')))

const goalMutationTables = goalTables.filter(table => table[0]?.[0] === 'Area' && (table[0]?.[2] ?? '').startsWith('Mutation'))
if (goalMutationTables.length !== 1) throw new Error('Missing or duplicated test-quality table')
const planned = goalMutationTables[0]!.slice(1).map(([area, proof, mutation], index) => {
  const match = /(n\d{3})/.exec(mutation ?? '')
  const id = match?.[1] ?? `n${String(index + 1).padStart(3, '0')}`
  if (!area?.trim()) throw new Error(`Empty area for ${id}`)
  if (!mutation?.trim()) throw new Error(`Empty mutation cell for ${id}`)
  return { area: area.trim(), entry: mutation.trim(), proof: (proof ?? '').trim(), id }
})
if (planned.length !== 14) throw new Error(`Expected 14 planned mutations, found ${planned.length}`)
if (new Set(planned.map(item => item.id)).size !== planned.length) throw new Error('Duplicate mutation id')

const heads = ['Id', 'Mutation', 'Test', 'Red log', 'Green log', 'Result']
const evidenceMutationTables = evidenceTables.filter(table =>
  table[0]?.length === heads.length && heads.every((head, index) => table[0]?.[index] === head))
if (evidenceMutationTables.length !== 1) throw new Error('Missing or invalid mutation evidence table')
const recorded = new Map<string, string>()
for (const row of evidenceMutationTables[0]!.slice(1)) {
  const id = row[0]?.replace(/`/g, '').trim() ?? ''
  if (!id || recorded.has(id)) throw new Error(`Missing or duplicate evidence id ${id}`)
  const status = (row[5] ?? '').trim().replace(/`/g, '')
  const result = status === 'red' ? 'caught' : status
  recorded.set(id, result)
}

const plan = planned.map(({ area, entry, id, proof }) => {
  const result = recorded.get(id)
  if (result === undefined) throw new Error(`Missing evidence row ${id}`)
  recorded.delete(id)
  if (result !== 'caught' && result !== 'not run') throw new Error(`Mutation ${id} result must be caught/not run, got '${result}'`)
  return { area, entry, id, result, proof }
})
if (recorded.size) throw new Error(`Unplanned evidence ids: ${[...recorded.keys()].join(', ')}`)

const jsonPath = `${probes}/mutation-plan.json`
const jsonText = `${JSON.stringify(plan, null, 2)}\n`
const target = resolve(root, jsonPath)
mkdirSync(dirname(target), { recursive: true })
writeFileSync(target, jsonText)
const outText = `wrote ${jsonPath}\n`
const outPath = `${probes}/parse-mutation-plan.out.txt`
writeFileSync(resolve(root, outPath), outText)
const sha = (bytes: Uint8Array) => createHash('sha256').update(bytes).digest('hex')
const manifest = {
  files: [
    { path: jsonPath, sha256: sha(Buffer.from(jsonText)) },
    { path: outPath, sha256: sha(Buffer.from(outText)) },
  ],
  inputs: [
    { path: goalPath, sha256: sha(goalBytes) },
    { path: evidencePath, sha256: sha(evidenceBytes) },
  ],
}
writeFileSync(resolve(root, `${probes}/parse-mutation-plan.manifest.json`), `${JSON.stringify(manifest, null, 2)}\n`)
console.log(JSON.stringify({ script: 'parse-mutation-plan.ts', mutations: plan.length }))
