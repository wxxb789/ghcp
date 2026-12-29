<script lang='ts'>
  import type { CloseFocus } from './IssuesPopover.svelte'
  import Icon from '../components/Icon.svelte'
  import { health } from '../lib/health.svelte.ts'
  import { plural } from '../lib/format.ts'
  import { app } from '../lib/store.svelte.ts'
  import IssuesPopover from './IssuesPopover.svelte'

  let button = $state<HTMLButtonElement>()
  const loud = $derived.by(() => {
    let count = 0
    for (const issue of health.issues) {
      if (issue.tone !== 'info')
        count++
    }
    return count
  })
  const connectionLabel = $derived(app.connection.state === 'lost' ? 'Connection lost' : app.connection.state === 'blocked' ? 'Access denied' : '')
  const others = $derived(connectionLabel ? loud - 1 : loud)
  const label = $derived(others > 0 ? (connectionLabel ? `${connectionLabel} · ` : '') + plural(others, 'issue') : connectionLabel || 'No issues')

  function close(focus: CloseFocus = 'invoker') {
    app.ui.issuesOpen = false
    if (focus === 'invoker')
      button?.focus()
    else if (focus === 'view')
      document.getElementById('view-h1')?.focus({ preventScroll: true })
    else
      setTimeout(() => {
        if (document.activeElement === document.body)
          button?.focus()
      }, 0)
  }
</script>

<div class='issues-anchor'>
  <button bind:this={button} type='button' class={['btn', 'issues-btn', health.worst ? `tone-${health.worst}` : 'ghost']}
          aria-expanded={app.ui.issuesOpen} aria-controls={app.ui.issuesOpen ? 'issues-popover' : undefined} onclick={() => app.ui.issuesOpen = !app.ui.issuesOpen}>
    <Icon name={!health.worst ? 'check' : health.worst === 'bad' ? 'x' : 'triangle'} />
    <span class='issues-label'>{label}</span>
    {#if others > 0}<span class='issues-count' aria-hidden='true'>{others}</span>{/if}
  </button>
  {#if app.ui.issuesOpen && button}<IssuesPopover {button} onclose={close} />{/if}
</div>
