import type { DashboardAccountsResponse, DashboardOverviewResponse, MetadataRefreshResponse } from '@contract'
import { expect, expectTypeOf, it, vi } from 'vitest'
import { createFakeFetch, jsonError } from '../test/fake-fetch.ts'
import { accountsRouting, overview, refreshResult } from '../test/fixtures.ts'
import { ApiError, createApi } from './api.ts'

it('reads the Overview response as the generated contract type', async () => {
  const response = overview({ version: '1.2.3' })
  const fake = createFakeFetch({ '/dashboard/api/overview': () => response })
  const request = createApi(fake.fetch).overview()
  expectTypeOf(request).toEqualTypeOf<Promise<DashboardOverviewResponse>>()
  await expect(request).resolves.toEqual(response)
})

it('reads the Accounts response as the generated contract type', async () => {
  const response = accountsRouting({ defaultAccount: 'work' })
  const fake = createFakeFetch({ '/dashboard/api/accounts': () => response })
  const request = createApi(fake.fetch).accounts()
  expectTypeOf(request).toEqualTypeOf<Promise<DashboardAccountsResponse>>()
  await expect(request).resolves.toEqual(response)
})

it('raises an ApiError with the status and message from a dashboard failure', async () => {
  const fake = createFakeFetch({ '/dashboard/api/overview': () => jsonError(421, 'Use the loopback hostname') })
  const request = createApi(fake.fetch).overview()
  await expect(request).rejects.toBeInstanceOf(ApiError)
  await expect(request).rejects.toMatchObject({ status: 421, message: 'Use the loopback hostname' })
})

it('preserves the network error rather than reporting an HTTP status', async () => {
  const networkError = new TypeError('Connection refused')
  const fake = createFakeFetch({ '/dashboard/api/overview': () => { throw networkError } })
  await expect(createApi(fake.fetch).overview()).rejects.toBe(networkError)
})

it('refreshes with a bodyless same-origin POST and bypasses the cache', async () => {
  const response = refreshResult()
  const fetch = vi.fn<typeof globalThis.fetch>().mockResolvedValue(Response.json(response))
  const request = createApi(fetch).refreshMetadata()
  expectTypeOf(request).toEqualTypeOf<Promise<MetadataRefreshResponse>>()
  await expect(request).resolves.toEqual(response)

  expect(fetch).toHaveBeenCalledExactlyOnceWith('/dashboard/api/refresh', expect.objectContaining({
    method: 'POST', cache: 'no-store', credentials: 'same-origin',
  }))
  const init = fetch.mock.calls[0]![1]!
  const headers = new Headers(init.headers)
  expect(init.body).toBeUndefined()
  expect(headers.get('content-type')).toBeNull()
  expect(headers.get('accept')).toBe('application/json')
})
