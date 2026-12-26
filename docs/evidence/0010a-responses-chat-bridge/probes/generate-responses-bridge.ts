import { readFileSync, rmSync } from 'node:fs'
import { join, resolve } from 'node:path'
import { hostFixtures, oracle, requestFixtures } from './oracle-run'
import {
  catalog, clientRequest, grokModel, jsonType, lowMediumModel, mainModel, messagesOnlyModel,
  model, noEffortModel, noParallelModel, noStreamModel, noToolsModel, noStructuredModel,
  noVisionModel, responsesOnlyModel, serverHarness, setConfig, sseType,
} from './reference-server'
import type { ModelFixture } from './reference-server'

const run = oracle(import.meta.url)
const { createServer } = await import(run.ghcProxy('src/server.ts'))
const { APPLY_PATCH_LARK_GRAMMAR } = await import(run.ghcProxy('src/translator/responses/apply-patch-grammar.ts'))
const exchange = await serverHarness(run, () => createServer({ logRequests: false }))
const fallbackConfig = { responsesChatCompletionsFallback: true, useFunctionApplyPatch: true }

const dir = requestFixtures
rmSync(resolve(run.output, dir), { recursive: true, force: true })
rmSync(resolve(run.output, hostFixtures), { recursive: true, force: true })
const responsesOnly = responsesOnlyModel
const messagesOnly = messagesOnlyModel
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

const cases: { name: string, payload: Record<string, unknown>, expectation?: Expectation, config?: Record<string, unknown>, headers?: Record<string, string> }[] = [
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

const normalizedChat = (body: Record<string, unknown>) => {
  const copy = structuredClone(body)
  if (Object.hasOwn(copy, 'max_tokens')) {
    copy.max_completion_tokens = copy.max_tokens
    delete copy.max_tokens
  }
  return copy
}

let currentConfig = ''
for (const entry of cases) {
  const config = entry.config ?? fallbackConfig
  const configKey = JSON.stringify(config)
  if (configKey !== currentConfig) {
    await setConfig(run, config)
    currentConfig = configKey
  }
  const headers = { 'content-type': 'application/json', ...(entry.headers ?? {}) }
  const outcome = await exchange(entry.payload, { headers })
  const path = `${dir}/${entry.name}`
  run.json(`${path}.in.json`, entry.payload)
  const dispatch = outcome.dispatches[0]
  const body = dispatch ? null : JSON.parse(outcome.body || '{}')
  const referenceValidator = !validatorFirst.has(entry.name)
    && outcome.status === 400 && body?.error?.type === 'invalid_request_error'
    && !entry.name.startsWith('store-')
  const isValidator = validatorFirst.has(entry.name) || referenceValidator
  const expectation = entry.expectation
  const meta: Record<string, unknown> = {
    matrixRow: { table: r3Names.has(entry.name) ? 'R3' : r2Names.has(entry.name) ? 'R2' : 'R1', row: entry.name },
    catalog,
    inboundHeaders: headers,
    oracleStatus: outcome.status,
    expectedStatus: outcome.status,
    upstreamCalls: outcome.dispatches.length,
  }
  if (isValidator) meta.validatorFirst = true
  if (entry.config) meta.useFunctionApplyPatch = config.useFunctionApplyPatch !== false
  const payloadTools = Array.isArray(entry.payload.tools) ? entry.payload.tools : []
  const strictOmitted = payloadTools.filter(tool => tool && typeof tool === 'object'
    && (tool as Record<string, unknown>).type === 'function'
    && (tool as Record<string, unknown>).strict === undefined).length
  const autoEffects: Record<string, number> = {}
  if (dispatch && strictOmitted > 0) autoEffects.lossy_function_tool_strict_omitted = strictOmitted
  const effects = { ...autoEffects, ...(expectation?.effects ?? {}) }
  if (Object.keys(effects).length > 0) run.json(`${path}.effects.json`, effects)
  if (dispatch) {
    if (dispatch.path !== '/chat/completions') throw new Error(`${entry.name}: dispatched ${dispatch.path}`)
    meta.upstreamHeaders = dispatch.headers
    run.json(`${path}.oracle.json`, JSON.parse(dispatch.body))
    run.json(`${path}.out.chat.json`, normalizedChat(JSON.parse(dispatch.body)))
  } else {
    run.json(`${path}.oracle.json`, { status: outcome.status, body })
    const error = body?.error ?? {}
    run.json(`${path}.error.json`, {
      status: outcome.status,
      type: error.type ?? null,
      code: error.code ?? null,
      param: error.param ?? null,
      message: error.message ?? null,
    })
  }
  run.json(`${path}.meta.json`, meta)
}

// ---- Response direction: one finite Chat result per case ------------------------------

const responseDir = `${dir}/response`
const streamDir = `${dir}/stream`
const chatResult = (
  message: Record<string, unknown>,
  over: Record<string, unknown> = {},
) => ({
  id: 'chatcmpl-fixture',
  object: 'chat.completion',
  created: 1700000000,
  model: mainModel,
  choices: [{ index: 0, message: { role: 'assistant', ...message }, finish_reason: 'stop' }],
  usage: { prompt_tokens: 10, completion_tokens: 5, total_tokens: 15 },
  ...over,
})

const respRequest = (over: Record<string, unknown> = {}) => ({
  model: mainModel, store: false, input: [user('hello')], stream: false, max_output_tokens: 256, ...over,
})

interface ResponseCase {
  name: string
  body?: unknown
  rawBody?: string
  request?: Record<string, unknown>
  effects?: string[]
  correction?: string
}

const toolLookup = { tools: [fnTool('lookup')] }
const toolCustom = { tools: [customTool('write_note')] }
const toolParallel = { tools: [fnTool('lookup'), fnTool('other')] }

const responseCases: ResponseCase[] = [
  { name: 'text', body: chatResult({ content: 'Hello.' }) },
  { name: 'text-and-refusal', body: chatResult({ content: [{ type: 'text', text: 'A' }, { type: 'refusal', refusal: 'B' }] }) },
  { name: 'refusal-only', body: chatResult({ content: [{ type: 'refusal', refusal: 'No.' }] }) },
  { name: 'empty-content', body: chatResult({ content: null }) },
  { name: 'message-phase', body: chatResult({ phase: 'commentary', content: 'Narrate.' }) },
  { name: 'reasoning-omitted', body: chatResult({ reasoning_content: 'thinking', content: 'Hello.' }), effects: ['lossy_reasoning_omitted'] },
  {
    name: 'tool-call-function',
    request: respRequest(toolLookup),
    body: chatResult({
      content: null,
      tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{"query":"q"}' } }],
    }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{"query":"q"}' } }] }, finish_reason: 'tool_calls' }] }),
  },
  {
    name: 'tool-call-custom',
    request: respRequest(toolCustom),
    body: chatResult({
      content: null,
      tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'write_note', arguments: '{"input":"note text"}' } }],
    }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'write_note', arguments: '{"input":"note text"}' } }] }, finish_reason: 'tool_calls' }] }),
  },
  {
    name: 'tool-call-custom-invalid-wrapper',
    request: respRequest(toolCustom),
    body: chatResult({
      content: null,
      tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'write_note', arguments: '{"input":5}' } }],
    }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'write_note', arguments: '{"input":5}' } }] }, finish_reason: 'tool_calls' }] }),
  },
  {
    name: 'tool-call-function-invalid-arguments',
    request: respRequest(toolLookup),
    body: chatResult({
      content: null,
      tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{bad' } }],
    }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{bad' } }] }, finish_reason: 'tool_calls' }] }),
  },
  {
    name: 'tool-call-parallel',
    request: respRequest(toolParallel),
    body: chatResult({
      content: null,
      tool_calls: [
        { index: 0, id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{"query":"a"}' } },
        { index: 1, id: 'call_2', type: 'function', function: { name: 'other', arguments: '{"query":"b"}' } },
      ],
    }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [
      { id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{"query":"a"}' } },
      { id: 'call_2', type: 'function', function: { name: 'other', arguments: '{"query":"b"}' } },
    ] }, finish_reason: 'tool_calls' }] }),
  },
  {
    name: 'tool-call-namespace-reverse-map',
    request: respRequest({ tools: [fnTool('lookup', { namespace: 'files' })] }),
    body: chatResult({
      content: null,
      tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'files__lookup', arguments: '{}' } }],
    }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'files__lookup', arguments: '{}' } }] }, finish_reason: 'tool_calls' }] }),
  },
  {
    name: 'tool-call-historical-only-unknown',
    request: respRequest({ input: [call('call_hist', 'history_tool', '{}'), output('call_hist', 'ok'), user('now')] }),
    body: chatResult({
      content: null,
      tool_calls: [{ id: 'call_2', type: 'function', function: { name: 'history_tool', arguments: '{}' } }],
    }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_2', type: 'function', function: { name: 'history_tool', arguments: '{}' } }] }, finish_reason: 'tool_calls' }] }),
  },
  { name: 'finish-stop', body: chatResult({ content: 'Done.' }) },
  { name: 'finish-tool-calls', body: chatResult({ content: 'Done.' }, { choices: [{ index: 0, message: { role: 'assistant', content: 'Done.' }, finish_reason: 'tool_calls' }] }) },
  { name: 'finish-length-incomplete', body: chatResult({ content: 'Cut.' }, { choices: [{ index: 0, message: { role: 'assistant', content: 'Cut.' }, finish_reason: 'length' }] }) },
  { name: 'finish-content-filter-incomplete', body: chatResult({ content: 'Cut.' }, { choices: [{ index: 0, message: { role: 'assistant', content: 'Cut.' }, finish_reason: 'content_filter' }] }) },
  { name: 'finish-error-502', body: chatResult({ content: 'Bad.' }, { choices: [{ index: 0, message: { role: 'assistant', content: 'Bad.' }, finish_reason: 'error' }] }) },
  { name: 'finish-unknown-502', body: chatResult({ content: 'Bad.' }, { choices: [{ index: 0, message: { role: 'assistant', content: 'Bad.' }, finish_reason: 'weird' }] }) },
  { name: 'tool-choice-required-violation', request: respRequest({ ...toolLookup, tool_choice: 'required' }), body: chatResult({ content: 'No calls.' }) },
  {
    name: 'tool-choice-allowed-violation',
    request: respRequest({ ...toolParallel, tool_choice: { type: 'allowed_tools', mode: 'auto', tools: [{ type: 'function', name: 'lookup' }] } }),
    body: chatResult({ content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'other', arguments: '{}' } }] }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'other', arguments: '{}' } }] }, finish_reason: 'tool_calls' }] }),
    correction: 'The bridge tool map filters tools excluded by allowed_tools, so an upstream call outside allowed_tools resolves as unknown_upstream_tool before tool_choice validation',
  },
  {
    name: 'tool-choice-none-violation',
    request: respRequest({ ...toolLookup, tool_choice: 'none' }),
    body: chatResult({ content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{}' } }] }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{}' } }] }, finish_reason: 'tool_calls' }] }),
  },
  {
    name: 'parallel-tool-calls-violation',
    request: respRequest({ ...toolParallel, parallel_tool_calls: false }),
    body: chatResult({ content: null, tool_calls: [
      { id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{}' } },
      { id: 'call_2', type: 'function', function: { name: 'other', arguments: '{}' } },
    ] }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [
      { id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{}' } },
      { id: 'call_2', type: 'function', function: { name: 'other', arguments: '{}' } },
    ] }, finish_reason: 'tool_calls' }] }),
  },
  {
    name: 'missing-tool-identity',
    request: respRequest(toolLookup),
    body: chatResult({ content: null, tool_calls: [{ type: 'function', function: { name: 'lookup', arguments: '{}' } }] }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ type: 'function', function: { name: 'lookup', arguments: '{}' } }] }, finish_reason: 'stop' }] }),
  },
  { name: 'usage-full', body: chatResult({ content: 'Hello.' }, { usage: { prompt_tokens: 100, completion_tokens: 20, total_tokens: 120, prompt_tokens_details: { cached_tokens: 40 }, completion_tokens_details: { reasoning_tokens: 7 } } }) },
  { name: 'usage-absent', body: (() => { const body = chatResult({ content: 'Hello.' }); delete body.usage; return body })() },
  { name: 'usage-missing-total', body: chatResult({ content: 'Hello.' }, { usage: { prompt_tokens: 10, completion_tokens: 5 } }) },
  { name: 'usage-invalid', body: chatResult({ content: 'Hello.' }, { usage: 'bad' }) },
  { name: 'upstream-error-chunk', body: { type: 'error', error: { message: 'Boom happens' } } },
  { name: 'missing-choices', body: { id: 'chatcmpl-fixture', object: 'chat.completion', created: 1700000000, model: mainModel } },
  { name: 'multiple-choices', body: { ...chatResult({ content: 'A' }), choices: [{ index: 0, message: { role: 'assistant', content: 'A' }, finish_reason: 'stop' }, { index: 1, message: { role: 'assistant', content: 'B' }, finish_reason: 'stop' }] } },
  { name: 'no-message-or-delta', body: { ...chatResult({ content: 'A' }), choices: [{ index: 0, finish_reason: 'stop' }] } },
  { name: 'conflicting-message-and-delta', body: { ...chatResult({ content: 'A' }), choices: [{ index: 0, message: { role: 'assistant', content: 'A' }, delta: { content: 'B' }, finish_reason: 'stop' }] } },
  { name: 'conflicting-phase', body: chatResult({ phase: 'commentary', content: 'Hi.' }), correction: 'conflicting_upstream_phase is unreachable from one non-stream message; the fixture pins single-phase acceptance' },
  {
    name: 'envelope-echo',
    request: respRequest({
      instructions: 'Lead.', metadata: { fixture: 'value' }, user: 'user-fixture', temperature: 0.4, top_p: 0.8,
      parallel_tool_calls: true, truncation: 'disabled', tool_choice: 'auto', tools: [fnTool('lookup'), customTool('write_note')],
    }),
    body: chatResult({ content: 'Echo.' }),
  },
  { name: 'failed-finish-envelope-502-translation-error', body: chatResult({ content: 'Bad.' }, { choices: [{ index: 0, message: { role: 'assistant', content: 'Bad.' }, finish_reason: 'error' }] }) },
  {
    name: 'apply-patch-reverse-map',
    request: respRequest({ tools: [customTool('apply_patch')] }),
    body: chatResult({ content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'apply_patch', arguments: '{"input":"*** Begin Patch"}' } }] }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'apply_patch', arguments: '{"input":"*** Begin Patch"}' } }] }, finish_reason: 'tool_calls' }] }),
  },
  {
    name: 'canonical-name-unique-match',
    request: respRequest({ tools: [fnTool('lookup', { namespace: 'files' })] }),
    body: chatResult({ content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{}' } }] }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{}' } }] }, finish_reason: 'tool_calls' }] }),
  },
  {
    name: 'unknown-tool',
    request: respRequest(toolLookup),
    body: chatResult({ content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'mystery', arguments: '{}' } }] }, { choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'mystery', arguments: '{}' } }] }, finish_reason: 'tool_calls' }] }),
  },
  { name: 'missing-finish-reason', body: { ...chatResult({ content: 'Hi.' }), choices: [{ index: 0, message: { role: 'assistant', content: 'Hi.' } }] } },
  { name: 'invalid-finish-reason', body: { ...chatResult({ content: 'Hi.' }), choices: [{ index: 0, message: { role: 'assistant', content: 'Hi.' }, finish_reason: 5 }] } },
  { name: 'invalid-upstream-content', body: chatResult({ content: 42 }) },
  { name: 'unsupported-upstream-content', body: chatResult({ content: [{ type: 'image_url', image_url: { url: 'https://example.com/a.png' } }] }) },
  { name: 'invalid-upstream-refusal', body: chatResult({ refusal: 5 }) },
  { name: 'invalid-upstream-tool-calls', body: chatResult({ tool_calls: 'bad' }) },
  { name: 'invalid-upstream-tool-call', body: chatResult({ tool_calls: [5] }) },
  { name: 'conflicting-upstream-tool-call', request: respRequest(toolLookup), body: chatResult({ content: null, tool_calls: [
    { index: 0, id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{}' } },
    { index: 0, id: 'call_2', type: 'function', function: { name: 'lookup', arguments: '{}' } },
  ] }) },
  { name: 'invalid-upstream-message', body: { ...chatResult({ content: 'Hi.' }), choices: [{ index: 0, message: [], finish_reason: 'stop' }] } },
  { name: 'non-object-upstream-json', rawBody: '[]' },
  { name: 'malformed-upstream-json', rawBody: '{not json' },
]

const normalizeIds = (text: string): string => {
  const counters = new Map<string, number>()
  return text.replace(/\b(resp|msg|fc|ctc)_[0-9a-f]{24}\b/g, (_match, prefix: string) => {
    const next = (counters.get(prefix) ?? 0) + 1
    counters.set(prefix, next)
    return `${prefix}_fixture_${next}`
  }).replace(/"created_at":\d+/g, '"created_at":1700000000')
}

const runtimeErrorBody = { error: { message: 'Invalid upstream Chat Completions response.', type: 'error' } }
for (const entry of responseCases) {
  await setConfig(run, fallbackConfig)
  const request = entry.request ?? respRequest()
  const outcome = await exchange(request, {
    upstream: () => entry.rawBody !== undefined
      ? new Response(entry.rawBody, { headers: { 'content-type': 'application/json' } })
      : Response.json(entry.body, { headers: { 'content-type': 'application/json' } }),
  })
  const path = `${responseDir}/${entry.name}`
  run.json(`${path}.upstream.json`, entry.rawBody !== undefined ? { raw: entry.rawBody } : entry.body)
  const parsed = (() => { try { return JSON.parse(outcome.body) } catch { return undefined } })()
  const isMalformed = entry.name === 'malformed-upstream-json'
  const expectedStatus = isMalformed ? 500 : outcome.status
  const expectedBody = isMalformed ? runtimeErrorBody : parsed
  if (outcome.status === 200) {
    const normalized = normalizeIds(outcome.body)
    run.json(`${path}.oracle.json`, JSON.parse(normalized))
    run.json(`${path}.client.json`, JSON.parse(normalized))
  } else if (isMalformed) {
    run.json(`${path}.oracle.json`, { status: outcome.status, body: parsed ?? outcome.body })
    run.json(`${path}.client.json`, expectedBody)
  } else {
    run.json(`${path}.oracle.json`, { status: outcome.status, body: parsed })
    run.json(`${path}.client.json`, expectedBody)
  }
  const meta: Record<string, unknown> = {
    request,
    catalog,
    requestStream: false,
    upstreamStatus: 200,
    oracleStatus: outcome.status,
    expectedStatus,
    upstreamCalls: outcome.dispatches.length,
  }
  if (entry.effects) {
    meta.effects = entry.effects
    run.json(`${path}.effects.json`, entry.effects)
  }
  if (isMalformed) meta.deltas = ['runtime-error-message']
  if (entry.correction) meta.correction = entry.correction
  run.json(`${path}.meta.json`, meta)
}

// ---- Stream direction: one Chat SSE stream per case ------------------------------------

const sse = (chunks: unknown[], done = true) =>
  `${chunks.map(chunk => `data: ${typeof chunk === 'string' ? chunk : JSON.stringify(chunk)}\n\n`).join('')}${done ? 'data: [DONE]\n\n' : ''}`
const chunkObj = (delta: Record<string, unknown>, finish: string | null = null, over: Record<string, unknown> = {}) => ({
  id: 'chatcmpl-fixture', object: 'chat.completion.chunk', created: 1700000000, model: mainModel,
  choices: [{ index: 0, delta: { role: 'assistant', ...delta }, finish_reason: finish }],
  ...over,
})
const emptyChoices = (usage: Record<string, unknown>, over: Record<string, unknown> = {}) => ({
  id: 'chatcmpl-fixture', object: 'chat.completion.chunk', created: 1700000000, model: mainModel,
  choices: [], usage, ...over,
})
const doneChunk = (finish = 'stop') => ({
  id: 'chatcmpl-fixture', object: 'chat.completion.chunk', created: 1700000000, model: mainModel,
  choices: [{ index: 0, delta: {}, finish_reason: finish }],
})

interface StreamCase {
  name: string
  wire: string
  request?: Record<string, unknown>
  effects?: string[]
  correction?: string
}

const twoToolChunks = [
  chunkObj({ tool_calls: [
    { index: 0, id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{"query":' } },
    { index: 1, id: 'call_2', type: 'function', function: { name: 'other', arguments: '{"query":"b"}' } },
  ] }),
  chunkObj({ tool_calls: [
    { index: 0, function: { arguments: '"a"}' } },
  ] }, 'tool_calls'),
]

const streamCases: StreamCase[] = [
  { name: 'first-chunk-created-in-progress', wire: sse([chunkObj({ content: 'Hello.' }, 'stop')]) },
  { name: 'text-delta', wire: sse([chunkObj({ content: 'Hello.' }), doneChunk()]) },
  { name: 'text-done-only', wire: sse([chunkObj({ content: 'Hello.' }, 'stop')]) },
  { name: 'text-multiple-deltas', wire: sse([chunkObj({ content: 'Hel' }), chunkObj({ content: 'lo.' }), doneChunk()]) },
  { name: 'refusal-delta', wire: sse([chunkObj({ refusal: 'No.' }, 'stop')]) },
  { name: 'phase-commentary', wire: sse([chunkObj({ phase: 'commentary' }), chunkObj({ content: 'Narrate.' }, 'stop')]) },
  {
    name: 'tool-function-args-delta-done',
    request: respRequest({ ...toolLookup, stream: true }),
    effects: [],
    wire: sse([chunkObj({ tool_calls: [{ index: 0, id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{"query":' } }] }), chunkObj({ tool_calls: [{ index: 0, function: { arguments: '"q"}' } }] }, 'tool_calls')]),
  },
  {
    name: 'tool-custom-input-delta-done',
    request: respRequest({ ...toolCustom, stream: true }),
    wire: sse([chunkObj({ tool_calls: [{ index: 0, id: 'call_1', type: 'function', function: { name: 'write_note', arguments: '{"input":' } }] }), chunkObj({ tool_calls: [{ index: 0, function: { arguments: '"note"}' } }] }, 'tool_calls')]),
  },
  {
    name: 'tool-parallel',
    request: respRequest({ ...toolParallel, stream: true }),
    wire: sse(twoToolChunks),
  },
  { name: 'reasoning-omitted-once', effects: ['lossy_reasoning_omitted'], wire: sse([chunkObj({ reasoning_content: 'think' }), chunkObj({ reasoning_content: 'more' }), chunkObj({ content: 'Hi.' }, 'stop')]) },
  { name: 'usage-only-tail', wire: sse([chunkObj({ content: 'Hi.' }), doneChunk(), emptyChoices({ prompt_tokens: 10, completion_tokens: 5, total_tokens: 15 })]) },
  { name: 'done-terminal', wire: sse([chunkObj({ content: 'Hi.' }), doneChunk()]) },
  { name: 'eof-before-finish', wire: sse([chunkObj({ content: 'Hi.' })], false) },
  { name: 'failed-finish', wire: sse([chunkObj({ content: 'Bad.' }, 'error')]) },
  { name: 'malformed-json-chunk', wire: sse(['{not json']) },
  { name: 'chunk-not-object', wire: sse(['[]']) },
  { name: 'error-frame-sanitized', wire: sse([{ type: 'error', error: { message: 'Bad {frame} [here]' } }]) },
  { name: 'error-frame-clean', wire: sse([{ type: 'error', error: { message: 'Clean upstream failure.' } }]) },
  { name: 'multiple-choices', wire: sse([{ id: 'chatcmpl-fixture', object: 'chat.completion.chunk', created: 1700000000, model: mainModel, choices: [{ index: 0, delta: { content: 'A' } }, { index: 1, delta: { content: 'B' } }] }]) },
  { name: 'missing-choices', wire: sse([{ id: 'chatcmpl-fixture', object: 'chat.completion.chunk', created: 1700000000, model: mainModel }]) },
  { name: 'index-nonzero', wire: sse([{ id: 'chatcmpl-fixture', object: 'chat.completion.chunk', created: 1700000000, model: mainModel, choices: [{ index: 1, delta: { content: 'A' } }] }]) },
  { name: 'conflicting-mode', wire: sse([chunkObj({ content: 'A' }), { id: 'chatcmpl-fixture', object: 'chat.completion.chunk', created: 1700000000, model: mainModel, choices: [{ index: 0, message: { role: 'assistant', content: 'B' }, finish_reason: 'stop' }] }]) },
  { name: 'conflicting-finish-reasons', wire: sse([chunkObj({ content: 'A' }, 'stop'), doneChunk('length')]) },
  { name: 'model-drift', wire: sse([chunkObj({ content: 'A' }), { ...chunkObj({ content: 'B' }), model: 'other-model' }]) },
  { name: 'invalid-phase', wire: sse([chunkObj({ phase: 'weird', content: 'A' }, 'stop')]) },
  {
    name: 'invalid-tool-arguments-at-close',
    request: respRequest({ ...toolLookup, stream: true }),
    wire: sse([chunkObj({ tool_calls: [{ index: 0, id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{bad' } }] }, 'tool_calls')]),
  },
  {
    name: 'tool-choice-violation-at-close',
    request: respRequest({ ...toolLookup, tool_choice: 'required', stream: true }),
    wire: sse([doneChunk()]),
  },
  {
    name: 'parallel-violation-at-close',
    request: respRequest({ ...toolParallel, parallel_tool_calls: false, stream: true }),
    wire: sse(twoToolChunks),
  },
  {
    name: 'output-char-limit',
    request: { model: mainModel, store: false, input: [user('hello')], stream: true },
    wire: sse([chunkObj({ content: 'x'.repeat(512_001) }, 'stop')]),
  },
  {
    name: 'tool-lane-limit',
    request: respRequest({ ...toolLookup, stream: true }),
    wire: sse([chunkObj({ tool_calls: Array.from({ length: 1025 }, (_, index) => ({ index, id: `call_${index}`, type: 'function', function: { name: 'lookup', arguments: '{}' } })) }, 'tool_calls')]),
  },
  { name: 'sequence-number-monotonic', wire: sse([chunkObj({ content: 'A' }), chunkObj({ content: 'B' }), chunkObj({ content: 'C' }, 'stop')]) },
  { name: 'stream-request-with-message-chunk', wire: sse([chunkObj({ content: 'A' }), { id: 'chatcmpl-fixture', object: 'chat.completion.chunk', created: 1700000000, model: mainModel, choices: [{ index: 0, message: { role: 'assistant', content: 'B' }, finish_reason: 'stop' }] }]) },
  { name: 'empty-data-chunk', wire: `data: \n\ndata: ${JSON.stringify(chunkObj({ content: 'Hi.' }, 'stop'))}\n\ndata: [DONE]\n\n` },
  { name: 'choices-empty-before-finish', wire: sse([emptyChoices({ prompt_tokens: 10, completion_tokens: 5, total_tokens: 15 }), chunkObj({ content: 'Hi.' }, 'stop')]) },
  { name: 'live-reasoning-issue-once', effects: ['lossy_reasoning_omitted'], wire: sse([chunkObj({ reasoning_content: 'think' }), chunkObj({ reasoning_content: 'more' }), chunkObj({ content: 'Hi.' }, 'stop')]) },
  {
    name: 'tool-lane-buffers-args-until-id-name',
    request: respRequest({ ...toolLookup, stream: true }),
    wire: sse([
      chunkObj({ tool_calls: [{ index: 0, function: { arguments: '{"query":' } }] }),
      chunkObj({ tool_calls: [{ index: 0, id: 'call_1', type: 'function', function: { name: 'lookup' } }] }),
      chunkObj({ tool_calls: [{ index: 0, function: { arguments: '"q"}' } }] }, 'tool_calls'),
    ]),
  },
  { name: 'finish-length-incomplete-stream', wire: sse([chunkObj({ content: 'Cut.' }, 'length')]) },
  { name: 'finish-content-filter-incomplete-stream', wire: sse([chunkObj({ content: 'Cut.' }, 'content_filter')]) },
  { name: 'invalid-upstream-delta', wire: sse([{ id: 'chatcmpl-fixture', object: 'chat.completion.chunk', created: 1700000000, model: mainModel, choices: [{ index: 0, delta: [], finish_reason: null }] }]) },
  { name: 'invalid-finish-reason-stream', wire: sse([chunkObj({ content: 'Hi.' }, 5 as unknown as string)]) },
  { name: 'invalid-upstream-content-stream', wire: sse([chunkObj({ content: 42 }, 'stop')]) },
  { name: 'unsupported-upstream-content-stream', wire: sse([chunkObj({ content: [{ type: 'image_url' }] }, 'stop')]) },
  { name: 'invalid-upstream-refusal-stream', wire: sse([chunkObj({ refusal: 5 }, 'stop')]) },
  { name: 'invalid-upstream-tool-calls-stream', wire: sse([chunkObj({ tool_calls: 'bad' }, 'stop')]) },
  { name: 'invalid-upstream-tool-call-stream', wire: sse([chunkObj({ tool_calls: [5] }, 'stop')]) },
  { name: 'conflicting-upstream-tool-call-stream', wire: sse([chunkObj({ tool_calls: [
    { index: 0, id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{}' } },
    { index: 0, id: 'call_2', type: 'function', function: { name: 'lookup', arguments: '{}' } },
  ] }, 'stop')]) },
]

for (const entry of streamCases) {
  await setConfig(run, fallbackConfig)
  const request = entry.request ?? respRequest({ stream: true })
  const outcome = await exchange(request, {
    upstream: () => new Response(entry.wire, { headers: { 'content-type': sseType } }),
  })
  const path = `${streamDir}/${entry.name}`
  run.write(`${path}.upstream.sse`, entry.wire)
  const oracle = normalizeIds(outcome.body)
  run.write(`${path}.oracle.sse`, oracle)
  run.write(`${path}.client.sse`, oracle)
  const meta: Record<string, unknown> = {
    request,
    catalog,
    requestStream: true,
    upstreamStatus: 200,
    oracleStatus: outcome.status,
    expectedStatus: outcome.status,
    upstreamCalls: outcome.dispatches.length,
  }
  if (entry.effects) meta.effects = entry.effects
  if (entry.correction) meta.correction = entry.correction
  run.json(`${path}.meta.json`, meta)
}

// ---- Selection matrix oracle ------------------------------------------------------------

interface SelectionSpec {
  name: string
  client: 'chat' | 'messages' | 'responses'
  model: string
  payload: Record<string, unknown>
  path: string
}

const selectionPayload = (client: SelectionSpec['client'], modelId: string, tool: boolean) => {
  if (client === 'chat') {
    return {
      model: modelId,
      messages: tool
        ? [
            { role: 'user', content: 'hello' },
            { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{"query":"q"}' } }] },
            { role: 'tool', tool_call_id: 'call_1', content: 'ok' },
          ]
        : [{ role: 'user', content: 'hello' }],
      ...(tool ? { tools: [{ type: 'function', function: { name: 'lookup', parameters: { type: 'object', properties: {} } } }] } : {}),
    }
  }
  if (client === 'messages') {
    return {
      model: modelId, max_tokens: 32,
      messages: tool
        ? [
            { role: 'user', content: 'hello' },
            { role: 'assistant', content: [{ type: 'tool_use', id: 'toolu_1', name: 'lookup', input: { query: 'q' } }] },
            { role: 'user', content: [{ type: 'tool_result', tool_use_id: 'toolu_1', content: 'ok' }] },
          ]
        : [{ role: 'user', content: 'hello' }],
      ...(tool ? { tools: [{ name: 'lookup', input_schema: { type: 'object', properties: {} } }] } : {}),
    }
  }
  return {
    model: modelId, store: false, input: tool
      ? [call('call_1', 'lookup', '{"query":"q"}'), output('call_1', 'ok'), user('now')]
      : [user('hello')],
    ...(tool ? { tools: [fnTool('lookup')] } : {}),
  }
}

const selectionClientPaths = { chat: '/chat/completions', messages: '/v1/messages', responses: '/responses' }
const selectionModels = { chat: mainModel, messages: messagesOnly, responses: responsesOnly }
const selectionCells = [
  ['chat', 'chat'], ['chat', 'messages'], ['chat', 'responses'],
  ['messages', 'chat'], ['messages', 'messages'], ['messages', 'responses'],
  ['responses', 'chat'], ['responses', 'messages'], ['responses', 'responses'],
] as const

function decisionFromPath(client: SelectionSpec['client'], path: string | null) {
  const clientProtocol = client === 'chat' ? 'OpenAiChat' : client === 'messages' ? 'AnthropicMessages' : 'OpenAiResponses'
  if (path === null) {
    return { tier: 'Translated', wire: 'CopilotResponses', clientProtocol, pathLabel: '/responses' }
  }
  const wire = path === '/chat/completions' ? 'CopilotChat' : path === '/v1/messages' ? 'CopilotMessages' : 'CopilotResponses'
  const tier = (client === 'chat' && wire === 'CopilotChat')
    || (client === 'messages' && wire === 'CopilotMessages')
    || (client === 'responses' && wire === 'CopilotResponses')
    ? 'PassthroughPatched' : 'Translated'
  return { tier, wire, clientProtocol, pathLabel: path }
}

const selectionOracle: Record<string, unknown> = { catalog, cells: {} }
const selectionCellsOut: Record<string, unknown> = {}
for (const [client, wireCell] of selectionCells) {
  for (const variant of ['minimal', 'tool']) {
    const name = `${client}-${wireCell}-${variant}`
    const modelId = selectionModels[wireCell]
    const payload = selectionPayload(client, modelId, variant === 'tool')
    const path = selectionClientPaths[client]
    const runOnce = async (config: Record<string, unknown>) => {
      await setConfig(run, config)
      const outcome = await exchange(payload, { path })
      const dispatch = outcome.dispatches[0]
      const body = dispatch ? null : (() => { try { return JSON.parse(outcome.body) } catch { return undefined } })()
      const rejection = dispatch ? null : {
        httpStatus: outcome.status,
        kind: 'InvalidRequest',
        message: body?.error?.message ?? null,
        param: body?.error?.param ?? null,
        code: body?.error?.code ?? null,
      }
      const decision = decisionFromPath(client, dispatch?.path ?? null)
      return {
        status: dispatch ? 200 : outcome.status,
        dispatchPath: dispatch?.path ?? null,
        pathLabel: decision.pathLabel,
        tier: decision.tier,
        wire: decision.wire,
        clientProtocol: decision.clientProtocol,
        rejection,
      }
    }
    const defaultOutcome = await runOnce({ responsesChatCompletionsFallback: false, useFunctionApplyPatch: true })
    const flaggedOutcome = client === 'responses' || wireCell === 'chat' && client === 'messages'
      ? await runOnce(fallbackConfig) : null
    selectionCellsOut[name] = {
      client, model: modelId, payload, stream: false,
      default: defaultOutcome,
      ...(flaggedOutcome ? { flagged: flaggedOutcome } : {}),
    }
  }
}
selectionOracle.cells = selectionCellsOut
run.json(`${dir}/selection.oracle.json`, selectionOracle)

// ---- Host route fixtures ---------------------------------------------------------------

const hostCatalog = [
  model('claude-haiku-4.5', ['/chat/completions', '/v1/messages'], {}, { max_output_tokens: 32000 }),
  model('claude-sonnet-5', ['/chat/completions'], { streaming: true }, { max_output_tokens: 32000 }),
  model('host-chat-tool', ['/chat/completions'],
    { tool_calls: true, parallel_tool_calls: true, streaming: true, vision: true, structured_outputs: true, reasoning_effort: ['low', 'medium', 'high'] },
    { max_output_tokens: 32000 }),
]
const hostDir = hostFixtures
const s1Upstream = readFileSync(join(run.root, 'bench/scenarios/s1/response.json'), 'utf8')
const s2Upstream = readFileSync(join(run.root, 'bench/scenarios/s2/response.sse'), 'utf8')

async function hostCase(
  name: string,
  request: Record<string, unknown>,
  options: {
    config?: Record<string, unknown>
    path?: string
    upstream?: string
    upstreamType?: string
    rawUpstream?: string
    runtimeDelta?: boolean
  } = {},
) {
  await setConfig(run, options.config ?? fallbackConfig)
  const outcome = await exchange(request, {
    catalog: hostCatalog,
    path: options.path ?? clientRequest,
    upstream: () => new Response(
      options.rawUpstream ?? options.upstream ?? s1Upstream,
      { headers: { 'content-type': options.upstreamType ?? (options.rawUpstream ? 'application/json' : jsonType) } }),
  })
  const basePath = `${hostDir}/${name}`
  run.json(`${basePath}.request.json`, request)
  const isStream = request.stream === true
  if (outcome.status === 200 && isStream) {
    const normalized = normalizeIds(outcome.body)
    run.write(`${basePath}.expected.sse`, normalized)
    run.write(`${basePath}.oracle.sse`, normalized)
  } else if (outcome.status === 200) {
    const normalized = normalizeIds(outcome.body)
    run.json(`${basePath}.expected.json`, JSON.parse(normalized))
    run.json(`${basePath}.oracle.json`, JSON.parse(normalized))
  } else {
    const parsed = JSON.parse(outcome.body)
    run.json(`${basePath}.oracle.json`, { status: outcome.status, body: parsed })
    run.json(`${basePath}.expected.json`, options.runtimeDelta ? runtimeErrorBody : parsed)
  }
  if (outcome.dispatches[0]) {
    const captured = JSON.parse(outcome.dispatches[0].body)
    run.json(`${basePath}.out.chat.json`, normalizedChat(captured))
  }
  run.json(`${basePath}.meta.json`, {
    requestStream: isStream,
    oracleStatus: outcome.status,
    expectedStatus: options.runtimeDelta ? 500 : outcome.status,
    upstreamCalls: outcome.dispatches.length,
  })
}

await hostCase('minimal', { model: 'claude-haiku-4.5', store: false, input: [user('hello')], stream: false })
await hostCase(
  'stream',
  { model: 'claude-haiku-4.5', store: false, input: [user('hello')], stream: true },
  { upstream: s2Upstream, upstreamType: sseType })
await hostCase(
  'tool',
  { model: 'host-chat-tool', store: false, input: [user('hello')], stream: false, tools: [fnTool('lookup')] },
  { upstream: JSON.stringify(chatResult({
    content: null,
    tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{"query":"q"}' } }],
  }, { model: 'host-chat-tool', choices: [{ index: 0, message: { role: 'assistant', content: null, tool_calls: [{ id: 'call_1', type: 'function', function: { name: 'lookup', arguments: '{"query":"q"}' } }] }, finish_reason: 'tool_calls' }] })) })
await hostCase(
  'upstream-error',
  { model: 'claude-haiku-4.5', store: false, input: [user('hello')], stream: true },
  { upstream: 'data: {"type":"error","error":{"message":"Boom from upstream."}}\n\n', upstreamType: sseType })
await hostCase(
  'malformed-json',
  { model: 'claude-haiku-4.5', store: false, input: [user('hello')], stream: false },
  { rawUpstream: '{not json', runtimeDelta: true })
await hostCase('store-absent', { model: 'claude-haiku-4.5', input: [user('hello')], stream: false })
await hostCase('store-true', { model: 'claude-haiku-4.5', store: true, input: [user('hello')], stream: false })
await hostCase(
  'flag-off',
  { model: 'claude-sonnet-5', store: false, input: [user('hello')], stream: false },
  { config: { responsesChatCompletionsFallback: false, useFunctionApplyPatch: true } })
run.finish({
  normalization: {
    chatTokenField: 'max_tokens -> max_completion_tokens',
    generatedIds: 'resp_/msg_/fc_/ctc_ <24hex> -> <prefix>_fixture_<n>; created_at -> 1700000000',
  },
})
