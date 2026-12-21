import { codec, host, oracle } from './oracle-run'
import { baseline, chat, format, jsonType, messages, model, replacement, responses, serverHarness } from './reference-server'

const run = oracle(import.meta.url)
// Select the runtime checkout after oracle() has confirmed provenance and stubbed fetch.
const { createServer } = await import(run.ghcProxy('src/server.ts'))
const exchange = await serverHarness(run, () => createServer({ logRequests: false }))
const pendingBody = { type: 'error', error: { message: 'Messages for this model are not supported until the Responses path exists (Goal 0009).', type: 'invalid_request_error', param: 'model' } }
const pending = replacement('messages-responses-pending', pendingBody)
const pendingModel = 'mock-responses-only'
const catalog = [
  model('fixture-native', [messages, responses, chat], { structured_outputs: true }),
  model('fixture-native-only', [messages], { structured_outputs: true }),
  model('fixture-native-unstructured', [messages, chat]),
  model(pendingModel, [responses]), model('mock-chat-responses', [chat, responses]),
  model('fixture-chat', [chat]), model('fixture-chat-without-endpoints'), model('fixture-empty-endpoints', []),
  model('fixture-image', ['/v1/images/generations']), model('fixture-image-edit', ['/v1/images/edits']),
  model('fixture-chat-image', [chat, '/v1/images/generations']),
  model('claude-opus-4.7', [messages, responses], { structured_outputs: true }),
  model('claude-haiku-4.5', [messages], { structured_outputs: true }),
  model('claude-opus-5.5', [chat, responses]), model('claude-sonnet-5.5', [messages, chat]),
]
const directory = `${codec}/WireSelection`
const commonCases: [string, string, object?][] = [
  ['native-first', 'fixture-native'], ['native-only', 'fixture-native-only'],
  ['native-bare-format', 'fixture-native', format], ['native-named-format', 'fixture-native', { ...format, name: 'fixture' }],
  ['native-strict-falls-through', 'fixture-native', { ...format, strict: false }],
  ['native-description-falls-through', 'fixture-native', { ...format, description: 'fixture' }],
  ['native-only-strict-format-400', 'fixture-native-only', { ...format, strict: true }],
  ['native-unstructured-format-400', 'fixture-native-unstructured', format],
  ['responses-only', pendingModel], ['chat-and-responses', 'mock-chat-responses'],
  ['responses-with-format', pendingModel, format], ['normalized-responses-model', 'claude-opus-5-5'],
  ['chat-only', 'fixture-chat'], ['unknown-id', 'missing-fixture'], ['no-endpoints-member', 'fixture-chat-without-endpoints'],
  ['empty-endpoints', 'fixture-empty-endpoints'], ['image-only', 'fixture-image'], ['image-edit-only', 'fixture-image-edit'],
  ['chat-and-image', 'fixture-chat-image'], ['output-format-blocking-quirk', 'claude-opus-4.7', format],
  ['output-config-removal-quirk', 'claude-haiku-4.5', format], ['family-with-response-default', 'claude-opus-4-1'],
  ['family-with-native-default', 'claude-sonnet-4-5-20250929'], ['family-with-absent-default', 'claude-haiku-4-5-20251001'],
]
const messageRows = []
for (const [name, id, outputFormat] of commonCases) {
  const input = { ...baseline, model: id, ...(outputFormat ? { output_config: { format: outputFormat } } : {}) }
  const rowCatalog = name === 'family-with-absent-default' ? catalog.filter(entry => entry.id !== 'claude-haiku-4.5') : catalog
  const outcome = await exchange(input, { catalog: rowCatalog })
  const dispatch = outcome.dispatches[0]
  const ghcProxyPath = dispatch?.path ?? null
  const ghcProxyModel = dispatch ? JSON.parse(dispatch.body).model : null
  const deltas = ghcProxyPath === responses ? [pending]
    : name === 'family-with-native-default' ? [{ id: 'messages-family-native', patch: [] }] : []
  messageRows.push({ name, protocol: 'messages', catalog: rowCatalog, input, oracleStatus: outcome.status, ghcProxyPath, ghcProxyModel,
    oracleBody: JSON.parse(outcome.body), deltas, expectedStatus: ghcProxyPath === responses ? 400 : outcome.status })

  if (name === 'responses-only') {
    const base = `${host}/ErrorDialect/messages-responses-pending`
    const upstream = { id: 'resp-fixture', object: 'response', status: 'completed', model: pendingModel, output: [], usage: { input_tokens: 0, output_tokens: 0 } }
    run.json(`${base}.request.json`, { method: 'POST', path: '/v1/messages', headers: { 'content-type': jsonType }, body: JSON.stringify(input) })
    run.json(`${base}.upstream.json`, { mode: 'response', status: 200, contentType: jsonType, headers: {}, body: JSON.stringify(upstream) })
    run.json(`${base}.oracle.json`, { status: outcome.status, contentType: jsonType, headers: {}, body: outcome.body, deltas: [] })
    run.json(`${base}.expected.json`, { status: 400, contentType: jsonType, headers: {}, body: JSON.stringify(pendingBody), deltas: [pending] })
  }
}
run.json(`${directory}/messages.oracle.json`, messageRows)

const chatRows = []
for (const [name, id] of [['chat-client-chat-model', 'fixture-chat'], ['chat-client-unknown-model', 'missing-fixture']]) {
  const input = { ...baseline, model: id }
  const outcome = await exchange(input, { catalog, path: '/v1/chat/completions' })
  const dispatch = outcome.dispatches[0]
  chatRows.push({ name, protocol: 'chat', catalog, input, oracleStatus: outcome.status, ghcProxyPath: dispatch?.path ?? null,
    ghcProxyModel: dispatch ? JSON.parse(dispatch.body).model : null, oracleBody: JSON.parse(outcome.body), deltas: [], expectedStatus: outcome.status })
}
run.json(`${directory}/chat.oracle.json`, chatRows)

const catalogs = {
  A: [model('claude-opus-5.5', [messages, chat]), model('claude-sonnet-5.5', [messages, chat]), model('claude-haiku-5.5', [messages, chat]), model('claude-haiku-4.5', [messages, chat]), model('gpt-4.1', [chat])],
  B: [model('claude-opus-5.5', [messages, chat]), model('claude-sonnet-5', [chat]), model('claude-haiku-4.5', [messages, chat])],
  C: [model('claude-haiku-4.5', [messages, chat])],
  D: [model('claude-opus-5.5', [responses, chat])],
}
const ids = [
  'claude-opus-4-1-20250805', 'claude-opus-5-5-20261101', 'claude-sonnet-4-5-20250929', 'claude-sonnet-5-5-20261101',
  'claude-haiku-4-5-20251001', 'claude-haiku-5-5-20261101', 'claude-opus-4-1', 'claude-opus-4.1', 'claude-opus-',
  'claude-opus-5-5', 'claude-haiku-4-5', 'claude-3-5-haiku-20241022', 'claude-3-7-sonnet-20250219',
  'Claude-Opus-4-1', 'claude-opus', 'claude-x', 'gpt-4-1',
]
const rows = []
async function familyRow(name: keyof typeof catalogs, id: string, env: Record<string, string> = {}) {
  const outcome = await exchange({ ...baseline, model: id }, { catalog: catalogs[name], env })
  const dispatch = outcome.dispatches[0]
  if (!dispatch) throw new Error(`Family ${name} ${id} made no upstream call: ${outcome.body}`)
  const resolved = JSON.parse(dispatch.body).model
  const fallback = catalogs[name].find(candidate => candidate.id === resolved)
  const deltas = dispatch.path === chat && fallback?.supported_endpoints?.includes(messages) ? ['messages-family-native'] : []
  return { catalog: name, env, id, resolved, ghcProxyPath: dispatch.path, ghcProxyModel: resolved, deltas }
}
for (const key of ['A', 'B'] as const)
  for (const id of ids) rows.push(await familyRow(key, id))
rows.push(await familyRow('A', 'claude-haiku-4-5-20251001', { MODEL_FALLBACK_CLAUDE_HAIKU: 'custom-haiku-1' }))
rows.push(await familyRow('C', 'claude-opus-4-1'))
rows.push(await familyRow('D', 'claude-opus-4-1'))
run.json(`${codec}/ModelResolution/claude-family.oracle.json`, { catalogs, rows })
run.finish()
