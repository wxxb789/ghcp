import { readFileSync } from 'node:fs'
import { editsFixtures, evidence, generationsFixtures, goal, oracle, probes, proxyCommit, sha256 } from './oracle-run'

/**
 * Imports ghc-proxy's image schemas at the pinned commit, runs the generation and JSON edit fixture
 * inputs through the reference parsers and records the exact success or HTTPError body.
 */
const run = oracle(import.meta.url)
const images = await import(run.ghcProxy('src/ingest/validation/images.ts'))

const generationInputs: { name: string; input: unknown }[] = [
  { name: 'gen-minimal', input: { model: 'img-model', prompt: 'a cat' } },
  { name: 'gen-missing-model', input: { prompt: 'a cat' } },
  { name: 'gen-empty-model', input: { model: '', prompt: 'a cat' } },
  { name: 'gen-missing-prompt', input: { model: 'img-model' } },
  { name: 'gen-empty-prompt', input: { model: 'img-model', prompt: '' } },
  { name: 'gen-stream-null', input: { model: 'img-model', prompt: 'a cat', stream: null } },
  { name: 'gen-stream-true', input: { model: 'img-model', prompt: 'a cat', stream: true } },
  { name: 'gen-stream-false', input: { model: 'img-model', prompt: 'a cat', stream: false } },
  { name: 'gen-stream-string', input: { model: 'img-model', prompt: 'a cat', stream: 'true' } },
  { name: 'gen-n-integer', input: { model: 'img-model', prompt: 'a cat', n: 2 } },
  { name: 'gen-n-noninteger', input: { model: 'img-model', prompt: 'a cat', n: 2.5 } },
]

const editInputs: { name: string; input: unknown }[] = [
  { name: 'edit-omitted-model', input: { prompt: 'edit it', images: [{ image_url: 'https://example.test/a.png' }] } },
  { name: 'edit-null-model', input: { model: null, prompt: 'edit it', images: [{ file_id: 'file-1' }] } },
  { name: 'edit-empty-images', input: { model: 'img-model', prompt: 'edit it', images: [] } },
  { name: 'edit-missing-images', input: { model: 'img-model', prompt: 'edit it' } },
  { name: 'edit-empty-image-url', input: { model: 'img-model', prompt: 'edit it', images: [{ image_url: '' }] } },
  { name: 'edit-empty-file-id', input: { model: 'img-model', prompt: 'edit it', images: [{ file_id: '' }] } },
  { name: 'edit-mask-both-refs', input: { model: 'img-model', prompt: 'edit it', images: [{ image_url: 'https://example.test/a.png' }], mask: { image_url: 'https://example.test/m.png', file_id: 'file-2' } } },
]

function expectedOf(parse: (input: unknown) => unknown, input: unknown): unknown {
  try {
    parse(input)
    return { valid: true }
  } catch (error: unknown) {
    const failure = error as { status?: number; body?: unknown }
    return { valid: false, status: failure.status ?? 400, body: failure.body }
  }
}

const generator = `bun ${probes}/generate-images-oracle.ts`
const generationText = `${JSON.stringify({
  ghcProxyCommit: proxyCommit,
  ghcProxyClean: true,
  generator,
  cases: generationInputs.map(({ name, input }) => ({
    name,
    input,
    expected: expectedOf(images.parseImageGenerationRequest, input),
  })),
}, null, 2)}\n`
const editText = `${JSON.stringify({
  ghcProxyCommit: proxyCommit,
  ghcProxyClean: true,
  generator,
  cases: editInputs.map(({ name, input }) => ({
    name,
    input,
    expected: expectedOf(images.parseImageEditRequest, input),
  })),
}, null, 2)}\n`
const generationPath = `${generationsFixtures}/validation.json`
const editPath = `${editsFixtures}/validation.json`
run.write(generationPath, generationText)
run.write(editPath, editText)
const probeInputs = [
  { path: goal, sha256: sha256(readFileSync(goal)) },
  { path: `${evidence}.md`, sha256: sha256(readFileSync(`${evidence}.md`)) },
  { path: `${probes}/generate-images-oracle.ts`, sha256: sha256(readFileSync(`${probes}/generate-images-oracle.ts`)) },
  { path: `${probes}/oracle-run.ts`, sha256: sha256(readFileSync(`${probes}/oracle-run.ts`)) },
]
run.json(`${editsFixtures}/manifest.json`, {
  ghcProxyCommit: proxyCommit,
  ghcProxyClean: true,
  generators: [generator],
  inputs: probeInputs,
  files: [{ path: editPath, sha256: sha256(editText) }],
})
run.finish()
