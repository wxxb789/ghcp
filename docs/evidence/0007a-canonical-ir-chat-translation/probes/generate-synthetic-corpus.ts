import { codec, oracle } from './oracle-run'
import { chat, chatTokenPatch, format, replacement, serverHarness } from './reference-server'
import { syntheticCases } from './synthetic-cases'

const run = oracle(import.meta.url)
// The parser and its opt-in policy live in the configurable reference checkout.
const { parseAnthropicMessagesPayload } = await import(run.ghcProxy('src/ingest/validation/anthropic-messages.ts'))
const { configStore } = await import(run.ghcProxy('src/state/index.ts'))
const { createServer } = await import(run.ghcProxy('src/server.ts'))
const exchange = await serverHarness(run, () => createServer({ logRequests: false }))

const semanticFields: Record<string, string> = {
  unsupported_service_tier: 'service_tier',
  unsupported_server_tool: 'tools[*]',
  unsupported_tool_addition_definition: 'messages[*].content[*].definition',
  unsupported_output_config_format: 'output_config.format',
}

for (const [name, { body, effects, opts }] of Object.entries(syntheticCases)) {
  const acceptToolReference = opts?.acceptToolReference === true
  const toolReferencePolicy = configStore.isToolReferenceAccepted
  configStore.isToolReferenceAccepted = () => acceptToolReference
  try {
    parseAnthropicMessagesPayload(body)
  } finally {
    configStore.isToolReferenceAccepted = toolReferencePolicy
  }

  const outcome = await exchange(body, { acceptToolReference })
  const dispatch = outcome.dispatches[0]
  const oracleBody = JSON.parse(dispatch?.body ?? outcome.body)
  const upgraded = opts?.legacy
    ? await exchange(Object.assign({}, body, { output_format: undefined, output_config: { format } }))
    : undefined
  const expectedStatus = upgraded?.status ?? outcome.status
  const upstreamCalls = upgraded?.dispatches.length ?? outcome.dispatches.length
  const expectedError = upgraded ? JSON.parse(upgraded.body) : oracleBody
  const semanticField = opts?.error ? semanticFields[opts.error] : undefined
  if (opts?.error && (!semanticField || expectedStatus !== 400 || upstreamCalls !== 0 || expectedError.error?.code !== opts.error))
    throw new Error(`${name}: unexpected rejection ${expectedStatus} ${JSON.stringify(expectedError)}`)
  if ((!opts?.error || opts.legacy) && (outcome.status !== 200 || outcome.dispatches.length !== 1 || dispatch?.path !== chat))
    throw new Error(`${name}: expected exactly one Chat dispatch, got ${outcome.status} ${outcome.body}`)

  const prefix = `${codec}/Corpus/messages/synthetic/${name}`
  const bodyPatch = !opts?.error ? chatTokenPatch(oracleBody) : undefined
  const deltas = upgraded ? [replacement('legacy-upgrade', expectedError)] : bodyPatch?.deltas ?? []
  run.json(`${prefix}.json`, body)
  run.json(`${prefix}.meta.json`, {
    source: 'synthetic', oracleStatus: outcome.status, expectedStatus, upstreamCalls,
    deltas, effects, acceptToolReference, semanticField,
  })
  run.json(`${prefix}.oracle.json`, oracleBody)
  if (bodyPatch) run.json(`${prefix}.out.chat.json`, bodyPatch.expected)
}
run.finish()
