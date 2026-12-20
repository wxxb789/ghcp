// p10: after a fallback served a cooled source, is the source cooldown still honoured once fallbacks are removed?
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
  { id: 'gpt-4.1-mini', name: 'b', supported_endpoints: ['/chat/completions'], capabilities: { supports: { streaming: true }, limits: {} } },
] })
let calls: string[] = []; let handlers: any[] = []
globalThis.fetch = (async (input: any, init: any) => {
  const req = new Request(input, init); const u = new URL(req.url)
  if (!u.hostname.endsWith('githubcopilot.com')) throw new Error('egress blocked')
  calls.push(JSON.parse(await req.text()).model)
  const h = handlers.shift(); if (!h) throw new Error('unexpected upstream call'); return h()
}) as any
const app = createServer({ logRequests: false })
const ok = (m: string) => () => new Response(JSON.stringify({ id: 'x', object: 'chat.completion', model: m, choices: [] }), { status: 200, headers: { 'content-type': 'application/json' } })
async function send(model: string, ms = 1500) {
  const ac = new AbortController(); const t = setTimeout(() => ac.abort(), ms)
  const res = await app.handle(new Request('http://localhost/v1/chat/completions', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ model, messages: [{ role: 'user', content: 'x' }] }), signal: ac.signal }))
  clearTimeout(t); const body = await res.text().catch(() => '')
  return { status: res.status, body: body.slice(0, 160), retryAfter: res.headers.get('retry-after') }
}
configureUpstreamRequestQueue({ maxRetries: 0 })
const out: any = {}
getCachedConfig().overloadFallbacks = { 'gpt-4.1': 'gpt-4.1-mini' }
calls = []; handlers = [() => new Response('', { status: 529, headers: { 'retry-after': '30' } }), ok('gpt-4.1')]
out.first = { ...(await send('gpt-4.1')), calls: [...calls], snap: getUpstreamRequestQueueSnapshot() }
calls = []; handlers = [ok('gpt-4.1')]
out.second = { ...(await send('gpt-4.1')), calls: [...calls], snap: getUpstreamRequestQueueSnapshot() }
getCachedConfig().overloadFallbacks = undefined
calls = []; handlers = [ok('gpt-4.1')]
out.thirdNoFallback = { ...(await send('gpt-4.1')), calls: [...calls], snap: getUpstreamRequestQueueSnapshot() }
getCachedConfig().overloadFallbacks = {}
calls = []; handlers = [ok('gpt-4.1')]
out.fourthEmptyMap = { ...(await send('gpt-4.1')), calls: [...calls], snap: getUpstreamRequestQueueSnapshot() }
globalThis.fetch = realFetch
console.log(JSON.stringify(out, null, 1)); process.exit(0)
