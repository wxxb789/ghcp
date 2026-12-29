<script lang='ts'>
  import { formatNumber } from '../lib/format.ts'

  interface Props {
    runs: Array<Array<[number, number]>>
    second?: Array<Array<[number, number]>>
    label?: string
    minutes?: number
    id?: string
  }

  const { runs, second = [], label, minutes = 0, id }: Props = $props()
  const trend = $derived.by(() => {
    let count = 0
    let low = Infinity
    let high = -Infinity
    let now = 0
    for (const run of runs) {
      for (const point of run) {
        now = point[1]
        low = Math.min(low, now)
        high = Math.max(high, now)
        count++
      }
    }
    return { count, low, high, now }
  })
  const max = $derived.by(() => {
    let maximum = Math.max(1, trend.high)
    for (const run of second)
      for (const point of run)
        maximum = Math.max(maximum, point[1])
    return maximum
  })
  const y = (value: number) => 23 - (value / max) * 22
  const points = (run: Array<[number, number]>) => run.map(([x, value]) => `${x.toFixed(1)},${y(value).toFixed(1)}`).join(' ')
  const end = $derived(runs.at(-1)?.at(-1))
</script>

<svg class='spark' viewBox='0 0 180 24' preserveAspectRatio='none' aria-hidden='true'>
  <line class={['spark-base', trend.count < 2 && 'spark-empty']} x1='0' y1='23.5' x2='180' y2='23.5' />
  {#if trend.count >= 2}
    {#each second as run, index (index)}<polyline class='spark-second' points={points(run)} />{/each}
    {#each runs as run, index (index)}<polyline class='spark-line' points={points(run)} />{/each}
    {#if end}<line class='spark-dot' x1={end[0]} y1={y(end[1])} x2={end[0]} y2={y(end[1])} />{/if}
  {/if}
</svg>
{#if label && trend.count}
  <span {id} class='sr-only'>{label}, {minutes >= 1 ? `last ${minutes} min` : 'last minute'}: low {formatNumber(trend.low)}, high {formatNumber(trend.high)}, now {formatNumber(trend.now)}.</span>
{/if}
