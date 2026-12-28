<script lang='ts'>
  import type { DashboardOverviewResponse } from '@contract'
  import type { SampleKey } from '../../lib/samples.ts'
  import MicroBars from '../../components/MicroBars.svelte'
  import Nil from '../../components/Nil.svelte'
  import Skeleton from '../../components/Skeleton.svelte'
  import Sparkline from '../../components/Sparkline.svelte'
  import Tag from '../../components/Tag.svelte'
  import { formatDuration, formatNumber, formatPercent } from '../../lib/format.ts'
  import { buckets, failureRate, peak, premiumUsed, sinceOpen, sparkRuns, sumDelta, throughput, windowMinutes } from '../../lib/samples.ts'
  import { app, samples } from '../../lib/store.svelte.ts'

  const { overview, stale }: { overview: DashboardOverviewResponse | null, stale: boolean } = $props()

  const activity = $derived(overview?.activity)
  const queue = $derived(activity?.upstreamQueue)
  const list = $derived(samples.list)
  const latest = $derived(list.at(-1))
  // Keep the charts anchored to the last sample so they freeze while Live is off.
  const now = $derived(latest?.t ?? 0)
  const span = $derived(windowMinutes(list))
  const minutes = $derived(span || '<1')
  const rate = $derived(throughput(list, now))
  const used = $derived(premiumUsed(list))

  const rose = (key: SampleKey, tone: string) => sumDelta(list, key, now - 300_000) > 0 && tone
  const sinceOpenText = (key: SampleKey) => {
    const count = sinceOpen(samples.first, latest, key) ?? 0
    return count > 0 ? `+${formatNumber(count)} since open` : ''
  }
</script>

{#snippet head(label: string, value: string, sub: string, rise?: string | false)}
  <span class='placard'>{label}</span>
  {#if overview}
    <span class={['readout', rise]}>{value}</span>
    <span class='tile-sub'>{sub}</span>
  {:else}
    <span class='readout muted'>—</span>
    <Skeleton />
  {/if}
{/snippet}

<div class='panel'>
  <div class='cluster' role='group' aria-label='Runtime summary' aria-busy={!overview}>
    <div class='tile'>
      {@render head('Uptime', formatDuration(overview?.uptimeMs), '')}
    </div>
    <div class='tile'>
      {@render head('Active', formatNumber(activity?.activeRequests), list.length < 2 ? 'collecting…' : `peak ${formatNumber(peak(list, 'active') ?? 0)} · ${minutes} min`)}
      <Sparkline runs={sparkRuns(list, 'active', now)} label='Active' minutes={span} />
    </div>
    <div class='tile'>
      {@render head('Completed', formatNumber(activity?.completed), `incl. ${formatNumber(activity?.failed)} failed`)}
      <MicroBars buckets={buckets(list, 'completed', now)} />
    </div>
    <div class='tile'>
      {@render head('Failed', formatNumber(activity?.failed), sinceOpenText('failed'), rose('failed', 'fg-bad'))}
      <MicroBars buckets={buckets(list, 'failed', now)} tone='bad' />
    </div>
    <div class='tile'>
      {@render head('Aborted', formatNumber(activity?.aborted), sinceOpenText('aborted'), rose('aborted', 'fg-warn'))}
      <MicroBars buckets={buckets(list, 'aborted', now)} tone='warn' />
    </div>
    <div class='tile'>
      {@render head('Queue', `${formatNumber(queue?.active)} / ${formatNumber(queue?.concurrency)}`, `${formatNumber(queue?.pending)} pending · max ${formatNumber(queue?.maxPending)}`)}
      <Sparkline runs={sparkRuns(list, 'qActive', now)} second={sparkRuns(list, 'qPending', now)} label='Queue' minutes={span} />
    </div>
  </div>
  <div class='derived'>
    <p class='end'>{#if stale}<Tag value='stale' tone='warn' />{/if} {app.live ? `since page open · ${minutes} min` : 'Live is paused'}</p>
    <p><span class='placard'>Throughput</span> {#if rate === null}<Nil /> <span class='muted'>collecting…</span>{:else}{formatNumber(Math.round(rate * 10) / 10)} /min{/if}</p>
    <p><span class='placard'>Failure rate</span> {formatPercent(failureRate(list) ?? undefined)}</p>
    {#if used}<p><span class='placard'>Premium used</span> {formatNumber(used)}</p>{/if}
  </div>
</div>

<style>
  .derived p { font-variant-numeric: tabular-nums; }
  .derived .placard { margin-right: var(--s-1); }
</style>
