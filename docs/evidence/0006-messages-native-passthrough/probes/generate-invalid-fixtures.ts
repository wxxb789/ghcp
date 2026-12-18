import fs from 'node:fs'
import path from 'node:path'
import { parseAnthropicMessagesPayload } from 'file:///Q:/repos/ghc-proxy/src/ingest/validation/anthropic-messages.ts'

const dir = 'Q:/repos/ghcp-wt/g0006/tests/Ghcp.CodecTests/Fixtures/AnthropicMessagesProtocol/invalid'
fs.mkdirSync(dir, { recursive: true })

const base = { model: 'claude-opus-5.5', messages: [{ role: 'user', content: 'hi' }], max_tokens: 16 }
const with_ = (extra) => ({ ...base, ...extra })
const cases = {
  'model-missing': { messages: base.messages, max_tokens: 16 },
  'model-empty': with_({ model: '' }),
  'model-number': with_({ model: 5 }),
  'messages-missing': { model: base.model, max_tokens: 16 },
  'messages-empty': with_({ messages: [] }),
  'messages-not-array': with_({ messages: 'hi' }),
  'message-not-object': with_({ messages: [5] }),
  'message-role-invalid': with_({ messages: [{ role: 'bogus', content: 'x' }] }),
  'message-content-invalid': with_({ messages: [{ role: 'user', content: 5 }] }),
  'message-content-missing': with_({ messages: [{ role: 'user' }] }),
  'user-unknown-block': with_({ messages: [{ role: 'user', content: [{ type: 'bogus' }] }] }),
  'user-text-block-number': with_({ messages: [{ role: 'user', content: [{ type: 'text', text: 1 }] }] }),
  'assistant-document-block': with_({ messages: [{ role: 'assistant', content: [{ type: 'document', source: {} }] }] }),
  'assistant-thinking-missing-text': with_({ messages: [{ role: 'assistant', content: [{ type: 'thinking' }] }] }),
  'assistant-thinking-float-budget': with_({ thinking: { type: 'enabled', budget_tokens: 1.5 } }),
  'assistant-thinking-zero-budget': with_({ thinking: { type: 'enabled', budget_tokens: 0 } }),
  'thinking-budget-too-small-safe-int': with_({ thinking: { type: 'enabled', budget_tokens: -9007199254740992 } }),
  'assistant-thinking-missing-budget': with_({ thinking: { type: 'enabled' } }),
  'thinking-not-object': with_({ thinking: 'adaptive' }),
  'user-image-missing-source': with_({ messages: [{ role: 'user', content: [{ type: 'image' }] }] }),
  'user-image-bad-media': with_({ messages: [{ role: 'user', content: [{ type: 'image', source: { type: 'base64', media_type: 'image/bmp', data: 'x' } }] }] }),
  'user-image-empty-data': with_({ messages: [{ role: 'user', content: [{ type: 'image', source: { type: 'base64', media_type: 'image/png', data: '' } }] }] }),
  'user-search-empty-content': with_({ messages: [{ role: 'user', content: [{ type: 'search_result', source: 's', title: 't', content: [] }] }] }),
  'user-search-missing-title': with_({ messages: [{ role: 'user', content: [{ type: 'search_result', source: 's', content: [{ type: 'text', text: 'x' }] }] }] }),
  'user-document-missing-source': with_({ messages: [{ role: 'user', content: [{ type: 'document' }] }] }),
  'user-tool-result-missing-id': with_({ messages: [{ role: 'user', content: [{ type: 'tool_result', content: 'x' }] }] }),
  'user-tool-result-bad-is-error': with_({ messages: [{ role: 'user', content: [{ type: 'tool_result', tool_use_id: 't', content: 'x', is_error: 'no' }] }] }),
  'user-tool-reference-rejected': with_({ messages: [{ role: 'user', content: [{ type: 'tool_result', tool_use_id: 't', content: [{ type: 'tool_reference', tool_name: 'x' }] }] }] }),
  'user-tool-reference-missing-name': with_({ messages: [{ role: 'user', content: [{ type: 'tool_result', tool_use_id: 't', content: [{ type: 'tool_reference' }] }] }] }),
  'user-server-result-missing-content': with_({ messages: [{ role: 'user', content: [{ type: 'web_search_tool_result', tool_use_id: 't' }] }] }),
  'user-server-result-bad-type': with_({ messages: [{ role: 'user', content: [{ type: 'bogus_tool_result', tool_use_id: 't', content: null }] }] }),
  'system-null': with_({ system: null }),
  'system-number': with_({ system: 5 }),
  'system-block-text-number': with_({ system: [{ type: 'text', text: 5 }] }),
  'system-message-tool-addition-missing-tool': with_({ messages: [{ role: 'system', content: [{ type: 'tool_addition' }] }] }),
  'system-tool-addition-name-empty': with_({ messages: [{ role: 'system', content: [{ type: 'tool_addition', tool: { type: 'advisor', name: '' } }] }] }),
  'system-tool-addition-server-name-empty': with_({ messages: [{ role: 'system', content: [{ type: 'tool_addition', tool: { type: 'advisor', server_name: '' } }] }] }),
  'system-tool-removal-name-empty': with_({ messages: [{ role: 'system', content: [{ type: 'tool_removal', tool: { type: 'advisor', name: '' } }] }] }),
  'system-tool-removal-server-name-empty': with_({ messages: [{ role: 'system', content: [{ type: 'tool_removal', tool: { type: 'advisor', server_name: '' } }] }] }),
  'metadata-null': with_({ metadata: null }),
  'metadata-user-id-number': with_({ metadata: { user_id: 1 } }),
  'stop-null': with_({ stop_sequences: null }),
  'stream-null': with_({ stream: null }),
  'stream-string': with_({ stream: 'true' }),
  'temperature-null': with_({ temperature: null }),
  'temperature-negative': with_({ temperature: -1 }),
  'temperature-high': with_({ temperature: 3 }),
  'temperature-string': with_({ temperature: 'x' }),
  'top-p-high': with_({ top_p: 2 }),
  'top-k-zero': with_({ top_k: 0 }),
  'top-k-float': with_({ top_k: 1.5 }),
  'tools-null': with_({ tools: null }),
  'tools-not-array': with_({ tools: {} }),
  'tool-bad-empty': with_({ tools: [{}] }),
  'tool-bad-schema-type': with_({ tools: [{ name: 't', input_schema: { type: 'string' } }] }),
  'tool-builtin-no-schema': with_({ tools: [{ type: 'web_search_20250305' }] }),
  'tool-custom-no-name': with_({ tools: [{ type: 'custom', input_schema: { type: 'object' } }] }),
  'tool-description-null': with_({ tools: [{ name: 't', description: null, input_schema: {} }] }),
  'tool-type-number': with_({ tools: [{ type: 5, name: 't', input_schema: {} }] }),
  'tool-name-aborts-refine': with_({ tools: [{ name: 1 }] }),
  'tool-choice-string': with_({ tool_choice: 'auto' }),
  'tool-choice-object-bad': with_({ tool_choice: { type: 'tool', name: 1 } }),
  'tool-choice-tool-empty-name': with_({ tool_choice: { type: 'tool', name: '' } }),
  'tool-choice-undeclared': with_({ tool_choice: { type: 'tool', name: 'nope' } }),
  'tool-choice-no-name': with_({ tool_choice: { type: 'tool' } }),
  'output-config-null': with_({ output_config: null }),
  'output-config-format-null': with_({ output_config: { format: null } }),
  'output-config-format-missing': with_({ output_config: { format: {} } }),
  'output-config-format-extra': with_({ output_config: { format: { type: 'json_schema', schema: {}, extra: 1 } } }),
  'output-config-format-multi-extra': with_({ output_config: { format: { type: 'json_schema', schema: {}, a: 1, b: 2 } } }),
  'output-config-format-both': with_({ output_config: { format: { type: 'bad', schema: 1, a: 1, b: 2 } } }),
  'output-config-format-array-schema': with_({ output_config: { format: { type: 'json_schema', schema: [] } } }),
  'output-config-format-name-empty': with_({ output_config: { format: { type: 'json_schema', schema: {}, name: '' } } }),
  'output-config-format-description-number': with_({ output_config: { format: { type: 'json_schema', schema: {}, description: 1 } } }),
  'output-config-format-strict-null': with_({ output_config: { format: { type: 'json_schema', schema: {}, strict: null } } }),
  'output-config-effort-invalid': with_({ output_config: { effort: 'huge' } }),
  'output-config-effort-number': with_({ output_config: { effort: 5 } }),
  'service-tier-invalid': with_({ service_tier: 'priority' }),
  'max-tokens-missing': { model: base.model, messages: base.messages },
  'max-tokens-negative': with_({ max_tokens: -1 }),
  'max-tokens-float': with_({ max_tokens: 1.5 }),
  'max-tokens-null': with_({ max_tokens: null }),
  'max-tokens-too-big': with_({ max_tokens: 9007199254740992 }),
  'max-tokens-too-small-safe-int': with_({ max_tokens: -9007199254740992 }),
  'order-base-fields': { model: '', messages: base.messages, max_tokens: 1, service_tier: 'priority' },
  'order-missing-messages': { model: '', service_tier: 'priority' },
  'order-refine-after-max': with_({ max_tokens: -1, tool_choice: { type: 'tool', name: 'nope' } }),
  'order-refine-skipped-type': with_({ temperature: 'x', tool_choice: { type: 'tool', name: 'nope' } }),
  'order-refine-skipped-enum': with_({ service_tier: 'priority', tool_choice: { type: 'tool', name: 'nope' } }),
  'order-refine-runs-nonabort': with_({ model: '', temperature: 9, tool_choice: { type: 'tool', name: 'nope' } }),
  'root-array': [],
  'root-string': 'hello',
  'empty-object': {},
}

let count = 0
for (const [name, obj] of Object.entries(cases)) {
  let oracle
  try {
    parseAnthropicMessagesPayload(structuredClone(obj))
    console.error('UNEXPECTED SUCCESS', name)
    continue
  } catch (e) {
    oracle = e.body
    if (!oracle || !oracle.error || !oracle.error.details) {
      console.error('BAD ERROR', name, e)
      continue
    }
  }
  const text = JSON.stringify(obj)
  fs.writeFileSync(path.join(dir, `${name}.in.json`), text)
  fs.writeFileSync(path.join(dir, `${name}.oracle.json`), JSON.stringify(oracle))
  fs.writeFileSync(path.join(dir, `${name}.error.json`), JSON.stringify(oracle))
  const meta = {
    contentType: 'application/json',
    kind: 'validation',
    oracleStatus: 400,
    expectedStatus: 400,
    sources: ['src/ingest/validation/anthropic-messages.ts:16-321', 'src/ingest/validation/shared.ts:122-229'],
    deltas: [],
  }
  fs.writeFileSync(path.join(dir, `${name}.meta.json`), JSON.stringify(meta, null, 2) + '\n')
  count++
}
console.log('wrote', count)
