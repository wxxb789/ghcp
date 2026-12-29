import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/svelte'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from '../App.svelte'
import { startRouter } from '../lib/router.svelte.ts'
import { app, raiseFault, clearFault } from '../lib/store.svelte.ts'
import { clearFaults, dashboardRoutes, model, models, overview } from '../test/fixtures.ts'
import { createFakeFetch, jsonError } from '../test/fake-fetch.ts'

let stopRouter: () => void

function setup(overrides: Parameters<typeof dashboardRoutes>[0] = {}) {
  const fake = createFakeFetch(dashboardRoutes(overrides))
  vi.stubGlobal('fetch', fake.fetch)
  app.data.overview = overview()
  app.data.models = null
  app.loadedAt.models = null
  app.selection.models = []
  app.selection.modelsTarget = null
  app.busy.metadata = false
  app.accountsMode = 'routing'
  clearFaults()
  return fake
}

async function loadModels() {
  app.data.models = models()
  app.loadedAt.models = new Date('2026-11-05T14:10:00Z')
  app.selection.modelsTarget = 'work'
}

beforeEach(() => {
  vi.stubGlobal('matchMedia', (query: string) => ({ matches: false, media: query, addEventListener() {}, removeEventListener() {} }))
  Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { writeText: vi.fn(async () => {}), readText: vi.fn(async () => '') } })
  history.replaceState(null, '', '/dashboard#/models')
  localStorage.clear()
  stopRouter = startRouter(() => {})
})

afterEach(() => {
  cleanup()
  stopRouter()
  vi.unstubAllGlobals()
  clearFaults()
})

describe('Models view', () => {
  it('renders the catalog with the model count, target and load time', async () => {
    setup()
    await loadModels()
    render(App)
    expect(screen.getByRole('heading', { level: 1, name: 'Models' })).toBeVisible()
    expect(document.getElementById('model-count')).toHaveTextContent('2 models')
    expect(screen.getByText('· target work')).toBeVisible()
    expect(document.getElementById('model-target')).toHaveValue('work')
    const rows = screen.getAllByRole('row').filter(row => row.hasAttribute('data-row'))
    expect(rows).toHaveLength(2)
    expect(rows[0]).toHaveTextContent('claude-sonnet-5')
    expect(rows[1]).toHaveTextContent('gpt-4.1')
  })

  it('switches the catalog per target through the picker', async () => {
    const personal = models({ target: { name: 'personal', hostname: 'personal.localhost', upstream: 'github', current: false }, models: [model('model-personal')] })
    const fake = setup({ '/dashboard/api/models?target=personal': () => personal })
    await loadModels()
    render(App)
    app.selection.models.push('claude-sonnet-5')
    await fireEvent.change(document.getElementById('model-target')!, { target: { value: 'personal' } })
    await waitFor(() => expect(fake.calls()).toContain('GET /dashboard/api/models?target=personal'))
    await waitFor(() => expect(app.data.models?.target.name).toBe('personal'))
    expect(location.hash).toBe('#/models?target=personal')
    expect(app.selection.models).toEqual([])
    expect(screen.getByText('model-personal')).toBeVisible()
  })

  it('filters by query, mirrors q, and clears with the clear button', async () => {
    setup()
    await loadModels()
    render(App)
    const search = screen.getByRole('searchbox', { name: 'Filter models' })
    await fireEvent.input(search, { target: { value: 'gpt' } })
    gotRows(1)
    expect(location.hash).toBe('#/models?q=gpt')
    expect(document.getElementById('model-count')).toHaveTextContent('1 of 2')
    await fireEvent.click(screen.getByRole('button', { name: 'Clear filter' }))
    gotRows(2)
    expect(location.hash).toBe('#/models')
  })

  it('clears the filter on Escape, then blurs on a second press', async () => {
    setup()
    await loadModels()
    render(App)
    const search = screen.getByRole('searchbox', { name: 'Filter models' })
    await fireEvent.input(search, { target: { value: 'claude' } })
    await fireEvent.keyDown(search, { key: 'Escape' })
    expect(location.hash).toBe('#/models')
    search.focus()
    await fireEvent.keyDown(search, { key: 'Escape' })
    expect(search).not.toHaveFocus()
  })

  it('sorts and groups through URL params, dropping their defaults', async () => {
    setup()
    await loadModels()
    render(App)
    const sort = document.getElementById('model-sort')!
    await fireEvent.change(sort, { target: { value: 'desc' } })
    expect(location.hash).toBe('#/models?sort=desc')
    expect(screen.getAllByText('Anthropic')[0]).toBeVisible()
    await fireEvent.change(sort, { target: { value: 'asc' } })
    expect(location.hash).toBe('#/models')
    await fireEvent.click(document.getElementById('model-group-vendor')!)
    expect(location.hash).toBe('#/models?group=0')
    expect(screen.getByText(/^Anthropic/)).toBeVisible()
    gotRows(2)
  })

  it('shows price tiers, limits, capabilities and compatibility per model', async () => {
    setup()
    await loadModels()
    render(App)
    const row = screen.getAllByRole('row').filter(candidate => candidate.hasAttribute('data-row'))[0]!
    expect(row).toHaveTextContent('$3.00')
    expect(row).toHaveTextContent('$15.00')
    expect(row).toHaveTextContent('>200k')
    expect(row).toHaveTextContent('200,000')
    expect(row).toHaveTextContent('tool_calls')
    expect(row).toHaveTextContent('responses native')
    expect(row).toHaveTextContent('/v1/messages')
  })

  it('selects rows, copies the endpoint and the selected model ids', async () => {
    setup()
    await loadModels()
    render(App)
    const rows = screen.getAllByRole('row').filter(row => row.hasAttribute('data-row'))
    await fireEvent.click(rows[0]!)
    expect(rows[0]).toHaveAttribute('aria-selected', 'true')
    expect(document.getElementById('copy-models')).toBeEnabled()
    await fireEvent.click(screen.getByRole('button', { name: 'Copy endpoint' }))
    await waitFor(() => expect(document.getElementById('model-copy-status')).toHaveTextContent('Copied endpoint'))
    await fireEvent.click(screen.getByRole('button', { name: 'Copy ID' }))
    await waitFor(() => expect(document.getElementById('model-copy-status')).toHaveTextContent('Copied model ID'))
    await fireEvent.click(document.getElementById('copy-models')!)
    await waitFor(() => expect(document.getElementById('model-copy-status')).toHaveTextContent('Copied 1 model'))
    await fireEvent.click(screen.getByRole('button', { name: 'Clear selection' }))
    expect(rows[0]).toHaveAttribute('aria-selected', 'false')
  })

  it('selects every shown model from the header checkbox', async () => {
    setup()
    await loadModels()
    render(App)
    const all = screen.getByRole('checkbox', { name: 'Select all shown models' })
    await fireEvent.click(all)
    expect(app.selection.models).toEqual(['claude-sonnet-5', 'gpt-4.1'])
    await fireEvent.click(all)
    expect(app.selection.models).toEqual([])
  })

  it('copies another target endpoint from that target hostname', async () => {
    const personal = models({ target: { name: 'personal', hostname: 'personal.localhost', upstream: 'github', current: false }, models: [model('model-personal')] })
    setup({ '/dashboard/api/models?target=personal': () => personal })
    await loadModels()
    history.replaceState(null, '', '/dashboard#/models?target=personal')
    app.data.models = personal
    render(App)
    await fireEvent.click(screen.getByRole('button', { name: 'Copy endpoint' }))
    await waitFor(() => expect(document.getElementById('model-copy-status')).toHaveTextContent('Copied endpoint'))
    expect(document.getElementById('model-target')).toHaveValue('personal')
    expect(screen.getByText('model-personal')).toBeVisible()
  })

  it('explains an empty catalog with a metadata refresh action', async () => {
    setup({ '/dashboard/api/models': () => models({ models: [] }) })
    app.data.models = models({ models: [] })
    app.loadedAt.models = new Date()
    app.accountsMode = 'routing'
    render(App)
    expect(screen.getByText('No models loaded.')).toBeVisible()
    expect(screen.getAllByRole('button', { name: /Refresh metadata/ })).toHaveLength(2)
  })

  it('keeps the last catalog and retries after a load fault', async () => {
    setup({ '/dashboard/api/models': () => jsonError(500, 'Catalog offline') })
    await loadModels()
    raiseFault('models', new Error('Catalog offline'))
    render(App)
    expect(screen.getByText(/Couldn't load Models: Catalog offline/)).toBeVisible()
    expect(screen.getAllByRole('row').filter(row => row.hasAttribute('data-row'))).toHaveLength(2)
    clearFault('models')
  })

  it('ignores a filter change that leaves no matches', async () => {
    setup()
    await loadModels()
    render(App)
    await fireEvent.input(screen.getByRole('searchbox', { name: 'Filter models' }), { target: { value: 'nope' } })
    expect(screen.getByText('No models match "nope".')).toBeVisible()
    gotRows(0)
    expect(within(document.body).queryByText('Group vendor')).toBeVisible()
  })
})

/** The data rows of the catalog table (group header rows have no `data-row`). */
function gotRows(count: number) {
  expect(screen.getAllByRole('row').filter(row => row.hasAttribute('data-row'))).toHaveLength(count)
}
