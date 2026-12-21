import crypto from 'node:crypto'
import fs from 'node:fs'
import path from 'node:path'
import { parseResponsesInputTokensPayload, parseResponsesPayload } from 'ghc-proxy/src/ingest/validation/responses.ts'
import { configStore } from 'ghc-proxy/src/state/index.ts'

const root = process.env.GHCP_REPO_ROOT || process.cwd()
const dirRel = path.join('tests', 'Ghcp.CodecTests', 'Fixtures', 'OpenAiResponsesProtocol', 'invalid')
const dir = path.join(root, dirRel)

function emit(relPath, content) {
  const target = path.join(root, relPath)
  fs.mkdirSync(path.dirname(target), { recursive: true })
  const bytes = Buffer.from(content)
  fs.writeFileSync(target, bytes)
  console.log(`wrote ${relPath.replaceAll('\\', '/')} sha256=${crypto.createHash('sha256').update(bytes).digest('hex')}`)
}

const base = { model: 'gpt-4.1', input: 'hi' }
const with_ = (extra) => ({ ...base, ...extra })
const item = (extra = {}) => ({ role: 'user', content: 'hi', ...extra })
const content = (extra = {}) => ({ type: 'input_text', text: 'hi', ...extra })
class RawJson {
  constructor(text) {
    this.text = text
  }
}
const raw = (text) => new RawJson(text)
const cases = {}

cases['model-missing'] = { input: 'hi' }
cases['model-empty'] = with_({ model: '' })
cases['model-null'] = with_({ model: null })
cases['model-number'] = with_({ model: 5 })
cases['input-number'] = with_({ input: 5 })
cases['input-array-item-number'] = with_({ input: [5] })
cases['message-role-invalid'] = with_({ input: [{ role: 'bogus', content: 'x' }] })
cases['message-role-missing'] = with_({ input: [{ content: 'x' }] })
cases['message-content-number'] = with_({ input: [{ role: 'user', content: 5 }] })
cases['message-phase-invalid'] = with_({ input: [{ role: 'user', content: 'x', phase: 'draft' }] })
cases['message-content-type-number'] = with_({ input: [item({ type: 5 })] })
cases['function-call-missing-call-id'] = with_({ input: [{ type: 'function_call', name: 'f', arguments: '{}' }] })
cases['function-call-empty-name'] = with_({ input: [{ type: 'function_call', call_id: 'c', name: '', arguments: '{}' }] })
cases['function-call-bad-status'] = with_({ input: [{ type: 'function_call', call_id: 'c', name: 'f', arguments: '{}', status: 'done' }] })
cases['function-output-missing-output'] = with_({ input: [{ type: 'function_call_output', call_id: 'c' }] })
cases['function-output-number'] = with_({ input: [{ type: 'function_call_output', call_id: 'c', output: 5 }] })
cases['function-output-call-id-number'] = with_({ input: [{ type: 'function_call_output', call_id: 5, output: 'x' }] })
cases['reasoning-bad-summary'] = with_({ input: [{ type: 'reasoning', summary: 'auto' }] })
cases['reasoning-summary-item-bad'] = with_({ input: [{ type: 'reasoning', summary: [{ type: 'summary_text', text: 5 }] }] })
cases['reasoning-encrypted-number'] = with_({ input: [{ type: 'reasoning', encrypted_content: 5 }] })
cases['compaction-missing-fields'] = with_({ input: [{ type: 'compaction' }] })
cases['compaction-empty-encrypted'] = with_({ input: [{ type: 'compaction', id: 'c', encrypted_content: '' }] })
cases['item-reference-missing-id'] = with_({ input: [{ type: 'item_reference' }] })
cases['unknown-item-empty-type'] = with_({ input: [{ type: '' }] })
cases['unknown-item-type-number'] = with_({ input: [{ type: 5 }] })
cases['input-text-bad-type'] = with_({ input: [item({ content: [content({ type: 'text' })] })] })
cases['input-text-missing-text'] = with_({ input: [item({ content: [{ type: 'input_text' }] })] })
cases['input-text-text-number'] = with_({ input: [item({ content: [content({ text: 5 })] })] })
cases['input-image-missing-url-file'] = with_({ input: [item({ content: [{ type: 'input_image' }] })] })
cases['input-image-bad-detail'] = with_({ input: [item({ content: [{ type: 'input_image', image_url: 'https://x', detail: 'huge' }] })] })
cases['input-image-url-number'] = with_({ input: [item({ content: [{ type: 'input_image', image_url: 5, file_id: 'f' }] })] })
cases['input-file-missing-all'] = with_({ input: [item({ content: [{ type: 'input_file' }] })] })
cases['input-file-data-no-filename'] = with_({ input: [item({ content: [{ type: 'input_file', file_data: 'data' }] })] })
cases['breakpoint-bad-mode'] = with_({ input: [item({ content: [content({ prompt_cache_breakpoint: { mode: 'auto' } })] })] })
cases['output-image-breakpoint'] = with_({ input: [{ type: 'function_call_output', call_id: 'c', output: [{ type: 'input_image', image_url: 'https://x', prompt_cache_breakpoint: { mode: 'explicit' } }] }] })
cases['temperature-high'] = with_({ temperature: 2.01 })
cases['temperature-negative'] = with_({ temperature: -1 })
cases['temperature-string'] = with_({ temperature: 'x' })
cases['temperature-neg-overflow'] = raw('{\n  "model": "gpt-4.1",\n  "input": "hi",\n  "temperature": -1e400\n}\n')
cases['top-p-high'] = with_({ top_p: 1.01 })
cases['top-p-negative'] = with_({ top_p: -0.1 })
cases['max-output-negative'] = with_({ max_output_tokens: -1 })
cases['max-output-tokens-neg-unsafe'] = with_({ max_output_tokens: -1e300 })
cases['max-output-tokens-pos-overflow'] = raw('{\n  "model": "gpt-4.1",\n  "input": "hi",\n  "max_output_tokens": 1e400\n}\n')
cases['max-output-float'] = with_({ max_output_tokens: 1.5 })
cases['max-output-too-big'] = with_({ max_output_tokens: 9007199254740992 })
cases['max-tool-calls-negative'] = with_({ max_tool_calls: -1 })
cases['max-tool-calls-neg-huge'] = with_({ max_tool_calls: -9007199254740993 })
cases['max-tool-calls-float'] = with_({ max_tool_calls: 1.5 })
cases['stream-string'] = with_({ stream: 'true' })
cases['background-number'] = with_({ background: 5 })
cases['instructions-number'] = with_({ instructions: 5 })
cases['metadata-value-number'] = with_({ metadata: { a: 1 } })
cases['metadata-array'] = with_({ metadata: [] })
cases['stream-options-include-number'] = with_({ stream_options: { include_obfuscation: 5 } })
cases['prompt-cache-options-mode-bad'] = with_({ prompt_cache_options: { mode: 'auto' } })
cases['prompt-cache-options-ttl-bad'] = with_({ prompt_cache_options: { ttl: '1h' } })
cases['prompt-cache-retention-bad'] = with_({ prompt_cache_retention: '1h' })
cases['truncation-bad'] = with_({ truncation: 'never' })
cases['service-tier-bad'] = with_({ service_tier: 'turbo' })
cases['prompt-missing-id'] = with_({ prompt: {} })
cases['prompt-id-empty'] = with_({ prompt: { id: '' } })
cases['prompt-variables-array'] = with_({ prompt: { id: 'p', variables: [] } })
cases['prompt-version-empty'] = with_({ prompt: { id: 'p', version: '' } })
cases['text-format-bad'] = with_({ text: { format: { type: 'xml' } } })
cases['text-json-schema-missing'] = with_({ text: { format: { type: 'json_schema' } } })
cases['text-json-schema-strict-null'] = with_({ text: { format: { type: 'json_schema', name: 'n', schema: {}, strict: null } } })
cases['text-verbosity-bad'] = with_({ text: { verbosity: 'max' } })
cases['reasoning-effort-bad'] = with_({ reasoning: { effort: 'hyper' } })
cases['reasoning-summary-bad'] = with_({ reasoning: { summary: 'verbose' } })
cases['context-management-negative'] = with_({ context_management: [{ type: 'compaction', compact_threshold: -1 }] })
cases['context-management-threshold-neg-unsafe'] = with_({ context_management: [{ type: 'compaction', compact_threshold: -1e300 }] })
cases['context-management-float'] = with_({ context_management: [{ type: 'compaction', compact_threshold: 1.5 }] })
cases['context-management-type-bad'] = with_({ context_management: [{ type: 'prune', compact_threshold: 1 }] })
cases['include-empty-string'] = with_({ include: [''] })
cases['include-number'] = with_({ include: [5] })
cases['conversation-empty'] = with_({ conversation: '' })
cases['conversation-object-missing-id'] = with_({ conversation: {} })
cases['tools-not-array'] = with_({ tools: {} })
cases['tool-empty-object'] = with_({ tools: [{}] })
cases['tool-function-missing-name'] = with_({ tools: [{ type: 'function' }] })
cases['tool-function-empty-name'] = with_({ tools: [{ type: 'function', name: '' }] })
cases['tool-function-params-array'] = with_({ tools: [{ type: 'function', name: 'f', parameters: [] }] })
cases['tool-function-strict-string'] = with_({ tools: [{ type: 'function', name: 'f', strict: 'yes' }] })
cases['tool-function-description-number'] = with_({ tools: [{ type: 'function', name: 'f', description: 5 }] })
cases['tool-choice-string-bad'] = with_({ tool_choice: 'sometimes' })
cases['tool-choice-x-search'] = with_({ tool_choice: { type: 'x_search' } })
cases['tool-choice-allowed-bad-mode'] = with_({ tool_choice: { type: 'allowed_tools', mode: 'never', tools: [] } })
cases['tool-choice-function-missing-name'] = with_({ tool_choice: { type: 'function' } })
cases['tool-choice-mcp-missing-label'] = with_({ tool_choice: { type: 'mcp' } })
cases['tool-choice-custom-missing-name'] = with_({ tool_choice: { type: 'custom' } })
cases['tool-choice-undeclared-function'] = with_({ tools: [{ type: 'function', name: 'f' }], tool_choice: { type: 'function', name: 'nope' } })
cases['tool-choice-undeclared-custom'] = with_({ tools: [{ type: 'custom', name: 'c' }], tool_choice: { type: 'function', name: 'c' } })
cases['tool-choice-apply-patch-off'] = with_({ tools: [{ type: 'custom', name: 'apply_patch' }], tool_choice: { type: 'function', name: 'apply_patch' } })
cases['tool-choice-apply-patch-empty-tools'] = with_({ tools: [], tool_choice: { type: 'function', name: 'apply_patch' } })
cases['top-k-null'] = with_({ top_k: null })
cases['previous-response-conversation'] = with_({ previous_response_id: 'resp_1', conversation: 'conv_1' })
cases['previous-response-conversation-object'] = with_({ previous_response_id: 'resp_1', conversation: { id: 'conv' } })
cases['order-fields'] = { model: '', temperature: 9, top_p: 2, max_output_tokens: -1 }
cases['order-refine-runs-nonabort'] = with_({ model: '', top_k: true, previous_response_id: 'r', conversation: 'c' })
cases['order-refine-skipped-abort'] = with_({ temperature: 'x', top_k: true, previous_response_id: 'r', conversation: 'c' })
cases['root-array'] = []
cases['root-string'] = 'hello'
cases['root-empty-object'] = {}

const inputTokensCases = {}
inputTokensCases['it-empty-object'] = {}
inputTokensCases['it-model-empty'] = { model: '', input: 'hi' }
inputTokensCases['it-model-number'] = { model: 5, input: 'hi' }
inputTokensCases['it-temperature-high'] = { model: 'gpt-4.1', input: 'hi', temperature: 3 }
inputTokensCases['it-max-output-tokens-neg-unsafe'] = { model: 'gpt-4.1', input: 'hi', max_output_tokens: -1e300 }
inputTokensCases['it-max-tool-calls-neg-overflow'] = raw('{\n  "model": "gpt-4.1",\n  "input": "hi",\n  "max_tool_calls": -1e400\n}\n')
inputTokensCases['it-top-k'] = { model: 'gpt-4.1', input: 'hi', top_k: 1 }
inputTokensCases['it-prompt-missing-id'] = { model: 'gpt-4.1', input: 'hi', prompt: {} }
inputTokensCases['it-tool-choice-undeclared'] = { model: 'gpt-4.1', input: 'hi', tools: [{ type: 'function', name: 'f' }], tool_choice: { type: 'function', name: 'nope' } }
inputTokensCases['it-tool-choice-apply-patch-off'] = { model: 'gpt-4.1', input: 'hi', tools: [{ type: 'custom', name: 'apply_patch' }], tool_choice: { type: 'function', name: 'apply_patch' } }

let count = 0
function emitCase(name, spec, inputTokens) {
  const isRaw = spec instanceof RawJson
  const obj = isRaw ? JSON.parse(spec.text) : spec
  let oracle
  const originalPatch = configStore.isFunctionApplyPatchEnabled
  if (name.endsWith('-off')) configStore.isFunctionApplyPatchEnabled = () => false
  try {
    if (inputTokens) parseResponsesInputTokensPayload(structuredClone(obj))
    else parseResponsesPayload(structuredClone(obj))
    console.error('UNEXPECTED SUCCESS', name)
    return
  } catch (e) {
    oracle = e.body
    if (!oracle || !oracle.error || !oracle.error.details) {
      console.error('BAD ERROR', name, e)
      return
    }
  } finally {
    configStore.isFunctionApplyPatchEnabled = originalPatch
  }
  emit(path.join(dirRel, `${name}.in.json`), isRaw ? spec.text : JSON.stringify(obj, null, 2) + '\n')
  emit(path.join(dirRel, `${name}.oracle.json`), JSON.stringify(oracle))
  emit(path.join(dirRel, `${name}.error.json`), JSON.stringify(oracle))
  const meta = {
    contentType: 'application/json',
    kind: 'validation',
    inputTokens,
    applyPatch: !name.endsWith('-off'),
    oracleStatus: 400,
    expectedStatus: 400,
    sources: ['src/ingest/validation/responses.ts:22-439', 'src/ingest/validation/shared.ts:86-229'],
    deltas: [],
  }
  emit(path.join(dirRel, `${name}.meta.json`), JSON.stringify(meta, null, 2) + '\n')
  count++
}

for (const [name, obj] of Object.entries(cases)) emitCase(name, obj, false)
for (const [name, obj] of Object.entries(inputTokensCases)) emitCase(name, obj, true)
console.error('cases', count)
