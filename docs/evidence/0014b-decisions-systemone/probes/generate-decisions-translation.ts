import { decisionsFixtures, oracle, proxyCommit } from './oracle-run'

/**
 * Imports ghc-proxy's Decisions -> System One translator, native Decisions wire and
 * System One -> Decisions response mapper at the pinned commit and records oracle cases.
 */
const run = oracle(import.meta.url)
const validation = await import(run.ghcProxy('src/ingest/validation/decisions.ts'))
const mapping = await import(run.ghcProxy('src/translator/decisions/mapping.ts'))
const translateRequest = await import(run.ghcProxy('src/translator/decisions/openai-to-systemone.ts'))
const translateResponse = await import(run.ghcProxy('src/translator/decisions/systemone-to-openai.ts'))
const native = await import(run.ghcProxy('src/translator/decisions/native.ts'))

type Failure = { status?: number; kind?: string; message?: string }

function failureOf(error: unknown) {
  const failure = error as Failure
  return { error: { status: failure.status ?? null, kind: failure.kind ?? null, message: failure.message ?? String(error) } }
}

function parsed(input: unknown) {
  return validation.parseDecisionsRequest(input)
}

const requestInputs = [
  {
    name: 'predicate-string-instructions',
    input: {
      model: 'm',
      input: 'hello',
      questions: [{ type: 'predicate', name: 'p', instructions: 'is it ok?' }],
    },
  },
  {
    name: 'instruction-parts-and-message-state',
    input: {
      model: 'm',
      input: [
        {
          type: 'message',
          role: 'user',
          content: [
            { type: 'input_text', text: 'first' },
            { type: 'input_json', data: { k: 1 } },
          ],
        },
      ],
      questions: [
        {
          type: 'predicate',
          instructions: [
            { type: 'input_text', text: 'part one' },
            { type: 'input_json', data: { x: 1 } },
          ],
        },
      ],
    },
  },
  {
    name: 'choice-score-and-messages',
    input: {
      model: 'm',
      input: [
        { role: 'user', content: 'hello' },
        { role: 'assistant', content: [{ type: 'output_text', text: 'answer' }] },
      ],
      questions: [
        {
          type: 'choice',
          name: 'pick',
          instructions: 'choose',
          choices: [
            { value: 'a', description: 'first' },
            { value: true },
            { value: false },
          ],
        },
        {
          type: 'score',
          name: 'rate',
          instructions: 'rate',
          levels: [
            { label: 'low', description: 'less' },
            { label: 'high' },
          ],
        },
      ],
    },
  },
  {
    name: 'duplicate-choice-values-rejected',
    input: {
      model: 'm',
      input: 'x',
      questions: [{ type: 'choice', instructions: 'q', choices: [{ value: 'a' }, { value: 'a' }] }],
    },
  },
  {
    name: 'image-evidence-rejected',
    input: {
      model: 'm',
      input: [{ type: 'message', role: 'user', content: [{ type: 'input_image', image_url: 'https://x', detail: 'auto' }] }],
      questions: [{ type: 'predicate', instructions: 'q' }],
    },
  },
  {
    name: 'tool-item-rejected',
    input: {
      model: 'm',
      input: [{ type: 'function_call', arguments: '{}', call_id: 'c1', name: 'fn' }],
      questions: [{ type: 'predicate', instructions: 'q' }],
    },
  },
  {
    name: 'question-limit-rejected',
    input: {
      model: 'm',
      input: 'x',
      questions: Array.from({ length: 256 }, () => ({ type: 'predicate', instructions: 'q' })),
    },
  },
  {
    name: 'safety-identifier-rejected',
    input: {
      model: 'm',
      input: 'x',
      questions: [{ type: 'predicate', instructions: 'q' }],
      safety_identifier: 's',
    },
  },
]

const requestCases = requestInputs.map(({ name, input }) => {
  try {
    const result = translateRequest.translateDecisionsRequest(parsed(input))
    return { name, input, expected: { valid: true, upstream: result.upstream, questions: result.questions } }
  } catch (error) {
    return { name, input, expected: { valid: false, ...failureOf(error) } }
  }
})

const responseTranslations = [
  {
    name: 'predicate',
    input: { model: 'm', input: 'x', questions: [{ type: 'predicate', name: 'p', instructions: 'q' }] },
    raw: { model: 'resolved', answers: { q0: { type: 'noul', noul: 0.75 } }, usage: { input_tokens: 3, output_tokens: 4 } },
  },
  {
    name: 'choice',
    input: {
      model: 'm',
      input: 'x',
      questions: [{ type: 'choice', instructions: 'q', choices: [{ value: 'a' }, { value: true }] }],
    },
    raw: {
      model: 'resolved',
      answers: { q0: { type: 'choice', choice: 'c1', confidence: 0.6, probabilities: { c0: 0.4, c1: 0.6 } } },
      usage: { input_tokens: 1, output_tokens: 2 },
    },
  },
  {
    name: 'score',
    input: {
      model: 'm',
      input: 'x',
      questions: [{ type: 'score', name: 's', instructions: 'q', levels: [{ label: 'low' }, { label: 'high' }] }],
    },
    raw: {
      model: 'resolved',
      answers: { q0: { type: 'score', score: 1, confidence: 0.8, legend: {}, probabilities: { '0': 0.2, '1': 0.8 } } },
      usage: { input_tokens: 1, output_tokens: 2 },
    },
  },
  {
    name: 'refusal',
    input: { model: 'm', input: 'x', questions: [{ type: 'predicate', name: 'p', instructions: 'q' }] },
    raw: { model: 'resolved', answers: { q0: { type: 'refusal' } }, usage: { input_tokens: 1, output_tokens: 2 } },
  },
  {
    name: 'missing-answer',
    input: { model: 'm', input: 'x', questions: [{ type: 'predicate', instructions: 'q' }] },
    raw: { model: 'resolved', answers: {}, usage: { input_tokens: 1, output_tokens: 2 } },
  },
  {
    name: 'extra-answer',
    input: { model: 'm', input: 'x', questions: [{ type: 'predicate', instructions: 'q' }] },
    raw: {
      model: 'resolved',
      answers: { q0: { type: 'noul', noul: 0.5 }, extra: { type: 'refusal' } },
      usage: { input_tokens: 1, output_tokens: 2 },
    },
  },
  {
    name: 'invalid-answer-shape',
    input: { model: 'm', input: 'x', questions: [{ type: 'predicate', instructions: 'q' }] },
    raw: {
      model: 'resolved',
      answers: { q0: { type: 'noul', noul: 1.5 } },
      usage: { input_tokens: 1, output_tokens: 2 },
    },
  },
]

const responseCases = responseTranslations.map(({ name, input, raw }) => {
  const translation = mapping.buildSystemOneRequest(parsed(input))
  try {
    return { name, input, raw, expected: { valid: true, response: translateResponse.translateDecisionsResponse(raw, translation) } }
  } catch (error) {
    return { name, input, raw, expected: { valid: false, ...failureOf(error) } }
  }
})

const nativeCases = [
  {
    name: 'missing-name',
    input: { model: 'old', input: 'x', questions: [{ type: 'predicate', instructions: 'q' }] },
    raw: { model: 'resolved', usage: { input_tokens: 1, output_tokens: 2 }, answers: [{ type: 'predicate', name: 'q0', probability: 0.5 }] },
  },
  {
    name: 'duplicate-name',
    input: {
      model: 'old',
      input: 'x',
      questions: [
        { type: 'predicate', name: 'dup', instructions: 'q' },
        { type: 'predicate', name: 'dup', instructions: 'p' },
      ],
    },
    raw: {
      model: 'resolved',
      usage: { input_tokens: 1, output_tokens: 2 },
      answers: [
        { type: 'predicate', name: 'dup', probability: 0.5 },
        { type: 'predicate', name: 'q1', probability: 0.25 },
      ],
    },
  },
  {
    name: 'collision',
    input: {
      model: 'old',
      input: 'x',
      questions: [
        { type: 'predicate', name: 'q1', instructions: 'q' },
        { type: 'predicate', instructions: 'p' },
        { type: 'predicate', name: '_q1', instructions: 'r' },
      ],
    },
    raw: {
      model: 'resolved',
      usage: { input_tokens: 1, output_tokens: 2 },
      answers: [
        { type: 'predicate', name: 'q1', probability: 0.1 },
        { type: 'predicate', name: '__q1', probability: 0.2 },
        { type: 'predicate', name: '_q1', probability: 0.3 },
      ],
    },
  },
  {
    name: 'kept-unchanged',
    input: {
      model: 'old',
      input: 'x',
      questions: [
        { type: 'predicate', name: 'alpha', instructions: 'q' },
        { type: 'predicate', name: 'beta', instructions: 'p' },
      ],
    },
    raw: {
      model: 'resolved',
      usage: { input_tokens: 1, output_tokens: 2 },
      answers: [
        { type: 'predicate', name: 'alpha', probability: 0.1 },
        { type: 'predicate', name: 'beta', probability: 0.2 },
      ],
    },
  },
]

const nativeCasesOut = nativeCases.map(({ name, input, raw }) => {
  const payload = parsed(input)
  const built = native.buildNativeDecisionsRequest(payload, 'resolved')
  const placeholders = [...built.placeholders.entries()]
  const restored = native.restoreNativeDecisionsResponse(raw, built)
  return {
    name,
    input,
    model: 'resolved',
    expected: { upstream: built.upstream, placeholders, restored },
  }
})

void proxyCommit
run.json(`${decisionsFixtures}/request-translation.json`, {
  ghcProxyCommit: proxyCommit,
  ghcProxyClean: true,
  generator: 'bun docs/evidence/0014b-decisions-systemone/probes/generate-decisions-translation.ts',
  cases: requestCases,
})
run.json(`${decisionsFixtures}/response-translation.json`, {
  ghcProxyCommit: proxyCommit,
  ghcProxyClean: true,
  generator: 'bun docs/evidence/0014b-decisions-systemone/probes/generate-decisions-translation.ts',
  cases: responseCases,
})
run.json(`${decisionsFixtures}/native.json`, {
  ghcProxyCommit: proxyCommit,
  ghcProxyClean: true,
  generator: 'bun docs/evidence/0014b-decisions-systemone/probes/generate-decisions-translation.ts',
  cases: nativeCasesOut,
})
run.finish()
