import type { OracleRun } from './oracle-run'

export const chat = '/chat/completions'
export const messages = '/v1/messages'
export const responses = '/responses'
export const clientRequest = '/v1/messages'
export const finiteReply = { id: 'chatcmpl-fixture', model: 'fixture-upstream', choices: [{ index: 0, message: { role: 'assistant', content: 'ok' }, finish_reason: 'stop' }] }
export const fixtureModel = 'claude-sonnet-5'
export const baseline = { model: fixtureModel, max_tokens: 32, messages: [{ role: 'user', content: 'hello' }] }
export const format = { type: 'json_schema', schema: { type: 'object' } }
export const jsonType = 'application/json'
export const sseType = 'text/event-stream'

export function model(id: string, supported_endpoints?: string[], supports: Record<string, unknown> = {}) {
  return { id, supported_endpoints, capabilities: { supports, limits: {} } }
}

type OracleApp = { handle(request: Request): Promise<Response> | Response }
type UpstreamBody = { model?: unknown, max_tokens?: number } & Record<string, unknown>

export async function serverHarness(run: OracleRun, createApp: () => OracleApp) {
  // Use runtime paths only for modules in the selected read-only reference, after oracle() has isolated process state.
  const { authStore, modelCache, configStore } = await import(run.ghcProxy('src/state/index.ts'))
  const { default: consola } = await import(run.module('consola'))
  consola.level = -999
  Object.assign(authStore, {
    copilotToken: 'oracle-copilot', copilotTokenExpiresAt: Number.MAX_SAFE_INTEGER,
    copilotTokenLastRefreshAt: Date.now(), copilotTokenLastRefreshSucceeded: true,
    accountType: 'individual', manualApprove: false, rateLimitSeconds: undefined, rateLimitWait: false, upstream: 'github',
  })
  for (const key of Object.keys(process.env))
    if (key.startsWith('MODEL_FALLBACK_CLAUDE_')) delete process.env[key]

  const defaultCatalog = [model(fixtureModel, [chat]), model('gpt-4.1', [chat])]
  const app = createApp()
  const guard = globalThis.fetch
  return async function exchange(input: object | string, options: {
    catalog?: typeof defaultCatalog,
    headers?: Record<string, string>,
    path?: string,
    upstream?: (request: Request, body: UpstreamBody) => Response | Promise<Response>,
    acceptToolReference?: boolean,
    env?: Record<string, string>,
  } = {}) {
    modelCache.cacheModels({ data: options.catalog ?? defaultCatalog })
    const acceptToolReference = configStore.isToolReferenceAccepted
    configStore.isToolReferenceAccepted = () => options.acceptToolReference === true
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
        case chat:
          return Response.json(finiteReply)
        case responses:
          return Response.json({ id: 'resp-fixture', object: 'response', status: 'completed', model: parsed.model, output: [], usage: { input_tokens: 0, output_tokens: 0 } })
        case messages:
          return Response.json({ id: 'msg-fixture', type: 'message', role: 'assistant', model: parsed.model, content: [], stop_reason: 'end_turn', stop_sequence: null, usage: { input_tokens: 0, output_tokens: 0 } })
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
      configStore.isToolReferenceAccepted = acceptToolReference
      for (const key of Object.keys(options.env ?? {})) delete process.env[key]
    }
  }
}

export const requestTable = 'Anthropic Request -> OpenAI Request'
export const responseTable = 'OpenAI Response -> Anthropic Response'
export const streamTable = 'OpenAI Stream -> Anthropic Stream'

export interface MatrixRow {
  table: string
  row: string
  outcome: 'Exact' | 'Lossy' | 'Unsupported'
}

export function row(table: string, row: string, outcome: MatrixRow['outcome'] = 'Exact'): MatrixRow {
  return { table, row, outcome }
}

export function chatTokenPatch(oracle: UpstreamBody) {
  const { max_tokens, ...rest } = oracle
  if (max_tokens === undefined) return { expected: oracle, deltas: [] }
  return {
    expected: { ...rest, max_completion_tokens: max_tokens },
    deltas: [{ id: 'chat-token-field', patch: [
      { op: 'remove', path: '/max_tokens' }, { op: 'add', path: '/max_completion_tokens', value: max_tokens },
    ] }],
  }
}

export function replacement(id: string, value: unknown) {
  return { id, patch: [{ op: 'replace', path: '', value }] }
}
