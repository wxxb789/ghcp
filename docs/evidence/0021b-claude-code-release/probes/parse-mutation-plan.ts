import { mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { join } from 'node:path'
import { evidence, evidencePath, goalPath, json, root, table, text } from './parse-count-thresholds'

const planned = await table(goalPath, 'Mutations (10;', ['Id', 'Mutation (allowed roots only)', 'Proof test(s)'])
const recorded = await table(evidencePath, 'Mutation proofs', ['Id', 'Mutation', 'Test', 'Red log', 'Green log', 'Result'])
const byId = new Map(recorded.map(row => [text(row[0]), row]))
const plannedIds = planned.map(row => text(row[0]))
if (
  plannedIds.length !== 10 || new Set(plannedIds).size !== 10
  || recorded.length !== 10 || byId.size !== 10
) throw new Error('Expected 10 distinct mutation IDs in both tables')

const coordinates = new Set<string>()

const plan = planned.map(([idCell, targetCell, testCell]) => {
  const id = text(idCell)
  const test = testCell.children?.find(node => node.type === 'inlineCode')?.value
  if (!test) throw new Error(`Missing proof test for ${id}`)
  if (test.startsWith('harness:')) {
    const caseName = test.slice('harness:'.length)
    if (!/^release-assets\.[a-z]+$/.test(caseName))
      throw new Error(`Invalid harness proof for ${id}: ${test}`)
  } else if (!/^Ghcp\.(?:Codec|Host)Tests\.\w+\.\w+$/.test(test)) {
    throw new Error(`Invalid TUnit proof for ${id}: ${test}`)
  }

  const expectedPath = targetCell.children?.find(node => node.type === 'inlineCode')?.value
  if (!expectedPath) throw new Error(`Missing allowed-root path for ${id}`)
  const row = byId.get(id)
  if (!row || !text(row[2]).includes(test)) throw new Error(`Unmatched evidence test for ${id}`)

  const [, mutationCell, , red, green, resultCell] = row
  const coordinate = mutationCell.children?.[0]
  const match = coordinate?.type === 'inlineCode' && coordinate.value?.match(/^([\w./-]+\.(?:cs|fs)):([1-9]\d*)$/)
  if (!match) throw new Error(`Expected a source coordinate for ${id}`)
  const [key, path, lineNumber] = match
  const line = Number(lineNumber)
  const lines = readFileSync(join(root, path), 'utf8').split(/\r?\n/)
  const lineText = lines[line - 1]?.trim() ?? ''
  if (path !== expectedPath || coordinates.has(key) || !lineText)
    throw new Error(`Invalid, moved, or duplicated coordinate for ${id}: ${key}`)
  coordinates.add(key)

  const mutation = mutationCell.children!.slice(1).map(text).join('').trim().replace(/^—\s+/, '')
  if (!mutation) throw new Error(`Missing mutation description for ${id}`)

  const result = text(resultCell)
  if (result !== 'not run') throw new Error(`Unexpected mutation result for ${id}: ${result}`)
  if (text(red) !== result || text(green) !== result)
    throw new Error(`Unexpected proof logs for ${id}`)

  return { id, path, line, lineText, mutation, test, result }
})

const expectedIds = ['c01', 'c02', 'c03', 'c04', 'c05', 'c06', 'c07', 'r01', 'r02', 'r03']
if (!plannedIds.every((id, index) => id === expectedIds[index])) {
  throw new Error('Mutation ids must be c01-c07 then r01-r03')
}

const out = join(process.argv[2] ?? evidence, 'probes')
mkdirSync(out, { recursive: true })
writeFileSync(join(out, 'mutation-plan.json'), json(plan))
