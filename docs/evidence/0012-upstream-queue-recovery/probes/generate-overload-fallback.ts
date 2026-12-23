import { clock, quiesce } from './oracle-clock'
import { oracleFiles } from './oracle-files'

const v = clock()
Math.random = v.random
performance.now = v.now
Date.now = v.wallNow
globalThis.setTimeout = v.setTimeout
globalThis.clearTimeout = v.clearTimeout
crypto.randomUUID = v.uuid

let respond: (request: Request) => Response | Promise<Response> = () => { throw new Error('Unexpected fetch') }
globalThis.fetch = (async (input, init) => {
  const request = new Request(input, init)
  if (new URL(request.url).origin !== 'https://api.githubcopilot.com') throw new Error('Egress blocked')
  return respond(request)
}) as typeof fetch

// The reference captures clock and random functions during module initialization.
const { checkChatCompletionsFallbackTarget } = await import('file:///Q:/repos/ghc-proxy/src/routes/chat-completions/fallback-eligibility.ts')
const { checkMessagesFallbackTarget } = await import('file:///Q:/repos/ghc-proxy/src/routes/messages/fallback-eligibility.ts')
const { checkResponsesFallbackTarget } = await import('file:///Q:/repos/ghc-proxy/src/routes/responses/fallback-eligibility.ts')
const { resolveMessagesStrategyName } = await import('file:///Q:/repos/ghc-proxy/src/routes/messages/strategy-registry.ts')
const { createServer } = await import('file:///Q:/repos/ghc-proxy/src/server.ts')
const { configureUpstreamRequestQueue } = await import('file:///Q:/repos/ghc-proxy/src/clients/factory.ts')
const { authStore, modelCache } = await import('file:///Q:/repos/ghc-proxy/src/state/index.ts')
const { getCachedConfig } = await import('file:///Q:/repos/ghc-proxy/src/lib/config.ts')
const { default: consola } = await import('file:///Q:/repos/ghc-proxy/node_modules/consola/dist/index.mjs')
consola.level = -999

const files = oracleFiles(import.meta.url)
const root = 'tests/Ghcp.CodecTests/Fixtures/GenerativePipeline/OverloadFallback'
const full = {
  tool_calls: true, parallel_tool_calls: true, streaming: true, vision: true,
  reasoning_effort: ['low', 'high'], adaptive_thinking: true, structured_outputs: true,
}
const target = (id: string, supports: object = full, endpoints = ['/chat/completions', '/v1/messages', '/responses']) => ({
  id, name: id, vendor: 'Fixture', supported_endpoints: endpoints, capabilities: { supports, limits: {} },
})
const targets = {
  full: target('full'),
  noTools: target('no-tools', { ...full, tool_calls: false }),
  noParallel: target('no-parallel', { ...full, parallel_tool_calls: undefined }),
  streamFalse: target('stream-false', { ...full, streaming: false }),
  streamAbsent: target('stream-absent', { ...full, streaming: undefined }),
  noVision: target('no-vision', { ...full, vision: false }),
  noEffort: target('no-effort', { ...full, reasoning_effort: [] }),
  noEffortNoAdaptive: target('no-effort-no-adaptive', { ...full, reasoning_effort: [], adaptive_thinking: false }),
  noStructured: target('no-structured', { ...full, structured_outputs: false }, ['/v1/messages', '/responses']),
  noStructuredNativeOnly: target('no-structured-native', { ...full, structured_outputs: false }, ['/v1/messages']),
  chatOnly: target('chat-only', full, ['/chat/completions']),
  messagesOnly: target('messages-only', full, ['/v1/messages']),
  responsesOnly: target('responses-only', full, ['/responses']),
  imagesOnly: target('images-only', full, ['/v1/images/generations']),
  blockedMessagesFormat: target('claude-opus-4.7', full, ['/v1/messages', '/responses']),
  rejectsOutputConfig: target('claude-sonnet-4.5', full, ['/v1/messages']),
}

const messages = [{ role: 'user', content: 'hi' }]
const parts = (content: object[]) => [{ role: 'user', content }]
const image = { type: 'image', source: { type: 'base64', media_type: 'image/png', data: 'eA==' } }
const chat = {
  plain: {},
  tools: { tools: [{ type: 'function', function: { name: 'f', parameters: { type: 'object' } } }] },
  emptyTools: { tools: [] },
  parallel: { parallel_tool_calls: true },
  falseParallel: { parallel_tool_calls: false },
  stream: { stream: true },
  vision: { messages: parts([{ type: 'image_url', image_url: { url: 'data:,' } }]) },
  visionNested: { messages: parts([{ type: 'text', text: 'hi', content: [{ type: 'input_image' }] }]) },
  effortNone: { reasoning_effort: 'none' },
  effortLow: { reasoning_effort: 'low' },
  effortNull: { reasoning_effort: null },
  thinkingBudget: { thinking_budget: 10 },
  jsonSchema: { response_format: { type: 'json_schema' } },
  jsonObject: { response_format: { type: 'json_object' } },
  textFormat: { response_format: { type: 'text' } },
}
const format = { type: 'json_schema', schema: { type: 'object' } }
const anthropic = {
  plain: {},
  tools: { tools: [{ name: 'f', input_schema: { type: 'object' } }] },
  emptyTools: { tools: [] },
  stream: { stream: true },
  vision: { messages: parts([image]) },
  visionNested: { messages: parts([{ type: 'tool_result', tool_use_id: 't', content: [image] }]) },
  effortHigh: { output_config: { effort: 'high' } },
  thinkingEnabled: { thinking: { type: 'enabled', budget_tokens: 1024 } },
  thinkingAdaptive: { thinking: { type: 'adaptive' } },
  thinkingDisabled: { thinking: { type: 'disabled' } },
  outputFormat: { output_config: { format } },
  unreducibleFormat: { output_config: { format: { ...format, description: 'kept only by translation' } } },
}
const responses = {
  plain: {},
  tools: { tools: [{ type: 'function', name: 'f', parameters: { type: 'object' } }] },
  parallel: { parallel_tool_calls: true },
  stream: { stream: true },
  vision: { input: parts([{ type: 'input_image', image_url: 'data:,' }]) },
  effort: { reasoning: { effort: 'low' } },
  effortNone: { reasoning: { effort: 'none' } },
  effortNull: { reasoning: { effort: null } },
  jsonSchema: { text: { format: { ...format, name: 'object' } } },
  jsonObject: { text: { format: { type: 'json_object' } } },
  textFormat: { text: { format: { type: 'text' } } },
}
const eligibility = {
  chat: Object.entries(chat).map(([name, fields]) => {
    const request = { model: 'gpt-4.1', messages, ...fields }
    const results = Object.fromEntries(Object.entries(targets).map(([key, model]) => {
      const result = checkChatCompletionsFallbackTarget(request as never, model as never)
      return [key, { reason: result.ok ? null : result.reason }]
    }))
    return { name, request, results }
  }),
  messages: Object.entries(anthropic).map(([name, fields]) => {
    const request = { model: 'claude-opus-5.5', messages, max_tokens: 64, ...fields }
    const results = Object.fromEntries(Object.entries(targets).map(([key, model]) => {
      const result = checkMessagesFallbackTarget(request as never, model as never)
      const strategy = resolveMessagesStrategyName(model as never, request as never)
      return [key, { strategy, reason: result.ok ? null : result.reason }]
    }))
    return { name, request, results }
  }),
  responses: Object.entries(responses).map(([name, fields]) => {
    const request = { model: 'gpt-4.1', input: 'hi', ...fields }
    const results = Object.fromEntries(Object.entries(targets).map(([key, model]) => {
      const result = checkResponsesFallbackTarget(request as never, model as never)
      return [key, { reason: result.ok ? null : result.reason }]
    }))
    return { name, request, results }
  }),
}
// Keep one target verdict per line without changing the fixture's JSON schema.
const rows = (entries: Record<string, unknown>, indent: string) => Object.entries(entries)
  .map(([key, value]) => `${indent}${JSON.stringify(key)}: ${JSON.stringify(value)}`).join(',\n')
const protocols = Object.entries(eligibility).map(([protocol, requests]) => {
  const requestRows = requests.map(({ name, request, results }) => [
    `      {"name":${JSON.stringify(name)},"request":${JSON.stringify(request)},"results":{`,
    rows(results, '        '),
    '      }}',
  ].join('\n')).join(',\n')
  return `    ${JSON.stringify(protocol)}: [\n${requestRows}\n    ]`
}).join(',\n')
files.emitText(`${root}/eligibility.oracle.json`, [
  '{',
  '  "targets": {',
  rows(targets, '    '),
  '  },',
  '  "eligibility": {',
  protocols,
  '  }',
  '}',
  '',
].join('\n'))

const sourceId = 'claude-opus-5.5'
const targetId = 'claude-sonnet-4.5'
const random = 0.5
const maxRetries = 0
v.useRandom(random)
authStore.copilotToken = 'fixture-copilot-token'
authStore.copilotTokenExpiresAt = Date.now() + 86_400_000
authStore.accountType = 'individual'
authStore.upstream = 'github'
authStore.upstreamTimeoutSeconds = 0
modelCache.cacheModels({ object: 'list', data: [target(sourceId), target(targetId)] } as never)
getCachedConfig().overloadFallbacks = { [sourceId]: targetId }
const app = createServer({ logRequests: false })
const disclosures: { name: string, stream: boolean, input: string, expected: string }[] = []
async function disclosure(name: string, stream: boolean, input: string) {
  configureUpstreamRequestQueue({ maxRetries })
  const upstreamModels: string[] = []
  respond = async request => {
    if (new URL(request.url).pathname !== '/v1/messages') throw new Error('Unexpected fallback wire')
    const { model } = await request.json() as { model: string }
    upstreamModels.push(model)
    return model === sourceId
      ? new Response('', { status: 529, headers: { 'retry-after': '0' } })
      : new Response(stream ? `event: fixture\ndata: ${input}\n\n` : input, {
        headers: { 'content-type': stream ? 'text/event-stream' : 'application/json' },
      })
  }
  let reply: Response | undefined
  let failure: unknown
  const request = new Request('http://127.0.0.1/v1/messages', {
    method: 'POST', headers: { 'content-type': 'application/json' },
    body: JSON.stringify({ model: sourceId, max_tokens: 64, messages, stream }),
  })
  void app.handle(request).then(value => { reply = value }, error => { failure = error })
  await quiesce()
  await v.advance(0)
  if (!reply || failure) throw failure ?? new Error(`Disclosure did not settle: ${name}`)
  const body = await reply.text()
  if (reply.status !== 200 || upstreamModels.join(',') !== `${sourceId},${targetId}`) {
    throw new Error(`Disclosure did not reach fallback: ${name}: ${reply.status}, ${body}`)
  }
  const frame = /^event: fixture\ndata: ([^\n]*)\n\n$/.exec(body)
  if (stream && !frame) throw new Error(`Unexpected frame serialization for ${name}: ${body}`)
  disclosures.push({ name, stream, input, expected: stream ? frame![1]! : body })
}

await disclosure('json-all-paths', false, '{"model":"stale","message":{"model":"stale"},"response":{"model":"stale"},"private":{"model":"private"}}')
await disclosure('json-non-string-paths', false, '{"model":null,"message":{"model":17},"response":{"model":["stale"]}}')
await disclosure('json-escaped-key', false, '{"mo\\u0064el":"stale"}')
await disclosure('json-array-root', false, '[{"model":"stale"}]')
await disclosure('sse-chat-chunk', true, '{"object":"chat.completion.chunk","model":"stale","choices":[]}')
await disclosure('sse-message-start', true, '{"type":"message_start","message":{"model":"stale","id":"m"}}')
await disclosure('sse-response-created', true, '{"type":"response.created","response":{"model":"stale","id":"r"}}')
await disclosure('sse-model-free', true, '{"type" : "message_stop" }')
await disclosure('sse-unrelated-binding', true, '{ "other" : {"model":"private"} }')
await disclosure('sse-invalid-json', true, '{"model":')
await disclosure('sse-non-object', true, '[ {"model":"stale"} ]')
await disclosure('sse-non-string', true, '{ "model" : false }')
await disclosure('sse-done', true, '[DONE]')

files.emit(`${root}/disclosure.oracle.json`, { target: targetId, disclosures })
files.emit(`${root}/meta.json`, { random, maxRetries, virtualClock: true, startTime: new Date(Date.now()).toISOString() })
files.finish()
