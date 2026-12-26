import { readFileSync } from 'node:fs'
import { oracle } from './oracle-run'
import { rows, tables, text } from './markdown-ast'
import type { MarkdownNode } from './markdown-ast'

const run = oracle(import.meta.url)
const { fromMarkdown } = await import(run.module('mdast-util-from-markdown'))
const { gfmFromMarkdown } = await import(run.module('mdast-util-gfm'))
const { gfm } = await import(run.module('micromark-extension-gfm'))

const parse = (source: string): MarkdownNode =>
  fromMarkdown(source, { extensions: [gfm()], mdastExtensions: [gfmFromMarkdown()] }) as MarkdownNode

const goal = parse(readFileSync(`${run.root}/goals/0010a-responses-chat-bridge.md`, 'utf8'))
const allTables = [...tables(goal)].map(table => rows(table))

const caseTables = allTables.filter(table => table[0]?.[0] === 'Case')
if (caseTables.length !== 5)
  throw new Error(`Expected R1/R2/R3 plus response/stream Case tables, found ${caseTables.length}`)
const expectedCounts = [56, 56, 41]
const [r1, r2, r3] = caseTables.slice(0, 3).map((table, index) => {
  const names = table.slice(1).map(cells => cells[0]?.trim() ?? '')
  if (names.length !== expectedCounts[index])
    throw new Error(`Table R${index + 1} has ${names.length} rows, expected ${expectedCounts[index]}`)
  if (new Set(names).size !== names.length) throw new Error(`Table R${index + 1} has duplicate rows`)
  if (names.some(name => !name)) throw new Error(`Table R${index + 1} has an empty row name`)
  return names
})

const clientMap = new Map([
  ['Chat Completions', 'chat'],
  ['Anthropic Messages', 'messages'],
  ['Responses', 'responses'],
])
const matrixTables = allTables.filter(table => table[0]?.[0]?.startsWith('Client') && table[0]?.length === 4)
if (matrixTables.length !== 1) throw new Error(`Expected one 3 x 3 matrix table, found ${matrixTables.length}`)
const [matrixHeader, ...matrixRows] = matrixTables[0]
if (matrixHeader.length !== 4 || matrixRows.length !== 3)
  throw new Error('The 3 x 3 matrix must have 4 columns and 3 rows')
const wires = matrixHeader.slice(1).map(header => {
  const label = header.split(' ')[0]!.replace(/`/g, '')
  return label.toLowerCase()
})
if (wires.join(',') !== 'chat,messages,responses')
  throw new Error(`Unexpected matrix wire headers: ${wires.join(',')}`)
const matrix = matrixRows.flatMap(cells => {
  const client = clientMap.get(cells[0]!.trim())
  if (!client) throw new Error(`Unknown matrix client ${cells[0]}`)
  return wires.map((wire, index) => ({ client, wire, cell: cells[index + 1]!.trim() }))
})
if (matrix.length !== 9) throw new Error(`The 3 x 3 matrix must have 9 cells, found ${matrix.length}`)

run.json('tests/Ghcp.CodecTests/Fixtures/ResponsesChatBridge/matrix-rows.oracle.json', {
  R1: r1,
  R2: r2,
  R3: r3,
  matrix,
})
run.json('docs/evidence/0010a-responses-chat-bridge/probes/matrix-rows.oracle.json', {
  R1: r1,
  R2: r2,
  R3: r3,
  matrix,
})

const header = ['Class', 'Project', 'Threshold', 'Composition']
const thresholdTables = allTables.filter(table =>
  table[0]?.length === header.length && header.every((value, index) => table[0]?.[index] === value))
if (thresholdTables.length !== 1) throw new Error(`Expected one Filtered counts table, found ${thresholdTables.length}`)
const thresholds = thresholdTables[0].slice(1).map(([name, project, threshold]) => {
  const parsed = Number(threshold)
  if (!name || !project || !Number.isInteger(parsed) || parsed <= 0)
    throw new Error(`Unrecognized count row: ${name} / ${project} / ${threshold}`)
  return { class: name, project, threshold: parsed }
})
if (thresholds.length === 0) throw new Error('The Filtered counts table is empty')
run.json('docs/evidence/0010a-responses-chat-bridge/probes/count-thresholds.oracle.json', thresholds)
run.json('docs/evidence/0010a-responses-chat-bridge/count-thresholds.json', thresholds)
run.finish()

// Keep the text helper referenced for type-checking consumers of markdown-ast.
void text
