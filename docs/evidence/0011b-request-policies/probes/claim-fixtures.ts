// Sha256-claims every file under the hand-authored ModelRoutingPolicy/RequestPolicies fixture root and
// writes probes/fixtures.manifest.json plus its probe manifest.
// Invocation: bun claim-fixtures.ts
import { createHash } from 'node:crypto'
import { mkdirSync, readdirSync, readFileSync, statSync, writeFileSync } from 'node:fs'
import { dirname, join, relative, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'

const script = fileURLToPath(import.meta.url)
const root = resolve(dirname(script), '../../../..')
const probes = 'docs/evidence/0011b-request-policies/probes'
const roots = ['tests/Ghcp.CodecTests/Fixtures/ModelRoutingPolicy/RequestPolicies']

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
const fixtureFiles = roots.flatMap(directory => walk(resolve(root, directory)))
  .map(file => relative(root, file).replaceAll('\\', '/'))
  .sort((left, right) => left.localeCompare(right, 'en'))
const fixtureEntries = fixtureFiles.map(path => ({
  path,
  sha256: digest(readFileSync(resolve(root, path))),
}))
const fixturesManifestPath = `${probes}/fixtures.manifest.json`
const manifestText = `${JSON.stringify({ oracleSource: 'hand-authored', files: fixtureEntries }, null, 2)}\n`
mkdirSync(resolve(root, dirname(fixturesManifestPath)), { recursive: true })
writeFileSync(resolve(root, fixturesManifestPath), manifestText)
const outPath = `${probes}/claim-fixtures.out.txt`
writeFileSync(resolve(root, outPath), `wrote ${fixturesManifestPath}\n`)
writeFileSync(resolve(root, `${probes}/claim-fixtures.manifest.json`), `${JSON.stringify({
  files: [
    { path: fixturesManifestPath, sha256: digest(Buffer.from(manifestText, 'utf8')) },
    { path: outPath, sha256: digest(readFileSync(resolve(root, outPath))) },
  ],
  inputs: fixtureEntries,
}, null, 2)}\n`)
console.log(JSON.stringify({ script: 'claim-fixtures.ts', files: fixtureEntries.length }))
