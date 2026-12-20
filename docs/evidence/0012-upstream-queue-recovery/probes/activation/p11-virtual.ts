// p11: (a) route-level determinism under a virtual clock installed BEFORE ghc-proxy import
// (performance.now, Date.now, setTimeout, clearTimeout, Math.random). (b) fallback fetch hanging past the budget.
let vnow = 1_000
const wall0 = Date.parse('2026-12-19T00:00:00Z')
const timers: { id: number, at: number, cb: () => void }[] = []
let tid = 1
const realSetTimeout = globalThis.setTimeout
performance.now = () => vnow
Date.now = () => wall0 + vnow
;(globalThis as any).setTimeout = (cb: () => void, ms = 0) => { const t = { id: tid++, at: vnow + Math.max(0, ms), cb }; timers.push(t); return t.id }
;(globalThis as any).clearTimeout = (id: number) => { const i = timers.findIndex(t => t.id === id); if (i >= 0) timers.splice(i, 1) }
Math.random = () => 0.5
const flush = async () => { for (let i = 0; i < 50; i++) await Promise.resolve() }
async function advance(ms: number) { const target = vnow + ms; for (;;) { timers.sort((a, b) => a.at - b.at); const t = timers[0]; if (!t || t.at > target) break; timers.shift(); vnow = t.at; t.cb(); await flush() } vnow = target; await flush() }
const realFetch = globalThis.fetch
const { createServer } = await import('file:///Q:/repos/ghc-proxy/src/server.ts')
const { configureUpstreamRequestQueue } = await import('file:///Q:/repos/ghc-proxy/src/clients/factory.ts')
const { authStore, modelCache } = await import('file:///Q:/repos/ghc-proxy/src/state/index.ts')
const { getCachedConfig } = await import('file:///Q:/repos/ghc-proxy/src/lib/config.ts')
const consola = (await import('file:///Q:/repos/ghc-proxy/node_modules/consola/dist/index.mjs')).default
consola.level = -999
authStore.copilotToken = 'probe-dummy'; authStore.copilotTokenExpiresAt = Date.now() + 3600_000
authStore.accountType = 'individual'; authStore.upstream = 'github'
modelCache.cacheModels({ object: 'list', data: [
  { id: 'gpt-4.1', name: 'a', supported_endpoints: ['/chat/completions'], capabilities: { supports: { streaming: true }, limits: {} } },
  { id: 'gpt-4.1-mini', name: 'b', supported_endpoints: ['/chat/completions'], capabilities: { supports: { streaming: true }, limits: {} } },
] })
let calls: string[] = []; let handlers: any[] = []
globalThis.fetch = (async (input: any, init: any) => {
  const req = new Request(input, init); const u = new URL(req.url)
  if (!u.hostname.endsWith('githubcopilot.com')) throw new Error('egress blocked')
  calls.push(`${JSON.parse(await req.text()).model}@${vnow}`)
  const h = handlers.shift(); if (!h) throw new Error('unexpected upstream call'); return h(init?.signal)
}) as any
const app = createServer({ logRequests: false })
async function send(model: string, budgetAdvanceMs: number) {
  const p = app.handle(new Request('http://localhost/v1/chat/completions', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ model, messages: [{ role: 'user', content: 'x' }] }) }))
  let res: any; p.then(v => res = v, e => res = e)
  for (let i = 0; i < 400 && res === undefined; i++) { await flush(); if (res === undefined) await advance(budgetAdvanceMs) }
  const body = res?.text ? await res.text() : String(res)
  return { status: res?.status, retryAfter: res?.headers?.get?.('retry-after') ?? null, body: body.slice(0, 200), at: vnow }
}
const hang = (sig?: AbortSignal) => new Promise<Response>((_, rej) => sig?.addEventListener('abort', () => rej(sig.reason)))
const out: any = {}
configureUpstreamRequestQueue({ maxRetries: 0, recoveryBudgetMs: 5000 })
getCachedConfig().overloadFallbacks = undefined
calls = []; handlers = [() => new Response('', { status: 529, headers: { 'retry-after': '30' } })]
out.cool = { ...(await send('gpt-4.1', 0)), calls: [...calls] }
await advance(1234)
calls = []; handlers = []
out.cooledBeyondBudget = { ...(await send('gpt-4.1', 100)), calls: [...calls] }
await advance(40_000)
// (b) fallback fetch hangs past budget
configureUpstreamRequestQueue({ maxRetries: 1, recoveryBudgetMs: 3000 })
getCachedConfig().overloadFallbacks = { 'gpt-4.1': 'gpt-4.1-mini' }
calls = []; handlers = [() => new Response('', { status: 529 }), () => new Response('', { status: 529 }), hang]
out.fallbackHangsPastBudget = { ...(await send('gpt-4.1', 250)), calls: [...calls] }
globalThis.fetch = realFetch
console.log(JSON.stringify(out))
process.exit(0)
