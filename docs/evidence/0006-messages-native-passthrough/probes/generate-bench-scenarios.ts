import fs from 'node:fs'
import path from 'node:path'
import { normalizeAnthropicRequestContext } from 'file:///Q:/repos/ghc-proxy/src/core/capi/request-context.ts'
import { processAnthropicBetaHeader } from 'file:///Q:/repos/ghc-proxy/src/transform/beta-headers.ts'
import { modelCache } from 'file:///Q:/repos/ghc-proxy/src/state/model-cache.ts'
import { rewriteModel } from 'file:///Q:/repos/ghc-proxy/src/transform/model-rewrite.ts'
import {
  convertEnabledThinkingToAdaptive,
  filterThinkingBlocksForNativeMessages,
  sanitizeOutputConfig,
  reduceOutputFormatForNativeMessages,
  sanitizeExclusiveSamplingParams,
  sanitizeCacheControl,
} from 'file:///Q:/repos/ghc-proxy/src/transform/sanitize.ts'
import { clampMessagesOutputTokens } from 'file:///Q:/repos/ghc-proxy/src/transform/parameter-filter.ts'
import { sanitizeNativeMessagesPayloadForCopilot } from 'file:///Q:/repos/ghc-proxy/src/routes/messages/strategies/native-messages.ts'

const catalog = [
  {
    id: 'claude-opus-5.5',
    vendor: 'Anthropic',
    name: 'Claude Opus 5.5',
    supported_endpoints: ['/chat/completions', '/v1/messages', '/responses'],
    capabilities: {
      supports: {
        tool_calls: true,
        vision: true,
        adaptive_thinking: true,
        structured_outputs: true,
        reasoning_effort: ['low', 'medium', 'high'],
      },
      limits: { max_output_tokens: 32000 },
    },
  },
]

function pad(text, length) {
  return text + 'x'.repeat(Math.max(0, length - text.length))
}

function buildRequest(stream) {
  const tools = []
  for (let i = 0; i < 30; i++) {
    const tool = {
      name: `tool_${String(i).padStart(2, '0')}`,
      description: pad(`Tool number ${i} for the Claude Code shaped messages benchmark. `, 900),
      input_schema: {
        type: 'object',
        properties: {
          query: { type: 'string', description: 'search query' },
          limit: { type: 'number', description: 'result limit' },
          path: { type: 'string', description: 'workspace path' },
        },
        required: ['query'],
        additionalProperties: false,
      },
    }
    if (i === 2) tool.cache_control = { type: 'ephemeral', ttl: '1h' }
    tools.push(tool)
  }

  const messages = []
  for (let i = 0; i < 40; i++) {
    if (i % 2 === 0) {
      const blocks = []
      let text = pad(`User turn ${i}: inspect the repository state and report findings. `, 900)
      if (i === 0) {
        text += ' __SUBAGENT_MARKER__{"agent_id":"bench-agent","session_id":"bench-session","agent_type":"task"}'
      }
      blocks.push({ type: 'text', text })
      if (i === 10) blocks[0].cache_control = { type: 'ephemeral', ttl: '1h' }
      if (i === 4) {
        blocks.push({
          type: 'tool_result',
          tool_use_id: 'toolu_bench_01',
          content: [{ type: 'text', text: pad('tool result payload ', 300) }],
        })
      }
      messages.push({ role: 'user', content: blocks })
    } else {
      const blocks = []
      if (i === 1) {
        blocks.push({
          type: 'thinking',
          thinking: pad('Consider the repository layout and the tool outputs. ', 500),
          signature: 'sig_bench_0123456789abcdef',
        })
      } else if (i === 3) {
        blocks.push({ type: 'thinking', thinking: 'Thinking...', signature: 'sig_bench_placeholder' })
      } else if (i === 5) {
        blocks.push({ type: 'thinking', thinking: 'cm1#discarded block', signature: 'cm1#bench' })
      }
      blocks.push({ type: 'text', text: pad(`Assistant turn ${i}: analysis and next step. `, 900) })
      if (i === 3) {
        blocks.push({ type: 'tool_use', id: 'toolu_bench_01', name: 'tool_00', input: { query: 'status' } })
      }
      messages.push({ role: 'assistant', content: blocks })
    }
  }

  const request = {
    model: 'claude-opus-5.5',
    max_tokens: 32000,
    stream,
    system: [
      { type: 'text', text: 'PAD', cache_control: { type: 'ephemeral', ttl: '1h' } },
      { type: 'text', text: 'You are Claude Code operating on a local repository.' },
    ],
    tools,
    messages,
  }
  return request
}

function fitRequest(request, targetBytes) {
  const placeholder = 'PAD'
  const withPlaceholder = JSON.stringify(request)
  const baseBytes = Buffer.byteLength(withPlaceholder, 'utf8')
  const delta = targetBytes - baseBytes
  request.system[0].text = pad(placeholder, placeholder.length + delta)
  const final = JSON.stringify(request)
  const actual = Buffer.byteLength(final, 'utf8')
  if (actual !== targetBytes) throw new Error(`request length ${actual} != ${targetBytes}`)
  return final
}

function oracleUpstream(requestJson) {
  modelCache.cacheModels({ data: structuredClone(catalog) })
  const payload = JSON.parse(requestJson)
  const headers = new Headers()
  const ctx = normalizeAnthropicRequestContext(payload, headers)
  const rw = rewriteModel(payload.model)
  payload.model = rw.model
  const model = modelCache.findById(payload.model)
  const effects = []
  if (convertEnabledThinkingToAdaptive(payload, model)) effects.push('messages.thinking_adapted')
  const filtered = filterThinkingBlocksForNativeMessages(payload)
  if (filtered > 0) effects.push(`messages.thinking_blocks_filtered:${filtered}`)
  if (sanitizeOutputConfig(payload, model)) effects.push('messages.output_config_sanitized')
  if (reduceOutputFormatForNativeMessages(payload)) effects.push('messages.output_format_reduced')
  if (sanitizeExclusiveSamplingParams(payload)) effects.push('messages.sampling_filtered')
  const cacheCount = sanitizeCacheControl(payload)
  if (cacheCount > 0) effects.push(`messages.cache_control_sanitized:${cacheCount}`)
  if (clampMessagesOutputTokens(payload, model)) effects.push('messages.output_tokens_lowered')
  const sanitized = sanitizeNativeMessagesPayloadForCopilot(payload)
  const expectedHeaders = { 'X-Initiator': 'agent' }
  if (ctx.interactionType) expectedHeaders['X-Interaction-Type'] = ctx.interactionType
  if (ctx.agentTaskId) expectedHeaders['X-Agent-Task-Id'] = ctx.agentTaskId
  if (ctx.parentAgentTaskId) expectedHeaders['X-Parent-Agent-Id'] = ctx.parentAgentTaskId
  if (ctx.clientSessionId) expectedHeaders['X-Client-Session-Id'] = ctx.clientSessionId
  if (ctx.interactionId) expectedHeaders['X-Interaction-Id'] = ctx.interactionId
  if (ctx.clientMachineId) expectedHeaders['X-Client-Machine-Id'] = ctx.clientMachineId
  const beta = processAnthropicBetaHeader(headers.get('anthropic-beta'))
  if (beta) expectedHeaders['anthropic-beta'] = beta
  return { body: JSON.stringify(sanitized), effects: [...new Set(effects)], expectedHeaders }
}

const root = 'Q:/repos/ghcp-wt/g0006/bench/scenarios'

function writeScenario(name, stream) {
  const dir = path.join(root, name)
  fs.mkdirSync(dir, { recursive: true })
  const requestJson = fitRequest(buildRequest(stream), 200 * 1024)
  fs.writeFileSync(path.join(dir, 'request.json'), requestJson + '\n')
  const oracle = oracleUpstream(requestJson)
  fs.writeFileSync(path.join(dir, 'upstream.messages.json'), oracle.body)
  fs.writeFileSync(path.join(dir, 'upstream.messages.oracle.json'), oracle.body)
  const meta = {
    inboundHeaders: {},
    catalog,
    expectedHeaders: oracle.expectedHeaders,
    expectedEffects: oracle.effects,
    oracleStatus: 200,
    sources: [
      'src/core/capi/request-context.ts',
      'src/routes/messages/strategies/native-messages.ts',
      'src/transform/sanitize.ts',
      'src/transform/parameter-filter.ts',
    ],
    deltas: [],
  }
  fs.writeFileSync(path.join(dir, 'upstream.messages.meta.json'), JSON.stringify(meta, null, 2) + '\n')
  console.log(name, 'request bytes', Buffer.byteLength(requestJson), 'upstream bytes', Buffer.byteLength(oracle.body), 'effects', oracle.effects)
}

writeScenario('s3', false)
writeScenario('s4', true)

// S3: non-stream Messages response.
const s3Dir = path.join(root, 's3')
fs.mkdirSync(s3Dir, { recursive: true })
const s3Response = {
  id: 'msg_mock_s3',
  type: 'message',
  role: 'assistant',
  model: 'claude-opus-5.5',
  content: [
    { type: 'text', text: 'The deterministic messages response for scenario S3.' },
  ],
  stop_reason: 'end_turn',
  stop_sequence: null,
  usage: { input_tokens: 2048, output_tokens: 128 },
}
fs.writeFileSync(path.join(s3Dir, 'response.json'), JSON.stringify(s3Response) + '\n')

// S4: 200 stream events.
const s4Dir = path.join(root, 's4')
fs.mkdirSync(s4Dir, { recursive: true })
const events = []
events.push(['message_start', { type: 'message_start', message: { id: 'msg_mock_s4', type: 'message', role: 'assistant', model: 'claude-opus-5.5', content: [], stop_reason: null, stop_sequence: null, usage: { input_tokens: 2048, output_tokens: 0 } } }])
events.push(['content_block_start', { type: 'content_block_start', index: 0, content_block: { type: 'text', text: '' } }])
for (let i = 0; i < 195; i++) {
  events.push(['content_block_delta', { type: 'content_block_delta', index: 0, delta: { type: 'text_delta', text: `tok-${String(i).padStart(3, '0')}-payload-xyz` } }])
}
events.push(['content_block_stop', { type: 'content_block_stop', index: 0 }])
events.push(['message_delta', { type: 'message_delta', delta: { stop_reason: 'end_turn', stop_sequence: null }, usage: { output_tokens: 128 } }])
events.push(['message_stop', { type: 'message_stop' }])
if (events.length !== 200) throw new Error(`events ${events.length}`)
const sse = events.map(([event, data]) => `event: ${event}\ndata: ${JSON.stringify(data)}\n\n`).join('')
fs.writeFileSync(path.join(s4Dir, 'response.sse'), sse)
console.log('s3 response.json', fs.statSync(path.join(s3Dir, 'response.json')).size, 's4 response.sse', Buffer.byteLength(sse), 'events', events.length)

const scenariosPath = path.join(root, 'scenarios.json')
const scenarios = JSON.parse(fs.readFileSync(scenariosPath, 'utf8'))
const existing = scenarios.scenarios.filter((s) => s.id !== 'S3' && s.id !== 'S4')
existing.push({
  id: 'S3',
  title: 'messages non-stream, 200 KB request',
  client_protocol: 'anthropic-messages',
  upstream_wire: 'copilot-messages',
  mode: 'non-stream',
  request: 's3/request.json',
  response: 's3/response.json',
  stage: 'pre-parity',
})
existing.push({
  id: 'S4',
  title: 'messages stream, 200 events',
  client_protocol: 'anthropic-messages',
  upstream_wire: 'copilot-messages',
  mode: 'stream',
  request: 's4/request.json',
  response: 's4/response.sse',
  stage: 'pre-parity',
})
scenarios.scenarios = existing
fs.writeFileSync(scenariosPath, JSON.stringify(scenarios, null, 2) + '\n')
console.log('scenarios updated')
