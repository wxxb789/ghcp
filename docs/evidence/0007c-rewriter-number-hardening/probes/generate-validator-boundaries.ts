// Generates the 143 validator boundary cells (13 inputs x 11 integer fields) and their manifest.
// The oracle is the pinned ghc-proxy reference (`ee0b3d5`): run its zod payload parsers and record
// either the accepted payload or the HTTPError envelope it would send.
//
// Invocation (from any directory with the pinned checkout on NODE_PATH):
//   GHCP_REPO_ROOT=<this repo> NODE_PATH=<dir containing ghc-proxy> bun generate-validator-boundaries.ts
import { createHash } from 'node:crypto'
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { dirname, resolve } from 'node:path'
import { parseAnthropicMessagesPayload } from 'ghc-proxy/src/ingest/validation/anthropic-messages.ts'
import { parseOpenAIChatPayload } from 'ghc-proxy/src/ingest/validation/openai-chat.ts'
import { parseResponsesPayload } from 'ghc-proxy/src/ingest/validation/responses.ts'
import { nonNegativeIntegerSchema } from 'ghc-proxy/src/ingest/validation/shared.ts'
import { HTTPError } from 'ghc-proxy/src/lib/error.ts'

const evidence = 'docs/evidence/0007c-rewriter-number-hardening/probes'
const root = process.env.GHCP_REPO_ROOT
if (!root) throw new Error('Set GHCP_REPO_ROOT to the target checkout.')
const pin = 'ee0b3d5'

const entries: { path: string, sha256: string }[] = []

function writeBytes(path: string, bytes: string) {
  const target = resolve(root!, path)
  if (!existsSync(target) || readFileSync(target, 'utf8') !== bytes) {
    mkdirSync(dirname(target), { recursive: true })
    writeFileSync(target, bytes)
  }

  const sha256 = createHash('sha256').update(bytes).digest('hex')
  entries.push({ path, sha256 })
  console.log(`wrote ${path} sha256=${sha256}`)
}

const write = (path: string, value: unknown) => writeBytes(path, `${JSON.stringify(value)}\n`)

interface Field {
  protocol: 'messages' | 'chat' | 'responses'
  id: string
  withValue: (raw: string) => string
  absent: string
  sources: string[]
}

const messagesBase = '{"model":"m","messages":[{"role":"user","content":"x"}]}'
const chatBase = '{"model":"m","messages":[{"role":"user","content":"x"}]}'
const responsesBase = '{"model":"gpt-4.1","input":"hi"}'
const chatField = (id: string, key: string, line: number): Field => ({
  protocol: 'chat',
  id,
  withValue: raw => `${chatBase.slice(0, -1)},"${key}":${raw}}`,
  absent: chatBase,
  sources: [`src/ingest/validation/openai-chat.ts:${line}`, 'src/ingest/validation/shared.ts:10'],
})
const responsesField = (id: string, key: string, line: number): Field => ({
  protocol: 'responses',
  id,
  withValue: raw => `${responsesBase.slice(0, -1)},"${key}":${raw}}`,
  absent: responsesBase,
  sources: [`src/ingest/validation/responses.ts:${line}`, 'src/ingest/validation/shared.ts:10'],
})

const fields: Field[] = [
  {
    protocol: 'messages',
    id: 'max-tokens',
    withValue: raw => `${messagesBase.slice(0, -1)},"max_tokens":${raw}}`,
    absent: messagesBase,
    sources: ['src/ingest/validation/anthropic-messages.ts:320', 'src/ingest/validation/shared.ts:10'],
  },
  {
    protocol: 'messages',
    id: 'top-k',
    withValue: raw => `${messagesBase.slice(0, -1)},"max_tokens":16,"top_k":${raw}}`,
    absent: `${messagesBase.slice(0, -1)},"max_tokens":16}`,
    sources: ['src/ingest/validation/anthropic-messages.ts:303', 'src/ingest/validation/shared.ts:10'],
  },
  {
    protocol: 'messages',
    id: 'budget-tokens',
    withValue: raw =>
      `${messagesBase.slice(0, -1)},"max_tokens":16,"thinking":{"type":"enabled","budget_tokens":${raw}}}`,
    // Only `thinking.budget_tokens` is missing: max_tokens stays so the body is otherwise valid.
    absent: `${messagesBase.slice(0, -1)},"max_tokens":16,"thinking":{"type":"enabled"}}`,
    sources: ['src/ingest/validation/anthropic-messages.ts:258', 'src/ingest/validation/shared.ts:10'],
  },
  chatField('max-tokens', 'max_tokens', 102),
  chatField('max-completion-tokens', 'max_completion_tokens', 102),
  chatField('n', 'n', 104),
  chatField('seed', 'seed', 111),
  chatField('thinking-budget', 'thinking_budget', 116),
  responsesField('max-output-tokens', 'max_output_tokens', 349),
  responsesField('max-tool-calls', 'max_tool_calls', 350),
  {
    protocol: 'responses',
    id: 'compact-threshold',
    withValue: raw => `${responsesBase.slice(0, -1)},"context_management":[{"type":"compaction","compact_threshold":${raw}}]}`,
    // Only `context_management[0].compact_threshold` is missing.
    absent: `${responsesBase.slice(0, -1)},"context_management":[{"type":"compaction"}]}`,
    sources: ['src/ingest/validation/responses.ts:317', 'src/ingest/validation/shared.ts:10'],
  },
]

const inputs: [id: string, raw: string][] = [
  ['max', '9007199254740991'],
  ['max-plus-one', '9007199254740992'],
  ['neg-max', '-9007199254740991'],
  ['neg-max-minus-one', '-9007199254740992'],
  ['1e300', '1e300'],
  ['neg-1e300', '-1e300'],
  ['zero', '0'],
  ['neg-zero', '-0'],
  ['neg-one', '-1'],
  ['one', '1'],
  ['fraction', '1.5'],
  ['absent', ''],
  ['null', 'null'],
]

const parsers = {
  messages: parseAnthropicMessagesPayload,
  chat: parseOpenAIChatPayload,
  responses: parseResponsesPayload,
}

function oracleOf(protocol: Field['protocol'], text: string): { status: number, body: unknown } {
  const body = JSON.parse(text) as unknown
  try {
    return { status: 200, body: parsers[protocol](body) }
  }
  catch (error) {
    if (error instanceof HTTPError) {
      return { status: error.status, body: error.body }
    }

    throw error
  }
}

const directories = {
  messages: 'tests/Ghcp.CodecTests/Fixtures/AnthropicMessagesProtocol/invalid/boundary',
  chat: 'tests/Ghcp.CodecTests/Fixtures/OpenAiChatProtocol/invalid/boundary',
  responses: 'tests/Ghcp.CodecTests/Fixtures/ValidatorBoundaries/responses',
}

// ghc-proxy does not validate `max_completion_tokens`; ghcp does, and that difference is the declared
// `chat-validation-current-fields` delta. Its expected envelope follows from the pinned schema.
function maxCompletionTokensEnvelope(text: string) {
  const body = JSON.parse(text) as Record<string, unknown>
  const result = nonNegativeIntegerSchema.nullable().optional().safeParse(body.max_completion_tokens)
  if (result.success) {
    return null
  }

  return {
    error: {
      message: 'Invalid request payload',
      type: 'invalid_request_error',
      param: 'openai.chat',
      details: result.error.issues.map(issue => ({
        path: ['max_completion_tokens', ...issue.path],
        message: 'Invalid input',
        code: issue.code,
      })),
    },
  }
}

let cells = 0
for (const item of fields) {
  const directory = directories[item.protocol]
  for (const [inputId, raw] of inputs) {
    const text = raw === '' ? item.absent : item.withValue(raw)
    const name = `${directory}/${item.id}-${inputId}`
    const oracle = oracleOf(item.protocol, text)
    const delta = item.id === 'max-completion-tokens' ? maxCompletionTokensEnvelope(text) : null
    const deltas = delta === null
      ? []
      : [{
          id: 'chat-validation-current-fields',
          patch: [
            { op: 'remove', path: '/model' },
            { op: 'remove', path: '/messages' },
            { op: 'remove', path: '/max_completion_tokens' },
            { op: 'add', path: '/error', value: delta.error },
          ],
        }]

    writeBytes(`${name}.in.json`, `${text}\n`)
    write(`${name}.oracle.json`, oracle.body)
    write(`${name}.error.json`, delta ?? oracle.body)
    write(`${name}.meta.json`, item.protocol === 'responses'
      ? {
          contentType: 'application/json',
          kind: 'validation',
          inputTokens: false,
          applyPatch: true,
          oracleStatus: oracle.status,
          expectedStatus: delta === null ? oracle.status : 400,
          sources: item.sources,
          deltas,
        }
      : {
          contentType: 'application/json',
          kind: 'validation',
          oracleStatus: oracle.status,
          expectedStatus: delta === null ? oracle.status : 400,
          sources: item.sources,
          deltas,
        })
    cells += 1
  }
}

entries.sort((a, b) => a.path < b.path ? -1 : Number(a.path !== b.path))
writeBytes(`${evidence}/generate-validator-boundaries.manifest.json`, `${JSON.stringify(entries)}\n`)
console.log(JSON.stringify({ script: 'generate-validator-boundaries.ts', bun: Bun.version, ghcProxy: pin, cells }))
