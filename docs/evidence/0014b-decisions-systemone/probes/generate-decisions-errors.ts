import { decisionsFixtures, oracle, proxyCommit } from './oracle-run'

/**
 * Imports ghc-proxy's decisions upstream error normalizer at the pinned commit and records the
 * serialized HTTPError status/body/retry-after for structured, validation-detail and fallback cases.
 */
const run = oracle(import.meta.url)
const validation = await import(run.ghcProxy('src/ingest/validation/decisions.ts'))
const mapping = await import(run.ghcProxy('src/translator/decisions/mapping.ts'))
const errors = await import(run.ghcProxy('src/translator/decisions/errors.ts'))

const questionInput = {
  model: 'm',
  input: 'x',
  questions: [
    {
      type: 'choice',
      instructions: 'pick',
      choices: [
        { value: 'a' },
        { value: 'b' },
      ],
    },
    {
      type: 'score',
      instructions: 'rate',
      levels: [{ label: 'low' }, { label: 'high' }],
    },
  ],
}
const translation = mapping.buildSystemOneRequest(validation.parseDecisionsRequest(questionInput))

async function normalized(call: Promise<{ status: number; body: unknown; headers: Headers }>) {
  const failure = await call
  return { status: failure.status, body: failure.body, retryAfter: failure.headers.get('retry-after') }
}

const cases = [
  {
    name: 'structured-choice-param',
    wire: 'decisions',
    status: 400,
    headers: {},
    body: '{"error":{"message":"bad choice","type":"invalid_request_error","param":"questions.q0.criteria.c1","code":"bad_choice"}}',
    expected: await normalized(errors.normalizeDecisionsUpstreamError(
      'Failed to create decisions response',
      new Response('{"error":{"message":"bad choice","type":"invalid_request_error","param":"questions.q0.criteria.c1","code":"bad_choice"}}', { status: 400 }),
      translation.questions,
    )),
  },
  {
    name: 'detail-array-question-paths',
    wire: 'decisions',
    status: 400,
    headers: {},
    body: '{"detail":[{"loc":["questions","q1","criteria","1"],"msg":"bad level","type":"value_error"},{"loc":["state","x"],"msg":"bad state","type":"value_error"}]}',
    expected: await normalized(errors.normalizeDecisionsUpstreamError(
      'Failed to create decisions response',
      new Response('{"detail":[{"loc":["questions","q1","criteria","1"],"msg":"bad level","type":"value_error"},{"loc":["state","x"],"msg":"bad state","type":"value_error"}]}', { status: 400 }),
      translation.questions,
    )),
  },
  {
    name: 'rate-limit-retry-after',
    wire: 'decisions',
    status: 429,
    headers: { 'retry-after': '7', 'x-github-request-id': 'gh-0014b', 'x-request-id': 'mock-correlation-0001' },
    body: '{"error":{"message":"slow down","type":"rate_limit_error"}}',
    expected: await normalized(errors.normalizeDecisionsUpstreamError(
      'Failed to create decisions response',
      new Response('{"error":{"message":"slow down","type":"rate_limit_error"}}', {
        status: 429,
        headers: { 'retry-after': '7', 'x-github-request-id': 'gh-0014b', 'x-request-id': 'mock-correlation-0001' },
      }),
      translation.questions,
    )),
  },
  {
    name: 'status-500-server-error',
    wire: 'decisions',
    status: 500,
    headers: {},
    body: '{"error":{"message":"upstream failed"}}',
    expected: await normalized(errors.normalizeDecisionsUpstreamError(
      'Failed to create decisions response',
      new Response('{"error":{"message":"upstream failed"}}', { status: 500 }),
      translation.questions,
    )),
  },
  {
    name: 'body-over-64k-fallback',
    wire: 'decisions',
    status: 400,
    headers: {},
    body: 'over-64k-placeholder',
    expected: await normalized(errors.normalizeDecisionsUpstreamError(
      'Failed to create decisions response',
      new Response(`{"error":{"message":"${'x'.repeat(65_000)}"}}`, { status: 400 }),
      translation.questions,
    )),
  },
  {
    name: 'non-json-fallback',
    wire: 'decisions',
    status: 502,
    headers: {},
    body: 'not-json',
    expected: await normalized(errors.normalizeDecisionsUpstreamError(
      'Failed to create decisions response',
      new Response('not-json', { status: 502 }),
      translation.questions,
    )),
  },
  {
    name: 'systemone-native-state-path',
    wire: 'systemone',
    status: 400,
    headers: {},
    body: '{"detail":[{"loc":["state","secret"],"msg":"bad state","type":"state_error","evidence":{"drop":true}}]}',
    expected: await normalized(errors.normalizeSystemOneUpstreamError(
      'Failed to create System One response',
      new Response('{"detail":[{"loc":["state","secret"],"msg":"bad state","type":"state_error","evidence":{"drop":true}}]}', { status: 400 }),
    )),
  },
  {
    name: 'systemone-structured-param',
    wire: 'systemone',
    status: 400,
    headers: {},
    body: '{"error":{"message":"bad state","param":"state.secret","code":"bad_state"}}',
    expected: await normalized(errors.normalizeSystemOneUpstreamError(
      'Failed to create System One response',
      new Response('{"error":{"message":"bad state","param":"state.secret","code":"bad_state"}}', { status: 400 }),
    )),
  },
]

void proxyCommit
run.json(`${decisionsFixtures}/errors.json`, {
  ghcProxyCommit: proxyCommit,
  ghcProxyClean: true,
  generator: 'bun docs/evidence/0014b-decisions-systemone/probes/generate-decisions-errors.ts',
  cases,
})
run.finish()
