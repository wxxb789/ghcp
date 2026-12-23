import { existsSync, readFileSync, unlinkSync } from 'node:fs'
import { resolve } from 'node:path'
import { clock, quiesce } from './oracle-clock'
import { digest, evidence, oracleFiles } from './oracle-files'

const v = clock()
Math.random = v.random
performance.now = v.now
Date.now = v.wallNow
globalThis.setTimeout = v.setTimeout
globalThis.clearTimeout = v.clearTimeout
crypto.randomUUID = v.uuid
globalThis.fetch = async () => { throw new Error('Network denied during route generator initialization') }

// Static imports are evaluated before the clock and random source above are pinned.
const { createServer } = await import('file:///Q:/repos/ghc-proxy/src/server.ts')
const { configureUpstreamRequestQueue } = await import('file:///Q:/repos/ghc-proxy/src/clients/factory.ts')
const { authStore, modelCache } = await import('file:///Q:/repos/ghc-proxy/src/state/index.ts')
const { default: consola } = await import('file:///Q:/repos/ghc-proxy/node_modules/consola/dist/index.mjs')
consola.level = -999

const files = oracleFiles(import.meta.url)
const fixtureRoot = 'tests/Ghcp.HostTests/Fixtures'
const diagnostics = {
  'x-request-id': 'fixture-upstream-request',
  'x-github-request-id': 'fixture-upstream-github',
  'x-ratelimit-remaining': '0',
}
const json = (value: unknown) => JSON.stringify(value)
const post = (path: string, value: object) => ({ method: 'POST', path, headers: { 'content-type': 'application/json' }, body: json(value) })
const chat = post('/v1/chat/completions', { model: 'gpt-4.1', messages: [{ role: 'user', content: 'hi' }] })
const messages = post('/v1/messages', { model: 'claude-opus-5.5', max_tokens: 64, messages: [{ role: 'user', content: 'hi' }] })
const responsesCreate = post('/v1/responses', { model: 'gpt-4.1', input: 'hi' })
const inputItems = { method: 'GET', path: '/responses/resp_1/input_items', headers: {}, body: null }
const inputTokens = post('/responses/input_tokens', { input: 'hi' })
const catalog = [
  { id: 'gpt-4.1', vendor: 'OpenAI', name: 'GPT-4.1', supported_endpoints: ['/chat/completions', '/responses'], capabilities: { supports: { streaming: true }, limits: {} } },
  { id: 'claude-opus-5.5', vendor: 'Anthropic', name: 'Claude Opus 5.5', supported_endpoints: ['/v1/messages'], capabilities: { supports: { streaming: true }, limits: { max_output_tokens: 8000 } } },
]
authStore.copilotToken = 'fixture-copilot-token'
authStore.copilotTokenExpiresAt = Date.now() + 86_400_000
authStore.accountType = 'individual'
authStore.upstream = 'github'
authStore.upstreamTimeoutSeconds = 0
modelCache.cacheModels({ object: 'list', data: catalog })

type Plan = { status: number, body: string, headers: Record<string, string> }
type Call = { method: string, pathAndQuery: string, headers: Record<string, string>, body: string | null }
let plan: Plan
let calls: Call[]
globalThis.fetch = (async (input, init) => {
  const req = new Request(input, init)
  const url = new URL(req.url)
  if (url.origin !== 'https://api.githubcopilot.com') throw new Error(`Unexpected fetch: ${url.origin}`)
  const headers = Object.fromEntries(['content-type', 'x-github-api-version'].flatMap(name => {
    const value = req.headers.get(name)
    return value === null ? [] : [[name, value]]
  }))
  calls.push({ method: req.method, pathAndQuery: url.pathname + url.search, headers, body: req.body === null ? null : await req.text() })
  return new Response(plan.body, { status: plan.status, headers: { ...plan.headers, 'content-type': 'application/json' } })
}) as typeof fetch
const app = createServer({ logRequests: false })

async function run(name: string, request: typeof chat | typeof inputItems, status: number, random: number, maxRetries: number, resource = false) {
  v.useRandom(random)
  configureUpstreamRequestQueue({ maxRetries })
  const sentAt = v.now()
  const startTime = new Date(Date.now()).toISOString()
  plan = {
    status,
    body: status === 429 ? '[1,2]' : name.includes('messages')
      ? '{"type":"error","error":{"message":"busy","type":"overloaded_error"}}'
      : '{"error":{"message":"busy","type":"overloaded_error"}}',
    headers: diagnostics,
  }
  calls = []
  let reply: Response | undefined
  let failure: unknown
  const pending = app.handle(new Request('http://127.0.0.1' + request.path, request))
  void pending.then(r => { reply = r }, e => { failure = e })
  await quiesce()
  await v.advance(0)
  let delay = 0
  while (!reply && !failure && delay < 2000) { await v.advance(1); delay++ }
  if (failure || !reply) throw failure ?? new Error(`Route did not settle: ${name}`)
  if (reply.status !== status || calls.length !== maxRetries + 1) throw new Error(`Wrong route observation ${name}: ${reply.status}, ${calls.length}, ${await reply.text()}`)
  const retryAfter = reply.headers.get('retry-after')
  if (retryAfter === null) throw new Error(`No Retry-After for ${name}`)
  const oracle = {
    status: reply.status,
    contentType: reply.headers.get('content-type')?.split(';')[0],
    headers: { 'retry-after': retryAfter },
    body: await reply.text(),
    upstreamCalls: calls.length,
  }
  const expected = {
    ...oracle,
    headers: { ...oracle.headers, ...diagnostics },
    deltas: [{ id: 'diagnostic-headers', patch: Object.entries(diagnostics).map(([key, value]) => ({ op: 'add', path: `/headers/${key}`, value })) }],
    ...(resource ? { upstream: calls.at(-1), upstreamOracle: calls.at(-1), upstreamDeltas: [] } : {}),
  }
  const advanceMs = v.now() - sentAt
  const path = `${fixtureRoot}/${name}`
  files.emit(`${path}.request.json`, request)
  files.emit(`${path}.upstream.json`, { mode: 'response', ...plan, contentType: 'application/json' })
  files.emit(`${path}.oracle.json`, oracle)
  files.emit(`${path}.expected.json`, expected)
  files.emit(`${path}.meta.json`, { random, maxRetries, virtualClock: true, startTime, advanceMs })
  await v.advance(5_000) // All fixture cooldowns have expired before the next request.
}

for (const [label, random] of [['low', 0.0004], ['mid', 0.5], ['high', 0.9995]] as const) {
  for (const maxRetries of [0, 1]) {
    for (const status of [429, 529]) {
      for (const [dialect, request] of [['chat', chat], ['messages', messages]] as const) {
        await run(`UpstreamRecovery/Route/${dialect}-upstream-${status}-${label}-r${maxRetries}`, request, status, random, maxRetries)
      }
    }
  }
  const suffix = label === 'mid' ? '' : `-${label}`
  await run(`ErrorDialect/messages-upstream-429${suffix}-queue`, messages, 429, random, 1)
  await run(`ErrorDialect/messages-upstream-529${suffix}-queue`, messages, 529, random, 1)
  await run(`ResponsesResources/input-items-upstream-529${suffix}-queue`, inputItems, 529, random, 1, true)
  await run(`ResponsesResources/input-tokens-upstream-429${suffix}-queue`, inputTokens, 429, random, 1, true)
  for (const status of [429, 529]) {
    await run(`UpstreamRecovery/Route/responses-upstream-${status}-${label}-r1`, responsesCreate, status, random, 1)
  }
}

const superseded = []
const reviewedResponsesCommit = 'a82f62aaf8d3ffe178d2b4882d9bc6e955ca624d'
for (const [name, revision, manifest] of [
  ['ErrorDialect/messages-upstream-429', 'a276373', null],
  ['ErrorDialect/messages-upstream-529', 'a276373', null],
  ['ResponsesResources/input-items-upstream-529', reviewedResponsesCommit, 'legacy-0008.manifest.json'],
  ['ResponsesResources/input-tokens-upstream-429', reviewedResponsesCommit, 'legacy-0008.manifest.json'],
] as const) {
  for (const kind of ['request', 'upstream', 'oracle', 'expected']) {
    const path = `${fixtureRoot}/${name}-queue-pending.${kind}.json`
    const target = resolve(files.root, path)
    const present = existsSync(target)
    // On a regeneration from the superseding head, the source fixture is only
    // available in the immutable legacy commit.
    const bytes = present ? readFileSync(target) : Bun.spawnSync(['git', '-C', files.root, 'show', `${revision}:${path}`]).stdout
    if (bytes.length === 0) throw new Error(`Missing superseded bytes: ${path}`)
    superseded.push({ path, sha256: digest(bytes), supersededBy: '0012', manifest })
    if (present) unlinkSync(target)
  }
}
files.write(`${evidence}/superseded.json`, superseded)
files.finish()
