import { readFileSync } from 'node:fs'
import { evidence, integer, oracle, probes, tableRows, textOf, type MarkdownNode } from './oracle-run'

const run = oracle(import.meta.url)
// The parser packages live in the configured reference/tooling checkout, not this probe's tree.
const { fromMarkdown } = await import(run.module('mdast-util-from-markdown'))
const { gfmFromMarkdown } = await import(run.module('mdast-util-gfm'))
const { gfm } = await import(run.module('micromark-extension-gfm'))
const source = readFileSync('docs/evidence/0018-dashboard-ui-configure-views.md', 'utf8')
const document = fromMarkdown(source, { extensions: [gfm()], mdastExtensions: [gfmFromMarkdown()] }) as MarkdownNode

const counts = tableRows(document, 'Counts', ['Class', 'Project', 'Threshold', 'Composition'])
  .map(row => row.map(textOf))
  .map(([name, project, threshold]) => ({ class: name, project, threshold: integer(threshold, 1) }))
const suites = tableRows(document, 'Vitest counts', ['Suite', 'Cases', 'Composition'])
  .map(row => row.map(textOf))
  .map(([suite, cases]) => ({ suite, cases: integer(cases, 1) }))
const commands = tableRows(document, 'Base-red proofs', ['Command', 'Exit', 'Observed'])
  .map(row => row.map(textOf))
  .map(([command, exit, observed]) => ({ command, exitCode: integer(exit, 0), observed }))

run.json(`${probes}/count-thresholds.oracle.json`, counts)
run.json(`${probes}/ui-counts.oracle.json`, suites)
run.json(`${evidence}/base-red.json`, { schema: 1, baseCommit: 'b3eb8a9e', commands })
run.finish()
