import { execFileSync } from 'node:child_process'
import { mkdtempSync, readFileSync, rmSync, statSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { evidence, oracle } from './oracle-run'

/**
 * The merge-time binary-size check: the recorded executable length of each matrix RID must equal the length
 * of the `ghcp-<rid>` artifact CI uploaded for that run, and the measured code commit must be an ancestor of
 * the final head with an identical code-path diff. Pass is exit code 0.
 */
const run = oracle(import.meta.url)
const file = join(run.root, evidence, 'binary-size.json')
const entries = JSON.parse(readFileSync(file, 'utf8')) as Array<{
  rid: string
  base: number
  head: number
  baseCommit: string
  baseRunId: number
  headCommit: string
  headRunId: number
}>

const rids = ['win-x64', 'linux-x64']
const fail = (message: string): never => {
  throw new Error(message)
}

if (entries.length !== rids.length) fail(`expected ${rids.length} entries, found ${entries.length}`)
for (const rid of rids) {
  if (!entries.some(entry => entry.rid === rid)) fail(`missing the ${rid} entry`)
}

const git = (...args: string[]) => execFileSync('git', ['-C', run.root, ...args], { encoding: 'utf8' }).trimEnd()

for (const entry of entries) {
  for (const commit of [entry.baseCommit, entry.headCommit]) {
    if (!/^[0-9a-f]{40}$/.test(commit)) fail(`${entry.rid}: ${commit} is not a 40-hex commit`)
    execFileSync('git', ['-C', run.root, 'cat-file', '-e', `${commit}^{commit}`])
  }

  for (const id of [entry.baseRunId, entry.headRunId]) {
    if (!Number.isInteger(id) || id <= 0) fail(`${entry.rid}: ${id} is not a run id`)
  }

  if (!(entry.head > entry.base)) fail(`${entry.rid}: head ${entry.head} is not larger than base ${entry.base}`)

  try {
    execFileSync('git', ['-C', run.root, 'merge-base', '--is-ancestor', entry.headCommit, 'HEAD'])
  }
  catch {
    fail(`${entry.rid}: ${entry.headCommit} is not an ancestor of HEAD`)
  }
}

const codeDiff = (commit: string): string =>
  git('diff', '--quiet', commit, 'HEAD', '--', '.', ':(exclude)docs/**', ':(exclude)goals/**', ':(exclude).harness/evidence-frozen.txt')
try {
  // exit 0 = the measured code is the final head's code.
  for (const entry of entries) {
    execFileSync('git', [
      '-C', run.root, 'diff', '--quiet', entry.headCommit, 'HEAD', '--', '.',
      ':(exclude)docs/**', ':(exclude)goals/**', ':(exclude).harness/evidence-frozen.txt',
    ])
  }
}
catch {
  fail(`the measured code commit must have an identical code-path diff to HEAD: ${codeDiff('HEAD')}`)
}

const scratch = mkdtempSync(join(tmpdir(), 'ghcp-size-'))
try {
  for (const entry of entries) {
    for (const [label, runId, expected] of [['base', entry.baseRunId, entry.base], ['head', entry.headRunId, entry.head]] as const) {
      const directory = join(scratch, `${entry.rid}-${label}`)
      execFileSync('gh', ['run', 'download', String(runId), '-n', `ghcp-${entry.rid}`, '-D', directory])
      const exact = join(directory, entry.rid === 'win-x64' ? 'ghcp.exe' : 'ghcp')
      const actual = statSync(exact).size
      if (actual !== expected) fail(`${entry.rid} ${label}: recorded ${expected}, artifact ${actual}`)
    }
  }
}
finally {
  rmSync(scratch, { recursive: true, force: true })
}

console.log(`binary-size.json verified for ${entries.length} RIDs`)
