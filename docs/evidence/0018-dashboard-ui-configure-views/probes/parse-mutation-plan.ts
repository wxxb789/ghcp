import { readFileSync, statSync } from 'node:fs'
import { isAbsolute, relative, resolve } from 'node:path'
import { integer, oracle, probes, tableRows, textOf, type MarkdownNode } from './oracle-run'

const run = oracle(import.meta.url)
// The parser packages live in the configured reference/tooling checkout, not this probe's tree.
const { fromMarkdown } = await import(run.module('mdast-util-from-markdown'))
const { gfmFromMarkdown } = await import(run.module('mdast-util-gfm'))
const { gfm } = await import(run.module('micromark-extension-gfm'))
const source = readFileSync('docs/evidence/0018-dashboard-ui-configure-views.md', 'utf8')
const document = fromMarkdown(source, { extensions: [gfm()], mdastExtensions: [gfmFromMarkdown()] }) as MarkdownNode

const ids = new Set<string>()
const entries = tableRows(document, 'Mutation proofs', ['Id', 'Mutation', 'Test', 'Red log', 'Green log', 'Result'])
  .map(([idCell, mutationCell, testCell, red, green, result]) => {
    const id = textOf(idCell)
    const digit = (index: number) => id[index] >= '0' && id[index] <= '9'
    if (id.length !== 3 || id[0] !== 'u' || !digit(1) || !digit(2) || ids.has(id))
      throw new Error(`Invalid or duplicate mutation id ${id}`)
    ids.add(id)

    const parts = mutationCell.children ?? []
    const coordinate = parts[0]
    if (coordinate?.type !== 'inlineCode') throw new Error(`${id}: missing mutation coordinate`)
    const code = textOf(coordinate)
    const delimiter = ' — '
    const boundary = code.indexOf(delimiter)
    const location = boundary < 0 ? code : code.slice(0, boundary)
    const inside = boundary < 0 ? undefined : code.slice(boundary + delimiter.length)
    const separator = location.lastIndexOf(':')
    if (separator < 1) throw new Error(`${id}: expected path:line`)
    const file = location.slice(0, separator)
    const line = integer(location.slice(separator + 1), 1)
    const local = relative(process.cwd(), resolve(file)).replaceAll('\\', '/')
    if (isAbsolute(file) || local !== file || local.startsWith('../') || !file.startsWith('ui/') || !statSync(file).isFile())
      throw new Error(`${id}: mutation coordinate must name an existing file under ui/: ${file}`)

    // The evidence cell ends with the pinned Playwright assertion label in its own code span.
    const labels = parts.slice(1).filter(part => part.type === 'inlineCode')
    if (labels.length !== 1) throw new Error(`${id}: expected one pinned assertion label code span`)
    const label = textOf(labels[0])

    const prose = parts.slice(1).filter(part => part.type !== 'inlineCode').map(textOf).join('').trimStart()
    const proseStart = prose.startsWith('— ') ? prose.slice(2) : prose
    const labelStart = proseStart.indexOf('(label:')
    const outside = (labelStart < 0 ? proseStart : proseStart.slice(0, labelStart)).trim()
    const mutation = inside ?? outside
    if (!mutation) throw new Error(`${id}: missing mutation description`)

    const proof = testCell.children ?? []
    if (proof.length !== 1 || proof[0].type !== 'inlineCode' || !textOf(proof[0]))
      throw new Error(`${id}: expected one code span naming the proof test`)

    return { id, file, line, mutation, label, test: textOf(proof[0]), red: textOf(red), green: textOf(green), result: textOf(result) }
  })

run.json(`${probes}/mutation-plan.json`, { schema: 2, entries })
run.finish()
