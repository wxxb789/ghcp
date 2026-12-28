<script lang='ts'>
  import Icon from '../components/Icon.svelte'
  import { router, VIEW_LABEL } from '../lib/router.svelte.ts'
  import { drawer, isCompactChrome } from './compact.svelte.ts'
  import ContextBar from './ContextBar.svelte'
  import IssuesButton from './IssuesButton.svelte'
  import LiveToggle from './LiveToggle.svelte'
</script>

{#if isCompactChrome()}
  <div class='topbar'>
    <button id='menu-button' type='button' class='btn ghost icon-btn' aria-label='Menu' aria-expanded={drawer.open} aria-controls='rail' onclick={() => drawer.open = !drawer.open}>
      <Icon name='menu' />
    </button>
    <p class='brand'><Icon name='mark' /><span class='brand-name'>ghcp</span></p>
    <span class='topbar-view'>{VIEW_LABEL[router.view]}</span>
    <IssuesButton />
    <LiveToggle compact />
  </div>
  <ContextBar compact />
{/if}
