import { plugin } from 'bun'
import { oracle, fixtures, proxyCommit } from './oracle-run'

// The pinned ghc-proxy modules import the app's path aliases and runtime-only dependencies; only the
// pure M365 endpoint/catalog/header functions are driven here, so stub the unrelated runtime imports.
plugin({
  name: 'm365-oracle-stubs',
  setup(build) {
    build.onResolve({ filter: /^zod$/ }, () => ({ path: 'zod', namespace: 'stub' }))
    build.onResolve({ filter: /^consola$/ }, () => ({ path: 'consola', namespace: 'stub' }))
    build.onResolve({ filter: /^~\/lib\/error$/ }, () => ({ path: 'error', namespace: 'stub' }))
    build.onResolve({ filter: /^~\/state\/model-cache$/ }, () => ({ path: 'model-cache', namespace: 'stub' }))
    build.onLoad({ filter: /^zod$/, namespace: 'stub' }, () => ({
      contents: `const chain = () => { const o = {}; for (const m of ['string','trim','url','refine','transform','optional','min','default','object','array','record','passthrough','safeParse','int','positive','nonnegative','max']) o[m] = () => o; return o }; export const z = chain();`,
      loader: 'js',
    }))
    build.onLoad({ filter: /^consola$/, namespace: 'stub' }, () => ({
      contents: 'export default { info(){}, warn(){}, error(){}, debug(){} }',
      loader: 'js',
    }))
    build.onLoad({ filter: /^error$/, namespace: 'stub' }, () => ({
      contents: 'export class HTTPError extends Error { constructor(status, body){ super(body?.error?.message || "error"); this.status = status; this.body = body } }',
      loader: 'js',
    }))
    build.onLoad({ filter: /^model-cache$/, namespace: 'stub' }, () => ({
      contents: 'export const MESSAGES_ENDPOINT = "/v1/messages"; export const RESPONSES_ENDPOINT = "/responses";',
      loader: 'js',
    }))
  },
})

const run = oracle(import.meta.url)
const upstream = await import(run.ghcProxy('src/clients/m365-upstream.ts'))
const endpoints = await import(run.ghcProxy('src/lib/m365-endpoints.ts'))

interface GatewayEntry {
  id?: unknown
  name?: unknown
  publisher?: unknown
  supported_endpoints?: unknown
  capabilities?: {
    limits?: { max_context_window_tokens?: unknown }
    supports?: { reasoning_effort?: unknown }
  }
}

const entry = (
  id: string,
  endpoints: unknown,
  options: { name?: string; publisher?: string; context?: number; efforts?: unknown } = {},
): GatewayEntry => ({
  id,
  ...(options.name === undefined ? {} : { name: options.name }),
  ...(options.publisher === undefined ? {} : { publisher: options.publisher }),
  supported_endpoints: endpoints,
  ...(options.context === undefined && options.efforts === undefined
    ? {}
    : {
        capabilities: {
          ...(options.context === undefined ? {} : { limits: { max_context_window_tokens: options.context } }),
          ...(options.efforts === undefined ? {} : { supports: { reasoning_effort: options.efforts } }),
        },
      }),
})

const liveEntries: GatewayEntry[] = [
  entry('claude-opus-5.5', ['/v1/messages'], { name: 'Claude Opus 5.5', publisher: 'Anthropic', context: 1000000, efforts: ['low', 'medium', 'high'] }),
  entry('claude-opus-5', ['/v1/messages', '/chat/completions'], { name: 'Claude Opus 5', publisher: 'Anthropic' }),
  entry('claude-sonnet-5.5', ['/v1/messages'], { name: 'Claude Sonnet 5.5', publisher: 'Anthropic', context: 1000000 }),
  entry('claude-sonnet-5', ['/v1/messages'], { name: 'Claude Sonnet 5', publisher: 'Anthropic' }),
  entry('claude-haiku-5.5', ['/v1/messages'], { name: 'Claude Haiku 5.5', publisher: 'Anthropic', context: 1000000 }),
  entry('gpt-5.2', ['/responses'], { name: 'GPT-5.2', publisher: 'OpenAI', efforts: ['low', 'high'] }),
  entry('gpt-5.1', ['/responses', '/chat/completions'], { name: 'GPT-5.1', publisher: 'OpenAI' }),
  entry('gpt-5', ['/responses'], { name: 'GPT-5', publisher: 'OpenAI', context: 272000 }),
  entry('gpt-4.1', ['/responses'], { name: 'GPT-4.1', publisher: 'OpenAI' }),
  entry('gpt-4.1-mini', ['/responses', '/chat/completions'], { name: 'GPT-4.1 mini', publisher: 'OpenAI' }),
]

const catalogCases: { name: string; input: unknown; expectedJson?: string; expectedError?: string }[] = []
const addCase = (name: string, input: unknown) => {
  try {
    const normalized = upstream.normalizeM365Catalog(input)
    catalogCases.push({ name, input, expectedJson: JSON.stringify(project(normalized.data)) })
  } catch (error) {
    catalogCases.push({ name, input, expectedError: (error as Error).message })
  }
}

function project(models: any[]): unknown[] {
  return models.map(model => {
    const limits = model.capabilities?.limits ?? {}
    const supports = model.capabilities?.supports ?? {}
    const projectedLimits: Record<string, unknown> = {}
    if ('max_output_tokens' in limits) projectedLimits.max_output_tokens = limits.max_output_tokens
    if ('max_context_window_tokens' in limits) {
      projectedLimits.max_context_window_tokens = limits.max_context_window_tokens
      projectedLimits.max_prompt_tokens = limits.max_prompt_tokens
    }
    const projectedSupports: Record<string, unknown> = {
      tool_calls: supports.tool_calls,
      parallel_tool_calls: supports.parallel_tool_calls,
      streaming: supports.streaming,
    }
    if (Array.isArray(supports.reasoning_effort) && supports.reasoning_effort.length > 0) {
      projectedSupports.reasoning_effort = supports.reasoning_effort
    }
    return {
      id: model.id,
      name: model.name,
      vendor: model.vendor,
      version: model.version,
      preview: model.preview,
      model_picker_enabled: model.model_picker_enabled,
      supported_endpoints: model.supported_endpoints,
      family: model.capabilities?.family,
      tokenizer: model.capabilities?.tokenizer,
      limits: projectedLimits,
      supports: projectedSupports,
    }
  })
}

addCase('live-shaped-10', { data: liveEntries })
addCase('drop-chat-completions-only', {
  data: [
    entry('chat-only', ['/chat/completions']),
    entry('kept', ['/v1/messages']),
    entry('chat-and-responses', ['/chat/completions', '/responses']),
  ],
})
addCase('drop-missing-and-malformed', {
  data: [
    { id: '', supported_endpoints: ['/v1/messages'] },
    { id: 'no-endpoints', supported_endpoints: [] },
    { id: 'non-array', supported_endpoints: '/v1/messages' },
    entry('mixed-endpoints', ['/chat/completions', 42, '/responses']),
  ],
})
addCase('defaults-publisher-name-version', {
  data: [entry('gpt-4.1-2025', ['/responses'])],
})
addCase('limits-and-reasoning', {
  data: [
    entry('claude-mixed', ['/v1/messages', '/responses'], { context: 546000, efforts: ['low', 7, 'high'] }),
  ],
})
addCase('empty-catalog-throws', { data: [] })
addCase('only-chat-throws', { data: [entry('chat-only', ['/chat/completions'])] })

const headers = upstream.m365Headers('TOKEN') as Record<string, string>
const sanitizedHeaders: Record<string, string> = {}
for (const [name, value] of Object.entries(headers)) {
  sanitizedHeaders[name] = name === 'Authorization'
    ? 'Bearer <token>'
    : /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value)
      ? '<uuid>'
      : value
}

const knownIds: string[] = upstream.M365_MODELS.data.map((model: any) => model.id)
const familyIds = [
  'claude-opus-4.5',
  'claude-opus-2025',
  'claude-sonnet-4.5',
  'claude-haiku-4.5',
  'gpt-4.1',
  'gemini-2.5',
]
const familyFallbacks = familyIds.map(id => ({
  id,
  mapped: upstream.m365FallbackFor(id, knownIds) ?? null,
}))

const scopeSurfaces = [
  {
    surface: 'S1',
    coverage: [
      'M365ConfigurationTests.InvalidEndpointFailsNamingTheKey',
      'M365ConfigurationTests.DefaultEndpointIsLoki',
      'M365ConfigurationTests.BuiltInsAreTheThreeMicrosoftGateways',
      'M365ConfigurationTests.ServedEndpointListDeduplicatesBuiltInsSavedAndSelected',
    ],
  },
  {
    surface: 'S2',
    coverage: ['M365CatalogTests', 'M365TargetTrafficTests'],
  },
  {
    surface: 'S3',
    coverage: ['M365CatalogTests', 'M365ModelResolutionTests'],
  },
  {
    surface: 'S4',
    coverage: ['M365HeaderTests', 'M365TargetTrafficTests'],
  },
  {
    surface: 'S5',
    coverage: ['M365TargetCredentialAdapterTests', 'M365TargetTrafficTests'],
  },
  {
    surface: 'S6',
    coverage: ['M365TargetTrafficTests'],
  },
  {
    surface: 'S7',
    coverage: ['M365TargetGateTests', 'M365TargetGateRouteTests'],
  },
  {
    surface: 'S8',
    coverage: [
      'M365TargetStartTests',
      'Goal 0019b m365 routing gate and bind',
      'Goal 0019b m365 config validation',
    ],
  },
  {
    surface: 'S10',
    coverage: [
      'M365TargetThresholdsTests',
      'M365TargetMutationPlanTests',
      'M365TargetProvenanceTests',
      'M365TargetMatrixCoverageTests',
    ],
  },
]

const oracleData = {
  ghcProxyCommit: proxyCommit,
  endpoints: {
    default: endpoints.M365_DEFAULT_ENDPOINT,
    builtIns: [...endpoints.M365_BUILTIN_ENDPOINTS],
  },
  headers: {
    template: sanitizedHeaders,
    excludedCopilotHeaders: [
      'editor-version',
      'editor-plugin-version',
      'user-agent',
      'copilot-integration-id',
      'x-github-api-version',
      'openai-intent',
      'x-vscode-user-agent-library-version',
      'x-request-id',
    ],
  },
  catalogCases,
  staticFallback: {
    expectedJson: JSON.stringify(project(upstream.M365_MODELS.data)),
  },
  familyFallbacks,
}

run.json(`${fixtures}/m365-oracle.json`, oracleData)
run.json(`${fixtures}/scope-coverage.json`, {
  goal: '0019b-m365-target',
  surfaces: scopeSurfaces,
})
const oracleFile = run.files.find(file => file.path === `${fixtures}/m365-oracle.json`)
const coverageFile = run.files.find(file => file.path === `${fixtures}/scope-coverage.json`)
if (!oracleFile || !coverageFile) throw new Error('M365 oracle fixtures were not written')
run.json(`${fixtures}/manifest.json`, {
  ghcProxyCommit: proxyCommit,
  ghcProxyClean: true,
  files: [oracleFile, coverageFile],
})
run.finish()
