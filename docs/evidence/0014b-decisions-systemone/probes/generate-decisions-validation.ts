import { decisionsFixtures, oracle, proxyCommit } from './oracle-run'

/**
 * Imports ghc-proxy's Decisions schema at the pinned commit, runs the 20 fixture inputs
 * through the reference parser and records the exact success or HTTPError body.
 */
const run = oracle(import.meta.url)
const decisions = await import(run.ghcProxy('src/ingest/validation/decisions.ts'))

const deep = (levels: number): unknown => {
  let value: unknown = 1
  for (let index = 0; index < levels; index++) value = { a: value }
  return value
}
const protoData = JSON.parse('{"__proto__":{"x":1},"a":2}') as unknown

const inputs: { name: string; input: unknown }[] = [
  { name: 'minimal-request', input: { model: 'm', input: 'hello', questions: [{ type: 'predicate', instructions: 'is it ok?' }] } },
  { name: 'empty-input-name-instructions', input: { model: 'm', input: '', questions: [{ type: 'predicate', name: '', instructions: '' }] } },
  { name: 'empty-questions', input: { model: 'm', input: 'x', questions: [] } },
  { name: 'questions-400', input: { model: 'm', input: 'x', questions: Array.from({ length: 400 }, () => ({ type: 'predicate', instructions: 'q' })) } },
  { name: 'choice-255', input: { model: 'm', input: 'x', questions: [{ type: 'choice', instructions: 'q', choices: Array.from({ length: 255 }, (_, index) => ({ value: `c${index}` })) }] } },
  { name: 'choice-256', input: { model: 'm', input: 'x', questions: [{ type: 'choice', instructions: 'q', choices: Array.from({ length: 256 }, (_, index) => ({ value: `c${index}` })) }] } },
  { name: 'choice-1', input: { model: 'm', input: 'x', questions: [{ type: 'choice', instructions: 'q', choices: [{ value: true }] }] } },
  { name: 'score-10', input: { model: 'm', input: 'x', questions: [{ type: 'score', instructions: 'q', levels: Array.from({ length: 10 }, (_, index) => ({ label: `l${index}` })) }] } },
  { name: 'score-11', input: { model: 'm', input: 'x', questions: [{ type: 'score', instructions: 'q', levels: Array.from({ length: 11 }, (_, index) => ({ label: `l${index}` })) }] } },
  { name: 'score-1', input: { model: 'm', input: 'x', questions: [{ type: 'score', instructions: 'q', levels: [{ label: 'low' }] }] } },
  { name: 'stream-field', input: { model: 'm', input: 'x', questions: [{ type: 'predicate', instructions: 'q' }], stream: true } },
  { name: 'nested-unknown-question-field', input: { model: 'm', input: 'x', questions: [{ type: 'predicate', instructions: 'q', extra: 1 }] } },
  { name: 'box-question', input: { model: 'm', input: 'x', questions: [{ type: 'box', instructions: 'q' }] } },
  { name: 'empty-model', input: { model: '', input: 'x', questions: [{ type: 'predicate', instructions: 'q' }] } },
  {
    name: 'optional-public-fields',
    input: {
      model: 'm',
      input: 'x',
      questions: [{ type: 'choice', name: 'c', instructions: 'q', choices: [{ value: 'a', description: 'd' }, { value: false }] }],
      safety_identifier: 's',
      prompt_cache_key: 'k',
      prompt_cache_options: { mode: 'explicit', ttl: '30m' },
    },
  },
  {
    name: 'legal-input-json-evidence',
    input: {
      model: 'm',
      input: [{ type: 'message', role: 'user', content: [{ type: 'input_json', data: { a: 1, b: [true, null] } }] }],
      questions: [{ type: 'predicate', instructions: [{ type: 'input_json', data: { x: 1 } }] }],
    },
  },
  {
    name: 'input-json-10001-values',
    input: {
      model: 'm',
      input: 'x',
      questions: [{ type: 'predicate', instructions: [{ type: 'input_json', data: { a: Array.from({ length: 10_001 }, () => 1) } }] }],
    },
  },
  {
    name: 'input-json-own-proto',
    input: {
      model: 'm',
      input: 'x',
      questions: [{ type: 'predicate', instructions: [{ type: 'input_json', data: protoData }] }],
    },
  },
  {
    name: 'message-parts-roles-phases',
    input: {
      model: 'm',
      input: [
        {
          type: 'message',
          role: 'user',
          content: [
            { type: 'input_text', text: 'hi', prompt_cache_breakpoint: { mode: 'explicit' } },
            { type: 'input_image', image_url: 'https://x', detail: 'auto' },
            { type: 'input_json', data: { a: 1 } },
          ],
        },
        { role: 'assistant', content: [{ type: 'output_text', text: 'ok' }, { type: 'refusal', refusal: 'no' }], phase: 'final_answer' },
      ],
      questions: [{ type: 'predicate', instructions: 'q' }],
    },
  },
  {
    name: 'tool-items',
    input: {
      model: 'm',
      input: [
        { type: 'function_call', arguments: '{}', call_id: 'c1', name: 'fn' },
        { type: 'function_call_output', output: [{ type: 'input_text', text: 'o' }], call_id: 'c1' },
        { type: 'custom_tool_call', input: 'x', call_id: 'c2', name: 'custom' },
        { type: 'custom_tool_call_output', output: 'ok', call_id: 'c2' },
      ],
      questions: [{ type: 'predicate', instructions: 'q' }],
    },
  },
]

function expectedOf(input: unknown): unknown {
  try {
    decisions.parseDecisionsRequest(input)
    return { valid: true }
  } catch (error: unknown) {
    const failure = error as { status?: number; body?: unknown }
    return { valid: false, status: failure.status ?? 400, body: failure.body }
  }
}

if (inputs.length !== 20) throw new Error(`expected 20 validation cases, part of ${inputs.length}`)
void deep
void proxyCommit
const cases = inputs.map(({ name, input }) => ({ name, input, expected: expectedOf(input) }))
run.json(`${decisionsFixtures}/validation.json`, {
  ghcProxyCommit: proxyCommit,
  ghcProxyClean: true,
  generator: `bun docs/evidence/0014b-decisions-systemone/probes/generate-decisions-validation.ts`,
  cases,
})
run.finish()
