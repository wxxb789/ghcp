import { cases, type CountCase } from './count-cases'
import { fixtures, oracle } from './oracle-run'

const run = oracle(import.meta.url)

const { authStore, modelCache } = await import(run.ghcProxy('src/state/index.ts'))
const { default: consola } = await import(run.module('consola'))
consola.level = -999
Object.assign(authStore, {
  copilotToken: 'oracle-copilot',
  copilotTokenExpiresAt: Number.MAX_SAFE_INTEGER,
  copilotTokenLastRefreshAt: Date.now(),
  copilotTokenLastRefreshSucceeded: true,
  accountType: 'individual',
  manualApprove: false,
  rateLimitSeconds: undefined,
  rateLimitWait: false,
  upstream: 'github',
})
for (const key of Object.keys(process.env)) if (key.startsWith('MODEL_FALLBACK_CLAUDE_')) delete process.env[key]

const { handleCountTokensCore } = await import(run.ghcProxy('src/routes/messages/count-tokens-handler.ts'))
const { getTokenCount } = await import(run.ghcProxy('src/lib/tokenizer.ts'))
const { inferModelFamily } = await import(run.ghcProxy('src/core/capi/profile.ts'))
const { HTTPError } = await import(run.ghcProxy('src/lib/error.ts'))
const o200k = await import(run.module('gpt-tokenizer/encoding/o200k_base'))

const ORDINARY = new Set<string>()

function ordinaryIds(text: string): number[] {
  return o200k.encode(text, { disallowedSpecial: ORDINARY }) as number[]
}

type Attempt =
  | { status: number, body: unknown }
  | { failure: unknown }

async function attempt(spec: CountCase, body: unknown): Promise<Attempt> {
  modelCache.cacheModels({ data: spec.oracleCatalog ?? spec.catalog } as never)
  const headers = new Headers({ 'content-type': 'application/json' })
  if (spec.beta) headers.set('anthropic-beta', spec.beta)
  try {
    return { status: 200, body: await handleCountTokensCore({ body, headers }) }
  }
  catch (error) {
    return error instanceof HTTPError ? { status: error.status, body: error.body } : { failure: error }
  }
}

/**
 * Any text with the same token count is numerically equivalent to the marker text ghc-proxy refuses to
 * encode, so the oracle number for that case is generated from this replacement.
 */
function equalCountText(target: number): string {
  const pool: string[] = []
  for (const code of [0x4E2D, 0x8BED, 0x7075, 0x9F99, 0x9E7F, 0x9C7C, 0x9E1F, 0x99AC, 0x9CE5, 0x9F8D]) {
    const character = String.fromCodePoint(code)
    if (ordinaryIds(character).length === 1) pool.push(character)
  }

  for (let offset = 0; offset < pool.length; offset++) {
    const candidate = Array.from({ length: target }, (_, index) => pool[(index + offset) % pool.length]).join('')
    if (ordinaryIds(candidate).length === target) return candidate
  }

  throw new Error(`no equal-count text for ${target} tokens`)
}

const manifestFiles: { path: string, sha256: string }[] = []
for (const spec of cases) {
  let outcome: { status: number, body: unknown }
  if (spec.chatBody !== undefined) {
    const family = inferModelFamily(spec.requestedModel ?? (spec.chatBody.model as string))
    if (family !== 'other') throw new Error(`${spec.id}: a counter-level case must count under the other family`)
    const counted = await getTokenCount(spec.chatBody as never, spec.catalog[0] as never)
    outcome = { status: 200, body: { input_tokens: Math.round(counted.input + counted.output) } }
  }
  else if (spec.oracleKind === 'throws') {
    const refused = await attempt(spec, spec.body)
    if (!('failure' in refused)) throw new Error(`${spec.id}: ghc-proxy was expected to refuse the marker body`)
    const marker = '<|endoftext|>'
    const replacement = equalCountText(ordinaryIds(marker).length)
    const patched = JSON.parse(JSON.stringify(spec.body).replace(marker, replacement)) as Record<string, unknown>
    const counted = await attempt(spec, patched)
    if (!('status' in counted) || counted.status !== 200)
      throw new Error(`${spec.id}: the equal-count body answered ${'status' in counted ? counted.status : 'an error'}`)
    outcome = counted
  }
  else {
    const counted = await attempt(spec, spec.body)
    if ('failure' in counted) throw new Error(`${spec.id}: unexpected ${String(counted.failure)}`)
    outcome = counted
  }

  if (outcome.status !== spec.expectedStatus)
    throw new Error(`${spec.id}: oracle status ${outcome.status} but the case declares ${spec.expectedStatus}`)

  const meta = {
    model: spec.requestedModel ?? (spec.body?.model as string),
    catalog: spec.catalog,
    ...(spec.fallback === undefined ? {} : { fallback: spec.fallback }),
    ...(spec.beta === undefined ? {} : { anthropicBeta: spec.beta }),
    ...(spec.requestedEncoding === undefined ? {} : { requestedEncoding: spec.requestedEncoding }),
    ...(spec.functionToolNames === undefined ? {} : { functionToolNames: spec.functionToolNames }),
    ...(spec.chatBody === undefined ? {} : { chatBody: spec.chatBody }),
    expectedStatus: spec.expectedStatus,
    ...(spec.assertPayloadShape === undefined ? {} : { assertPayloadShape: spec.assertPayloadShape }),
    ...(spec.sameCountAs === undefined ? {} : { sameCountAs: spec.sameCountAs }),
    oracleStatus: outcome.status,
    deltas: (spec.deltas ?? []).map(id => ({ id })),
    effects: spec.effects ?? [],
    note: spec.note,
    sources: spec.sources,
  }

  const base = `${fixtures}/${spec.id}`
  if (spec.body !== undefined) run.json(`${base}.in.json`, spec.body)
  run.json(`${base}.oracle.json`, outcome.body)
  run.json(`${base}.meta.json`, meta)
  manifestFiles.push(...run.files.splice(0, run.files.length))
}

run.write(`${fixtures}/manifest.json`, `${JSON.stringify({
  ghcProxyCommit: 'ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f',
  gptTokenizer: '3.4.0',
  cases: cases.length,
  files: manifestFiles,
}, null, 2)}\n`)

run.finish()
