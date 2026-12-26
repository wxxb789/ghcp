import { readFileSync } from 'node:fs'
import { oracle, requestFixtures } from './oracle-run'
import { rows, section, tables, text } from './markdown-ast'
import type { MarkdownNode } from './markdown-ast'

const run = oracle(import.meta.url)
// Dependencies are resolved from the configurable, pinned reference checkout; nothing is installed here.
const { fromMarkdown } = await import(run.module('mdast-util-from-markdown'))
const { gfmFromMarkdown } = await import(run.module('mdast-util-gfm'))
const { gfm } = await import(run.module('micromark-extension-gfm'))

function parse(source: string): MarkdownNode {
  return fromMarkdown(source, { extensions: [gfm()], mdastExtensions: [gfmFromMarkdown()] }) as MarkdownNode
}

const exactTable = 'Exact or Near-Exact Mappings'
const policyTable = 'Intentional Policy Decisions'
const unsupportedSection = 'Explicitly Unsupported on Translated Paths'

process.chdir(run.proxy)
const reference = parse(readFileSync('docs/messages-routing-and-translation.md', 'utf8'))
process.chdir(run.scratch)

function tableRows(heading: string): string[] {
  const matching = section(reference, heading).filter(node => node.type === 'table')
  if (matching.length !== 1) throw new Error(`Expected one GFM table in ${heading}`)
  const [header, ...data] = rows(matching[0])
  if (!data.length) throw new Error(`Empty table in ${heading}`)
  if (header.length < 2) throw new Error(`Unexpected column count in ${heading}`)
  return data.map(cells => cells[0]!.trim())
}

const exact = tableRows(exactTable)
const policy = tableRows(policyTable)
const unsupported = section(reference, unsupportedSection)
  .flatMap(node => node.type === 'list' ? (node.children ?? []) : [])
  .map(item => text(item).trim())
  .filter(item => item.length > 0)
if (unsupported.length !== 3) throw new Error(`Expected the three-item Unsupported list, found ${unsupported.length}`)

const matrix = [
  ...exact.map(row => ({ table: 'exact', row, outcome: 'Exact' })),
  ...policy.map(row => ({ table: 'policy', row, outcome: 'Lossy' })),
  ...unsupported.map(row => ({ table: 'unsupported', row, outcome: 'Unsupported' })),
]
run.json(`${requestFixtures}/matrix-rows.oracle.json`, matrix)

const goal = parse(readFileSync(`${run.root}/goals/0009-messages-responses-translation.md`, 'utf8'))
const header = ['Class', 'Project', 'Threshold', 'Composition']
const thresholdTables = [...tables(goal)].filter(table => {
  const [first] = rows(table)
  return first.length === header.length && first.every((cell, index) => cell === header[index])
})
if (thresholdTables.length !== 1) throw new Error(`Expected exactly one Filtered counts table, found ${thresholdTables.length}`)
const [, ...counts] = rows(thresholdTables[0])
if (!counts.length) throw new Error('The Filtered counts table is empty')
const thresholds = counts.map(([name, project, threshold]) => {
  const parsed = Number(threshold)
  if (!name || !project || !Number.isInteger(parsed) || parsed <= 0)
    throw new Error(`Unrecognized count row: ${name} / ${project} / ${threshold}`)
  return { class: name, project, threshold: parsed }
})
run.json('docs/evidence/0009-messages-responses-translation/probes/count-thresholds.oracle.json', thresholds)
run.json('docs/evidence/0009-messages-responses-translation/count-thresholds.json', thresholds)
run.finish()
