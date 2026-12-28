import { oracle, proxyCommit, systemOneFixtures } from './oracle-run'

/**
 * Imports ghc-proxy's System One request schema and response validator at the pinned commit and
 * records exact success or HTTPError/TranslationFailure outcomes.
 */
const run = oracle(import.meta.url)
const validation = await import(run.ghcProxy('src/ingest/validation/systemone.ts'))
const responses = await import(run.ghcProxy('src/routes/systemone/response.ts'))

function expectedOf(parse: (input: unknown) => unknown, input: unknown): unknown {
  try {
    parse(input)
    return { valid: true }
  } catch (error: unknown) {
    const failure = error as { status?: number; body?: unknown }
    return { valid: false, status: failure.status ?? 400, body: failure.body }
  }
}

const validationInputs: { name: string; input: unknown }[] = [
  { name: 'minimal-string-state', input: { model: 'm', state: 'hello', questions: { q0: { type: 'noul', instructions: 'i' } } } },
  { name: 'array-object-state', input: { model: 'm', state: { a: [1, 2, null, true] }, questions: { k: { type: 'choice', criteria: { a: 'x', b: null } } } } },
  { name: 'noul-criteria-booleans', input: { model: 'm', state: 's', questions: { q: { type: 'noul', criteria: { true: 'yes', false: 'no' } } } } },
  { name: 'choice-criteria-null-string', input: { model: 'm', state: 's', questions: { q: { type: 'choice', criteria: { a: null, b: 'label' } } } } },
  { name: 'score-criteria-strings', input: { model: 'm', state: 's', questions: { q: { type: 'score', criteria: ['low', 'high'] } } } },
  { name: 'instructions-optional', input: { model: 'm', state: 's', questions: { q: { type: 'choice', criteria: { a: 'x' } } } } },
  { name: 'unknown-field', input: { model: 'm', state: 's', questions: { q: { type: 'noul' } }, extra: 1 } },
  { name: 'empty-questions', input: { model: 'm', state: 's', questions: {} } },
  { name: 'too-many-questions', input: { model: 'm', state: 's', questions: Object.fromEntries(Array.from({ length: 256 }, (_, index) => [`q${index}`, { type: 'noul' }])) } },
  { name: 'question-type-unknown', input: { model: 'm', state: 's', questions: { q: { type: 'box' } } } },
  { name: 'state-depth', input: { model: 'm', state: JSON.parse(`${'['.repeat(34)}${']'.repeat(34)}`), questions: { q: { type: 'noul' } } } },
  { name: 'choice-criteria-empty', input: { model: 'm', state: 's', questions: { q: { type: 'choice', criteria: {} } } } },
  { name: 'choice-criteria-array', input: { model: 'm', state: 's', questions: { q: { type: 'choice', criteria: ['a'] } } } },
  { name: 'state-number', input: { model: 'm', state: 5, questions: { q: { type: 'noul' } } } },
]

const validationCases = validationInputs.map(({ name, input }) => ({
  name,
  input,
  expected: expectedOf(validation.parseSystemOneRequest, input),
}))

const questionInput = {
  model: 'm',
  state: 'x',
  questions: {
    q0: { type: 'noul', instructions: 'q' },
    q1: { type: 'score', instructions: 'box', criteria: ['low', 'high'] },
  },
}
const parsedQuestions = validation.parseSystemOneRequest(questionInput).questions
const responseInputs: { name: string; raw: unknown }[] = [
  {
    name: 'valid-unknown-fields',
    raw: {
      model: 'm',
      answers: { q0: { type: 'noul', noul: 0.5, extra: 1 }, q1: { type: 'box', box: { top: 0, bottom: 1, left: 0, right: 1 }, confidence: null } },
      usage: { input_tokens: 1, output_tokens: 2, extra: true },
      unknownRoot: 'x',
    },
  },
  {
    name: 'missing-answer',
    raw: { model: 'm', answers: { q0: { type: 'noul', noul: 0.5 } }, usage: { input_tokens: 1, output_tokens: 2 } },
  },
  {
    name: 'extra-answer',
    raw: {
      model: 'm',
      answers: { q0: { type: 'noul', noul: 0.5 }, q1: { type: 'refusal' }, extra: { type: 'refusal' } },
      usage: { input_tokens: 1, output_tokens: 2 },
    },
  },
  {
    name: 'invalid-response-shape',
    raw: { answers: {}, usage: { input_tokens: 1, output_tokens: 2 } },
  },
  {
    name: 'invalid-answer-probability',
    raw: {
      model: 'm',
      answers: { q0: { type: 'noul', noul: 1.5 }, q1: { type: 'refusal' } },
      usage: { input_tokens: 1, output_tokens: 2 },
    },
  },
  {
    name: 'inverted-box',
    raw: {
      model: 'm',
      answers: { q0: { type: 'noul', noul: 0.5 }, q1: { type: 'box', box: { top: 10, bottom: 5, left: 0, right: 1 }, confidence: null } },
      usage: { input_tokens: 1, output_tokens: 2 },
    },
  },
]

function expectedResponse(raw: unknown): unknown {
  try {
    return { valid: true, response: responses.validateSystemOneResponse(raw, parsedQuestions) }
  } catch (error: unknown) {
    const failure = error as { status?: number; kind?: string; message?: string }
    return { valid: false, error: { status: failure.status ?? 502, kind: failure.kind ?? null, message: failure.message ?? String(error) } }
  }
}

const responseCases = responseInputs.map(({ name, raw }) => ({ name, raw, expected: expectedResponse(raw) }))

void proxyCommit
run.json(`${systemOneFixtures}/validation.json`, {
  ghcProxyCommit: proxyCommit,
  ghcProxyClean: true,
  generator: 'bun docs/evidence/0014b-decisions-systemone/probes/generate-systemone.ts',
  cases: validationCases,
})
run.json(`${systemOneFixtures}/response.json`, {
  ghcProxyCommit: proxyCommit,
  ghcProxyClean: true,
  generator: 'bun docs/evidence/0014b-decisions-systemone/probes/generate-systemone.ts',
  questions: questionInput.questions,
  cases: responseCases,
})
run.finish()
