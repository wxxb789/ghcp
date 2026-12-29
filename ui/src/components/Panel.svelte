<script lang='ts'>
  import type { Snippet } from 'svelte'
  import type { DataScope } from '../lib/store.svelte.ts'
  import FaultStrip from './FaultStrip.svelte'

  interface Props {
    title: string
    id?: string
    headingId?: string
    flush?: boolean
    scope?: DataScope
    class?: string
    meta?: Snippet
    actions?: Snippet
    children: Snippet
  }

  const { title, id, headingId, flush = false, scope, class: className, meta, actions, children }: Props = $props()
  const uid = $props.id()
  const hid = $derived(headingId ?? `${id ?? uid}-h`)
</script>

<section {id} class={['panel', flush && 'panel-flush', className]} aria-labelledby={hid}>
  <header class='panel-head'>
    <h2 id={hid} tabindex='-1'>{title}</h2>
    <div class='panel-meta'>{@render meta?.()}</div>
    {#if actions}<div class='panel-actions'>{@render actions()}</div>{/if}
  </header>
  {#if scope}<FaultStrip {scope} />{/if}
  <div class='panel-body'>{@render children()}</div>
</section>
