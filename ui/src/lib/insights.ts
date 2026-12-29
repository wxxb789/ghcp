import type { DashboardAccountsResponse, DashboardOverviewResponse } from '@contract'
import type { Sample } from './samples.ts'
import type { AccountsMode, ConnectionState, Faults, Scope } from './store.svelte.ts'
import type { ToneKind } from './tone.ts'
import { formatClock, formatDate, formatPercent, plural } from './format.ts'
import { sumDelta } from './samples.ts'
import { SCOPE_LABEL } from './store.svelte.ts'
import { quotaTone } from './tone.ts'

export type IssueTone = 'bad' | 'warn' | 'info'

export interface IssueAction {
  label: string
  kind: 'link' | 'retry' | 'refresh' | 'dismiss'
  href?: string
  scope?: Scope
  id?: string
}

export interface Issue {
  id: string
  tone: IssueTone
  title: string
  body?: string
  actions: IssueAction[]
  since?: Date
  count?: number
  /** Set when a rule reads last-known accounts data. */
  asOf?: Date
}

export interface IssueInputs {
  now: number
  /** `location.href`, for the 421 `Open on localhost` link. */
  href: string
  overview: DashboardOverviewResponse | null
  overviewAt: Date | null
  samples: readonly Sample[]
  faults: Faults
  connection: { state: ConnectionState, blockedStatus: number, blockedMessage: string }
  accountsMode: AccountsMode
  accounts: DashboardAccountsResponse | null
  accountsAt: Date | null
  restartedAt: Date | null
  dismissed: readonly string[]
}

const FIVE_MINUTES = 300_000
const VIEW_QUOTA: IssueAction = { label: 'View quota', kind: 'link', href: '#/overview?section=quota' }
const REFRESH_METADATA: IssueAction = { label: 'Refresh metadata', kind: 'refresh' }
const DATA_SCOPES = ['overview', 'accounts'] as const

/** `/dashboard#/overview` on `localhost`, same protocol and port. */
export function localhostDashboardUrl(href: string): string {
  const url = new URL('/dashboard#/overview', href)
  url.hostname = 'localhost'
  return url.href
}

/** Stale quota warns for account attention, but is not noisy enough for A1. */
export function accountAttention(account: DashboardAccountsResponse['accounts'][number]): 'bad' | 'warn' | null {
  if (account.github.status === 'missing' || account.copilot.status === 'missing' || account.quota.status === 'unavailable')
    return 'bad'
  return account.copilot.status === 'degraded' || account.quota.status === 'stale' ? 'warn' : null
}

export function accountsAttention(accounts: DashboardAccountsResponse | null): 'bad' | 'warn' | null {
  let worst: 'warn' | null = null
  for (const account of accounts?.accounts ?? []) {
    const attention = accountAttention(account)
    if (attention === 'bad')
      return 'bad'
    worst ??= attention
  }
  return worst
}

function healthIssues(input: IssueInputs, overview: DashboardOverviewResponse, bad: Issue[], warn: Issue[], info: Issue[]): void {
  const { auth, quota, activity } = overview
  const account = auth.accounts.currentAccount
  const premium = quota.premiumInteractions
  const queue = activity.upstreamQueue
  const pending = queue.pending ?? 0
  const maxPending = queue.maxPending ?? 0

  if (auth.github.status === 'missing') {
    bad.push({
      id: 'H1',
      tone: 'bad',
      title: `GitHub isn't signed in for ${account}`,
      body: `Requests can't reach Copilot until this account is authenticated.${input.accountsMode === 'routing' ? '' : ' Run "ghcp auth" in a terminal.'}`,
      actions: [],
    })
  }
  if (auth.copilot.status === 'missing')
    bad.push({ id: 'H2', tone: 'bad', title: `Copilot isn't connected for ${account}`, body: 'No Copilot token is available.', actions: [] })
  if (premium && !premium.unlimited && premium.remaining === 0 && !premium.overagePermitted)
    bad.push({ id: 'Q1', tone: 'bad', title: 'Premium requests are used up', body: quota.resetDate ? `Resets ${formatDate(quota.resetDate)}.` : undefined, actions: [VIEW_QUOTA] })
  if (maxPending > 0 && pending >= maxPending)
    bad.push({ id: 'R3', tone: 'bad', title: 'The upstream queue is full', body: `${pending} of ${maxPending} waiting.`, actions: [] })

  if (auth.copilot.status === 'degraded') {
    const reasons = [auth.copilot.modelsLoaded === false ? 'Models couldn\'t be loaded.' : '', auth.copilot.lastRefreshSucceeded === false ? 'The last token refresh failed.' : '']
    warn.push({ id: 'H3', tone: 'warn', title: 'Copilot is degraded', body: reasons.filter(Boolean).join(' ') || 'Copilot reported a degraded state.', actions: [REFRESH_METADATA] })
  }
  // Q2 applies to low quota without a hard stop, including zero left with overage permitted.
  const premiumTone = quotaTone(premium)
  if (premium && (premiumTone === 'warn' || premiumTone === 'bad') && ((premium.remaining ?? 0) > 0 || premium.overagePermitted)) {
    const resets = quota.resetDate ? ` · resets ${formatDate(quota.resetDate)}` : ''
    warn.push({ id: 'Q2', tone: 'warn', title: 'Premium requests are running low', body: `${formatPercent(premium.percentRemaining)} left${resets}`, actions: [VIEW_QUOTA] })
  }
  if (quota.status === 'unavailable')
    warn.push({ id: 'Q3', tone: 'warn', title: 'Quota couldn\'t be loaded', body: 'ghcp will retry within a minute.', actions: [REFRESH_METADATA] })

  const since = input.now - FIVE_MINUTES
  const failed = sumDelta(input.samples, 'failed', since)
  if (failed >= 3) {
    const completed = sumDelta(input.samples, 'completed', since)
    if (completed > 0 && failed / completed >= 0.2) {
      const start = input.samples.find(sample => sample.t >= since)
      warn.push({
        id: 'R1',
        tone: 'warn',
        title: `${failed} of ${completed} requests in the last 5 min failed`,
        body: start ? `Since ${formatClock(start.t, false)}.` : undefined,
        actions: [],
      })
    }
  }
  const last = input.samples.at(-1)
  const second = input.samples.at(-2)
  const third = input.samples.at(-3)
  if (last && second && third && !last.gap && !second.gap && last.qPending > 0 && second.qPending > 0 && third.qPending > 0)
    warn.push({ id: 'R2', tone: 'warn', title: 'Requests are queueing', body: `${pending} waiting for ${queue.concurrency ?? 0} upstream slots.`, actions: [] })
  if (queue.accountCooldown)
    warn.push({ id: 'R4', tone: 'warn', title: 'Upstream cooldown active', body: 'Copilot asked this account to back off; requests wait automatically.', actions: [] })

  if (quota.status === 'stale')
    info.push({ id: 'Q4', tone: 'info', title: 'Quota may be out of date', body: `Last fetched ${formatDate(quota.fetchedAt)}.`, actions: [] })
  const modelCooldowns = queue.modelCooldowns ?? 0
  if (modelCooldowns > 0)
    info.push({ id: 'R5', tone: 'info', title: `${plural(modelCooldowns, 'model cooldown')} active`, actions: [] })
}

/** Current issues, ordered by severity with connection first. */
export function deriveIssues(input: IssueInputs): Issue[] {
  const bad: Issue[] = []
  const warn: Issue[] = []
  const info: Issue[] = []
  const { connection, overview } = input

  if (connection.state === 'lost')
    bad.push({ id: 'C1', tone: 'bad', title: 'Can\'t reach ghcp', actions: [{ label: 'Retry now', kind: 'retry', scope: 'overview' }] })
  if (connection.state === 'blocked') {
    bad.push({
      id: 'C2',
      tone: 'bad',
      title: 'Access denied',
      body: connection.blockedMessage,
      actions: connection.blockedStatus === 421 ? [{ label: 'Open on localhost', kind: 'link', href: localhostDashboardUrl(input.href) }] : [],
    })
  }

  for (const scope of DATA_SCOPES) {
    const fault = input.faults[scope]
    if (fault) {
      warn.push({
        id: `F1:${scope}`,
        tone: 'warn',
        title: `Couldn't load ${SCOPE_LABEL[scope]}`,
        body: fault.message,
        since: fault.since,
        count: fault.count,
        actions: [{ label: 'Retry', kind: 'retry', scope }],
      })
    }
  }
  const metadata = input.faults.metadata
  if (metadata) {
    warn.push({
      id: 'F2',
      tone: 'warn',
      title: 'Metadata refresh incomplete',
      body: metadata.message,
      since: metadata.since,
      count: metadata.count,
      actions: [{ label: 'Retry refresh', kind: 'refresh' }, { label: 'Dismiss', kind: 'dismiss', id: 'F2' }],
    })
  }

  if (overview)
    healthIssues(input, overview, bad, warn, info)

  const current = overview?.auth.accounts.currentAccount
  const others = input.accounts?.accounts.filter(account => account.name !== current && (accountAttention(account) === 'bad' || account.copilot.status === 'degraded'))
  if (others?.length) {
    const names = others.slice(0, 3).map(account => account.name).join(', ')
    warn.push({
      id: 'A1',
      tone: 'warn',
      title: `${plural(others.length, 'other account')} ${others.length === 1 ? 'needs' : 'need'} attention`,
      body: others.length > 3 ? `${names} +${others.length - 3}` : names,
      actions: [],
      asOf: input.accountsAt ?? undefined,
    })
  }

  const restart = input.restartedAt
  if (restart && input.now - restart.getTime() < FIVE_MINUTES) {
    const id = `P1:${restart.getTime()}`
    if (!input.dismissed.includes(id)) {
      info.push({
        id,
        tone: 'info',
        title: `ghcp restarted at ${formatClock(restart)}`,
        body: 'Live charts started over.',
        actions: [{ label: 'Dismiss', kind: 'dismiss', id }],
      })
    }
  }
  return [...bad, ...warn, ...info]
}

/** Info alone keeps the Issues button quiet. */
export function worstTone(issues: readonly Issue[]): 'bad' | 'warn' | null {
  let worst: 'warn' | null = null
  for (const issue of issues) {
    if (issue.tone === 'bad')
      return 'bad'
    if (issue.tone === 'warn')
      worst = 'warn'
  }
  return worst
}

export function summarySentence(overview: DashboardOverviewResponse | null): { tone: ToneKind, text: string } {
  if (!overview)
    return { tone: 'hollow', text: 'Connecting to ghcp…' }
  const { quota } = overview
  const premium = quota.premiumInteractions
  if (premium?.unlimited)
    return { tone: 'ok', text: 'All normal. Premium requests are unlimited.' }
  if (Number.isFinite(premium?.percentRemaining) && quota.status !== 'not_applicable' && quota.status !== 'unavailable')
    return { tone: 'ok', text: `All normal. ${formatPercent(premium?.percentRemaining)} of premium requests left.` }
  return { tone: 'ok', text: 'All normal.' }
}
