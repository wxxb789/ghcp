// p2: route-level behaviour through ghc-proxy createServer. fetch stubbed (non-loopback throws), Math.random pinned per case.
const realFetch = globalThis.fetch
const { createServer } = await import('file:///Q:/repos/ghc-proxy/src/server.ts')
const { configureUpstreamRequestQueue } = await import('file:///Q:/repos/ghc-proxy/src/clients/factory.ts')
const { authStore, modelCache, rateLimiter } = await import('file:///Q:/repos/ghc-proxy/src/state/index.ts')
const { getCachedConfig } = await import('file:///Q:/repos/ghc-proxy/src/lib/config.ts')
const consola = (await import('file:///Q:/repos/ghc-proxy/node_modules/consola/dist/index.mjs')).default
consola.level = -999

const catalog = { object: 'list', data: [
  { id: 'gpt-4.1', name: 'GPT-4.1', supported_endpoints: ['/chat/completions'], capabilities: { supports: { tool_calls: true, streaming: true }, limits: {} } },
  { id: 'gpt-4.1-mini', name: 'GPT-4.1 mini', supported_endpoints: ['/chat/completions'], capabilities: { supports: { tool_calls: true, streaming: true }, limits: {} } },
  { id: 'chat-notools', name: 'no tools', supported_endpoints: ['/chat/completions'], capabilities: { supports: {}, limits: {} } },
  { id: 'claude-opus-5.5', vendor: 'Anthropic', name: 'Opus', supported_endpoints: ['/v1/messages'], capabilities: { supports: { tool_calls: true, parallel_tool_calls: true, streaming: true }, limits: { max_output_tokens: 32000 } } },
  { id: 'claude-sonnet-4.5', vendor: 'Anthropic', name: 'Sonnet', supported_endpoints: ['/v1/messages'], capabilities: { supports: { tool_calls: true, parallel_tool_calls: true, streaming: true }, limits: { max_output_tokens: 32000 } } },
]}
authStore.copilotToken = 'probe-dummy'
authStore.copilotTokenExpiresAt = Date.now() + 3600_000
authStore.accountType = 'individual'
authStore.upstream = 'github'
authStore.manualApprove = false
authStore.rateLimitSeconds = undefined
authStore.rateLimitWait = false
modelCache.cacheModels(structuredClone(catalog))

let calls: { url: string, model?: string, body: string }[] = []
let script: Array<(r: Request) => Promise<Response> | Response> = []
globalThis.fetch = (async (input: any, init: any) => {
  const req = new Request(input, init)
  const u = new URL(req.url)
  if (!['api.githubcopilot.com', 'api.individual.githubcopilot.com', 'localhost', '127.0.0.1'].includes(u.hostname)) throw new Error('egress blocked ' + u.hostname)
  const body = req.method === 'GET' ? '' : await req.text()
  let model: string | undefined
  try { model = JSON.parse(body).model } catch {}
  calls.push({ url: u.pathname, model, body }); (globalThis as any).__lastCallAt = performance.now()
  const step = script.shift()
  if (!step) throw new Error('unexpected upstream call')
  return step(new Request(req.url, { method: req.method, headers: req.headers, body: body || undefined, signal: init?.signal }))
}) as any

const app = createServer({ logRequests: false })
async function run(path: string, body: any, steps: typeof script, headers: Record<string, string> = {}) {
  calls = []; script = [...steps]
  const res = await app.handle(new Request('http://localhost' + path, { method: 'POST', headers: { 'content-type': 'application/json', ...headers }, body: JSON.stringify(body) }))
  const text = await res.text()
  const h: Record<string, string> = {}
  for (const [k, v] of res.headers) if (['retry-after', 'content-type'].includes(k)) h[k] = v
  return { status: res.status, headers: h, body: text.length > 600 ? text.slice(0, 600) + '...' : text, upstream: calls.map(c => `${c.url}#${c.model}`), leftover: script.length }
}
const chat = (model: string, extra: any = {}) => ({ model, messages: [{ role: 'user', content: 'hi' }], ...extra })
const msgs = (model: string, extra: any = {}) => ({ model, max_tokens: 64, messages: [{ role: 'user', content: 'hi' }], ...extra })
const r = (status: number, body = '', headers: Record<string, string> = {}) => () => new Response(body, { status, headers: { 'content-type': 'application/json', ...headers } })
const chatOk = (model: string) => r(200, JSON.stringify({ id: 'c1', object: 'chat.completion', model, choices: [{ index: 0, message: { role: 'assistant', content: 'ok' }, finish_reason: 'stop' }] }))
const msgOk = (model: string) => r(200, JSON.stringify({ id: 'm1', type: 'message', role: 'assistant', model, content: [{ type: 'text', text: 'ok' }], stop_reason: 'end_turn', usage: { input_tokens: 1, output_tokens: 1 } }))

const out: Record<string, unknown> = {}
const setRandom = (v: number) => { Math.random = () => v }
const setFallbacks = (f: Record<string, string> | undefined) => { getCachedConfig().overloadFallbacks = f }

// R1 retry counts at default maxRetries (1), random 0 -> zero delays
configureUpstreamRequestQueue({ maxRetries: 1, baseDelayMs: 2000, maxDelayMs: 60000, recoveryBudgetMs: 60000, concurrency: 10 })
setRandom(0); setFallbacks(undefined)
out.R1 = {
  chat429x2: await run('/v1/chat/completions', chat('gpt-4.1'), [r(429, '{"error":{"message":"rl"}}'), r(429, '{"error":{"message":"rl"}}')]),
  chat429then200: await run('/v1/chat/completions', chat('gpt-4.1'), [r(429, ''), chatOk('gpt-4.1')]),
  msgs529x2: await run('/v1/messages', msgs('claude-opus-5.5'), [r(529, '{"type":"error","error":{"type":"overloaded_error","message":"busy"}}'), r(529, '{"type":"error","error":{"type":"overloaded_error","message":"busy"}}')]),
  chat500: await run('/v1/chat/completions', chat('gpt-4.1'), [r(500, '{"error":{"message":"boom"}}')]),
  chat503: await run('/v1/chat/completions', chat('gpt-4.1'), [r(503, '')]),
  chat429hdr0: await run('/v1/chat/completions', chat('gpt-4.1'), [r(429, '', { 'retry-after': '0' }), r(429, '', { 'retry-after': '0' })]),
}
// wait out cooldowns: retry-after 0 or random 0 means deadlines at now; small real wait to let timers drain
await new Promise(res => setTimeout(res, 20))

// R2 synthesized retry-after with maxRetries 0 at pinned random values (account and model scope)
configureUpstreamRequestQueue({ maxRetries: 0 })
const r2: any = {}
for (const v of [0.0004, 0.5, 0.75, 0.9995]) {
  setRandom(v)
  r2[`chat429@${v}`] = (await run('/v1/chat/completions', chat('gpt-4.1'), [r(429, '')])).headers['retry-after'] ?? null
  r2[`msgs529@${v}`] = (await run('/v1/messages', msgs('claude-sonnet-4.5'), [r(529, '')])).headers['retry-after'] ?? null
  // wait out the installed cooldowns before next value (they last < 2s); avoid sleeping long: reconfigure nothing, just sleep the max 2s
  await new Promise(res => setTimeout(res, 2100))
}
out.R2 = r2

// R3 same-wire overload fallback Chat: gpt-4.1 -> gpt-4.1-mini
configureUpstreamRequestQueue({ maxRetries: 1 })
setRandom(0)
setFallbacks({ 'gpt-4.1': 'gpt-4.1-mini' })
out.R3 = {
  chatFallbackOk: await run('/v1/chat/completions', chat('gpt-4.1'), [r(529, ''), r(529, ''), chatOk('gpt-4.1')]),
}
await new Promise(res => setTimeout(res, 20))
out.R3.chatFallbackFails529 = await run('/v1/chat/completions', chat('gpt-4.1'), [r(529, '{"error":{"message":"src busy"}}'), r(529, '{"error":{"message":"src busy"}}'), r(529, '{"error":{"message":"tgt busy"}}')])
await new Promise(res => setTimeout(res, 20))
out.R3.chatFallback429NoFallback = await run('/v1/chat/completions', chat('gpt-4.1'), [r(429, ''), r(429, '')])
await new Promise(res => setTimeout(res, 20))
setFallbacks({ 'gpt-4.1': 'chat-notools' })
out.R3.ineligibleTools = await run('/v1/chat/completions', chat('gpt-4.1', { tools: [{ type: 'function', function: { name: 'f', parameters: { type: 'object' } } }] }), [r(529, ''), r(529, '')])
await new Promise(res => setTimeout(res, 20))
setFallbacks({ 'gpt-4.1': 'not-in-catalog' })
out.R3.unknownTarget = await run('/v1/chat/completions', chat('gpt-4.1'), [r(529, ''), r(529, '')])
await new Promise(res => setTimeout(res, 20))
setFallbacks({ 'gpt-4.1': 'gpt-4.1-mini' })
out.R3.chatFallbackStream = await run('/v1/chat/completions', chat('gpt-4.1', { stream: true }), [r(529, ''), r(529, ''), () => new Response('data: {"id":"c","object":"chat.completion.chunk","model":"gpt-4.1","choices":[{"index":0,"delta":{"content":"x"}}]}\n\ndata: [DONE]\n\n', { status: 200, headers: { 'content-type': 'text/event-stream' } })])
await new Promise(res => setTimeout(res, 20))
// local model cooldown offered: 529 retry-after 30 on source -> cooled; next request goes straight to fallback
configureUpstreamRequestQueue({ maxRetries: 0 })
out.R3.cooledSourceFirst = await run('/v1/chat/completions', chat('gpt-4.1'), [r(529, '', { 'retry-after': '30' }), chatOk('x')])
out.R3.cooledSourceSecond = await run('/v1/chat/completions', chat('gpt-4.1'), [chatOk('x')])
setFallbacks(undefined)
const __t0 = performance.now(); out.R3.cooledSourceNoFallback = await run('/v1/chat/completions', chat('gpt-4.1'), []); out.R3.cooledSourceNoFallbackTiming = { callAfterMs: Math.round((globalThis as any).__lastCallAt - __t0), totalMs: Math.round(performance.now() - __t0) }; console.log(JSON.stringify({timing: out.R3.cooledSourceNoFallbackTiming})); process.exit(0)

// R4 same-wire fallback Messages: opus -> sonnet
configureUpstreamRequestQueue({ maxRetries: 1 })
setFallbacks({ 'claude-opus-5.5': 'claude-sonnet-4.5' })
out.R4 = {
  msgsFallbackOk: await run('/v1/messages', msgs('claude-opus-5.5'), [r(529, ''), r(529, ''), msgOk('claude-opus-5.5')]),
}
await new Promise(res => setTimeout(res, 20))
out.R4.msgsFallbackStream = await run('/v1/messages', msgs('claude-opus-5.5', { stream: true }), [r(529, ''), r(529, ''), () => new Response('event: message_start\ndata: {"type":"message_start","message":{"id":"m","type":"message","role":"assistant","model":"claude-opus-5.5","content":[],"usage":{"input_tokens":1,"output_tokens":0}}}\n\nevent: message_stop\ndata: {"type":"message_stop"}\n\n', { status: 200, headers: { 'content-type': 'text/event-stream' } })])
setFallbacks(undefined)

// R5 timeout before headers and connection refused, both dialects
configureUpstreamRequestQueue({ maxRetries: 1 })
const timeout = () => { throw new DOMException('The operation timed out.', 'TimeoutError') }
const refused = () => { throw Object.assign(new TypeError('fetch failed'), { cause: Object.assign(new Error('connect ECONNREFUSED'), { code: 'ECONNREFUSED' }) }) }
out.R5 = {
  chatTimeout: await run('/v1/chat/completions', chat('gpt-4.1'), [timeout]),
  msgsTimeout: await run('/v1/messages', msgs('claude-opus-5.5'), [timeout]),
  chatRefusedTwice: await run('/v1/chat/completions', chat('gpt-4.1'), [refused, refused]),
  msgsRefusedOnce: await run('/v1/messages', msgs('claude-opus-5.5'), [refused, msgOk('claude-opus-5.5')]),
}

// R6 rate limit: no wait -> 429 body; Messages dialect
authStore.rateLimitSeconds = 30; authStore.rateLimitWait = false; rateLimiter.reset()
out.R6 = {
  first: await run('/v1/chat/completions', chat('gpt-4.1'), [chatOk('gpt-4.1')]),
  secondChat: await run('/v1/chat/completions', chat('gpt-4.1'), []),
  secondMsgs: await run('/v1/messages', msgs('claude-opus-5.5'), []),
  modelsGet: await (async () => { calls = []; script = []; const res = await app.handle(new Request('http://localhost/v1/models')); return { status: res.status, body: (await res.text()).slice(0, 200), upstream: calls.length } })(),
  health: await (async () => { const res = await app.handle(new Request('http://localhost/health')); return { status: res.status } })(),
  countTokens: await run('/v1/messages/count_tokens', msgs('claude-opus-5.5'), []),
}
authStore.rateLimitSeconds = undefined; rateLimiter.reset()

// R7 manual approval: consola.prompt stubbed
authStore.manualApprove = true
const prompts: string[] = []
;(consola as any).prompt = async (msg: string, opts: any) => { prompts.push(`${msg}|${opts?.type}`); return false }
out.R7 = { denyChat: await run('/v1/chat/completions', chat('gpt-4.1'), []), denyMsgs: await run('/v1/messages', msgs('claude-opus-5.5'), []) }
;(consola as any).prompt = async (msg: string, opts: any) => { prompts.push(`${msg}|${opts?.type}`); return true }
out.R7.approveChat = await run('/v1/chat/completions', chat('gpt-4.1'), [chatOk('gpt-4.1')])
;(consola as any).prompt = async (msg: string, opts: any) => { prompts.push(`${msg}|${opts?.type}`); return Symbol.for('cancel') }
out.R7.cancelSymbol = await run('/v1/chat/completions', chat('gpt-4.1'), [chatOk('gpt-4.1')])
;(consola as any).prompt = async (msg: string, opts: any) => { prompts.push(`${msg}|${opts?.type}`); return undefined }
out.R7.undefinedAnswer = await run('/v1/chat/completions', chat('gpt-4.1'), [])
out.R7.prompts = prompts
// order: rate limit before approval
authStore.rateLimitSeconds = 30; rateLimiter.reset()
;(consola as any).prompt = async (msg: string) => { prompts.push('ORDER'); return true }
const before = prompts.length
await run('/v1/chat/completions', chat('gpt-4.1'), [chatOk('gpt-4.1')])
const r7b = await run('/v1/chat/completions', chat('gpt-4.1'), [])
out.R7.rateLimitedSkipsPrompt = { status: r7b.status, promptsDuringBoth: prompts.length - before }
authStore.manualApprove = false; authStore.rateLimitSeconds = undefined; rateLimiter.reset()

globalThis.fetch = realFetch
console.log(JSON.stringify(out, null, 1))
