// p8: (a) --idle-timeout on a real loopback listener, (b) 401 refresh vs retry counter, (c) rate-limit slot consumed by a schema-invalid request.
Math.random = () => 0.5
const realFetch = globalThis.fetch
const { createServer } = await import('file:///Q:/repos/ghc-proxy/src/server.ts')
const { listenRuntimeServer } = await import('file:///Q:/repos/ghc-proxy/src/lib/server-runtime.ts')
const { configureUpstreamRequestQueue } = await import('file:///Q:/repos/ghc-proxy/src/clients/factory.ts')
const { authStore, modelCache, rateLimiter } = await import('file:///Q:/repos/ghc-proxy/src/state/index.ts')
const consola = (await import('file:///Q:/repos/ghc-proxy/node_modules/consola/dist/index.mjs')).default
consola.level = -999
authStore.copilotToken = 'probe-dummy'; authStore.copilotTokenExpiresAt = Date.now() + 3600_000
authStore.accountType = 'individual'; authStore.upstream = 'github'; authStore.githubToken = 'probe-gh-dummy'
modelCache.cacheModels({ object: 'list', data: [ { id: 'gpt-4.1', name: 'a', supported_endpoints: ['/chat/completions'], capabilities: { supports: { streaming: true }, limits: {} } } ] })
let calls: string[] = []; let handlers: any[] = []
const copilotFetch = (async (input: any, init: any) => {
  const req = new Request(input, init); const u = new URL(req.url)
  if (u.hostname === '127.0.0.1') return realFetch(input, init)
  if (!u.hostname.endsWith('githubcopilot.com') && u.hostname !== 'api.github.com') throw new Error('egress blocked ' + u.hostname)
  calls.push(`${req.method} ${u.hostname}${u.pathname}`)
  const h = handlers.shift(); if (!h) throw new Error('unexpected upstream call ' + u.pathname); return h(init?.signal)
}) as any
globalThis.fetch = copilotFetch
const out: any = {}
const okChat = () => new Response(JSON.stringify({ id: 'x', object: 'chat.completion', model: 'gpt-4.1', choices: [] }), { status: 200, headers: { 'content-type': 'application/json' } })
const hang = (sig?: AbortSignal) => new Promise<Response>((_, rej) => sig?.addEventListener('abort', () => rej(sig.reason)))

// (b) 401 then 429 then 200 with maxRetries 1: does 401 consume the retry?
{
  const app = createServer({ logRequests: false })
  configureUpstreamRequestQueue({ maxRetries: 1 })
  const tokenResp = () => new Response(JSON.stringify({ token: 'probe-refreshed', expires_at: Math.floor(Date.now() / 1000) + 3600, refresh_in: 1500, endpoints: { api: 'https://api.githubcopilot.com' } }), { status: 200, headers: { 'content-type': 'application/json' } })
  calls = []; handlers = [() => new Response('', { status: 401 }), tokenResp, () => new Response('', { status: 429, headers: { 'retry-after': '0' } }), okChat]
  const res = await app.handle(new Request('http://localhost/v1/chat/completions', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ model: 'gpt-4.1', messages: [{ role: 'user', content: 'x' }] }) }))
  out.b401then429 = { status: res.status, body: (await res.text()).slice(0, 200), calls: [...calls], leftover: handlers.length }
  await new Promise(r => setTimeout(r, 10))
  calls = []; handlers = [() => new Response('', { status: 429, headers: { 'retry-after': '0' } }), () => new Response('', { status: 401 }), tokenResp, okChat]
  const res2 = await app.handle(new Request('http://localhost/v1/chat/completions', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ model: 'gpt-4.1', messages: [{ role: 'user', content: 'y' }] }) }))
  out.b429then401 = { status: res2.status, body: (await res2.text()).slice(0, 200), calls: [...calls], leftover: handlers.length }
}

// (c) schema-invalid request consumes the rate-limit slot
{
  const app = createServer({ logRequests: false })
  authStore.rateLimitSeconds = 30; authStore.rateLimitWait = false; rateLimiter.reset()
  calls = []; handlers = []
  const a = await app.handle(new Request('http://localhost/v1/chat/completions', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ model: 1 }) }))
  const b = await app.handle(new Request('http://localhost/v1/chat/completions', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ model: 'gpt-4.1', messages: [{ role: 'user', content: 'x' }] }) }))
  const c = await app.handle(new Request('http://localhost/unknown/path', { method: 'POST' }))
  const d = await app.handle(new Request('http://localhost/v1/chat/completions', { method: 'GET' }))
  out.cGuardOrder = { invalidFirst: a.status, validSecond: b.status, validSecondBody: await b.text(), unknownPath: c.status, wrongMethod: d.status, upstream: calls.length }
  authStore.rateLimitSeconds = undefined; rateLimiter.reset()
}

// (a) idle timeout 2 s on a real loopback listener: pending /v1/models vs pending /v1/chat/completions
{
  authStore.upstreamTimeoutSeconds = 0
  // embeddings route does not call disableIdleTimeout (route grep); chat does
  const app = createServer({ logRequests: false, idleTimeout: 2 })
  const listener = await listenRuntimeServer(app, { port: 0, hostname: '127.0.0.1' })
  const base = `http://127.0.0.1:${listener.port}`
  const t0 = performance.now()
  const timed = async (label: string, p: Promise<Response>) => { try { const r = await p; const t = await r.text(); return { label, status: r.status, ms: Math.round(performance.now() - t0), body: t.slice(0, 120) } } catch (e: any) { return { label, error: `${e?.name}:${e?.code ?? e?.message}`, ms: Math.round(performance.now() - t0) } } }
  calls = []; handlers = [hang, hang]
  const ac = new AbortController(); setTimeout(() => ac.abort(), 20000)
  const [embeddings, chat] = await Promise.all([
    timed('embeddings', realFetch(`${base}/v1/embeddings`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ model: 'gpt-4.1', input: 'x' }), signal: ac.signal })),
    timed('chat', realFetch(`${base}/v1/chat/completions`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ model: 'gpt-4.1', messages: [{ role: 'user', content: 'x' }] }), signal: ac.signal })),
  ])
  out.aIdle = { embeddings, chat, upstream: [...calls] }
  await listener.close(true)
}
globalThis.fetch = realFetch
console.log(JSON.stringify(out, null, 1))
process.exit(0)
