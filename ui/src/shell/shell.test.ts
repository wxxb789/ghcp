import type { FakeFetch } from '../test/fake-fetch.ts'
import { cleanup, fireEvent, render, screen, within } from '@testing-library/svelte'
import { flushSync } from 'svelte'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from '../App.svelte'
import { startRouter } from '../lib/router.svelte.ts'
import { announcer, app, raiseFault } from '../lib/store.svelte.ts'
import { createFakeFetch } from '../test/fake-fetch.ts'
import { account, accountsRouting, clearFaults, dashboardRoutes, overview, quota } from '../test/fixtures.ts'
import { drawer } from './compact.svelte.ts'

const narrowMedia = Object.assign(new EventTarget(), { matches: false, media: '(max-width: 900px)' })
const darkMedia = Object.assign(new EventTarget(), { matches: true, media: '(prefers-color-scheme: dark)' })
let fake: FakeFetch
let stopRouter: () => void

function compact(on: boolean) {
  narrowMedia.matches = on
  narrowMedia.dispatchEvent(new Event('change'))
  flushSync()
}

beforeEach(() => {
  vi.useFakeTimers()
  vi.setSystemTime(new Date('2026-11-05T14:02:11.000Z'))
  vi.stubGlobal('matchMedia', (query: string) => query === narrowMedia.media ? narrowMedia : darkMedia)
  history.replaceState(null, '', '/dashboard#/overview')
  localStorage.clear()
  clearFaults()
  announcer.text = ''
  drawer.open = false
  compact(false)
  Object.assign(app.ui, { issuesOpen: false, shortcutsOpen: false, dismissed: [] })
  Object.assign(app.prefs, { shortcuts: true, theme: 'system' })
  Object.assign(app.connection, { state: 'connected', failures: 0, rttMs: 15, lostSince: null, blockedMessage: '', blockedStatus: 0 })
  app.data.overview = overview()
  app.data.accounts = accountsRouting()
  app.loadedAt.overview = new Date()
  app.loadedAt.accounts = new Date()
  app.accountsMode = 'routing'
  app.busy.metadata = false
  app.live = true
  app.restartedAt = null
  fake = createFakeFetch(dashboardRoutes())
  vi.stubGlobal('fetch', fake.fetch)
  stopRouter = startRouter(() => {})
})

afterEach(() => {
  cleanup()
  stopRouter()
  delete document.documentElement.dataset.theme
  delete document.documentElement.dataset.themePref
  vi.useRealTimers()
})

describe('dashboard shell', () => {
  it('shows the ghcp brand and every Monitor entry with Overview active', () => {
    render(App)
    const nav = screen.getByRole('navigation', { name: 'Dashboard views' })
    const overviewLink = within(nav).getByRole('link', { name: 'Overview' })
    const requestsLink = within(nav).getByRole('link', { name: 'Requests' })
    const accountsLink = within(nav).getByRole('link', { name: 'Accounts' })
    const modelsLink = within(nav).getByRole('link', { name: 'Models' })
    const behaviorLink = within(nav).getByRole('link', { name: 'Behavior' })
    expect(within(nav).getAllByRole('link')).toEqual([overviewLink, requestsLink, accountsLink, modelsLink, behaviorLink])
    expect(overviewLink).toHaveAttribute('aria-current', 'page')
    expect(overviewLink).toHaveAttribute('aria-keyshortcuts', '1')
    expect(requestsLink).not.toHaveAttribute('aria-current')
    expect(requestsLink).toHaveAttribute('aria-keyshortcuts', '2')
    expect(requestsLink).toHaveAttribute('href', '#/requests')
    expect(accountsLink).toHaveAttribute('aria-keyshortcuts', '3')
    expect(modelsLink).toHaveAttribute('aria-keyshortcuts', '4')
    expect(behaviorLink).toHaveAttribute('aria-keyshortcuts', '5')
    expect(screen.getByText('ghcp', { exact: true })).toBeVisible()
    expect(screen.getByText('v0.11.4')).toBeVisible()
  })

  it('shows the current view, named account, refresh and last update in desktop chrome', () => {
    render(App)
    const context = within(screen.getByRole('group', { name: 'Page context' }))
    expect(context.getByText('Overview')).toBeVisible()
    expect(context.getByText('work')).toHaveAttribute('title', location.host)
    expect(context.getByText('· not default')).toBeVisible()
    expect(context.getByText(/^Updated /)).toHaveAttribute('title', '15 ms')
    expect(context.getByRole('button', { name: 'Refresh metadata' })).toBeEnabled()
    expect(context.getByRole('button', { name: 'No issues' })).toHaveAttribute('aria-expanded', 'false')
  })

  it('pauses the live toggle and lost-state retry message, then resumes both', async () => {
    Object.assign(app.connection, { state: 'lost', lostSince: new Date(Date.now() - 3000) })
    render(App)
    const connection = within(screen.getByRole('group', { name: 'Connection' }))
    expect(connection.getByText("Can't reach ghcp — retrying every 2 s")).toBeVisible()
    const live = screen.getByRole('button', { name: 'Live' })
    await fireEvent.click(live)
    const paused = screen.getByRole('button', { name: 'Paused' })
    expect(paused).toHaveAttribute('aria-pressed', 'false')
    expect(connection.getByText("Can't reach ghcp — Live is paused")).toBeVisible()
    expect(within(screen.getByRole('region', { name: 'System status' })).getByText('paused')).toBeVisible()
    await fireEvent.click(paused)
    expect(screen.getByRole('button', { name: 'Live' })).toHaveAttribute('aria-pressed', 'true')
    expect(connection.getByText("Can't reach ghcp — retrying every 2 s")).toBeVisible()
  })

  it('applies Light, Dark and System and removes the saved preference on System', async () => {
    render(App)
    const theme = within(screen.getByRole('radiogroup', { name: 'Theme' }))
    const system = theme.getByRole('radio', { name: 'System' })
    expect(system).toBeChecked()
    for (const [label, pref] of [['Light', 'light'], ['Dark', 'dark']] as const) {
      const radio = theme.getByRole('radio', { name: label })
      await fireEvent.click(radio)
      expect(radio).toBeChecked()
      expect(document.documentElement).toHaveAttribute('data-theme', pref)
      expect(localStorage.getItem('ghcp-dashboard-theme')).toBe(pref)
    }
    await fireEvent.click(system)
    expect(system).toBeChecked()
    expect(document.documentElement).toHaveAttribute('data-theme-pref', 'system')
    expect(document.documentElement).toHaveAttribute('data-theme', 'dark')
    expect(localStorage.getItem('ghcp-dashboard-theme')).toBeNull()
  })

  it('distinguishes connecting, connected and reconnecting', () => {
    app.connection.state = 'connecting'
    render(App)
    const connection = within(screen.getByRole('group', { name: 'Connection' }))
    expect(connection.getByText('Connecting to ghcp…')).toBeVisible()
    flushSync(() => app.connection.state = 'connected')
    expect(connection.getByText('Connected')).toBeVisible()
    flushSync(() => app.connection.state = 'reconnecting')
    expect(connection.getByText('Reconnecting to ghcp…')).toBeVisible()
  })

  it('retries only Overview from the lost strip and shows recovery', async () => {
    app.connection.state = 'lost'
    render(App)
    const connection = within(screen.getByRole('group', { name: 'Connection' }))
    await fireEvent.click(connection.getByRole('button', { name: 'Retry now' }))
    await vi.waitFor(() => expect(connection.getByText('Connected')).toBeVisible())
    expect(fake.calls()).toEqual(['GET /dashboard/api/overview'])
  })

  it('shows the blocked reason and offers localhost recovery only for 421, without retry', () => {
    Object.assign(app.connection, { state: 'blocked', blockedStatus: 421, blockedMessage: 'Misdirected request.' })
    render(App)
    const connection = within(screen.getByRole('group', { name: 'Connection' }))
    expect(connection.getByText(/^Access denied — Misdirected request/)).toBeVisible()
    expect(connection.getByRole('link', { name: 'Open on localhost' })).toHaveAttribute('href', 'http://localhost:4141/dashboard#/overview')
    expect(connection.queryByRole('button', { name: 'Retry now' })).not.toBeInTheDocument()
    flushSync(() => app.connection.blockedStatus = 403)
    expect(connection.queryByRole('link')).not.toBeInTheDocument()
  })

  it('shows the worst issue tone and puts bad issues before warnings', async () => {
    app.data.overview = overview({ quota: quota({ premiumInteractions: { remaining: 0, percentRemaining: 0, overagePermitted: false } }) })
    raiseFault('accounts', new Error('Accounts request failed'))
    render(App)
    const button = screen.getByRole('button', { name: '2 issues' })
    expect(button).toHaveClass('tone-bad')
    await fireEvent.click(button)
    const issues = screen.getByRole('dialog', { name: 'Issues' })
    const [critical, warning] = within(issues).getAllByRole('listitem')
    expect(critical).toHaveTextContent('Premium requests are used up')
    expect(warning).toHaveTextContent("Couldn't load Accounts")
    expect(within(issues).getByRole('link', { name: 'View quota' })).toHaveFocus()
  })

  it('can dismiss the restart notice without coloring the issue badge', async () => {
    app.restartedAt = new Date(Date.now() - 4000)
    render(App)
    const button = screen.getByRole('button', { name: 'No issues' })
    await fireEvent.click(button)
    const issues = within(screen.getByRole('dialog', { name: 'Issues' }))
    expect(issues.getByText(/^ghcp restarted at /)).toBeVisible()
    await fireEvent.click(issues.getByRole('button', { name: 'Dismiss' }))
    expect(app.ui.dismissed).toEqual([`P1:${app.restartedAt.getTime()}`])
    expect(button).toHaveFocus()
    await fireEvent.click(button)
    expect(screen.getByRole('dialog', { name: 'Issues' })).toHaveTextContent('No issues.')
  })

  it.each([
    ['overview', 'Retry', ['GET /dashboard/api/overview']],
    ['accounts', 'Retry', ['GET /dashboard/api/accounts']],
    ['metadata', 'Retry refresh', ['POST /dashboard/api/refresh', 'GET /dashboard/api/overview', 'GET /dashboard/api/accounts', 'GET /dashboard/api/models', 'GET /dashboard/api/behavior', 'GET /dashboard/api/requests']],
  ] as const)('retries %s without dispatching unrelated operations', async (scope, label, calls) => {
    raiseFault(scope, new Error('Temporary HTTP failure'))
    render(App)
    const trigger = screen.getByRole('button', { name: '1 issue' })
    await fireEvent.click(trigger)
    const popover = within(screen.getByRole('dialog', { name: 'Issues' }))
    const retry = popover.getByRole('button', { name: label })
    expect(retry).toHaveFocus()
    await fireEvent.click(retry)
    expect(screen.queryByRole('dialog', { name: 'Issues' })).not.toBeInTheDocument()
    expect(trigger).toHaveFocus()
    await vi.waitFor(() => expect(screen.getByRole('button', { name: 'No issues' })).toBeInTheDocument())
    expect(fake.calls()).toEqual(calls)
  })

  it.each([
    ['legacy', 'Needs named accounts'],
    ['unavailable', 'Account management is unavailable for this process'],
  ] as const)('explains why Refresh metadata is disabled in %s mode', async (mode, reason) => {
    app.accountsMode = mode
    render(App)
    const button = screen.getByRole('button', { name: 'Refresh metadata' })
    expect(button).toHaveAttribute('aria-disabled', 'true')
    expect(button).toHaveAccessibleDescription(reason)
    expect(screen.getByText(reason)).toBeVisible()
    button.focus()
    expect(button).toHaveFocus()
    await fireEvent.click(button)
    expect(fake.calls()).toEqual([])
  })

  it('opens the shortcuts dialog and switches off only single-key shortcuts', async () => {
    render(App)
    const opener = screen.getByRole('button', { name: 'Keyboard shortcuts' })
    opener.focus()
    await fireEvent.keyDown(opener, { key: '?' })
    const dialog = within(screen.getByRole('dialog', { name: 'Keyboard shortcuts' }))
    for (const key of ['1', 'l', '?', 'Esc'])
      expect(dialog.getByText(key, { selector: 'kbd' })).toBeVisible()
    expect(dialog.queryByText('/', { selector: 'kbd' })).not.toBeInTheDocument()
    await fireEvent.click(dialog.getByRole('checkbox', { name: 'Single-key shortcuts' }))
    expect(localStorage.getItem('ghcp-dashboard-shortcuts')).toBe('off')
    await fireEvent.click(dialog.getByRole('button', { name: 'Close' }))
    expect(opener).toHaveFocus()
    await fireEvent.keyDown(opener, { key: 'l' })
    expect(screen.getByRole('button', { name: 'Live' })).toHaveAttribute('aria-pressed', 'true')
    expect(screen.getByRole('link', { name: 'Overview' })).not.toHaveAttribute('aria-keyshortcuts')
  })

  it('announces Live changes from the keyboard in a polite live region', async () => {
    const { container } = render(App)
    await fireEvent.keyDown(window, { key: 'l' })
    const region = container.querySelector('[role=status][aria-live=polite]')
    expect(region).toHaveTextContent('Live paused')
    vi.advanceTimersByTime(250)
    await fireEvent.keyDown(window, { key: 'l' })
    expect(region).toHaveTextContent('Live resumed')
    expect(region).not.toHaveTextContent('Live paused')
  })

  it('keeps one set of compact controls and moves focus between the Menu and rail', async () => {
    compact(true)
    render(App)
    const menu = screen.getByRole('button', { name: 'Menu' })
    const context = screen.getByRole('group', { name: 'Page context' })
    expect(within(menu.parentElement!).getByText('Overview')).toBeVisible()
    expect(within(menu.parentElement!).getByRole('button', { name: 'No issues' })).toBeVisible()
    expect(within(context).getByText('work')).toBeVisible()
    expect(within(context).getByRole('button', { name: 'Refresh metadata' })).toBeVisible()
    expect(screen.queryByRole('navigation', { name: 'Dashboard views' })).not.toBeInTheDocument()
    await fireEvent.click(menu)
    expect(menu).toHaveAttribute('aria-expanded', 'true')
    const nav = screen.getByRole('navigation', { name: 'Dashboard views' })
    const overviewLink = within(nav).getByRole('link', { name: 'Overview' })
    expect(overviewLink).toHaveFocus()
    expect(screen.getAllByRole('button', { name: 'Live' })).toHaveLength(1)
    await fireEvent.keyDown(overviewLink, { key: 'Escape' })
    expect(menu).toHaveAttribute('aria-expanded', 'false')
    expect(menu).toHaveFocus()
    expect(nav).not.toBeVisible()
  })

  it('closes the drawer without stealing focus when keyboard focus leaves the rail', async () => {
    compact(true)
    render(App)
    const menu = screen.getByRole('button', { name: 'Menu' })
    await fireEvent.click(menu)
    const outside = screen.getByRole('button', { name: 'Refresh metadata' })
    outside.focus()
    flushSync()
    expect(menu).toHaveAttribute('aria-expanded', 'false')
    expect(outside).toHaveFocus()
  })

  it('keeps the open issues popover at the active invoker when the layout widens', async () => {
    compact(true)
    render(App)
    const menu = screen.getByRole('button', { name: 'Menu' })
    const trigger = within(menu.parentElement!).getByRole('button', { name: 'No issues' })
    await fireEvent.click(trigger)
    expect(within(menu.parentElement!).getByRole('dialog', { name: 'Issues' })).toBeVisible()
    compact(false)
    expect(menu).not.toBeInTheDocument()
    const context = within(screen.getByRole('group', { name: 'Page context' }))
    const dialog = context.getByRole('dialog', { name: 'Issues' })
    expect(dialog).toHaveFocus()
    await fireEvent.keyDown(dialog, { key: 'Escape' })
    expect(context.queryByRole('dialog', { name: 'Issues' })).not.toBeInTheDocument()
    expect(context.getByRole('button', { name: 'No issues' })).toHaveFocus()
  })

  it('offers only real Overview link targets in the rail and for quota, auth and account issues', async () => {
    const data = overview()
    app.data.overview = overview({
      auth: { github: { ...data.auth.github, status: 'missing' }, copilot: { status: 'missing' } },
      quota: quota({ premiumInteractions: { remaining: 0, percentRemaining: 0 } }),
    })
    app.data.accounts = accountsRouting({ accounts: [account({ copilot: { status: 'degraded' } })] })
    render(App)
    const context = within(screen.getByRole('group', { name: 'Page context' }))
    await fireEvent.click(context.getByRole('button', { name: /^\d+ issues$/ }))
    const issues = within(screen.getByRole('dialog', { name: 'Issues' }))
    expect(issues.getByRole('link', { name: 'View quota' })).toHaveAttribute('href', '#/overview?section=quota')
    const nav = within(screen.getByRole('navigation', { name: 'Dashboard views' }))
    expect(nav.getByRole('link', { name: 'Overview' })).toHaveAttribute('href', '#/overview')
    for (const link of issues.getAllByRole('link'))
      expect(['#/overview', '#/overview?section=quota']).toContain(link.getAttribute('href'))
  })
})
