import type { DashboardOverviewResponse } from '@contract'
import type { Sample } from '../../lib/samples.ts'
import { render, screen, within } from '@testing-library/svelte'
import { flushSync } from 'svelte'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { pushSample, sampleFrom } from '../../lib/samples.ts'
import { app, raiseFault, samples } from '../../lib/store.svelte.ts'
import { clearFaults, overview, quota } from '../../test/fixtures.ts'
import Overview from '../Overview.svelte'

const NOW = Date.parse('2026-11-05T14:02:11Z')
const panel = (name: string) => screen.getByRole('region', { name })
const cluster = () => screen.getByRole('group', { name: 'Runtime summary' })
const tile = (label: string) => within(cluster()).getByText(label).closest<HTMLElement>('.tile')!
const readout = (label: string) => tile(label).querySelector('.readout')
const row = (table: string, name: string) => within(panel(table)).getByRole('cell', { name }).closest('tr')!

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(NOW)
  app.data.overview = null
  app.loadedAt.overview = null
  app.connection.state = 'connecting'
  app.live = true
  samples.list = []
  samples.first = null
  clearFaults()
})

afterEach(() => vi.useRealTimers())

function load(data: DashboardOverviewResponse) {
  app.data.overview = data
  app.loadedAt.overview = new Date(NOW)
  app.connection.state = 'connected'
}

function show(data = overview()) {
  load(data)
  return render(Overview)
}

it('shows the all-clear summary and the healthy upstream, without an Issues panel', () => {
  show()
  const heading = screen.getByRole('heading', { name: 'Overview', level: 1 })
  expect(heading).toHaveAttribute('id', 'view-h1')
  expect(heading).toHaveAttribute('tabindex', '-1')
  expect(within(heading.parentElement!).getByText('· GitHub upstream')).toBeVisible()
  expect(within(heading.parentElement!).getByText('ok')).toBeVisible()
  expect(screen.getByText('All normal. 81.2 % of premium requests left.')).toBeVisible()
  expect(screen.queryByRole('region', { name: 'Issues' })).not.toBeInTheDocument()
})

it('describes unlimited premium in the all-clear summary', () => {
  show(overview({ quota: quota({ premiumInteractions: { unlimited: true } }) }))
  expect(screen.getByText('All normal. Premium requests are unlimited.')).toBeVisible()
})

it('keeps the summary when there are only informational issues', () => {
  show(overview({ quota: quota({ status: 'stale' }) }))
  expect(screen.getByText(/^All normal\./)).toBeVisible()
  expect(screen.queryByRole('region', { name: 'Issues' })).not.toBeInTheDocument()
})

it('replaces the summary with a list of issues when a warning is present', () => {
  show(overview({ auth: { copilot: { status: 'degraded', modelsLoaded: false } }, quota: quota({ status: 'stale' }) }))
  const issues = within(panel('Issues'))
  expect(issues.getByText('Copilot is degraded')).toBeVisible()
  expect(issues.getByText('Quota may be out of date')).toBeVisible()
  expect(screen.queryByText(/^All normal\./)).not.toBeInTheDocument()
})

it('switches from missing readouts to collecting and then shows populated tiles and trends', () => {
  const labels = ['Uptime', 'Active', 'Completed', 'Failed', 'Aborted', 'Queue']
  render(Overview)
  expect(cluster()).toHaveAttribute('aria-busy', 'true')
  for (const label of labels)
    expect(readout(label)).toHaveTextContent('—')

  const data = overview({
    uptimeMs: 1200,
    activity: { activeRequests: 3, completed: 14, failed: 2, aborted: 1 },
    queue: { active: 3, pending: 2 },
  })
  flushSync(() => load(data))
  expect(cluster()).toHaveAttribute('aria-busy', 'false')
  expect(tile('Active')).toHaveTextContent('collecting…')

  flushSync(() => {
    samples.list = pushSample([], sampleFrom(overview({ activity: { activeRequests: 1, completed: 8 } }), NOW - 2000))
    samples.first = samples.list[0]!
    samples.list = pushSample(samples.list, sampleFrom(data, NOW))
  })
  expect(labels.map(label => readout(label)?.textContent)).toEqual(['1.2 s', '3', '14', '2', '1', '3 / 4'])
  expect(tile('Active')).toHaveTextContent('peak 3 · <1 min')
  expect(tile('Completed')).toHaveTextContent('incl. 2 failed')
  expect(tile('Failed')).toHaveTextContent('+2 since open')
  expect(tile('Aborted')).toHaveTextContent('+1 since open')
  expect(tile('Queue')).toHaveTextContent('2 pending · max 64')
  expect(within(tile('Active')).getByText('Active, last minute: low 1, high 3, now 3.')).toBeInTheDocument()
})

it('exposes no Requests navigation in the six runtime tiles', () => {
  show(overview({ activity: { activeRequests: 2, failed: 12 } }))
  expect(within(cluster()).queryByRole('link')).not.toBeInTheDocument()
  expect(tile('Active').closest('a')).toBeNull()
  expect(tile('Failed').closest('a')).toBeNull()
})

it('derives throughput, failure rate, and premium spent from a contiguous sample window', () => {
  const data = Array.from({ length: 6 }, (_, index) => overview({
    activity: { completed: 20 + index * 2, failed: 2 + Math.floor(index / 3) },
    quota: quota({ premiumInteractions: { remaining: 50 - index } }),
  }))
  samples.list = data.reduce<Sample[]>((list, item, index) => pushSample(list, sampleFrom(item, NOW - 10_000 + index * 2000)), [])
  samples.first = samples.list[0]!
  show(data.at(-1)!)
  expect(screen.getByText('Throughput').parentElement).toHaveTextContent('60 /min')
  expect(screen.getByText('Failure rate').parentElement).toHaveTextContent('10.0 %')
  expect(screen.getByText('Premium used').parentElement).toHaveTextContent('Premium used 5')
})

it('calls out a paused live feed while keeping sample collection status', () => {
  app.live = false
  show()
  expect(screen.getByText('Live is paused')).toBeVisible()
  expect(screen.getByText('Throughput').parentElement).toHaveTextContent('collecting…')
  expect(screen.queryByText('Premium used')).not.toBeInTheDocument()
})

it('holds last-known values and labels affected panels stale under an overview fault', () => {
  show(overview({ activity: { aborted: 4 } }))
  flushSync(() => raiseFault('overview', new Error('Dashboard request failed: 500')))
  const issues = within(panel('Issues'))
  expect(issues.getByText('Dashboard request failed: 500')).toBeVisible()
  expect(issues.getByRole('button', { name: 'Retry' })).toBeEnabled()
  expect(readout('Aborted')).toHaveTextContent('4')
  expect(within(cluster().parentElement!).getByText('stale')).toBeVisible()
  for (const name of ['Quota', 'Authentication', 'Runtime'])
    expect(within(panel(name)).getByText('stale')).toBeVisible()
})

it('renders a quota section that the router can focus, with all three pools', () => {
  show()
  const heading = within(panel('Quota')).getByRole('heading', { level: 2 })
  expect(heading).toHaveAttribute('id', 'quota-h')
  expect(heading).toHaveAttribute('tabindex', '-1')
  for (const name of ['Premium', 'Chat', 'Completions'])
    expect(row('Quota', name)).toBeVisible()
})

it('renders remaining, entitlement, overage and an accessible meter for finite pools', () => {
  show()
  const premium = within(row('Quota', 'Premium'))
  expect(premium.getByRole('cell', { name: '812' })).toBeVisible()
  expect(premium.getByRole('cell', { name: new Intl.NumberFormat().format(1000) })).toBeVisible()
  expect(premium.getByRole('cell', { name: 'Allowed' })).toBeVisible()
  expect(premium.getByRole('meter', { name: 'Premium remaining' })).toHaveAttribute('aria-valuenow', '81.2')
})

it('shows Unlimited without a meter or overage claim for unlimited pools', () => {
  show()
  for (const label of ['Chat', 'Completions']) {
    const pool = within(row('Quota', label))
    expect(pool.getByRole('cell', { name: 'Unlimited' })).toBeVisible()
    expect(pool.queryByRole('meter')).not.toBeInTheDocument()
    expect(pool.queryByText('No')).not.toBeInTheDocument()
    expect(pool.queryByText('Allowed')).not.toBeInTheDocument()
  }
})

it('omits a meter when a finite pool has no percentage and degrades gracefully for a missing pool', () => {
  show(overview({ quota: quota({ premiumInteractions: { remaining: 12 }, completions: null }) }))
  const premium = within(row('Quota', 'Premium'))
  expect(premium.getByRole('cell', { name: '12' })).toBeVisible()
  expect(premium.queryByRole('meter')).not.toBeInTheDocument()
  expect(row('Quota', 'Completions').querySelector('[data-label=Remaining]')).toHaveTextContent('—')
  expect(panel('Quota')).not.toHaveTextContent('NaN')
})

it('shows reset date, plan, and the local time of the quota fetch', () => {
  show()
  expect(panel('Quota')).toHaveTextContent(/resets 2026-12-01 · individual plan · fetched \d{2}:\d{2}:\d{2}/)
})

it('shows last-known quotas with an explicit stale status and note', () => {
  show(overview({ quota: quota({ status: 'stale' }) }))
  expect(within(panel('Quota')).getByText('stale')).toBeVisible()
  expect(within(panel('Quota')).getByText('Showing last known values.')).toBeVisible()
  expect(within(row('Quota', 'Premium')).getByRole('meter')).toBeVisible()
})

it.each(['unavailable', 'stale'] as const)('shows no quota data yet when %s and no pools are known', (status) => {
  show(overview({ quota: { status } }))
  const section = within(panel('Quota'))
  expect(section.getByText(status)).toBeVisible()
  expect(section.getByText('No quota data yet.')).toBeVisible()
  expect(section.queryByRole('table')).not.toBeInTheDocument()
})

it('shows the not-applicable explanation without meters for M365 quotas', () => {
  show(overview({ auth: { upstream: 'm365' }, quota: { status: 'not_applicable' } }))
  const section = within(panel('Quota'))
  expect(section.getByText('Not applicable: Microsoft 365 does not expose GitHub quota')).toBeVisible()
  expect(section.queryByRole('table')).not.toBeInTheDocument()
})

it('shows GitHub identity, Copilot readiness, and the Accounts summary', () => {
  show()
  expect(within(row('Authentication', 'GitHub')).getByText('octocat')).toBeVisible()
  expect(within(row('Authentication', 'Copilot')).getByText('models loaded')).toBeVisible()
  expect(row('Authentication', 'Accounts')).toHaveTextContent('2 total / default personal / current work')
  expect(row('Authentication', 'Accounts').querySelector('[data-label=Status]')).toHaveTextContent('—')
})

it('shows Copilot token expiry and a failed-refresh warning', () => {
  show(overview({ auth: { copilot: {
    status: 'ok', modelsLoaded: true, expiresAt: '2026-11-05T14:30:00.000Z', lastRefreshSucceeded: false,
  } } }))
  const copilot = row('Authentication', 'Copilot')
  expect(copilot).toHaveTextContent(/token expires \d{2}:\d{2} \(in 27 minutes\)/)
  expect(within(copilot).getByText(/last refresh failed/)).toBeVisible()
})

it.each([['user@corp.example', 'user@corp.example'], [null, 'Broker account']] as const)(
  'shows the Microsoft 365 authentication row instead of GitHub and Copilot for identity %s',
  (identity, display) => {
    show(overview({ auth: { upstream: 'm365', identity }, quota: { status: 'not_applicable' } }))
    expect(screen.getByText('· Microsoft 365 upstream')).toBeVisible()
    const auth = within(panel('Authentication'))
    expect(within(row('Authentication', 'Microsoft 365')).getByText(display)).toBeVisible()
    expect(auth.getByRole('cell', { name: 'Accounts' })).toBeVisible()
    expect(auth.queryByRole('cell', { name: 'GitHub' })).not.toBeInTheDocument()
    expect(auth.queryByRole('cell', { name: 'Copilot' })).not.toBeInTheDocument()
  },
)

it('exposes busy skeletons until the data for tables and runtime is loaded', () => {
  render(Overview)
  for (const name of ['Quota', 'Authentication', 'Runtime']) {
    expect(panel(name).querySelector('[aria-busy=true] .skel')).toBeInTheDocument()
    expect(within(panel(name)).queryByRole('table')).not.toBeInTheDocument()
  }
  flushSync(() => load(overview()))
  for (const name of ['Quota', 'Authentication', 'Runtime'])
    expect(panel(name).querySelector('[aria-busy=true]')).not.toBeInTheDocument()
  expect(panel('Runtime')).toHaveTextContent('0.11.4')
})

it.each(['Quota', 'Authentication'])('marks %s table cells with their column labels for narrow layouts', (name) => {
  show()
  const table = within(panel(name)).getByRole('table')
  const columns = within(table).getAllByRole('columnheader').map(header => header.textContent)
  expect(table).toHaveClass('reflow-blocks')
  for (const dataRow of within(table).getAllByRole('row').slice(1))
    expect(within(dataRow).getAllByRole('cell').map(cell => cell.getAttribute('data-label'))).toEqual(columns)
})
