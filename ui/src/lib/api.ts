import type {
  BehaviorResponse,
  DashboardAccountAuthenticationResponse,
  DashboardAccountsResponse,
  DashboardM365ProbeResponse,
  DashboardM365Response,
  DashboardM365SignInResponse,
  DashboardModelsResponse,
  DashboardOverviewResponse,
  DashboardRoutingSummaryResponse,
  MetadataRefreshResponse,
  RequestsResponse,
} from '@contract'

/** An HTTP failure carrying the server's error message and status. */
export class ApiError extends Error {
  readonly status: number

  constructor(message: string, status: number) {
    super(message)
    this.name = 'ApiError'
    this.status = status
  }
}

/** `POST /dashboard/api/accounts` body, sent exactly as typed. */
export interface AddAccountBody {
  accountName: string
  hostname: string
  gheDomain?: string
}

export interface SetDefaultBody {
  accountName: string
}

export interface BootstrapBody {
  hostname: string
}

/** `POST /dashboard/api/m365/sign-in` body; an empty object opens the account picker. */
export interface M365SignInBody {
  upn?: string
}

/** `POST /dashboard/api/m365/register` body. */
export interface M365RegisterBody {
  account: string | null
  hostname: string
  endpoint: string
}

export interface M365AccountBody {
  account: string | null
}

export interface M365HostnameBody {
  hostname: string
}

export interface M365EndpointBody {
  endpoint: string
  endpoints?: string[]
}

type Fetch = typeof fetch

interface RequestOptions {
  method?: string
  /** A JSON body: the request then carries `Content-Type: application/json`. */
  body?: unknown
}

async function request<T>(fetchImpl: Fetch, path: string, init: RequestOptions = {}): Promise<T> {
  // Body-less mutations must not send a JSON content type: the server rejects an empty JSON body.
  const options: RequestInit = {
    method: init.method ?? 'GET',
    cache: 'no-store',
    credentials: 'same-origin',
    headers: { accept: 'application/json', ...(init.body === undefined ? {} : { 'content-type': 'application/json' }) },
  }
  if (init.body !== undefined)
    options.body = JSON.stringify(init.body)
  const response = await fetchImpl(path, options)
  let data: unknown = {}
  try {
    data = await response.json()
  }
  catch {
    data = {}
  }
  if (!response.ok) {
    const message = (data as { error?: { message?: unknown } } | null)?.error?.message
    throw new ApiError(typeof message === 'string' && message ? message : `Dashboard request failed: ${response.status}`, response.status)
  }
  return data as T
}

/** Typed client for the Dashboard JSON API. `fetch` is injected so tests can observe every request. */
export function createApi(fetchImpl: Fetch = (input, init) => fetch(input, init)) {
  return {
    overview: () => request<DashboardOverviewResponse>(fetchImpl, '/dashboard/api/overview'),
    accounts: () => request<DashboardAccountsResponse>(fetchImpl, '/dashboard/api/accounts'),
    requests: () => request<RequestsResponse>(fetchImpl, '/dashboard/api/requests'),
    /** One target's catalog; the picker passes another account's name. */
    models: (target?: string) => request<DashboardModelsResponse>(fetchImpl, target ? `/dashboard/api/models?target=${encodeURIComponent(target)}` : '/dashboard/api/models'),
    behavior: () => request<BehaviorResponse>(fetchImpl, '/dashboard/api/behavior'),
    refreshMetadata: () => request<MetadataRefreshResponse>(fetchImpl, '/dashboard/api/refresh', { method: 'POST' }),
    addAccount: (body: AddAccountBody) => request<DashboardAccountAuthenticationResponse>(fetchImpl, '/dashboard/api/accounts', { method: 'POST', body }),
    accountAuth: (id: string) => request<DashboardAccountAuthenticationResponse>(fetchImpl, `/dashboard/api/account-auth/${encodeURIComponent(id)}`),
    setDefault: (body: SetDefaultBody) => request<DashboardRoutingSummaryResponse>(fetchImpl, '/dashboard/api/accounts/default', { method: 'POST', body }),
    removeAccount: (name: string) => request<DashboardRoutingSummaryResponse>(fetchImpl, `/dashboard/api/accounts/${encodeURIComponent(name)}`, { method: 'DELETE' }),
    bootstrap: (body: BootstrapBody) => request<DashboardRoutingSummaryResponse>(fetchImpl, '/dashboard/api/accounts/bootstrap', { method: 'POST', body }),
    m365: () => request<DashboardM365Response>(fetchImpl, '/dashboard/api/m365'),
    m365Probe: () => request<DashboardM365ProbeResponse>(fetchImpl, '/dashboard/api/m365/probe', { method: 'POST' }),
    m365SignIn: (body: M365SignInBody) => request<DashboardM365SignInResponse>(fetchImpl, '/dashboard/api/m365/sign-in', { method: 'POST', body }),
    m365Register: (body: M365RegisterBody) => request<DashboardM365Response>(fetchImpl, '/dashboard/api/m365/register', { method: 'POST', body }),
    m365Account: (body: M365AccountBody) => request<DashboardM365Response>(fetchImpl, '/dashboard/api/m365/account', { method: 'POST', body }),
    m365Hostname: (body: M365HostnameBody) => request<DashboardM365Response>(fetchImpl, '/dashboard/api/m365/hostname', { method: 'POST', body }),
    m365Endpoint: (body: M365EndpointBody) => request<DashboardM365Response>(fetchImpl, '/dashboard/api/m365/endpoint', { method: 'POST', body }),
  }
}

/** The app-wide client. It resolves the global `fetch` per call, so tests can stub it. */
export const api = createApi()
