import { readFileSync } from 'node:fs'
import { oracle, requestFixtures } from './oracle-run'
import { rows, section } from './markdown-ast'
import { requestTable, responseTable, streamTable } from './reference-server'

const run = oracle(import.meta.url)
// Dependencies are resolved from the configurable, pinned reference checkout; nothing is installed by this script.
const { fromMarkdown } = await import(run.module('mdast-util-from-markdown'))
const { gfmFromMarkdown } = await import(run.module('mdast-util-gfm'))
const { gfm } = await import(run.module('micromark-extension-gfm'))

process.chdir(run.proxy)
const source = readFileSync('docs/anthropic-translation-matrix.md', 'utf8')
process.chdir(run.scratch)
const document = fromMarkdown(source, { extensions: [gfm()], mdastExtensions: [gfmFromMarkdown()] })

const outcomes: Readonly<Record<string, string>> = {
  Exact: 'Exact', Lossy: 'Lossy', Unsupported: 'Unsupported',
  // The chosen fixture uses the Claude profile (exact budget); other profiles are covered by separate cases.
  'Near-exact': 'Exact',
  // Missing usage has an exact deterministic wire default, not a counted fidelity effect.
  'Synthetic default': 'Exact',
}
const matrix = [requestTable, responseTable, streamTable].flatMap(table => {
  const matching = section(document, table).filter(node => node.type === 'table')
  if (matching.length !== 1) throw new Error(`Expected one GFM table in ${table}`)
  const [header, ...data] = rows(matching[0])
  if (header.length !== 3 || header[0] !== 'Feature' || header[1] !== 'Status' || header[2] !== 'Notes' || !data.length)
    throw new Error(`Unexpected translation matrix columns in ${table}`)
  return data.map(([row, status]) => {
    if (!row || !Object.hasOwn(outcomes, status)) throw new Error(`Unrecognized translation matrix entry: ${table} / ${row} / ${status}`)
    return { table, row, outcome: outcomes[status] }
  })
})
matrix.push({ table: requestTable, row: 'User document', outcome: 'Lossy' })
run.json(`${requestFixtures}/matrix-rows.oracle.json`, matrix)
run.finish()
