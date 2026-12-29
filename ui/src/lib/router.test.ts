import { afterEach, describe, expect, it, vi } from 'vitest'
import { buildHash, navigate, parseHash, replaceParams, revisit, router, startRouter } from './router.svelte.ts'
import { announcer } from './store.svelte.ts'

describe('hash URLs', () => {
  it('treats both empty forms as Overview and rejects other views', () => {
    expect(parseHash('')).toEqual({ view: 'overview', params: {} })
    expect(parseHash('#/')).toEqual({ view: 'overview', params: {} })
    expect(parseHash('#/requests?section=quota')).toEqual({ view: 'requests', params: {} })
    expect(parseHash('#/other')).toEqual({ view: null, params: {} })
  })

  it('keeps section=quota and drops invalid or unrelated params', () => {
    expect(parseHash('#/overview?section=quota&q=ignored').params).toEqual({ section: 'quota' })
    expect(parseHash('#/overview?section=other').params).toEqual({})
  })

  it('builds a canonical hash without empty or default params', () => {
    expect(buildHash('overview')).toBe('#/overview')
    expect(buildHash('overview', { section: '', q: 'ignored' })).toBe('#/overview')
    expect(buildHash('overview', { section: 'quota', q: undefined })).toBe('#/overview?section=quota')
  })
})

describe('router runtime', () => {
  let stop: (() => void) | undefined

  function start(hash: string) {
    vi.useFakeTimers()
    history.replaceState(null, '', `/dashboard${hash}`)
    document.body.innerHTML = '<h1 id="view-h1" tabindex="-1">Overview</h1><h2 id="quota-h" tabindex="-1">Quota</h2>'
    announcer.text = ''
    const entered = vi.fn()
    stop = startRouter(entered)
    return { entered, flush: () => vi.advanceTimersByTimeAsync(0) }
  }

  afterEach(() => {
    stop?.()
    stop = undefined
    document.body.replaceChildren()
    vi.useRealTimers()
  })

  it('replaces an unknown view without adding a history entry', () => {
    const before = history.length
    start('#/other')
    expect(location.hash).toBe('#/overview')
    expect(router.view).toBe('overview')
    expect(history.length).toBe(before)
  })

  it('sets the title on initial parse without taking focus or announcing a view change', async () => {
    const { entered, flush } = start('#/overview?section=quota')
    await flush()
    expect(document.title).toBe('Overview · ghcp')
    expect(document.activeElement).toBe(document.body)
    expect(announcer.text).toBe('')
    expect(entered).not.toHaveBeenCalled()
  })

  it('jumps to the quota heading and removes its param without another history entry', async () => {
    const { entered, flush } = start('#/overview')
    const before = history.length
    navigate('overview', { section: 'quota' })
    expect(location.hash).toBe('#/overview?section=quota')
    await flush()
    expect(document.activeElement?.id).toBe('quota-h')
    expect(location.hash).toBe('#/overview')
    expect(router.params).toEqual({})
    expect(history.length).toBe(before + 1)
    expect(entered).not.toHaveBeenCalled()

    document.getElementById('quota-h')?.blur()
    navigate('overview', { section: 'quota' })
    await flush()
    expect(document.activeElement?.id).toBe('quota-h')
    expect(history.length).toBe(before + 2)
  })

  it('focuses a same-hash link to quota or Overview without pushing history', async () => {
    const { flush } = start('#/overview?section=quota')
    const before = history.length
    expect(revisit('#/overview')).toBe(false)
    expect(revisit('#/overview?section=quota')).toBe(true)
    await flush()
    expect(document.activeElement?.id).toBe('quota-h')
    expect(revisit('#/overview')).toBe(true)
    await flush()
    expect(document.activeElement?.id).toBe('view-h1')
    expect(history.length).toBe(before)
  })

  it('merges and removes params without adding history or triggering a reload', async () => {
    const { entered, flush } = start('#/overview?section=quota')
    const before = history.length
    replaceParams({ filter: 'ignored' })
    expect(location.hash).toBe('#/overview?section=quota')
    expect(router.params).toEqual({ section: 'quota' })
    replaceParams({ section: undefined })
    await flush()
    expect(location.hash).toBe('#/overview')
    expect(router.params).toEqual({})
    expect(history.length).toBe(before)
    expect(entered).not.toHaveBeenCalled()
  })
})
