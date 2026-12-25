import { readFileSync, writeFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { evidence, goal, oracle } from './oracle-run'

/**
 * Derives `probes/mutation-plan.json` from the goal's test-quality table and the evidence mutation table:
 * an entry is `caught` only when the evidence row carries a `red` result and both logs, so the plan is a
 * checked derivation rather than a copy of a hardcoded value.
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

function textOf(node: Node): string {
  if (typeof node.value === 'string') return node.value
  return (node.children ?? []).map(textOf).join('')
}

const rowsOf = (source: string) => {
  const tree = parse(source)
  const tables: string[][][] = []
  const walk = (nodes: Node[]) => {
    for (const node of nodes) {
      if (node.type === 'table') {
        tables.push((node.children ?? []).map(row => (row.children ?? []).map(textOf)))
      }

      if (node.children) walk(node.children)
    }
  }

  walk(tree.children ?? [])
  return tables
}

const testQuality = rowsOf(readFileSync(resolve(run.root, goal), 'utf8'))
  .filter(table => table[0]?.length === 3 && table[0][2] === 'Mutation each must catch')
if (testQuality.length !== 1) throw new Error('exactly one test-quality table is required')

const evidenceTables = rowsOf(readFileSync(resolve(run.root, `${evidence}.md`), 'utf8'))
  .filter(table => table[0]?.[0] === 'Id' && table[0].includes('Result'))
if (evidenceTables.length !== 1) throw new Error('exactly one evidence mutation table is required')

const header = evidenceTables[0][0]
const index = (name: string) => header.indexOf(name)
const proofs = evidenceTables[0].slice(1).map(row => ({
  id: row[index('Id')].replaceAll('`', '').trim(),
  result: row[index('Result')].trim(),
  red: row[index('Red log')].trim(),
  green: row[index('Green log')].trim(),
  mutation: row[index('Mutation')].trim(),
}))

// `not run` requires a stated reason in the evidence's "Mutation proof limits" paragraph naming the id.
const evidenceSource = readFileSync(resolve(run.root, `${evidence}.md`), 'utf8')
const limits = evidenceSource.slice(
  evidenceSource.indexOf('### Mutation proof limits'),
  evidenceSource.indexOf('## Merger evidence'))
if (limits === '') throw new Error('the evidence file must carry a Mutation proof limits paragraph')

const plan: Array<{ area: string, entry: string, id: string, result: string }> = []
const withoutRow = (entry: string, area: string) => {
  if (entry === '' || entry === '—' || entry === '(Part C) one legacy site reverted to ToString("0")') return
  const proof = proofs.find(item => item.mutation.includes(entry))
  const result = proof === undefined
    ? 'not run'
    : proof.result === 'red'
      ? proof.red !== 'not run' && proof.green !== 'not run'
        ? 'caught'
        : 'not run'
      : proof.result === 'not run' && limits.includes(`**${proof.id}**`)
        ? 'not run'
        : `invalid evidence result ${proof.result}`
  plan.push({ area, entry, id: proof?.id ?? `missing-${plan.length + 1}`, result })
}

for (const row of testQuality[0].slice(1)) {
  const [area, , mutations] = row
  const entries = mutations.split(';').map(part => part.trim().replace(/^`|`$/g, '')).filter(Boolean)
  for (const entry of entries.length === 0 ? [] : entries) withoutRow(entry, area)
}

const unique = new Set(plan.map(item => item.id))
if (unique.size !== plan.length) throw new Error('mutation ids must be unique')

writeFileSync(resolve(run.root, 'docs/evidence/0007d-count-tokens-tokenizer/probes/mutation-plan.json'),
  `${JSON.stringify(plan, null, 2)}\n`)
console.log(`planned ${plan.length} mutations`)
