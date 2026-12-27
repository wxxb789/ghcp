import { readFileSync } from 'node:fs'
import { embeddingsFixtures, evidence, goal, oracle, probes, proxyCommit, sha256 } from './oracle-run'

/**
 * Imports ghc-proxy's embeddings schema at the pinned commit, runs every validation fixture input
 * through the reference parser and records the exact success or HTTPError body.
 */
const run = oracle(import.meta.url)
const embeddings = await import(run.ghcProxy('src/ingest/validation/embeddings.ts'))

const inputs: { name: string; input: unknown }[] = [
  { name: 'minimal-string-model', input: { input: 'hello', model: 'embedding-model' } },
  { name: 'empty-string', input: { input: '', model: 'embedding-model' } },
  { name: 'array-input', input: { input: ['alpha', 'beta'], model: 'embedding-model' } },
  { name: 'empty-array', input: { input: [], model: 'embedding-model' } },
  { name: 'dimensions-0', input: { input: 'x', model: 'embedding-model', dimensions: 0 } },
  { name: 'dimensions-2048', input: { input: 'x', model: 'embedding-model', dimensions: 2048 } },
  { name: 'large-dimensions', input: { input: 'x', model: 'embedding-model', dimensions: 9007199254740991 } },
  { name: 'encoding-float', input: { input: 'x', model: 'embedding-model', encoding_format: 'float' } },
  { name: 'encoding-base64', input: { input: 'x', model: 'embedding-model', encoding_format: 'base64' } },
  { name: 'user', input: { input: 'x', model: 'embedding-model', user: 'user-1' } },
  { name: 'unknown-field', input: { input: 'x', model: 'embedding-model', extra: { keep: true } } },
  { name: 'dimensions-null', input: { input: 'x', model: 'embedding-model', dimensions: null } },
  { name: 'encoding-null', input: { input: 'x', model: 'embedding-model', encoding_format: null } },
  { name: 'user-null', input: { input: 'x', model: 'embedding-model', user: null } },
]

function expectedOf(input: unknown): unknown {
  try {
    embeddings.parseEmbeddingRequest(input)
    return { valid: true }
  } catch (error: unknown) {
    const failure = error as { status?: number; body?: unknown }
    return { valid: false, status: failure.status ?? 400, body: failure.body }
  }
}

const cases = inputs.map(({ name, input }) => ({ name, input, expected: expectedOf(input) }))
const generator = `bun ${probes}/generate-embeddings-oracle.ts`
const validationPath = `${embeddingsFixtures}/validation.json`
const validationText = `${JSON.stringify({
  ghcProxyCommit: proxyCommit,
  ghcProxyClean: true,
  generator,
  cases,
}, null, 2)}\n`
run.write(validationPath, validationText)
const manifestPath = `${embeddingsFixtures}/manifest.json`
run.json(manifestPath, {
  ghcProxyCommit: proxyCommit,
  ghcProxyClean: true,
  generators: [generator],
  inputs: [
    { path: goal, sha256: sha256(readFileSync(goal)) },
    { path: `${evidence}.md`, sha256: sha256(readFileSync(`${evidence}.md`)) },
    { path: `${probes}/generate-embeddings-oracle.ts`, sha256: sha256(readFileSync(`${probes}/generate-embeddings-oracle.ts`)) },
    { path: `${probes}/oracle-run.ts`, sha256: sha256(readFileSync(`${probes}/oracle-run.ts`)) },
  ],
  files: [{ path: validationPath, sha256: sha256(validationText) }],
})
run.finish()
