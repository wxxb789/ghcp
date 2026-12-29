import { createHash } from 'node:crypto'
import { mkdtempSync, readFileSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { fixtureDirectory, oracleFiles, referenceCommit, sources } from './generate-claude-code-oracle'
import { evidence, probes, root } from './parse-count-thresholds'

const scratch = mkdtempSync(join(tmpdir(), 'ghcp-release-oracle-'))
const outputs = [
  'count-thresholds.json',
  'probes/count-thresholds.oracle.json',
  'probes/mutation-plan.json',
  'probes/claude-code-oracle.manifest.json',
  'probes/launch-oracle.json',
]
const read = (dir: string, path: string) => readFileSync(join(dir, path))
const same = (a: string, b: string, path: string) => {
  if (!read(a, path).equals(read(b, path))) throw new Error(`Output differs: ${path}`)
}
const sha256 = (path: string) => createHash('sha256').update(readFileSync(path)).digest('hex')

try {
  const first = join(scratch, 'first')
  const second = join(scratch, 'second')
  for (const out of [first, second]) {
    for (const script of ['parse-count-thresholds.ts', 'parse-mutation-plan.ts', 'generate-claude-code-oracle.ts']) {
      const run = Bun.spawnSync([process.execPath, join(probes, script), out], { stderr: 'inherit' })
      if (run.exitCode !== 0) throw new Error(`${script} exited ${run.exitCode}`)
    }
  }
  for (const path of outputs) same(first, second, path)
  for (const path of outputs) same(first, evidence, path)

  const manifest = JSON.parse(read(first, 'probes/claude-code-oracle.manifest.json').toString())
  if (manifest.commit !== referenceCommit || manifest.clean !== true
    || Object.keys(manifest.sources).length !== sources.length
    || !sources.every((path: string) => /^[a-f0-9]{64}$/.test(manifest.sources[path]?.sha256)))
    throw new Error('Invalid reference manifest')
  if (Object.keys(manifest.files).length !== oracleFiles.length
    || !oracleFiles.every((path: string) => manifest.files[path]?.sha256 === sha256(join(root, path))))
    throw new Error('Oracle file digests do not match the manifest')
  if (read(first, 'probes/launch-oracle.json').compare(readFileSync(join(fixtureDirectory, 'launch-oracle.json'))) !== 0)
    throw new Error('Fixture launch oracle differs from the generated probe copy')

  console.log('Release generators are deterministic; oracle, plan and thresholds match the committed files.')
} finally {
  rmSync(scratch, { recursive: true, force: true })
}
