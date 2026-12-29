<script lang='ts' module>
  export type CloseFocus = 'invoker' | 'view' | 'outside'
</script>

<script lang='ts'>
  import IssueRow from '../components/IssueRow.svelte'
  import { health } from '../lib/health.svelte.ts'

  const { button, onclose }: { button: HTMLElement, onclose: (focus?: CloseFocus) => void } = $props()
  let popover: HTMLElement

  $effect(() => {
    (popover.querySelector<HTMLElement>('.issue .btn')
      ?? popover.querySelector<HTMLElement>('.issue')
      ?? popover).focus()
  })

  function onpointerdown(event: PointerEvent) {
    if (event.target instanceof Node && !popover.contains(event.target) && !button.contains(event.target))
      onclose('outside')
  }

  function onkeydown(event: KeyboardEvent) {
    const target = event.target
    if (event.key === 'Escape' && target instanceof Node && (target === document.body || popover.contains(target) || button.contains(target))) {
      event.preventDefault()
      onclose()
    }
  }
</script>

<svelte:document {onpointerdown} {onkeydown} />

<div bind:this={popover} id='issues-popover' class='popover' role='dialog' aria-label='Issues' tabindex='-1'>
  {#if health.issues.length}
    <ul class='issue-list'>
      {#each health.issues as issue (issue.id)}
        <IssueRow {issue} onaction={action => onclose(action.kind === 'link' ? 'view' : 'invoker')} />
      {/each}
    </ul>
  {:else}
    <p class='popover-empty'>No issues.</p>
  {/if}
</div>
