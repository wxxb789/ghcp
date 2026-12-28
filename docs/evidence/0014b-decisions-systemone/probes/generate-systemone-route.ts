import { oracle, proxyCommit, systemOneFixtures, writeFixtureManifest } from './oracle-run'

/**
 * Pins System One route-level oracle cases from the pinned System One validator, response
 * validator and upstream error normalizer.
 */
const run = oracle(import.meta.url)
const validation = await import(run.ghcProxy('src/ingest/validation/systemone.ts'))
const responses = await import(run.ghcProxy('src/routes/systemone/response.ts'))
const errors = await import(run.ghcProxy('src/translator/decisions/errors.ts'))

const input = {
  model: 'mock-systemone',
  state: { b: 100, a: [true, null] },
  questions: { q0: { type: 'noul', instructions: 'q' } },
}
const parsed = validation.parseSystemOneRequest(input)
let validationFailure: { status?: number; body?: unknown } = {}
try {
  validation.parseSystemOneRequest({ model: 'm', state: 's', questions: { q0: { type: 'noul' } }, extra: true })
} catch (error) {
  validationFailure = error as { status?: number; body?: unknown }
}

const validResponse = {
  model: 'mock.systemone',
  answers: { q0: { type: 'noul', noul: 0.5 } },
  usage: { input_tokens: 1, output_tokens: 2 },
}
const invertedResponse = {
  model: 'mock.systemone',
  answers: { q0: { type: 'box', box: { top: 10, bottom: 5, left: 0, right: 1 }, confidence: null } },
  usage: { input_tokens: 1, output_tokens: 2 },
}
let responseFailure: { status?: number; kind?: string; message?: string } = {}
try {
  responses.validateSystemOneResponse(invertedResponse, parsed.questions)
} catch (error) {
  responseFailure = error as { status?: number; kind?: string; message?: string }
}

const upstreamBody = '{"detail":[{"loc":["state","secret"],"msg":"bad state","type":"state_error","evidence":{"drop":true}}]}'
const mappedError = await errors.normalizeSystemOneUpstreamError(
  'Failed to create System One response',
  new Response(upstreamBody, { status: 400, headers: { 'retry-after': '6', 'x-github-request-id': 'gh-0014b' } }),
)

const cases = [
  {
    name: 'direct-forward-rewrites-model',
    input,
    resolvedModel: 'mock.systemone',
    expected: {
      wire: '/v1/systemone',
      method: 'POST',
      upstream: { ...parsed, model: 'mock.systemone' },
    },
  },
  {
    name: 'validation-error-envelope',
    input: { model: 'm', state: 's', questions: { q0: { type: 'noul' } }, extra: true },
    expected: { status: validationFailure.status ?? 400, body: validationFailure.body },
  },
  {
    name: 'response-valid-preserves-raw',
    input,
    response: validResponse,
    expected: { valid: true, response: responses.validateSystemOneResponse(validResponse, parsed.questions) },
  },
  {
    name: 'response-invalid-box',
    input,
    response: invertedResponse,
    expected: {
      valid: false,
      status: responseFailure.status ?? 502,
      kind: responseFailure.kind ?? null,
      message: responseFailure.message ?? null,
    },
  },
  {
    name: 'upstream-error-normalized',
    input,
    status: 400,
    body: upstreamBody,
    expected: {
      status: mappedError.status,
      body: mappedError.body,
      retryAfter: mappedError.headers.get('retry-after'),
      copiedDiagnostics: ['retry-after'],
    },
  },
  {
    name: 'unsupported-model-message',
    input: { ...input, model: 'mock-decisions' },
    expected: {
      status: 400,
      param: 'model',
      message: 'The selected model does not support the systemone endpoint.',
    },
  },
]

void proxyCommit
run.json(`${systemOneFixtures}/route/cases.json`, {
  ghcProxyCommit: proxyCommit,
  ghcProxyClean: true,
  generator: 'bun docs/evidence/0014b-decisions-systemone/probes/generate-systemone-route.ts',
  cases,
})
writeFixtureManifest(run, systemOneFixtures, [
  'generate-systemone.ts',
  'generate-systemone-route.ts',
])
run.finish()
