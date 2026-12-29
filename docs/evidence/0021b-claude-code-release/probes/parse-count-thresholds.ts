import { mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { join, resolve } from 'node:path'
import { pathToFileURL } from 'node:url'

const stem = '0021b-claude-code-release'
export const probes = import.meta.dir
export const evidence = resolve(probes, '..')
export const root = resolve(evidence, '../../..')
export const goalPath = join(root, 'goals', `${stem}.md`)
export const evidencePath = `${evidence}.md`

const localRequire = createRequire(import.meta.url)
const proxyRequire = createRequire(join(
  resolve(process.env.GHCP_PROXY_MODULES_ROOT ?? 'Q:/repos/ghc-proxy'), 'package.json',
))

export async function importLocal(specifier: string) {
  let entry: string
  try {
    entry = localRequire.resolve(specifier)
  } catch {
    entry = proxyRequire.resolve(specifier)
  }
  return import(pathToFileURL(entry).href)
}

export interface MarkdownNode {
  type: string
  value?: string
  depth?: number
  url?: string
  children?: MarkdownNode[]
}

export function text(node: MarkdownNode): string {
  return node.value ?? (node.children ?? []).map(text).join('')
}

export async function table(file: string, heading: string, headers: string[]): Promise<MarkdownNode[][]> {
  const [{ fromMarkdown }, { gfmFromMarkdown }, { gfm }] = await Promise.all([
    importLocal('mdast-util-from-markdown'), importLocal('mdast-util-gfm'), importLocal('micromark-extension-gfm'),
  ])
  const document = fromMarkdown(readFileSync(file, 'utf8'), {
    extensions: [gfm()], mdastExtensions: [gfmFromMarkdown()],
  }) as MarkdownNode
  const nodes = document.children ?? []
  const start = nodes.findIndex(node => node.type === 'heading' && text(node).startsWith(heading))
  if (start < 0) throw new Error(`Missing ${heading} section in ${file}`)
  const end = nodes.findIndex((node, index) => index > start && node.type === 'heading'
    && node.depth! <= nodes[start].depth!)
  const matches = nodes.slice(start + 1, end < 0 ? undefined : end).filter(node => {
    if (node.type !== 'table') return false
    const actual = node.children?.[0]?.children?.map(text) ?? []
    return actual.length === headers.length && actual.every((value, index) => value === headers[index])
  })
  if (matches.length !== 1) throw new Error(`Expected one ${heading} table in ${file}`)
  return matches[0].children!.slice(1).map(row => row.children!)
}

export function json(value: unknown): string {
  return `${JSON.stringify(value, null, 2)}\n`
}

if (import.meta.main) {
  const rows = await table(goalPath, 'Filtered counts (R-COUNTS, exact)', ['Project', 'Class', 'Cases', 'Focus'])
  let project = ''
  const thresholds = rows.flatMap(row => {
    const [group, name, cases] = row.map(text)
    if (!/^\w+Tests$/.test(name)) return [] // Subtotals are not class rows.
    if (group) project = group.match(/tests\/(Ghcp\.(?:Host|Codec)Tests)\//)?.[1] ?? ''
    const threshold = Number(cases)
    if (!project || !Number.isSafeInteger(threshold) || threshold < 1)
      throw new Error(`Invalid count row for ${name}: ${group}, ${cases}`)
    return [{ class: name, project, threshold }]
  })
  if (thresholds.length !== 9 || new Set(thresholds.map(row => row.class)).size !== thresholds.length)
    throw new Error('Expected nine distinct release count classes')
  const codec = thresholds.filter(row => row.project === 'Ghcp.CodecTests')
  if (codec.length !== 7 || codec.reduce((sum, row) => sum + row.threshold, 0) !== 33)
    throw new Error('Expected seven Codec classes totalling 33 cases')
  const host = thresholds.filter(row => row.project === 'Ghcp.HostTests')
  if (host.length !== 2 || host.reduce((sum, row) => sum + row.threshold, 0) !== 20)
    throw new Error('Expected two Host classes totalling 20 cases')

  const out = process.argv[2] ?? evidence
  const oracleDir = join(out, 'probes')
  mkdirSync(oracleDir, { recursive: true })
  const bytes = json(thresholds)
  writeFileSync(join(out, 'count-thresholds.json'), bytes)
  writeFileSync(join(oracleDir, 'count-thresholds.oracle.json'), bytes)
}
