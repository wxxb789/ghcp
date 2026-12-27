// Sha256-claims every file under the hand-authored CrossWireFallback fixture root, emits one
// manifest per fixture oracle plus probes/fixtures.manifest.json, and records the frozen 0012
// eligibility oracle hash (which must remain unchanged).
// Invocation: bun claim-fixtures.ts
import { createHash } from 'node:crypto'
import { mkdirSync, readdirSync, readFileSync, statSync, writeFileSync } from 'node:fs'
import { dirname, join, relative, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'

const script = fileURLToPath(import.meta.url)
const root = resolve(dirname(script), '../../../..')
const probes = 'docs/evidence/0011c-cross-wire-overload-fallback/probes'
const fixtureRoot = 'tests/Ghcp.CodecTests/Fixtures/GenerativePipeline/CrossWireFallback'
const frozenOracle = 'tests/Ghcp.CodecTests/Fixtures/GenerativePipeline/OverloadFallback/eligibility.oracle.json'

const walk = (directory: string): string[] => {
  const result: string[] = []
  for (const name of readdirSync(directory).sort()) {
    const full = join(directory, name)
    if (statSync(full).isDirectory()) result.push(...walk(full))
    else result.push(full)
  }
  return result
}

const digest = (bytes: Uint8Array) => createHash('sha256').update(bytes).digest('hex')
const entries = walk(resolve(root, fixtureRoot))
  .map(file => relative(root, file).replaceAll('\\', '/'))
  .sort((left, right) => left.localeCompare(right, 'en'))
  .map(path => ({ path, sha256: digest(readFileSync(resolve(root, path))) }))
const frozen = {
  path: frozenOracle,
  sha256: digest(readFileSync(resolve(root, frozenOracle))),
}

const wrote: string[] = []
const files: { path: string, sha256: string }[] = []
const save = (path: string, text: string) => {
  const target = resolve(root, path)
  mkdirSync(dirname(target), { recursive: true })
  const bytes = Buffer.from(text, 'utf8')
  writeFileSync(target, bytes)
  wrote.push(`wrote ${path}`)
  files.push({ path, sha256: digest(bytes) })
}
const json = (path: string, value: unknown) => save(path, `${JSON.stringify(value, null, 2)}\n`)

json(`${probes}/fixtures.manifest.json`, { oracleSource: 'hand-authored', files: entries, frozen: [frozen] })
for (const entry of entries) {
  const stem = entry.path.split('/').pop()!.replace(/\.json$/, '')
  json(`${probes}/${stem}.manifest.json`, {
    oracleSource: 'hand-authored',
    files: [entry],
  })
}
save(`${probes}/claim-fixtures.out.txt`, `${wrote.join('\n')}\n`)
save(`${probes}/claim-fixtures.manifest.json`, `${JSON.stringify({
  files,
  inputs: [...entries, frozen],
}, null, 2)}\n`)
console.log(JSON.stringify({ script: 'claim-fixtures.ts', files: entries.length, frozen: frozen.sha256 }))
