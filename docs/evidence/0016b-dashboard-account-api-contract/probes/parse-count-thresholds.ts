import { readFileSync } from 'node:fs'
import { oracle } from './oracle-run'

/**
 * Parses the 0016b R-COUNTS table with mdast + GFM and writes the thresholds the CI step reads,
 * so a lowered threshold in the committed count-thresholds.json fails the evidence tests.
 */
const run = oracle(import.meta.url)
const { fromMarkdown } = await import(run.module('mdast-util-from-markdown'))
const { gfmFromMarkdown } = await import(run.module('mdast-util-gfm'))
const { gfm } = await import(run.module('micromark-extension-gfm'))

interface Node {
  type: string
  value?: string
  children?: Node[]
}

const parse = (source: string) =>
  fromMarkdown(source, { extensions: [gfm()], mdastExtensions: [gfmFromMarkdown()] }) as Node

const goalText = readFileSync('goals/0016b-dashboard-account-api-contract.md', 'utf8')
const evidenceText = readFileSync('docs/evidence/0016b-dashboard-account-api-contract.md', 'utf8')
if (goalText.length === 0 || evidenceText.length === 0) throw new Error('empty goal or evidence input')
const tree = parse(goalText)

function tablesIn(nodes: Node[]): Node[] {
  const found: Node[] = []
  for (const node of nodes) {
    if (node.type === 'table') found.push(node)
    if (node.children) found.push(...tablesIn(node.children))
  }

  return found
}

function textOf(node: Node): string {
  if (typeof node.value === 'string') return node.value
  return (node.children ?? []).map(textOf).join('')
}

const doneWhen = (tree.children ?? []).filter(node => node.type === 'heading' && textOf(node).startsWith('Done when'))
if (doneWhen.length !== 1) throw new Error('the goal file must hold exactly one "Done when" heading')
const start = (tree.children ?? []).indexOf(doneWhen[0])
const section: Node[] = []
for (const node of (tree.children ?? []).slice(start + 1)) {
  if (node.type === 'heading') break
  section.push(node)
}

const candidates = tablesIn(section).filter(table => {
  const header = (table.children ?? [])[0]
  const cells = (header?.children ?? []).map(textOf)
  return cells.length === 4
    && cells[0] === 'Class'
    && cells[1] === 'Project'
    && cells[2] === 'Threshold'
    && cells[3] === 'Composition'
})
if (candidates.length !== 1) throw new Error(`expected exactly one R-COUNTS table, found ${candidates.length}`)

const rows = (candidates[0].children ?? []).slice(1).map(row => (row.children ?? []).map(textOf))
if (rows.length === 0) throw new Error('the R-COUNTS table is empty')

const thresholds = rows.map(([name, project, threshold]) => {
  const value = Number.parseInt(threshold.replaceAll('`', '').trim(), 10)
  if (!Number.isInteger(value) || value <= 0) throw new Error(`bad threshold for ${name}: ${threshold}`)
  return { class: name.trim(), project: project.trim(), threshold: value }
})

run.json('docs/evidence/0016b-dashboard-account-api-contract/probes/count-thresholds.oracle.json', thresholds)
run.finish()
