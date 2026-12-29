import { cleanup, fireEvent, render, screen, within } from '@testing-library/svelte'
import { flushSync, tick } from 'svelte'
import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import App from '../App.svelte'
import { parseHash, startRouter } from '../lib/router.svelte.ts'
import { app, raiseFault } from '../lib/store.svelte.ts'
import { clearFaults, overview, quota } from '../test/fixtures.ts'

let stopRouter: () => void

beforeEach(() => {
  history.replaceState(null, '', '/dashboard#/overview')
  clearFaults()
  app.data.overview = overview()
  app.data.accounts = null
  app.accountsMode = 'routing'
  app.connection.state = 'connected'
  app.ui.issuesOpen = false
  app.ui.shortcutsOpen = false
  app.restartedAt = null
  app.prefs.shortcuts = true
  stopRouter = startRouter(() => {})
})

afterEach(() => {
  cleanup()
  stopRouter()
})

describe('Overview navigation', () => {
  it('sets the matching page heading and branded tab title', () => {
    render(App)
    expect(screen.getByRole('heading', { level: 1 })).toHaveAccessibleName('Overview')
    expect(document.title).toBe('Overview · ghcp')
  })

  it('keeps the rail active and focuses Overview again when its current link is selected', async () => {
    render(App)
    const nav = within(screen.getByRole('navigation', { name: 'Dashboard views' }))
    const active = nav.getByRole('link', { name: 'Overview', current: 'page' })
    active.focus()
    await fireEvent.click(active)
    await tick()
    expect(screen.getByRole('heading', { level: 1, name: 'Overview' })).toHaveFocus()
    expect(active).toHaveAttribute('aria-current', 'page')
  })

  it('updates the issue badge from warning to bad without opening it', () => {
    raiseFault('accounts', new Error('Connection reset'))
    render(App)
    const context = within(screen.getByRole('group', { name: 'Page context' }))
    const badge = context.getByRole('button', { name: '1 issue' })
    expect(badge).toHaveClass('tone-warn')
    flushSync(() => app.data.overview = overview({ queue: { pending: 3, maxPending: 3 } }))
    expect(badge).toHaveClass('tone-bad')
    expect(badge).toHaveAccessibleName('2 issues')
    expect(badge).toHaveAttribute('aria-expanded', 'false')
  })

  it('falls back to the default account and shows a placeholder before any data', () => {
    app.data.overview = null
    render(App)
    const context = within(screen.getByRole('group', { name: 'Page context' }))
    expect(context.getByText('—')).toBeVisible()
    flushSync(() => app.data.overview = overview({ auth: { accounts: { currentAccount: '', defaultAccount: 'personal' } } }))
    expect(context.getByText('personal')).toBeVisible()
    expect(context.queryByText('· not default')).not.toBeInTheDocument()
  })

  it('links to Overview and to the actual quota section with allowed hash parameters', async () => {
    app.data.overview = overview({ quota: quota({ premiumInteractions: { remaining: 1, percentRemaining: 1 } }) })
    render(App)
    const overviewLink = screen.getByRole('link', { name: 'Overview' })
    expect(parseHash(overviewLink.getAttribute('href') ?? '')).toEqual({ view: 'overview', params: {} })
    const context = within(screen.getByRole('group', { name: 'Page context' }))
    await fireEvent.click(context.getByRole('button', { name: '1 issue' }))
    const popover = within(screen.getByRole('dialog', { name: 'Issues' }))
    const quotaLink = popover.getByRole('link', { name: 'View quota' })
    expect(parseHash(quotaLink.getAttribute('href') ?? '')).toEqual({ view: 'overview', params: { section: 'quota' } })
    expect(screen.getByRole('heading', { name: 'Quota' })).toHaveAttribute('id', 'quota-h')
  })
})
