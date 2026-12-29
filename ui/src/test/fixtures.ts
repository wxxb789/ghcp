// Contract-typed response factories. Every factory returns a complete payload;
// pass overrides for the fields a test cares about.
import type {
  BehaviorResponse,
  DashboardAccountAuthenticationResponse,
  DashboardAccountsResponse,
  DashboardEnvelope,
  DashboardM365ProbeResponse,
  DashboardM365Response,
  DashboardM365SignInResponse,
  DashboardModelsResponse,
  DashboardOverviewResponse,
  DashboardQuota,
  MetadataRefreshResponse,
  ObservedRequest,
  RequestsResponse,
} from '@contract'
import type { RouteHandler } from './fake-fetch.ts'
import { faults } from '../lib/store.svelte.ts'

const envelope: DashboardEnvelope = { schemaVersion: 1, generatedAt: '2026-11-05T14:02:11.000Z' }

export function quota(overrides: Partial<DashboardQuota> = {}): DashboardQuota {
  return {
    status: 'ok',
    fetchedAt: '2026-11-05T14:01:00.000Z',
    plan: 'individual',
    resetDate: '2026-12-01',
    premiumInteractions: { entitlement: 1000, remaining: 812, percentRemaining: 81.2, unlimited: false, overagePermitted: true },
    chat: { entitlement: 0, remaining: 0, percentRemaining: 100, unlimited: true, overagePermitted: false },
    completions: { entitlement: 0, remaining: 0, percentRemaining: 100, unlimited: true, overagePermitted: false },
    ...overrides,
  }
}

type OverviewOverrides = Partial<Omit<DashboardOverviewResponse, 'activity' | 'auth'>> & {
  activity?: Partial<DashboardOverviewResponse['activity']>
  queue?: Partial<DashboardOverviewResponse['activity']['upstreamQueue']>
  auth?: Partial<DashboardOverviewResponse['auth']>
}

export function overview(overrides: OverviewOverrides = {}): DashboardOverviewResponse {
  const { activity, queue, auth, ...rest } = overrides
  return {
    ...envelope,
    status: 'ok',
    version: '0.11.4',
    startedAt: '2026-11-05T10:50:04.000Z',
    uptimeMs: 11_527_000,
    auth: {
      upstream: 'github',
      github: { status: 'ok', login: 'octocat', lastValidatedAt: '2026-11-05T14:01:22.000Z', accountType: 'individual' },
      copilot: { status: 'ok', modelsLoaded: true, expiresAt: '2026-11-05T14:30:00.000Z', lastRefreshAt: '2026-11-05T14:01:55.000Z', lastRefreshSucceeded: true },
      accounts: { currentAccount: 'work', defaultAccount: 'personal', totalAccounts: 2 },
      ...auth,
    },
    quota: quota(),
    activity: {
      activeRequests: 0,
      recentRequests: 0,
      started: 0,
      completed: 0,
      failed: 0,
      aborted: 0,
      ...activity,
      upstreamQueue: { active: 0, concurrency: 4, pending: 0, maxPending: 64, accountCooldown: false, modelCooldowns: 0, ...queue },
    },
    ...rest,
  }
}

export function account(overrides: Partial<DashboardAccountsResponse['accounts'][number]> = {}): DashboardAccountsResponse['accounts'][number] {
  return {
    name: 'personal',
    hostname: 'personal.localhost',
    isDefault: false,
    upstream: 'github',
    tenant: 'github.com',
    github: { status: 'ok', login: 'octocat', lastValidatedAt: '2026-11-05T14:00:00.000Z', accountType: 'individual' },
    copilot: { status: 'ok', modelsLoaded: true, lastRefreshAt: '2026-11-05T14:02:00.000Z', lastRefreshSucceeded: true },
    quota: quota(),
    ...overrides,
  }
}

/** Routing mode: `personal` (default) and `work` (GHE). */
export function accountsRouting(overrides: Partial<DashboardAccountsResponse> = {}): DashboardAccountsResponse {
  return {
    ...envelope,
    baseHostname: 'localhost',
    defaultAccount: 'personal',
    routingEnabled: true,
    accounts: [
      account({ name: 'personal', hostname: 'personal.localhost', isDefault: true }),
      account({ name: 'work', hostname: 'work.localhost', tenant: 'company.ghe.com', github: { status: 'ok', login: 'octo-work', accountType: 'business' } }),
    ],
    ...overrides,
  }
}

/** Legacy mode (`routingEnabled: false`) with the default account on `default-account.localhost`. */
export function accountsLegacy(): DashboardAccountsResponse {
  return {
    ...envelope,
    baseHostname: 'localhost',
    defaultAccount: 'default',
    routingEnabled: false,
    accounts: [account({ name: 'default', hostname: 'default-account.localhost', isDefault: true })],
  }
}

export function authenticationSession(overrides: Partial<DashboardAccountAuthenticationResponse['authentication']> = {}): DashboardAccountAuthenticationResponse {
  return {
    ...envelope,
    authentication: {
      id: 'session-1',
      state: 'pending',
      accountName: 'personal',
      hostname: 'personal.localhost',
      authorization: {
        expiresAt: '2026-11-05T14:10:00.000Z',
        pollIntervalSeconds: 5,
        userCode: 'ABCD-1234',
        verificationUri: 'https://github.com/login/device',
      },
      ...overrides,
    },
  }
}

export function refreshResult(overrides: Partial<MetadataRefreshResponse> = {}): MetadataRefreshResponse {
  return { ...envelope, status: 'ok', accounts: [], ...overrides }
}

/** A broker account as the M365 probe and state carry it. */
export function m365Account(upn = 'ada@contoso.com', homeAccountId = 'ada.contoso') {
  return { upn, homeAccountId, environment: 'contoso.com' }
}

/** The M365 panel state: not added (`registered: false`) unless overridden. */
export function m365State(overrides: Partial<DashboardM365Response> = {}): DashboardM365Response {
  return {
    ...envelope,
    registered: false,
    endpoint: 'https://loki.delve.office.com/api/v1/llmapi',
    endpoints: [
      'https://loki.delve.office.com/api/v1/llmapi',
      'https://df.loki.delve.office.com/api/v1/llmapi',
      'https://msit.loki.delve.office.com/api/v1/llmapi',
    ],
    modelCount: 0,
    models: [],
    routing: [
      { target: 'personal', hostname: 'personal.localhost', kind: 'github', isDefault: true },
      { target: 'work', hostname: 'work.localhost', kind: 'github', isDefault: false },
    ],
    onboarding: { status: 'available' },
    ...overrides,
  }
}

/** A registered M365 target whose chain served the `msal` fallback backend. */
export function m365Registered(overrides: Partial<DashboardM365Response> = {}): DashboardM365Response {
  return m365State({
    registered: true,
    hostname: 'm365.localhost',
    account: 'ada.contoso',
    username: 'ada@contoso.com',
    tenant: 'contoso.onmicrosoft.com',
    tokenExpiresAt: '2026-11-05T15:02:11.000Z',
    modelCount: 2,
    models: ['claude-opus-5.5', 'gpt-5.2'],
    availability: { status: 'ready' },
    routing: [
      { target: 'personal', hostname: 'personal.localhost', kind: 'github', isDefault: true },
      { target: 'm365', hostname: 'm365.localhost', kind: 'm365', isDefault: false },
    ],
    client: { baseUrl: 'http://m365.localhost:8787', model: 'claude-opus-5.5' },
    servingBackend: 'msal',
    installState: { kind: 'installed', version: '1.2.3', path: '/e2e/msalruntime', verified: true },
    ...overrides,
  })
}

/** The probe result: two broker accounts on a supported platform. */
export function m365Probe(overrides: Partial<DashboardM365ProbeResponse> = {}): DashboardM365ProbeResponse {
  return {
    ...envelope,
    platformSupported: true,
    helperAvailable: true,
    accountCount: 2,
    accounts: [m365Account(), m365Account('grace@contoso.com', 'grace.contoso')],
    ...overrides,
  }
}

/** The sign-in response for the fake broker. */
export function m365SignIn(overrides: Partial<DashboardM365SignInResponse> = {}): DashboardM365SignInResponse {
  return { ...envelope, account: m365Account('new@contoso.com', 'new.contoso'), ...overrides }
}

/** One observed request; every generated field is present, overrides replace whole values. */
export function request(requestId: string, overrides: Partial<ObservedRequest> = {}): ObservedRequest {
  return {
    requestId,
    method: 'POST',
    endpoint: '/v1/messages',
    state: 'completed',
    startedAt: '2026-11-05T14:01:51.000Z',
    durationMs: 1100,
    status: 200,
    modelTransforms: [],
    effects: [],
    ...overrides,
  }
}

export function requests(overrides: Partial<RequestsResponse> = {}): RequestsResponse {
  return {
    ...envelope,
    capacity: 256,
    active: [],
    recent: [],
    totals: { started: 0, completed: 0, failed: 0, aborted: 0 },
    effectCounts: {},
    ...overrides,
  }
}

/** One catalog model with prices and capabilities; overrides replace whole values. */
export function model(id: string, overrides: Partial<DashboardModelsResponse['models'][number]> = {}): DashboardModelsResponse['models'][number] {
  return {
    id,
    name: id,
    vendor: 'Anthropic',
    version: '1',
    preview: false,
    pickerEnabled: true,
    upstream: {
      endpoints: ['/chat/completions', '/v1/messages', '/responses'],
      capabilities: {
        family: 'claude',
        tokenizer: 'cl100k_base',
        limits: { max_context_window_tokens: 200_000, max_prompt_tokens: 180_000, max_output_tokens: 32_000 },
        supports: { tool_calls: true, vision: false, streaming: true, reasoning_effort: ['low', 'high'] },
      },
      billing: {
        tokenPrices: {
          batchSize: 1_000_000,
          default: { input: 3, output: 15, cacheRead: 0.3, maxPromptTokens: 200_000 },
          longContext: { input: 6, output: 22.5, maxPromptTokens: 200_000 },
        },
      },
    },
    effective: {
      defaultMessagesStrategy: 'native-messages',
      nativeMessagesAvailable: true,
      responsesAvailable: true,
      nativeResponsesAvailable: true,
      defaultResponsesStrategy: 'responses-passthrough',
      outputConfig: true,
      nativeStructuredOutput: true,
      messagesStructuredOutput: true,
      toolCalls: true,
      vision: false,
      adaptiveThinking: true,
      reasoningEffort: ['low', 'high'],
      responsesParameterFilters: ['store'],
      contextManagement: true,
      chatTokenParameter: 'max_completion_tokens',
    },
    ...overrides,
  }
}

export function models(overrides: Partial<DashboardModelsResponse> = {}): DashboardModelsResponse {
  const openAi = model('gpt-4.1', { vendor: 'OpenAI' })
  return {
    ...envelope,
    target: { name: 'work', hostname: 'work.localhost', upstream: 'github', current: true },
    targets: [
      { name: 'work', hostname: 'work.localhost', upstream: 'github', isDefault: true },
      { name: 'personal', hostname: 'personal.localhost', upstream: 'github' },
    ],
    models: [
      model('claude-sonnet-5'),
      { ...openAi, effective: { ...openAi.effective, defaultMessagesStrategy: 'chat-completions' } },
    ],
    ...overrides,
  }
}

export function behavior(overrides: Partial<BehaviorResponse> = {}): BehaviorResponse {
  return {
    ...envelope,
    modelRouting: {
      rewrites: [{ from: 'claude-sonnet-*', to: 'claude-sonnet-5' }],
      autoCorrect: { enabled: true },
      compact: { enabled: true, smallModel: 'claude-haiku-4.5' },
      familyFallbacks: { claudeOpus: 'claude-opus-5.5', claudeSonnet: 'claude-sonnet-5', claudeHaiku: 'claude-haiku-4.5' },
      overloadFallbacks: { 'gpt-4.1': 'gpt-4.1-mini' },
    },
    strategies: {
      messages: ['native-messages', 'responses-api', 'chat-completions'],
      responses: ['responses-passthrough', 'responses-chat-completions'],
      chatCompletions: ['chat-completions'],
    },
    parameterHandling: {
      responsesFiltersReplaceDefault: false,
      responsesFilters: [{ models: ['gpt-5'], params: ['store', 'metadata'] }],
      responsesOutputTokenFloor: 16,
      chatMaxCompletionTokenModels: ['gpt-5', 'o3'],
    },
    contextManagement: { enabled: true, models: ['claude-sonnet-5'], autoCompactInput: false, defaultCompactThreshold: 120_000 },
    toolCompatibility: {
      responsesChatCompletionsFallback: true,
      functionApplyPatch: true,
      remoteResponsesImageUrlsRejected: true,
      unresolvableResponsesItemsFiltered: true,
    },
    effects: [
      { id: 'model.auto_correct', category: 'Model routing', label: 'Model ID auto-corrected', count: 2 },
      { id: 'strategy.chat_completions', category: 'Strategy', label: 'Chat Completions strategy selected', count: 5 },
    ],
    ...overrides,
  }
}

/** Fake routes answering every read-only Dashboard GET (routing accounts). */
export function dashboardRoutes(overrides: Record<string, RouteHandler> = {}): Record<string, RouteHandler> {
  return {
    '/dashboard/api/overview': () => overview(),
    '/dashboard/api/accounts': () => accountsRouting(),
    '/dashboard/api/requests': () => requests(),
    '/dashboard/api/models': () => models(),
    '/dashboard/api/behavior': () => behavior(),
    '/dashboard/api/m365': () => m365State(),
    'POST /dashboard/api/m365/probe': () => m365Probe(),
    'POST /dashboard/api/refresh': () => refreshResult(),
    ...overrides,
  }
}

/** Empties the fault store (a `$state` record, so keys are deleted in place). */
export function clearFaults(): void {
  for (const scope of Object.keys(faults) as Array<keyof typeof faults>)
    delete faults[scope]
}
