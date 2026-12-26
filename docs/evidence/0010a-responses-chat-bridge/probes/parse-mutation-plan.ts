import { createHash } from 'node:crypto'
import { readFileSync } from 'node:fs'
import { oracle } from './oracle-run'
import { rows, tables } from './markdown-ast'
import type { MarkdownNode } from './markdown-ast'

const run = oracle(import.meta.url)
const { fromMarkdown } = await import(run.module('mdast-util-from-markdown'))
const { gfmFromMarkdown } = await import(run.module('mdast-util-gfm'))
const { gfm } = await import(run.module('micromark-extension-gfm'))

const parse = (source: string): MarkdownNode =>
  fromMarkdown(source, { extensions: [gfm()], mdastExtensions: [gfmFromMarkdown()] }) as MarkdownNode

const goalPath = 'goals/0010a-responses-chat-bridge.md'
const evidencePath = 'docs/evidence/0010a-responses-chat-bridge.md'
const goalBytes = readFileSync(`${run.root}/goals/0010a-responses-chat-bridge.md`)
const evidenceBytes = readFileSync(`${run.root}/docs/evidence/0010a-responses-chat-bridge.md`)
const goal = parse(goalBytes.toString('utf8'))
const evidence = parse(evidenceBytes.toString('utf8'))

function tableLists(root: MarkdownNode): string[][][] {
  return [...tables(root)].map(table => rows(table))
}

const planTablesFound = [...tables(goal)].map(table => rows(table))
  .filter(table => table[0]?.[0] === 'Area' && table[0]?.[2] === 'Mutation each must catch')
if (planTablesFound.length !== 1) throw new Error('Missing or duplicated test-quality table')
const planned = planTablesFound[0].slice(1).map(([area, proof, mutation], index) => ({
  area: area!.trim(),
  entry: (mutation ?? proof ?? '').trim(),
  id: `m${String(index + 1).padStart(3, '0')}`,
}))
if (planned.length !== 14) throw new Error(`Expected 14 planned mutations, found ${planned.length}`)

const heads = ['Id', 'Mutation', 'Test', 'Red log', 'Green log', 'Result']
const evidenceTables = tableLists(evidence).filter(table =>
  table[0]?.length === heads.length && heads.every((head, index) => table[0]?.[index] === head))
if (evidenceTables.length !== 1) throw new Error('Missing or invalid mutation evidence table')

const recorded = new Map<string, string>()
for (const row of evidenceTables[0]!.slice(1)) {
  const [id, , , , , result] = row
  if (!id || recorded.has(id)) throw new Error(`Missing or duplicate evidence id ${id}`)
  recorded.set(id, (result ?? '').trim())
}

const plan = planned.map(({ area, entry, id }) => {
  const result = recorded.get(id)
  if (result === undefined) throw new Error(`Missing evidence row ${id}`)
  recorded.delete(id)
  if (result !== 'red' && result !== 'caught') throw new Error(`Mutation ${id} result must be red/caught, got '${result}'`)
  return { area, entry, id, result: 'caught' }
})
if (recorded.size) throw new Error(`Unplanned evidence ids: ${[...recorded.keys()].join(', ')}`)

run.json('docs/evidence/0010a-responses-chat-bridge/probes/mutation-plan.json', plan)
const digest = (bytes: Uint8Array) => createHash('sha256').update(bytes).digest('hex')
run.finish({
  inputs: [
    { path: goalPath, sha256: digest(goalBytes) },
    { path: evidencePath, sha256: digest(evidenceBytes) },
  ],
})
