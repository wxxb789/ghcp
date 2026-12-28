<script lang='ts'>
  import { writeShortcutsEnabled } from '../lib/shortcuts.ts'
  import { app } from '../lib/store.svelte.ts'

  const keys = [
    ['1', 'Go to Overview'],
    ['l', 'Turn Live updates on or off'],
    ['?', 'Open this dialog'],
  ]

  let dialog: HTMLDialogElement
  let invoker: HTMLElement | null = null

  $effect(() => {
    if (app.ui.shortcutsOpen && !dialog.open) {
      invoker = document.activeElement instanceof HTMLElement ? document.activeElement : null
      dialog.showModal()
    }
  })

  function onclose() {
    app.ui.shortcutsOpen = false
    const target = invoker?.isConnected && invoker !== document.body ? invoker : document.getElementById('view-h1')
    target?.focus()
  }

  function toggle(event: Event & { currentTarget: HTMLInputElement }) {
    app.prefs.shortcuts = event.currentTarget.checked
    writeShortcutsEnabled(app.prefs.shortcuts)
  }
</script>

<dialog bind:this={dialog} class='dialog' aria-labelledby='shortcuts-h' {onclose}>
  <h2 id='shortcuts-h'>Keyboard shortcuts</h2>
  <div class='shortcut-groups'>
    <label class='check'><input type='checkbox' checked={app.prefs.shortcuts} onchange={toggle} />Single-key shortcuts</label>
    <dl class={['kv', !app.prefs.shortcuts && 'is-off']}>
      {#each keys as [key, action] (key)}
        <div class='kv-row'><dt><kbd>{key}</kbd></dt><dd>{action}</dd></div>
      {/each}
    </dl>
    <p class='placard'>Always on</p>
    <dl class='kv'>
      <div class='kv-row'><dt><kbd>Esc</kbd></dt><dd>Close a popover, the menu or a dialog</dd></div>
    </dl>
  </div>
  <div class='dialog-actions'><button type='button' class='btn secondary' onclick={() => dialog.close()}>Close</button></div>
</dialog>
