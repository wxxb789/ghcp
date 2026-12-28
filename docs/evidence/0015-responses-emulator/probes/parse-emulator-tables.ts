import { readFileSync } from 'node:fs'
import { oracle } from './oracle-run'

/**
 * Parses Goal 0015's R-COUNTS table, the prepare/decorate/resource/input-tokens case tables and
 * the Host parity method table with mdast + GFM, writing matrix-rows.oracle.json,
 * count-thresholds.oracle.json and the CI thresholds file.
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

const goalText = readFileSync('goals/0015-responses-emulator.md', 'utf8')
const evidenceText = readFileSync('docs/evidence/0015-responses-emulator.md', 'utf8')
if (goalText.length === 0 || evidenceText.length === 0) throw new Error('empty goal or evidence input')
const tree = parse(goalText)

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
  const start = children.findIndex(node => node.type === 'heading' && textOf(node).trim() === heading)
  if (start < 0) throw new Error(`Missing ${heading} section`)
  const blocks: Node[] = []
  for (const block of children.slice(start + 1)) {
    if (block.type === 'heading') break
    blocks.push(block)
  }

  return blocks
}

const doneWhen = section(tree, 'Done when')
const countTables = tablesIn(doneWhen).filter(table => {
  const header = table.children?.[0]
  const cells = (header?.children ?? []).map(textOf).map(cell => cell.trim())
  return cells.length === 4
    && cells[0] === 'Class'
    && cells[1] === 'Project'
    && cells[2] === 'Threshold'
    && cells[3] === 'Composition'
})
if (countTables.length !== 1) throw new Error(`expected exactly one R-COUNTS table, found ${countTables.length}`)
const countRows = (countTables[0].children ?? []).slice(1).map(row => (row.children ?? []).map(cell => textOf(cell).trim()))
if (countRows.length === 0) throw new Error('the R-COUNTS table is empty')
const thresholds = countRows.map(([name, project, threshold]) => {
  const value = Number.parseInt((threshold ?? '').replaceAll('`', ''), 10)
  if (!name || !project || !Number.isInteger(value) || value <= 0) throw new Error(`bad threshold row: ${name}/${project}/${threshold}`)
  return { class: name, project, threshold: value }
})

const main = (tree.children ?? []).find(node => node.type === 'heading' && textOf(node).trim() === 'Why')
const afterWhy = main ? (tree.children ?? []).slice((tree.children ?? []).indexOf(main) + 1) : tree.children ?? []
const blocks: Node[] = []
for (const block of afterWhy) {
  if (block.type === 'heading' && textOf(block).trim() === 'Out of scope') break
  blocks.push(block)
}

const caseTables: Record<string, string[]> = {}
let label = ''
for (const block of blocks) {
  if (block.type === 'paragraph') {
    const text = textOf(block).trim()
    if (text.includes('Prepare rows')) label = 'prepare'
    else if (text.includes('Decorate rows')) label = 'decorate'
    else if (text.includes('Resource rows')) label = 'resources'
    else if (text.includes('Input-tokens rows')) label = 'inputTokens'
    else if (text.includes('ResponsesEmulatorParityTests')) label = 'host'
  }
  if (block.type !== 'table') continue
  const rows = (block.children ?? []).map(row => (row.children ?? []).map(cell => textOf(cell).trim()))
  const header = rows[0] ?? []
  if (header[0] === '#' && header[1] === 'Case' && header[2] === 'Expectation') {
    if (!['prepare', 'decorate', 'resources', 'inputTokens'].includes(label)) throw new Error(`Unclassified case table (${label})`)
    if (caseTables[label]) throw new Error(`Duplicate case table ${label}`)
    caseTables[label] = rows.slice(1).map(row => row[1] ?? '')
  } else if (header[0] === '#' && header[1] === 'Method' && header[2] === 'Case / assertion') {
    if (label !== 'host') throw new Error(`Host method table missing its label (${label})`)
    if (caseTables.host) throw new Error('Duplicate Host method table')
    caseTables.host = rows.slice(1).map(row => row[1] ?? '')
  }
}

const expectedCounts: Record<string, number> = { prepare: 24, decorate: 14, resources: 13, inputTokens: 12, host: 25 }
for (const [key, expected] of Object.entries(expectedCounts)) {
  const values = caseTables[key]
  if (!values) throw new Error(`Missing ${key} table`)
  if (values.length !== expected) throw new Error(`${key} table has ${values.length} rows, expected ${expected}`)
  if (values.some(value => value.length === 0)) throw new Error(`Empty ${key} row`)
  if (new Set(values).size !== values.length) throw new Error(`Duplicate ${key} row`)
}

run.json('docs/evidence/0015-responses-emulator/probes/count-thresholds.oracle.json', thresholds)
run.json('docs/evidence/0015-responses-emulator/count-thresholds.json', thresholds)
run.json('docs/evidence/0015-responses-emulator/probes/matrix-rows.oracle.json', {
  prepare: caseTables.prepare,
  decorate: caseTables.decorate,
  resources: caseTables.resources,
  inputTokens: caseTables.inputTokens,
  host: caseTables.host,
})
run.finish()
