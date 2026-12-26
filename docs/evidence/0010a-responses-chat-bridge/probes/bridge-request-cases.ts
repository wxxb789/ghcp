// Request-direction helpers and R1/R2/R3 case inputs for generate-responses-bridge.ts.
import {
  grokModel, lowMediumModel, mainModel, model, noEffortModel, noParallelModel, noStreamModel,
  noToolsModel, noStructuredModel, noVisionModel,
} from './reference-server'

const marker = '<system-reminder>\nSubagentStart hook additional context: __SUBAGENT_MARKER__{"session_id":"subagent-session-1","agent_id":"subagent-agent-1","agent_type":"opencode-subagent"}\n</system-reminder>'

const user = (text: string) => ({ type: 'message', role: 'user', content: text })
const assistant = (text: string) => ({ type: 'message', role: 'assistant', content: text })
const fnTool = (name = 'lookup', extra: Record<string, unknown> = {}) => ({
  type: 'function', name, description: 'Look a fixture up.',
  parameters: { type: 'object', properties: { query: { type: 'string' } }, required: ['query'] },
  ...extra,
})
const customTool = (name = 'write_note', extra: Record<string, unknown> = {}) => ({
  type: 'custom', name, description: 'Write a note.', ...extra,
})
const call = (callId = 'call_1', name = 'lookup', args = '{"query":"q"}', extra: Record<string, unknown> = {}) => ({
  type: 'function_call', call_id: callId, name, arguments: args, ...extra,
})
const output = (callId = 'call_1', out: unknown = 'ok', extra: Record<string, unknown> = {}) => ({
  type: 'function_call_output', call_id: callId, output: out, ...extra,
})
const customCall = (callId = 'call_1', name = 'write_note', input = 'note', extra: Record<string, unknown> = {}) => ({
  type: 'custom_tool_call', call_id: callId, name, input, ...extra,
})
const customOutput = (callId = 'call_1', out = 'ok', extra: Record<string, unknown> = {}) => ({
  type: 'custom_tool_call_output', call_id: callId, output: out, ...extra,
})
const imageBlock = (extra: Record<string, unknown> = {}) => ({
  type: 'input_image', image_url: 'data:image/png;base64,iVBORw0KGgoAAAANSUhEUg==', detail: 'low', ...extra,
})

type Expectation =
  | { kind: 'body', effects?: Record<string, number> }
  | { kind: 'validator', effects?: Record<string, number> }
  | { kind: 'error', effects?: Record<string, number> }

const base = (over: Record<string, unknown> = {}) => ({
  model: mainModel, store: false, input: [user('hello')], ...over,
})

const stableHash = (value: string) => {
  let hash = 2166136261
  for (let index = 0; index < value.length; index++) {
    hash ^= value.charCodeAt(index)
    hash = Math.imul(hash, 16777619)
  }
  return (hash >>> 0).toString(36)
}
const collisionLong = 'z'.repeat(70)
const collisionKey = `function\u0000\u0000${collisionLong}`
const collisionSuffix = `_${stableHash(collisionKey)}`
const collisionBounded = `${collisionLong.slice(0, 64 - collisionSuffix.length)}${collisionSuffix}`

export const buildCases = (APPLY_PATCH_LARK_GRAMMAR: string): { name: string, payload: Record<string, unknown>, expectation?: Expectation, config?: Record<string, unknown>, headers?: Record<string, string> }[] => [
  // ---- R1 ----
  { name: 'unknown-payload-key', payload: base({ unexpected: true }) },
  { name: 'background-true', payload: base({ background: true }) },
  { name: 'conversation', payload: base({ conversation: 'conv_1' }) },
  { name: 'previous-response-id', payload: base({ previous_response_id: 'resp_1' }) },
  { name: 'store-absent', payload: { model: mainModel, input: [user('hello')] } },
  { name: 'store-null', payload: { model: mainModel, store: null, input: [user('hello')] } },
  { name: 'store-true', payload: { model: mainModel, store: true, input: [user('hello')] } },
  { name: 'prompt-unsupported', payload: base({ prompt: { id: 'pmpt_fixture' } }) },
  { name: 'max-tool-calls', payload: base({ max_tool_calls: 2 }) },
  { name: 'safety-identifier', payload: base({ safety_identifier: 'safety-fixture' }) },
  { name: 'prompt-cache-options', payload: base({ prompt_cache_options: { mode: 'explicit' } }) },
  { name: 'prompt-cache-retention', payload: base({ prompt_cache_retention: '24h' }) },
  { name: 'truncation-auto', payload: base({ truncation: 'auto' }) },
  { name: 'context-management-nonempty', payload: base({ context_management: [{ type: 'compaction', compact_threshold: 100 }] }) },
  { name: 'context-management-empty', payload: base({ context_management: [] }) },
  { name: 'service-tier', payload: base({ service_tier: 'priority' }) },
  { name: 'client-metadata', payload: base({ client_metadata: { origin: 'fixture' } }), expectation: { kind: 'body', effects: { lossy_client_metadata_omitted: 1 } } },
  { name: 'prompt-cache-key', payload: base({ prompt_cache_key: 'cache-key' }), expectation: { kind: 'body', effects: { lossy_prompt_cache_key: 1 } } },
  { name: 'stream-options-include-obfuscation', payload: base({ stream: true, stream_options: { include_obfuscation: true } }), expectation: { kind: 'body', effects: { lossy_stream_obfuscation: 1 } } },
  { name: 'stream-options-unknown-key', payload: base({ stream_options: { unexpected: true } }) },
  { name: 'reasoning-summary', payload: base({ reasoning: { summary: 'auto' } }), expectation: { kind: 'body', effects: { lossy_reasoning_summary: 1 } } },
  { name: 'reasoning-generate-summary', payload: base({ reasoning: { summary: 'auto', generate_summary: 'detailed' } }), expectation: { kind: 'body', effects: { 'deprecated_field_upgraded:reasoning.generate_summary': 1, lossy_reasoning_summary: 1 } } },
  { name: 'reasoning-unknown-key', payload: base({ reasoning: { effort: 'low', unexpected: 'x' } }) },
  { name: 'include-encrypted-content', payload: base({ include: ['reasoning.encrypted_content'] }), expectation: { kind: 'body', effects: { lossy_reasoning_include: 1 } } },
  { name: 'include-other', payload: base({ include: ['file_search_call.results'] }) },
  { name: 'text-verbosity', payload: base({ text: { format: { type: 'text' }, verbosity: 'low' } }), expectation: { kind: 'body', effects: { lossy_text_verbosity: 1 } } },
  { name: 'text-unknown-key', payload: base({ text: { format: { type: 'text' }, unexpected: 'x' } }) },
  { name: 'top-k-validator-first', payload: base({ top_k: 5 }), expectation: { kind: 'validator' } },
  { name: 'metadata-echo', payload: base({ metadata: { fixture: 'value' } }) },
  { name: 'user-forwarded', payload: base({ user: 'user-fixture' }) },
  { name: 'temperature-top-p', payload: base({ temperature: 0.4, top_p: 0.8 }) },
  { name: 'max-output-tokens-value', payload: base({ max_output_tokens: 256 }) },
  { name: 'max-output-tokens-absent', payload: base() },
  { name: 'max-output-tokens-null', payload: base({ max_output_tokens: null }) },
  { name: 'parallel-tool-calls-false', payload: base({ parallel_tool_calls: false }) },
  { name: 'stream-null', payload: base({ stream: null }) },
  { name: 'model-resolved-writeback', payload: base() },
  { name: 'effort-advertised', payload: base({ reasoning: { effort: 'high' } }) },
  { name: 'effort-clamped', payload: base({ model: lowMediumModel, reasoning: { effort: 'high' } }), expectation: { kind: 'body', effects: { 'responses.reasoning_effort_lowered': 1 } } },
  { name: 'effort-unadvertised', payload: base({ model: noEffortModel, reasoning: { effort: 'high' } }) },
  { name: 'effort-none-advertised', payload: base({ reasoning: { effort: 'none' } }) },
  { name: 'effort-grok-none', payload: base({ model: grokModel, reasoning: { effort: 'none' } }), expectation: { kind: 'body', effects: { 'responses.reasoning_effort_lowered': 1 } } },
  { name: 'unsupported-tool-calls', payload: base({ model: noToolsModel, tools: [fnTool()] }) },
  { name: 'unsupported-parallel-tool-calls', payload: base({ model: noParallelModel, parallel_tool_calls: true }) },
  { name: 'unsupported-parallel-history-batch', payload: base({ model: noParallelModel, input: [user('hello'), call('call_1'), call('call_2', 'lookup', '{"query":"b"}')] }) },
  { name: 'unsupported-streaming', payload: base({ model: noStreamModel, stream: true }) },
  { name: 'unsupported-vision', payload: base({ model: noVisionModel, input: [{ type: 'message', role: 'user', content: [imageBlock({ detail: 'low' })] }] }) },
  { name: 'unsupported-structured-output-json-schema', payload: base({ model: noStructuredModel, text: { format: { type: 'json_schema', name: 'schema', schema: { type: 'object' } } } }) },
  { name: 'unsupported-structured-output-tool-strict', payload: base({ model: noStructuredModel, tools: [fnTool('lookup', { strict: true })] }) },
  { name: 'json-object-without-structured-outputs', payload: base({ model: noStructuredModel, text: { format: { type: 'json_object' } } }) },
  { name: 'text-format-text', payload: base({ text: { format: { type: 'text' } } }) },
  { name: 'text-format-json-object', payload: base({ text: { format: { type: 'json_object' } } }) },
  { name: 'text-format-json-schema', payload: base({ text: { format: { type: 'json_schema', name: 'fixture_schema', schema: { type: 'object', properties: { value: { type: 'string' } }, required: ['value'] } } } }) },
  { name: 'text-format-json-schema-description-strict', payload: base({ text: { format: { type: 'json_schema', name: 'fixture_schema', description: 'A schema.', strict: true, schema: { type: 'object' } } } }) },
  { name: 'text-format-json-schema-missing-name', payload: base({ text: { format: { type: 'json_schema', schema: { type: 'object' } } } }), expectation: { kind: 'validator' } },
  { name: 'text-format-json-schema-invalid-schema', payload: base({ text: { format: { type: 'json_schema', name: 'fixture_schema', schema: [] } } }), expectation: { kind: 'validator' } },

  // ---- R2 ----
  { name: 'input-absent', payload: { model: mainModel, store: false, instructions: 'Lead.' } },
  { name: 'input-string', payload: { model: mainModel, store: false, input: 'Hello.' } },
  {
    name: 'subagent-marker-stripped',
    payload: {
      model: mainModel, store: false,
      instructions: `Lead.\n${marker}`,
      input: [
        { type: 'message', role: 'user', content: [{ type: 'input_text', text: 'Before.' }, { type: 'input_text', text: marker }, { type: 'output_text', text: 'After.' }] },
        { type: 'message', role: 'assistant', content: [{ type: 'output_text', text: marker }] },
      ],
    },
  },
  {
    name: 'subagent-marker-headers',
    payload: { model: mainModel, store: false, input: `Hello.\n${marker}` },
    headers: { 'x-session-id': 'root-session-1', 'x-interaction-type': 'conversation-user' },
  },
  { name: 'message-text', payload: base({ input: [user('hello'), assistant('reply'), { type: 'message', role: 'system', content: 'sys' }, { type: 'message', role: 'developer', content: 'dev' }] }) },
  { name: 'message-content-blocks', payload: base({ input: [{ type: 'message', role: 'user', content: [{ type: 'input_text', text: 'Look.' }, imageBlock({ detail: 'high' })] }] }) },
  { name: 'message-empty-content', payload: base({ input: [{ type: 'message', role: 'user', content: [] }] }) },
  { name: 'message-status-in-progress', payload: base({ input: [user('hello'), { ...assistant('reply'), status: 'in_progress' }] }) },
  { name: 'message-status-incomplete', payload: base({ input: [{ ...assistant('reply'), status: 'incomplete' }] }) },
  { name: 'message-status-other', payload: base({ input: [{ ...assistant('reply'), status: 'failed' }] }), expectation: { kind: 'body', effects: { lossy_message_status: 1 } } },
  { name: 'message-id', payload: base({ input: [{ ...assistant('reply'), id: 'msg_fixture' }] }), expectation: { kind: 'body', effects: { lossy_response_item_metadata: 1 } } },
  { name: 'message-annotations-logprobs', payload: base({ input: [{ ...assistant('reply'), annotations: [{ type: 'url_citation', url: 'https://example.com', title: 'T' }], logprobs: [{ token: 'reply' }] }] }), expectation: { kind: 'body', effects: { lossy_response_item_metadata: 2 } } },
  { name: 'message-phase-assistant', payload: base({ input: [user('hello'), { ...assistant('reply'), phase: 'commentary' }] }) },
  { name: 'message-phase-user', payload: base({ input: [{ ...user('hello'), phase: 'commentary' }] }), expectation: { kind: 'body', effects: { lossy_message_phase: 1 } } },
  { name: 'message-role-developer', payload: base({ input: [{ type: 'message', role: 'developer', content: 'dev' }] }) },
  { name: 'message-role-system', payload: base({ input: [{ type: 'message', role: 'system', content: 'sys' }] }) },
  { name: 'message-refusal', payload: base({ input: [{ type: 'message', role: 'assistant', content: [{ type: 'refusal', refusal: 'No.' }] }] }), expectation: { kind: 'body', effects: { lossy_refusal_content: 1 } } },
  { name: 'message-unknown-key', payload: base({ input: [{ ...assistant('reply'), unexpected: true }] }) },
  { name: 'image-data-url', payload: base({ input: [{ type: 'message', role: 'user', content: [imageBlock()] }] }) },
  { name: 'image-http-url', payload: base({ input: [{ type: 'message', role: 'user', content: [{ type: 'input_image', image_url: 'https://example.com/image.png' }] }] }) },
  { name: 'image-file-id', payload: base({ input: [{ type: 'message', role: 'user', content: [{ type: 'input_image', file_id: 'file_1' }] }] }) },
  { name: 'image-bad-url', payload: base({ input: [{ type: 'message', role: 'user', content: [{ type: 'input_image', image_url: 'ftp://example.com/a.png' }] }] }) },
  { name: 'image-detail-carried', payload: base({ input: [{ type: 'message', role: 'user', content: [{ type: 'input_image', image_url: 'https://example.com/a.png', detail: 'high' }] }] }) },
  { name: 'image-detail-original-400', payload: base({ input: [{ type: 'message', role: 'user', content: [{ type: 'input_image', image_url: 'https://example.com/a.png', detail: 'original' }] }] }) },
  { name: 'image-breakpoint', payload: base({ input: [{ type: 'message', role: 'user', content: [{ type: 'input_image', image_url: 'https://example.com/a.png', prompt_cache_breakpoint: { mode: 'explicit' } }] }] }), expectation: { kind: 'body', effects: { lossy_prompt_cache_breakpoint: 1 } } },
  { name: 'image-breakpoint-bad-mode', payload: base({ input: [{ type: 'message', role: 'user', content: [{ type: 'input_image', image_url: 'https://example.com/a.png', prompt_cache_breakpoint: { mode: 'auto' } }] }] }) },
  { name: 'input-file', payload: base({ input: [{ type: 'message', role: 'user', content: [{ type: 'input_file', file_id: 'file_1' }] }] }) },
  { name: 'content-unknown-type', payload: base({ input: [{ type: 'message', role: 'user', content: [{ type: 'audio', data: 'x' }] }] }), expectation: { kind: 'validator' } },
  { name: 'item-unknown-type', payload: base({ input: [{ type: 'web_search_call', id: 'ws_1' }] }) },
  { name: 'function-call', payload: base({ tools: [fnTool()], input: [call(), output('call_1', 'ok')] }) },
  { name: 'function-call-arguments-invalid-json', payload: base({ input: [call('call_1', 'lookup', '{bad')] }) },
  { name: 'function-call-arguments-not-object', payload: base({ input: [call('call_1', 'lookup', '[1,2]')] }) },
  { name: 'function-call-status-unresolved', payload: base({ input: [call('call_1', 'lookup', '{}', { status: 'incomplete' })] }) },
  { name: 'function-call-duplicate-id', payload: base({ input: [user('hello'), call('call_1'), call('call_1', 'lookup', '{"query":"b"}')] }) },
  { name: 'custom-tool-call', payload: base({ tools: [customTool()], input: [customCall(), customOutput('call_1', 'done')] }) },
  { name: 'function-call-output', payload: base({ tools: [fnTool()], input: [call(), output('call_1', 'fixture output')] }) },
  { name: 'function-call-output-blocks', payload: base({ tools: [fnTool()], input: [call(), output('call_1', [{ type: 'input_text', text: 'Look.' }, { type: 'input_image', image_url: 'https://example.com/a.png' }]), call('call_2', 'lookup', '{"query":"b"}'), output('call_2', [])] }) },
  { name: 'output-orphan', payload: base({ input: [output('call_1')] }) },
  { name: 'output-duplicate', payload: base({ input: [call(), output('call_1'), output('call_1')] }) },
  { name: 'output-kind-mismatch', payload: base({ input: [call(), customOutput('call_1')] }) },
  { name: 'output-namespace-mismatch', payload: base({ tools: [fnTool('lookup', { namespace: 'files' })], input: [call('call_1', 'lookup', '{}', { namespace: 'files' }), output('call_1', 'ok', { namespace: 'other' })] }) },
  { name: 'output-name-mismatch', payload: base({ input: [call(), output('call_1', 'ok', { name: 'other' })] }) },
  { name: 'custom-tool-call-output', payload: base({ tools: [customTool()], input: [customCall(), customOutput('call_1', 'done')] }) },
  { name: 'reasoning-plain', payload: base({ input: [{ type: 'reasoning', summary: [{ type: 'summary_text', text: 'Why.' }] }, user('hello')] }), expectation: { kind: 'body', effects: { lossy_reasoning_omitted_from_prompt: 1 } } },
  { name: 'reasoning-encrypted', payload: base({ input: [{ type: 'reasoning', summary: [], encrypted_content: 'enc' }] }) },
  { name: 'reasoning-summary-invalid', payload: base({ input: [{ type: 'reasoning', summary: 'bad' }] }), expectation: { kind: 'validator' } },
  { name: 'compaction', payload: base({ input: [{ type: 'compaction', id: 'cmp_1', encrypted_content: 'cenc' }] }) },
  { name: 'item-reference', payload: base({ input: [{ type: 'item_reference', id: 'item_1' }] }) },
  { name: 'instructions-string', payload: base({ instructions: 'You are a fixture.' }) },
  { name: 'instructions-empty', payload: base({ instructions: '' }) },
  { name: 'unresolved-calls-at-end', payload: base({ input: [call()] }) },
  { name: 'message-before-parallel', payload: base({ input: [call('call_1'), call('call_2', 'lookup', '{"query":"b"}'), user('hello')] }) },
  { name: 'new-call-before-batch', payload: base({ input: [call('call_1'), call('call_2', 'lookup', '{"query":"b"}'), output('call_1'), call('call_3', 'lookup', '{"query":"c"}')] }) },
  { name: 'parallel-batch-roundtrip', payload: base({ input: [call('call_1'), call('call_2', 'lookup', '{"query":"b"}'), output('call_1'), output('call_2')] }) },
  { name: 'tool-result-ordering', payload: base({ input: [user('before'), call(), output('call_1', 'mid'), user('after')] }) },
  { name: 'unsupported-message-role', payload: base({ input: [{ type: 'message', role: 'tool', content: 'tool' }] }), expectation: { kind: 'validator' } },

  // ---- R3 ----
  { name: 'tools-absent', payload: base() },
  { name: 'function-tool', payload: base({ tools: [fnTool()] }) },
  { name: 'function-tool-strict-omitted', payload: base({ tools: [fnTool('lookup', { strict: undefined })] }), expectation: { kind: 'body', effects: { lossy_function_tool_strict_omitted: 1 } } },
  { name: 'function-tool-strict-true', payload: base({ tools: [fnTool('lookup', { strict: true })] }) },
  { name: 'function-tool-strict-false', payload: base({ tools: [fnTool('lookup', { strict: false })] }) },
  { name: 'function-tool-parameters-absent-default', payload: base({ tools: [{ type: 'function', name: 'lookup' }] }), expectation: { kind: 'body', effects: { lossy_function_tool_strict_omitted: 1 } } },
  { name: 'function-tool-schema-verbatim', payload: base({ tools: [fnTool('lookup', { parameters: { type: 'object', properties: { query: { type: 'string', description: 'A query.', title: 'Ignored title' } }, required: ['query'], $schema: 'http://json-schema.org/draft-07/schema#' } })] }) },
  { name: 'function-tool-description', payload: base({ tools: [fnTool('lookup', { description: 5 })] }), expectation: { kind: 'validator' } },
  { name: 'function-tool-unknown-key', payload: base({ tools: [fnTool('lookup', { unexpected: true })] }) },
  { name: 'function-tool-namespace-alias', payload: base({ tools: [fnTool('lookup', { namespace: 'files' })] }) },
  {
    name: 'alias-sanitize-64-bound',
    payload: base({
      tools: [
        fnTool('look up!', { namespace: 'my.ns' }),
        { type: 'function', name: 'a'.repeat(64), parameters: { type: 'object' }, strict: true },
        { type: 'function', name: 'a'.repeat(70), parameters: { type: 'object' }, strict: true },
      ],
    }),
  },
  {
    name: 'alias-collision-second-hash',
    payload: base({
      tools: [
        { type: 'function', name: collisionBounded, parameters: { type: 'object' }, strict: true },
        { type: 'function', name: collisionLong, parameters: { type: 'object' }, strict: true },
      ],
    }),
  },
  { name: 'custom-tool-text', payload: base({ tools: [customTool('write_note', { format: { type: 'text' } })] }) },
  { name: 'custom-tool-apply-patch-grammar', payload: base({ tools: [customTool('apply_patch', { format: { type: 'grammar', syntax: 'lark', definition: APPLY_PATCH_LARK_GRAMMAR } })] }), expectation: { kind: 'body', effects: { lossy_custom_tool_grammar: 1 } } },
  { name: 'custom-tool-apply-patch-grammar-disabled', payload: base({ tools: [customTool('apply_patch', { format: { type: 'grammar', syntax: 'lark', definition: APPLY_PATCH_LARK_GRAMMAR } })] }), config: { responsesChatCompletionsFallback: true, useFunctionApplyPatch: false } },
  { name: 'custom-tool-apply-patch-grammar-not-pinned', payload: base({ tools: [customTool('apply_patch', { format: { type: 'grammar', syntax: 'lark', definition: `${APPLY_PATCH_LARK_GRAMMAR}\n` } })] }) },
  { name: 'custom-tool-other-grammar', payload: base({ tools: [customTool('other', { format: { type: 'grammar', syntax: 'lark', definition: APPLY_PATCH_LARK_GRAMMAR } })] }) },
  { name: 'custom-tool-format-text', payload: base({ tools: [customTool('write_note', { format: { type: 'text' } })] }) },
  { name: 'hosted-tool', payload: base({ tools: [{ type: 'web_search' }] }) },
  { name: 'duplicate-tool', payload: base({ tools: [fnTool(), fnTool()] }) },
  { name: 'tool-choice-absent', payload: base({ tools: [fnTool()] }) },
  { name: 'tool-choice-none', payload: base({ tools: [fnTool()], tool_choice: 'none' }) },
  { name: 'tool-choice-auto', payload: base({ tools: [fnTool()], tool_choice: 'auto' }) },
  { name: 'tool-choice-required', payload: base({ tools: [fnTool()], tool_choice: 'required' }) },
  { name: 'tool-choice-invalid-string', payload: base({ tools: [fnTool()], tool_choice: 'sometimes' }) },
  { name: 'tool-choice-function-named', payload: base({ tools: [fnTool()], tool_choice: { type: 'function', name: 'lookup' } }) },
  { name: 'tool-choice-custom-named', payload: base({ tools: [customTool()], tool_choice: { type: 'custom', name: 'write_note' } }) },
  { name: 'tool-choice-function-apply-patch-custom-fallback', payload: base({ tools: [customTool('apply_patch')], tool_choice: { type: 'function', name: 'apply_patch' } }) },
  { name: 'tool-choice-undeclared', payload: base({ tools: [fnTool()], tool_choice: { type: 'function', name: 'missing' } }) },
  { name: 'tool-choice-ambiguous-namespace', payload: base({ tools: [fnTool('lookup', { namespace: 'a' }), fnTool('lookup', { namespace: 'b' })], tool_choice: { type: 'function', name: 'lookup' } }) },
  { name: 'tool-choice-allowed-tools-auto', payload: base({ tools: [fnTool('lookup'), fnTool('other')], tool_choice: { type: 'allowed_tools', mode: 'auto', tools: [{ type: 'function', name: 'lookup' }] } }) },
  { name: 'tool-choice-allowed-tools-required', payload: base({ tools: [fnTool('lookup'), fnTool('other')], tool_choice: { type: 'allowed_tools', mode: 'required', tools: [{ type: 'function', name: 'lookup' }] } }) },
  { name: 'tool-choice-allowed-tools-empty', payload: base({ tools: [fnTool()], tool_choice: { type: 'allowed_tools', mode: 'auto', tools: [] } }) },
  { name: 'tool-choice-allowed-tools-hosted', payload: base({ tools: [fnTool()], tool_choice: { type: 'allowed_tools', mode: 'auto', tools: [{ type: 'web_search' }] } }) },
  { name: 'tool-choice-allowed-tools-undeclared', payload: base({ tools: [fnTool()], tool_choice: { type: 'allowed_tools', mode: 'auto', tools: [{ type: 'function', name: 'missing' }] } }) },
  { name: 'tool-choice-apply-patch-object', payload: base({ tools: [customTool('apply_patch')], tool_choice: { type: 'apply_patch' } }) },
  { name: 'tool-choice-apply-patch-without-shim', payload: base({ tools: [customTool('apply_patch')], tool_choice: { type: 'apply_patch' } }), config: { responsesChatCompletionsFallback: true, useFunctionApplyPatch: false } },
  { name: 'tool-choice-hosted', payload: base({ tools: [fnTool()], tool_choice: { type: 'web_search' } }) },
  { name: 'tool-choice-unknown-key', payload: base({ tools: [fnTool()], tool_choice: { type: 'function', name: 'lookup', unexpected: true } }) },
  { name: 'historical-tool-descriptor', payload: base({ input: [call('call_1', 'history_tool', '{}'), output('call_1', 'ok')] }) },
  { name: 'invalid-tool-schema', payload: base({ tools: [fnTool('lookup', { parameters: [] })] }), expectation: { kind: 'validator' } },
]

const validatorFirst = new Set([
  'top-k-validator-first', 'text-format-json-schema-missing-name',
  'text-format-json-schema-invalid-schema',
  'reasoning-summary-invalid', 'unsupported-message-role', 'function-tool-description',
  'invalid-tool-schema',
])

const r2Names = new Set([
  'input-absent', 'input-string', 'subagent-marker-stripped', 'subagent-marker-headers',
  'message-text', 'message-content-blocks', 'message-empty-content', 'message-status-in-progress',
  'message-status-incomplete', 'message-status-other', 'message-id', 'message-annotations-logprobs',
  'message-phase-assistant', 'message-phase-user', 'message-role-developer', 'message-role-system',
  'message-refusal', 'message-unknown-key', 'image-data-url', 'image-http-url', 'image-file-id',
  'image-bad-url', 'image-detail-carried', 'image-detail-original-400', 'image-breakpoint',
  'image-breakpoint-bad-mode', 'input-file', 'content-unknown-type', 'item-unknown-type',
  'function-call', 'function-call-arguments-invalid-json', 'function-call-arguments-not-object',
  'function-call-status-unresolved', 'function-call-duplicate-id', 'custom-tool-call',
  'function-call-output', 'function-call-output-blocks', 'output-orphan', 'output-duplicate',
  'output-kind-mismatch', 'output-namespace-mismatch', 'output-name-mismatch',
  'custom-tool-call-output', 'reasoning-plain', 'reasoning-encrypted', 'reasoning-summary-invalid',
  'compaction', 'item-reference', 'instructions-string', 'instructions-empty',
  'unresolved-calls-at-end', 'message-before-parallel', 'new-call-before-batch',
  'parallel-batch-roundtrip', 'tool-result-ordering', 'unsupported-message-role',
])

const r3Names = new Set([
  'tools-absent', 'function-tool', 'function-tool-strict-omitted', 'function-tool-strict-true',
  'function-tool-strict-false', 'function-tool-parameters-absent-default',
  'function-tool-schema-verbatim', 'function-tool-description', 'function-tool-unknown-key',
  'function-tool-namespace-alias', 'alias-sanitize-64-bound', 'alias-collision-second-hash',
  'custom-tool-text', 'custom-tool-apply-patch-grammar', 'custom-tool-apply-patch-grammar-disabled',
  'custom-tool-apply-patch-grammar-not-pinned', 'custom-tool-other-grammar',
  'custom-tool-format-text', 'hosted-tool', 'duplicate-tool', 'tool-choice-absent',
  'tool-choice-none', 'tool-choice-auto', 'tool-choice-required', 'tool-choice-invalid-string',
  'tool-choice-function-named', 'tool-choice-custom-named',
  'tool-choice-function-apply-patch-custom-fallback', 'tool-choice-undeclared',
  'tool-choice-ambiguous-namespace', 'tool-choice-allowed-tools-auto',
  'tool-choice-allowed-tools-required', 'tool-choice-allowed-tools-empty',
  'tool-choice-allowed-tools-hosted', 'tool-choice-allowed-tools-undeclared',
  'tool-choice-apply-patch-object', 'tool-choice-apply-patch-without-shim',
  'tool-choice-hosted', 'tool-choice-unknown-key', 'historical-tool-descriptor',
  'invalid-tool-schema',
])

export {
  user, assistant, fnTool, customTool, call, output, customCall, customOutput, imageBlock,
  validatorFirst, r2Names, r3Names,
}

