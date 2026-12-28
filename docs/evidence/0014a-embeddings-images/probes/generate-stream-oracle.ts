import { readFileSync } from 'node:fs'
import { evidence, generationsFixtures, goal, oracle, probes, proxyCommit, sha256 } from './oracle-run'

/**
 * Imports ghc-proxy's passthroughSSEChunk and timeout classifier at the pinned commit, serializes
 * the Elysia SSE output shape and records the stream oracle cases plus the ImagesGenerations manifest.
 */
const run = oracle(import.meta.url)
const strategy = await import(run.ghcProxy('src/lib/execution-strategy.ts'))
const timeoutError = await import(run.ghcProxy('src/lib/timeout-error.ts'))

interface Chunk {
  id?: number | string
  event?: string
  data?: string
}

function toSse(output: { id?: string | number; event?: string; data: string }): string {
  let text = ''
  if (output.id !== undefined && output.id !== null) text += `id: ${output.id}\n`
  if (output.event) text += `event: ${output.event}\n`
  for (const line of output.data.replace(/\r\n?/g, '\n').split('\n')) text += `data: ${line}\n`
  return `${text}\n`
}

function framesCase(name: string, chunks: Chunk[], expectedOverride?: (chunk: Chunk) => string) {
  const expected = chunks
    .map(chunk => toSse(strategy.passthroughSSEChunk(chunk, expectedOverride ? expectedOverride(chunk) : (chunk.data ?? ''))))
    .join('')
  return { name, chunks, expected }
}

function errorCase(name: string, error: { name: string }) {
  const timeout = timeoutError.isTimeoutLikeError(error)
  const data = JSON.stringify({
    error: {
      type: timeout ? 'timeout_error' : 'server_error',
      message: timeout ? 'Upstream image request timed out.' : 'Upstream image stream failed.',
    },
  })
  return { name, error, timeout, expected: toSse({ event: 'error', data }) }
}

const cases = [
  framesCase('frames-preserve-id-event-data-in-order', [
    { id: 1, event: 'image', data: '{"a":1}' },
    { id: 2, event: 'image', data: '{"b":2}' },
  ]),
  framesCase('multiline-data-forwarded-verbatim', [{ data: 'line1\nline2' }]),
  framesCase('comments-and-retry-dropped', [
    { id: 'kept', event: 'image', data: '{"ok":true}' },
  ]),
  framesCase('done-frame-forwards-without-data', [{ event: 'done' }]),
  errorCase('error-envelope-serialized-for-timeout', { name: 'TimeoutError' }),
  errorCase('error-envelope-serialized-for-server-error', { name: 'Error' }),
  framesCase('upstream-error-frame-forwarded', [
    { event: 'error', data: '{"error":{"message":"upstream failed","type":"server_error"}}' },
  ]),
]

const generator = `bun ${probes}/generate-stream-oracle.ts`
const streamText = `${JSON.stringify({
  ghcProxyCommit: proxyCommit,
  ghcProxyClean: true,
  generator,
  cases,
}, null, 2)}\n`
const streamPath = `${generationsFixtures}/stream.json`
const generationPath = `${generationsFixtures}/validation.json`
run.write(streamPath, streamText)
run.json(`${generationsFixtures}/manifest.json`, {
  ghcProxyCommit: proxyCommit,
  ghcProxyClean: true,
  generators: [`bun ${probes}/generate-images-oracle.ts`, generator],
  inputs: [
    { path: goal, sha256: sha256(readFileSync(goal)) },
    { path: `${evidence}.md`, sha256: sha256(readFileSync(`${evidence}.md`)) },
    { path: `${probes}/generate-images-oracle.ts`, sha256: sha256(readFileSync(`${probes}/generate-images-oracle.ts`)) },
    { path: `${probes}/generate-stream-oracle.ts`, sha256: sha256(readFileSync(`${probes}/generate-stream-oracle.ts`)) },
    { path: `${probes}/oracle-run.ts`, sha256: sha256(readFileSync(`${probes}/oracle-run.ts`)) },
  ],
  files: [
    { path: generationPath, sha256: sha256(readFileSync(generationPath)) },
    { path: streamPath, sha256: sha256(streamText) },
  ],
})
run.finish()
