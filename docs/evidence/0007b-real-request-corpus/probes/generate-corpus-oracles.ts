import { readFileSync, readdirSync } from 'node:fs'
import { join } from 'node:path'
import { oracle, corpus } from './oracle-run'
import { chat, chatTokenPatch, model, serverHarness } from '../../0007a-canonical-ir-chat-translation/probes/reference-server'

/**
 * Generates the recorded corpus oracles: for every committed redacted Claude Code body, the upstream Chat
 * request ghc-proxy produces (or its rejection), the expected encoded body modulo the listed deltas, and the
 * per-case metadata. The committed input files are never rewritten.
 */
const run = oracle(import.meta.url)
const { createServer } = await import(run.ghcProxy('src/server.ts'))
const exchange = await serverHarness(run, () => createServer({ logRequests: false }))

const directory = join(run.root, corpus, 'messages', 'claude-code')
const suffix = '.json'
const cases = readdirSync(directory)
  .filter(name => name.endsWith(suffix) && !name.includes(".meta.") && !name.includes(".oracle.") && !name.includes(".out."))
  .sort((left, right) => left.localeCompare(right, 'en'))

if (cases.length === 0) throw new Error('no recorded bodies were found')

/** Top-level keys and message-block types the request carries, used to prove that no drop is silent. */
function shape(value: unknown): { keys: string[]; blocks: Record<string, number> } {
  const body = value as Record<string, unknown>
  const blocks: Record<string, number> = {}
  const messages = Array.isArray(body.messages) ? body.messages : []
  for (const message of messages) {
    const content = (message as Record<string, unknown>).content
    const items = Array.isArray(content) ? content : [{ type: 'text' }]
    for (const item of items) {
      const type = (item as Record<string, unknown>).type
      if (typeof type === 'string') blocks[type] = (blocks[type] ?? 0) + 1
    }
  }
  return { keys: Object.keys(body).sort(), blocks }
}

for (const name of cases) {
  const base = `${corpus}/messages/claude-code/${name.slice(0, -suffix.length)}`
  const input = readFileSync(join(run.root, `${base}.json`), 'utf8')
  // The committed input stays byte-identical: only sidecars are written.
  // The reference harness catalog lists the requested model, so the oracle keeps the recorded model id.
  const requested = (JSON.parse(input) as { model?: string }).model
  const outcome = await exchange(input, requested ? { catalog: [model(requested, [chat])] } : {})
  const dispatch = outcome.dispatches[0]

  if (outcome.status === 400) {
    if (dispatch) throw new Error(`${name}: a rejection must not dispatch upstream`)
    const rejection = JSON.parse(outcome.body)
    run.json(`${base}.oracle.json`, rejection)
    run.json(`${base}.meta.json`, {
      source: 'claude-code',
      oracleStatus: 400,
      expectedStatus: 400,
      upstreamCalls: 0,
      deltas: [],
      effects: {},
      semanticField: rejection?.error?.param ?? null,
      dropped: [],
    })
    continue
  }

  if (dispatch?.path !== chat) throw new Error(`${name}: unexpected dispatch ${dispatch?.path} with status ${outcome.status}`)

  const oracleBody = JSON.parse(dispatch.body)
  const bodyPatch = chatTokenPatch(oracleBody)
  run.json(`${base}.oracle.json`, oracleBody)
  run.write(`${base}.out.chat.json`, `${JSON.stringify(bodyPatch.expected, null, 2)}\n`)

  const inputShape = shape(JSON.parse(input))
  const outputShape = shape(bodyPatch.expected)
  const dropped = [
    ...inputShape.keys.filter(key => !outputShape.keys.includes(key) && key !== 'stream'),
    ...Object.keys(inputShape.blocks).filter(type => !['text', 'tool_use', 'tool_result'].includes(type)),
  ].sort()

  run.json(`${base}.meta.json`, {
    source: 'claude-code',
    oracleStatus: outcome.status,
    expectedStatus: outcome.status,
    upstreamCalls: 1,
    deltas: bodyPatch.deltas,
    effects: {},
    effectsSource: 'pipeline',
    dropped,
  })
}

run.finish()
