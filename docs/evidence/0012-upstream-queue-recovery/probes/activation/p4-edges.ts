// p4: route-level edges. Real short timers (probe only). fetch stubbed, loopback/copilot hosts only.
Math.random = () => 0.5
const realFetch = globalThis.fetch
const { createServer } = await import('file:///Q:/repos/ghc-proxy/src/server.ts')
const { configureUpstreamRequestQueue, getUpstreamRequestQueueSnapshot } = await import('file:///Q:/repos/ghc-proxy/src/clients/factory.ts')
const { authStore, modelCache, rateLimiter } = await import('file:///Q:/repos/ghc-proxy/src/state/index.ts')
const { getCachedConfig } = await import('file:///Q:/repos/ghc-proxy/src/lib/config.ts')
const consola = (await import('file:///Q:/repos/ghc-proxy/node_modules/consola/dist/index.mjs')).default
consola.level = -999
authStore.copilotToken = 'probe-dummy'; authStore.copilotTokenExpiresAt = Date.now() + 3600_000
authStore.accountType = 'individual'; authStore.upstream = 'github'
modelCache.cacheModels({ object: 'list', data: [
  { id: 'gpt-4.1', name: 'a', supported_endpoints: ['/chat/completions'], capabilities: { supports: { streaming: true }, limits: {} } },
  { id: 'gpt-4.1-mini', name: 'b', supported_endpoints: ['/chat/completions'], capabilities: { supports: { streaming: true }, limits: {} } },
  { id: 'claude-opus-5.5', vendor: 'Anthropic', name: 'o', supported_endpoints: ['/v1/messages'], capabilities: { supports: { streaming: true }, limits: {} } },
] })
let calls: string[] = []
let handlers: Array<(sig?: AbortSignal) => Response | Promise<Response>> = []
const aborts: string[] = []
globalThis.fetch = (async (input: any, init: any) => {
  const req = new Request(input, init); const u = new URL(req.url)
  if (!u.hostname.endsWith('githubcopilot.com')) throw new Error('egress blocked')
  const body = await req.text(); const model = JSON.parse(body).model; calls.push(`${u.pathname}#${model}`)
  init?.signal?.addEventListener('abort', () => aborts.push(`${model}:${init.signal.reason?.name ?? 'bare'}`))
  const h = handlers.shift(); if (!h) throw new Error('unexpected upstream call'); return h(init?.signal)
}) as any
const app = createServer({ logRequests: false })
const chat = (model = 'gpt-4.1', extra: any = {}) => JSON.stringify({ model, messages: [{ role: 'user', content: 'hi' }], ...extra })
async function send(path: string, body: string, signal?: AbortSignal) {
  const res = await app.handle(new Request('http://localhost' + path, { method: 'POST', headers: { 'content-type': 'application/json' }, body, signal }))
  let text = ''
  try { text = await res.text() } catch (e: any) { text = `<read error ${e?.name}>` }
  return { status: res.status, retryAfter: res.headers.get('retry-after'), body: text.slice(0, 400) }
}
const sse = (chunks: string[], gapMs: number) => (sig?: AbortSignal) => new Response(new ReadableStream({
  async start(c) { for (const ch of chunks) { if (sig?.aborted) { c.error(sig.reason); return } c.enqueue(new TextEncoder().encode(ch)); await new Promise(r => setTimeout(r, gapMs)) } c.close() },
}), { status: 200, headers: { 'content-type': 'text/event-stream' } })
const hang = (sig?: AbortSignal) => new Promise<Response>((_, rej) => sig?.addEventListener('abort', () => rej(sig.reason)))
const out: any = {}

// E1 queue full at route level (concurrency 1, depth 1)
configureUpstreamRequestQueue({ concurrency: 1, maxQueueDepth: 1, maxRetries: 0 } as any)
calls = []; handlers = [hang, () => new Response('{}', { status: 200 })]
const ac1 = new AbortController(), ac2 = new AbortController()
const p1 = send('/v1/chat/completions', chat(), ac1.signal)
await new Promise(r => setTimeout(r, 30))
const p2 = send('/v1/chat/completions', chat(), ac2.signal)
await new Promise(r => setTimeout(r, 30))
out.E1 = { snapshot: getUpstreamRequestQueueSnapshot(), chat: await send('/v1/chat/completions', chat()), msgs: await send('/v1/messages', JSON.stringify({ model: 'claude-opus-5.5', max_tokens: 8, messages: [{ role: 'user', content: 'x' }] })) }
ac2.abort(); ac1.abort()
out.E1.abortedHolder = await p1; out.E1.abortedWaiter = await p2; out.E1.aborts = [...aborts]
await new Promise(r => setTimeout(r, 30))
out.E1.snapshotAfterAbort = getUpstreamRequestQueueSnapshot()
configureUpstreamRequestQueue({ concurrency: 10, maxQueueDepth: 1000 } as any)

// E2 fallback target cooled -> source error
configureUpstreamRequestQueue({ maxRetries: 0 })
getCachedConfig().overloadFallbacks = { 'gpt-4.1-mini': 'gpt-4.1', 'gpt-4.1': 'gpt-4.1-mini' }
// cool gpt-4.1-mini first (its fallback gpt-4.1 will be called once and succeed)
calls = []; handlers = [() => new Response('', { status: 529, headers: { 'retry-after': '30' } }), () => new Response(JSON.stringify({ id: 'x', object: 'chat.completion', model: 'gpt-4.1', choices: [] }), { status: 200, headers: { 'content-type': 'application/json' } })]
out.E2 = { coolMini: { ...(await send('/v1/chat/completions', chat('gpt-4.1-mini'))), upstream: [...calls] } }
calls = []; handlers = [() => new Response('{"error":{"message":"src"}}', { status: 529 })]
out.E2.sourceThenCooledTarget = { ...(await send('/v1/chat/completions', chat('gpt-4.1'))), upstream: [...calls] }
getCachedConfig().overloadFallbacks = undefined

// E3 guard order vs body parse/validation
authStore.rateLimitSeconds = 30; authStore.rateLimitWait = false; rateLimiter.reset()
calls = []; handlers = []
out.E3 = {
  malformedFirst: await send('/v1/chat/completions', '{bad'),
  validAfterMalformed: await send('/v1/chat/completions', chat('unknown-model', { messages: 'not-an-array' })),
  thirdAnything: await send('/v1/chat/completions', '{bad'),
}
authStore.rateLimitSeconds = undefined; rateLimiter.reset()
// manual approval vs malformed
authStore.manualApprove = true
let prompts = 0
;(consola as any).prompt = async () => { prompts++; return false }
out.E3.manualMalformed = await send('/v1/chat/completions', '{bad'); out.E3.promptsAfterMalformed = prompts
out.E3.manualInvalid = await send('/v1/chat/completions', JSON.stringify({ model: 1 })); out.E3.promptsAfterInvalid = prompts
authStore.manualApprove = false

// E4 rate-limit wait mode timing (2 s interval, three requests)
authStore.rateLimitSeconds = 1; authStore.rateLimitWait = true; rateLimiter.reset()
const t0 = performance.now(); const stamps: number[] = []
const ok = () => new Response(JSON.stringify({ id: 'x', object: 'chat.completion', model: 'gpt-4.1', choices: [] }), { status: 200, headers: { 'content-type': 'application/json' } })
calls = []; handlers = [ok, ok, ok]
await Promise.all([0, 1, 2].map(async () => { const r = await send('/v1/chat/completions', chat()); stamps.push(Math.round((performance.now() - t0) / 100) * 100); return r }))
out.E4 = { stampsMsRounded: stamps.sort((a, b) => a - b), upstream: calls.length }
authStore.rateLimitSeconds = undefined; authStore.rateLimitWait = false; rateLimiter.reset()

// E5 upstream timeout (1 s): while queued, before headers, mid-stream
authStore.upstreamTimeoutSeconds = 1
configureUpstreamRequestQueue({ concurrency: 1, maxRetries: 0 } as any)
calls = []; aborts.length = 0
handlers = [sse(['data: {"id":"a","object":"chat.completion.chunk","model":"gpt-4.1","choices":[{"index":0,"delta":{"content":"1"}}]}\n\n', 'data: {"id":"a","object":"chat.completion.chunk","model":"gpt-4.1","choices":[{"index":0,"delta":{"content":"2"}}]}\n\n', 'data: {"id":"a","object":"chat.completion.chunk","model":"gpt-4.1","choices":[{"index":0,"delta":{"content":"3"}}]}\n\n', 'data: [DONE]\n\n'], 600)]
const streaming = send('/v1/chat/completions', chat('gpt-4.1', { stream: true }))
await new Promise(r => setTimeout(r, 50))
const queued = send('/v1/chat/completions', chat())
const [s1, q1] = await Promise.all([streaming, queued])
out.E5 = { midStream: s1, whileQueued: q1, upstream: [...calls], aborts: [...aborts] }
calls = []; aborts.length = 0; handlers = [hang]
out.E5.beforeHeaders = await send('/v1/messages', JSON.stringify({ model: 'claude-opus-5.5', max_tokens: 8, messages: [{ role: 'user', content: 'x' }] }))
out.E5.beforeHeadersAborts = [...aborts]
authStore.upstreamTimeoutSeconds = 0
calls = []; handlers = [ok]
out.E5.zeroDisables = await send('/v1/chat/completions', chat())
authStore.upstreamTimeoutSeconds = undefined
configureUpstreamRequestQueue({ concurrency: 10 } as any)

// E6 client abort before headers: upstream signal reason, response
calls = []; aborts.length = 0; handlers = [hang]
const ac = new AbortController(); setTimeout(() => ac.abort(), 100)
let e6: any
try { e6 = await send('/v1/chat/completions', chat(), ac.signal) } catch (e: any) { e6 = { thrown: e?.name } }
out.E6 = { result: e6, aborts: [...aborts], snapshot: getUpstreamRequestQueueSnapshot() }

globalThis.fetch = realFetch
console.log(JSON.stringify(out, null, 1))
process.exit(0)
