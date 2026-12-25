import { oracle, requestFixtures } from './oracle-run'
import { catalog, fixtureModel, row, serverHarness } from './reference-server'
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
    expectation: { kind: 'body', matrixRow: row('policy', 'thinking: disabled') },
  },
  {
    name: 'thinking-adaptive',
    payload: { ...base, thinking: { type: 'adaptive' }, messages: [userText('hello')] },
    expectation: { kind: 'body', matrixRow: row('policy', 'thinking: adaptive with no explicit effort') },
  },
  {
    name: 'thinking-enabled',
    payload: { ...base, thinking: { type: 'enabled', budget_tokens: 2048 }, messages: [userText('hello')] },
    expectation: { kind: 'body', matrixRow: row('policy', 'thinking: enabled with no explicit effort'), effects: { 'lossy_field_ignored:thinking.budget_tokens': 1 } },
  },
  {
    name: 'output-effort',
    payload: { ...base, output_config: { effort: 'low' }, messages: [userText('hello')] },
    expectation: { kind: 'body', matrixRow: row('policy', 'output_config.effort') },
  },
  {
    name: 'output-format',
    payload: { ...base, output_config: { format }, messages: [userText('hello')] },
    expectation: { kind: 'body', matrixRow: row('policy', 'output_config.format') },
  },
  {
    name: 'tool-addition',
    payload: {
      ...base,
      tools: [tool],
      messages: [{ role: 'user', content: 'hello' }, { role: 'system', content: [{ type: 'tool_addition', tool: { type: 'function', name: 'lookup' } }] }],
    },
    expectation: { kind: 'body', matrixRow: row('policy', 'Mid-conversation tool_addition'), effects: { 'lossy_field_ignored:messages[*].content[*]': 1 } },
  },
  {
    name: 'tool-removal',
    payload: {
      ...base,
      messages: [{ role: 'user', content: 'hello' }, { role: 'system', content: [{ type: 'tool_removal', tool: { type: 'function', name: 'lookup' } }] }],
    },
    expectation: { kind: 'body', matrixRow: row('policy', 'Mid-conversation tool_removal'), effects: { lossy_system_tool_removal_flattened: 1 } },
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
      matrixRow: row('policy', 'tool_result.tool_reference'),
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
      matrixRow: row('policy', 'apply_patch custom tool'),
      reason: 'the Messages validator treats type:"custom" as a function tool, so the Responses shim never applies',
    },
  },
  {
    name: 'context-compaction',
    payload: { ...base, max_tokens: 64, messages: [userText('hello'), assistantText('reply'), userText('again')] },
    expectation: {
      kind: 'unreachable',
      matrixRow: row('policy', 'Responses context compaction'),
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
      messages: [{ role: 'user', content: [{ type: 'document', title: 'Ignored title', source: { type: 'text', data: 'Fixture document text.' } }] }],
    },
    expectation: {
      kind: 'body',
      matrixRow: null,
      effects: { 'lossy_field_ignored:container': 1, 'lossy_field_ignored:messages[*].content[*].title': 1 },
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

run.finish()
