<script lang='ts'>
  import { formatClock } from '../lib/format.ts'
  import { router, VIEW_LABEL } from '../lib/router.svelte.ts'
  import { app } from '../lib/store.svelte.ts'
  import { isCompactChrome } from './compact.svelte.ts'
  import IssuesButton from './IssuesButton.svelte'
  import RefreshMetadata from './RefreshMetadata.svelte'

  const { compact = false }: { compact?: boolean } = $props()
  const accounts = $derived(app.data.overview?.auth.accounts)
  const account = $derived(accounts?.currentAccount || accounts?.defaultAccount || '—')
  const updatedAt = $derived(app.loadedAt.overview)
  const rtt = $derived(app.connection.state === 'connected' && app.connection.rttMs !== null ? `${app.connection.rttMs} ms` : undefined)
  const restarted = $derived(app.restartedAt && updatedAt && updatedAt.getTime() - app.restartedAt.getTime() < 60_000 ? app.restartedAt : null)
</script>

{#if compact || !isCompactChrome()}
  <div class='context' class:compact role='group' aria-label='Page context'>
    {#if !compact}<span class='context-view'>{VIEW_LABEL[router.view]}</span>{/if}
    <p class='context-left'>
      <span class='muted'>Viewing</span>
      <span class='mono truncate' title={location.host}>{account}</span>
      {#if accounts?.currentAccount && accounts.currentAccount !== accounts.defaultAccount}<span class='context-note'>· not default</span>{/if}
    </p>
    <p class='context-right' title={rtt}>
      {#if app.busy.metadata}Refreshing metadata…
      {:else if restarted}Restarted {formatClock(restarted)}
      {:else if updatedAt}Updated {formatClock(updatedAt)}
      {/if}
    </p>
    <div class='context-refresh'><RefreshMetadata /></div>
    {#if !compact}<IssuesButton />{/if}
  </div>
{/if}

<style>
  .context {
    flex-wrap: wrap;
    height: auto;
    min-height: 40px;
    padding-block: var(--s-1);
  }

  .context.compact { position: static; }
  .context-view { font-weight: 600; }
  .context-left { flex-basis: 8rem; }
  .context-refresh { min-width: 0; max-width: 100%; }
  .context-refresh :global(p) { display: block; white-space: normal; overflow-wrap: anywhere; }

  @media (max-width: 560px) {
    .context { gap: var(--s-1) var(--s-2); }
    .context-refresh { flex-basis: 100%; }
  }
</style>
