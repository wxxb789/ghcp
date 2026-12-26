import { readFileSync } from 'node:fs'
import { join } from 'node:path'
import { bench, oracle, requestFixtures } from './oracle-run'
import { catalog, fixtureModel, row, serverHarness, sseType } from './reference-server'
import type { MatrixRow } from './reference-server'

const run = oracle(import.meta.url)
// The reference path is runtime-selected: oracle() validates provenance after entering the sandbox.
const { createServer } = await import(run.ghcProxy('src/server.ts'))
const exchange = await serverHarness(run, () => createServer({ logRequests: false }))

const dir = requestFixtures
const base = { model: fixtureModel, max_tokens: 32 }
const userText = (text: string) => ({ role: 'user', content: text })
const assistantText = (text: string) => ({ role: 'assistant', content: text })
const tool = {
  name: 'lookup',
  description: 'Look a fixture up.',
  input_schema: {
    type: 'object',
    properties: { query: { type: 'string', description: 'A query.', title: 'Ignored title' } },
    required: ['query'],
    $schema: 'http://json-schema.org/draft-07/schema#',
  },
}
const image = { type: 'image', source: { type: 'base64', media_type: 'image/png', data: 'iVBORw0KGgoAAAANSUhEUg==' } }
const searchResult = { type: 'search_result', source: 'fixture-source', title: 'Fixture title', content: [{ type: 'text', text: 'Fixture body.' }] }
const toolUse = { type: 'tool_use', id: 'toolu_fixture', name: 'lookup', input: { query: 'fixture' } }
const toolResult = { type: 'tool_result', tool_use_id: 'toolu_fixture', content: 'fixture output' }
const thinkingBlock = { type: 'thinking', thinking: 'Fixture reasoning.', signature: 'ZmFrZS1ibG9i@rs_fixture' }
const compaction = { type: 'thinking', thinking: 'Thinking...', signature: 'cm1#ZmFrZS1jb21wYWN0@cmp_fixture' }
const format = {
  type: 'json_schema',
  name: 'fixture_schema',
  description: 'A fixture schema.',
  strict: true,
  schema: { type: 'object', properties: { value: { type: 'string' } }, required: ['value'], additionalProperties: false },
}

type Expectation =
  | { kind: 'body', matrixRow: MatrixRow | null, effects?: Record<string, number> }
  | { kind: 'error', matrixRow: MatrixRow | null, code: string, status: number }
  | { kind: 'validator', matrixRow: MatrixRow | null, reason: string }
  | { kind: 'unreachable', matrixRow: MatrixRow | null, reason: string }

const cases: { name: string, payload: object, expectation: Expectation }[] = [
  // The parsed exact table.
  { name: 'system', payload: { ...base, system: 'You are a fixture.', messages: [userText('hello')] }, expectation: { kind: 'body', matrixRow: row('exact', 'system') } },
  { name: 'user-text', payload: { ...base, messages: [userText('hello')] }, expectation: { kind: 'body', matrixRow: row('exact', 'User text') } },
  { name: 'user-image', payload: { ...base, messages: [{ role: 'user', content: [image] }] }, expectation: { kind: 'body', matrixRow: row('exact', 'User image') } },
  {
    name: 'user-tool-result',
    payload: { ...base, messages: [{ role: 'assistant', content: [toolUse] }, { role: 'user', content: [toolResult] }] },
    expectation: { kind: 'body', matrixRow: row('exact', 'User tool_result') },
  },
  {
    name: 'user-search-result',
    payload: { ...base, messages: [{ role: 'user', content: [searchResult] }] },
    expectation: { kind: 'body', matrixRow: row('exact', 'User search_result'), effects: { lossy_search_result_flattened: 1 } },
  },
  {
    name: 'tool-result-search-result',
    payload: {
      ...base,
      messages: [
        { role: 'assistant', content: [toolUse] },
        { role: 'user', content: [{ type: 'tool_result', tool_use_id: 'toolu_fixture', content: [searchResult] }] },
      ],
    },
    expectation: { kind: 'body', matrixRow: row('exact', 'tool_result search_result content'), effects: { lossy_search_result_flattened: 1 } },
  },
  {
    name: 'assistant-text',
    payload: { ...base, messages: [userText('hello'), assistantText('Fixture reply.'), userText('again')] },
    expectation: { kind: 'body', matrixRow: row('exact', 'Assistant text') },
  },
  {
    name: 'assistant-tool-use',
    payload: { ...base, tools: [tool], messages: [{ role: 'assistant', content: [toolUse] }] },
    expectation: { kind: 'body', matrixRow: row('exact', 'Assistant tool_use') },
  },
  {
    name: 'assistant-reasoning',
    payload: { ...base, messages: [{ role: 'assistant', content: [thinkingBlock] }] },
    expectation: { kind: 'body', matrixRow: row('exact', 'Assistant reasoning with proxy replay signature') },
  },
  {
    name: 'assistant-compaction',
    payload: { ...base, messages: [{ role: 'assistant', content: [compaction] }] },
    expectation: { kind: 'body', matrixRow: row('exact', 'Proxy compaction carrier') },
  },
  {
    name: 'function-tools',
    payload: { ...base, tools: [tool], messages: [userText('hello')] },
    expectation: { kind: 'body', matrixRow: row('exact', 'Anthropic function tools') },
  },
  // The parsed policy table.
  {
    name: 'thinking-disabled',
    payload: { ...base, thinking: { type: 'disabled' }, messages: [userText('hello')] },
    expectation: { kind: 'body', matrixRow: row('policy', 'thinking: disabled', 'Lossy') },
  },
  {
    name: 'thinking-adaptive',
    payload: { ...base, thinking: { type: 'adaptive' }, messages: [userText('hello')] },
    expectation: { kind: 'body', matrixRow: row('policy', 'thinking: adaptive with no explicit effort', 'Lossy') },
  },
  {
    name: 'thinking-enabled',
    payload: { ...base, thinking: { type: 'enabled', budget_tokens: 2048 }, messages: [userText('hello')] },
    expectation: { kind: 'body', matrixRow: row('policy', 'thinking: enabled with no explicit effort', 'Lossy'), effects: { 'lossy_field_ignored:thinking.budget_tokens': 1 } },
  },
  {
    name: 'output-effort',
    payload: { ...base, output_config: { effort: 'low' }, messages: [userText('hello')] },
    expectation: { kind: 'body', matrixRow: row('policy', 'output_config.effort', 'Lossy') },
  },
  {
    name: 'output-format',
    payload: { ...base, output_config: { format }, messages: [userText('hello')] },
    expectation: { kind: 'body', matrixRow: row('policy', 'output_config.format', 'Lossy') },
  },
  {
    name: 'tool-addition',
    payload: {
      ...base,
      tools: [tool],
      messages: [{ role: 'user', content: 'hello' }, { role: 'system', content: [{ type: 'tool_addition', tool: { type: 'function', name: 'lookup' } }] }],
    },
    expectation: { kind: 'body', matrixRow: row('policy', 'Mid-conversation tool_addition', 'Lossy'), effects: { 'lossy_field_ignored:messages[*].content[*]': 1 } },
  },
  {
    name: 'tool-removal',
    payload: {
      ...base,
      messages: [{ role: 'user', content: 'hello' }, { role: 'system', content: [{ type: 'tool_removal', tool: { type: 'function', name: 'lookup' } }] }],
    },
    expectation: { kind: 'body', matrixRow: row('policy', 'Mid-conversation tool_removal', 'Lossy'), effects: { lossy_system_tool_removal_flattened: 1 } },
  },
  {
    name: 'tool-reference',
    payload: {
      ...base,
      messages: [
        { role: 'assistant', content: [toolUse] },
        {
          role: 'user',
          content: [{ type: 'tool_result', tool_use_id: 'toolu_fixture', content: [{ type: 'tool_reference', tool_name: 'lookup' }] }],
        },
      ],
    },
    expectation: {
      kind: 'validator',
      matrixRow: row('policy', 'tool_result.tool_reference', 'Lossy'),
      reason: 'the Messages validator rejects tool_reference while acceptToolReference stays false',
    },
  },
  {
    name: 'apply-patch-custom',
    payload: {
      ...base,
      tools: [{ type: 'custom', name: 'apply_patch', description: 'Patch files.', input_schema: { type: 'object', properties: { input: { type: 'string' } } } }],
      messages: [userText('hello')],
    },
    expectation: {
      kind: 'unreachable',
      matrixRow: row('policy', 'apply_patch custom tool', 'Lossy'),
      reason: 'the Messages validator treats type:"custom" as a function tool, so the Responses shim never applies',
    },
  },
  {
    name: 'context-compaction',
    payload: { ...base, max_tokens: 64, messages: [userText('hello'), assistantText('reply'), userText('again')] },
    expectation: {
      kind: 'unreachable',
      matrixRow: row('policy', 'Responses context compaction', 'Lossy'),
      reason: 'nothing on the Messages boundary requests context compaction; 0011 owns the policy',
    },
  },
  // The parsed Unsupported list.
  {
    name: 'stop-sequences',
    payload: { ...base, stop_sequences: ['END'], messages: [userText('hello')] },
    expectation: { kind: 'error', matrixRow: row('unsupported', 'stop_sequences', 'Unsupported'), code: 'unsupported_stop_sequences', status: 400 },
  },
  {
    name: 'service-tier',
    payload: { ...base, service_tier: 'auto', messages: [userText('hello')] },
    expectation: { kind: 'error', matrixRow: row('unsupported', 'service_tier', 'Unsupported'), code: 'unsupported_service_tier', status: 400 },
  },
  {
    name: 'builtin-tool',
    payload: { ...base, tools: [{ type: 'web_search_20250305', name: 'web_search', max_uses: 3 }], messages: [userText('hello')] },
    expectation: {
      kind: 'error',
      matrixRow: row('unsupported', 'Anthropic built-in/toolset definitions (unsupported_server_tool)', 'Unsupported'),
      code: 'unsupported_server_tool',
      status: 400,
    },
  },
  // The parser-invisible extras (matrixRow: null).
  {
    name: 'system-message',
    payload: { ...base, messages: [{ role: 'system', content: [{ type: 'text', text: 'Fixture system message.' }] }, userText('hello')] },
    expectation: { kind: 'body', matrixRow: null },
  },
  {
    name: 'document-file',
    payload: { ...base, messages: [{ role: 'user', content: [{ type: 'document', source: { type: 'file', file_id: 'file_fixture' } }] }] },
    expectation: { kind: 'body', matrixRow: null },
  },
  {
    name: 'document-url',
    payload: { ...base, messages: [{ role: 'user', content: [{ type: 'document', source: { type: 'url', url: 'https://example.test/fixture.txt' } }] }] },
    expectation: { kind: 'body', matrixRow: null },
  },
  {
    name: 'document-base64',
    payload: { ...base, messages: [{ role: 'user', content: [{ type: 'document', source: { type: 'base64', media_type: 'text/plain', data: 'aGVsbG8=' } }] }] },
    expectation: { kind: 'body', matrixRow: null },
  },
  {
    name: 'document-text',
    payload: { ...base, messages: [{ role: 'user', content: [{ type: 'document', source: { type: 'text', data: 'Fixture document text.' } }] }] },
    expectation: { kind: 'body', matrixRow: null },
  },
  {
    name: 'document-omitted',
    payload: { ...base, messages: [{ role: 'user', content: [{ type: 'document', source: { type: 'content', content: [{ type: 'text', text: 'inline' }] } }] }] },
    expectation: { kind: 'body', matrixRow: null },
  },
  {
    name: 'document-in-tool-result',
    payload: {
      ...base,
      messages: [
        { role: 'assistant', content: [toolUse] },
        {
          role: 'user',
          content: [{ type: 'tool_result', tool_use_id: 'toolu_fixture', content: [{ type: 'document', source: { type: 'text', data: 'Fixture document text.' } }] }],
        },
      ],
    },
    expectation: { kind: 'body', matrixRow: null, effects: { lossy_document_flattened: 1 } },
  },
  {
    name: 'server-tool-use',
    payload: { ...base, messages: [{ role: 'assistant', content: [{ type: 'server_tool_use', id: 'srv_fixture', name: 'web_search', input: { query: 'fixture' } }] }] },
    expectation: { kind: 'body', matrixRow: null },
  },
  {
    name: 'server-tool-result',
    payload: {
      ...base,
      messages: [
        { role: 'assistant', content: [{ type: 'server_tool_use', id: 'srv_fixture', name: 'web_search', input: { query: 'fixture' } }] },
        { role: 'user', content: [{ type: 'web_search_tool_result', tool_use_id: 'srv_fixture', content: [{ type: 'text', text: 'Fixture result.' }] }] },
      ],
    },
    expectation: { kind: 'body', matrixRow: null },
  },
  { name: 'tool-choice-absent', payload: { ...base, tools: [tool], messages: [userText('hello')] }, expectation: { kind: 'body', matrixRow: null } },
  {
    name: 'tool-choice-auto',
    payload: { ...base, tools: [tool], tool_choice: { type: 'auto' }, messages: [userText('hello')] },
    expectation: { kind: 'body', matrixRow: null },
  },
  {
    name: 'tool-choice-any',
    payload: { ...base, tools: [tool], tool_choice: { type: 'any' }, messages: [userText('hello')] },
    expectation: { kind: 'body', matrixRow: null },
  },
  {
    name: 'tool-choice-tool',
    payload: { ...base, tools: [tool], tool_choice: { type: 'tool', name: 'lookup' }, messages: [userText('hello')] },
    expectation: { kind: 'body', matrixRow: null },
  },
  {
    name: 'tool-choice-tool-without-name',
    payload: { ...base, tools: [tool], tool_choice: { type: 'tool' }, messages: [userText('hello')] },
    expectation: { kind: 'validator', matrixRow: null, reason: 'the Messages validator requires tool_choice.name' },
  },
  {
    name: 'tool-choice-none',
    payload: { ...base, tools: [tool], tool_choice: { type: 'none' }, messages: [userText('hello')] },
    expectation: { kind: 'body', matrixRow: null },
  },
  {
    name: 'user-id-parse',
    payload: { ...base, metadata: { user_id: 'user_fixture_account_session_fixture' }, messages: [userText('hello')] },
    expectation: { kind: 'body', matrixRow: null },
  },
  {
    name: 'metadata-copy',
    payload: { ...base, metadata: { user_id: 'plain-fixture', fixture_key: 'kept' }, messages: [userText('hello')] },
    expectation: { kind: 'body', matrixRow: null },
  },
  {
    name: 'image-in-tool-result',
    payload: {
      ...base,
      messages: [
        { role: 'assistant', content: [toolUse] },
        { role: 'user', content: [{ type: 'tool_result', tool_use_id: 'toolu_fixture', content: [image] }] },
      ],
    },
    expectation: { kind: 'body', matrixRow: null },
  },
  {
    name: 'parallel-tool-calls-include',
    payload: { ...base, thinking: { type: 'adaptive' }, tools: [tool], messages: [userText('hello')] },
    expectation: { kind: 'body', matrixRow: null },
  },
  {
    name: 'is-error-incomplete',
    payload: {
      ...base,
      messages: [
        { role: 'assistant', content: [toolUse] },
        { role: 'user', content: [{ type: 'tool_result', tool_use_id: 'toolu_fixture', content: 'failed', is_error: true }] },
      ],
    },
    expectation: { kind: 'body', matrixRow: null },
  },
  { name: 'top-k-forwarded', payload: { ...base, top_k: 5, messages: [userText('hello')] }, expectation: { kind: 'body', matrixRow: null } },
  {
    name: 'empty-string-content',
    payload: { ...base, messages: [userText('hi'), assistantText(''), userText('')] },
    expectation: { kind: 'body', matrixRow: null },
  },
  {
    name: 'assistant-content-output-text',
    payload: {
      ...base,
      messages: [userText('hello'), { role: 'assistant', content: [{ type: 'text', text: 'Fixture reply.' }] }, userText('again')],
    },
    expectation: { kind: 'body', matrixRow: null },
  },
  {
    name: 'tool-addition-definition',
    payload: {
      ...base,
      messages: [
        {
          role: 'system',
          content: [{
            type: 'tool_addition',
            tool: { type: 'custom', name: 'lookup' },
            definition: { name: 'lookup', description: 'fixture lookup', input_schema: { type: 'object' } },
          }],
        },
        userText('hello'),
      ],
    },
    expectation: { kind: 'error', matrixRow: null, code: 'unsupported_tool_addition_definition', status: 400 },
  },
  {
    name: 'invalid-tool-schema',
    payload: { ...base, tools: [{ name: 'lookup' }], messages: [userText('hello')] },
    expectation: { kind: 'validator', matrixRow: null, reason: 'the Messages validator rejects a tool without name/input_schema first' },
  },
  {
    name: 'ignored-fields-counted',
    payload: {
      ...base,
      container: 'fixture-container',
      metadata: { user_id: 'plain-fixture', fixture_extension: 'kept' },
      system: [
        { type: 'text', text: 'Fixture system.', cache_control: { type: 'ephemeral' } },
        { type: 'text', text: 'Second fixture system.', cache_control: { type: 'ephemeral' } },
      ],
      thinking: { type: 'disabled' },
      output_config: { effort: 'high' },
      tools: [{ ...tool, strict: true }, { ...tool, name: 'lookup2', strict: true }],
      tool_choice: { type: 'auto', disable_parallel_tool_use: true },
      messages: [
        {
          role: 'user',
          content: [
            { type: 'document', title: 'Ignored title', source: { type: 'text', data: 'Fixture document text.' } },
            { type: 'document', title: 'Second ignored title', source: { type: 'text', data: 'Second fixture document text.' } },
            { type: 'text', text: 'Fixture text.', cache_control: { type: 'ephemeral' }, citations: [{ type: 'citation', cited_text: 'Fixture.' }] },
            { type: 'text', text: 'Second fixture text.', cache_control: { type: 'ephemeral' }, citations: [{ type: 'citation', cited_text: 'Second fixture.' }] },
          ],
        },
      ],
    },
    expectation: {
      kind: 'body',
      matrixRow: null,
      effects: {
        'lossy_field_ignored:container': 1,
        'lossy_field_ignored:messages[*].content[*].title': 2,
        'lossy_field_ignored:system[*].cache_control': 2,
        'lossy_field_ignored:messages[*].content[*].cache_control': 2,
        'lossy_field_ignored:messages[*].content[*].citations': 2,
        'lossy_field_ignored:tools[*].strict': 2,
        'lossy_field_ignored:tool_choice.disable_parallel_tool_use': 1,
        'lossy_field_ignored:output_config.effort': 1,
      },
    },
  },
]

for (const entry of cases) {
  const outcome = await exchange(entry.payload)
  const dispatch = outcome.dispatches[0]
  const path = `${dir}/${entry.name}`
  const expectation = entry.expectation
  run.json(`${path}.in.json`, entry.payload)

  const meta: Record<string, unknown> = {
    matrixRow: expectation.matrixRow,
    catalog,
    inboundHeaders: { 'content-type': 'application/json' },
    oracleStatus: outcome.status,
    expectedStatus: expectation.kind === 'error' ? expectation.status : outcome.status,
    upstreamCalls: outcome.dispatches.length,
  }
  if (expectation.kind === 'validator' || expectation.kind === 'unreachable') {
    meta.notApplicable = expectation.reason
  }

  if (expectation.kind === 'error') {
    if (dispatch) throw new Error(`${entry.name}: a rejected request still dispatched ${dispatch.path}`)
    run.json(`${path}.oracle.json`, { status: outcome.status, body: JSON.parse(outcome.body) })
    run.json(`${path}.error.json`, {
      status: expectation.status,
      type: 'translation_error',
      code: expectation.code,
      param: null,
    })
  } else if (dispatch) {
    if (dispatch.path !== '/responses') throw new Error(`${entry.name}: dispatched ${dispatch.path}`)
    run.json(`${path}.oracle.json`, JSON.parse(dispatch.body))
    run.json(`${path}.out.responses.json`, JSON.parse(dispatch.body))
  } else {
    run.json(`${path}.oracle.json`, { status: outcome.status, body: JSON.parse(outcome.body) })
  }

  if (expectation.kind === 'body' && expectation.effects) run.json(`${path}.effects.json`, expectation.effects)
  run.json(`${path}.meta.json`, meta)
}

// ---- Response direction: one finite Responses result per case ------------------------------

const responseBody = (over: object) => ({
  id: 'resp_fixture',
  object: 'response',
  model: fixtureModel,
  status: 'completed',
  output: [],
  usage: { input_tokens: 10, output_tokens: 5 },
  ...over,
})

async function responseCase(name: string, body: object) {
  const payload = { model: fixtureModel, max_tokens: 32, stream: false, messages: [userText('hello')] }
  const outcome = await exchange(payload, {
    upstream: () => Response.json(body, { headers: { 'content-type': 'application/json' } }),
  })
  if (outcome.status !== 200) throw new Error(`${name}: ${outcome.status} ${outcome.body}`)
  const path = `${requestFixtures}/response/${name}`
  const translated = JSON.parse(outcome.body)
  run.json(`${path}.upstream.json`, body)
  run.json(`${path}.oracle.json`, translated)
  run.json(`${path}.client.json`, translated)
  run.json(`${path}.meta.json`, { requestStream: false, upstreamStatus: 200 })
}

const callItem = { type: 'function_call', call_id: 'call_1', name: 'lookup', arguments: '{"q":"v"}' }
const reasoningItem = { type: 'reasoning', id: 'rs_1', summary: [{ type: 'summary_text', text: 'Why.' }], encrypted_content: 'enc' }
const compactionItem = { type: 'compaction', id: 'cmp_1', encrypted_content: 'cenc' }

const responses: [string, object][] = [
  ['reasoning-carrier', responseBody({ output: [reasoningItem, { type: 'message', content: [{ type: 'output_text', text: 'Reply.' }] }] })],
  ['reasoning-without-summary', responseBody({ output: [{ type: 'reasoning', id: 'rs_2' }] })],
  ['reasoning-empty-summary', responseBody({ output: [{ type: 'reasoning', id: 'rs_3', summary: [{ type: 'summary_text', text: '   ' }] }] })],
  ['function-call', responseBody({ output: [callItem] })],
  ['function-call-array-arguments', responseBody({ output: [{ ...callItem, arguments: '[1,2]' }] })],
  ['function-call-invalid-arguments', responseBody({ output: [{ ...callItem, arguments: 'not json' }] })],
  ['function-call-empty-arguments', responseBody({ output: [{ ...callItem, arguments: '' }] })],
  [
    'text-and-refusal',
    responseBody({ output: [{ type: 'message', content: [{ type: 'output_text', text: 'A' }, { type: 'refusal', refusal: 'B' }] }] }),
  ],
  ['text-only', responseBody({ output: [{ type: 'message', content: [{ type: 'output_text', text: 'Only.' }] }] })],
  ['compaction', responseBody({ output: [compactionItem] })],
  ['completed-end-turn', responseBody({ output: [{ type: 'message', content: [{ type: 'output_text', text: 'Done.' }] }] })],
  ['completed-tool-use', responseBody({ output: [callItem, { type: 'message', content: [{ type: 'output_text', text: 'Calling.' }] }] })],
  [
    'incomplete-max-output-tokens',
    responseBody({
      status: 'incomplete',
      incomplete_details: { reason: 'max_output_tokens' },
      output: [{ type: 'message', content: [{ type: 'output_text', text: 'Cut.' }] }],
    }),
  ],
  [
    'incomplete-content-filter',
    responseBody({ status: 'incomplete', incomplete_details: { reason: 'content_filter' }, output: [] }),
  ],
  [
    'incomplete-other',
    responseBody({ status: 'incomplete', incomplete_details: { reason: 'other' }, output: [] }),
  ],
  [
    'usage-cache-split',
    responseBody({
      usage: { input_tokens: 100, output_tokens: 7, input_tokens_details: { cached_tokens: 40, cache_write_tokens: 9 } },
      output: [{ type: 'message', content: [{ type: 'output_text', text: 'Cached.' }] }],
    }),
  ],
  ['usage-absent', { id: 'resp_fixture', object: 'response', model: fixtureModel, status: 'completed', output: [] }],
  ['usage-null', responseBody({ usage: null })],
  ['usage-null-tokens', responseBody({ usage: { input_tokens: null, output_tokens: null } })],
  ['output-text-fallback', responseBody({ output: [], output_text: 'Fallback.' })],
  ['function-call-without-id', responseBody({ output: [{ ...callItem, call_id: undefined }] })],
]
for (const [name, body] of responses) await responseCase(name, body)

// ---- Stream direction: one Responses SSE stream per case -----------------------------------

const frame = (event: string, data: object) => `event: ${event}\ndata: ${JSON.stringify(data)}\n\n`
const created = (over: object = {}) =>
  frame('response.created', {
    type: 'response.created',
    response: { id: 'resp_fixture', model: fixtureModel, status: 'in_progress', usage: { input_tokens: 10, output_tokens: 0 }, ...over },
  })
const itemAdded = (outputIndex: number, item: object) =>
  frame('response.output_item.added', { type: 'response.output_item.added', output_index: outputIndex, item })
const itemDone = (outputIndex: number, item: object) =>
  frame('response.output_item.done', { type: 'response.output_item.done', output_index: outputIndex, item })
const textDelta = (outputIndex: number, contentIndex: number, delta: string) =>
  frame('response.output_text.delta', { type: 'response.output_text.delta', output_index: outputIndex, content_index: contentIndex, delta })
const textDone = (outputIndex: number, contentIndex: number, text: string) =>
  frame('response.output_text.done', { type: 'response.output_text.done', output_index: outputIndex, content_index: contentIndex, text })
const summaryDelta = (outputIndex: number, summaryIndex: number, delta: string) =>
  frame('response.reasoning_summary_text.delta', {
    type: 'response.reasoning_summary_text.delta',
    output_index: outputIndex,
    summary_index: summaryIndex,
    delta,
  })
const summaryDone = (outputIndex: number, summaryIndex: number, text: string) =>
  frame('response.reasoning_summary_text.done', {
    type: 'response.reasoning_summary_text.done',
    output_index: outputIndex,
    summary_index: summaryIndex,
    text,
  })
const argumentsDelta = (outputIndex: number, delta: string) =>
  frame('response.function_call_arguments.delta', {
    type: 'response.function_call_arguments.delta',
    output_index: outputIndex,
    delta,
  })
const argumentsDone = (outputIndex: number, args: string) =>
  frame('response.function_call_arguments.done', {
    type: 'response.function_call_arguments.done',
    output_index: outputIndex,
    arguments: args,
  })
const terminal = (type: string, response: object) => frame(type, { type, response })
const completed = (output: object[] = [], usage: object = { input_tokens: 10, output_tokens: 5 }) =>
  terminal('response.completed', { id: 'resp_fixture', model: fixtureModel, status: 'completed', output, usage })
const streamCall = { type: 'function_call', call_id: 'call_1', name: 'lookup', arguments: '' }

const malformedJsonDelta = 'messages-responses-stream-json-error'
const malformedJsonMessage = "JSON Parse error: Expected '}'"
const pinnedMalformedJsonMessage = 'Responses stream carried a frame whose data was not JSON.'
const shapeDelta = 'messages-responses-stream-shape-error'
const pinnedShapeMessage = 'Responses stream carried a frame whose shape was unexpected.'

// A stream pin names the parity deltas the case records and, where the reference's own text or
// payload cannot be reproduced (engine error wording, NaN usage), the client body ghcp owes.
type StreamPin = { deltas?: string[], transforms?: { from: string, to: string }[], client?: string }

async function streamCase(name: string, wire: string, pin?: StreamPin) {
  const payload = { model: fixtureModel, max_tokens: 32, stream: true, messages: [userText('hello')] }
  const outcome = await exchange(payload, {
    upstream: () => new Response(wire, { headers: { 'content-type': sseType } }),
  })
  if (outcome.status !== 200) throw new Error(`${name}: ${outcome.status} ${outcome.body}`)
  let client = outcome.body
  for (const transform of pin?.transforms ?? []) {
    if (!client.includes(transform.from)) throw new Error(`${name}: oracle did not carry ${transform.from}`)
    client = client.replaceAll(transform.from, transform.to)
  }

  if (pin?.client !== undefined) client = pin.client

  const path = `${requestFixtures}/stream/${name}`
  run.write(`${path}.upstream.sse`, wire)
  run.write(`${path}.oracle.sse`, outcome.body)
  run.write(`${path}.client.sse`, client)
  run.json(`${path}.meta.json`, {
    requestStream: true,
    upstreamStatus: 200,
    deltas: (pin?.deltas ?? []).map(id => ({ id })),
  })
}

const streams: [string, string][] = [
  ['message-start', created() + completed()],
  ['item-added-with-arguments', created() + itemAdded(0, { ...streamCall, arguments: '{"q":"v"}' }) + completed()],
  ['item-added-without-arguments', created() + itemAdded(0, streamCall) + completed()],
  ['argument-delta', created() + itemAdded(0, streamCall) + argumentsDelta(0, '{"q":') + completed()],
  [
    'arguments-done-with-delta',
    created() + itemAdded(0, streamCall) + argumentsDelta(0, '{"q":1}') + argumentsDone(0, '{"q":1') + completed(),
  ],
  ['arguments-done-without-delta', created() + itemAdded(0, streamCall) + argumentsDone(0, '{"q":1}') + completed()],
  [
    'arguments-empty-delta',
    created() + itemAdded(0, streamCall) + argumentsDelta(0, '') + argumentsDone(0, '{"q":1}') + completed(),
  ],
  ['text-delta', created() + textDelta(0, 0, 'Hello.') + completed()],
  ['text-done-only', created() + textDone(0, 0, 'Hello.') + completed()],
  ['summary-delta', created() + summaryDelta(0, 0, 'Thinking.') + completed()],
  ['summary-done-only', created() + summaryDone(0, 0, 'Thinking.') + completed()],
  [
    'multi-part-summary',
    created()
      + summaryDelta(0, 0, 'First.')
      + summaryDone(0, 1, 'Second.')
      + itemDone(0, reasoningItem)
      + completed([reasoningItem]),
  ],
  [
    'reasoning-signature',
    created() + summaryDelta(0, 0, 'Why.') + itemDone(0, reasoningItem) + completed([reasoningItem]),
  ],
  [
    'reasoning-without-summary',
    created() + itemDone(0, { type: 'reasoning', id: 'rs_2' }) + completed([reasoningItem]),
  ],
  [
    'compaction',
    created() + itemDone(0, compactionItem) + completed([compactionItem]),
  ],
  [
    'function-call-close',
    created()
      + itemAdded(0, streamCall)
      + argumentsDelta(0, '{"q":1}')
      + itemDone(0, { ...streamCall, arguments: '{"q":1}' })
      + completed([streamCall]),
  ],
  [
    'completed-closes-all',
    created() + textDelta(0, 0, 'Hello.') + itemAdded(1, streamCall) + argumentsDelta(1, '{"q":') + completed(),
  ],
  [
    'incomplete',
    created()
      + textDelta(0, 0, 'Cut.')
      + terminal('response.incomplete', {
        id: 'resp_fixture',
        model: fixtureModel,
        status: 'incomplete',
        incomplete_details: { reason: 'max_output_tokens' },
        output: [],
        usage: { input_tokens: 10, output_tokens: 5 },
      }),
  ],
  [
    'failed-closes-nothing',
    created() + textDelta(0, 0, 'Hello.') + terminal('response.failed', { error: { message: 'Boom.' } }),
  ],
  ['error-closes-nothing', created() + textDelta(0, 0, 'Hello.') + frame('error', { type: 'error', message: 'Boom.' })],
  ['eof', created() + textDelta(0, 0, 'Hello.')],
  ['duplicate-terminal', created() + textDelta(0, 0, 'Hello.') + completed() + completed()],
  ['ping', created() + 'event: ping\ndata: {"type":"ping"}\n\n' + completed()],
  ['empty-data-skipped', created() + 'event: response.output_text.delta\n\n' + textDelta(0, 0, 'Hello.') + completed()],
  [
    'malformed-json',
    created() + 'event: response.output_item.added\ndata: {not json}\n\n',
  ],
  [
    'malformed-frame-trailing-comma',
    created() + 'event: response.output_text.delta\ndata: {"type":"response.output_text.delta","delta":"x",}\n\n',
  ],
  [
    'malformed-frame-missing-envelope',
    created() + 'event: response.completed\ndata: {"type":"response.completed"}\n\n',
  ],
  [
    'usage-not-a-number',
    created({ usage: { input_tokens: 'ten', output_tokens: 0 } }) + completed(),
  ],
  ['usage-null', created({ usage: null }) + textDelta(0, 0, 'Hello.') + terminal('response.completed', { id: 'resp_fixture', model: fixtureModel, status: 'completed', output: [], usage: null })],
  ['usage-null-tokens', created({ usage: { input_tokens: null, output_tokens: 0 } }) + textDelta(0, 0, 'Hello.') + terminal('response.completed', { id: 'resp_fixture', model: fixtureModel, status: 'completed', output: [], usage: { input_tokens: 10, output_tokens: null } })],
  ['malformed-frame-trailing-garbage', created() + 'event: response.output_text.delta\ndata: {"type":"response.output_text.delta","output_index":0,"content_index":0,"delta":"x" garbage}\n\n' + completed()],
  [
    'malformed-frame-null-root',
    created() + 'event: response.completed\ndata: null\n\n',
  ],
  [
    'reopen-completed-block',
    created() + itemAdded(0, streamCall) + itemDone(0, { ...streamCall, arguments: '{}' }) + argumentsDelta(0, '{}') + completed(),
  ],
]
const streamPins: Record<string, StreamPin> = {
  'malformed-json': {
    deltas: [malformedJsonDelta],
    transforms: [{ from: malformedJsonMessage, to: pinnedMalformedJsonMessage }],
  },
  'malformed-frame-trailing-comma': {
    deltas: [malformedJsonDelta],
    transforms: [{
      from: 'JSON Parse error: Property name must be a string literal',
      to: pinnedMalformedJsonMessage,
    }],
  },
  'malformed-frame-missing-envelope': {
    deltas: [shapeDelta],
    transforms: [{
      from: "undefined is not an object (evaluating 'response.status')",
      to: pinnedShapeMessage,
    }],
  },
  'usage-not-a-number': {
    // The reference emits `input_tokens: null` and keeps streaming, a payload ghcp's typed usage
    // cannot carry; the cell reports the frame instead of forwarding a silent null.
    deltas: [shapeDelta],
    client: `event: error\ndata: {"type":"error","error":{"type":"api_error","message":"${pinnedShapeMessage}"}}\n\n`,
  },
  'malformed-frame-trailing-garbage': {
    deltas: [malformedJsonDelta],
    transforms: [{
      from: malformedJsonMessage,
      to: pinnedMalformedJsonMessage,
    }],
  },
  'malformed-frame-null-root': {
    deltas: [shapeDelta],
    transforms: [{
      from: "null is not an object (evaluating 'event.type')",
      to: pinnedShapeMessage,
    }],
  },
}
for (const [name, wire] of streams) {
  await streamCase(name, wire, streamPins[name])
}

// ---- S6: the S3 request against a Responses-only model, streamed ---------------------------------

const s6Request = { ...JSON.parse(readFileSync(join(run.root, 'bench/scenarios/s3/request.json'), 'utf8')), model: fixtureModel, stream: true }
const s6Reasoning = { type: 'reasoning', id: 'rs_s6', summary: [{ type: 'summary_text', text: 'Fixture prelude.' }], encrypted_content: 'enc_s6' }
const s6Call = { type: 'function_call', call_id: 'call-s6', name: 'read', arguments: '{"data":"fixture"}' }
const s6Wire = [
  created(),
  summaryDelta(0, 0, 'Fixture prelude.'),
  itemDone(0, s6Reasoning),
  itemAdded(1, { ...s6Call, arguments: '' }),
  argumentsDelta(1, '{"data":'),
  argumentsDelta(1, '"fixture"}'),
  itemDone(1, s6Call),
  itemAdded(2, { type: 'message', role: 'assistant', content: [] }),
  textDelta(2, 0, 'Calling the tool.'),
  textDone(2, 0, 'Calling the tool.'),
  itemDone(2, { type: 'message', role: 'assistant', content: [{ type: 'output_text', text: 'Calling the tool.' }] }),
  completed([s6Reasoning, s6Call], { input_tokens: 3100, output_tokens: 250, input_tokens_details: { cached_tokens: 1000 } }),
].join('')
const s6 = await exchange(s6Request, { upstream: () => new Response(s6Wire, { headers: { 'content-type': sseType } }) })
const s6Dispatch = s6.dispatches[0]
if (s6.status !== 200 || s6Dispatch?.path !== '/responses') throw new Error(`Unexpected S6 exchange: ${s6.status} ${s6Dispatch?.path}`)
const s6Directory = `${bench}/s6`
run.write(`${s6Directory}/request.json`, `${JSON.stringify(s6Request)}\n`)
run.write(`${s6Directory}/response.sse`, s6Wire)
run.write(`${s6Directory}/client.messages.sse`, s6.body)
run.json(`${s6Directory}/upstream.responses.oracle.json`, JSON.parse(s6Dispatch.body))
run.json(`${s6Directory}/upstream.responses.json`, JSON.parse(s6Dispatch.body))
run.json(`${s6Directory}/upstream.responses.meta.json`, {
  oracleStatus: s6.status,
  expectedStatus: s6.status,
  deltas: [],
  upstreamCalls: s6.dispatches.length,
})

run.finish()
