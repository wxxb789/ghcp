// Parses the 0007c goal file and evidence into the two machine-readable oracles the goal's tests read:
// count-thresholds.oracle.json (the R-COUNTS literals) and mutation-plan.json (one id per planned
// mutation, mapped onto the recorded evidence rows).
//
// Invocation (from anywhere, with mdast on NODE_PATH):
//   GHCP_REPO_ROOT=<this repo> NODE_PATH=<dir with mdast-util-from-markdown> bun parse-mutation-plan.ts
import { createHash } from 'node:crypto'
import { readFileSync, writeFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { fromMarkdown } from 'mdast-util-from-markdown'
import { gfmFromMarkdown } from 'mdast-util-gfm'
import { gfm } from 'micromark-extension-gfm'

interface MarkdownNode {
  type: string
  value?: string
  children?: MarkdownNode[]
}

interface MarkdownTable {
  header: string[]
  rows: string[][]
}

const probes = 'docs/evidence/0007c-rewriter-number-hardening/probes'
const root = process.env.GHCP_REPO_ROOT
if (!root) throw new Error('Set GHCP_REPO_ROOT to the target checkout.')
process.chdir(root)

const parse = (source: string) =>
  fromMarkdown(source, { extensions: [gfm()], mdastExtensions: [gfmFromMarkdown()] }) as unknown as MarkdownNode

const text = (node: MarkdownNode | undefined): string => {
  if (!node) return ''
  if (node.type === 'text' || node.type === 'inlineCode') return node.value ?? ''
  return (node.children ?? []).map(text).join('')
}

const inlineChildren = (node: MarkdownNode | undefined) => node?.children?.[0]?.children ?? []

const inlineCodeValues = (node: MarkdownNode): string[] => {
  const values: string[] = []
  const walk = (current: MarkdownNode) => {
    if (current.type === 'inlineCode') values.push(current.value ?? '')
    for (const child of current.children ?? []) walk(child)
  }
  walk(node)
  return values
}

function findStrong(blocks: MarkdownNode[], label: string): MarkdownNode | undefined {
  for (const block of blocks) {
    if (block.type !== 'list') continue
    for (const item of block.children ?? []) {
      if (inlineChildren(item).some(inline => inline.type === 'strong' && text(inline) === label)) return item
    }
  }

  return undefined
}

function tablesIn(nodes: MarkdownNode[]): MarkdownTable[] {
  const tables: MarkdownTable[] = []
  const walk = (node: MarkdownNode) => {
    if (node.type === 'table') {
      const rows = (node.children ?? []).filter(row => row.type === 'tableRow')
      tables.push({
        header: (rows[0]?.children ?? []).map(cell => text(cell).trim()),
        rows: rows.slice(1).map(row => (row.children ?? []).map(cell => text(cell))),
      })
    }

    for (const child of node.children ?? []) walk(child)
  }
  nodes.forEach(walk)
  return tables
}

function section(document: MarkdownNode, heading: string): MarkdownNode[] {
  const children = document.children ?? []
  const start = children.findIndex(node => node.type === 'heading' && text(node) === heading)
  if (start < 0) throw new Error(`Missing ${heading} section`)
  const blocks: MarkdownNode[] = []
  for (const block of children.slice(start + 1)) {
    if (block.type === 'heading') break
    blocks.push(block)
  }

  return blocks
}

const goalBytes = readFileSync('goals/0007c-rewriter-number-hardening.md')
const evidenceBytes = readFileSync('docs/evidence/0007c-rewriter-number-hardening.md')
const goal = parse(goalBytes.toString('utf8'))
const evidence = parse(evidenceBytes.toString('utf8'))
const pinnedCommit = 'ee0b3d5'
if (!inlineCodeValues(evidence).includes(pinnedCommit))
  throw new Error('Evidence must identify the pinned ghc-proxy commit as inline code')

const doneWhen = section(goal, 'Done when')
const countItem = findStrong(doneWhen, 'Filtered counts (R-COUNTS; CodecTests unless marked; each at least):')
if (!countItem) throw new Error('Missing filtered-count item')
const countList = countItem.children?.find(child => child.type === 'list')?.children ?? []
const thresholds = countList.flatMap(item => {
  const inline = inlineChildren(item)
  const filter = inline[0]
  const separator = inline[1]
  const threshold = inline[2]
  if (filter?.type !== 'inlineCode' || text(separator) !== ' ' || threshold?.type !== 'strong')
    throw new Error(`Incomplete filtered-count item: ${text(item)}`)
  const literal = text(threshold)
  const value = Number(literal)
  if (!Number.isSafeInteger(value) || value < 1 || String(value) !== literal)
    throw new Error(`Invalid threshold ${literal}`)
  const filterText = text(filter)
  return [{ class: filterText.endsWith('*') ? filterText.slice(0, -1) : filterText, project: 'Ghcp.CodecTests', threshold: value }]
})

const planTables = tablesIn(doneWhen).filter(table => table.header[2] === 'Mutation each must catch')
if (planTables.length !== 1) throw new Error('Missing or duplicated test-quality table')
const actions = planTables[0].rows.flatMap(([area, , mutation]) =>
  mutation.split(';').map(entry => entry.trim()).filter(Boolean).map(entry => ({ area, entry })))
const planned = actions.map((action, index) => ({ ...action, id: `m${String(index + 1).padStart(3, '0')}` }))

const heads = ['Id', 'Mutation', 'Test', 'Red log', 'Green log', 'Result']
const evidenceTables = tablesIn(section(evidence, 'Mutation proofs')).filter(table => table.header.length === heads.length)
if (evidenceTables.length !== 1 || !heads.every((head, index) => evidenceTables[0].header[index] === head))
  throw new Error('Missing or invalid mutation evidence table')

const recorded = new Map<string, string>()
for (const row of evidenceTables[0].rows) {
  const [id, , , , , result] = row
  if (!id || recorded.has(id)) throw new Error(`Missing or duplicate evidence id ${id}`)
  recorded.set(id, result.trim())
}

const plan = planned.map(({ area, entry, id }) => {
  const result = recorded.get(id)
  if (result === undefined) throw new Error(`Missing evidence row ${id}`)
  recorded.delete(id)
  if (result !== 'red') throw new Error(`Mutation ${id} result must be 'red', got '${result}'`)
  return { area, entry, id, result: 'caught' }
})
if (recorded.size) throw new Error(`Unplanned evidence ids: ${[...recorded.keys()].join(', ')}`)

const digest = (bytes: Uint8Array) => createHash('sha256').update(bytes).digest('hex')
const writeJson = (path: string, value: unknown) => {
  const bytes = Buffer.from(`${JSON.stringify(value, null, 2)}\n`)
  writeFileSync(resolve(root, path), bytes)
  return { path, sha256: digest(bytes) }
}

const outputs = [
  writeJson(`${probes}/count-thresholds.oracle.json`, thresholds),
  writeJson(`${probes}/mutation-plan.json`, plan),
]
writeJson(`${probes}/parse-mutation-plan.manifest.json`, {
  pinnedCommit,
  inputs: [
    { path: 'goals/0007c-rewriter-number-hardening.md', sha256: digest(goalBytes) },
    { path: 'docs/evidence/0007c-rewriter-number-hardening.md', sha256: digest(evidenceBytes) },
  ],
  outputs,
})

console.log(JSON.stringify({ script: 'parse-mutation-plan.ts', thresholds: thresholds.length, mutations: plan.length }))
