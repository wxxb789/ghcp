import { MIMEType } from 'node:util'
import { oracle, requestFixtures } from './oracle-run'
import { baseline, finiteReply, jsonType, replacement, responseTable, row, serverHarness, sseType, streamTable } from './reference-server'
import type { MatrixRow } from './reference-server'

const run = oracle(import.meta.url)
// The reference location is configurable; load it only after entering the sandbox.
const { createServer } = await import(run.ghcProxy('src/server.ts'))
const { createMessagesViaChatCompletionsStrategy } = await import(run.ghcProxy('src/routes/messages/strategies/chat-completions.ts'))
const { AnthropicMessagesAdapter } = await import(run.ghcProxy('src/adapters/anthropic-messages-adapter.ts'))
const { runStrategy } = await import(run.ghcProxy('src/lib/execution-strategy.ts'))
const { events } = await import(run.module('fetch-event-stream'))
const exchange = await serverHarness(run, () => createServer({ logRequests: false }))

const choice = (content: unknown, finish_reason: string | null = 'stop', extras: object = {}, index = 0) => ({ index, message: { role: 'assistant', content, ...extras }, finish_reason })
const reply = (choices: object[], usage?: object) => ({ ...finiteReply, choices, usage })
const usage = (prompt_tokens: number, completion_tokens: number, cached_tokens?: number) => ({ prompt_tokens, completion_tokens, ...(cached_tokens === undefined ? {} : { prompt_tokens_details: { cached_tokens } }) })
const tool = (args: unknown) => ({ id: 'tool-1', type: 'function', function: { name: 'lookup', arguments: args } })
const call = (args: unknown) => ({ tool_calls: [tool(args)] })
const image = (url: string) => [{ type: 'image_url', image_url: { url } }]
const frame = (value: unknown) => `data: ${JSON.stringify(value)}\n\n`
const done = 'data: [DONE]\n\n'
const delta = (delta: object, finish_reason: string | null = null, index = 0) => ({ index, delta, finish_reason })
const chunk = (choices: object[], usage?: object) => frame({ id: 'chatcmpl-fixture', model: 'fixture-upstream', choices, usage })
const toolDelta = (index: number, args?: string, id?: string, name?: string) => delta({ tool_calls: [{ index, id, type: 'function', function: { name, arguments: args } }] })
const toolNoIndex = (args?: string, id?: string, name?: string) => delta({ tool_calls: [{ ...(id ? { id } : {}), type: 'function', function: { ...(name ? { name } : {}), ...(args ? { arguments: args } : {}) } }] })
const toolNullIndex = (args?: string, id?: string, name?: string) => delta({ tool_calls: [{ index: null, ...(id ? { id } : {}), type: 'function', function: { ...(name ? { name } : {}), ...(args ? { arguments: args } : {}) } }] })
const loneSurrogate = String.fromCharCode(0xd800) + '1'
function nestedIgnored() {
  let value: unknown = 0
  for (let index = 0; index < 72; index++) value = [value]
  return value
}

type Options = {
  matrixRow?: MatrixRow, effects?: Record<string, number>, failureKind?: 'exception' | 'timeout' | 'client-abort',
  upstreamStatus?: number, expectedStatus?: number, requestStream?: boolean, defaultStop?: boolean,
}
function normalized(type: string | null) {
  if (type === null) return null
  const mediaType = new MIMEType(type)
  return mediaType.essence
}

// Use the strategy runner directly for read failures so the failure happens only after the supplied frames have been consumed.
async function failedStream(wire: string, failure: NonNullable<Options['failureKind']>) {
  const client = new AbortController()
  const upstream = new AbortController()
  async function* input() {
    yield* events(new Response(wire, { headers: { 'content-type': sseType } }))
    if (failure === 'client-abort') client.abort()
    throw failure === 'timeout' ? new DOMException('fixture timeout', 'TimeoutError') : new Error('fixture read failure')
  }
  const adapter = new AnthropicMessagesAdapter()
  const plan = adapter.toCapiPlan({ ...baseline, stream: true })
  const strategy = createMessagesViaChatCompletionsStrategy({ createChatCompletions: async () => input() }, adapter, plan, upstream.signal)
  const result = await runStrategy(strategy, { signal: upstream.signal, clientSignal: client.signal, cleanup() {} })
  if (result.kind !== 'stream') throw new Error('Stream was not recognized')
  let body = ''
  for await (const event of result.generator) body += `event: ${event.event}\ndata: ${event.data}\n\n`
  return { status: 200, contentType: sseType, body }
}

async function save(name: string, wire: string | Uint8Array, upstreamContentType: string, options: Options = {}) {
  const requestStream = options.requestStream ?? upstreamContentType === sseType
  const outcome = options.failureKind
    ? await failedStream(wire, options.failureKind)
    : await exchange({ ...baseline, stream: requestStream }, {
        upstream: () => new Response(wire, { status: options.upstreamStatus ?? 200, headers: { 'content-type': upstreamContentType } }),
      })
  const oracleContentType = normalized(outcome.contentType)
  const base = `${requestFixtures}/response/${name}`
  const expectedStatus = options.expectedStatus ?? outcome.status
  const expectedContentType = name === 'no-choices-property' ? jsonType : oracleContentType
  const expectedBody = name === 'no-choices-property'
    ? { type: 'error', error: { type: 'error', message: 'Upstream response contained no choices' } }
    : undefined
  const deltas = expectedBody === undefined ? [] : [{
    ...replacement('messages-chat-no-choices', expectedBody),
    status: { from: 200, to: 500 },
    contentType: { from: sseType, to: jsonType },
    beforeBody: [{ event: 'error', data: { type: 'error', error: { type: 'api_error', message: 'An unexpected error occurred during streaming.' } } }],
  }]
  const extension = (contentType: string | null) => contentType === jsonType ? 'json' : 'sse'
  run.write(`${base}.upstream.${extension(upstreamContentType)}`, wire)
  run.write(`${base}.oracle.${extension(oracleContentType)}`, outcome.body)
  run.write(`${base}.client.${extension(expectedContentType)}`, expectedBody === undefined ? outcome.body : JSON.stringify(expectedBody))
  run.json(`${base}.meta.json`, {
    oracleStatus: outcome.status, expectedStatus, oracleContentType, contentType: expectedContentType,
    upstreamContentType, requestStream, upstreamStatus: options.upstreamStatus ?? 200,
    failureKind: options.failureKind ?? null, matrixRow: options.matrixRow, deltas,
    effects: { ...(options.defaultStop ? { lossy_missing_finish_defaulted: 1 } : {}), ...options.effects },
  })
}

function response(name: string, value: unknown, options?: Options) { return save(name, JSON.stringify(value), jsonType, options) }
function stream(name: string, wire: string | Uint8Array, options?: Options) { return save(name, wire, sseType, options) }
const responseRow = (feature: string, outcome: 'Exact' | 'Lossy' | 'Unsupported' = 'Exact') => row(responseTable, feature, outcome)
const streamRow = (feature: string, outcome: 'Exact' | 'Lossy' | 'Unsupported' = 'Exact') => row(streamTable, feature, outcome)

await response('text-response', reply([choice('The answer')]), { matrixRow: responseRow('Single-choice text response') })
await response('full-message', reply([choice('Result', 'tool_calls', { reasoning_text: 'private analysis', ...call('{"query":"fixture"}') })], usage(14, 8, 3)), { matrixRow: responseRow('Single-choice tool call response') })
await response('lowest-choice-wins', reply([choice('later', 'stop', {}, 7), choice('earlier', 'length', {}, 2)]), { matrixRow: responseRow('Multiple choices', 'Lossy'), effects: { lossy_multiple_choices_ignored: 1 } })
await response('empty-text', reply([choice('')]))
await response('null-content', reply([choice(null)]))
await response('bad-tool-arguments', reply([choice(null, 'tool_calls', call('{broken'))]), { matrixRow: responseRow('Malformed tool call JSON', 'Unsupported') })
await response('empty-tool-arguments', reply([choice(null, 'tool_calls', call(''))]))
await response('null-tool-arguments', reply([choice(null, 'tool_calls', call(null))]))
await response('missing-tool-arguments', reply([choice(null, 'tool_calls', { tool_calls: [{ id: 'tool-1', type: 'function', function: { name: 'lookup' } }] })]))
await response('false-tool-arguments', reply([choice(null, 'tool_calls', call(false))]))
await response('number-tool-arguments', reply([choice(null, 'tool_calls', call(8))]))
const coercibleArguments = [
  ' \tfalse\n', '"literal text"', '-0', '1e400', true, 1e-7, 1e21,
  [false], [[8]], ['[1', '2]'], ['"start', null, {}, 'end"'], ['"start', { valueOf: false }, 'end"'],
]
await response('coercible-tool-arguments', reply([choice(null, 'tool_calls', {
  tool_calls: coercibleArguments.map((args, index) => ({ ...tool(args), id: `tool-${index + 1}` })),
})]))
await save('overflow-tool-arguments', '{"id":"chatcmpl-fixture","model":"fixture-upstream","choices":[{"index":0,"message":{"role":"assistant","content":null,"tool_calls":[{"id":"tool-1","type":"function","function":{"name":"lookup","arguments":1e400}}]},"finish_reason":"tool_calls"}]}', jsonType)
await response('object-tool-arguments', reply([choice(null, 'tool_calls', call({}))]))
await response('empty-array-tool-arguments', reply([choice(null, 'tool_calls', call([]))]))
await response('unparseable-array-tool-arguments', reply([choice(null, 'tool_calls', call([8, 9]))]))
await response('shadowed-tostring-tool-arguments', reply([choice(null, 'tool_calls', call(['"start', { toString: null }, 'end"']))]))
await response('bom-string-tool-arguments', reply([choice(null, 'tool_calls', call('\uFEFF8'))]))
await response('array-tool-arguments', reply([choice(null, 'tool_calls', call('[1]'))]))
await response('js-tool-arguments', reply([choice(null, 'tool_calls', call('{"b":1E2,"2":2,"1":3,"zero":-0,"sub":5e-7,"long":12345678901234567,"surrogate":"\\ud800","raw":"\u2028\u2029"}'))]))
await response('data-image', reply([choice([{ type: 'text', text: 'caption' }, ...image('data:image/png;base64,iVBORw0KGgo=')])]))
await response('http-image', reply([choice(image('https://example.invalid/image'))]))
await response('unsupported-image-media-type', reply([choice(image('data:image/svg+xml;base64,YQ=='))]))
await response('zero-choices', reply([]))
await response('no-choices-property', { id: 'bad-upstream' }, { expectedStatus: 500 })
await response('stop-refusal', reply([choice('filtered', 'content_filter')]), { matrixRow: responseRow('finish_reason: content_filter', 'Lossy'), effects: { lossy_content_filter_mapped_to_refusal: 1 } })
await response('stop-length', reply([choice('limit', 'length')]))
await response('stop-null', reply([choice('unfinished', null)]))
await response('stop-unmapped', reply([choice('other', 'novel_reason')]))
await response('surrogate-unknown-property', { ...reply([choice('text')]), [loneSurrogate]: 1 })
await response('surrogate-finish-reason', reply([choice('text', loneSurrogate)]))
await response('usage-cached', reply([choice('cache hit')], usage(11, 3, 5)), { matrixRow: responseRow('usage.cached_tokens') })
await response('usage-zero-cache', reply([choice('no hit')], usage(11, 3, 0)))
await response('usage-without-cache-field', reply([choice('not reported')], usage(11, 3)))
await response('usage-missing', reply([choice('not reported')]), { matrixRow: responseRow('Missing usage') })
await response('deep-ignored-extension', { ...reply([choice('nested ignored')]), ignored_extension: nestedIgnored() })
const upstreamError = { error: { type: 'rate_limit_error', message: 'fixture upstream rejected' } }
const errorOptions = { upstreamStatus: 400, requestStream: true }
const encoder = new TextEncoder()
await response('upstream-non-2xx', upstreamError, errorOptions)
// Use bytes for the BOM cases so Response.text() performs the transport UTF-8 decode.
await save('upstream-error-single-bom', encoder.encode('\uFEFF' + JSON.stringify(upstreamError)), jsonType, errorOptions)
await save('upstream-error-duplicate-bom', encoder.encode('\uFEFF\uFEFF' + JSON.stringify(upstreamError)), jsonType, errorOptions)
await save('upstream-error-js-whitespace-only', encoder.encode('\uFEFF\uFEFF\u00A0\u2029'), jsonType, errorOptions)
await save('upstream-error-nel-only', '\u0085', jsonType, errorOptions)
await save('upstream-error-nel-edges', '\u00A0 \u0085fixture upstream rejected\u0085 \u2028', jsonType, errorOptions)
await save('invalid-utf8-text', new Uint8Array([
  ...encoder.encode('{"id":"chatcmpl-fixture","model":"fixture-upstream","choices":[{"index":0,"message":{"role":"assistant","content":"bad'),
  0xC3, 0x28,
  ...encoder.encode('"},"finish_reason":"stop"}]}'),
]), jsonType)

await stream('stream-text', chunk([delta({ content: 'first' })]) + chunk([delta({ content: ' second' }, 'stop')]) + done, { matrixRow: streamRow('Text deltas') })
await stream('stream-thinking-before-text', chunk([delta({ reasoning_text: 'thinking', content: 'reply' }, 'stop')]) + done, { matrixRow: streamRow('Thinking deltas') })
await stream('stream-tool-args-before-id', chunk([toolDelta(0, '{"x":')]) + chunk([toolDelta(0, ' 4', 'call-1')]) + chunk([toolDelta(0, '}', undefined, 'lookup')]) + chunk([delta({}, 'tool_calls')]) + done, { matrixRow: streamRow('Sequential tool call deltas') })
await stream('stream-tool-missing-index', chunk([toolNoIndex('{"a":', 'call-1')]) + chunk([toolNoIndex('1}', undefined, 'lookup')]) + chunk([toolDelta(0, '{"b":2}', 'call-0', 'other')]) + chunk([delta({}, 'tool_calls')]) + done)
await stream('stream-tool-index-kinds',
  chunk([toolDelta(0, '{"zero":', 'call-zero')]) +
  chunk([toolNoIndex('{"missing":', 'call-missing')]) +
  chunk([toolNullIndex('{"null":', 'call-null')]) +
  chunk([toolDelta(0, undefined, undefined, 'zeroTool')]) +
  chunk([toolNoIndex(undefined, undefined, 'missingTool')]) +
  chunk([toolNullIndex(undefined, undefined, 'nullTool')]) +
  chunk([toolDelta(0, '1}')]) +
  chunk([toolNoIndex('2}')]) +
  chunk([toolNullIndex('3}')]) +
  chunk([delta({}, 'tool_calls')]) + done)
await stream('stream-parallel-lanes', chunk([toolDelta(1, '{', 'call-b', 'second')]) + chunk([toolDelta(0, '{', 'call-a', 'first')]) + chunk([delta({ tool_calls: [{ index: 0, function: { arguments: '"a":1}' } }, { index: 1, function: { arguments: '"b":2}' } }] }, 'tool_calls')]) + done, { matrixRow: streamRow('Interleaved tool call deltas across indexes') })
await stream('stream-text-after-tool', chunk([delta({ content: 'before' })]) + chunk([toolDelta(0, '{}', 'call-1', 'lookup')]) + chunk([delta({ content: 'after' })]) + chunk([toolDelta(1, '{}', 'call-2', 'echo')]) + done, { defaultStop: true })
await stream('stream-tool-delta-closes-unstarted-text', chunk([delta({ content: 'a' })]) + chunk([toolDelta(0, undefined, 'call-1')]) + chunk([delta({ content: 'b' })]) + chunk([toolDelta(0, '{}', undefined, 'lookup')]) + chunk([delta({}, 'tool_calls')]) + done)
await stream('stream-tool-delta-closes-started-text', chunk([delta({ content: 'a' })]) + chunk([toolDelta(0, '{}', 'call-1', 'lookup')]) + chunk([delta({ content: 'b' })]) + chunk([toolDelta(0, 'more')]) + chunk([delta({}, 'tool_calls')]) + done)
await stream('stream-tool-delta-closes-closed-lane', chunk([delta({ content: 'before' })]) + chunk([toolDelta(0, '{}', 'call-1', 'lookup')]) + chunk([delta({}, 'tool_calls')]) + chunk([delta({ content: 'after' })]) + chunk([toolDelta(0, 'more')]) + chunk([delta({ content: 'tail' })]) + chunk([delta({}, 'stop')]) + done)
await stream('stream-deep-ignored-extension', frame({ id: 'chatcmpl-fixture', model: 'fixture-upstream', choices: [delta({ content: 'nested ignored' }, 'stop')], ignored_extension: nestedIgnored() }) + done)
await stream('stream-lane-never-started', chunk([toolDelta(0, '{', 'call-1')]) + chunk([delta({ content: 'continue' })]) + done, { defaultStop: true })
await stream('stream-usage-only-first', chunk([], usage(91, 4, 17)) + chunk([delta({ content: 'first' })]) + done, { defaultStop: true })
await stream('stream-first-and-trailing-usage', chunk([delta({ content: 'text' }, 'stop')], usage(91, 17, 7)) + chunk([], usage(93, 18, 8)) + done)
await stream('stream-lowest-choice', chunk([delta({ content: 'later' }, 'length', 5), delta({ content: 'earlier' }, 'stop', 2)]) + done, { effects: { lossy_multiple_choices_ignored: 1 } })
await stream('stream-after-finish', chunk([delta({ content: 'before' }, 'stop')]) + chunk([delta({ content: 'after' })]) + done)
await stream('stream-done-only', done)
await stream('stream-eof', chunk([delta({ content: 'ends on EOF' }, 'length')]))
await stream('stream-default-stop', chunk([delta({ content: 'default' })]) + done, { matrixRow: streamRow('[DONE] without final finish chunk', 'Lossy'), defaultStop: true })
await stream('stream-unknown-finish', chunk([delta({ content: 'other' }, 'other')]) + done)
await stream('stream-surrogate-unknown-property', frame({ id: 'chatcmpl-fixture', model: 'fixture-upstream', choices: [delta({ content: 'text' }, 'stop')], [loneSurrogate]: 1 }) + done)
await stream('stream-surrogate-finish-reason', chunk([delta({ content: 'text' }, loneSurrogate)]) + done)
await stream('stream-mid-error', chunk([delta({ content: 'partial' })]), { failureKind: 'exception' })
await stream('stream-timeout', chunk([delta({ content: 'partial' })]), { failureKind: 'timeout' })
await stream('stream-client-abort', chunk([delta({ content: 'partial' })]), { failureKind: 'client-abort' })
await stream('stream-bad-json', chunk([delta({ content: 'partial' })]) + 'data: broken\n\n' + done)
await stream('stream-metadata', ': ignore\nid: 4\nevent: update\n' + chunk([delta({ content: 'text' })]) + 'retry: 12\n\n' + done, { defaultStop: true })
await stream('stream-crlf', (chunk([delta({ content: 'text' })]) + done).replaceAll('\n', '\r\n'), { defaultStop: true })
await stream('stream-invalid-utf8', new Uint8Array([
  ...encoder.encode('data: {"id":"chatcmpl-fixture","model":"fixture-upstream","choices":[{"index":0,"delta":{"content":"bad'),
  0xC3, 0x28,
  ...encoder.encode('"}}]}\n\n'),
  ...encoder.encode(chunk([delta({ content: ' after' }, 'stop')])),
  ...encoder.encode(done),
]))
await stream('stream-content-after-done-ignored', chunk([delta({ content: 'included' })]) + done + chunk([delta({ content: 'ignored' })]), { defaultStop: true })
await stream('stream-js-whitespace-done', chunk([delta({ content: 'included' })]) + 'data:\u00a0[DONE]\n\n' + chunk([delta({ content: 'ignored' })]), { defaultStop: true })
await stream('conversation-text-escapes', chunk([delta({ reasoning_text: '\uD800\u0001', content: 'caf\u00e9 🚀 " \\ \u2028\u2029' })]) + chunk([toolDelta(3, '{"s":"\\ud800"}', 'call-1', 'lookup')]) + done, { defaultStop: true })
await stream('stream-content-filter', chunk([delta({ content: 'partial' }, 'content_filter')]) + done, { effects: { lossy_content_filter_mapped_to_refusal: 1 } })
await response('stream-json-body', finiteReply, { requestStream: true })
run.finish()
