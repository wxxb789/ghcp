import type { OracleRun } from './oracle-run'

export const messages = '/v1/messages'
export const responses = '/responses'
export const clientRequest = '/v1/messages'
export const jsonType = 'application/json'
export const sseType = 'text/event-stream'
export const fixtureModel = 'mock-responses-only'
export const fixtureEfforts = ['low', 'medium', 'high']
export const baseline = { model: fixtureModel, max_tokens: 32, messages: [{ role: 'user', content: 'hello' }] }

/** One catalog entry the reference server advertises. */
export interface ModelFixture {
  id: string
  supported_endpoints?: string[]
  capabilities: { supports: Record<string, unknown>, limits: Record<string, unknown> }
}

export function model(id: string, supported_endpoints?: string[], supports: Record<string, unknown> = {}): ModelFixture {
  return { id, supported_endpoints, capabilities: { supports, limits: {} } }
}

export const catalog = [model(fixtureModel, [responses], { reasoning_effort: fixtureEfforts })]

type OracleApp = { handle(request: Request): Promise<Response> | Response }
type UpstreamBody = Record<string, unknown>

export async function serverHarness(run: OracleRun, createApp: () => OracleApp) {
  const { authStore, modelCache } = await import(run.ghcProxy('src/state/index.ts'))
  const { default: consola } = await import(run.module('consola'))
  consola.level = -999
  Object.assign(authStore, {
    copilotToken: 'oracle-copilot', copilotTokenExpiresAt: Number.MAX_SAFE_INTEGER,
    copilotTokenLastRefreshAt: Date.now(), copilotTokenLastRefreshSucceeded: true,
    accountType: 'individual', manualApprove: false, rateLimitSeconds: undefined, rateLimitWait: false, upstream: 'github',
  })
  for (const key of Object.keys(process.env))
    if (key.startsWith('MODEL_FALLBACK_CLAUDE_')) delete process.env[key]

  const app = createApp()
  const guard = globalThis.fetch
  return async function exchange(input: object | string, options: {
    catalog?: ModelFixture[]
    headers?: Record<string, string>
    path?: string
    upstream?: (request: Request, body: UpstreamBody) => Response | Promise<Response>
    env?: Record<string, string>
  } = {}) {
    modelCache.cacheModels({ data: options.catalog ?? catalog })
    const dispatches: { path: string, body: string, headers: Headers }[] = []
    Object.assign(process.env, options.env)
    globalThis.fetch = async (input, init) => {
      const request = new Request(input, init)
      if (request.method !== 'POST') throw new Error(`Unplanned ${request.method} fetch`)
      const path = new URL(request.url).pathname
      const body = await request.text()
      const parsed = JSON.parse(body)
      dispatches.push({ path, body, headers: request.headers })
      if (options.upstream) return options.upstream(request, parsed)
      switch (path) {
        case responses:
          return Response.json({ id: 'resp-fixture', object: 'response', status: 'completed', model: parsed.model, output: [], usage: { input_tokens: 0, output_tokens: 0 } })
        default:
          throw new Error(`Unplanned ${path} fetch`)
      }
    }
    try {
      const response = await app.handle(new Request(`http://127.0.0.1${options.path ?? clientRequest}`, {
        method: 'POST', headers: { 'content-type': jsonType, ...options.headers },
        body: typeof input === 'string' ? input : JSON.stringify(input),
      }))
      const body = await response.text()
      return { status: response.status, body, contentType: response.headers.get('content-type'), dispatches }
    } finally {
      globalThis.fetch = guard
      for (const key of Object.keys(options.env ?? {})) delete process.env[key]
    }
  }
}

export interface MatrixRow {
  table: string
  row: string
  outcome: 'Exact' | 'Lossy' | 'Unsupported'
}

export function row(table: string, row: string, outcome: MatrixRow['outcome'] = 'Exact'): MatrixRow {
  return { table, row, outcome }
}

export function replacement(id: string, value: unknown) {
  return { id, patch: [{ op: 'replace', path: '', value }] }
}
