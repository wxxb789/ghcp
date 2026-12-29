<script lang='ts'>
  import Panel from '../../components/Panel.svelte'
  import StatusText from '../../components/StatusText.svelte'
  import { addForm, startDeviceAuth } from '../../lib/device-auth.svelte.ts'
  import { clientBaseUrl } from '../../lib/redirect.ts'
  import { app } from '../../lib/store.svelte.ts'
  import DeviceCode from './DeviceCode.svelte'

  // The lock is store-owned: fields stay disabled from submit until a terminal state or a poll error.
  const locked = $derived(app.deviceAuth.busy)

  // One-way values plus input handlers (no `bind:value`): keeps the input-binding runtime out of the bundle.
  function onNameInput(event: Event & { currentTarget: HTMLInputElement }) {
    addForm.name = event.currentTarget.value
    if (!addForm.hostnameDirty)
      addForm.hostname = addForm.name ? `${addForm.name.toLowerCase()}.localhost` : ''
  }

  function onsubmit(event: SubmitEvent) {
    event.preventDefault()
    void startDeviceAuth({ accountName: addForm.name, hostname: addForm.hostname, gheDomain: addForm.gheDomain })
  }
</script>

<Panel title='Add GitHub account' id='add'>
  <div class='stack'>
    <form id='account-add-form' class='stack' {onsubmit}>
      <fieldset class='form-grid' disabled={locked}>
        <label class='field'>
          Name
          <input id='account-name' class='mono input' required maxlength='64' autocomplete='off' value={addForm.name} oninput={onNameInput} />
        </label>
        <!-- The help sits outside the label so it describes the input without joining its name. -->
        <div class='field'>
          <label class='field'>
            Hostname
            <input id='account-hostname' class='mono input' required maxlength='253' placeholder='account.localhost' autocomplete='off' aria-describedby={addForm.hostname ? 'account-hostname-help' : undefined}
                   value={addForm.hostname} oninput={(event) => {
                     addForm.hostname = event.currentTarget.value
                     addForm.hostnameDirty = true
                   }} />
          </label>
          {#if addForm.hostname}<p id='account-hostname-help' class='help'>Client base URL: <span class='mono'>{clientBaseUrl(addForm.hostname)}</span></p>{/if}
        </div>
        <label class='field full'>
          <span>GHE tenant <span class='optional'>(optional)</span></span>
          <input id='account-ghe' class='mono input' placeholder='company.ghe.com' autocomplete='off' value={addForm.gheDomain} oninput={event => addForm.gheDomain = event.currentTarget.value} />
        </label>
        <div class='full row submit-row'>
          <button type='submit' class='btn primary' aria-busy={locked || undefined}>Authenticate with GitHub</button>
          <StatusText id='account-add-status' line={addForm.status} />
        </div>
      </fieldset>
    </form>
    {#if app.deviceAuth.session}<DeviceCode session={app.deviceAuth.session} live={locked} />{/if}
  </div>
</Panel>

<style>
  fieldset { min-width: 0; margin: 0; padding: 0; border: 0; }
  .form-grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: var(--s-3) var(--s-4); }
  .field { display: grid; gap: var(--s-1); min-width: 0; font-size: 12px; line-height: 16px; color: var(--text-2); }
  .field.full, .submit-row { grid-column: 1 / -1; }
  .optional { color: var(--text-3); }
  .input { width: 100%; height: 32px; padding: 0 10px; background: var(--bg-0); color: var(--text-1); border: 1px solid var(--line-control); border-radius: var(--r-2); }
  .input:focus-visible { outline-offset: 0; }
  .submit-row > :global(.status-line) { flex: 1 1 12rem; min-width: 0; }
  @media (max-width: 640px) {
    .form-grid { grid-template-columns: minmax(0, 1fr); }
  }
</style>
