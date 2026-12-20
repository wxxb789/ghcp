// p6: fallback eligibility per route, model disclosure, budget-expiry error shapes (virtual clock).
Math.random = () => 0.5
const realFetch = globalThis.fetch
globalThis.fetch = (async () => { throw new Error('p6: unexpected fetch') }) as any
await import('file:///Q:/repos/ghc-proxy/src/state/index.ts')
const { checkChatCompletionsFallbackTarget } = await import('file:///Q:/repos/ghc-proxy/src/routes/chat-completions/fallback-eligibility.ts')
const { checkMessagesFallbackTarget } = await import('file:///Q:/repos/ghc-proxy/src/routes/messages/fallback-eligibility.ts')
const { UpstreamRequestQueue } = await import('file:///Q:/repos/ghc-proxy/src/clients/upstream-queue.ts')
const full = { tool_calls: true, parallel_tool_calls: true, streaming: true, vision: true, reasoning_effort: ['low', 'high'], adaptive_thinking: true, structured_outputs: true }
const m = (id: string, supports: any, eps = ['/chat/completions', '/v1/messages']) => ({ id, name: id, vendor: 'Anthropic', supported_endpoints: eps, capabilities: { supports, limits: {} } })
const targets: any = {
  full: m('full', full),
  noTools: m('noTools', { ...full, tool_calls: false }),
  noParallel: m('noParallel', { ...full, parallel_tool_calls: undefined }),
  streamFalse: m('streamFalse', { ...full, streaming: false }),
  streamAbsent: m('streamAbsent', { ...full, streaming: undefined }),
  noVision: m('noVision', { ...full, vision: false }),
  noEffort: m('noEffort', { ...full, reasoning_effort: [] }),
  noEffortNoAdaptive: m('noEffortNoAdaptive', { ...full, reasoning_effort: [], adaptive_thinking: false }),
  noStructured: m('noStructured', { ...full, structured_outputs: false }),
  chatOnly: m('chatOnly', full, ['/chat/completions']),
  messagesOnly: m('messagesOnly', full, ['/v1/messages']),
}
const chatPayloads: any = {
  plain: { model: 's', messages: [{ role: 'user', content: 'hi' }] },
  tools: { model: 's', messages: [], tools: [{ type: 'function', function: { name: 'f' } }] },
  emptyTools: { model: 's', messages: [], tools: [] },
  parallel: { model: 's', messages: [], parallel_tool_calls: true },
  stream: { model: 's', messages: [], stream: true },
  vision: { model: 's', messages: [{ role: 'user', content: [{ type: 'image_url', image_url: { url: 'data:,' } }] }] },
  effortNone: { model: 's', messages: [], reasoning_effort: 'none' },
  effortLow: { model: 's', messages: [], reasoning_effort: 'low' },
  effortNull: { model: 's', messages: [], reasoning_effort: null },
  thinkingBudget: { model: 's', messages: [], thinking_budget: 10 },
  jsonSchema: { model: 's', messages: [], response_format: { type: 'json_schema' } },
  jsonObject: { model: 's', messages: [], response_format: { type: 'json_object' } },
  textFormat: { model: 's', messages: [], response_format: { type: 'text' } },
}
const msgPayloads: any = {
  plain: { model: 's', max_tokens: 8, messages: [{ role: 'user', content: 'hi' }] },
  tools: { model: 's', max_tokens: 8, messages: [], tools: [{ name: 'f', input_schema: { type: 'object' } }] },
  stream: { model: 's', max_tokens: 8, messages: [], stream: true },
  vision: { model: 's', max_tokens: 8, messages: [{ role: 'user', content: [{ type: 'image', source: { type: 'base64', media_type: 'image/png', data: 'x' } }] }] },
  visionNested: { model: 's', max_tokens: 8, messages: [{ role: 'user', content: [{ type: 'tool_result', tool_use_id: 't', content: [{ type: 'image', source: {} }] }] }] },
  effortHigh: { model: 's', max_tokens: 8, messages: [], output_config: { effort: 'high' } },
  thinkingEnabled: { model: 's', max_tokens: 8, messages: [], thinking: { type: 'enabled', budget_tokens: 1024 } },
  thinkingAdaptive: { model: 's', max_tokens: 8, messages: [], thinking: { type: 'adaptive' } },
  thinkingDisabled: { model: 's', max_tokens: 8, messages: [], thinking: { type: 'disabled' } },
  outputFormat: { model: 's', max_tokens: 8, messages: [], output_config: { format: { type: 'json_schema', schema: {} } } },
}
const out: any = { chat: {}, messages: {} }
for (const [pn, p] of Object.entries(chatPayloads)) { out.chat[pn] = {}; for (const [tn, t] of Object.entries(targets)) { const r: any = checkChatCompletionsFallbackTarget(p as any, t as any); out.chat[pn][tn] = r.ok ? 'ok' : r.reason } }
for (const [pn, p] of Object.entries(msgPayloads)) { out.messages[pn] = {}; for (const [tn, t] of Object.entries(targets)) { const r: any = checkMessagesFallbackTarget(p as any, t as any); out.messages[pn][tn] = r.ok ? 'ok' : r.reason } }

// budget expiry shapes with virtual clock
function harness(options: any) {
  let now = 1000; const timers: any[] = []; let id = 1
  const q = new UpstreamRequestQueue({ concurrency: 10, maxRetries: 2, baseDelayMs: 2000, maxDelayMs: 60000, maxQueueDepth: 1000, recoveryBudgetMs: 60000, ...options }, {
    now: () => now, wallNow: () => 0, random: () => 0.5, logger: { warn: () => {} },
    setTimeout: ((cb: any, ms: number) => { const t = { id: id++, at: now + ms, cb }; timers.push(t); return t.id }) as any,
    clearTimeout: ((i: number) => { const k = timers.findIndex(t => t.id === i); if (k >= 0) timers.splice(k, 1) }) as any,
  })
  const advance = async (ms: number) => { const target = now + ms; for (;;) { timers.sort((a, b) => a.at - b.at); const t = timers[0]; if (!t || t.at > target) break; timers.shift(); now = t.at; t.cb(); for (let i = 0; i < 20; i++) await Promise.resolve() } now = target; for (let i = 0; i < 20; i++) await Promise.resolve() }
  return { q, advance }
}
const URL_ = 'https://api.githubcopilot.com/chat/completions'
const shape = (e: any) => ({ name: e?.name, status: e?.status, body: e?.body, retryAfter: e?.headers?.['retry-after'] ?? e?.headers?.get?.('retry-after') ?? null })
out.budget = {}
{ // retry fetch hangs past the budget -> RecoveryBudgetError unwrapped to local capacity error
  const h = harness({ recoveryBudgetMs: 3000 })
  let calls = 0
  const p = h.q.dispatch((sig?: AbortSignal) => { calls++; if (calls === 1) return Promise.resolve(new Response('', { status: 429 })); return new Promise((_, rej) => sig?.addEventListener('abort', () => rej(sig.reason))) }, { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'm' })
  let s: any; p.then(v => s = v, e => s = { err: e })
  for (let i = 0; i < 10 && !s; i++) await h.advance(1000)
  out.budget.retryFetchHangs429 = { calls, ...shape(s.err) }
}
{
  const h = harness({ recoveryBudgetMs: 3000 })
  let calls = 0
  const p = h.q.dispatch((sig?: AbortSignal) => { calls++; if (calls === 1) return Promise.resolve(new Response('', { status: 529 })); return new Promise((_, rej) => sig?.addEventListener('abort', () => rej(sig.reason))) }, { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'm' })
  let s: any; p.then(v => s = v, e => s = { err: e })
  for (let i = 0; i < 10 && !s; i++) await h.advance(1000)
  out.budget.retryFetchHangs529 = { calls, ...shape(s.err) }
}
{ // connection refused then hang -> original connection error rethrown
  const h = harness({ recoveryBudgetMs: 3000 })
  let calls = 0
  const refused = Object.assign(new TypeError('fetch failed'), { cause: Object.assign(new Error('x'), { code: 'ECONNREFUSED' }) })
  const p = h.q.dispatch((sig?: AbortSignal) => { calls++; if (calls === 1) return Promise.reject(refused); return new Promise((_, rej) => sig?.addEventListener('abort', () => rej(sig.reason))) }, { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'm' })
  let s: any; p.then(v => s = v, e => s = { err: e })
  for (let i = 0; i < 10 && !s; i++) await h.advance(1000)
  out.budget.refusedThenHang = { calls, name: s.err?.name, message: s.err?.message, code: s.err?.cause?.code }
}
{ // account cooldown beyond budget on a fresh request -> local 429
  const h = harness({ recoveryBudgetMs: 5000, maxRetries: 0 })
  const r = await h.q.dispatch(() => Promise.resolve(new Response('', { status: 429, headers: { 'retry-after': '30' } })), { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'a' })
  r.release()
  let e: any; try { await h.q.dispatch(() => Promise.resolve(new Response('ok')), { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'b' }) } catch (x) { e = x }
  out.budget.accountCooledBeyondBudget = shape(e)
  await h.advance(1000)
  let e2: any; try { await h.q.dispatch(() => Promise.resolve(new Response('ok')), { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'b' }) } catch (x) { e2 = x }
  out.budget.accountCooledBeyondBudgetLater = shape(e2)
}
{ // a free slot + cooled waiters filling depth: eligible request still granted
  const h = harness({ concurrency: 2, maxQueueDepth: 1, maxRetries: 0 })
  const r = await h.q.dispatch(() => Promise.resolve(new Response('', { status: 529, headers: { 'retry-after': '10' } })), { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'X' })
  r.release()
  const px = h.q.dispatch(() => Promise.resolve(new Response('x')), { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'X' })
  for (let i = 0; i < 20; i++) await Promise.resolve()
  const snapBefore = h.q.snapshot()
  let y: any; try { y = await h.q.dispatch(() => Promise.resolve(new Response('y')), { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'Y' }) } catch (e) { y = { err: shape(e) } }
  let z: any; try { z = await h.q.dispatch(() => Promise.resolve(new Response('z')), { method: 'POST', url: URL_, retryable: 'capacity', effectiveModel: 'X' }) } catch (e) { z = { err: shape(e) } }
  out.budget.cooledWaitersDoNotBlockEligible = { snapBefore, y: y.err ?? y.response.status, zCooledWhenDepthFull: z.err ?? z.response?.status }
  y.release?.(); await h.advance(10000); (await px).release()
}
globalThis.fetch = realFetch
console.log(JSON.stringify(out, null, 1))
process.exit(0)
