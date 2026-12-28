<script lang='ts'>
  interface Props {
    value: number
    label: string
    tone?: 'ok' | 'warn' | 'bad' | null
    class?: string
  }

  const { value, label, tone = null, class: className }: Props = $props()
  const pct = $derived(Math.min(100, Math.max(0, Number.isFinite(value) ? value : 0)))
</script>

<span class={['meter', tone && tone !== 'ok' && `meter-${tone}`, className]} role='meter' aria-valuemin={0} aria-valuemax={100} aria-valuenow={pct} aria-label={label}>
  <svg viewBox='0 0 100 1' preserveAspectRatio='none' aria-hidden='true'><rect width={pct} height='1' /></svg>
</span>
