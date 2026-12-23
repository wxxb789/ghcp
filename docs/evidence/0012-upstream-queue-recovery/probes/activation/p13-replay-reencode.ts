// p13: retry replay identity (body bytes, x-request-id, authorization), fallback key = resolved id, dash target,
const realSetTimeout = globalThis.setTimeout
// Messages fallback re-encoded for the target (max_tokens clamp), sanitize key order + 3-cycle.
process.env.USERPROFILE = 'Q:/.tools/.temp/g12probe/home'; process.env.HOME = 'Q:/.tools/.temp/g12probe/home'
Math.random = () => 0
const fs = await import('node:fs')
const realFetch = globalThis.fetch
const { createServer } = await import('file:///Q:/repos/ghc-proxy/src/server.ts')
const { configureUpstreamRequestQueue } = await import('file:///Q:/repos/ghc-proxy/src/clients/factory.ts')
const { authStore, modelCache } = await import('file:///Q:/repos/ghc-proxy/src/state/index.ts')
const { getCachedConfig, readConfig } = await import('file:///Q:/repos/ghc-proxy/src/lib/config.ts')
const { PATHS } = await import('file:///Q:/repos/ghc-proxy/src/lib/paths.ts')
const consola = (await import('file:///Q:/repos/ghc-proxy/node_modules/consola/dist/index.mjs')).default
const warns: string[] = []
consola.level = 3; (consola as any).warn = (m: string) => warns.push(String(m)); (consola as any).debug = () => {}; (consola as any).info = () => {}
authStore.copilotToken = 'probe-dummy'; authStore.copilotTokenExpiresAt = Date.now() + 3600_000
authStore.accountType = 'individual'; authStore.upstream = 'github'
modelCache.cacheModels({ object: 'list', data: [
  { id: 'gpt-4.1', name: 'a', supported_endpoints: ['/chat/completions'], capabilities: { supports: { streaming: true }, limits: {} } },
  { id: 'gpt-4.1-mini', name: 'b', supported_endpoints: ['/chat/completions'], capabilities: { supports: { streaming: true }, limits: {} } },
  { id: 'claude-opus-5.5', vendor: 'Anthropic', name: 'o', supported_endpoints: ['/v1/messages'], capabilities: { supports: { streaming: true }, limits: { max_output_tokens: 32000 } } },
  { id: 'claude-sonnet-4.5', vendor: 'Anthropic', name: 's', supported_endpoints: ['/v1/messages'], capabilities: { supports: { streaming: true }, limits: { max_output_tokens: 8000 } } },
] })
let calls: any[] = []; let handlers: any[] = []
globalThis.fetch = (async (input: any, init: any) => {
  const req = new Request(input, init); const u = new URL(req.url)
  if (!u.hostname.endsWith('githubcopilot.com')) throw new Error('egress blocked')
  const body = await req.text()
  calls.push({ path: u.pathname, body, xrid: req.headers.get('x-request-id'), auth: req.headers.get('authorization') === 'Bearer probe-dummy' ? 'same-bearer' : 'other' })
  const h = handlers.shift(); if (!h) throw new Error('unexpected upstream call'); return h()
}) as any
const app = createServer({ logRequests: false })
const send = async (path: string, body: any) => { const res = await app.handle(new Request('http://localhost' + path, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body) })); return { status: res.status, body: (await res.text()).slice(0, 200) } }
const chatOk = () => new Response(JSON.stringify({ id: 'x', object: 'chat.completion', model: 'u', choices: [] }), { status: 200, headers: { 'content-type': 'application/json' } })
const msgOk = () => new Response(JSON.stringify({ id: 'm', type: 'message', role: 'assistant', model: 'u', content: [], stop_reason: 'end_turn', usage: { input_tokens: 1, output_tokens: 1 } }), { status: 200, headers: { 'content-type': 'application/json' } })
const out: any = {}
configureUpstreamRequestQueue({ maxRetries: 2 })
getCachedConfig().overloadFallbacks = undefined
calls = []; handlers = [() => new Response('', { status: 429 }), () => new Response('', { status: 529 }), chatOk]
const r1 = await send('/v1/chat/completions', { model: 'gpt-4.1', messages: [{ role: 'user', content: 'x' }], temperature: 0.5 })
out.replay = { status: r1.status, n: calls.length, sameBody: calls.every(c => c.body === calls[0].body), sameRequestId: calls.every(c => c.xrid === calls[0].xrid), auth: calls.map(c => c.auth) }
await new Promise(r => realSetTimeout(r, 5))
configureUpstreamRequestQueue({ maxRetries: 0 })
getCachedConfig().overloadFallbacks = { 'gpt-4.1': 'gpt-4.1-mini' }
calls = []; handlers = [() => new Response('', { status: 529 }), chatOk]
out.dashClientModelResolvedKey = { ...(await send('/v1/chat/completions', { model: 'gpt-4-1', messages: [{ role: 'user', content: 'x' }] })), models: calls.map(c => JSON.parse(c.body).model) }
await new Promise(r => realSetTimeout(r, 5))
getCachedConfig().overloadFallbacks = { 'gpt-4-1': 'gpt-4.1-mini' }
calls = []; handlers = [() => new Response('', { status: 529 }), chatOk]
out.dashKeyNotMatched = { ...(await send('/v1/chat/completions', { model: 'gpt-4-1', messages: [{ role: 'user', content: 'x' }] })), models: calls.map(c => JSON.parse(c.body).model) }
await new Promise(r => realSetTimeout(r, 5))
getCachedConfig().overloadFallbacks = { 'gpt-4.1': 'gpt-4-1-mini' }
calls = []; handlers = [() => new Response('', { status: 529 }), chatOk]
out.dashTarget = { ...(await send('/v1/chat/completions', { model: 'gpt-4.1', messages: [{ role: 'user', content: 'x' }] })), models: calls.map(c => JSON.parse(c.body).model) }
await new Promise(r => realSetTimeout(r, 5))
getCachedConfig().overloadFallbacks = { 'claude-opus-5.5': 'claude-sonnet-4.5' }
calls = []; handlers = [() => new Response('', { status: 529 }), msgOk]
const rm = await send('/v1/messages', { model: 'claude-opus-5.5', max_tokens: 20000, messages: [{ role: 'user', content: 'x' }] })
out.messagesReencode = { status: rm.status, body: rm.body, upstreamBodies: calls.map(c => c.body), xridDiffers: calls[0]?.xrid !== calls[1]?.xrid }
getCachedConfig().overloadFallbacks = undefined
// sanitize order: integer-like keys, 3-cycle, whitespace-only key
fs.mkdirSync(PATHS.APP_DIR, { recursive: true })
fs.writeFileSync(PATHS.CONFIG_PATH, '{"overloadFallbacks":{"zz":"zz","10":"10","2":" ","a":"b","b":"c","c":"a"," ":"x","q":"r","r":"q"}}')
warns.length = 0
await readConfig()
out.sanitize = { result: getCachedConfig().overloadFallbacks, warns: [...warns] }
fs.rmSync(PATHS.CONFIG_PATH)
globalThis.fetch = realFetch
console.log(JSON.stringify(out, null, 1)); process.exit(0)
