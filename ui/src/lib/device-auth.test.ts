import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  addForm,
  claimCardFocus,
  DEVICE_AUTH_POLL_MS,
  resetAddForm,
  safeVerificationUri,
  startDeviceAuth,
} from './device-auth.svelte.ts'
import * as poller from './poller.svelte.ts'
import { app, faults, timers } from './store.svelte.ts'
import { accountsRouting, authenticationSession, clearFaults, dashboardRoutes } from '../test/fixtures.ts'
import { createFakeFetch, jsonError } from '../test/fake-fetch.ts'

const ACCOUNTS = 'GET /dashboard/api/accounts'
const START = 'POST /dashboard/api/accounts'
const SESSION_PATH = '/dashboard/api/account-auth/session-1'
const SESSION = 'GET ' + SESSION_PATH

function setup(sessionResponses: Array<object | Response> = [authenticationSession({ state: 'succeeded', accountName: 'personal' })]) {
  app.data.accounts = accountsRouting()
  app.loadedAt.accounts = new Date()
  app.accountsMode = 'routing'
  app.deviceAuth.busy = false
  app.deviceAuth.session = null
  clearFaults()
  resetAddForm()
  let calls = 0
  const fake = createFakeFetch(dashboardRoutes({
    [START]: () => authenticationSession(),
    [SESSION]: () => sessionResponses[Math.min(calls++, sessionResponses.length - 1)]!,
  }))
  vi.stubGlobal('fetch', fake.fetch)
  return fake
}

async function flush() {
  await vi.advanceTimersByTimeAsync(0)
  await vi.advanceTimersByTimeAsync(DEVICE_AUTH_POLL_MS)
}

beforeEach(() => {
  vi.useFakeTimers()
})

afterEach(() => {
  poller.stopAll()
  vi.useRealTimers()
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe('device authorization', () => {
  it('posts the form exactly as typed, polls pending until success, then reloads the list', async () => {
    const fake = setup([
      authenticationSession({ state: 'pending' }),
      authenticationSession({ state: 'pending' }),
      authenticationSession({ state: 'succeeded', accountName: 'personal' }),
    ])
    const pending = startDeviceAuth({ accountName: 'personal', hostname: 'personal.localhost', gheDomain: '' })
    expect(app.deviceAuth.busy).toBe(true)
    await pending
    expect(fake.log[0]).toMatchObject({
      method: 'POST',
      path: '/dashboard/api/accounts',
      body: { accountName: 'personal', hostname: 'personal.localhost', gheDomain: '' },
      contentType: 'application/json',
    })
    expect(app.deviceAuth.session?.state).toBe('pending')
    expect(addForm.status).toEqual({ text: 'Authorize in GitHub', tone: '' })

    await flush()
    expect(app.deviceAuth.session?.state).toBe('pending')
    await flush()
    expect(app.deviceAuth.session?.state).toBe('pending')
    await flush()
    expect(app.deviceAuth.session?.state).toBe('succeeded')
    expect(app.deviceAuth.busy).toBe(false)
    expect(fake.calls()).toEqual([START, SESSION, SESSION, SESSION, ACCOUNTS])
    expect(addForm.status).toEqual({ text: 'Account added', tone: 'ok' })
    expect(addForm.name).toBe('')
    expect(timers.deviceAuth).toBeUndefined()
  })

  it('stops on a failed session without reloading and unlocks the form', async () => {
    const fake = setup([authenticationSession({ state: 'failed', message: 'Account authentication failed.' })])
    await startDeviceAuth({ accountName: 'personal', hostname: 'personal.localhost', gheDomain: '' })
    await flush()
    expect(app.deviceAuth.busy).toBe(false)
    expect(addForm.status).toEqual({ text: 'Authentication failed', tone: 'error' })
    expect(fake.count('GET', ACCOUNTS)).toBe(0)
    await vi.advanceTimersByTimeAsync(DEVICE_AUTH_POLL_MS * 3)
    expect(fake.count('GET', SESSION_PATH)).toBe(1)
  })

  it('reports a poll failure, raises the accounts fault and stops polling', async () => {
    const fake = setup([jsonError(404, 'Account authentication session was not found.')])
    await startDeviceAuth({ accountName: 'personal', hostname: 'personal.localhost', gheDomain: '' })
    await flush()
    expect(faults.accounts?.message).toBe('Account authentication session was not found.')
    expect(addForm.status).toEqual({ text: 'Account authentication session was not found.', tone: 'error' })
    expect(app.deviceAuth.busy).toBe(false)
    await vi.advanceTimersByTimeAsync(DEVICE_AUTH_POLL_MS * 3)
    expect(fake.count('GET', SESSION_PATH)).toBe(1)
  })

  it('never starts the poll chain when a stop ran while the start request was in flight', async () => {
    const fake = setup()
    const pending = startDeviceAuth({ accountName: 'personal', hostname: 'personal.localhost', gheDomain: '' })
    poller.stopAll()
    await pending
    await vi.advanceTimersByTimeAsync(DEVICE_AUTH_POLL_MS * 3)
    expect(fake.count('GET', SESSION_PATH)).toBe(0)
  })

  it('claims card focus once per session and only accepts https verification links', () => {
    expect(safeVerificationUri('https://github.com/login/device')).toBe('https://github.com/login/device')
    expect(safeVerificationUri('javascript:alert(1)')).toBeNull()
    expect(safeVerificationUri('not a url')).toBeNull()
    expect(claimCardFocus('a')).toBe(true)
    expect(claimCardFocus('a')).toBe(false)
    expect(claimCardFocus('b')).toBe(true)
  })
})
