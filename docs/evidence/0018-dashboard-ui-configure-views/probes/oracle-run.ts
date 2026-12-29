import { createHash } from 'node:crypto'
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { tmpdir } from 'node:os'
import { basename, dirname, join, resolve } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'

export const proxyCommit = 'ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f'
export const evidence = 'docs/evidence/0018-dashboard-ui-configure-views'
export const probes = `${evidence}/probes`
export const goal = 'goals/0018-dashboard-ui-configure-views.md'
export const sha256 = (bytes: Uint8Array) => createHash('sha256').update(bytes).digest('hex')
export const jsonText = (value: unknown) => `${JSON.stringify(value, null, 2)}\n`

interface FileClaim {
  path: string
  sha256: string
}

/** Pin and recheck the reference checkout, isolate HOME, and attest to the generated files. */
export function oracle(scriptUrl: string) {
  const script = fileURLToPath(scriptUrl)
  const root = resolve(dirname(script), '../../../..')
  const proxy = resolve(process.env.GHCP_PROXY_ROOT ?? 'Q:/.tools/temp/ghc-proxy-ee0b3d56')
  const modules = resolve(process.env.GHCP_PROXY_MODULES_ROOT ?? 'Q:/repos/ghc-proxy')
  function git(...args: string[]) {
    const result = Bun.spawnSync(['git', '-C', proxy, ...args])
    if (result.exitCode !== 0) throw new Error(result.stderr.toString())
    return result.stdout.toString()
  }

  function assertReference() {
    const checkout = git('rev-parse', 'HEAD').trimEnd()
    if (checkout !== proxyCommit || git('status', '--porcelain', '-z') !== '')
      throw new Error(`Reference checkout must be clean at ${proxyCommit}; found ${checkout}`)
  }

  assertReference()
  const scratch = mkdtempSync(join(tmpdir(), 'ghcp-dashboard-configure-oracle-'))
  process.chdir(root)
  process.once('exit', () => rmSync(scratch, { recursive: true, force: true }))
  process.env.HOME = scratch
  process.env.USERPROFILE = scratch
  process.env.XDG_CONFIG_HOME = scratch
  process.env.NO_PROXY = '*'
  globalThis.fetch = async () => { throw new Error('Oracle attempted an uncaptured fetch') }

  const require = createRequire(join(proxy, 'package.json'))
  const fallbackRequire = createRequire(join(modules, 'package.json'))
  const files: FileClaim[] = []
  const lines: string[] = []
  function save(path: string, text: string) {
    mkdirSync(dirname(path), { recursive: true })
    writeFileSync(path, text)
  }

  return {
    module(specifier: string) {
      try {
        return pathToFileURL(require.resolve(specifier)).href
      } catch {
        return pathToFileURL(fallbackRequire.resolve(specifier)).href
      }
    },
    json(path: string, value: unknown) {
      if (files.some(file => file.path === path)) throw new Error(`Duplicate generated path ${path}`)
      const text = jsonText(value)
      save(path, text)
      files.push({ path, sha256: sha256(Buffer.from(text)) })
      lines.push(`wrote ${path}`)
      console.log(`wrote ${path}`)
    },
    finish() {
      assertReference()
      const name = basename(script, '.ts')
      save(`${probes}/${name}.manifest.json`, jsonText({
        ghcProxyCommit: proxyCommit,
        ghcProxyClean: true,
        bunVersion: Bun.version,
        inputs: [goal, `${evidence}.md`],
        files,
      }))
      save(`${probes}/${name}.out.txt`, `${lines.join('\n')}\n`)
    },
  }
}

export interface MarkdownNode {
  type: string
  depth?: number
  value?: string
  children?: MarkdownNode[]
}

export function textOf(node: MarkdownNode): string {
  return node.value ?? (node.children ?? []).map(textOf).join('')
}

export function tableRows(document: MarkdownNode, heading: string, header: readonly string[]): MarkdownNode[][] {
  const blocks = document.children ?? []
  const isSection = (node: MarkdownNode) => node.type === 'heading' && node.depth === 2
  const starts = blocks.flatMap((node, i) => isSection(node) && textOf(node) === heading ? [i] : [])
  if (starts.length !== 1) throw new Error(`Expected exactly one ## ${heading} section`)
  const tables: MarkdownNode[] = []
  for (const block of blocks.slice(starts[0] + 1)) {
    if (block.type === 'heading' && (block.depth ?? 0) <= 2) break
    const columns = block.children?.[0]?.children ?? []
    if (block.type === 'table' && columns.length === header.length &&
        columns.every((cell, i) => textOf(cell) === header[i])) tables.push(block)
  }
  if (tables.length !== 1) throw new Error(`Expected exactly one ${header.join(' | ')} table in ${heading}`)
  const rows = (tables[0].children ?? []).slice(1).map(row => row.children ?? [])
  if (!rows.length || rows.some(row => row.length !== header.length))
    throw new Error(`Empty or malformed ${heading} table`)
  return rows
}

export function integer(text: string, minimum: number): number {
  const value = Number(text)
  if (!Number.isSafeInteger(value) || value < minimum || String(value) !== text)
    throw new Error(`Expected a decimal integer >= ${minimum}, got ${JSON.stringify(text)}`)
  return value
}
