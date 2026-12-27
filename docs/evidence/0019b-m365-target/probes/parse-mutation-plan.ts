import { existsSync, readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { oracle } from './oracle-run'

/**
 * Parses the 0019b test-quality table and the evidence mutation table with mdast + GFM and writes
 * mutation-plan.json. `result` is derived from the evidence row and its existing logs, never copied
 * from a hardcoded value.
 */
const run = oracle(import.meta.url)
const { fromMarkdown } = await import(run.module('mdast-util-from-markdown'))
const { gfmFromMarkdown } = await import(run.module('mdast-util-gfm'))
const { gfm } = await import(run.module('micromark-extension-gfm'))

interface Node {
  type: string
  value?: string
  children?: Node[]
  url?: string
}

const parse = (source: string) =>
  fromMarkdown(source, { extensions: [gfm()], mdastExtensions: [gfmFromMarkdown()] }) as Node

const goalText = readFileSync('goals/0019b-m365-target.md', 'utf8')
const evidenceText = readFileSync('docs/evidence/0019b-m365-target.md', 'utf8')
const goal = parse(goalText)
const evidence = parse(evidenceText)

function textOf(node: Node | undefined): string {
  if (!node) return ''
  if (node.type === 'text' || node.type === 'inlineCode') return node.value ?? ''
  return (node.children ?? []).map(textOf).join('')
}

function tablesIn(nodes: Node[]): Node[] {
  const found: Node[] = []
  const walk = (node: Node) => {
    if (node.type === 'table') found.push(node)
    for (const child of node.children ?? []) walk(child)
  }
  nodes.forEach(walk)
  return found
}

function section(document: Node, heading: string): Node[] {
  const children = document.children ?? []
  const start = children.findIndex(node => node.type === 'heading' && textOf(node) === heading)
  if (start < 0) throw new Error(`Missing ${heading} section`)
  const blocks: Node[] = []
  for (const block of children.slice(start + 1)) {
    if (block.type === 'heading') break
    blocks.push(block)
  }

  return blocks
}

const planTables = tablesIn([goal]).filter(table => {
  const header = table.children?.[0]
  const cells = (header?.children ?? []).map(textOf).map(cell => cell.trim())
  return cells.length === 4
    && cells[0] === 'Id'
    && cells[1] === 'Area'
    && cells[2] === 'Proof test (display name)'
    && cells[3].startsWith('One-line mutation')
})
if (planTables.length !== 1) throw new Error(`Missing or duplicated test-quality table: ${planTables.length}`)

const planned: { area: string; entry: string; id: string; proof: string }[] = []
for (const row of (planTables[0].children ?? []).slice(1)) {
  const cells = (row.children ?? []) as Node[]
  const id = textOf(cells[0]).trim()
  const area = textOf(cells[1]).trim()
  const proof = textOf(cells[2]).trim()
  const entry = textOf(cells[3]).trim()
  if (!id || !area || !proof || !entry) throw new Error(`Empty test-quality cell in row ${id}`)
  if (planned.some(item => item.id === id)) throw new Error(`Duplicate planned mutation id ${id}`)
  planned.push({ area, entry, id, proof })
}

const heads = ['Id', 'Mutation', 'Test', 'Red log', 'Green log', 'Result']
const evidenceSection = section(evidence, 'Mutation proofs')
const evidenceTableCandidates = tablesIn(evidenceSection)
const evidenceTables = evidenceTableCandidates.filter(table => {
  const header = table.children?.[0]
  const cells = (header?.children ?? []).map(textOf).map(cell => cell.trim())
  return cells.length === heads.length && heads.every((head, index) => cells[index] === head)
})
if (evidenceTables.length !== 1)
  throw new Error(`Missing or invalid mutation evidence table (${evidenceTables.length} candidates)`)

interface EvidenceRow {
  result: string
  links: string[]
}

const recorded = new Map<string, EvidenceRow>()
for (const row of (evidenceTables[0].children ?? []).slice(1)) {
  const cells = (row.children ?? []) as Node[]
  const id = textOf(cells[0]).trim()
  if (!id || recorded.has(id)) throw new Error(`Missing or duplicate evidence id ${id}`)
  const links: string[] = []
  for (const cell of cells) {
    const walk = (node: Node) => {
      if (node.type === 'link' && node.url) links.push(node.url)
      for (const child of node.children ?? []) walk(child)
    }
    walk(cell)
  }

  recorded.set(id, { result: textOf(cells[5]).trim(), links })
}

function deriveResult(id: string, entry: EvidenceRow | undefined): string {
  if (!entry) return 'not run'
  if (entry.result !== 'red') return entry.result === '' ? 'not run' : entry.result
  const hasLog = (color: string) => entry.links.some(link =>
    link.includes(`.${color}.`) && existsSync(resolve(run.root, 'docs/evidence', link)))
  return hasLog('red') && hasLog('green') ? 'caught' : 'not run'
}

const plan = planned.map(({ area, entry, id, proof }) => ({
  area,
  entry,
  id,
  proof,
  result: deriveResult(id, recorded.get(id)),
}))
for (const id of recorded.keys()) {
  if (!planned.some(item => item.id === id)) throw new Error(`Unplanned evidence id ${id}`)
}

run.json('docs/evidence/0019b-m365-target/probes/mutation-plan.json', plan)
run.finish()
