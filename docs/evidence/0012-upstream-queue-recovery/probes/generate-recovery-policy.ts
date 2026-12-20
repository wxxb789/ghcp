import { clock, quiesce, start } from './oracle-clock'
import { oracleFiles } from './oracle-files'

const v = clock()
Math.random = v.random
performance.now = v.now
Date.now = v.wallNow
globalThis.setTimeout = v.setTimeout
globalThis.clearTimeout = v.clearTimeout
crypto.randomUUID = v.uuid
globalThis.fetch = async () => { throw new Error('Recovery policy oracle must not use the network') }

// Let the reference capture the virtual clock and pinned jitter at import time.
const { parseRetryAfterMs, formatRetryAfter } = await import('file:///Q:/repos/ghc-proxy/src/clients/upstream-queue-recovery.ts')
const { UpstreamRequestQueue } = await import('file:///Q:/repos/ghc-proxy/src/clients/upstream-queue.ts')
const { isRetryableConnectionEstablishmentError } = await import('file:///Q:/repos/ghc-proxy/src/lib/error.ts')

const retryAfter: [string | null, string?][] = [
  [null], [''], ['0'], [' 7 '], ['07'], ['000.50'], ['2.5'], ['0.0001'], ['0.0000'], ['1.0010000000000001'],
  ['1.'], ['.5'], ['1e3'], ['-1'], ['+3'], ['Infinity'], ['later'], ['1, 2'], ['1 2'], ['9'.repeat(310)],
  ['Sat, 19 Dec 2026 00:00:10 GMT'], ['Mon, 19 Dec 2026 00:00:10 GMT'], ['Sat, 31 Feb 2027 00:00:10 GMT'],
  ['Sat, 19 Dec 2026 24:00:10 GMT'], ['Sat, 19 Dec 2026 23:59:60 GMT'], ['Sat, 19 Dec 2026 23:59:61 GMT'],
  ['Fri, 18 Dec 2026 00:00:10 GMT'], ['Sat, 00 Dec 2026 00:00:10 GMT'], ['Sat, 32 Dec 2026 00:00:10 GMT'],
  ['Sat, 19 Dec 2026 00:00:10 UTC'], ['sat, 19 Dec 2026 00:00:10 GMT'], ['Sat, 19 dec 2026 00:00:10 GMT'],
  ['Sat, 19 Dec 2026 00:00:10 GMT', 'Thu, 01 Jan 2026 00:00:00 GMT'],
  ['Sat, 19 Dec 2026 00:00:10 GMT', 'Sat, 19 Dec 2026 00:00:09 GMT'],
  ['Sat, 19 Dec 2026 00:00:10 GMT', 'Sat, 19 Dec 2026 00:00:20 GMT'],
  ['Sat, 19 Dec 2026 00:00:10 GMT', 'not a date'],
  ['Sat, 01 Jan 0050 00:00:10 GMT', 'Mon, 01 Jan 1900 00:00:00 GMT'],
  ['Sat, 01 Jan 0000 00:00:10 GMT', 'Mon, 01 Jan 1900 00:00:00 GMT'],
  ['Sat, 19 Dec 2026 23:59:99 GMT'], ['Sat, 19 Dec 2026 24:00:00 GMT'], ['Sat, 19 Dec 2026 24:00:60 GMT'],
  ['Fri, 31 Dec 9999 24:00:00 GMT'],
]
const parsing = retryAfter.map(([value, date]) => {
  const headers = new Headers()
  if (value !== null) headers.set('retry-after', value)
  if (date) headers.set('date', date)
  return { value, date: date ?? null, ms: parseRetryAfterMs(headers, start) ?? null }
})
const formatting = [-1, 0, 1, 999, 1000, 1001, 2500, 59999, 60000]
  .map(ms => ({ ms, text: formatRetryAfter(ms) }))

type Context = Parameters<InstanceType<typeof UpstreamRequestQueue>['dispatch']>[1]
type Options = ConstructorParameters<typeof UpstreamRequestQueue>[0]
type Deps = NonNullable<ConstructorParameters<typeof UpstreamRequestQueue>[1]>
const baseContext = { method: 'POST', url: 'https://api.githubcopilot.com/chat/completions' }
function queue(options: Options, info?: NonNullable<Deps['logger']>['info']) {
  return new UpstreamRequestQueue(options, {
    now: v.now, wallNow: v.wallNow, random: v.random, setTimeout: v.setTimeout, clearTimeout: v.clearTimeout,
    logger: { warn() {}, info },
  })
}

const statuses = []
for (const [retryClass, retryable] of [['none', false], ['capacity', 'capacity'], ['effect-free', true]] as const) {
  for (const status of [200, 400, 401, 408, 429, 500, 501, 502, 503, 504, 529]) {
    v.reset()
    let calls = 0
    const pending = queue({ maxRetries: 1 }).dispatch(async () => ++calls === 1
      ? new Response(null, { status, headers: { 'retry-after': '0' } }) : new Response(null),
    { ...baseContext, retryable })
    await quiesce()
    await v.advance(0)
    const result = await pending
    result.release()
    statuses.push({ retryClass, status, replay: calls > 1 })
  }
}

const backoff = []
for (const [random, baseDelayMs, maxDelayMs, budgetMs] of [
  [0, 2000, 60000, 60000], [.0004, 2000, 60000, 60000], [.0005, 2000, 60000, 60000],
  [.25, 2000, 60000, 60000], [.5, 2000, 60000, 60000], [.5001, 2000, 60000, 60000],
  [.75, 2000, 60000, 60000], [.9995, 2000, 60000, 60000], [-1, 2000, 60000, 60000],
  [1.5, 2000, 60000, 60000], [.9995, 2000, 1000, 1600], [.75, -1, 0, 60000],
] as const) {
  v.reset()
  v.useRandom(random)
  const q = queue({ maxRetries: 2, baseDelayMs, maxDelayMs, recoveryBudgetMs: budgetMs }, (_, e) => {
    if (e.delaySource !== 'backoff') return
    const retry = e.event === 'retry' && e.decision === 'retry'
    const terminal = e.event === 'budget' && e.decision === 'retry-limit'
    if (retry || terminal) {
      backoff.push({ random, baseDelayMs, maxDelayMs, retryCount: e.retryCount! - Number(retry),
        remainingMs: budgetMs - v.now(), delayMs: e.delayMs })
    }
  })
  const context: Context = { ...baseContext, retryable: 'capacity', effectiveModel: 'gpt-4.1' }
  const pending = q.dispatch(async () => new Response(null, { status: 529 }), context)
  void pending.catch(() => {})
  await quiesce()
  await v.advance(budgetMs)
  const result = await pending
  result.release()
}

const connectionInputs: [string, unknown][] = [
  ['refused', { code: 'ECONNREFUSED' }], ['host-not-found', { code: 'ENOTFOUND' }], ['try-again', { code: 'EAI_AGAIN' }],
  ['reset', { code: 'ECONNRESET' }], ['timeout', { name: 'TimeoutError' }], ['tls', { code: 'CERT_HAS_EXPIRED' }],
  ['proxy', { code: 'UND_ERR_PRX_TLS' }], ['unknown', { name: 'TypeError' }],
  ['nested', { cause: { cause: { code: 'ENOTFOUND' } } }],
  ['aggregate', { cause: { errors: [{ code: 'UNKNOWN' }, { code: 'ECONNREFUSED' }] } }],
  ['aggregate-timeout', { cause: { errors: [{ code: 'ECONNREFUSED' }, { code: 'ETIMEDOUT' }] } }],
]
for (const depth of [5, 6]) {
  let shape: unknown = { code: 'ECONNREFUSED' }
  for (let i = 0; i < depth; i++) shape = { cause: shape }
  connectionInputs.push([`depth-${depth}`, shape])
}
const connections = connectionInputs.map(([shape, input]) => ({
  shape, classification: isRetryableConnectionEstablishmentError(input) ?? null,
}))

const files = oracleFiles(import.meta.url)
const root = 'tests/Ghcp.CodecTests/Fixtures/UpstreamRecovery'
files.emit(`${root}/policy.oracle.json`, { parsing, formatting, statuses, backoff, connections })
files.emit(`${root}/meta.json`, { random: 0.5, maxRetries: 1, virtualClock: true, start })
files.finish()
