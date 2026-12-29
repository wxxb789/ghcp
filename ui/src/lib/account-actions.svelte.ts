// Accounts mutations: Set default, Remove (any target) and Bootstrap. Busy flags live in the app
// store and the outcome lines live here, so a remount shows the same text. The server is
// authoritative: every mutation reloads.
import { tick } from 'svelte'
import { api } from './api.ts'
import { confirm } from './confirm.svelte.ts'
import { loadAccounts, loadAllViews } from './poller.svelte.ts'
import { page, redirectToBase } from './redirect.ts'
import { app, clearFault, faultMessage, raiseFault } from './store.svelte.ts'

export type StatusTone = 'ok' | 'error' | 'busy' | ''
export interface StatusLine { text: string, tone: StatusTone }

export const accountsUi = $state({
  /** `#accounts-status`: Set default / Remove outcomes. */
  status: { text: '', tone: '' } as StatusLine,
  /** `#account-bootstrap-status`: progress and errors only. */
  bootstrapStatus: { text: '', tone: '' } as StatusLine,
  /** `#account-bootstrap-hostname` draft; survives re-renders and remounts. */
  bootstrapHostname: '',
})

/** Moves focus to the Targets h2 or a target's name cell once it renders. */
export async function focusTargets(name?: string): Promise<void> {
  await tick()
  document.getElementById(name ? `target-${name}` : 'targets-h')?.focus()
}

export async function setDefault(name: string): Promise<void> {
  if (app.accountBusy[name])
    return
  app.accountBusy[name] = 'default'
  accountsUi.status = { text: 'Setting default…', tone: 'busy' }
  try {
    await api.setDefault({ accountName: name })
    await loadAccounts()
    clearFault('accounts')
    accountsUi.status = { text: `Default account is now ${name}.`, tone: 'ok' }
  }
  catch (error) {
    raiseFault('accounts', error)
    accountsUi.status = { text: `Couldn't set the default account: ${faultMessage(error)}`, tone: 'error' }
  }
  finally {
    delete app.accountBusy[name]
  }
}

/**
 * Shared remove flow for any target: confirm dialog, busy flag, DELETE, then redirect (when the
 * removed hostname serves this page) or reload every view, and the `#accounts-status` outcome.
 */
export async function removeTarget(target: { name: string, hostname: string }): Promise<void> {
  const { name, hostname } = target
  if (app.accountBusy[name])
    return
  const confirmed = await confirm({
    title: `Remove ${name}`,
    body: `Remove ${name} from ghcp? This removes proxy configuration, not the upstream or GitHub account.`,
    confirmLabel: 'Remove',
  })
  if (!confirmed)
    return
  app.accountBusy[name] = 'remove'
  accountsUi.status = { text: `Removing ${name}…`, tone: 'busy' }
  try {
    const summary = await api.removeAccount(name)
    clearFault('accounts')
    // The removed origin can no longer serve the Dashboard: leave for the base hostname.
    // An unexpected base hostname raises the fault instead; this origin now answers 421, so nothing reloads.
    if (hostname === page.location.hostname) {
      if (!redirectToBase(summary.baseHostname))
        accountsUi.status = { text: `Removed ${name}.`, tone: 'ok' }
      return
    }
    await loadAllViews()
    accountsUi.status = { text: `Removed ${name}.`, tone: 'ok' }
    await focusTargets()
  }
  catch (error) {
    raiseFault('accounts', error)
    accountsUi.status = { text: `Couldn't remove ${name}: ${faultMessage(error)}`, tone: 'error' }
  }
  finally {
    delete app.accountBusy[name]
  }
}

/** Enables named-account routing with the hostname exactly as typed, then reopens on the base hostname. */
export async function bootstrapRouting(hostname: string): Promise<void> {
  if (app.busy.bootstrap)
    return
  app.busy.bootstrap = true
  accountsUi.bootstrapStatus = { text: 'Enabling named accounts', tone: 'busy' }
  try {
    const summary = await api.bootstrap({ hostname })
    clearFault('accounts')
    accountsUi.bootstrapStatus = { text: '', tone: '' }
    redirectToBase(summary.baseHostname)
  }
  catch (error) {
    raiseFault('accounts', error)
    accountsUi.bootstrapStatus = { text: `Named accounts could not be enabled: ${faultMessage(error)}`, tone: 'error' }
  }
  finally {
    app.busy.bootstrap = false
  }
}
