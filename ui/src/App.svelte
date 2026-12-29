<script lang='ts'>
  import ConfirmDialog from './components/ConfirmDialog.svelte'
  import { navigate } from './lib/router.svelte.ts'
  import { matchShortcut } from './lib/shortcuts.ts'
  import { app, toggleLive } from './lib/store.svelte.ts'
  import Announcer from './shell/Announcer.svelte'
  import ConnectionStrip from './shell/ConnectionStrip.svelte'
  import ContextBar from './shell/ContextBar.svelte'
  import Rail from './shell/Rail.svelte'
  import ShortcutsDialog from './shell/ShortcutsDialog.svelte'
  import TopBar from './shell/TopBar.svelte'
  import Overview from './views/Overview.svelte'

  function onkeydown(event: KeyboardEvent) {
    const action = matchShortcut(event, app.prefs.shortcuts)
    if (!action || action.kind === 'filter')
      return
    event.preventDefault()
    if (action.kind === 'view')
      navigate(action.view)
    else if (action.kind === 'live')
      toggleLive()
    else
      app.ui.shortcutsOpen = true
  }

  // Move focus without replacing the current view hash.
  function skipToContent(event: MouseEvent) {
    event.preventDefault()
    document.getElementById('view-h1')?.focus()
  }
</script>

<svelte:window {onkeydown} />

<a class='skip-link' href='#view-h1' onclick={skipToContent}>Skip to content</a>
<header class='shell'>
  <TopBar />
  <Rail />
</header>
<div class='main-col'>
  <ContextBar />
  <ConnectionStrip />
  <main id='main'><Overview /></main>
</div>
<Announcer />
<ConfirmDialog />
<ShortcutsDialog />
