import { readFileSync } from 'node:fs'
import { oracle, probes } from './oracle-run'
import { rows, section, tables, text } from './markdown-ast'

const run = oracle(import.meta.url)
const { fromMarkdown } = await import(run.module('mdast-util-from-markdown'))
const { gfmFromMarkdown } = await import(run.module('mdast-util-gfm'))
const { gfm } = await import(run.module('micromark-extension-gfm'))
process.chdir(run.root)
const source = readFileSync('docs/design/aot-and-dependencies.md', 'utf8')
process.chdir(run.scratch)

const document = fromMarkdown(source, { extensions: [gfm()], mdastExtensions: [gfmFromMarkdown()] })
const dependencies = section(document, 'Dependencies').flatMap(block => [...tables(block)])
  .filter(table => rows(table)[0]?.[0] === 'Package')
if (dependencies.length !== 1) throw new Error('Missing or duplicated Dependencies package table')

const packages = new Set<string>()
for (const row of dependencies[0].children!.slice(1)) {
  const firstCell = row.children?.[0]
  const ids = firstCell?.children?.filter(node => node.type === 'inlineCode').map(text)
  if (!ids?.length) throw new Error('Expected package IDs as inline code in the first column')
  for (const id of ids) {
    if (!id || packages.has(id)) throw new Error(`Missing or duplicate package ID ${id}`)
    packages.add(id)
  }
}
if (!packages.size) throw new Error('Dependencies package table is empty')
run.json(`${probes}/aot-rows.json`, [...packages].sort())
run.finish()
