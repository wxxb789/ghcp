<script lang='ts'>
  import { localhostDashboardUrl } from '../lib/insights.ts'
  import { retryScope } from '../lib/poller.svelte.ts'
  import { app } from '../lib/store.svelte.ts'

  const connection = app.connection
  const down = $derived(connection.state === 'lost' || connection.state === 'blocked')
</script>

<div class={['connection-strip', !down && 'quiet']} role='group' aria-label='Connection'>
  {#if connection.state === 'lost'}
    <p>Can't reach ghcp — {app.live ? 'retrying every 2 s' : 'Live is paused'}</p>
    <button type='button' class='btn ghost sm' onclick={() => retryScope('overview')}>Retry now</button>
  {:else if connection.state === 'blocked'}
    <p>
      Access denied — {connection.blockedMessage}
      {#if connection.blockedStatus === 421}<a href={localhostDashboardUrl(location.href)}>Open on localhost</a>{/if}
    </p>
  {:else if connection.state === 'connecting'}
    <p>Connecting to ghcp…</p>
  {:else if connection.state === 'reconnecting'}
    <p>{app.live ? 'Reconnecting to ghcp…' : 'Live is paused'}</p>
  {:else}
    <p>Connected{app.live ? '' : ' · Live is paused'}</p>
  {/if}
</div>

<style>
  .quiet {
    background: var(--bg-0);
    color: var(--text-2);
    border-color: var(--line);
  }
</style>
