import fs from 'node:fs'
import path from 'node:path'
import { createServer } from 'file:///Q:/repos/ghc-proxy/src/server.ts'
import { authStore, modelCache } from 'file:///Q:/repos/ghc-proxy/src/state/index.ts'
import { rewriteModel } from 'file:///Q:/repos/ghc-proxy/src/transform/model-rewrite.ts'
import { getModelFallbackConfig, resolveModel } from 'file:///Q:/repos/ghc-proxy/src/lib/model-resolver.ts'

const catalogA = [
  { id: 'claude-opus-5.5', supported_endpoints: ['/v1/messages', '/chat/completions'] },
  { id: 'claude-sonnet-5.5', supported_endpoints: ['/v1/messages', '/chat/completions'] },
  { id: 'claude-haiku-5.5', supported_endpoints: ['/v1/messages', '/chat/completions'] },
  { id: 'claude-haiku-4.5', supported_endpoints: ['/v1/messages', '/chat/completions'] },
  { id: 'gpt-4.1', supported_endpoints: ['/chat/completions'] },
]
const catalogB = [
  { id: 'claude-opus-5.5', supported_endpoints: ['/v1/messages', '/chat/completions'] },
  { id: 'claude-sonnet-5', supported_endpoints: ['/chat/completions'] },
  { id: 'claude-haiku-4.5', supported_endpoints: ['/v1/messages', '/chat/completions'] },
]
const catalogC = [
  { id: 'claude-haiku-4.5', supported_endpoints: ['/v1/messages', '/chat/completions'] },
]
const catalogs = { A: catalogA, B: catalogB, C: catalogC }

const ids = [
  'claude-opus-4-1-20250805',
  'claude-opus-5-5-20261101',
  'claude-sonnet-4-5-20250929',
  'claude-sonnet-5-5-20261101',
  'claude-haiku-4-5-20251001',
  'claude-haiku-5-5-20261101',
  'claude-opus-4-1',
  'claude-opus-4.1',
  'claude-opus-',
  'claude-opus-5-5',
  'claude-haiku-4-5',
  'claude-3-5-haiku-20241022',
  'claude-3-7-sonnet-20250219',
  'Claude-Opus-4-1',
  'claude-opus',
  'claude-x',
  'gpt-4-1',
]

function fallbackConfig(knownIds) {
  const resolveFamily = (family) => {
    const configured = process.env['MODEL_FALLBACK_CLAUDE_' + family.toUpperCase()]
    if (configured) return configured
    const current = { opus: 'claude-opus-5.5', sonnet: 'claude-sonnet-5.5', haiku: 'claude-haiku-5.5' }[family]
    const legacy = { sonnet: 'claude-sonnet-5', haiku: 'claude-haiku-4.5' }[family]
    return legacy && knownIds && !knownIds.has(current) && knownIds.has(legacy) ? legacy : current
  }
  return { claudeOpus: resolveFamily('opus'), claudeSonnet: resolveFamily('sonnet'), claudeHaiku: resolveFamily('haiku') }
}

function ghcpResolve(id, catalog, env) {
  const byId = new Map(catalog.map((m) => [m.id, m]))
  if (byId.has(id)) return { resolved: id, model: byId.get(id) }
  const normalizedId = id.replaceAll('.', '-')
  for (const m of catalog) {
    if (m.id.replaceAll('.', '-') === normalizedId) return { resolved: m.id, model: m }
  }
  let family = null
  if (id.startsWith('claude-opus-')) family = 'opus'
  else if (id.startsWith('claude-sonnet-')) family = 'sonnet'
  else if (id.startsWith('claude-haiku-')) family = 'haiku'
  if (family) {
    const saved = { ...process.env }
    for (const key of Object.keys(process.env)) if (key.startsWith('MODEL_FALLBACK_CLAUDE_')) delete process.env[key]
    if (env) Object.assign(process.env, env)
    const known = new Set(byId.keys())
    const cfg = fallbackConfig(known)
    process.env = saved
    const mapped = { opus: cfg.claudeOpus, sonnet: cfg.claudeSonnet, haiku: cfg.claudeHaiku }[family]
    return { resolved: mapped, model: byId.get(mapped) }
  }
  return { resolved: id, model: null }
}

function oracleResolve(id, catalog, env) {
  const saved = { ...process.env }
  for (const key of Object.keys(process.env)) if (key.startsWith('MODEL_FALLBACK_CLAUDE_')) delete process.env[key]
  if (env) Object.assign(process.env, env)
  modelCache.cacheModels({ data: catalog })
  const rewritten = rewriteModel(id)
  let resolvedModel = rewritten.model
  if (!modelCache.findById(resolvedModel)) {
    const known = modelCache.getModelIdSet()
    const cfg = getModelFallbackConfig(known)
    resolvedModel = resolveModel(resolvedModel, known, cfg)
  }
  process.env = saved
  return resolvedModel
}

function routeFor(ghcp) {
  if (!ghcp.model) return 'pending-400'
  return ghcp.model.supported_endpoints.includes('/v1/messages') ? 'native' : 'pending-400'
}

function routeDeltas(ghcProxyPath, ghcpRoute) {
  if (ghcProxyPath !== '/chat/completions') return []
  return [ghcpRoute === 'native' ? 'messages-family-native' : 'messages-non-native-pending']
}

authStore.copilotToken = 'fixture-copilot-token'
authStore.copilotTokenExpiresAt = Date.now() + 60 * 60 * 1000
authStore.copilotTokenLastRefreshAt = Date.now()
authStore.copilotTokenLastRefreshSucceeded = true
authStore.accountType = 'individual'
authStore.manualApprove = false
authStore.rateLimitSeconds = undefined
authStore.rateLimitWait = false
authStore.upstream = 'github'

const realFetch = globalThis.fetch

async function ghcProxyRoute(id, catalog, env) {
  const saved = { ...process.env }
  for (const key of Object.keys(process.env)) if (key.startsWith('MODEL_FALLBACK_CLAUDE_')) delete process.env[key]
  if (env) Object.assign(process.env, env)
  modelCache.cacheModels({
    data: catalog.map((model) => ({ ...model, capabilities: { limits: {} } })),
  })
  const captured = { path: null, model: null }
  globalThis.fetch = async (input, init) => {
    const request = new Request(input, init)
    const requestPath = new URL(request.url).pathname
    if (captured.path === null) {
      captured.path = requestPath
    }
    if (request.method !== 'GET') {
      try {
        const text = await request.text()
        if (text) {
          captured.model = JSON.parse(text).model ?? null
        }
      } catch {
        captured.model = null
      }
    }
    const body = requestPath === '/v1/messages'
      ? JSON.stringify({
          id: 'msg_fixture',
          type: 'message',
          role: 'assistant',
          model: id,
          content: [],
          stop_reason: 'end_turn',
          stop_sequence: null,
          usage: { input_tokens: 0, output_tokens: 0 },
        })
      : JSON.stringify({
          id: 'chatcmpl_fixture',
          object: 'chat.completion',
          created: 1,
          model: id,
          choices: [{ index: 0, finish_reason: 'stop', message: { role: 'assistant', content: 'ok' } }],
        })
    return new Response(body, {
      status: 200,
      headers: { 'content-type': 'application/json' },
    })
  }
  try {
    const app = createServer({ logRequests: false })
    const request = new Request('http://localhost/v1/messages', {
      method: 'POST',
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify({
        model: id,
        max_tokens: 64,
        messages: [{ role: 'user', content: 'hi' }],
      }),
    })
    const response = await app.handle(request)
    const responseBody = await response.text()
    if (captured.path === null) {
      throw new Error(`ghc-proxy made no upstream request for ${id} (status ${response.status} ${responseBody})`)
    }
    return captured
  } finally {
    globalThis.fetch = realFetch
    process.env = saved
  }
}

async function makeRow(catalogName, id, env) {
  const catalog = catalogs[catalogName]
  const resolved = oracleResolve(id, catalog, env)
  const ghcpRoute = routeFor(ghcpResolve(id, catalog, env))
  const proxy = await ghcProxyRoute(id, catalog, env)
  return {
    catalog: catalogName,
    env,
    id,
    resolved,
    ghcpRoute,
    ghcProxyPath: proxy.path,
    ghcProxyModel: proxy.model,
    deltas: routeDeltas(proxy.path, ghcpRoute),
  }
}

const rows = []
for (const catalogName of ['A', 'B']) {
  const catalog = catalogs[catalogName]
  for (const id of ids) {
    rows.push(await makeRow(catalogName, id, {}))
  }
}
{
  const env = { MODEL_FALLBACK_CLAUDE_HAIKU: 'custom-haiku-1' }
  rows.push(await makeRow('A', 'claude-haiku-4-5-20251001', env))
}
{
  rows.push(await makeRow('C', 'claude-opus-4-1', {}))
}

const dir = 'Q:/repos/ghcp-wt/g0006/tests/Ghcp.CodecTests/Fixtures/ModelResolution'
fs.mkdirSync(dir, { recursive: true })
const payload = {
  catalogs: {
    A: catalogA,
    B: catalogB,
    C: catalogC,
  },
  rows,
}
fs.writeFileSync(path.join(dir, 'claude-family.oracle.json'), JSON.stringify(payload, null, 2) + '\n')
console.log('wrote', rows.length)
for (const row of rows) {
  console.log(
    row.catalog,
    row.id,
    '->',
    row.resolved,
    row.ghcpRoute,
    row.ghcProxyPath,
    row.ghcProxyModel,
    row.deltas.join(','),
  )
}
