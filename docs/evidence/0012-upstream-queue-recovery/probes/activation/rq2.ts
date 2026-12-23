globalThis.fetch = (async () => { throw new Error('no fetch') }) as any
const { UpstreamRequestQueue } = await import('file:///Q:/repos/ghc-proxy/src/clients/upstream-queue.ts')
const out: any = {}
for (const r of [0.0004, 0.5, 0.9995]) {
  let now = 1000; const timers: any[] = []; let id = 1
  const q = new UpstreamRequestQueue({}, { now: () => now, wallNow: () => now, random: () => r, logger: { warn() {}, info() {} },
    setTimeout: ((cb: any, ms: number) => { timers.push({ id: id++, at: now + ms, cb }); return id - 1 }) as any,
    clearTimeout: ((x: number) => { const i = timers.findIndex(t => t.id === x); if (i >= 0) timers.splice(i, 1) }) as any })
  const p = q.dispatch(() => Promise.resolve(new Response('', { status: 529 })), { method: 'POST', url: 'https://api.githubcopilot.com/v1/messages', retryable: 'capacity', effectiveModel: 'm' })
  for (let k = 0; k < 10; k++) { for (let i = 0; i < 40; i++) await Promise.resolve(); timers.sort((a, b) => a.at - b.at); const t = timers.shift(); if (t) { now = t.at; t.cb() } }
  const res = await p; out[String(r)] = res.response.headers.get('retry-after'); res.release()
}
console.log(JSON.stringify({ defaultPolicyTerminalRetryAfter: out }))
process.exit(0)
