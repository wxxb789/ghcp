import { readFileSync, readdirSync, writeFileSync } from 'node:fs'
import { join, resolve } from 'node:path'
import { evidence } from './oracle-files'

type Entry = { path: string, sha256: string }

function manifestSet(root: string) {
  const probes = resolve(root, evidence)
  const manifests = readdirSync(probes).filter(name => name.startsWith('generate-') && name.endsWith('.manifest.json'))
  if (manifests.length < 5) throw new Error(`Incomplete generator manifest inventory in ${root}`)
  const entries = new Map<string, string>()
  for (const manifest of manifests) {
    const rows: Entry[] = JSON.parse(readFileSync(join(probes, manifest), 'utf8'))
    if (!rows.length) throw new Error(`Empty manifest ${manifest}`)
    for (const { path, sha256 } of rows) {
      if (entries.has(path)) throw new Error(`Duplicate fixture manifest entry: ${path}`)
      entries.set(path, sha256)
    }
  }
  return { manifests, entries }
}

const [, , committed, scratch, output] = process.argv
if (!committed || !scratch) throw new Error('Usage: bun compare-manifests.ts <committed> <scratch> [regenerate.json]')
const left = manifestSet(committed)
const right = manifestSet(scratch)
const equal = left.manifests.length === right.manifests.length && left.manifests.every(name => right.manifests.includes(name))
  && left.entries.size === right.entries.size && [...left.entries].every(([file, sha]) => right.entries.get(file) === sha)
if (!equal) throw new Error('Regenerated fixture manifests do not match the checked-in manifests')
const receipt = JSON.stringify({ command: [process.execPath, ...process.argv.slice(1)], generators: left.manifests.length, files: left.entries.size, equal }, null, 2) + '\n'
if (output) writeFileSync(output, receipt)
process.stdout.write(receipt)
