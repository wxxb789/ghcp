<script lang='ts'>
  import type { DashboardM365Response } from '@contract'
  import type { DashboardM365Account } from '../../lib/m365-actions.svelte.ts'
  import type { M365ReadinessLine } from '../../lib/store.svelte.ts'
  import CodeBlock from '../../components/CodeBlock.svelte'
  import Icon from '../../components/Icon.svelte'
  import Lamp from '../../components/Lamp.svelte'
  import Panel from '../../components/Panel.svelte'
  import ReasonButton from '../../components/ReasonButton.svelte'
  import StatusText from '../../components/StatusText.svelte'
  import Tag from '../../components/Tag.svelte'
  import { removeTarget } from '../../lib/account-actions.svelte.ts'
  import {
    m365AccountCandidates,
    m365EndpointOptions,
    m365EndpointStatus,
    m365OnboardingAvailable,
    m365RegisterAccount,
    m365SelectedAccount,
    m365TargetAction,
    registerM365,
    saveM365Endpoint,
    saveM365Hostname,
    selectM365Account,
    signInM365,
  } from '../../lib/m365-actions.svelte.ts'
  import { loadM365, m365StatusText, probeM365 } from '../../lib/m365-load.svelte.ts'
  import { formatClock } from '../../lib/format.ts'
  import { app } from '../../lib/store.svelte.ts'

  const m365 = app.m365
  const busy = app.busy
  const view = $derived(m365.view)
  const onboarding = $derived(m365OnboardingAvailable())
  /** Endpoint + register share one lock so only one target mutation runs at a time. */
  const locked = $derived(!onboarding || busy.m365Target)
  const endpoints = $derived(m365EndpointOptions())
  const brokerAccounts = $derived(m365.probe?.accounts ?? [])
  const registerAccount = $derived(m365RegisterAccount())
  const candidates = $derived(m365AccountCandidates())
  const selectedAccount = $derived(m365SelectedAccount(candidates))
  const unavailable = $derived(view?.availability?.status === 'unavailable')
  const routing = $derived(view?.routing ?? [])
  const removeReason = $derived(routing.length <= 1
    ? 'The M365 target is the only target and cannot be removed.'
    : routing.some(row => row.kind === 'm365' && row.isDefault) ? 'Choose another default target before removing the M365 target.' : null)
  /**
   * The resting text repeats the header tag, so it stays in the live region but takes no row while
   * progress, outcomes, errors and the onboarding reason stay visible.
   */
  const statusResting = $derived(!!view && m365.status.tone === '' && (view.registered || onboarding) && m365.status.text === m365StatusText(view))

  function summaryParts(state: DashboardM365Response): string[] {
    const parts: string[] = []
    if (state.username)
      parts.push(state.username)
    else if (state.account)
      parts.push(state.account.includes('@') ? state.account : `account ${state.account.slice(0, 12)}…`)
    parts.push(`${state.modelCount} models`)
    if (state.tokenExpiresAt)
      parts.push(`token until ${formatClock(state.tokenExpiresAt, false)}`)
    return parts
  }

  const accountLabel = (account: DashboardM365Account) => `${account.upn || 'Email unavailable'} — ${account.homeAccountId.slice(0, 12)}… (${account.environment})`

  /** Every form handler prevents the default submission (`form-action 'none'`). */
  const submit = (action: () => unknown) => (event: SubmitEvent) => {
    event.preventDefault()
    void action()
  }

  async function removeM365() {
    if (!view?.registered)
      return
    await removeTarget({ name: 'm365', hostname: view.hostname ?? '' })
    await loadM365()
  }
</script>

{#snippet readiness(lines: M365ReadinessLine[])}
  {#if lines.length}
    <ul id='m365-readiness' class='readiness'>
      {#each lines as line, index (index)}
        <li class={line.tone === 'bad' ? 'fg-bad' : line.tone === 'warn' ? 'fg-warn' : ''}>
          {#if line.tone}<Lamp tone={line.tone === 'warn' ? 'warn' : line.tone === 'bad' ? 'bad' : 'ok'} />{:else}<span class='lamp-slot'></span>{/if}{line.text}
        </li>
      {/each}
    </ul>
  {/if}
{/snippet}

<Panel title='M365 Copilot target' id='m365-panel'>
  {#snippet meta()}
    {#if view?.registered}
      <Tag value={view.availability?.status ?? 'unknown'} domain='health' />
    {:else if view}
      <Tag value={onboarding ? 'not added' : 'unavailable'} kind='outline' />
    {/if}
  {/snippet}

  <div class='m365'>
    <StatusText id='m365-status' line={{ text: m365.status.text, tone: statusResting ? '' : m365.status.tone }} />

    {#if view}
      <div class='m365-cols'>
        <div class='stack'>
          {#if view.registered}
            <div id='m365-active' class='stack'>
              <p id='m365-summary' class='mono'>{summaryParts(view).join(' · ')}</p>
              <p id='m365-backend' class='line'>
                Backend <Tag kind='mono' value={view.servingBackend || 'unknown'} />
                {#if view.installState}
                  <span id='m365-install' class='line'>Backend A install <Tag kind='mono' value={view.installState.kind} />{#if view.installState.version}<span class='muted mono'>{view.installState.version}</span>{/if}</span>
                {/if}
              </p>
              {#if view.installState?.cause}<p class='sub fg-warn'>{view.installState.cause}</p>{/if}
              {#if unavailable}
                <div class='callout tone-bad'><Icon name='x' /><p class='callout-text'>{view.availability?.cause || 'The target is unavailable.'}</p></div>
              {/if}

              <form class='m365-form' onsubmit={submit(selectM365Account)}>
                <label class='field'>Broker account
                  <select id='m365-account' class='input mono' title={selectedAccount} onchange={event => m365.drafts.account = event.currentTarget.value}>
                    {#each candidates as account (account.homeAccountId)}
                      <option value={account.homeAccountId} title={account.homeAccountId} selected={account.homeAccountId === selectedAccount}>{accountLabel(account)}</option>
                    {/each}
                  </select>
                </label>
                <button type='submit' class='btn secondary' aria-busy={busy.m365Account || undefined} disabled={!candidates.length || busy.m365Account}>Use this account</button>
                <button type='button' class='btn secondary' aria-busy={busy.m365Probe || undefined} disabled={busy.m365Probe} onclick={() => void probeM365()}>Refresh broker accounts</button>
              </form>

              <form class='m365-form' onsubmit={submit(saveM365Hostname)}>
                <label class='field'>Hostname
                  <input id='m365-hostname' type='text' maxlength='253' required autocomplete='off' class='mono input' value={m365.drafts.hostname}
                         oninput={(event) => {
                           m365.drafts.hostname = event.currentTarget.value
                           m365.dirty.hostname = true
                         }} />
                </label>
                <button type='submit' class='btn secondary' aria-busy={busy.m365Hostname || undefined} disabled={busy.m365Hostname}>Save hostname</button>
              </form>

              {#if view.models.length}
                <div>
                  <h3 class='label'>Models</h3>
                  <p id='m365-models' class='m365-models'>{#each view.models as id, index (index)}<Tag kind='mono' value={id} />{/each}</p>
                  <a class='hint' href='#/models?target=m365'>View details in Models</a>
                </div>
              {/if}

              <div>
                <h3 class='label'>Client environment</h3>
                <CodeBlock id='m365-client' label='Client environment'
                           text={`ANTHROPIC_BASE_URL=${view.client?.baseUrl ?? ''}\nANTHROPIC_AUTH_TOKEN=dummy-token\nANTHROPIC_MODEL=${view.client?.model ?? ''}`} />
                <p class='hint'>M365 serves Anthropic Messages (/v1/messages) and OpenAI Responses (/v1/responses). From Claude Code, GPT models work through translation.</p>
              </div>
            </div>
          {:else}
            <ol id='m365-absent' class='steps stack'>
              <li class='stack'>
                <p>Serve the M365 Copilot gateway next to your GitHub accounts on this same port. It needs Windows, a work account with an M365 Copilot subscription and either a brokered Microsoft account or the fallback msalruntime backend.</p>
                <div>
                  <ReasonButton reason={onboarding ? null : 'Onboarding is unavailable for this process.'} busy={busy.m365Probe} onclick={() => void probeM365()}>Check prerequisites</ReasonButton>
                </div>
              </li>
              <li>If your work account isn't listed, sign in with Microsoft.</li>
              {#if brokerAccounts.length}
                <li>
                  <form id='m365-register-form' class='m365-form' onsubmit={submit(registerM365)}>
                    <label class='field'>Broker account
                      <select id='m365-register-account' class='input mono' title={registerAccount} onchange={event => m365.drafts.registerAccount = event.currentTarget.value}>
                        {#each brokerAccounts as account (account.homeAccountId)}
                          <option value={account.homeAccountId} title={account.homeAccountId} selected={account.homeAccountId === registerAccount}>{accountLabel(account)}</option>
                        {/each}
                      </select>
                    </label>
                    <label class='field'>Hostname
                      <input id='m365-register-hostname' type='text' maxlength='253' required autocomplete='off' class='mono input' value={m365.drafts.registerHostname} oninput={event => m365.drafts.registerHostname = event.currentTarget.value} />
                    </label>
                    <button id='m365-register' type='submit' class='btn primary' aria-busy={m365TargetAction.current === 'register' || undefined} disabled={locked}>Add M365 target</button>
                  </form>
                </li>
              {/if}
            </ol>
          {/if}
        </div>

        <div class='stack'>
          <section class='stack' aria-labelledby='m365-endpoint-h'>
            <h3 id='m365-endpoint-h'>Upstream endpoint</h3>
            <form id='m365-endpoint-form' class='m365-form' onsubmit={submit(() => saveM365Endpoint(false))}>
              <label class='field'><span class='sr-only'>Upstream endpoint</span>
                <select id='m365-endpoint' class='input mono' required disabled={locked} aria-describedby='m365-endpoint-warning' title={m365.drafts.endpoint}
                        onchange={(event) => {
                          m365.drafts.endpoint = event.currentTarget.value
                          m365.dirty.endpoint = true
                        }}>
                  {#each endpoints as endpoint (endpoint)}<option value={endpoint} title={endpoint} selected={endpoint === m365.drafts.endpoint}>{endpoint}</option>{/each}
                </select>
              </label>
              <button id='m365-endpoint-save' type='submit' class='btn secondary' aria-busy={m365TargetAction.current === 'endpoint' || undefined} disabled={locked}>Use endpoint</button>
            </form>
            <div class='callout tone-warn'>
              <Icon name='triangle' />
              <p id='m365-endpoint-warning' class='callout-text'>Your Microsoft access token is sent to the selected upstream endpoint. Only HTTPS endpoints on Microsoft-owned hosts (`*.delve.office.com`, `*.office.com`, `*.microsoft.com`) are accepted.</p>
            </div>
            <form id='m365-custom-endpoint-form' class='m365-form' onsubmit={submit(() => saveM365Endpoint(true))}>
              <label class='field'>Custom HTTPS endpoint
                <input id='m365-custom-endpoint' type='url' required autocomplete='off' class='mono input' placeholder='https://custom.delve.office.com/api/v1/llmapi'
                       disabled={locked} aria-describedby='m365-endpoint-warning' value={m365.drafts.custom} oninput={event => m365.drafts.custom = event.currentTarget.value} />
              </label>
              <button id='m365-custom-endpoint-save' type='submit' class='btn secondary' aria-busy={m365TargetAction.current === 'custom' || undefined} disabled={locked}>Add and use endpoint</button>
            </form>
            <StatusText id='m365-endpoint-status' line={{ text: m365EndpointStatus.text, tone: m365EndpointStatus.tone === 'ok' ? 'ok' : m365EndpointStatus.tone === 'bad' ? 'error' : '' }} />
          </section>

          {#if onboarding}
            <section class='stack' aria-labelledby='m365-sign-in-h'>
              <h3 id='m365-sign-in-h'>Microsoft sign-in</h3>
              <form id='m365-sign-in-form' class='m365-form' onsubmit={submit(signInM365)}>
                <label class='field'><span>Account email <span class='optional'>(optional)</span></span>
                  <input id='m365-sign-in-upn' class='input' type='email' autocomplete='username' placeholder='you@company.com' aria-describedby='m365-sign-in-help'
                         value={m365.drafts.signInUpn} oninput={event => m365.drafts.signInUpn = event.currentTarget.value} />
                </label>
                <button id='m365-sign-in' type='submit' class='btn secondary' aria-busy={busy.m365SignIn || undefined} disabled={busy.m365SignIn} aria-describedby='m365-sign-in-help'>Sign in another M365 account</button>
              </form>
              <p id='m365-sign-in-help' class='hint'>Only Windows broker accounts are listed. Choose a work account with an M365 Copilot subscription.</p>
            </section>
          {/if}
          {@render readiness(m365.readiness)}
        </div>
      </div>
      {#if view.registered}
        <div class='danger-zone'>
          <ReasonButton class='danger' reason={removeReason} busy={app.accountBusy.m365 === 'remove'} onclick={() => void removeM365()}>Remove M365 target</ReasonButton>
        </div>
      {/if}
    {/if}
  </div>
</Panel>

<style>
  .m365 { display: grid; gap: var(--s-4); container-type: inline-size; }
  .m365-cols { display: grid; gap: var(--s-6); }
  @container (min-width: 726px) {
    .m365-cols { grid-template-columns: minmax(0, 1fr) minmax(0, 1fr); }
  }
  .m365-form { display: flex; flex-wrap: wrap; align-items: end; gap: var(--s-2) var(--s-3); }
  .field { display: grid; gap: var(--s-1); flex: 1 1 15rem; min-width: 0; font-size: 12px; line-height: 16px; color: var(--text-2); }
  .optional { color: var(--text-3); }
  .input { width: 100%; height: 32px; padding: 0 10px; background: var(--bg-0); color: var(--text-1); border: 1px solid var(--line-control); border-radius: var(--r-2); }
  .input:focus-visible { outline-offset: 0; }
  .line { display: flex; flex-wrap: wrap; align-items: center; gap: var(--s-2); }
  .label { margin: 0 0 var(--s-1); font-size: 11px; line-height: 16px; font-weight: 600; text-transform: uppercase; letter-spacing: .06em; color: var(--text-3); }
  .steps { margin: 0; padding-left: var(--s-4); }
  .steps > li { margin-bottom: var(--s-2); }
  .readiness ul { margin: 0; padding: 0; list-style: none; display: grid; gap: 4px; font-size: 12px; line-height: 16px; }
  .readiness li { display: flex; align-items: center; gap: var(--s-2); }
  .lamp-slot { width: 8px; height: 8px; }
  .m365-models { display: flex; flex-wrap: wrap; gap: var(--s-1); margin: 0 0 var(--s-1); }
  .hint { margin: var(--s-1) 0 0; font-size: 12px; line-height: 16px; color: var(--text-3); }
  .danger-zone { border-top: 1px solid var(--line); padding-top: var(--s-3); }
</style>
