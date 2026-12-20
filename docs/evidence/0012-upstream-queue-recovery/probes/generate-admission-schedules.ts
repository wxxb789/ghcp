import nodeCrypto from 'node:crypto'
import { clock, quiesce, start } from './oracle-clock'
import { oracleFiles } from './oracle-files'
import { designed, randomized, requestBody, successBody, errorBody } from './schedule-data'

const v = clock()
Math.random = v.random
performance.now = v.now
Date.now = v.wallNow
globalThis.setTimeout = v.setTimeout
globalThis.clearTimeout = v.clearTimeout
crypto.randomUUID = v.uuid
nodeCrypto.randomUUID = v.uuid
globalThis.fetch = async () => { throw new Error('Network denied during schedule generator initialization') }

// The queue and Copilot client must load after their clocks and UUID sources are pinned.
const { UpstreamRequestQueue, FallbackCooldownError } = await import('file:///Q:/repos/ghc-proxy/src/clients/upstream-queue.ts')
const { CopilotClient } = await import('file:///Q:/repos/ghc-proxy/src/clients/copilot-client.ts')
const { HTTPError } = await import('file:///Q:/repos/ghc-proxy/src/lib/error.ts')
const { formatDurationMs } = await import('file:///Q:/repos/ghc-proxy/src/util/duration.ts')
const { default: consola } = await import('file:///Q:/repos/ghc-proxy/node_modules/consola/dist/index.mjs')
consola.level = -999

const files = oracleFiles(import.meta.url)
const root = 'tests/Ghcp.CodecTests/Fixtures/UpstreamAdmission'
const upstream = 'https://api.githubcopilot.com'

globalThis.fetch = (async (input, init) => {
  const request = new Request(input, init)
  if (new URL(request.url).origin !== 'https://api.github.com') throw new Error(`Unexpected network request: ${request.url}`)
  return Response.json({ token: 'schedule-refreshed', expires_at: Math.floor(Date.now() / 1000) + 3600, refresh_in: 1500, endpoints: { api: upstream } })
}) as typeof fetch

type Event = { kind: string, t: number, id?: string, attempt?: number, sequence?: number, [key: string]: unknown }
type Running = { abort: AbortController, attempt: number, release: () => void, released: boolean, settled: boolean }
const sse = (data: string) => `data: ${data}\n\n`
function normalized(events: Event[]) {
  const ordinal = (x = '', y = '') => x < y ? -1 : Number(x !== y)
  return events.sort((a, b) => a.kind === 'grant' && b.kind === 'grant' ? a.sequence! - b.sequence!
    : a.kind === 'grant' ? -1 : b.kind === 'grant' ? 1
      : a.t - b.t || ordinal(a.id, b.id) || (a.attempt ?? 0) - (b.attempt ?? 0))
}

for (const schedule of [...designed(), ...Array.from({ length: 200 }, (_, i) => randomized(i + 1))]) {
  v.reset()
  v.useRandom(schedule.options.random)
  let events: Event[] = []
  let nextGrant = 0
  let warning: string | undefined
  const requests = new Map<string, Running>()
  const ids = new Map<string, string>()
  const uuids = new Map<string, string>()
  const errors = new WeakMap<object, string>()
  const record = (kind: string, fields: Omit<Event, 'kind' | 't'>) => events.push({ kind, t: v.now(), ...fields })
  const queue = new UpstreamRequestQueue(schedule.options, {
    now: v.now, wallNow: v.wallNow, random: v.random, setTimeout: v.setTimeout, clearTimeout: v.clearTimeout,
    logger: {
      warn: message => { warning = message },
      info: (_message, fields) => {
        const id = ids.get(fields.requestId)!
        const attempt = requests.get(id)!.attempt
        if (fields.event === 'grant') record('grant', { id, attempt: attempt + 1, sequence: ++nextGrant })
        if (warning !== undefined) {
          const status = fields.status
          const statusLabel = status === 429 ? 'rate limited (429)' : status === 529 ? 'overloaded (529)' : String(status)
          record('warning', { id, attempt, message: warning, statusLabel, method: 'POST', path: `/schedule/${id}`,
            duration: formatDurationMs(fields.delayMs!), retryCount: fields.retryCount, retryLimit: schedule.options.maxRetries })
          warning = undefined
        }
      },
    },
  })
  const log: Event[][] = []
  for (const op of schedule.steps) {
    events = []
    switch (op.op) {
      case 'dispatch': {
        const abort = new AbortController()
        const state: Running = { abort, attempt: 0, release: () => {}, released: false, settled: false }
        requests.set(op.id, state)
        const recovery = { requestId: crypto.randomUUID(), retryCount: 0, callerSignal: abort.signal }
        ids.set(recovery.requestId, op.id)
        const fetcher = (async (input, init) => {
          const request = new Request(input, init)
          const url = new URL(request.url)
          if (url.origin !== upstream || url.pathname !== `/schedule/${op.id}`) throw new Error(`Wrong fake fetch destination: ${request.url}`)
          const requestId = request.headers.get('x-request-id')!
          if (!requestId) throw new Error('No request identity header')
          if (!uuids.has(requestId)) uuids.set(requestId, `rid#${uuids.size + 1}`)
          const attempt = ++state.attempt
          record('fetch', { id: op.id, attempt, rid: uuids.get(requestId), bearer: request.headers.get('authorization'), body: await request.text() })
          const outcome = op.outcomes[attempt - 1]
          if (!outcome) throw new Error(`Unscripted fetch ${schedule.name}/${op.id} attempt ${attempt}`)
          if ('error' in outcome) {
            if (outcome.error === 'hang') {
              const { promise, reject } = Promise.withResolvers<Response>()
              const signal = init?.signal!
              signal.addEventListener('abort', () => reject(signal.reason), { once: true })
              signal.throwIfAborted()
              return promise
            }
            const error = new Error(outcome.error)
            const code = { refused: 'ECONNREFUSED', dns: 'ENOTFOUND', reset: 'ECONNRESET', timeout: 'ETIMEDOUT' }[outcome.error]
            Object.assign(error, { code })
            errors.set(error, outcome.error)
            throw error
          }
          const headers = new Headers({ 'content-type': 'application/json' })
          if (outcome.retryAfter !== undefined) headers.set('retry-after', outcome.retryAfter)
          if (outcome.date !== undefined) headers.set('date', outcome.date)
          if (op.stream && outcome.status === 200) {
            headers.set('content-type', 'text/event-stream')
            const body = new ReadableStream({ start(controller) {
              controller.enqueue(new TextEncoder().encode(sse(successBody)))
              // Leave the body open: abort must release the lease without EOF.
            } })
            return new Response(body, { headers })
          }
          return new Response(outcome.status === 200 ? successBody : errorBody(outcome.status), { status: outcome.status, headers })
        }) as typeof fetch
        const client = new CopilotClient({ copilotToken: 'schedule-token', githubToken: 'schedule-github-token' }, { upstream: 'github', accountType: 'individual' }, {
          fetch: fetcher, requestQueue: queue, recovery, fallbackAttempt: op.fallbackAttempt,
        })
        const path = `/schedule/${op.id}`
        const message = 'Schedule fetch failed'
        const transport = client as unknown as {
          request(path: string, message: string, opts: object): Promise<{ response: Response, release(): void }>
          requestStreamable(path: string, payload: object, message: string, opts: object): Promise<AsyncGenerator<{ data: string }>>
        }
        async function settle() {
          if (op.stream) {
            // Go through ghc-proxy's SSE parser and withRelease lifecycle. Do not
            // attach a fixture-owned release hook to this stream's abort signal.
            const stream = await transport.requestStreamable(path, { input: op.id, stream: true }, message,
              { effectiveModel: op.model, signal: abort.signal })
            const first = await stream.next()
            if (first.done) throw new Error(`Missing first SSE event: ${schedule.name}/${op.id}`)
            record('settle', { id: op.id, attempt: state.attempt, status: 200, retryAfter: null, body: sse(first.value.data) })
            state.release = () => { void stream.return(undefined) }
          } else {
            const { response, release } = await transport.request(path, message, {
              method: 'POST', body: requestBody(op.id), effectiveModel: op.model,
              retryable: op.retryClass === 'Capacity' ? 'capacity' : op.retryClass === 'EffectFree', signal: abort.signal,
            })
            const body = await response.text()
            record('settle', { id: op.id, attempt: state.attempt, status: response.status, retryAfter: response.headers.get('retry-after'), body })
            // Raw transport schedules delay release artificially even after consuming
            // the body. Mirror cancellation of that fixture-owned hold only.
            state.release = () => {
              abort.signal.removeEventListener('abort', state.release)
              release()
            }
            if (abort.signal.aborted) state.release()
            else abort.signal.addEventListener('abort', state.release, { once: true })
          }
          state.settled = true
          if (state.released) state.release()
        }
        void settle().catch(error => {
          const common = { id: op.id, attempt: state.attempt }
          if (error instanceof HTTPError) {
            record('settle', { ...common, status: error.status, retryAfter: error.headers.get('retry-after'), body: JSON.stringify(error.body) })
          } else {
            const classification = abort.signal.aborted ? 'abort' : error instanceof FallbackCooldownError ? 'fallback-cooldown' : errors.get(error)
            if (!classification) throw error
            record('settle', { ...common, error: classification })
          }
          state.settled = true
        })
        break
      }
      case 'abort': requests.get(op.id)!.abort.abort(); break
      case 'release': {
        const state = requests.get(op.id)!
        state.released = true
        state.release()
        break
      }
      case 'advance': await v.advance(op.ms); break
    }
    await quiesce()
    await v.advance(0)
    if (op.op === 'snapshot') record('snapshot', queue.snapshot())
    if (op.op === 'abort' && op.expectGrant && !events.some(e => e.kind === 'grant' && e.id === op.expectGrant)) {
      throw new Error(`${schedule.name}: abort did not grant ${op.expectGrant} before explicit release`)
    }
    log.push(normalized(events))
  }
  const state = queue.snapshot()
  if (state.active || state.pending || [...requests.values()].some(request => !request.settled)) {
    throw new Error(`Schedule leaked work: ${schedule.name} ${JSON.stringify(state)}`)
  }
  const path = `${root}/${schedule.name}`
  files.emit(`${path}.schedule.json`, schedule.steps)
  files.emit(`${path}.oracle.json`, log)
  files.emit(`${path}.meta.json`, { ...schedule.options, startTime: new Date(start).toISOString(), virtualClock: true })
}

files.finish()
