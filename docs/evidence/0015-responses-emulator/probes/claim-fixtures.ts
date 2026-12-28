import { createHash } from 'node:crypto'
import { readdirSync, readFileSync, statSync } from 'node:fs'
import { join, relative, resolve } from 'node:path'
import { codecFixtures, hostFixtures, oracle, proxyCommit } from './oracle-run'

/**
 * Sha256-claims every file under both ResponsesEmulator fixture roots into
 * probes/fixtures.manifest.json, recording the oracle source provenance.
 */
const run = oracle(import.meta.url)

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
const files = [codecFixtures, hostFixtures]
  .flatMap(root => walk(resolve(run.root, root)))
  .map(file => relative(run.root, file).replaceAll('\\', '/'))
  .sort((left, right) => left.localeCompare(right, 'en'))
  .map(path => ({ path, sha256: digest(readFileSync(resolve(run.root, path))) }))

run.json('docs/evidence/0015-responses-emulator/probes/fixtures.manifest.json', {
  oracleSource: `hand-authored+ghc-proxy-${proxyCommit}`,
  files,
})
run.finish()
