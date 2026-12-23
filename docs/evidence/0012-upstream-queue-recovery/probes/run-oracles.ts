import { mkdirSync, mkdtempSync, readdirSync, rmSync, writeFileSync } from 'node:fs'
import { join, resolve } from 'node:path'
import { tmpdir } from 'node:os'
import { evidence, oracleFiles } from './oracle-files'
import { ghcProxy, pin } from './pinned-source'

const files = oracleFiles(import.meta.url)
const probes = resolve(files.root, evidence)
const generators = readdirSync(probes).filter(name => name.startsWith('generate-') && name.endsWith('.ts')).sort()
if (generators.length < 5) throw new Error(`Missing fixture generators: ${generators.join(', ')}`)
const commands = []
const isolated = mkdtempSync(resolve(tmpdir(), 'ghcp-0012-oracle-home-'))
try {
  for (const script of ['capture-legacy-0008.ts', ...generators, 'provenance-ast.ts']) {
    const home = join(isolated, script)
    mkdirSync(home, { recursive: true })
    const env = { GHCP_REPO_ROOT: files.root, HOME: home, USERPROFILE: home, XDG_CONFIG_HOME: home }
    const argv = [process.execPath, join(probes, script)]
    const cwd = tmpdir()
    const result = Bun.spawnSync(argv, { cwd, env: { ...process.env, ...env }, stdout: 'pipe', stderr: 'pipe' })
    if (result.exitCode !== 0) throw new Error(`${script}: ${result.stderr.toString()}\n${result.stdout.toString()}`)
    const stdout = `${script.slice(0, -3)}.out.txt`
    writeFileSync(join(probes, stdout), result.stdout)
    commands.push({ argv, cwd, env, stdout, exitCode: result.exitCode })
  }
} finally {
  rmSync(isolated, { recursive: true, force: true })
}

files.write(`${evidence}/generator-commands.json`, { bun: Bun.version, ghcProxy, pin, commands })
console.log(JSON.stringify({ generators: generators.length, commands: commands.length }))
