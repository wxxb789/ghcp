// Contract-typed response factories. Every factory returns a complete payload;
// pass overrides for the fields a test cares about.
import type {
  DashboardAccountAuthenticationResponse,
  DashboardAccountsResponse,
  DashboardEnvelope,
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

/** Fake routes answering every read-only Dashboard GET (routing accounts). */
export function dashboardRoutes(overrides: Record<string, RouteHandler> = {}): Record<string, RouteHandler> {
  return {
    '/dashboard/api/overview': () => overview(),
    '/dashboard/api/accounts': () => accountsRouting(),
    '/dashboard/api/requests': () => requests(),
    'POST /dashboard/api/refresh': () => refreshResult(),
    ...overrides,
  }
}

/** Empties the fault store (a `$state` record, so keys are deleted in place). */
export function clearFaults(): void {
  for (const scope of Object.keys(faults) as Array<keyof typeof faults>)
    delete faults[scope]
}
