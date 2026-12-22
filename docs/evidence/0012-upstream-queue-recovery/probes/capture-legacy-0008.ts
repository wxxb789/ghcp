import fs from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join, relative, resolve } from 'node:path'
import { pathToFileURL } from 'node:url'
import { digest, evidence, oracleFiles } from './oracle-files'

const frozen = 'docs/evidence/0008-responses-passthrough/probes'
type Entry = { path: string, sha256: string }

if (process.argv[2] === '--capture') {
  const [, , , script, sink] = process.argv
  const scratch = process.env.GHCP_REPO_ROOT!
  const originalWrite = fs.writeFileSync
  const entries: Entry[] = []
  fs.writeFileSync = (target, data, opts) => {
    if (typeof target !== 'string') throw new Error('Expected a path from 0008 emit()')
    const path = relative(scratch, target).replaceAll('\\', '/')
    if (path.startsWith('../') || resolve(scratch, path) !== resolve(target)) throw new Error(`Write outside scratch: ${target}`)
    const encoding = typeof opts === 'string' ? opts : opts?.encoding ?? 'utf8'
    const bytes = typeof data === 'string' ? Buffer.from(data, encoding) : data
    entries.push({ path, sha256: digest(bytes) })
    originalWrite(target, data, opts)
  }
  const deny = () => { throw new Error('Network denied during frozen generator capture') }
  let fetchStub: typeof fetch = deny as typeof fetch
  Object.defineProperty(globalThis, 'fetch', {
    get: () => fetchStub,
    set: value => { fetchStub = value ?? deny },
  })
  // Intercept writes and close the network boundary before the frozen entrypoint loads.
  await import(pathToFileURL(script).href)
  originalWrite(sink, JSON.stringify(entries))
} else {
  const files = oracleFiles(import.meta.url)
  const scratch = fs.mkdtempSync(join(tmpdir(), 'ghcp-0012-0008-'))
  try {
    const bench = 'bench/scenarios/scenarios.json'
    const prior = Bun.spawnSync(['git', '-C', files.root, 'show', `a82f62aaf8d3ffe178d2b4882d9bc6e955ca624d:${bench}`])
    if (prior.exitCode !== 0) throw new Error(prior.stderr.toString())
    fs.mkdirSync(dirname(join(scratch, bench)), { recursive: true })
    fs.writeFileSync(join(scratch, bench), prior.stdout)
    const entries: Entry[] = []
    const generators = fs.readdirSync(resolve(files.root, frozen)).filter(name => name.startsWith('generate-') && name.endsWith('.ts')).sort()
    for (const generator of generators) {
      const sink = join(scratch, generator + '.json')
      const result = Bun.spawnSync([process.execPath, import.meta.path, '--capture', resolve(files.root, frozen, generator), sink], {
        env: { ...process.env, GHCP_REPO_ROOT: scratch },
        stdout: 'ignore',
        stderr: 'pipe',
      })
      if (result.exitCode !== 0) throw new Error(`${generator}: ${result.stderr.toString()}`)
      const captured: Entry[] = JSON.parse(fs.readFileSync(sink, 'utf8'))
      if (!captured.length) throw new Error(`No writes from ${generator}`)
      entries.push(...captured)
    }
    entries.sort((a, b) => a.path < b.path ? -1 : Number(a.path !== b.path))
    files.writeRecords(`${evidence}/legacy-0008.manifest.json`, entries)
    console.log(JSON.stringify({ generators: generators.length, files: entries.length, bun: Bun.version }))
  } finally {
    fs.rmSync(scratch, { recursive: true, force: true })
  }
}
