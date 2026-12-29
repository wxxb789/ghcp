import { mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { dirname, join, relative } from 'node:path'
import { evidence, evidencePath, goalPath, json, root, table, text } from './parse-count-thresholds'

const planned = await table(goalPath, 'Mutations (13;', ['Id', 'Mutation (allowed roots only)', 'Proof test(s)'])
const recorded = await table(evidencePath, 'Mutation proofs', ['Id', 'Mutation', 'Test', 'Red log', 'Green log', 'Result'])
const byId = new Map(recorded.map(row => [text(row[0]), row]))
const plannedIds = planned.map(row => text(row[0]))
if (plannedIds.length !== 13 || new Set(plannedIds).size !== 13 || recorded.length !== 13 || byId.size !== 13)
  throw new Error('Expected 13 distinct mutation IDs in both tables')

const coordinates = new Set<string>()
const plan = planned.map(([idCell, targetCell, testCell]) => {
  const id = text(idCell)
  const test = text(testCell)
  const expectedPath = targetCell.children?.find(node => node.type === 'inlineCode')?.value
  const row = byId.get(id)
  if (!row || text(row[2]) !== test || !expectedPath) throw new Error(`Unmatched evidence for ${id}`)

  const [, mutationCell, , red, green, resultCell] = row
  const coordinate = mutationCell.children?.[0]
  const match = coordinate?.type === 'inlineCode' && coordinate.value?.match(/^(src\/[\w/]+\.cs):([1-9]\d*)$/)
  if (!match) throw new Error(`Expected a source coordinate for ${id}`)
  const [key, path, lineText] = match
  const line = Number(lineText)
  if (path !== expectedPath || coordinates.has(key) || !readFileSync(join(root, path), 'utf8').split(/\r?\n/)[line - 1]?.trim())
    throw new Error(`Invalid, moved, or duplicated coordinate for ${id}: ${key}`)
  coordinates.add(key)

  const mutation = mutationCell.children!.slice(1).map(text).join('').trim().replace(/^—\s+/, '')
  if (!mutation) throw new Error(`Missing mutation description for ${id}`)

  const result = text(resultCell)
  if (result === 'not run') {
    if (text(red) !== result || text(green) !== result) throw new Error(`Unexpected proof logs for ${id}`)
  } else if (result === 'caught') {
    const stem = relative(dirname(evidencePath), evidence).replaceAll('\\', '/')
    for (const [cell, color] of [[red, 'red'], [green, 'green']] as const) {
      const log = `${stem}/mutations/${id}.${color}.trx`
      if (cell.children?.[0]?.url !== log) throw new Error(`Expected ${log} in the evidence table`)
    }
    for (const name of [`${id}.json`, `${id}.red.trx`, `${id}.green.trx`]) {
      const path = relative(root, join(evidence, 'mutations', name)).replaceAll('\\', '/')
      if (Bun.spawnSync(['git', '-C', root, 'cat-file', '-e', `HEAD:${path}`]).exitCode !== 0)
        throw new Error(`Uncommitted mutation proof: ${path}`)
    }
  } else {
    throw new Error(`Unknown mutation result for ${id}: ${result}`)
  }

  return { id, path, line, mutation, test, result }
})

const out = join(process.argv[2] ?? evidence, 'probes')
mkdirSync(out, { recursive: true })
writeFileSync(join(out, 'mutation-plan.json'), json(plan))
