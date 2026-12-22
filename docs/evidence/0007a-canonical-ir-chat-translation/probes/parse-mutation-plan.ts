import { readFileSync } from 'node:fs'
import { oracle, probes, proxyCommit } from './oracle-run'
import { actionEntries, rows, section, tables, text, type MarkdownNode } from './markdown-ast'

const run = oracle(import.meta.url)
// Resolve the parsers in the reference checkout rather than installing a second dependency set.
const { fromMarkdown } = await import(run.module('mdast-util-from-markdown'))
const { gfmFromMarkdown } = await import(run.module('mdast-util-gfm'))
const { gfm } = await import(run.module('micromark-extension-gfm'))
const parse = (source: string) => fromMarkdown(source, { extensions: [gfm()], mdastExtensions: [gfmFromMarkdown()] })
process.chdir(run.root)
const goal = parse(readFileSync('goals/0007a-canonical-ir-chat-translation.md', 'utf8'))
const evidence = parse(readFileSync('docs/evidence/0007a-canonical-ir-chat-translation.md', 'utf8'))
process.chdir(run.scratch)

if (!evidence.children.some(block => block.type === 'paragraph' &&
    block.children?.some(inline => inline.type === 'inlineCode' && inline.value === proxyCommit)))
  throw new Error('Evidence must identify the pinned ghc-proxy commit as inline code')

const doneWhen = section(goal, 'Done when')
const expectedTable = doneWhen.flatMap(block => [...tables(block)]).filter(table => rows(table)[0]?.[2] === 'Mutation each must catch')
if (expectedTable.length !== 1) throw new Error('Missing or duplicated test-quality action table')
const deferredAreas = new Set(['Vocabulary matrix (J.1/J.2; Part C)', 'count_tokens (B)', 'Tokenizer (B)', 'Chat SSE rule (B)'])
const actions = expectedTable[0].children!.slice(1).flatMap(tableRow => {
  const [areaCell, , actionCell] = tableRow.children!
  const area = text(areaCell)
  if (deferredAreas.has(area)) return []
  return actionEntries(actionCell)
    .filter(entry => entry !== '(Part C) one legacy site reverted to ToString("0")' && entry !== '(Part C) Chat early return')
    .map(entry => ({ area, entry }))
})
for (const member of [
  'thinking profile', 'cache checkpoints', 'stream_options', 'initiator inference',
  'interaction defaults', 'X-Interaction-Id generation', 'vision detection',
]) actions.push({ area: 'Shared Chat shaping', entry: `bypass shared ${member} on one dispatch path` })

const planned = actions.map((action, index) => ({ ...action, id: `m${String(index + 1).padStart(3, '0')}` }))
const headings = ['Id', 'Mutation', 'Test', 'Red log', 'Green log', 'Result']
const evidenceTables = section(evidence, 'Mutation proofs').filter(node => node.type === 'table').map(rows)
if (evidenceTables.length !== 1 || evidenceTables[0][0].length !== headings.length ||
    !headings.every((heading, index) => evidenceTables[0][0][index] === heading))
  throw new Error('Missing or invalid mutation evidence table')

if (process.argv.includes('--print-table')) {
  const rowText = planned.map(({ id, entry }) => `| ${id} | ${entry.replaceAll('|', '\\|')} | not run | not run | not run | not run |`)
  console.log(JSON.stringify(rowText))
} else {
  const evidenceRows = new Map<string, { entry: string, result: string, red: string, green: string }>()
  for (const [id, entry, , red, green, result] of evidenceTables[0].slice(1)) {
    if (!id || evidenceRows.has(id)) throw new Error(`Missing or duplicate evidence id ${id}`)
    evidenceRows.set(id, { entry, red, green, result })
  }
  const reason = section(evidence, 'Mutation proof limits').filter(node => node.type === 'paragraph').map(text).join(' ').trim()
  const sharedResult = /^red; shared-signature: [A-Za-z0-9][A-Za-z0-9._-]{0,39}$/
  const plan = planned.map(({ area, entry, id }) => {
    const evidenceRow = evidenceRows.get(id)
    if (!evidenceRow || evidenceRow.entry !== entry || !evidenceRow.result) throw new Error(`Missing or incorrect evidence row ${id}: ${entry}`)
    evidenceRows.delete(id)
    if (evidenceRow.result === 'not run') {
      if (!reason || evidenceRow.red !== 'not run' || evidenceRow.green !== 'not run') throw new Error(`Unexplained not-run mutation ${id}`)
      return { area, entry, id, result: evidenceRow.result, reason }
    }
    if (!evidenceRow.red || !evidenceRow.green || evidenceRow.red === 'not run' || evidenceRow.green === 'not run')
      throw new Error(`Mutation ${id} has no red/green logs`)
    if (evidenceRow.result !== 'red' && !sharedResult.test(evidenceRow.result))
      throw new Error(`Mutation ${id} has an unsupported evidence result: ${evidenceRow.result}`)
    return { area, entry, id, result: 'caught' }
  })
  if (evidenceRows.size) throw new Error(`Unplanned mutation evidence ids: ${[...evidenceRows.keys()].join(', ')}`)
  run.json(`${probes}/mutation-plan.json`, plan)
  run.json(`${probes}/count-thresholds.oracle.json`, countThresholds(doneWhen))
  run.finish()
}

function countThresholds(blocks: MarkdownNode[]) {
  const items = blocks.filter(block => block.type === 'list').flatMap(block => block.children ?? [])
  const countItems = items.filter(item => item.children?.[0]?.children?.some(
    inline => inline.type === 'strong' && text(inline) === 'Filtered counts (R-COUNTS; CodecTests unless marked; each at least):'))
  if (countItems.length !== 1) throw new Error('Missing or duplicated filtered-count item')
  const countList = countItems[0].children?.find(child => child.type === 'list')?.children
  if (!countList?.length) throw new Error('Missing filtered-count list')

  const seen = new Set<string>()
  return countList.flatMap(item => {
    const inline = item.children?.[0]?.children ?? []
    const host = inline[0]?.type === 'text' && text(inline[0]) === 'HostTests '
    const project = host ? 'Ghcp.HostTests' : 'Ghcp.CodecTests'
    const entries: { class: string, project: string, threshold: number }[] = []
    let index = host ? 1 : 0
    while (true) {
      const filterNode = inline[index++]
      const space = inline[index++]
      const thresholdNode = inline[index++]
      if (filterNode?.type !== 'inlineCode' || space?.type !== 'text' || text(space) !== ' ' || thresholdNode?.type !== 'strong')
        throw new Error(`Incomplete filtered-count item: ${text(item)}`)
      const filter = text(filterNode)
      const literal = text(thresholdNode)
      const threshold = Number(literal)
      if (!filter || !Number.isSafeInteger(threshold) || threshold < 1 || String(threshold) !== literal)
        throw new Error(`Invalid filtered-count entry: ${filter} ${literal}`)
      const className = filter.endsWith('*') ? filter.slice(0, -1) : filter
      const key = `${project}/${className}`
      if (seen.has(key)) throw new Error(`Duplicate filtered-count entry ${key}`)
      seen.add(key)
      entries.push({ class: className, project, threshold })

      // Only a bare separator introduces another pair. A prose suffix can contain inline code of its own.
      const next = inline[index++]
      if (next?.type !== 'text' || text(next) !== ', ') break
    }
    return entries
  })
}
