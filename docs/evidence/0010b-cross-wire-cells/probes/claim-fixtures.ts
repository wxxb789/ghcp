// Sha256-claims every file under the hand-authored CrossWire fixture roots.
// Invocation: bun claim-fixtures.ts
import { createHash } from 'node:crypto'
import { mkdirSync, readdirSync, readFileSync, statSync, writeFileSync } from 'node:fs'
import { dirname, join, relative, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'

const script = fileURLToPath(import.meta.url)
const root = resolve(dirname(script), '../../../..')
const probes = 'docs/evidence/0010b-cross-wire-cells/probes'
const roots = ['tests/Ghcp.CodecTests/Fixtures/CrossWire', 'tests/Ghcp.HostTests/Fixtures/CrossWire']

const walk = (directory: string): string[] => {
  const result: string[] = []
  for (const name of readdirSync(directory).sort()) {
    const full = join(directory, name)
    if (statSync(full).isDirectory()) result.push(...walk(full))
    else result.push(full)
  }

  return result
}

const files = roots.flatMap(directory => walk(resolve(root, directory)))
  .map(file => ({
    path: relative(root, file).replaceAll('\\', '/'),
    sha256: createHash('sha256').update(readFileSync(file)).digest('hex'),
  }))
  .sort((left, right) => left.path.localeCompare(right.path, 'en'))

const manifestPath = resolve(root, probes, 'fixtures.manifest.json')
mkdirSync(dirname(manifestPath), { recursive: true })
writeFileSync(manifestPath, `${JSON.stringify({ oracleSource: 'hand-authored', files }, null, 2)}\n`)
console.log(JSON.stringify({ script: 'claim-fixtures.ts', files: files.length }))
