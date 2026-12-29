import type { IssueAction } from './insights.ts'
import { deriveIssues, summarySentence, worstTone } from './insights.ts'
import { refreshMetadata, retryScope } from './poller.svelte.ts'
import { app, clearFault, faults, samples } from './store.svelte.ts'

// Overview and both issues controls read the same derived state.
class Health {
  issues = $derived(deriveIssues({
    now: Date.now(),
    href: location.href,
    overview: app.data.overview,
    overviewAt: app.loadedAt.overview,
    samples: samples.list,
    faults,
    connection: app.connection,
    accountsMode: app.accountsMode,
    accounts: app.data.accounts,
    accountsAt: app.loadedAt.accounts,
    restartedAt: app.restartedAt,
    dismissed: app.ui.dismissed,
  }))

  worst = $derived(worstTone(this.issues))
  summary = $derived(summarySentence(app.data.overview))
}

export const health = new Health()

/** Run an issue action that is not an anchor. */
export function runIssueAction(action: IssueAction): void {
  if (action.kind === 'retry' && action.scope)
    void retryScope(action.scope)
  else if (action.kind === 'refresh')
    void refreshMetadata()
  else if (action.kind === 'dismiss' && action.id === 'F2')
    clearFault('metadata')
  else if (action.kind === 'dismiss' && action.id)
    app.ui.dismissed.push(action.id)
}
