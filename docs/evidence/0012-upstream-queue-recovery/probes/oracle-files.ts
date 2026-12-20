import { createHash } from 'node:crypto'
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { basename, dirname, resolve } from 'node:path'
import { pin } from './pinned-source'

export const evidence = 'docs/evidence/0012-upstream-queue-recovery/probes'

export function digest(bytes: string | Uint8Array) {
  return createHash('sha256').update(bytes).digest('hex')
}

export function oracleFiles(scriptUrl: string) {
  const root = process.env.GHCP_REPO_ROOT
  if (!root) throw new Error('Set GHCP_REPO_ROOT to the target checkout; run from the OS temp dir.')
  const script = basename(new URL(scriptUrl).pathname, '.ts')
  const entries: { path: string, sha256: string }[] = []
  function writeBytes(path: string, bytes: string) {
    const target = resolve(root!, path)
    if (!existsSync(target) || readFileSync(target, 'utf8') !== bytes) {
      mkdirSync(dirname(target), { recursive: true })
      writeFileSync(target, bytes)
    }
    return { path, sha256: digest(bytes) }
  }
  const write = (path: string, value: unknown) => writeBytes(path, JSON.stringify(value, null, 2) + '\n')
  const writeRecords = (path: string, rows: readonly unknown[]) => writeBytes(path, rows.length <= 798
    ? '[\n' + rows.map(row => '  ' + JSON.stringify(row)).join(',\n') + '\n]\n'
    : JSON.stringify(rows) + '\n')
  return {
    root,
    write,
    writeRecords,
    emit(path: string, value: unknown) { entries.push(write(path, value)) },
    emitText(path: string, bytes: string) { entries.push(writeBytes(path, bytes)) },
    finish() {
      entries.sort((a, b) => a.path < b.path ? -1 : Number(a.path !== b.path))
      writeRecords(`${evidence}/${script}.manifest.json`, entries)
      console.log(JSON.stringify({ script: `${script}.ts`, bun: Bun.version, ghcProxy: pin, files: entries.length }))
    },
  }
}
