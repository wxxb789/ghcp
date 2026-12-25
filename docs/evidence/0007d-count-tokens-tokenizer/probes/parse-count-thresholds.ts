import { mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { dirname, resolve } from 'node:path'
import { goal, oracle, probes } from './oracle-run'

/**
 * Parses the R-COUNTS table of the goal file with mdast and writes the thresholds the CI step reads, so a
 * lowered threshold in the committed file fails `CountTokensThresholdsTests`.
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

const parse = (source: string) => fromMarkdown(source, { extensions: [gfm()], mdastExtensions: [gfmFromMarkdown()] }) as Node
const goalPath = resolve(run.root, goal)
const tree = parse(readFileSync(goalPath, 'utf8'))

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
  return cells.length === 4 && cells[0] === 'Class' && cells[1] === 'Project' && cells[2] === 'Threshold' && cells[3] === 'Composition'
})
if (candidates.length !== 1) throw new Error(`expected exactly one R-COUNTS table, found ${candidates.length}`)

const rows = (candidates[0].children ?? []).slice(1).map(row => (row.children ?? []).map(textOf))
if (rows.length === 0) throw new Error('the R-COUNTS table is empty')

const thresholds = rows.map(([name, project, threshold]) => {
  const value = Number.parseInt(threshold.replaceAll('`', '').trim(), 10)
  if (!Number.isInteger(value) || value <= 0) throw new Error(`bad threshold for ${name}: ${threshold}`)
  return { class: name.trim(), project: project.trim(), threshold: value }
})

const target = resolve(run.root, `${probes}/count-thresholds.oracle.json`)
mkdirSync(dirname(target), { recursive: true })
writeFileSync(target, `${JSON.stringify(thresholds, null, 2)}\n`)
console.log(`wrote ${probes}/count-thresholds.oracle.json`)
writeFileSync(resolve(run.root, `${probes}/parse-count-thresholds.out.txt`), `wrote ${probes}/count-thresholds.oracle.json\n`)
