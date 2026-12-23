// p14: (a) one upstream deadline shared by source attempts and fallback (virtual clock), (b) checkResponsesFallbackTarget table.
let vnow = 1_000
const timers: { id: number, at: number, cb: () => void }[] = []; let tid = 1
performance.now = () => vnow; Date.now = () => Date.parse('2026-12-19T00:00:00Z') + vnow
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
const { checkResponsesFallbackTarget } = await import('file:///Q:/repos/ghc-proxy/src/routes/responses/fallback-eligibility.ts')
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
const hang = (sig?: AbortSignal) => new Promise<Response>((_, rej) => sig?.addEventListener('abort', () => rej(sig.reason)))
const out: any = {}
authStore.upstreamTimeoutSeconds = 3
configureUpstreamRequestQueue({ maxRetries: 1, recoveryBudgetMs: 60000 })
getCachedConfig().overloadFallbacks = { 'gpt-4.1': 'gpt-4.1-mini' }
calls = []; handlers = [() => new Response('', { status: 529 }), () => new Response('', { status: 529 }), hang]
const p = app.handle(new Request('http://localhost/v1/chat/completions', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ model: 'gpt-4.1', messages: [{ role: 'user', content: 'x' }] }) }))
let res: any; p.then(v => res = v, e => res = e)
for (let i = 0; i < 100 && res === undefined; i++) await advance(250)
out.sharedDeadline = { status: res.status, body: await res.text(), at: vnow, calls }
// (b)
const full = { tool_calls: true, parallel_tool_calls: true, streaming: true, vision: true, reasoning_effort: ['low'], structured_outputs: true }
const t = (id: string, supports: any, eps: string[]) => ({ id, name: id, supported_endpoints: eps, capabilities: { supports, limits: {} } })
const targets: any = { responsesFull: t('r', full, ['/responses']), chatOnly: t('c', full, ['/chat/completions']), responsesNoStructured: t('r2', { ...full, structured_outputs: false }, ['/responses']), responsesNoTools: t('r3', { ...full, tool_calls: false }, ['/responses']), responsesNoVision: t('r4', { ...full, vision: false }, ['/responses']), responsesNoEffort: t('r5', { ...full, reasoning_effort: [] }, ['/responses']) }
const payloads: any = { plain: { model: 's', input: 'hi' }, tools: { model: 's', input: 'hi', tools: [{ type: 'function', name: 'f' }] }, vision: { model: 's', input: [{ role: 'user', content: [{ type: 'input_image', image_url: 'data:,' }] }] }, effort: { model: 's', input: 'x', reasoning: { effort: 'low' } }, effortNone: { model: 's', input: 'x', reasoning: { effort: 'none' } }, jsonSchema: { model: 's', input: 'x', text: { format: { type: 'json_schema' } } }, jsonObject: { model: 's', input: 'x', text: { format: { type: 'json_object' } } } }
out.responsesEligibility = {}
for (const [pn, pl] of Object.entries(payloads)) { out.responsesEligibility[pn] = {}; for (const [tn, tg] of Object.entries(targets)) { const r: any = checkResponsesFallbackTarget(pl as any, tg as any); out.responsesEligibility[pn][tn] = r.ok ? 'ok' : r.reason } }
globalThis.fetch = realFetch
console.log(JSON.stringify(out, null, 1)); process.exit(0)
