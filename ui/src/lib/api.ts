import type { DashboardAccountsResponse, DashboardOverviewResponse, MetadataRefreshResponse, RequestsResponse } from '@contract'

/** An HTTP failure carrying the server's error message and status. */
export class ApiError extends Error {
  readonly status: number

  constructor(message: string, status: number) {
    super(message)
    this.name = 'ApiError'
    this.status = status
  }
}

type Fetch = typeof fetch

async function request<T>(fetchImpl: Fetch, path: string, method = 'GET'): Promise<T> {
  // Body-less mutations must not send a JSON content type: the server rejects an empty JSON body.
  const init: RequestInit = { method, cache: 'no-store', credentials: 'same-origin', headers: { accept: 'application/json' } }
  const response = await fetchImpl(path, init)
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
    refreshMetadata: () => request<MetadataRefreshResponse>(fetchImpl, '/dashboard/api/refresh', 'POST'),
  }
}

/** The app-wide client. It resolves the global `fetch` per call, so tests can stub it. */
export const api = createApi()
