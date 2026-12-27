import { createHash } from 'node:crypto'
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { fixtures, oracle, proxyCommit } from './oracle-run'

/**
 * Drives ghc-proxy's `src/observability/request-store.ts` at the pinned commit with a scripted
 * fake clock and event sequence, then writes the RequestActivity root manifest claiming every
 * fixture file exactly once.
 */
const run = oracle(import.meta.url)
process.chdir(run.proxy)
const requestStore = await import(run.ghcProxy('src/observability/request-store.ts'))
process.chdir(run.root)

let now = 1000
const store = new requestStore.RequestActivityStore(() => now)
const plain = (value: unknown) => JSON.parse(JSON.stringify(value))
const snapshots: Record<string, unknown> = {}

store.start({
  requestId: 'req-1',
  accountName: 'team one!',
  method: 'post',
  endpoint: '/v1/messages',
  requestedModel: 'claude-sonnet-4-5',
})
store.start({
  requestId: 'req-1',
  accountName: 'other',
  method: 'GET',
  endpoint: '/health',
})
now = 1250
store.recordModelMapping('req-1', {
  originalModel: 'claude-sonnet-4-5',
  steps: [{ tag: 'AUTO_CORRECT', from: 'claude-sonnet-4-5', to: 'claude-sonnet-4.5' }],
})
store.recordStrategy('req-1', 'native-messages')
store.beginEffectBuffer('req-1')
store.recordEffect('req-1', 'responses.phase_filtered', 1.9)
store.recordEffect('req-1', 'responses.phase_filtered', 0)
store.commitEffectBuffer('req-1')
store.recordEffect('req-1', 'custom.dynamic', 2)
store.recordEffect('req-1', 'lossy_field_ignored:path', 1)
snapshots.active = plain(store.snapshot())
store.markStreamOwned('req-1')
snapshots.headerComplete = plain(store.complete('req-1', 200) ?? null)
now = 1500
snapshots.streaming = plain(store.snapshot())
snapshots.streamComplete = plain(store.completeStream('req-1') ?? null)
snapshots.afterStream = plain(store.snapshot())

store.start({ requestId: 'req-2', method: 'POST', endpoint: '/v1/chat/completions' })
now = 2000
store.markAborted('req-2')
snapshots.aborted = plain(store.complete('req-2', 200) ?? null)

store.start({ requestId: 'req-3', method: 'POST', endpoint: '/responses' })
now = 2200
store.recordError('req-3', 'HTTP 200 (bogus raw secret)')
snapshots.failed = plain(store.complete('req-3', 200) ?? null)
store.markAborted('req-3')
snapshots.afterLateAbort = plain(store.snapshot())

store.start({ requestId: 'req-4', method: 'POST', endpoint: '/v1/messages' })
now = 2400
store.markAborted('req-4')
snapshots.abortedStream = plain(store.complete('req-4', 200) ?? null)
store.start({ requestId: 'req-5', method: 'POST', endpoint: '/v1/messages' })
now = 2500
store.markAborted('req-5')
snapshots.abortedStream2 = plain(store.completeStream('req-5') ?? null)

const ring = new requestStore.RequestActivityStore(() => now)
for (let index = 0; index < 258; index++) {
  ring.start({ requestId: `r${index}`, method: 'GET', endpoint: '/health' })
  ring.complete(`r${index}`, 200)
}
const ringSnapshot = plain(ring.snapshot()) as { recent: { requestId: string }[] }
const ringSummary = plain(ring.summary())
const ringIds = ringSnapshot.recent.map(entry => entry.requestId)

const sanitizers = {
  endpointTrailingSlash: requestStore.classifyObservedEndpoint('http://localhost/v1/messages/') ?? null,
  endpointDashboard: requestStore.classifyObservedEndpoint('http://localhost/dashboard/api/overview') ?? null,
  endpointInputItems: requestStore.classifyObservedEndpoint('http://localhost/responses/resp_123/input_items') ?? null,
  endpointMalformed: requestStore.classifyObservedEndpoint('not a url') ?? null,
  errorCategory: requestStore.sanitizeObservedError({ body: { error: { code: 'rate_limit_error' } } }, 'HTTP', 429),
  errorValidation: requestStore.sanitizeObservedError(null, 'VALIDATION', 400),
  errorTimeout: requestStore.sanitizeObservedError(null, 'HTTP', 504),
}

run.json(`${fixtures}/store.oracle.json`, {
  ghcProxyCommit: proxyCommit,
  snapshots,
  ring: { ids: ringIds, summary: ringSummary },
  sanitizers,
})

const files = [
  `${fixtures}/effect-catalog.oracle.json`,
  `${fixtures}/redaction-corpus.json`,
  `${fixtures}/store.oracle.json`,
].map(path => ({
  path,
  sha256: createHash('sha256').update(readFileSync(resolve(run.root, path))).digest('hex'),
}))
const manifestPath = `${fixtures}/manifest.json`
run.write(manifestPath, `${JSON.stringify({
  ghcProxyCommit: proxyCommit,
  ghcProxyClean: true,
  files,
}, null, 2)}\n`)
run.finish()
