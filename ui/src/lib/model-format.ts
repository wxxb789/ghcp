import type { DashboardModelsResponse } from '@contract'

export type DashboardModel = DashboardModelsResponse['models'][number]
type TokenPrices = NonNullable<NonNullable<DashboardModel['upstream']['billing']>['tokenPrices']>
type TokenPriceTier = TokenPrices['default']

const usdFormat = new Intl.NumberFormat('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 6 })
const TSV_BREAK_RE = /[\t\r\n]+/g
const formatTsvNumber = (value: number | undefined) => value !== undefined && Number.isFinite(value) ? new Intl.NumberFormat().format(value) : '-'

/** A string field the wire types as `unknown`; empty when absent. */
export const text = (value: unknown): string => typeof value === 'string' ? value : typeof value === 'number' ? String(value) : ''

function priceRows(tier: TokenPriceTier): [string, string][] {
  const image = (tier.imageInput ?? 0) > 0 || (tier.imageOutput ?? 0) > 0
  const rates = [
    [image ? 'text in' : 'in', tier.input],
    ['out', image && tier.output === 0 ? undefined : tier.output],
    ['cache', tier.cacheRead || undefined],
    ['write', tier.cacheWrite || undefined],
    ['img in', tier.imageInput || undefined],
    ['img out', tier.imageOutput || undefined],
  ] as const
  if (!rates.some(([, rate]) => rate != null && rate > 0))
    return [['Included', '']]
  return rates.flatMap(([label, rate]) => rate == null ? [] : [[label, `$${usdFormat.format(rate)}`] as [string, string]])
}

/** Price groups per model: the default tier plus the long-context tier with its threshold heading. */
export function modelPriceGroups(model: DashboardModel): Array<{ heading: string, rows: [string, string][] }> {
  const prices = model.upstream.billing?.tokenPrices
  if (!prices)
    return []

  const groups = [{ heading: '', rows: priceRows(prices.default) }]
  if (prices.longContext) {
    const threshold = prices.default.maxPromptTokens ?? undefined
    const heading = threshold === undefined
      ? 'Long context'
      : `>${threshold >= 1000 && threshold % 1000 === 0 ? `${threshold / 1000}k` : new Intl.NumberFormat().format(threshold)}`
    groups.push({ heading, rows: priceRows(prices.longContext) })
  }
  return groups
}

/** Capability names: every supported flag or non-empty list in the wire order. */
export function modelCapabilities(model: DashboardModel): string[] {
  const supports = model.upstream.capabilities.supports
  return Object.keys(supports).filter((key) => {
    const value = supports[key as keyof typeof supports]
    return value === true || (Array.isArray(value) && value.length > 0)
  })
}

/** Proxy compatibility lines, mirroring the reference wording for the fields the wire carries. */
export function modelCompatibilityLines(model: DashboardModel): string[] {
  const effective = model.effective
  if (effective.defaultMessagesStrategy === 'unavailable') {
    const endpoints = model.upstream.endpoints
    return [
      `images generations ${endpoints.includes('/v1/images/generations') ? 'available' : 'unavailable'}`,
      `images edits ${endpoints.includes('/v1/images/edits') ? 'available' : 'unavailable'}`,
    ]
  }
  const responses = effective.defaultResponsesStrategy === 'responses-passthrough'
    ? 'native'
    : effective.defaultResponsesStrategy === 'responses-chat-completions' ? 'via Chat Completions' : 'unavailable'
  return [
    `responses ${responses}`,
    `structured ${effective.messagesStructuredOutput ? 'yes' : 'no'}`,
    `output_config ${effective.outputConfig ? 'yes' : 'no'}`,
    `chat tokens ${effective.chatTokenParameter}`,
    effective.responsesParameterFilters.length ? `filters ${effective.responsesParameterFilters.join(',')}` : 'filters none',
    effective.contextManagement ? 'context managed' : 'context passthrough',
  ]
}

/** Line 2 of the Model cell: the name unless it repeats the id, the vendor only when ungrouped, then the version. */
export function modelDetailText(model: DashboardModel, grouped: boolean): { name: string, rest: string } {
  const id = text(model.id)
  const name = text(model.name)
  const version = text(model.version)
  const vendor = text(model.vendor)
  const shownName = name.toLowerCase() === id.toLowerCase() ? '' : name
  const rest = [!grouped && vendor, version].filter(Boolean).join(' · ')
  return { name: shownName, rest: rest && (shownName || model.preview ? ` · ${rest}` : rest) }
}

const tsvCell = (value: unknown) => String(value ?? '').replace(TSV_BREAK_RE, ' ').trim()
const TSV_HEADER = ['Model ID', 'Model Name', 'Vendor', 'Version', 'Messages Route', 'Upstream Endpoints', 'Limits', 'Price (USD / 1M tokens)', 'Capabilities', 'Proxy Compatibility']

function modelLimitCells(model: DashboardModel): string {
  const limits = model.upstream.capabilities.limits
  return [limits.max_context_window_tokens, limits.max_prompt_tokens, limits.max_output_tokens]
    .map(value => typeof value === 'number' ? formatTsvNumber(value) : '-')
    .map((value, index) => `${['context', 'prompt', 'output'][index]} ${value}`)
    .join('; ')
}

/** Clipboard export: the endpoint that serves the selected target's catalog, then one TSV row per model. */
export function modelsTsv(models: DashboardModel[], origin: string): string {
  const rows = [...models]
    .sort((left, right) => text(left.name || left.id).localeCompare(text(right.name || right.id)))
    .map(model => [
      text(model.id),
      `${text(model.name)}${model.preview ? ' / preview' : ''}`,
      text(model.vendor),
      text(model.version),
      model.effective.defaultMessagesStrategy,
      model.upstream.endpoints.join(', ') || '-',
      modelLimitCells(model),
      modelPriceGroups(model).map(({ heading, rows }) => {
        const rates = rows.map(([label, price]) => price ? `${label} ${price}` : label).join('; ')
        return heading ? `${heading}: ${rates}` : rates
      }).join(' | ') || '-',
      modelCapabilities(model).join(', ') || '-',
      modelCompatibilityLines(model).join('; '),
    ].map(tsvCell).join('\t'))
  return [`Endpoint: ${origin}/v1`, TSV_HEADER.join('\t'), ...rows].join('\n')
}
