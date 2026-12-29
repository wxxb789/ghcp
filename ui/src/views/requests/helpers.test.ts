import { afterEach, describe, expect, it, vi } from 'vitest'
import { clearFaults, request } from '../../test/fixtures.ts'
import { elapsed, inState, isTicking, matchesQuery, STATE_LABEL } from './helpers.ts'
import { fitViewport } from './fit-viewport.ts'

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe('state filters', () => {
  it('keeps every row for All and reads Active from the source list', () => {
    expect(inState('all', request('r1'), true)).toBe(true)
    expect(inState('all', request('r1'), false)).toBe(true)
    expect(inState('active', request('r1', { state: 'completed' }), true)).toBe(true)
    expect(inState('active', request('r1', { state: 'completed' }), false)).toBe(false)
  })

  it('treats Errors as failed rows or any status >= 400', () => {
    expect(inState('errors', request('e1', { state: 'failed', status: undefined }), false)).toBe(true)
    expect(inState('errors', request('e2', { state: 'completed', status: 404 }), false)).toBe(true)
    expect(inState('errors', request('e3', { state: 'completed', status: 200 }), false)).toBe(false)
    expect(inState('errors', request('e4', { state: 'aborted', status: undefined }), true)).toBe(false)
  })

  it('matches the completed, failed and aborted states exactly', () => {
    expect(inState('completed', request('c1'), false)).toBe(true)
    expect(inState('completed', request('c2', { state: 'failed' }), false)).toBe(false)
    expect(inState('failed', request('f1', { state: 'failed' }), false)).toBe(true)
    expect(inState('failed', request('f2', { state: 'in_flight' }), true)).toBe(false)
    expect(inState('aborted', request('a1', { state: 'aborted' }), true)).toBe(true)
    expect(inState('aborted', request('a2'), false)).toBe(false)
  })
})

describe('search', () => {
  it('matches case-insensitively after trimming, over every listed field', () => {
    const row = request('r1', {
      endpoint: '/v1/responses',
      method: 'GET',
      effectiveModel: 'claude-sonnet-5',
      requestedModel: 'claude-sonnet',
      selectedStrategy: 'native-messages',
      accountName: 'work',
      errorSummary: 'Upstream HTTP 5xx',
      status: 502,
    })
    for (const query of ['  RESPONSES ', 'get', 'sonnet-5', 'sonnet', 'native', 'WORK', 'r1', 'upstream http', '502'])
      expect(matchesQuery(row, query)).toBe(true)
  })

  it('accepts an empty query and rejects text absent from the row', () => {
    const row = request('r1', { status: undefined })
    expect(matchesQuery(row, '')).toBe(true)
    expect(matchesQuery(row, '   ')).toBe(true)
    // A missing status is not the text `undefined`.
    expect(matchesQuery(row, 'undefined')).toBe(false)
    expect(matchesQuery(row, 'claude')).toBe(false)
  })
})

describe('duration', () => {
  it('ticks only in-flight and streaming rows', () => {
    expect(isTicking(request('a1', { state: 'in_flight' }))).toBe(true)
    expect(isTicking(request('a2', { state: 'streaming' }))).toBe(true)
    expect(isTicking(request('r1', { state: 'completed' }))).toBe(false)
    expect(isTicking(request('r2', { state: 'failed' }))).toBe(false)
    expect(isTicking(request('r3', { state: 'aborted' }))).toBe(false)
  })

  it('adds the time since the snapshot only to ticking rows and keeps a missing duration missing', () => {
    expect(elapsed(request('a1', { state: 'streaming', durationMs: 1000 }), 5000, 2000)).toBe(4000)
    expect(elapsed(request('r1', { durationMs: 1000 }), 5000, 2000)).toBe(1000)
    // A clock behind the snapshot never subtracts.
    expect(elapsed(request('a2', { state: 'in_flight', durationMs: 1000 }), 1500, 2000)).toBe(1000)
    expect(elapsed(request('r2', { durationMs: undefined }), 5000, 2000)).toBeUndefined()
  })
})

describe('labels and layout', () => {
  it('labels every filter in menu order', () => {
    expect(Object.keys(STATE_LABEL)).toEqual(['all', 'active', 'completed', 'failed', 'aborted', 'errors'])
    expect(Object.values(STATE_LABEL)).toEqual(['All', 'Active', 'Completed', 'Failed', 'Aborted', 'Errors'])
  })

  it('fits the scroller on resize, observes the body and cleans up', () => {
    const main = document.body.appendChild(document.createElement('main'))
    main.style.paddingBottom = '12px'
    const panel = main.appendChild(document.createElement('div'))
    const scroller = panel.appendChild(document.createElement('div'))
    const disconnect = vi.fn()
    const observe = vi.fn()
    const callbacks: Array<() => void> = []
    vi.stubGlobal('ResizeObserver', class {
      constructor(callback: () => void) {
        callbacks.push(callback)
      }

      observe = observe
      disconnect = disconnect
    })
    vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(function (this: HTMLElement) {
      return { top: this === scroller ? 200 : 0, bottom: 300 } as DOMRect
    })
    vi.stubGlobal('innerHeight', 800)

    const cleanup = fitViewport(scroller)
    // 800 - 200 - 0 - 12 - (300 - 300) = 588
    expect(scroller.style.maxHeight).toBe('588px')
    expect(observe).toHaveBeenCalledWith(document.body)

    vi.stubGlobal('innerHeight', 500)
    callbacks[0]!()
    expect(scroller.style.maxHeight).toBe('320px')

    vi.stubGlobal('innerHeight', 900)
    window.dispatchEvent(new Event('resize'))
    expect(scroller.style.maxHeight).toBe('688px')

    cleanup?.()
    expect(disconnect).toHaveBeenCalled()
    vi.stubGlobal('innerHeight', 400)
    window.dispatchEvent(new Event('resize'))
    expect(scroller.style.maxHeight).toBe('688px')
    clearFaults()
  })
})
