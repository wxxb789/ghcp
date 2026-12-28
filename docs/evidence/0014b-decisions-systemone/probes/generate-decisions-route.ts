import { decisionsFixtures, oracle, proxyCommit, writeFixtureManifest } from './oracle-run'

/**
 * Pins the decisions route's reference entry point and records route-level oracle cases from the
 * pinned validation, native, translation and error-normalization modules.
 */
const run = oracle(import.meta.url)
const validation = await import(run.ghcProxy('src/ingest/validation/decisions.ts'))
const native = await import(run.ghcProxy('src/translator/decisions/native.ts'))
const translateRequest = await import(run.ghcProxy('src/translator/decisions/openai-to-systemone.ts'))
const mapping = await import(run.ghcProxy('src/translator/decisions/mapping.ts'))
const errors = await import(run.ghcProxy('src/translator/decisions/errors.ts'))

const nativeInput = {
  model: 'mock-decisions',
  input: 'x',
  questions: [{ type: 'predicate', instructions: 'q' }],
}
const translatedInput = {
  model: 'mock-systemone',
  input: 'x',
  questions: [
    {
      type: 'choice',
      name: 'pick',
      instructions: 'q',
      choices: [{ value: 'a', description: 'first' }, { value: true }],
    },
  ],
}
const parsedNative = validation.parseDecisionsRequest(nativeInput)
const parsedTranslated = validation.parseDecisionsRequest(translatedInput)
const nativePlan = native.buildNativeDecisionsRequest(parsedNative, 'mock.decisions')
const translated = translateRequest.translateDecisionsRequest(parsedTranslated)
const translation = mapping.buildSystemOneRequest(parsedTranslated)
const mappedError = await errors.normalizeDecisionsUpstreamError(
  'Failed to create decisions response',
  new Response('{"error":{"message":"bad","param":"questions.q0.criteria.c0","code":"bad_choice"}}', { status: 400 }),
  translation.questions,
)
let validationFailure: { status?: number; body?: unknown } = {}
try {
  validation.parseDecisionsRequest({ model: '', input: 'x', questions: [] })
} catch (error) {
  validationFailure = error as { status?: number; body?: unknown }
}
let policyFailure: { status?: number; kind?: string; message?: string } = {}
try {
  translateRequest.translateDecisionsRequest(validation.parseDecisionsRequest({ ...nativeInput, safety_identifier: 's' }))
} catch (error) {
  policyFailure = error as { status?: number; kind?: string; message?: string }
}

const cases = [
  {
    name: 'native-route-forwards-native-request',
    input: nativeInput,
    resolvedModel: 'mock.decisions',
    expected: {
      wire: '/v1/decisions',
      method: 'POST',
      upstream: nativePlan.upstream,
      placeholders: [...nativePlan.placeholders.entries()],
    },
  },
  {
    name: 'translated-route-forwards-systemone-request',
    input: translatedInput,
    resolvedModel: 'mock.systemone',
    expected: {
      wire: '/v1/systemone',
      method: 'POST',
      upstream: translated.upstream,
      questions: translated.questions,
    },
  },
  {
    name: 'validation-error-envelope',
    input: { model: '', input: 'x', questions: [] },
    expected: { status: validationFailure.status ?? 400, body: validationFailure.body },
  },
  {
    name: 'policy-error-envelope',
    input: { ...nativeInput, safety_identifier: 's' },
    expected: { status: policyFailure.status ?? 400, kind: policyFailure.kind ?? null, message: policyFailure.message ?? null },
  },
  {
    name: 'upstream-normalized-error',
    input: translatedInput,
    status: 400,
    body: '{"error":{"message":"bad","param":"questions.q0.criteria.c0","code":"bad_choice"}}',
    expected: {
      status: mappedError.status,
      body: mappedError.body,
      retryAfter: mappedError.headers.get('retry-after'),
    },
  },
]

void proxyCommit
run.json(`${decisionsFixtures}/route/cases.json`, {
  ghcProxyCommit: proxyCommit,
  ghcProxyClean: true,
  generator: 'bun docs/evidence/0014b-decisions-systemone/probes/generate-decisions-route.ts',
  cases,
})
writeFixtureManifest(run, decisionsFixtures, [
  'generate-decisions-validation.ts',
  'generate-decisions-translation.ts',
  'generate-decisions-errors.ts',
  'generate-decisions-route.ts',
])
run.finish()
