import { afterEach, describe, expect, it } from 'vitest'
import { buildHash, parseHash, replaceParams, router, startRouter } from './router.svelte.ts'

let stop: (() => void) | undefined

afterEach(() => {
  stop?.()
  stop = undefined
  history.replaceState(null, '', '/dashboard')
})

function start(hash: string) {
  history.replaceState(null, '', `/dashboard${hash}`)
  stop = startRouter(() => {})
}

describe('requests hash parameters', () => {
  it('parses the deep-link id, state filter and query', () => {
    expect(parseHash('#/requests?state=failed&q=opus&id=r1')).toEqual({
      view: 'requests',
      params: { state: 'failed', q: 'opus', id: 'r1' },
    })
  })

  it('drops an invalid state, an empty query or id and unrelated params', () => {
    expect(parseHash('#/requests?state=all').params).toEqual({})
    expect(parseHash('#/requests?state=bogus&q=&id=').params).toEqual({})
    expect(parseHash('#/requests?section=quota').params).toEqual({})
    for (const state of ['active', 'completed', 'failed', 'aborted', 'errors'])
      expect(parseHash(`#/requests?state=${state}`).params).toEqual({ state })
  })

  it('builds a canonical hash without defaults or empty values', () => {
    expect(buildHash('requests')).toBe('#/requests')
    expect(buildHash('requests', { state: 'all', q: '', id: undefined })).toBe('#/requests')
    expect(buildHash('requests', { state: 'failed', q: 'opus', id: 'r1' }))
      .toBe('#/requests?state=failed&q=opus&id=r1')
    expect(buildHash('overview', { section: 'quota' })).toBe('#/overview?section=quota')
  })

  it('mirrors the deep link and removes params one at a time without a history entry', () => {
    start('#/requests?id=r1&state=failed&q=opus')
    expect(router.view).toBe('requests')
    expect(router.params).toEqual({ id: 'r1', state: 'failed', q: 'opus' })
    const before = history.length

    replaceParams({ id: undefined })
    expect(location.hash).toBe('#/requests?state=failed&q=opus')
    replaceParams({ q: undefined, state: undefined })
    expect(location.hash).toBe('#/requests')
    expect(router.params).toEqual({})
    // A deep link loads the view; it is a selection edit, not a navigation.
    expect(history.length).toBe(before)
  })
})
