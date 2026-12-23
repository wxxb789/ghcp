// p7: upstream timeout while queued; mid-stream timeout on native Messages; cooled source without fallback waits for cooldown.
Math.random = () => 0.5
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
let calls: string[] = []; let handlers: any[] = []
globalThis.fetch = (async (input: any, init: any) => {
  const req = new Request(input, init); const u = new URL(req.url)
  if (!u.hostname.endsWith('githubcopilot.com')) throw new Error('egress blocked')
  calls.push(`${u.pathname}@${Math.round(performance.now() - T0)}`)
  const h = handlers.shift(); if (!h) throw new Error('unexpected upstream call'); return h(init?.signal)
}) as any
let T0 = performance.now()
const app = createServer({ logRequests: false })
async function send(path: string, body: any) {
  const res = await app.handle(new Request('http://localhost' + path, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body) }))
  let text = ''; try { text = await res.text() } catch (e: any) { text = `<read error ${e?.name}>` }
  return { status: res.status, at: Math.round(performance.now() - T0), retryAfter: res.headers.get('retry-after'), body: text.slice(0, 500) }
}
const hang = (sig?: AbortSignal) => new Promise<Response>((_, rej) => sig?.addEventListener('abort', () => rej(sig.reason)))
const out: any = {}
// T1: holder with timeout disabled hangs; waiter with timeout 1 s is queued and times out without any upstream call
configureUpstreamRequestQueue({ concurrency: 1, maxRetries: 0 })
authStore.upstreamTimeoutSeconds = 0
let releaseHolder: () => void = () => {}
handlers = [(sig?: AbortSignal) => new Promise<Response>((res) => { releaseHolder = () => res(new Response(JSON.stringify({ id: 'x', object: 'chat.completion', model: 'gpt-4.1', choices: [] }), { status: 200, headers: { 'content-type': 'application/json' } })) })]
T0 = performance.now(); calls = []
const holder = send('/v1/chat/completions', { model: 'gpt-4.1', messages: [{ role: 'user', content: 'h' }] })
await new Promise(r => setTimeout(r, 30))
authStore.upstreamTimeoutSeconds = 1
const waiter = await send('/v1/messages', { model: 'claude-opus-5.5', max_tokens: 8, messages: [{ role: 'user', content: 'w' }] })
const snapAfterWaiter = getUpstreamRequestQueueSnapshot()
releaseHolder()
out.T1 = { waiter, upstreamCallsDuringWait: [...calls], snapAfterWaiter, holder: await holder }
// T2: mid-stream timeout on native Messages stream
configureUpstreamRequestQueue({ concurrency: 10 })
authStore.upstreamTimeoutSeconds = 1
handlers = [(sig?: AbortSignal) => new Response(new ReadableStream({ async start(c) {
  c.enqueue(new TextEncoder().encode('event: message_start\ndata: {"type":"message_start","message":{"id":"m","type":"message","role":"assistant","model":"claude-opus-5.5","content":[],"usage":{"input_tokens":1,"output_tokens":0}}}\n\n'))
  sig?.addEventListener('abort', () => c.error(sig.reason))
} }), { status: 200, headers: { 'content-type': 'text/event-stream' } })]
T0 = performance.now(); calls = []
out.T2 = await send('/v1/messages', { model: 'claude-opus-5.5', max_tokens: 8, stream: true, messages: [{ role: 'user', content: 'x' }] })
// T3: cooled source (retry-after 2) without fallback waits, then dispatches once
authStore.upstreamTimeoutSeconds = undefined
configureUpstreamRequestQueue({ maxRetries: 0 })
getCachedConfig().overloadFallbacks = undefined
T0 = performance.now(); calls = []
handlers = [() => new Response('', { status: 529, headers: { 'retry-after': '2' } }), () => new Response(JSON.stringify({ id: 'x', object: 'chat.completion', model: 'gpt-4.1', choices: [] }), { status: 200, headers: { 'content-type': 'application/json' } })]
const first = await send('/v1/chat/completions', { model: 'gpt-4.1', messages: [{ role: 'user', content: 'a' }] })
const second = await send('/v1/chat/completions', { model: 'gpt-4.1', messages: [{ role: 'user', content: 'b' }] })
out.T3 = { first, second, calls: [...calls] }
globalThis.fetch = realFetch
console.log(JSON.stringify(out, null, 1))
process.exit(0)
