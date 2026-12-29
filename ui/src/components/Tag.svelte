<script lang='ts'>
  import type { ToneDomain, ToneKind } from '../lib/tone.ts'
  import { isLoud, statusText, toneOf } from '../lib/tone.ts'
  import Lamp from './Lamp.svelte'

  interface Props {
    value: string
    domain?: ToneDomain
    tone?: ToneKind
    kind?: 'status' | 'outline' | 'mono'
  }

  const { value, domain, tone, kind = 'status' }: Props = $props()
  const resolved = $derived(tone ?? (domain ? toneOf(domain, value) : 'hollow'))
</script>

{#if kind === 'status'}
  <span class={['tag', isLoud(resolved) ? `tag-loud tone-${resolved}` : 'tag-quiet', resolved === 'none' && 'tag-none']}><Lamp tone={resolved} />{statusText(value)}</span>
{:else}
  <span class='tag tag-{kind}'>{value}</span>
{/if}
