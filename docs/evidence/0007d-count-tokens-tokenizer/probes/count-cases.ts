/**
 * The 42 count cases of goal 0007d: the 11 pinned probe values of the contract's section B plus the 31
 * additional cases its threshold row lists. Every body is a valid `/v1/messages/count_tokens` request;
 * a `chatBody` case is a counter-level body no Anthropic request can produce.
 */
export interface CatalogRow {
  id: string
  supported_endpoints?: string[]
  capabilities: { tokenizer?: string, supports?: Record<string, unknown>, limits?: Record<string, unknown> }
}

export interface CountCase {
  id: string
  /** The Anthropic count request. */
  body?: Record<string, unknown>
  /** A Chat-shaped body the counter walks directly (counter-level cases). */
  chatBody?: Record<string, unknown>
  /** The id whose family drives the factor, when it differs from `body.model`. */
  requestedModel?: string
  catalog: CatalogRow[]
  /**
   * The rows the oracle runs with, when they must differ from the rows ghcp runs with. The number only
   * depends on the encoding, the constants and the family, so a row that carries those is an exact oracle
   * for a body ghc-proxy refuses (its model lookup has no family fallback).
   */
  oracleCatalog?: CatalogRow[]
  /** A body substitution the oracle needs; ghcp still runs `body`. */
  oracleBody?: Record<string, unknown>
  /** `MODEL_FALLBACK_CLAUDE_*` values the resolver runs with (keys: opus, sonnet, haiku). */
  fallback?: Record<string, string>
  beta?: string
  /** `requestedEncoding` override for a counter-level case. */
  requestedEncoding?: string
  /** Function tool names a counter-level case declares. */
  functionToolNames?: string[]
  expectedStatus: number
  /** Set to assert the counted payload carries no transport field and every message and tool. */
  assertPayloadShape?: boolean
  /** Set to assert this case's number equals another case's oracle number. */
  sameCountAs?: string
  deltas?: string[]
  effects?: string[]
  /** Set when ghc-proxy throws for the body; the guild's number comes from the equal-count placeholder. */
  oracleKind?: 'throws'
  note: string
  sources: string[]
}

const chat: string[] = ['/chat/completions']
const messages: string[] = ['/v1/messages']

function row(id: string, tokenizer?: string, endpoints?: string[]): CatalogRow {
  return {
    id,
    ...(endpoints === undefined ? {} : { supported_endpoints: endpoints }),
    capabilities: { ...(tokenizer === undefined ? {} : { tokenizer }), limits: {} },
  }
}

const text = (value: string) => [{ type: 'text', text: value }]
const user = (value: string) => [{ role: 'user', content: value }]

const functionTool = (name: string, description?: string, schema?: Record<string, unknown>) => ({
  name,
  ...(description === undefined ? {} : { description }),
  input_schema: schema ?? { type: 'object', properties: { value: { type: 'string' } } },
})

export const cases: CountCase[] = [
  {
    id: 'probe-gpt41-hello',
    body: { model: 'gpt-4.1', messages: user('hello') },
    catalog: [row('gpt-4.1', 'o200k_base', chat)],
    expectedStatus: 200,
    note: 'contract probe value: gpt-4.1 "hello" is 9',
    sources: ['count-tokens-handler.ts:41-114', 'tokenizer.ts:92-131'],
  },
  {
    id: 'probe-gpt4-cl100k',
    body: { model: 'gpt-4', messages: user("don't can't we'll they've I'm") },
    catalog: [row('gpt-4', 'cl100k_base', chat)],
    expectedStatus: 200,
    note: 'gpt-4 counts on cl100k: the contractions split apart there and merge into five ids on o200k',
    sources: ['tokenizer.ts:150-160', 'tokenizer.ts:92-116'],
  },
  {
    id: 'probe-claude-enum-tool',
    body: {
      model: 'claude-sonnet-5.5',
      system: text('You are a helpful assistant.'),
      messages: user('pick a colour'),
      tools: [functionTool('pick', 'Pick one colour.', {
        type: 'object',
        properties: { colour: { type: 'string', description: 'A colour.', enum: ['red', 'green', 'blue'] } },
        required: ['colour'],
      })],
    },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 200,
    note: 'contract probe value: Claude system plus an enum tool is 478 (claude factor and tool overhead; the 0007a body is not reproducible byte for byte, so this is the generated oracle)',
    sources: ['count-tokens-handler.ts:11-27', 'tokenizer.ts:172-298'],
  },
  {
    id: 'probe-claude-code-mcp',
    body: {
      model: 'claude-sonnet-5.5',
      max_tokens: 256,
      messages: user('run the tool'),
      tools: [functionTool('mcp__files__read', 'Read a file.')],
    },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    beta: 'claude-code/2.0.1',
    expectedStatus: 200,
    note: 'contract probe value: claude-code beta plus one mcp__ tool is 59 (no family overhead)',
    sources: ['count-tokens-handler.ts:87-100'],
  },
  {
    id: 'probe-claude-mcp-no-beta',
    body: {
      model: 'claude-3-5-sonnet-20241022',
      max_tokens: 256,
      messages: user('run the tool'),
      tools: [functionTool('mcp__files__read', 'Read a file.')],
    },
    catalog: [row('claude-3-5-sonnet-20241022', 'o200k_base', messages)],
    expectedStatus: 200,
    note: 'contract probe value: the mcp__ body without the beta is 457 (398 overhead added)',
    sources: ['count-tokens-handler.ts:87-100'],
  },
  {
    id: 'probe-image-text',
    body: {
      model: 'claude-sonnet-5.5',
      max_tokens: 256,
      messages: [
        {
          role: 'user',
          content: [
            { type: 'image', source: { type: 'base64', media_type: 'image/png', data: 'iVBORw0KGgo=' } },
            { type: 'text', text: 'what is this?' },
          ],
        },
      ],
    },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 200,
    note: 'contract probe value: a data-URL image plus text is 1163',
    sources: ['tokenizer.ts:79-96'],
  },
  {
    id: 'probe-assistant-turns',
    body: {
      model: 'claude-sonnet-5.5',
      max_tokens: 256,
      messages: [
        { role: 'user', content: 'hello' },
        { role: 'assistant', content: 'hi there' },
        { role: 'user', content: 'and again' },
      ],
    },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 200,
    note: 'contract probe value: assistant turns prime both partitions and total 26',
    sources: ['tokenizer.ts:303-328'],
  },
  {
    id: 'probe-browser-toolset',
    body: {
      model: 'claude-sonnet-5.5',
      max_tokens: 256,
      messages: user('hello'),
      tools: [{ type: 'browser_toolset_20260801', name: 'browser' }],
    },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 200,
    note: 'contract probe value: the calibrated browser toolset adds 7550 after the multiplier (7559)',
    sources: ['count-tokens-handler.ts:28-34,54-107'],
  },
  {
    id: 'probe-web-search-builtin',
    body: {
      model: 'claude-sonnet-5.5',
      max_tokens: 256,
      messages: user('hello'),
      tools: [{ type: 'web_search_20250305', name: 'web_search', max_uses: 5 }],
    },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 200,
    note: 'contract probe value: one uncalibrated built-in adds enc(JSON.stringify([tool])) and totals 35',
    sources: ['count-tokens-handler.ts:54-85'],
  },
  {
    id: 'probe-computer-toolset',
    body: {
      model: 'claude-sonnet-5.5',
      max_tokens: 256,
      messages: user('hello'),
      tools: [
        functionTool('grab', 'Grab the screen.'),
        { type: 'computer_toolset_20260801', name: 'computer' },
      ],
    },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 200,
    note: 'contract probe value: one function tool plus the calibrated computer toolset is 5038',
    sources: ['count-tokens-handler.ts:54-100'],
  },
  {
    id: 'probe-grok-no-endpoints',
    body: { model: 'grok-code-fast-1', messages: user('hello') },
    catalog: [row('grok-code-fast-1', 'o200k_base')],
    expectedStatus: 200,
    note: 'contract probe value: a catalog row without endpoints counts for grok and totals 8',
    sources: ['core/capi/profile.ts:43-54'],
  },
  {
    id: 'system-blocks',
    body: {
      model: 'claude-sonnet-5.5',
      max_tokens: 256,
      system: [
        { type: 'text', text: 'First system block.' },
        { type: 'text', text: 'Second system block.' },
      ],
      messages: user('hello'),
    },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 200,
    note: 'a system array becomes one system message with an array content',
    sources: ['plan-builder.ts:49-180'],
  },
  {
    id: 'tool-result-array',
    body: {
      model: 'claude-sonnet-5.5',
      max_tokens: 256,
      messages: [
        {
          role: 'user',
          content: [
            { type: 'tool_result', tool_use_id: 'call_1', content: [{ type: 'text', text: 'result one' }] },
            { type: 'text', text: 'and the next question' },
          ],
        },
      ],
      tools: [functionTool('read', 'Read a value.')],
    },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 200,
    note: 'a tool_result array splits into a tool message plus a user message',
    sources: ['plan-builder.ts:49-180', 'anthropic-normalizer.ts:88'],
  },
  {
    id: 'search-result',
    body: {
      model: 'claude-sonnet-5.5',
      max_tokens: 256,
      messages: [
        {
          role: 'user',
          content: [
            { type: 'search_result', source: 'https://example.test/a', title: 'A title', content: text('Some content.') },
          ],
        },
      ],
    },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 200,
    note: 'a search_result flattens to text and is counted where it lands',
    sources: ['search-result.ts'],
  },
  {
    id: 'document',
    body: {
      model: 'claude-sonnet-5.5',
      max_tokens: 256,
      messages: [
        {
          role: 'user',
          content: [
            { type: 'document', source: { type: 'text', media_type: 'text/plain', data: 'document body' } },
            { type: 'text', text: 'summarize it' },
          ],
        },
      ],
    },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 200,
    note: 'a document flattens to text',
    sources: ['document.ts'],
  },
  {
    id: 'tool-reference-rejected',
    body: {
      model: 'claude-sonnet-5.5',
      max_tokens: 256,
      messages: [{ role: 'user', content: [{ type: 'tool_reference', tool_name: 'declared' }] }],
      tools: [functionTool('declared', 'A declared tool.')],
    },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 400,
    note: 'acceptToolReference keeps its false default, so a tool_reference block is rejected in count mode too',
    sources: ['anthropic-messages.ts:300-321'],
  },
  {
    id: 'non-o200k-fallback',
    body: { model: 'claude-sonnet-5.5', max_tokens: 256, messages: user('hello') },
    catalog: [row('claude-sonnet-5.5', 'p50k_base', messages)],
    expectedStatus: 200,
    deltas: ['tokenizer'],
    effects: ['tokenizer'],
    note: 'a legacy encoding counts with o200k and records the tokenizer delta',
    sources: ['tokenizer.ts:142-159', 'parity-matrix.md:222'],
  },
  {
    id: 'service-tier-400',
    body: { model: 'claude-sonnet-5.5', max_tokens: 256, messages: user('hello'), service_tier: 'auto' },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 400,
    note: 'service_tier is a translation 400 on this route as on /v1/messages',
    sources: ['anthropic-messages-adapter.ts:220-244'],
  },
  {
    id: 'format-accepted',
    body: {
      model: 'claude-sonnet-5.5',
      max_tokens: 256,
      messages: user('hello'),
      output_config: { format: { type: 'json_schema', schema: { type: 'object', properties: { a: { type: 'string' } } } } },
    },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 200,
    sameCountAs: 'probe-gpt41-hello',
    note: 'a format is accepted and contributes nothing: the count equals the body without output_config',
    sources: ['count-tokens-handler.ts:64-77'],
  },
  {
    id: 'unknown-model-400',
    body: { model: 'no-such-model-9', messages: user('hello') },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 400,
    note: 'this route requires a catalog row: "The selected model could not be resolved." with param model',
    sources: ['error.ts:142-148'],
  },
  {
    id: 'family-default',
    body: { model: 'claude-opus-9-9', max_tokens: 256, messages: user('hello') },
    catalog: [row('claude-opus-5.5', 'o200k_base', messages)],
    expectedStatus: 200,
    note: 'a claude family id absent from the catalog resolves to the configured opus default',
    sources: ['model-resolver.ts:31-80'],
  },
  {
    id: 'family-fallback-non-claude',
    // Long enough that the claude factor (1.15) and the resolved row's gpt factor (1.10) cannot round alike.
    body: {
      model: 'claude-opus-9-9',
      max_tokens: 256,
      messages: user(
        'The quick brown fox jumps over the lazy dog while the tokenizer counts every word of this '
        + 'paragraph, and the family of the requested id decides the multiplier that scales the raw total.',
      ),
    },
    catalog: [row('gpt-5.6-sol', 'cl100k_base', chat)],
    oracleCatalog: [row('claude-opus-9-9', 'cl100k_base')],
    fallback: { opus: 'gpt-5.6-sol' },
    expectedStatus: 200,
    note: 'the factor comes from the requested claude id while the encoding comes from the non-claude row',
    sources: ['count-tokens-handler.ts:87-107', 'core/capi/profile.ts:43-54'],
  },
  {
    id: 'dash-id',
    body: { model: 'claude-sonnet-5-5', max_tokens: 256, messages: user('hello') },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 200,
    note: 'the dash/dot rewrite finds claude-sonnet-5.5 before model lookup',
    sources: ['transform/model-rewrite.ts:20-49'],
  },
  {
    id: 'empty-messages-400',
    body: { model: 'claude-sonnet-5.5', max_tokens: 256, messages: [] },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 400,
    note: 'an empty messages array is a validation 400 with the count param',
    sources: ['anthropic-messages.ts:258-321'],
  },
  {
    id: 'enum-parameter-values',
    body: {
      model: 'claude-sonnet-5.5',
      max_tokens: 256,
      messages: user('hello'),
      tools: [functionTool('mix', 'Mixed enum items.', {
        type: 'object',
        properties: {
          pick: { type: 'string', description: 'Pick.', enum: ['one', 2, true, null, { a: 1 }, [1, 2]] },
        },
      })],
    },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 200,
    note: 'String(item) coerces numbers, booleans, null, objects and arrays for enum items',
    sources: ['tokenizer.ts:196-205'],
  },
  {
    id: 'enum-numeric-item',
    body: {
      model: 'claude-sonnet-5.5',
      max_tokens: 256,
      messages: user('hello'),
      tools: [functionTool('pick', 'Numeric enum.', {
        type: 'object',
        properties: {
          level: { type: 'integer', description: 'Level.', enum: [1, 2] },
        },
      })],
    },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 200,
    note: 'a numeric enum item costs the enum item constant plus String(item)',
    sources: ['tokenizer.ts:196-205'],
  },
  {
    id: 'enum-object-item',
    body: {
      model: 'claude-sonnet-5.5',
      max_tokens: 256,
      messages: user('hello'),
      tools: [functionTool('pick', 'Object enum.', {
        type: 'object',
        properties: {
          shape: { type: 'string', description: 'Shape.', enum: [{ kind: 'square' }, { kind: 'round' }] },
        },
      })],
    },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 200,
    note: 'an object enum item is JSON.stringify-ed item by item',
    sources: ['tokenizer.ts:196-205'],
  },
  {
    id: 'non-string-parameter-values',
    body: {
      model: 'claude-sonnet-5.5',
      max_tokens: 256,
      messages: user('hello'),
      tools: [functionTool('values', 'Non-string values.', {
        type: 'object',
        properties: {
          count: { type: 'number', description: 'How many.', minimum: 1, exclusiveMaximum: 1e-7 },
          nested: { type: 'object', properties: {}, additionalProperties: false },
        },
      })],
    },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 200,
    note: 'a non-string property value is JSON.stringify-ed with the JavaScript number spelling',
    sources: ['tokenizer.ts:220-230,255-262'],
  },
  {
    id: 'tool-without-description',
    body: {
      model: 'claude-sonnet-5.5',
      max_tokens: 256,
      messages: user('hello'),
      tools: [functionTool('bare')],
    },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 200,
    note: 'a tool without a description encodes "name:" with an empty description',
    sources: ['tokenizer.ts:266-298'],
  },
  {
    id: 'multiple-tool-calls',
    body: {
      model: 'claude-sonnet-5.5',
      max_tokens: 256,
      messages: [
        { role: 'user', content: 'call two tools' },
        {
          role: 'assistant',
          content: [
            { type: 'tool_use', id: 'call_a', name: 'first', input: { n: 1 } },
            { type: 'tool_use', id: 'call_b', name: 'second', input: { s: 'x' } },
          ],
        },
        {
          role: 'user',
          content: [
            { type: 'tool_result', tool_use_id: 'call_a', content: 'one' },
            { type: 'tool_result', tool_use_id: 'call_b', content: 'two' },
          ],
        },
      ],
      tools: [functionTool('first', 'First tool.'), functionTool('second', 'Second tool.')],
    },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 200,
    assertPayloadShape: true,
    note: 'two tool calls add two init overheads and one end overhead',
    sources: ['tokenizer.ts:56-66'],
  },
  {
    id: 'image-data-url',
    body: {
      model: 'claude-sonnet-5.5',
      max_tokens: 256,
      messages: [
        {
          role: 'user',
          content: [
            { type: 'image', source: { type: 'base64', media_type: 'image/jpeg', data: '/9j/4AAQSkZJRg==' } },
          ],
        },
      ],
    },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 200,
    note: 'a data: image without detail is 1000 tokens, not the base64 length',
    sources: ['tokenizer.ts:79-96'],
  },
  {
    id: 'image-detail-low',
    chatBody: {
      model: 'count-fixture-model',
      messages: [
        {
          role: 'user',
          content: [
            { type: 'image_url', image_url: { url: 'https://example.test/picture.png', detail: 'low' } },
            { type: 'text', text: 'describe' },
          ],
        },
      ],
    },
    requestedModel: 'count-fixture-model',
    catalog: [row('count-fixture-model', 'o200k_base')],
    expectedStatus: 200,
    note: 'a plain URL image is enc(url) + 85 whatever its detail; no Anthropic input carries a URL image',
    sources: ['tokenizer.ts:90-96'],
  },
  {
    id: 'counter-message-name',
    chatBody: {
      model: 'count-fixture-model',
      messages: [
        { role: 'user', name: 'alice', content: 'hello' },
        { role: 'assistant', content: 'hi' },
      ],
    },
    requestedModel: 'count-fixture-model',
    catalog: [row('count-fixture-model', 'o200k_base')],
    expectedStatus: 200,
    note: 'a message name adds one token; no Anthropic input produces one',
    sources: ['tokenizer.ts:92-116'],
  },
  {
    id: 'counter-detail-low-data-url',
    chatBody: {
      model: 'count-fixture-model',
      messages: [
        {
          role: 'user',
          content: [
            { type: 'image_url', image_url: { url: 'data:image/png;base64,iVBORw0KGgo=', detail: 'low' } },
          ],
        },
      ],
    },
    requestedModel: 'count-fixture-model',
    catalog: [row('count-fixture-model', 'o200k_base')],
    expectedStatus: 200,
    note: 'detail:"low" on a data URL is 85; no Anthropic input produces one',
    sources: ['tokenizer.ts:90-96'],
  },
  {
    id: 'responses-capable-model',
    body: { model: 'gpt-5.6-sol', max_tokens: 256, messages: user('hello') },
    catalog: [row('gpt-5.6-sol', 'o200k_base', ['/responses', '/chat/completions'])],
    expectedStatus: 200,
    note: 'a /responses-capable model counts normally: no wire selection happens on this route',
    sources: ['count-tokens-handler.ts:41-114'],
  },
  {
    id: 'gpt-raw-15-tie',
    body: { model: 'gpt-4.1', max_tokens: 256, messages: user('aa bb cc dd ee ff gg hh') },
    catalog: [row('gpt-4.1', 'o200k_base', chat)],
    expectedStatus: 200,
    note: 'the exactly-15 raw total under the gpt factor: 16.5 rounds to 17, so banker rounding answers 16',
    sources: ['tokenizer.ts:92-131'],
  },
  {
    id: 'o-series-family',
    body: { model: 'o3-mini', max_tokens: 256, messages: user('hello') },
    catalog: [row('o3-mini', 'o200k_base', chat)],
    expectedStatus: 200,
    note: 'an o-series id infers the gpt family and the gpt factor',
    sources: ['core/capi/profile.ts:43-54'],
  },
  {
    id: 'js-number-exponent',
    chatBody: {
      model: 'count-fixture-model',
      messages: user('hello'),
      tools: [
        {
          type: 'function',
          function: {
            name: 'numbers',
            description: 'Exponent values.',
            // Two spellings `JSON.stringify` keeps but .NET's default double format does not: `1e-7` stays
            // `1e-7`, while `1e20` prints as `100000000000000000000` there against `1E+20` in .NET.
            parameters: {
              type: 'object',
              properties: {
                ratio: { type: 'number', minimum: 1e-7 },
                scale: { type: 'number', maximum: 1e20 },
              },
            },
          },
        },
      ],
    },
    requestedModel: 'count-fixture-model',
    catalog: [row('count-fixture-model', 'o200k_base')],
    expectedStatus: 200,
    note: 'a JSON.stringify site spells 1E-07 as 1e-7 and 1E+20 as 100000000000000000000',
    sources: ['tokenizer.ts:220-230'],
  },
  {
    id: 'js-max-safe-integer',
    chatBody: {
      model: 'count-fixture-model',
      messages: user('hello'),
      tools: [
        {
          type: 'function',
          function: {
            name: 'bounds',
            description: 'Safe integer bound.',
            parameters: { type: 'object', properties: { limit: { type: 'number', maximum: 9007199254740991 } } },
          },
        },
      ],
    },
    requestedModel: 'count-fixture-model',
    catalog: [row('count-fixture-model', 'o200k_base')],
    expectedStatus: 200,
    note: 'a JSON.stringify site keeps 2^53-1 exact',
    sources: ['tokenizer.ts:223'],
  },
  {
    id: 'js-integer-like-keys',
    chatBody: {
      model: 'count-fixture-model',
      messages: user('hello'),
      tools: [
        {
          type: 'function',
          function: {
            name: 'keys',
            description: 'Integer-like keys.',
            parameters: { type: 'object', properties: { '2': { type: 'string' }, '1': { type: 'string' } } },
          },
        },
      ],
    },
    requestedModel: 'count-fixture-model',
    catalog: [row('count-fixture-model', 'o200k_base')],
    expectedStatus: 200,
    note: 'a JSON.stringify site hoists integer-like keys ahead of their insertion order',
    sources: ['tokenizer.ts:258'],
  },
  {
    id: 'js-array-type',
    chatBody: {
      model: 'count-fixture-model',
      messages: user('hello'),
      tools: [
        {
          type: 'function',
          function: {
            name: 'nullable',
            description: 'Array type.',
            parameters: { type: 'object', properties: { value: { type: ['string', 'null'] } } },
          },
        },
      ],
    },
    requestedModel: 'count-fixture-model',
    catalog: [row('count-fixture-model', 'o200k_base')],
    expectedStatus: 200,
    note: '`${paramType}` on an array joins its items with a comma',
    sources: ['tokenizer.ts:211'],
  },
  {
    id: 'special-tokens',
    body: { model: 'claude-sonnet-5.5', max_tokens: 256, messages: user('a <|endoftext|> marker') },
    catalog: [row('claude-sonnet-5.5', 'o200k_base', messages)],
    expectedStatus: 200,
    deltas: ['count-tokens-special-tokens'],
    oracleKind: 'throws',
    note: 'ghc-proxy throws on a special-token marker; ghcp tokenizes it as ordinary text and records the delta',
    sources: ['tokenizer.ts:130-170', 'parity-matrix.md:count-tokens-special-tokens'],
  },
]
