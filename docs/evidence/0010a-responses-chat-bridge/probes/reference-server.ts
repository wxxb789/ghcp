import type { OracleRun } from './oracle-run'
import { mkdirSync, writeFileSync } from 'node:fs'
import { dirname, join } from 'node:path'

export const responses = '/responses'
export const clientRequest = '/responses'
export const jsonType = 'application/json'
export const sseType = 'text/event-stream'

export const mainModel = 'bridge-model'
export const grokModel = 'grok-4.5'
export const lowMediumModel = 'bridge-low-medium'
export const noToolsModel = 'bridge-no-tools'
export const noParallelModel = 'bridge-no-parallel'
export const noStreamModel = 'bridge-no-stream'
export const noVisionModel = 'bridge-no-vision'
export const noStructuredModel = 'bridge-no-structured'
export const noEffortModel = 'bridge-no-effort'
export const responsesOnlyModel = 'bridge-responses-only'
export const messagesOnlyModel = 'bridge-messages-only'
export const imageOnlyModel = 'bridge-image-only'

export interface ModelFixture {
  id: string
  supported_endpoints?: string[]
  capabilities: { supports: Record<string, unknown>, limits: Record<string, unknown> }
}

export function model(
  id: string,
  supported_endpoints: string[],
  supports: Record<string, unknown> = {},
  limits: Record<string, unknown> = {},
): ModelFixture {
  return { id, supported_endpoints, capabilities: { supports, limits } }
}

const fullSupports = {
  tool_calls: true,
  parallel_tool_calls: true,
  streaming: true,
  vision: true,
  structured_outputs: true,
  reasoning_effort: ['low', 'medium', 'high', 'none'],
}

export const catalog: ModelFixture[] = [
  model(mainModel, ['/chat/completions'], fullSupports, { max_output_tokens: 32000 }),
  model(grokModel, ['/chat/completions'], { ...fullSupports, reasoning_effort: ['low', 'medium', 'high'] }, {}),
  model(lowMediumModel, ['/chat/completions'], { ...fullSupports, reasoning_effort: ['low', 'medium'] }, {}),
  model(noToolsModel, ['/chat/completions'], { ...fullSupports, tool_calls: false }, {}),
  model(noParallelModel, ['/chat/completions'], { ...fullSupports, parallel_tool_calls: undefined }, {}),
  model(noStreamModel, ['/chat/completions'], { ...fullSupports, streaming: false }, {}),
  model(noVisionModel, ['/chat/completions'], { ...fullSupports, vision: false }, {}),
  model(noStructuredModel, ['/chat/completions'], { ...fullSupports, structured_outputs: false }, {}),
  model(noEffortModel, ['/chat/completions'], { tool_calls: true, parallel_tool_calls: true, streaming: true, vision: true, structured_outputs: true }, {}),
  model(responsesOnlyModel, ['/responses'], fullSupports, {}),
  model(messagesOnlyModel, ['/v1/messages'], fullSupports, {}),
  model(imageOnlyModel, ['/v1/images/generations'], fullSupports, {}),
]

type OracleApp = { handle(request: Request): Promise<Response> | Response }
type UpstreamBody = Record<string, unknown>

export async function setConfig(run: OracleRun, value: Record<string, unknown>) {
  const { readConfig } = await import(run.ghcProxy('src/lib/config.ts'))
  const path = join(run.scratch, '.local', 'share', 'ghc-proxy', 'config.json')
  mkdirSync(dirname(path), { recursive: true })
  writeFileSync(path, JSON.stringify(value))
  await readConfig()
}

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
    stream?: boolean
  } = {}) {
    modelCache.cacheModels({ data: options.catalog ?? catalog })
    const dispatches: { path: string, body: string, headers: Record<string, string> }[] = []
    Object.assign(process.env, options.env)
    globalThis.fetch = async (input, init) => {
      const request = new Request(input, init)
      if (request.method !== 'POST') throw new Error(`Unplanned ${request.method} fetch`)
      const path = new URL(request.url).pathname
      const raw = await request.text()
      const parsed = JSON.parse(raw)
      dispatches.push({ path, body: raw, headers: readHeaders(request.headers) })
      if (options.upstream) return options.upstream(request, parsed)
      if (path === '/chat/completions') {
        if (parsed.stream === true) {
          const model = parsed.model ?? mainModel
          const sse = `data: ${JSON.stringify({ id: 'chatcmpl-fixture', object: 'chat.completion.chunk', created: 1700000000, model, choices: [{ index: 0, delta: {}, finish_reason: 'stop' }], usage: { prompt_tokens: 1, completion_tokens: 0, total_tokens: 1 } })}\n\ndata: [DONE]\n\n`
          return new Response(sse, { headers: { 'content-type': sseType } })
        }
        const model = parsed.model ?? mainModel
        return Response.json({
          id: 'chatcmpl-fixture', object: 'chat.completion', created: 1700000000, model,
          choices: [{ index: 0, message: { role: 'assistant', content: 'ok' }, finish_reason: 'stop' }],
          usage: { prompt_tokens: 1, completion_tokens: 1, total_tokens: 2 },
        })
      }
      if (path === responses) {
        return Response.json({ id: 'resp-fixture', object: 'response', status: 'completed', model: parsed.model, output: [], usage: { input_tokens: 0, output_tokens: 0 } })
      }
      if (path === '/v1/messages') {
        return Response.json({ id: 'msg-fixture', type: 'message', role: 'assistant', model: parsed.model, content: [], stop_reason: 'end_turn', usage: { input_tokens: 0, output_tokens: 0 } })
      }
      throw new Error(`Unplanned ${path} fetch`)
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

export function readHeaders(headers: Headers): Record<string, string> {
  const names = [
    'x-initiator', 'x-interaction-type', 'x-interaction-id', 'x-agent-task-id',
    'x-parent-agent-id', 'x-client-session-id', 'x-client-machine-id', 'copilot-vision-request',
  ]
  const result: Record<string, string> = {}
  for (const name of names) {
    const value = headers.get(name)
    if (value !== null) result[name] = value
  }
  return result
}
