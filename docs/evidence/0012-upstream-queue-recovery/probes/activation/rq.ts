// Review probe: queue-level jitter rows, QueueFull headers, retry-after synthesis. fetch stubbed to throw; no network.
globalThis.fetch = (async () => { throw new Error('rq: fetch must not be called') }) as any
const Q = await import('file:///Q:/repos/ghc-proxy/src/clients/upstream-queue.ts')
const { UpstreamRequestQueue } = Q
function mk(options: any, random: number) {
  let now = 1000; const timers: any[] = []; let id = 1; const warns: string[] = []
  const q = new UpstreamRequestQueue({ concurrency: 10, maxRetries: 1, baseDelayMs: 2000, maxDelayMs: 60000, maxQueueDepth: 1000, recoveryBudgetMs: 60000, ...options }, {
    now: () => now, wallNow: () => Date.parse('2026-12-19T00:00:00Z') + now, random: () => random,
    logger: { warn: (m: string) => warns.push(m), info: () => {} },
    setTimeout: ((cb: any, ms: number) => { const t = { id: id++, at: now + ms, cb }; timers.push(t); return t.id }) as any,
    clearTimeout: ((x: number) => { const i = timers.findIndex(t => t.id === x); if (i >= 0) timers.splice(i, 1) }) as any,
  })
  const flush = async () => { for (let i = 0; i < 40; i++) await Promise.resolve() }
  const advance = async (ms: number) => { const target = now + ms; for (;;) { timers.sort((a, b) => a.at - b.at); const t = timers[0]; if (!t || t.at > target) break; timers.shift(); now = t.at; t.cb(); await flush() } now = target; await flush() }
  return { q, advance, flush, warns, getNow: () => now }
}
const ctx = (m?: string) => ({ method: 'POST', url: 'https://api.githubcopilot.com/chat/completions', retryable: 'capacity' as const, effectiveModel: m })
const out: any = {}
// jitter rows: terminal capacity with maxRetries 0, no header
out.jitter = {}
for (const r of [0, 0.0004, 0.0005, 0.25, 0.5, 0.5001, 0.75, 0.9995, 1, 1.5, -1]) {
  const h = mk({ maxRetries: 0 }, r)
  const res = await h.q.dispatch(() => Promise.resolve(new Response('', { status: 529 })), ctx('m'))
  out.jitter[String(r)] = res.response.headers.get('retry-after'); res.release()
}
// second-retry jitter: maxRetries 1, 429 twice, record warn delay and terminal header
out.secondRetry = {}
for (const r of [0.25, 0.5, 0.9995]) {
  const h = mk({ maxRetries: 1 }, r)
  const p = h.q.dispatch(() => Promise.resolve(new Response('', { status: 429 })), ctx('m'))
  await h.flush(); await h.advance(10000)
  const res = await p
  out.secondRetry[String(r)] = { warns: h.warns, retryAfter: res.response.headers.get('retry-after'), t: h.getNow() }
  res.release()
}
// QueueFull headers
{
  const h = mk({ concurrency: 1, maxQueueDepth: 1 }, 0.5)
  const a = await h.q.dispatch(() => Promise.resolve(new Response('ok')), ctx('m'))
  const b = h.q.dispatch(() => Promise.resolve(new Response('ok')), ctx('m'))
  await h.flush()
  try { await h.q.dispatch(() => Promise.resolve(new Response('ok')), ctx('m')); out.queueFull = 'no throw' }
  catch (e: any) {
    const hdrs: Record<string, string> = {}
    const hh = e.headers instanceof Headers ? e.headers : new Headers(e.headers ?? {})
    for (const [k, v] of hh) hdrs[k] = v
    out.queueFull = { name: e.name, status: e.status, body: e.body, headers: hdrs }
  }
  a.release(); (await b).release()
}
console.log(JSON.stringify(out))
process.exit(0)
