import { mkdtempSync, readFileSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { oracleFiles, referenceCommit, sha256, sources } from './generate-ops-oracle'
import { evidence, probes, root } from './parse-count-thresholds'

const scratch = mkdtempSync(join(tmpdir(), 'ghcp-ops-oracle-'))
const outputs = [
  'count-thresholds.json',
  'probes/count-thresholds.oracle.json',
  'probes/mutation-plan.json',
  'ops-oracle.manifest.json',
  ...oracleFiles,
]
const read = (dir: string, path: string) => readFileSync(join(dir, path))
const same = (a: string, b: string, path: string) => {
  if (!read(a, path).equals(read(b, path))) throw new Error(`Output differs: ${path}`)
}

try {
  const first = join(scratch, 'first')
  const second = join(scratch, 'second')
  for (const out of [first, second]) {
    for (const script of ['parse-count-thresholds.ts', 'parse-mutation-plan.ts', 'generate-ops-oracle.ts']) {
      const run = Bun.spawnSync([process.execPath, join(probes, script), out], { stderr: 'inherit' })
      if (run.exitCode !== 0) throw new Error(`${script} exited ${run.exitCode}`)
    }
  }
  for (const path of outputs) same(first, second, path)
  for (const path of outputs.slice(0, 3)) same(first, evidence, path)

  const manifest = JSON.parse(read(first, 'ops-oracle.manifest.json').toString())
  if (manifest.commit !== referenceCommit || manifest.clean !== true
    || Object.keys(manifest.sources).length !== sources.length
    || !sources.every(path => /^[a-f0-9]{64}$/.test(manifest.sources[path]?.sha256)))
    throw new Error('Invalid reference manifest')
  if (Object.keys(manifest.files).length !== oracleFiles.length || !oracleFiles.every(path =>
    manifest.files[path]?.sha256 === sha256(read(first, path))))
    throw new Error('Oracle file digests do not match the manifest')

  const schema = JSON.parse(read(probes, 'cli-schema.manifest.json').toString())
  const expected = ['contract/cli/debug.schema.json', 'contract/cli/selfcheck.schema.json']
  if (schema.reference !== referenceCommit.slice(0, 8)
    || schema.exporter !== 'tools/Ghcp.ContractExport/CliContractCommand.cs'
    || schema.files.length !== expected.length
    || !expected.every(path => schema.files.some((file: { path: string; sha256: string }) =>
      file.path === path && file.sha256 === sha256(read(root, path)))))
    throw new Error('CLI schema manifest does not match the checked-in schemas')

  console.log('CLI ops generators are deterministic; plans and schema digests match.')
} finally {
  rmSync(scratch, { recursive: true, force: true })
}
