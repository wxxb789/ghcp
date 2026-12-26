import { createHash } from 'node:crypto'
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join, relative, resolve } from 'node:path'
import { createRequire } from 'node:module'
import { fileURLToPath, pathToFileURL } from 'node:url'

export const proxyCommit = 'ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f'
export const probes = 'docs/evidence/0010a-responses-chat-bridge/probes'
export const codec = 'tests/Ghcp.CodecTests/Fixtures'
export const requestFixtures = `${codec}/ResponsesChatBridge`
export const host = 'tests/Ghcp.HostTests/Fixtures'
export const hostFixtures = `${host}/ResponsesChatBridge`
export const evidence = 'docs/evidence/0010a-responses-chat-bridge'

export interface OracleRun {
  root: string
  proxy: string
  output: string
  scratch: string
  ghcProxy(file: string): string
  module(specifier: string): string
  write(path: string, text: string | Uint8Array): void
  json(path: string, value: unknown): void
  finish(extra?: Record<string, unknown>): void
}

export function oracle(scriptUrl: string): OracleRun {
  const script = fileURLToPath(scriptUrl)
  const scriptName = relative(dirname(script), script)
  const root = resolve(dirname(script), '../../../..')
  const proxy = resolve(process.env.GHCP_PROXY_ROOT ?? 'Q:/.tools/temp/ghc-proxy-ee0b3d56')
  const output = resolve(process.env.GHCP_ORACLE_OUTPUT ?? root)
  function git(...args: string[]) {
    const result = Bun.spawnSync(['git', '-C', proxy, ...args])
    if (result.exitCode !== 0) throw new Error(result.stderr.toString())
    return result.stdout.toString()
  }
  const ghcProxyCommit = git('rev-parse', 'HEAD').trimEnd()
  const ghcProxyClean = git('status', '--porcelain', '-z') === ''
  if (!ghcProxyClean || ghcProxyCommit !== proxyCommit)
    throw new Error(`Reference checkout must be clean at ${proxyCommit}; found ${ghcProxyCommit}, clean=${ghcProxyClean}`)

  const scratch = mkdtempSync(join(tmpdir(), 'ghcp-oracle-'))
  const cwd = process.cwd()
  process.chdir(scratch)
  process.once('exit', () => {
    process.chdir(cwd)
    rmSync(scratch, { recursive: true, force: true })
  })
  process.env.HOME = scratch
  process.env.USERPROFILE = scratch
  process.env.XDG_CONFIG_HOME = scratch
  process.env.NO_PROXY = '*'
  globalThis.fetch = async () => { throw new Error('Oracle attempted an uncaptured fetch') }

  const require = createRequire(join(proxy, 'package.json'))
  const files: { path: string, sha256: string }[] = []
  const lines: string[] = []
  function save(path: string, data: string | Uint8Array) {
    const target = resolve(output, path)
    mkdirSync(dirname(target), { recursive: true })
    writeFileSync(target, data)
  }
  function write(path: string, text: string | Uint8Array) {
    if (files.some(file => file.path === path)) throw new Error(`Duplicate generated path ${path}`)
    const bytes = typeof text === 'string' ? Buffer.from(text, 'utf8') : Buffer.from(text)
    const sha256 = createHash('sha256').update(bytes).digest('hex')
    save(path, bytes)
    files.push({ path, sha256 })
    const line = `wrote ${path}`
    lines.push(line)
    console.log(line)
  }

  return {
    root, proxy, output, scratch,
    ghcProxy: (file: string) => pathToFileURL(join(proxy, file)).href,
    module: (specifier: string) => pathToFileURL(require.resolve(specifier)).href,
    write,
    json: (path: string, value: unknown) => write(path, `${JSON.stringify(value, null, 2)}\n`),
    finish(extra: Record<string, unknown> = {}) {
      if (git('status', '--porcelain', '-z') !== '' || git('rev-parse', 'HEAD').trimEnd() !== ghcProxyCommit)
        throw new Error('Reference checkout changed during regeneration')
      save(`${probes}/${scriptName.slice(0, -3)}.manifest.json`, `${JSON.stringify({
        ghcProxyCommit, ghcProxyClean, bunVersion: Bun.version, ...extra, files,
      }, null, 2)}\n`)
      save(`${probes}/${scriptName.slice(0, -3)}.out.txt`, `${lines.join('\n')}\n`)
    },
  }
}
