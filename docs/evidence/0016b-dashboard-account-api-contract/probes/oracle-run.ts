import { createHash } from 'node:crypto'
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { tmpdir } from 'node:os'
import { dirname, join, relative, resolve } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'

export const proxyCommit = 'ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f'
export const probes = 'docs/evidence/0016b-dashboard-account-api-contract/probes'
export const evidence = 'docs/evidence/0016b-dashboard-account-api-contract'
export const goal = 'goals/0016b-dashboard-account-api-contract.md'

export interface OracleRun {
  readonly root: string
  readonly proxy: string
  readonly scratch: string
  readonly files: { path: string; sha256: string }[]
  ghcProxy(file: string): string
  module(specifier: string): string
  write(path: string, text: string | Uint8Array): void
  json(path: string, value: unknown): void
  finish(): void
}

/**
 * Requires the pinned ghc-proxy checkout to be clean at the recorded commit, isolates network and
 * HOME state, and records every generated file's SHA-256 plus the goal/evidence inputs.
 */
export function oracle(scriptUrl: string): OracleRun {
  const script = fileURLToPath(scriptUrl)
  const scriptName = relative(dirname(script), script)
  const root = resolve(dirname(script), '../../../..')
  const proxy = resolve(process.env.GHCP_PROXY_ROOT ?? 'Q:/.tools/temp/ghc-proxy-ee0b3d56')
  function git(...args: string[]) {
    const result = Bun.spawnSync(['git', '-C', proxy, ...args])
    if (result.exitCode !== 0) throw new Error(result.stderr.toString())
    return result.stdout.toString()
  }

  const checkout = git('rev-parse', 'HEAD').trimEnd()
  if (git('status', '--porcelain', '-z') !== '' || checkout !== proxyCommit)
    throw new Error(`Reference checkout must be clean at ${proxyCommit}; found ${checkout}`)

  const scratch = mkdtempSync(join(tmpdir(), 'ghcp-account-oracle-'))
  process.chdir(root)
  process.once('exit', () => {
    rmSync(scratch, { recursive: true, force: true })
  })
  process.env.HOME = scratch
  process.env.USERPROFILE = scratch
  process.env.XDG_CONFIG_HOME = scratch
  process.env.NO_PROXY = '*'
  globalThis.fetch = async () => {
    throw new Error('Oracle attempted an uncaptured fetch')
  }

  const require = createRequire(join(proxy, 'package.json'))
  const modulesRoot = resolve(process.env.GHCP_PROXY_MODULES_ROOT ?? 'Q:/repos/ghc-proxy')
  const fallbackRequire = createRequire(join(modulesRoot, 'package.json'))
  const files: { path: string; sha256: string }[] = []
  const lines: string[] = []

  function save(path: string, data: string | Uint8Array) {
    const target = resolve(root, path)
    mkdirSync(dirname(target), { recursive: true })
    writeFileSync(target, data)
  }

  const run: OracleRun = {
    root,
    proxy,
    scratch,
    files,
    ghcProxy: (file: string) => pathToFileURL(join(proxy, file)).href,
    module: (specifier: string) => {
      try {
        return pathToFileURL(require.resolve(specifier)).href
      } catch {
        return pathToFileURL(fallbackRequire.resolve(specifier)).href
      }
    },
    write(path, text) {
      if (files.some(file => file.path === path)) throw new Error(`Duplicate generated path ${path}`)
      const bytes = typeof text === 'string' ? Buffer.from(text, 'utf8') : Buffer.from(text)
      save(path, bytes)
      files.push({ path, sha256: createHash('sha256').update(bytes).digest('hex') })
      lines.push(`wrote ${path}`)
      console.log(`wrote ${path}`)
    },
    json(path, value) {
      run.write(path, `${JSON.stringify(value, null, 2)}\n`)
    },
    finish() {
      if (git('status', '--porcelain', '-z') !== '' || git('rev-parse', 'HEAD').trimEnd() !== proxyCommit)
        throw new Error('Reference checkout changed during regeneration')
      const name = scriptName.slice(0, -3)
      save(`${probes}/${name}.manifest.json`, `${JSON.stringify({
        ghcProxyCommit: proxyCommit,
        ghcProxyClean: true,
        bunVersion: Bun.version,
        inputs: [goal, `${evidence}.md`],
        files,
      }, null, 2)}\n`)
      save(`${probes}/${name}.out.txt`, `${lines.join('\n')}\n`)
    },
  }

  return run
}
