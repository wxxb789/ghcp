<script lang='ts'>
  import Lamp from '../components/Lamp.svelte'
  import { app, toggleLive } from '../lib/store.svelte.ts'

  const { compact = false }: { compact?: boolean } = $props()
  const state = $derived(app.connection.state)
  const tone = $derived(!app.live || state === 'connecting' ? 'hollow' : state === 'connected' ? 'ok' : 'bad')
</script>

<button type='button' class={['btn', 'live', compact ? 'ghost' : 'secondary']} aria-pressed={app.live} aria-keyshortcuts={app.prefs.shortcuts ? 'l' : undefined} onclick={toggleLive}>
  <Lamp {tone} />
  <span class='live-label'>{app.live ? 'Live' : 'Paused'}</span>
</button>
