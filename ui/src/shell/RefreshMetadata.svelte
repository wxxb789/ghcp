<script lang='ts'>
  import Icon from '../components/Icon.svelte'
  import ReasonButton from '../components/ReasonButton.svelte'
  import { refreshMetadata } from '../lib/poller.svelte.ts'
  import { app, faults, metadataUnavailableReason } from '../lib/store.svelte.ts'
</script>

<ReasonButton class='secondary' reason={metadataUnavailableReason()} busy={app.busy.metadata}
              title='Re-fetch GitHub identity, quota and models from upstream for every account.' onclick={refreshMetadata}>
  <Icon name='refresh' />Refresh metadata
</ReasonButton>
{#if faults.metadata}<p class='status-line is-error'>{faults.metadata.message}</p>{/if}
