<script lang='ts'>
  import type { Snippet } from 'svelte'

  interface Props {
    reason?: string | null
    onclick: () => void
    class?: string
    busy?: boolean
    title?: string
    children: Snippet
  }

  const { reason = null, onclick, class: className = 'secondary', busy = false, title, children }: Props = $props()
  const reasonId = $props.id()

  function click() {
    if (!reason && !busy)
      onclick()
  }
</script>

<button type='button' class='btn {className}' aria-disabled={reason ? 'true' : undefined} aria-busy={busy || undefined} disabled={busy}
        aria-describedby={reason ? reasonId : undefined} title={reason ? undefined : title} onclick={click}>{@render children()}</button>
{#if reason}<p id={reasonId} class='reason'>{reason}</p>{/if}
