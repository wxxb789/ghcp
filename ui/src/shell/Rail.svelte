<script lang='ts'>
  import Icon from '../components/Icon.svelte'
  import { buildHash, revisit, router, VIEW_LABEL, VIEWS } from '../lib/router.svelte.ts'
  import { app } from '../lib/store.svelte.ts'
  import { closeDrawer, drawer, isCompactChrome } from './compact.svelte.ts'
  import LiveToggle from './LiveToggle.svelte'
  import StatusList from './StatusList.svelte'
  import ThemeSwitch from './ThemeSwitch.svelte'

  let rail: HTMLElement
  const compact = $derived(isCompactChrome())

  $effect(() => {
    if (!compact)
      closeDrawer()
    else if (drawer.open)
      rail.querySelector('a')?.focus()
  })

  function follow(event: MouseEvent, hash: string) {
    if (event.button !== 0 || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey)
      return
    const wasOpen = drawer.open
    closeDrawer()
    if (revisit(hash))
      event.preventDefault()
    else if (wasOpen)
      document.getElementById('view-h1')?.focus({ preventScroll: true })
  }

  function onpointerdown(event: PointerEvent) {
    const target = event.target
    if (drawer.open && !app.ui.shortcutsOpen && target instanceof Node && !rail.contains(target) && !document.getElementById('menu-button')?.contains(target))
      closeDrawer(true)
  }

  function onfocusin(event: FocusEvent) {
    const target = event.target
    if (drawer.open && !app.ui.shortcutsOpen && target instanceof Node && !rail.contains(target) && target !== document.getElementById('menu-button'))
      closeDrawer()
  }

  function onkeydown(event: KeyboardEvent) {
    if (event.key === 'Escape' && !event.defaultPrevented && !app.ui.shortcutsOpen)
      closeDrawer(true)
  }
</script>

<svelte:document {onpointerdown} {onfocusin} {onkeydown} />

<div bind:this={rail} id='rail' class={['rail', drawer.open && 'open']} hidden={compact && !drawer.open}>
  <p class='brand'>
    <Icon name='mark' /><span class='brand-name'>ghcp</span>
    {#if app.data.overview}<span class='brand-version'>v{app.data.overview.version}</span>{/if}
  </p>
  <nav aria-label='Dashboard views'>
    <p class='placard'>Monitor</p>
    {#each VIEWS as view, index (view)}
      {@const hash = buildHash(view)}
      {@const key = app.prefs.shortcuts ? String(index + 1) : undefined}
      <a href={hash} class='nav-item' aria-current={router.view === view ? 'page' : undefined} aria-keyshortcuts={key} onclick={event => follow(event, hash)}>
        <Icon name={view} /><span class='nav-label'>{VIEW_LABEL[view]}</span>
        {#if key}<kbd aria-hidden='true'>{key}</kbd>{/if}
      </a>
    {/each}
  </nav>
  <StatusList />
  <div class='rail-foot'>
    {#if !compact}<div class='rail-group rail-live'><LiveToggle /></div>{/if}
    <div class='rail-group'>
      <ThemeSwitch />
      <button type='button' class='btn ghost full' aria-keyshortcuts={app.prefs.shortcuts ? '?' : undefined} onclick={() => app.ui.shortcutsOpen = true}>
        <Icon name='keyboard' />Keyboard shortcuts{#if app.prefs.shortcuts}<kbd aria-hidden='true'>?</kbd>{/if}
      </button>
    </div>
  </div>
</div>
