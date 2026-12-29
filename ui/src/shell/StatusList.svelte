<script lang='ts'>
  import type { ToneKind } from '../lib/tone.ts'
  import Lamp from '../components/Lamp.svelte'
  import { clock, useClock } from '../lib/clock.svelte.ts'
  import { formatCooldowns, formatDuration, formatPercent } from '../lib/format.ts'
  import { app } from '../lib/store.svelte.ts'
  import { quotaTone, statusText, toneOf } from '../lib/tone.ts'

  interface Row { label: string, value: string, tone: ToneKind }

  $effect(() => {
    if (app.live && app.connection.state === 'lost')
      return useClock()
  })

  const connection = $derived.by((): Row => {
    const { state, rttMs, lostSince } = app.connection
    const row = (value: string, tone: ToneKind): Row => ({ label: 'Connection', value, tone })
    if (state === 'blocked')
      return row('access denied', 'bad')
    if (!app.live)
      return row('paused', 'hollow')
    if (state === 'lost')
      return row(`lost ${formatDuration(Math.max(0, clock.now - (lostSince?.getTime() ?? clock.now)))}`, 'bad')
    if (state === 'connecting')
      return row('connecting', 'hollow')
    return state === 'reconnecting' ? row('retrying', 'warn') : row(`2 s · ${rttMs ?? '—'} ms`, 'ok')
  })

  const rows = $derived.by((): Row[] => {
    const overview = app.data.overview
    if (!overview)
      return ['Upstream', 'Copilot', 'Premium quota', 'Queue', 'Cooldown'].map(label => ({ label, value: '—', tone: 'hollow' }))

    const { auth, quota, activity } = overview
    const queue = activity.upstreamQueue
    const pending = queue.pending ?? 0
    const maxPending = queue.maxPending ?? 0
    const premium = quota.premiumInteractions
    const quotaStatus = quota.status === 'ok' && !premium ? 'unavailable' : quota.status
    const quotaRow: Row = quotaStatus === 'ok' && premium
      ? { label: 'Premium quota', value: premium.unlimited ? 'unlimited' : formatPercent(premium.percentRemaining), tone: quotaTone(premium) ?? 'hollow' }
      : { label: 'Premium quota', value: statusText(quotaStatus), tone: toneOf('health', quotaStatus) }
    const cooldowns = formatCooldowns(queue)

    return [
      { label: 'Upstream', value: 'GitHub', tone: 'hollow' },
      { label: 'GitHub', value: statusText(auth.github.status), tone: toneOf('health', auth.github.status) },
      { label: 'Copilot', value: statusText(auth.copilot.status), tone: toneOf('health', auth.copilot.status) },
      quotaRow,
      { label: 'Queue', value: `${queue.active ?? 0} / ${queue.concurrency ?? 0} · ${pending} pending`, tone: maxPending > 0 && pending >= maxPending ? 'bad' : pending > 0 ? 'warn' : 'ok' },
      { label: 'Cooldown', value: cooldowns, tone: cooldowns === 'none' ? 'hollow' : 'warn' },
    ]
  })
</script>

<section class='status' aria-labelledby='status-h'>
  <h2 id='status-h' class='sr-only'>System status</h2>
  <dl>
    {#each [connection, ...rows] as row (row.label)}
      <div class='status-row'><dt><Lamp tone={row.tone} />{row.label}</dt><dd title={row.value}>{row.value}</dd></div>
    {/each}
  </dl>
</section>
