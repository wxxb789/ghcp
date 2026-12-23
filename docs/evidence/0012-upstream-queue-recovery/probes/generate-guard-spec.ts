import { clock, quiesce, start } from './oracle-clock'
import { oracleFiles } from './oracle-files'

const v = clock()
Math.random = v.random
performance.now = v.now
Date.now = v.wallNow
globalThis.setTimeout = v.setTimeout
globalThis.clearTimeout = v.clearTimeout
crypto.randomUUID = v.uuid
globalThis.fetch = async () => { throw new Error('No network is used by the guard oracle.') }

// Static imports would run reference initialization before the virtual clock and stub are installed.
const { awaitApproval } = await import('file:///Q:/repos/ghc-proxy/src/guard/approval.ts')
const { RateLimiter } = await import('file:///Q:/repos/ghc-proxy/src/state/rate-limiter.ts')
const consola = (await import('file:///Q:/repos/ghc-proxy/node_modules/consola/dist/index.mjs')).default

type GuardResult = { status: number, body?: unknown }

async function guardResult(action: () => Promise<void>): Promise<GuardResult> {
  try {
    await action()
    return { status: 200 }
  } catch (error) {
    const failure = error as { status?: number, body?: unknown }
    if (failure.status !== 403 && failure.status !== 429) throw error
    return { status: failure.status, body: failure.body }
  }
}

const resultMarker = 'GHCP_APPROVAL_RESULT '
if (Bun.argv[2] === '--approval-child') {
  // The parent waits for the real prompt before writing keys to this child's stdin.
  // Allow the captured readline timer for a lone Escape to fire while waiting on real input.
  const driver = setInterval(() => { void v.advance(1000) }, 100)
  const result = await guardResult(() => awaitApproval())
  clearInterval(driver)
  const { promise, resolve } = Promise.withResolvers<void>()
  process.stdout.write(`${resultMarker}${JSON.stringify(result)}\n`, () => resolve())
  await promise
  process.exit(0)
}

let warnings: string[] = []
consola.warn = (message: string) => { warnings.push(message) }
consola.level = 3

const meta = { random: Math.random(), maxRetries: 0, virtualClock: true, startTime: new Date(start).toISOString() }
const files = oracleFiles(import.meta.url)
const fixtureRoot = 'tests/Ghcp.CodecTests/Fixtures/RequestGuard'

// Expected warning seconds are also test inputs: ghc-proxy only emits formatted log text.
const rateSchedules = [
  { id: 'first', interval: 10, wait: false, timestamps: [0], warningSeconds: [] },
  { id: 'immediate-denial', interval: 10, wait: false, timestamps: [0, 0], warningSeconds: [10] },
  { id: 'one-millisecond-before', interval: 10, wait: false, timestamps: [0, 9999], warningSeconds: [1] },
  { id: 'exact-boundary', interval: 10, wait: false, timestamps: [0, 10000], warningSeconds: [] },
  { id: 'after-boundary', interval: 10, wait: false, timestamps: [0, 10001], warningSeconds: [] },
  { id: 'round-warning-up', interval: 10, wait: false, timestamps: [0, 1, 1999, 2000], warningSeconds: [10, 9, 8] },
  { id: 'refusal-does-not-renew', interval: 10, wait: false, timestamps: [0, 1, 9999, 10000, 10001], warningSeconds: [10, 1, 10] },
  { id: 'zero-no-wait', interval: 0, wait: false, timestamps: [0, 0, 0], warningSeconds: [] },
  { id: 'zero-wait', interval: 0, wait: true, timestamps: [0, 0, 0], warningSeconds: [] },
  { id: 'wait-claims-consecutive-slots', interval: 10, wait: true, timestamps: [0, 0, 0], warningSeconds: [10, 20] },
  { id: 'wait-accounts-for-elapsed-time', interval: 10, wait: true, timestamps: [0, 0, 4500], warningSeconds: [10, 16] },
  { id: 'wait-after-idle-gap', interval: 10, wait: true, timestamps: [0, 15000, 17500], warningSeconds: [8] },
]

const schedules = []
for (const schedule of rateSchedules) {
  v.reset()
  warnings = []
  const waits: number[] = []
  const limiter = new RateLimiter(ms => {
    waits.push(ms)
    const { promise, resolve } = Promise.withResolvers<void>()
    setTimeout(resolve, ms)
    return promise
  })
  const pending = []
  for (const at of schedule.timestamps) {
    await v.advance(at - v.now())
    pending.push(guardResult(() => limiter.acquire(schedule.interval, schedule.wait)))
    await quiesce()
  }
  await v.advance(schedule.interval * schedule.timestamps.length * 1000)
  if (warnings.length !== schedule.warningSeconds.length) throw new Error(`Unexpected warning count: ${schedule.id}`)
  schedules.push({ ...schedule, statuses: await Promise.all(pending), waits, warnings })
}
files.emit(`${fixtureRoot}/rate-limiter.oracle.json`, { meta, schedules })

const approvalKeys = [
  ['yes', 'y'], ['capital-yes', 'Y'], ['no', 'n'], ['capital-no', 'N'], ['enter', '\r'],
  ['left', '\x1b[D\r'], ['right', '\x1b[C\r'], ['up', '\x1b[A\r'], ['down', '\x1b[B\r'],
  ['h', 'h\r'], ['j', 'j\r'], ['k', 'k\r'], ['l', 'l\r'],
  ['capital-h', 'H\r'], ['capital-j', 'J\r'], ['capital-k', 'K\r'], ['capital-l', 'L\r'],
  ['twice', '\x1b[C\x1b[D\r'], ['ignored-x', 'x\r'], ['ignored-tab', '\t\r'],
  ['escape', '\x1b'], ['control-c', '\x03'],
] as const

async function readApproval(keys: string): Promise<GuardResult> {
  const child = Bun.spawn([process.execPath, import.meta.path, '--approval-child'], {
    stdin: 'pipe', stdout: 'pipe', stderr: 'inherit', signal: AbortSignal.timeout(8000),
  })
  const reader = child.stdout.getReader()
  const decoder = new TextDecoder()
  let transcript = ''
  let keysSent = false
  try {
    while (true) {
      const { value, done } = await reader.read()
      if (done) break
      transcript += decoder.decode(value, { stream: true })
      if (!keysSent && transcript.includes('Accept incoming request?')) {
        child.stdin.write(keys)
        child.stdin.flush()
        keysSent = true
      }
    }
  } finally {
    reader.releaseLock()
    child.stdin.end()
    if (child.exitCode === null && !keysSent) child.kill()
  }
  const exitCode = await child.exited
  const marker = transcript.indexOf(resultMarker)
  if (exitCode !== 0 || marker === -1) {
    throw new Error(`Approval did not settle for ${JSON.stringify(keys)} (exit ${exitCode}): ${JSON.stringify(transcript)}`)
  }
  return JSON.parse(transcript.slice(marker + resultMarker.length).split('\n', 1)[0]!) as GuardResult
}

const decisions = []
for (const [id, keys] of approvalKeys) decisions.push({ id, ...await readApproval(keys) })
files.emit(`${fixtureRoot}/manual-approval.oracle.json`, { meta, decisions })
files.finish()
