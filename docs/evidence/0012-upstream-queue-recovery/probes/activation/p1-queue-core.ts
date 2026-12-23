// p1: UpstreamRequestQueue admission, FIFO, depth, cooldown scope, retry-after parse/synthesis.
// Deterministic deps: virtual monotonic clock, captured timers, pinned random. No network.
globalThis.fetch = (async () => { throw new Error('p1: fetch must not be called') }) as any
const Q = await import('file:///Q:/repos/ghc-proxy/src/clients/upstream-queue.ts')
const { UpstreamRequestQueue, parseRetryAfterMs } = Q

function harness(options: any = {}, random = 0.5) {
  let now = 1_000
  let wall = Date.parse('2026-12-18T00:00:00Z')
  const timers: { id: number, at: number, cb: () => void }[] = []
  let nextId = 1
  const warns: string[] = []
  const events: any[] = []
  const q = new UpstreamRequestQueue({ concurrency: 10, maxRetries: 1, baseDelayMs: 2000, maxDelayMs: 60000, maxQueueDepth: 1000, recoveryBudgetMs: 60000, ...options }, {
    now: () => now, wallNow: () => wall, random: () => random,
    logger: { warn: (m: string) => warns.push(m), info: (_m: string, f: any) => events.push({ event: f.event, decision: f.decision, status: f.status, scope: f.scope, delayMs: f.delayMs, retryCount: f.retryCount }) },
    setTimeout: ((cb: () => void, ms: number) => { const id = nextId++; timers.push({ id, at: now + ms, cb }); return id }) as any,
    clearTimeout: ((id: number) => { const i = timers.findIndex(t => t.id === id); if (i >= 0) timers.splice(i, 1) }) as any,
  })
  async function advance(ms: number) {
    const target = now + ms
    for (;;) {
      timers.sort((a, b) => a.at - b.at)
      const t = timers[0]
      if (!t || t.at > target) break
      timers.shift(); now = t.at; wall += 0; t.cb()
      for (let i = 0; i < 20; i++) await Promise.resolve()
    }
    now = target
    for (let i = 0; i < 20; i++) await Promise.resolve()
  }
  return { q, advance, warns, events, getNow: () => now, timers }
}
const flush = async () => { for (let i = 0; i < 30; i++) await Promise.resolve() }
const URL_ = 'https://api.githubcopilot.com/chat/completions'
const ok = () => Promise.resolve(new Response('ok'))
const out: Record<string, unknown> = {}

// A1 concurrency 10 then FIFO
console.error("start A1")
{
  const h = harness()
  const order: string[] = []
  const held: any[] = []
  for (let i = 0; i < 10; i++) held.push(await h.q.dispatch(() => { order.push(`a${i}`); return ok() }, { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'm' }))
  const p = ['b0', 'b1', 'b2'].map(n => h.q.dispatch(() => { order.push(n); return ok() }, { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'm' }))
  await flush()
  const beforeRelease = order.length
  held[0].release(); await flush()
  held[1].release(); await flush()
  held[2].release(); await flush()
  const got = await Promise.all(p)
  out.A1 = { calledBeforeRelease: beforeRelease, order: order.slice(10), snapshot: h.q.snapshot() }
  got.forEach(g => g.release()); held.slice(3).forEach(x => x.release())
}

// A2 depth limit -> 503 body
console.error("start A2")
{
  const h = harness({ concurrency: 1, maxQueueDepth: 2 })
  const held = await h.q.dispatch(ok, { method: 'POST', url: URL_, effectiveModel: 'm' })
  const w1 = h.q.dispatch(ok, { method: 'POST', url: URL_, effectiveModel: 'm' })
  const w2 = h.q.dispatch(ok, { method: 'POST', url: URL_, effectiveModel: 'm' })
  let err: any
  try { await h.q.dispatch(ok, { method: 'POST', url: URL_, effectiveModel: 'm' }) } catch (e) { err = e }
  const r = err.toResponse ? err.toResponse() : null
  out.A2 = { status: err.status, body: err.body, retryAfterHeader: r?.headers.get('retry-after') ?? null, snapshot: h.q.snapshot() }
  held.release(); (await w1).release(); (await w2).release()
}

// A3 model cooldown: 529 on model X installs model cooldown; waiter for X skipped, waiter for Y granted first
console.error("start A3")
{
  const h = harness({ concurrency: 1, maxRetries: 0 }, 0.5)
  const order: string[] = []
  const r529 = await h.q.dispatch(() => Promise.resolve(new Response('{"error":{"message":"busy"}}', { status: 529, headers: { 'retry-after': '5' } })), { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'X' })
  const st = r529.response.status, ra = r529.response.headers.get('retry-after')
  r529.release()
  const held = await h.q.dispatch(() => { order.push('Y-held'); return ok() }, { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'Y' })
  const px = h.q.dispatch(() => { order.push('X1'); return ok() }, { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'X' })
  const py = h.q.dispatch(() => { order.push('Y1'); return ok() }, { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'Y' })
  await flush()
  held.release(); await flush()
  const afterRelease = [...order]
  ;(await py).release(); await flush()
  const afterY = [...order]
  await h.advance(5000)
  const x = await px; x.release()
  out.A3 = { status: st, retryAfter: ra, afterRelease, afterY, final: order, events: h.events.filter(e => e.event !== 'grant') }
}

// A4 account cooldown: 429 blocks every model
console.error("start A4")
{
  const h = harness({ concurrency: 5, maxRetries: 0 }, 0.5)
  const r = await h.q.dispatch(() => Promise.resolve(new Response('x', { status: 429, headers: { 'retry-after': '3' } })), { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'X' })
  r.release()
  const order: string[] = []
  const py = h.q.dispatch(() => { order.push('Y'); return ok() }, { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'Y' })
  await flush()
  const before = [...order]
  await h.advance(2999); const at2999 = [...order]
  await h.advance(1); (await py).release()
  out.A4 = { before, at2999, after: order, snapshotAccountCooldownGone: h.q.snapshot().accountCooldown }
}

// A5 529 without effectiveModel -> request scope (no shared cooldown)
console.error("start A5")
{
  const h = harness({ concurrency: 5, maxRetries: 0 }, 0.5)
  const r = await h.q.dispatch(() => Promise.resolve(new Response('x', { status: 529 })), { method: 'POST', url: URL_, retryable: 'capacity' })
  const ra = r.response.headers.get('retry-after'); r.release()
  out.A5 = { retryAfter: ra, snapshot: h.q.snapshot() }
}

// A6 retry: 429 retry-after 3 then 200 (maxRetries 1); 529 x3 with maxRetries 2; 500 not retried for capacity; 503 retried for retryable:true
console.error("start A6")
{
  const res: any = {}
  for (const [name, statuses, opts, retryable] of [
    ['429-then-200', [429, 200], { maxRetries: 1 }, 'capacity'],
    ['529x3-max2', [529, 529, 529], { maxRetries: 2 }, 'capacity'],
    ['529x2-max0', [529, 529], { maxRetries: 0 }, 'capacity'],
    ['500-capacity', [500, 200], { maxRetries: 2 }, 'capacity'],
    ['503-true', [503, 200], { maxRetries: 2 }, true],
    ['408-true', [408, 200], { maxRetries: 2 }, true],
    ['502-true', [502, 200], { maxRetries: 2 }, true],
    ['429-none', [429, 200], { maxRetries: 2 }, undefined],
  ] as const) {
    const h = harness(opts, 0.5)
    let calls = 0
    const p = h.q.dispatch(() => { const s = (statuses as number[])[calls++] ?? 200; return Promise.resolve(new Response('b', { status: s })) }, { method: 'POST', url: URL_, retryable: retryable as any, effectiveModel: 'm' })
    let settled: any
    p.then(v => settled = v, e => settled = e)
    for (let i = 0; i < 10 && settled === undefined; i++) await h.advance(5000)
    const r = settled
    res[name] = { calls, status: r.response?.status ?? r.status, retryAfter: r.response?.headers.get('retry-after') ?? null, virtualMs: h.getNow() - 1000, warns: h.warns }
    r.release?.()
  }
  out.A6 = res
}

// A7 backoff jitter formula: random pinned; delay = floor(min(base*2^n, max, remaining) * random)
console.error("start A7")
{
  const res: any = {}
  for (const random of [0, 0.25, 0.5, 0.75, 0.9995, 1]) {
    const h = harness({ maxRetries: 2, baseDelayMs: 2000, maxDelayMs: 60000 }, random)
    let calls = 0
    const p = h.q.dispatch(() => { calls++; return Promise.resolve(new Response('b', { status: calls <= 2 ? 529 : 200 })) }, { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'm' })
    let settled: any; p.then(v => settled = v, e => settled = e)
    for (let i = 0; i < 200 && settled === undefined; i++) await h.advance(250)
    res[String(random)] = { calls, retryDelays: h.events.filter(e => e.event === 'retry' && e.decision === 'retry').map(e => e.delayMs) }
    settled?.release?.()
  }
  out.A7 = res
}

// A8 terminal capacity retry-after synthesis (no upstream header), maxRetries 0
console.error("start A8")
{
  const res: any = {}
  for (const random of [0, 0.0004, 0.0005, 0.25, 0.5, 0.5005, 0.75, 0.9995]) {
    for (const status of [429, 529]) {
      const h = harness({ maxRetries: 0 }, random)
      const r = await h.q.dispatch(() => Promise.resolve(new Response('b', { status })), { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'm' })
      res[`${status}@${random}`] = r.response.headers.get('retry-after'); r.release()
    }
  }
  // with upstream header the source header is kept verbatim
  for (const v of ['7', '2.5', 'Fri, 18 Dec 2026 00:00:10 GMT', 'soon', '-1']) {
    const h = harness({ maxRetries: 0 }, 0.5)
    const r = await h.q.dispatch(() => Promise.resolve(new Response('b', { status: 429, headers: { 'retry-after': v } })), { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'm' })
    res[`429 hdr ${v}`] = r.response.headers.get('retry-after'); r.release()
  }
  out.A8 = res
}

// A9 parseRetryAfterMs grammar
console.error("start A9")
{
  const now = Date.parse('Fri, 18 Dec 2026 00:00:00 GMT')
  const res: any = {}
  for (const v of ['0', '3', '2.5', '0.0001', ' 3', '3 ', '1e3', '-1', '+3', 'Infinity', '', 'Fri, 18 Dec 2026 00:00:10 GMT', 'Fri, 18 Dec 2026 00:00:10 UTC', 'Thu, 17 Dec 2026 00:00:10 GMT', 'friday'])
    res[JSON.stringify(v)] = parseRetryAfterMs(new Headers(v === '' ? {} : { 'retry-after': v }), now) ?? null
  res['date-header-ref'] = parseRetryAfterMs(new Headers({ 'retry-after': 'Fri, 18 Dec 2026 00:00:10 GMT', 'date': 'Fri, 18 Dec 2026 00:00:04 GMT' }), now)
  out.A9 = res
}

// A10 server retry-after exceeds remaining budget: stop instead of firing early
console.error("start A10")
{
  const h = harness({ maxRetries: 2, recoveryBudgetMs: 10000 }, 0.5)
  let calls = 0
  const r = await h.q.dispatch(() => { calls++; return Promise.resolve(new Response('b', { status: 429, headers: { 'retry-after': '10' } })) }, { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'm' })
  out.A10 = { calls, status: r.response.status, retryAfter: r.response.headers.get('retry-after'), events: h.events }
  r.release()
}

// A11 connection refused retry (allowlist) vs timeout and generic TypeError
console.error("start A11")
{
  const res: any = {}
  for (const [name, mk] of [
    ['ECONNREFUSED', () => Object.assign(new TypeError('fetch failed'), { cause: Object.assign(new Error('refused'), { code: 'ECONNREFUSED' }) })],
    ['BunConnectionRefused', () => Object.assign(new Error('Unable to connect'), { code: 'ConnectionRefused' })],
    ['ENOTFOUND', () => Object.assign(new Error('dns'), { code: 'ENOTFOUND' })],
    ['ECONNRESET', () => Object.assign(new Error('reset'), { code: 'ECONNRESET' })],
    ['TimeoutError', () => new DOMException('t', 'TimeoutError')],
    ['generic', () => new TypeError('fetch failed')],
  ] as const) {
    for (const maxRetries of [0, 1]) {
      const h = harness({ maxRetries }, 0.5)
      let calls = 0
      const p = h.q.dispatch(() => { calls++; return calls === 1 ? Promise.reject((mk as any)()) : ok() }, { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'm' })
      let settled: any; p.then(v => settled = { ok: v }, e => settled = { err: e })
      for (let i = 0; i < 10 && settled === undefined; i++) await h.advance(1000)
      res[`${name}/max${maxRetries}`] = { calls, outcome: settled.ok ? settled.ok.response.status : `${settled.err?.name}:${settled.err?.code ?? settled.err?.cause?.code ?? ''}` }
      settled.ok?.release()
    }
  }
  out.A11 = res
}

// A12 recovery budget expiry while waiting for a model cooldown -> local capacity error (status/retry-after)
console.error("start A12")
{
  const h = harness({ concurrency: 1, maxRetries: 2, recoveryBudgetMs: 5000 }, 0.5)
  const r = await h.q.dispatch(() => Promise.resolve(new Response('b', { status: 529, headers: { 'retry-after': '30' } })), { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'X' })
  r.release()
  let err: any
  try { await h.q.dispatch(ok, { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'X' }) } catch (e) { err = e }
  out.A12 = { name: err?.name, status: err?.status, body: err?.body, retryAfter: err?.headers?.['retry-after'] ?? (err?.headers?.get?.('retry-after')) ?? null }
}

// A13 abort while queued removes the waiter
console.error("start A13")
{
  const h = harness({ concurrency: 1 })
  const held = await h.q.dispatch(ok, { method: 'POST', url: URL_, effectiveModel: 'm' })
  const ac = new AbortController()
  const p = h.q.dispatch(ok, { method: 'POST', url: URL_, effectiveModel: 'm' }, ac.signal)
  let calls = 0
  const p2 = h.q.dispatch(() => { calls++; return ok() }, { method: 'POST', url: URL_, effectiveModel: 'm' })
  await flush()
  const pendingBefore = h.q.snapshot().pending
  ac.abort(); let err: any; try { await p } catch (e) { err = e }
  const pendingAfter = h.q.snapshot().pending
  held.release(); (await p2).release()
  out.A13 = { pendingBefore, pendingAfter, abortName: err?.name, secondGranted: calls }
}

console.log(JSON.stringify(out, null, 1))
