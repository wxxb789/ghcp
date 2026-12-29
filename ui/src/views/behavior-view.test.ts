import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/svelte'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from '../App.svelte'
import { startRouter } from '../lib/router.svelte.ts'
import { app, clearFault, raiseFault } from '../lib/store.svelte.ts'
import { behavior, clearFaults, dashboardRoutes, overview } from '../test/fixtures.ts'
import { createFakeFetch, jsonError } from '../test/fake-fetch.ts'

let stopRouter: () => void

function setup(overrides: Parameters<typeof dashboardRoutes>[0] = {}) {
  const fake = createFakeFetch(dashboardRoutes(overrides))
  vi.stubGlobal('fetch', fake.fetch)
  app.data.overview = overview()
  app.data.behavior = null
  app.loadedAt.behavior = null
  app.ui.behaviorRaw = { routing: false, params: false }
  app.ui.hideZeroEffects = false
  app.effectsBaseline = { captured: true, restartedAt: null, counts: { 'strategy.chat_completions': 4, 'model.auto_correct': 2 } }
  clearFaults()
  return fake
}

beforeEach(() => {
  vi.stubGlobal('matchMedia', (query: string) => ({ matches: false, media: query, addEventListener() {}, removeEventListener() {} }))
  history.replaceState(null, '', '/dashboard#/behavior')
  localStorage.clear()
  stopRouter = startRouter(() => {})
})

afterEach(() => {
  cleanup()
  stopRouter()
  vi.unstubAllGlobals()
  clearFaults()
  clearFault('behavior')
})

function rowFor(id: string): HTMLElement {
  return document.querySelector(`[data-effect="${id}"]`) as HTMLElement
}

describe('Behavior view', () => {
  it('renders the routing configuration with fallbacks and strategy chains', async () => {
    setup()
    app.data.behavior = behavior()
    app.loadedAt.behavior = new Date('2026-11-05T14:10:00Z')
    render(App)
    expect(screen.getByRole('heading', { level: 1, name: 'Behavior' })).toBeVisible()
    expect(screen.getByText('Current process configuration')).toBeVisible()
    expect(screen.getByText('claude-sonnet-* → claude-sonnet-5')).toBeVisible()
    expect(screen.getByText('opus → claude-opus-5.5')).toBeVisible()
    expect(screen.getByText('gpt-4.1 → gpt-4.1-mini')).toBeVisible()
    expect(screen.getByText('enabled · claude-haiku-4.5')).toBeVisible()
    expect(screen.getByRole('heading', { level: 3, name: 'Strategies' })).toBeVisible()
    expect(screen.getByText('native-messages')).toBeVisible()
    expect(screen.getByText('responses-chat-completions')).toBeVisible()
  })

  it('renders parameters, context management and tool compatibility', async () => {
    setup()
    app.data.behavior = behavior()
    app.loadedAt.behavior = new Date()
    render(App)
    expect(screen.getByText('gpt-5, o3')).toBeVisible()
    expect(screen.getByRole('heading', { level: 3, name: 'Native Responses' })).toBeVisible()
    expect(screen.getByText('filtered')).toBeVisible()
    expect(screen.getByText('gpt-5 → store, metadata')).toBeVisible()
    expect(screen.getByText('auto-compact off · threshold 120000')).toBeVisible()
    expect(screen.getByText('claude-sonnet-5')).toBeVisible()
    expect(screen.getByText('rejected')).toBeVisible()
  })

  it('sorts effects by count and shows the since-open delta', async () => {
    setup()
    app.data.behavior = behavior()
    app.loadedAt.behavior = new Date()
    render(App)
    const chat = rowFor('strategy.chat_completions')
    const correct = rowFor('model.auto_correct')
    expect(chat).toHaveTextContent('Chat Completions strategy selected')
    expect(chat.querySelector('.value')).toHaveTextContent('5')
    expect(chat.querySelector('.since')).toHaveTextContent('+1')
    expect(correct.querySelector('.since')).toHaveTextContent('')
    expect(screen.getByText('2 of 2 active')).toBeVisible()
  })

  it('hides zero-count effects on request', async () => {
    setup()
    const data = behavior()
    app.data.behavior = behavior({ effects: [...data.effects, { id: 'recovery.retry', category: 'Recovery', label: 'Upstream request retried', count: 0 }] })
    app.loadedAt.behavior = new Date()
    render(App)
    expect(rowFor('recovery.retry')).not.toBeNull()
    await fireEvent.click(screen.getByRole('checkbox', { name: 'Hide zero' }))
    expect(rowFor('recovery.retry')).toBeNull()
    expect(screen.getByText('2 of 3 active')).toBeVisible()
  })

  it('switches both panels to raw JSON', async () => {
    setup()
    app.data.behavior = behavior()
    app.loadedAt.behavior = new Date()
    render(App)
    const toggles = screen.getAllByRole('button', { name: /Raw JSON for/ })
    expect(toggles).toHaveLength(2)
    await fireEvent.click(toggles[0]!)
    expect(toggles[0]).toHaveAttribute('aria-pressed', 'true')
    expect(screen.getByText(/claude-sonnet-\*|{"from":"claude-sonnet-\*"/)).toBeVisible()
    await fireEvent.click(toggles[1]!)
    expect(toggles[1]).toHaveAttribute('aria-pressed', 'true')
  })

  it('marks a stale snapshot after a fault', async () => {
    setup()
    app.data.behavior = behavior()
    app.loadedAt.behavior = new Date()
    raiseFault('behavior', new Error('Behavior offline'))
    render(App)
    expect(screen.getByText(/Couldn't load Behavior: Behavior offline/)).toBeVisible()
    expect(screen.getAllByText('stale').length).toBeGreaterThan(0)
  })

  it('retries the behavior scope from the fault strip', async () => {
    const fake = setup({ '/dashboard/api/behavior': () => jsonError(500, 'Behavior offline') })
    raiseFault('behavior', new Error('Behavior offline'))
    render(App)
    await fireEvent.click(screen.getByRole('button', { name: 'Retry' }))
    await waitFor(() => expect(fake.calls()).toContain('GET /dashboard/api/behavior'))
  })

  it('shows a skeleton until the first snapshot arrives', () => {
    setup()
    render(App)
    expect(screen.getAllByText('Loading Behavior…').length).toBeGreaterThan(0)
    expect(document.querySelector('[role=meter]')).toBeNull()
  })
})
