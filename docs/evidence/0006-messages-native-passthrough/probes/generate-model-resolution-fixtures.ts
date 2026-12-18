import fs from 'node:fs'
import path from 'node:path'
import { modelCache } from 'file:///Q:/repos/ghc-proxy/src/state/model-cache.ts'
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

const rows = []
for (const catalogName of ['A', 'B']) {
  const catalog = catalogs[catalogName]
  for (const id of ids) {
    const ghcp = ghcpResolve(id, catalog, {})
    rows.push({
      catalog: catalogName,
      env: {},
      id,
      resolved: oracleResolve(id, catalog, {}),
      ghcpRoute: routeFor(ghcp),
    })
  }
}
{
  const env = { MODEL_FALLBACK_CLAUDE_HAIKU: 'custom-haiku-1' }
  const catalog = catalogA
  const id = 'claude-haiku-4-5-20251001'
  rows.push({
    catalog: 'A',
    env,
    id,
    resolved: oracleResolve(id, catalog, env),
    ghcpRoute: routeFor(ghcpResolve(id, catalog, env)),
  })
}
{
  const env = {}
  const catalog = catalogC
  const id = 'claude-opus-4-1'
  rows.push({
    catalog: 'C',
    env,
    id,
    resolved: oracleResolve(id, catalog, env),
    ghcpRoute: routeFor(ghcpResolve(id, catalog, env)),
  })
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
for (const row of rows) console.log(row.catalog, row.id, '->', row.resolved, row.ghcpRoute)
