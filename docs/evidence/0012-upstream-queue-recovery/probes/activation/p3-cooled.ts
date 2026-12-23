// p3: route-level local cooldown without fallback; Math.random pinned BEFORE the queue exists.
const PIN = Number(process.argv[2] ?? '0.5')
Math.random = () => PIN
const realFetch = globalThis.fetch
const { createServer } = await import('file:///Q:/repos/ghc-proxy/src/server.ts')
const { configureUpstreamRequestQueue, getUpstreamRequestQueueSnapshot } = await import('file:///Q:/repos/ghc-proxy/src/clients/factory.ts')
const { authStore, modelCache } = await import('file:///Q:/repos/ghc-proxy/src/state/index.ts')
const { getCachedConfig } = await import('file:///Q:/repos/ghc-proxy/src/lib/config.ts')
const consola = (await import('file:///Q:/repos/ghc-proxy/node_modules/consola/dist/index.mjs')).default
consola.level = -999
authStore.copilotToken = 'probe-dummy'; authStore.copilotTokenExpiresAt = Date.now() + 3600_000
authStore.accountType = 'individual'; authStore.upstream = 'github'
modelCache.cacheModels({ object: 'list', data: [
  { id: 'gpt-4.1', name: 'a', supported_endpoints: ['/chat/completions'], capabilities: { supports: { streaming: true }, limits: {} } },
  { id: 'claude-opus-5.5', vendor: 'Anthropic', name: 'o', supported_endpoints: ['/v1/messages'], capabilities: { supports: { streaming: true }, limits: {} } },
] })
let calls: string[] = []
let script: Array<() => Response> = []
globalThis.fetch = (async (input: any, init: any) => {
  const req = new Request(input, init); const u = new URL(req.url)
  if (!u.hostname.endsWith('githubcopilot.com')) throw new Error('egress blocked')
  const body = await req.text(); calls.push(`${u.pathname}#${JSON.parse(body).model}`)
  const s = script.shift(); if (!s) throw new Error('unexpected upstream call'); return s()
}) as any
const app = createServer({ logRequests: false })
async function run(path: string, model: string, steps: typeof script, timeoutMs = 3000) {
  calls = []; script = [...steps]
  const ac = new AbortController()
  const t = setTimeout(() => ac.abort(), timeoutMs)
  const body = path.includes('messages') ? { model, max_tokens: 8, messages: [{ role: 'user', content: 'hi' }] } : { model, messages: [{ role: 'user', content: 'hi' }] }
  let res: Response | undefined, aborted = false
  try { res = await app.handle(new Request('http://localhost' + path, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body), signal: ac.signal })) } catch (e: any) { aborted = e?.name }
  clearTimeout(t)
  const text = res ? await res.text().catch((e: any) => `<${e?.name}>`) : ''
  return { status: res?.status ?? null, aborted, retryAfter: res?.headers.get('retry-after') ?? null, body: text.slice(0, 300), upstream: calls, snapshot: getUpstreamRequestQueueSnapshot() }
}
const r = (s: number, h: Record<string, string> = {}) => () => new Response('', { status: s, headers: h })
const out: any = { pin: PIN }
configureUpstreamRequestQueue({ maxRetries: 0, recoveryBudgetMs: 60000 })
getCachedConfig().overloadFallbacks = undefined
out.synth429 = await run('/v1/chat/completions', 'gpt-4.1', [r(429)])
await new Promise(res => setTimeout(res, 2100))
out.synth529msgs = await run('/v1/messages', 'claude-opus-5.5', [r(529)])
await new Promise(res => setTimeout(res, 2100))
out.cool = await run('/v1/chat/completions', 'gpt-4.1', [r(529, { 'retry-after': '30' })])
out.whileCooled = await run('/v1/chat/completions', 'gpt-4.1', [r(200)], 1500)
out.otherModelWhileCooled = await run('/v1/messages', 'claude-opus-5.5', [() => new Response(JSON.stringify({ id: 'm', type: 'message', role: 'assistant', model: 'claude-opus-5.5', content: [], stop_reason: 'end_turn', usage: { input_tokens: 1, output_tokens: 1 } }), { status: 200, headers: { 'content-type': 'application/json' } })])
configureUpstreamRequestQueue({ recoveryBudgetMs: 5000 })
out.cooledBeyondBudget = await run('/v1/chat/completions', 'gpt-4.1', [r(200)])
globalThis.fetch = realFetch
console.log(JSON.stringify(out))
