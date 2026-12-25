import { fixtures, oracle } from './oracle-run'

const run = oracle(import.meta.url)

const { default: consola } = await import(run.module('consola'))
consola.level = -999

const { parseAnthropicCountTokensPayload } = await import(run.ghcProxy('src/ingest/validation/anthropic-messages.ts'))
const { HTTPError } = await import(run.ghcProxy('src/lib/error.ts'))

/** The 13-input boundary set of 0007c, applied to the three integer fields this goal re-validates. */
const inputs: Array<[string, undefined | number | null]> = [
  ['1e300', 1e300],
  ['absent', undefined],
  ['fraction', 1.5],
  ['max', 9007199254740991],
  ['max-plus-one', 9007199254740992],
  ['neg-1e300', -1e300],
  ['neg-max', -9007199254740991],
  ['neg-max-minus-one', -9007199254740992],
  ['neg-one', -1],
  ['neg-zero', -0],
  ['null', null],
  ['one', 1],
  ['zero', 0],
]

const base = (): Record<string, unknown> => ({ model: 'm', messages: [{ role: 'user', content: 'x' }] })

function body(field: string, value: undefined | number | null): Record<string, unknown> {
  const payload = base()
  if (field === 'max-tokens') {
    if (value !== undefined) payload.max_tokens = value
    return payload
  }

  if (field === 'top-k') {
    if (value !== undefined) payload.top_k = value
    return payload
  }

  payload.thinking = value === undefined ? { type: 'enabled' } : { type: 'enabled', budget_tokens: value }
  return payload
}

const manifestFiles: { path: string, sha256: string }[] = []
const fields = ['max-tokens', 'top-k', 'thinking-budget']
for (const field of fields) {
  for (const [name, value] of inputs) {
    const payload = body(field, value)
    let outcome: unknown
    let status = 200
    try {
      parseAnthropicCountTokensPayload(payload)
      outcome = { ok: true }
    }
    catch (error) {
      if (!(error instanceof HTTPError)) throw error
      status = error.status
      outcome = error.body
    }

    const id = `${field}-${name}`
    const basePath = `${fixtures}/boundary/${id}`
    run.json(`${basePath}.in.json`, payload)
    run.json(`${basePath}.oracle.json`, outcome)
    run.json(`${basePath}.error.json`, outcome)
    run.json(`${basePath}.meta.json`, {
      contentType: 'application/json',
      kind: 'validation',
      oracleStatus: status,
      expectedStatus: status,
      sources: ['src/ingest/validation/anthropic-messages.ts:323-335', 'src/ingest/validation/shared.ts:194-217'],
      deltas: [],
    })
    manifestFiles.push(...run.files.splice(0, run.files.length))
  }
}

run.write(`${fixtures}/boundary/manifest.json`, `${JSON.stringify({
  ghcProxyCommit: 'ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f',
  cells: fields.length * inputs.length,
  files: manifestFiles,
}, null, 2)}\n`)

run.finish()
